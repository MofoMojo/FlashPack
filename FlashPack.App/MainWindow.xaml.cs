using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Shell;
using FlashPack.App.ViewModels;
using FlashPack.Core.Models;
using FlashPack.Core.Services;
using Microsoft.Win32;

namespace FlashPack.App;

public partial class MainWindow : Window
{
    private const string DefaultWindowTitle = "FlashPack — Space-Optimized Random File Copier";

    private readonly DriveSpaceService _driveSpaceService = new();
    private readonly FileScannerService _scannerService = new();
    private readonly DuplicateCleanupService _cleanupService = new();
    private readonly SpaceOptimizerService _optimizerService = new();
    private readonly FileCopyService _copyService = new();

    private readonly ObservableCollection<FileRowViewModel> _sourceRows = [];
    private readonly ObservableCollection<PlannedFileRowViewModel> _plannedRows = [];
    private readonly ICollectionView _sourceRowsView;

    private ScanResult? _lastScanResult;
    private DuplicateScanResult? _lastDuplicateResult;
    private HashSet<string> _excludedDuplicatePaths = new(StringComparer.OrdinalIgnoreCase);
    private DriveSpaceInfo? _currentDriveSpace;
    private PackingPlan? _currentPlan;
    private CancellationTokenSource? _activeCts;
    private bool _isBusy;
    private bool _syncingLayoutControls;

    public MainWindow()
    {
        InitializeComponent();

        _sourceRowsView = CollectionViewSource.GetDefaultView(_sourceRows);
        _sourceRowsView.Filter = FilterSourceRow;
        SourceFilesGrid.ItemsSource = _sourceRowsView;
        PlanFilesGrid.ItemsSource = _plannedRows;
    }

    private void BrowseSource_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Source Folder"
        };

        if (Directory.Exists(SourceFolderTextBox.Text))
            dialog.InitialDirectory = SourceFolderTextBox.Text;

        if (dialog.ShowDialog(this) == true)
        {
            SourceFolderTextBox.Text = dialog.FolderName;
        }
    }

    private void BrowseDestination_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Destination Folder"
        };

        if (Directory.Exists(DestinationFolderTextBox.Text))
            dialog.InitialDirectory = DestinationFolderTextBox.Text;

        if (dialog.ShowDialog(this) == true)
        {
            DestinationFolderTextBox.Text = dialog.FolderName;
            RefreshDestinationSpace();
        }
    }

    private void DestinationFolderTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshDestinationSpace();
    }

    private void RefreshSpace_Click(object sender, RoutedEventArgs e)
    {
        RefreshDestinationSpace();
    }

    private void BudgetSetting_Changed(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded)
            return;
        UpdateDriveSpaceDisplay();
    }

    private void IncludeSubfolders_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;
        UpdateActionStates();
    }

    private void FlattenDestinationCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _syncingLayoutControls)
            return;

        _syncingLayoutControls = true;
        try
        {
            LayoutComboBox.SelectedIndex = FlattenDestinationCheckBox.IsChecked == true ? 1 : 0;
        }
        finally
        {
            _syncingLayoutControls = false;
        }
    }

    private void LayoutComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _syncingLayoutControls)
            return;

        _syncingLayoutControls = true;
        try
        {
            bool flatten = LayoutComboBox.SelectedItem is ComboBoxItem item &&
                           string.Equals(item.Tag?.ToString(), nameof(DestinationLayout.FlattenToDestination), StringComparison.Ordinal);
            FlattenDestinationCheckBox.IsChecked = flatten;
        }
        finally
        {
            _syncingLayoutControls = false;
        }
    }

    private void RefreshDestinationSpace()
    {
        _currentDriveSpace = _driveSpaceService.GetSpaceInfo(DestinationFolderTextBox.Text);
        UpdateDriveSpaceDisplay();
        UpdateActionStates();
    }

    private void UpdateDriveSpaceDisplay()
    {
        if (_currentDriveSpace is null)
        {
            DriveSpaceText.Text = string.IsNullOrWhiteSpace(DestinationFolderTextBox.Text)
                ? "Select a destination folder to inspect available free space."
                : "Unable to determine free space for the entered destination path.";
            return;
        }

        long usable = BuildPackingOptions().UsableBudgetBytes;
        DriveSpaceText.Text =
            $"Drive {_currentDriveSpace.DriveLabel}  ·  Free: {ByteSizeFormatter.Format(_currentDriveSpace.FreeBytesAvailable)} / {ByteSizeFormatter.Format(_currentDriveSpace.TotalBytes)}  ·  Usable Budget: {ByteSizeFormatter.Format(usable)}";
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        string sourceFolder = SourceFolderTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(sourceFolder) || !Directory.Exists(sourceFolder))
        {
            MessageBox.Show(this, "Please select an existing source folder first.", "Invalid Source Folder",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SetBusy(true, "Scanning source folder...");
        OperationProgressBar.IsIndeterminate = true;
        SetTaskbarProgress(TaskbarItemProgressState.Indeterminate);
        _activeCts = new CancellationTokenSource();

        try
        {
            var progress = new Progress<ScanProgress>(p =>
            {
                if (p.TotalFiles > 0)
                {
                    double pct = Math.Min(100, (double)p.FilesProcessed / p.TotalFiles * 100.0);
                    OperationProgressBar.IsIndeterminate = false;
                    OperationProgressBar.Value = pct;
                    SetTaskbarProgress(TaskbarItemProgressState.Normal, pct);
                    StatusText.Text = $"{p.Stage} ({p.FilesProcessed:N0}/{p.TotalFiles:N0}) {p.CurrentFile}";
                }
                else
                {
                    OperationProgressBar.IsIndeterminate = true;
                    SetTaskbarProgress(TaskbarItemProgressState.Indeterminate);
                    StatusText.Text = $"{p.Stage} ({p.FilesProcessed:N0} found) {p.CurrentFile}";
                }
            });

            bool includeSubfolders = IncludeSubfoldersCheckBox.IsChecked == true;
            string fileFilter = FileFilterTextBox.Text.Trim();
            var result = await _scannerService.ScanFilesAsync(sourceFolder, includeSubfolders, progress, _activeCts.Token, fileFilter);

            _lastScanResult = result;
            _lastDuplicateResult = null;
            _excludedDuplicatePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            ApplyScanExclusionsAndRefresh();

            StatusText.Text = result.Warnings.Count > 0
                ? $"Scan complete ({result.TotalFilesFound:N0} files) with {result.Warnings.Count} warning(s). Click 'Find & Dedupe...' or 'Generate / Re-roll Plan' to continue."
                : $"Scan complete ({result.TotalFilesFound:N0} files). Mark any must-include files, then click 'Find & Dedupe...' or 'Generate / Re-roll Plan'.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Scan cancelled.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Scan failed.";
            MessageBox.Show(this, $"Error scanning folder:\n{ex.Message}", "Scan Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            OperationProgressBar.IsIndeterminate = false;
            OperationProgressBar.Value = 0;
            _activeCts?.Dispose();
            _activeCts = null;
            SetBusy(false);
        }
    }

    private void Row_MustIncludeChanged(object? sender, EventArgs e)
    {
        UpdateMustIncludeSummary();
        if (MustIncludeOnlyCheckBox.IsChecked == true)
            _sourceRowsView.Refresh();
    }

    private void UpdateMustIncludeSummary()
    {
        int count = 0;
        long bytes = 0;
        foreach (var row in _sourceRows)
        {
            if (row.IsMustInclude)
            {
                count++;
                bytes += row.SizeBytes;
            }
        }

        MustIncludeSummaryText.Text = $"Must-Include: {count:N0} file(s) ({ByteSizeFormatter.Format(bytes)})";
    }

    private bool FilterSourceRow(object obj)
    {
        if (obj is not FileRowViewModel row)
            return false;

        if (MustIncludeOnlyCheckBox.IsChecked == true && !row.IsMustInclude)
            return false;

        string query = SearchFilterTextBox.Text.Trim();
        if (string.IsNullOrEmpty(query))
            return true;

        return row.FileName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.RelativeFolder.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.Extension.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void SearchFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;
        _sourceRowsView.Refresh();
    }

    private void MarkMustInclude_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in SourceFilesGrid.SelectedItems.OfType<FileRowViewModel>())
            item.IsMustInclude = true;
        UpdateMustIncludeSummary();
    }

    private void UnmarkMustInclude_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in SourceFilesGrid.SelectedItems.OfType<FileRowViewModel>())
            item.IsMustInclude = false;
        UpdateMustIncludeSummary();
    }

    private void ClearMustInclude_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _sourceRows)
            row.IsMustInclude = false;
        UpdateMustIncludeSummary();
        if (MustIncludeOnlyCheckBox.IsChecked == true)
            _sourceRowsView.Refresh();
    }

    private async void ViewDuplicates_Click(object sender, RoutedEventArgs e)
    {
        if (_lastScanResult is null || _lastScanResult.AllFiles.Count == 0)
            return;

        await RunDedupeWorkflowAsync(showNoDuplicatesPopup: true);
    }

    private async Task<bool> RunDedupeWorkflowAsync(bool showNoDuplicatesPopup)
    {
        if (_lastScanResult is null || _lastScanResult.AllFiles.Count == 0)
            return true;

        if (_lastDuplicateResult is null)
        {
            SetBusy(true, "Checking all source files for duplicates...");
            OperationProgressBar.IsIndeterminate = true;
            SetTaskbarProgress(TaskbarItemProgressState.Indeterminate);
            _activeCts = new CancellationTokenSource();

            try
            {
                var progress = new Progress<ScanProgress>(p =>
                {
                    if (p.TotalFiles > 0)
                    {
                        double pct = Math.Min(100, (double)p.FilesProcessed / p.TotalFiles * 100.0);
                        OperationProgressBar.IsIndeterminate = false;
                        OperationProgressBar.Value = pct;
                        SetTaskbarProgress(TaskbarItemProgressState.Normal, pct);
                        StatusText.Text = $"{p.Stage} ({p.FilesProcessed:N0}/{p.TotalFiles:N0}) {p.CurrentFile}";
                    }
                    else
                    {
                        OperationProgressBar.IsIndeterminate = true;
                        SetTaskbarProgress(TaskbarItemProgressState.Indeterminate);
                        StatusText.Text = p.Stage;
                    }
                });

                _lastDuplicateResult = await _scannerService.FindDuplicatesAsync(
                    _lastScanResult.AllFiles,
                    progress,
                    _activeCts.Token);
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = "Duplicate scan cancelled.";
                return false;
            }
            catch (Exception ex)
            {
                StatusText.Text = "Duplicate scan failed.";
                MessageBox.Show(this, $"Error checking for duplicates:\n{ex.Message}", "Dedupe Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
            finally
            {
                OperationProgressBar.IsIndeterminate = false;
                OperationProgressBar.Value = 0;
                _activeCts?.Dispose();
                _activeCts = null;
                SetBusy(false);
            }
        }

        if (_lastDuplicateResult.DuplicateGroups.Count == 0)
        {
            ApplyScanExclusionsAndRefresh();
            StatusText.Text = "Duplicate check complete: no duplicate files were found.";
            if (showNoDuplicatesPopup)
            {
                MessageBox.Show(this, "No duplicate files were found in the scanned source folder.", "No Duplicates Found",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            return true;
        }

        var window = new DuplicatesWindow(_lastDuplicateResult.DuplicateGroups, _excludedDuplicatePaths) { Owner = this };
        if (window.ShowDialog() != true)
        {
            ApplyScanExclusionsAndRefresh();
            return false;
        }

        if (window.DeleteSelectedFromSource && window.ConfirmedExcludedFullPaths.Count > 0)
        {
            SetBusy(true, $"Deleting {window.ConfirmedExcludedFullPaths.Count:N0} duplicate file(s)...");
            OperationProgressBar.IsIndeterminate = true;
            _activeCts = new CancellationTokenSource();

            try
            {
                var cleanup = await _cleanupService.DeleteFilesAsync(
                    window.ConfirmedExcludedFullPaths,
                    window.SendToRecycleBin,
                    _activeCts.Token);

                var deletedSet = cleanup.DeletedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
                RemoveDeletedFilesFromScanState(deletedSet);

                // Any files that failed to delete stay excluded from the copy pool
                _excludedDuplicatePaths = window.ConfirmedExcludedFullPaths
                    .Where(p => !deletedSet.Contains(p))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                ApplyScanExclusionsAndRefresh();

                string verb = window.SendToRecycleBin ? "Moved to Recycle Bin" : "Permanently deleted";
                StatusText.Text = cleanup.Errors.Count > 0
                    ? $"{verb} {cleanup.FilesDeleted:N0} duplicate(s) ({ByteSizeFormatter.Format(cleanup.BytesFreed)} freed) with {cleanup.Errors.Count} error(s)."
                    : $"{verb} {cleanup.FilesDeleted:N0} duplicate file(s) ({ByteSizeFormatter.Format(cleanup.BytesFreed)} freed).";

                if (cleanup.Errors.Count > 0)
                {
                    MessageBox.Show(
                        this,
                        $"{verb}: {cleanup.FilesDeleted:N0} file(s)\nFailed: {cleanup.Errors.Count}\n\n" +
                        string.Join("\n", cleanup.Errors.Take(5)),
                        "Duplicate Deletion Completed with Warnings",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = "Duplicate deletion cancelled.";
                return false;
            }
            catch (Exception ex)
            {
                StatusText.Text = "Duplicate deletion failed.";
                MessageBox.Show(this, $"Error deleting duplicates:\n{ex.Message}", "Delete Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
            finally
            {
                OperationProgressBar.IsIndeterminate = false;
                OperationProgressBar.Value = 0;
                _activeCts?.Dispose();
                _activeCts = null;
                SetBusy(false);
            }
        }
        else
        {
            _excludedDuplicatePaths = window.ConfirmedExcludedFullPaths;
            ApplyScanExclusionsAndRefresh();
            StatusText.Text = _excludedDuplicatePaths.Count > 0
                ? $"Dedupe applied: {_excludedDuplicatePaths.Count:N0} duplicate file(s) excluded from copy pool."
                : "Dedupe applied: keeping all files.";
        }

        return true;
    }

    private void RemoveDeletedFilesFromScanState(HashSet<string> deletedPaths)
    {
        if (_lastScanResult is null || deletedPaths.Count == 0)
            return;

        var remainingAll = _lastScanResult.AllFiles
            .Where(f => !deletedPaths.Contains(f.FullPath))
            .ToList();

        var updatedGroups = new List<DuplicateGroup>();
        if (_lastDuplicateResult is not null)
        {
            foreach (var group in _lastDuplicateResult.DuplicateGroups)
            {
                var remainingInGroup = group.AllFiles
                    .Where(f => !deletedPaths.Contains(f.FullPath))
                    .ToList();

                foreach (var f in remainingInGroup)
                    f.DuplicatePaths.Clear();

                if (remainingInGroup.Count > 1)
                {
                    var keeper = remainingInGroup[0];
                    var dups = remainingInGroup.Skip(1).ToList();
                    foreach (var d in dups)
                        keeper.DuplicatePaths.Add(d.RelativePath);

                    updatedGroups.Add(new DuplicateGroup
                    {
                        ContentHash = group.ContentHash,
                        SizeBytes = group.SizeBytes,
                        KeptFile = keeper,
                        DuplicateFiles = dups
                    });
                }
            }

            _lastDuplicateResult = new DuplicateScanResult
            {
                UniqueFiles = remainingAll,
                DuplicateGroups = updatedGroups,
                Warnings = _lastDuplicateResult.Warnings
            };
        }

        _lastScanResult = new ScanResult
        {
            SourceFolder = _lastScanResult.SourceFolder,
            FileNameFilter = _lastScanResult.FileNameFilter,
            AllFiles = remainingAll,
            UniqueFiles = remainingAll,
            DuplicateGroups = updatedGroups,
            Warnings = _lastScanResult.Warnings,
            TotalFilesFound = remainingAll.Count,
            DuplicatesRemoved = updatedGroups.Sum(g => g.DuplicateFiles.Count)
        };
    }

    private void ApplyScanExclusionsAndRefresh()
    {
        if (_lastScanResult is null)
            return;

        _currentPlan = null;
        _plannedRows.Clear();
        ResetPlanDisplay();

        // Preserve any previously selected must-include paths that remain active
        var previousMust = _sourceRows.Where(r => r.IsMustInclude)
            .Select(r => r.File.FullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var row in _sourceRows)
            row.MustIncludeChanged -= Row_MustIncludeChanged;
        _sourceRows.Clear();

        long activeBytes = 0;
        foreach (var file in _lastScanResult.AllFiles)
        {
            if (_excludedDuplicatePaths.Contains(file.FullPath))
                continue;

            var row = new FileRowViewModel(file)
            {
                IsMustInclude = previousMust.Contains(file.FullPath)
            };
            row.MustIncludeChanged += Row_MustIncludeChanged;
            _sourceRows.Add(row);
            activeBytes += file.SizeBytes;
        }

        _sourceRowsView.Refresh();
        UpdateMustIncludeSummary();

        string filterPrefix = string.IsNullOrEmpty(_lastScanResult.FileNameFilter)
            ? string.Empty
            : $"Filter [{_lastScanResult.FileNameFilter}] · ";

        if (_lastDuplicateResult is null)
        {
            ScanSummaryText.Text =
                $"{filterPrefix}Found {_lastScanResult.TotalFilesFound:N0} files ({ByteSizeFormatter.Format(activeBytes)}) · Dedupe not run yet";
            ViewDuplicatesButton.Content = "Find & Dedupe...";
        }
        else if (_lastDuplicateResult.DuplicateGroups.Count == 0)
        {
            ScanSummaryText.Text =
                $"{filterPrefix}Found {_lastScanResult.TotalFilesFound:N0} files ({ByteSizeFormatter.Format(activeBytes)}) · No duplicates found";
            ViewDuplicatesButton.Content = "Dedupe (0 found)";
        }
        else
        {
            int totalDuplicatesFound = _lastDuplicateResult.DuplicatesFound;
            int excludedCount = _excludedDuplicatePaths.Count;
            ScanSummaryText.Text =
                $"{filterPrefix}Found {_lastScanResult.TotalFilesFound:N0} files · {excludedCount:N0}/{totalDuplicatesFound:N0} duplicates excluded · {_sourceRows.Count:N0} active ({ByteSizeFormatter.Format(activeBytes)})";
            ViewDuplicatesButton.Content = $"Review Duplicates ({excludedCount:N0}/{totalDuplicatesFound:N0})";
        }

        UpdateActionStates();
    }

    private async void GeneratePlan_Click(object sender, RoutedEventArgs e)
    {
        RefreshDestinationSpace();
        if (_lastScanResult is null || _sourceRows.Count == 0)
        {
            MessageBox.Show(this, "Scan a source folder with files first.", "No Source Files",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_currentDriveSpace is null)
        {
            MessageBox.Show(this, "Please select a valid destination folder so available space can be measured.",
                "Destination Required", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (DedupeBeforePlanCheckBox.IsChecked == true && _lastDuplicateResult is null && _lastScanResult.AllFiles.Count > 1)
        {
            bool proceed = await RunDedupeWorkflowAsync(showNoDuplicatesPopup: false);
            if (!proceed || _sourceRows.Count == 0)
                return;
        }

        GeneratePlanInternal();
    }

    private void GeneratePlanInternal()
    {
        if (_lastScanResult is null || _currentDriveSpace is null)
            return;

        var activeFiles = _sourceRows.Select(r => r.File).ToList();
        var mustIncludePaths = _sourceRows
            .Where(r => r.IsMustInclude)
            .Select(r => r.File.FullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var options = BuildPackingOptions();
        var plan = _optimizerService.BuildPlan(activeFiles, mustIncludePaths, options);

        _currentPlan = plan;
        _plannedRows.Clear();
        foreach (var planned in plan.SelectedFiles)
            _plannedRows.Add(new PlannedFileRowViewModel(planned));

        if (!plan.IsValid)
        {
            PlanErrorBanner.Visibility = Visibility.Visible;
            PlanErrorText.Text = plan.ErrorMessage ?? "Invalid copy plan.";
            PlanUsageText.Text = $"Selected: {ByteSizeFormatter.Format(plan.TotalSelectedBytes)} / Budget: {ByteSizeFormatter.Format(plan.BudgetBytes)}";
            PlanPercentText.Text = "OVER";
            SpaceUtilizationBar.Value = 100;
            PlanDiversityText.Text = "Uncheck some must-include files or free up space on the destination.";
            StatusText.Text = "Plan exceeds destination available space.";
        }
        else
        {
            PlanErrorBanner.Visibility = Visibility.Collapsed;
            PlanErrorText.Text = string.Empty;
            PlanUsageText.Text =
                $"Planned: {ByteSizeFormatter.Format(plan.TotalSelectedBytes)} / {ByteSizeFormatter.Format(plan.BudgetBytes)}  ·  Leftover: {ByteSizeFormatter.Format(plan.RemainingBytes)}";
            PlanPercentText.Text = $"{plan.UtilizationPercent:0.0}%";
            SpaceUtilizationBar.Value = plan.UtilizationPercent;
            PlanDiversityText.Text =
                $"Files: {plan.SelectedFiles.Count:N0} ({plan.MustIncludeCount:N0} must-include, {plan.AutoSelectedCount:N0} random)  ·  Folders: {plan.DistinctFolders:N0}  ·  File types: {plan.DistinctExtensions:N0}";
            StatusText.Text = plan.Warnings.Count > 0
                ? string.Join(" ", plan.Warnings)
                : $"Plan ready: {plan.SelectedFiles.Count:N0} files filling {plan.UtilizationPercent:0.0}% of usable space. Click 'Generate / Re-roll Plan' for another random mix.";
        }

        UpdateActionStates();
    }

    private PackingOptions BuildPackingOptions()
    {
        long availableBytes = _currentDriveSpace?.FreeBytesAvailable ?? 0;

        long reserveMb = 16;
        if (long.TryParse(ReserveMbTextBox.Text.Trim(), out long parsedReserve) && parsedReserve >= 0)
            reserveMb = parsedReserve;

        long? maxCapBytes = null;
        if (!string.IsNullOrWhiteSpace(MaxCapMbTextBox.Text) &&
            long.TryParse(MaxCapMbTextBox.Text.Trim(), out long parsedCap) && parsedCap > 0)
        {
            maxCapBytes = parsedCap * 1024L * 1024L;
        }

        var strategy = AssortmentStrategy.BalancedFolderAndType;
        if (AssortmentStrategyComboBox.SelectedItem is ComboBoxItem item &&
            Enum.TryParse<AssortmentStrategy>(item.Tag?.ToString(), out var parsedStrategy))
        {
            strategy = parsedStrategy;
        }

        return new PackingOptions
        {
            AvailableBytes = availableBytes,
            ReserveBytes = reserveMb * 1024L * 1024L,
            MaxTargetBytes = maxCapBytes,
            AssortmentStrategy = strategy,
            OptimizationTrials = 24
        };
    }

    private CopyOptions BuildCopyOptions()
    {
        bool includeSubfolders = IncludeSubfoldersCheckBox.IsChecked == true;
        var layout = includeSubfolders && FlattenDestinationCheckBox.IsChecked == true
            ? DestinationLayout.FlattenToDestination
            : DestinationLayout.PreserveFolderStructure;

        var conflict = ConflictResolution.SkipExisting;
        if (ConflictComboBox.SelectedItem is ComboBoxItem conflictItem &&
            Enum.TryParse<ConflictResolution>(conflictItem.Tag?.ToString(), out var parsedConflict))
        {
            conflict = parsedConflict;
        }

        return new CopyOptions
        {
            DestinationFolder = DestinationFolderTextBox.Text.Trim(),
            Layout = layout,
            ConflictResolution = conflict
        };
    }

    private async void StartCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_currentPlan is null || !_currentPlan.IsValid || _currentPlan.SelectedFiles.Count == 0)
            return;

        string sourceRoot = Path.GetFullPath(SourceFolderTextBox.Text.Trim());
        string destRoot = Path.GetFullPath(DestinationFolderTextBox.Text.Trim());
        if (string.Equals(sourceRoot, destRoot, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Source and destination folders cannot be the same.", "Invalid Destination",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var copyOptions = BuildCopyOptions();
        SetBusy(true, "Copying files...");
        OperationProgressBar.IsIndeterminate = false;
        OperationProgressBar.Value = 0;
        SetTaskbarProgress(TaskbarItemProgressState.Normal, 0, "0% — FlashPack");
        _activeCts = new CancellationTokenSource();

        try
        {
            var progress = new Progress<CopyProgress>(p =>
            {
                OperationProgressBar.Value = p.PercentComplete;
                SetTaskbarProgress(TaskbarItemProgressState.Normal, p.PercentComplete, $"{p.PercentComplete:0}% — FlashPack");
                string speedPart = p.BytesPerSecond > 0
                    ? $" · {ByteSizeFormatter.Format((long)p.BytesPerSecond)}/s"
                    : string.Empty;
                string failedPart = p.FilesFailed > 0
                    ? $" · {p.FilesFailed:N0} failed"
                    : string.Empty;
                string etaPart = p.EstimatedRemaining is { } eta
                    ? $" · ETA {FormatEta(eta)}"
                    : string.Empty;
                StatusText.Text =
                    $"Copying file {p.CurrentFileNumber:N0}/{p.TotalFiles:N0} ({ByteSizeFormatter.Format(p.BytesCopied)} / {ByteSizeFormatter.Format(p.TotalBytes)}, {p.PercentComplete:0.0}%{speedPart}{failedPart}{etaPart}) — {p.CurrentFile} ({p.CurrentFilePercent:0}%)";
            });

            var result = await _copyService.CopyPlanAsync(_currentPlan, copyOptions, progress, _activeCts.Token);

            RefreshDestinationSpace();

            string summary =
                $"Copied: {result.FilesCopied:N0} file(s) ({ByteSizeFormatter.Format(result.BytesCopied)})\n" +
                $"Skipped: {result.FilesSkipped:N0}\n" +
                $"Failed: {result.FilesFailed:N0}";

            if (result.WasCancelled)
                summary = "Copy was cancelled.\n\n" + summary;

            if (result.Errors.Count > 0)
            {
                summary += "\n\nFirst errors:\n" + string.Join("\n", result.Errors.Take(5));
            }

            StatusText.Text = result.WasCancelled
                ? $"Copy cancelled after copying {result.FilesCopied:N0} file(s)."
                : $"Copy finished: {result.FilesCopied:N0} copied, {result.FilesSkipped:N0} skipped, {result.FilesFailed:N0} failed.";

            MessageBox.Show(this, summary, result.WasCancelled ? "Copy Cancelled" : "Copy Complete",
                MessageBoxButton.OK,
                result.FilesFailed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Copy failed.";
            MessageBox.Show(this, $"Copy failed:\n{ex.Message}", "Copy Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _activeCts?.Dispose();
            _activeCts = null;
            SetBusy(false);
        }
    }

    private static string FormatEta(TimeSpan eta)
    {
        if (eta.TotalHours >= 1)
            return $"{(int)eta.TotalHours}h {eta.Minutes:00}m {eta.Seconds:00}s";
        if (eta.TotalMinutes >= 1)
            return $"{eta.Minutes}m {eta.Seconds:00}s";
        return $"{Math.Max(0, (int)Math.Ceiling(eta.TotalSeconds))}s";
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _activeCts?.Cancel();
        CancelButton.IsEnabled = false;
        StatusText.Text = "Cancelling...";
    }

    private void ResetPlanDisplay()
    {
        PlanErrorBanner.Visibility = Visibility.Collapsed;
        PlanErrorText.Text = string.Empty;
        PlanUsageText.Text = "No plan generated yet.";
        PlanPercentText.Text = "0%";
        SpaceUtilizationBar.Value = 0;
        PlanDiversityText.Text = "Assortment stats will appear here after generating a plan.";
    }

    private void SetTaskbarProgress(TaskbarItemProgressState state, double percent = 0, string? windowTitle = null)
    {
        TaskbarInfo.ProgressState = state;
        TaskbarInfo.ProgressValue = state == TaskbarItemProgressState.Normal
            ? Math.Clamp(percent / 100.0, 0.0, 1.0)
            : 0.0;
        Title = windowTitle ?? DefaultWindowTitle;
    }

    private void SetBusy(bool busy, string? statusMessage = null)
    {
        _isBusy = busy;
        if (!busy)
            SetTaskbarProgress(TaskbarItemProgressState.None);
        if (statusMessage is not null)
            StatusText.Text = statusMessage;

        BrowseSourceButton.IsEnabled = !busy;
        FileFilterTextBox.IsEnabled = !busy;
        BrowseDestinationButton.IsEnabled = !busy;
        ScanButton.IsEnabled = !busy;
        RefreshSpaceButton.IsEnabled = !busy;
        CancelButton.IsEnabled = busy;

        UpdateActionStates();
    }

    private void UpdateActionStates()
    {
        bool includeSubfolders = IncludeSubfoldersCheckBox.IsChecked == true;
        IncludeSubfoldersCheckBox.IsEnabled = !_isBusy;
        FlattenDestinationCheckBox.IsEnabled = !_isBusy && includeSubfolders;
        LayoutComboBox.IsEnabled = !_isBusy && includeSubfolders;

        bool hasScannedFiles = _lastScanResult is not null && _sourceRows.Count > 0;
        ViewDuplicatesButton.IsEnabled = !_isBusy && _lastScanResult is not null && _lastScanResult.AllFiles.Count > 1;
        GeneratePlanButton.IsEnabled = !_isBusy && hasScannedFiles && _currentDriveSpace is not null;
        StartCopyButton.IsEnabled = !_isBusy
            && _currentPlan is not null
            && _currentPlan.IsValid
            && _currentPlan.SelectedFiles.Count > 0
            && !string.IsNullOrWhiteSpace(DestinationFolderTextBox.Text);
    }
}