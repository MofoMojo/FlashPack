using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using FlashPack.Core.Models;

namespace FlashPack.App;

public partial class DuplicatesWindow : Window
{
    public sealed class DuplicateFileItem : INotifyPropertyChanged
    {
        private bool _isKept;

        public required DuplicateGroupItem Group { get; init; }
        public required ScannedFile File { get; init; }
        public string FullPath => File.FullPath;
        public string RelativePath => File.RelativePath;
        public string FolderInfo => $"Folder: {File.RelativeFolder}";
        public string ModifiedText => File.LastWriteTimeUtc == default
            ? ""
            : File.LastWriteTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

        public bool IsKept
        {
            get => _isKept;
            set
            {
                if (_isKept == value)
                    return;
                _isKept = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusBadge));
                OnPropertyChanged(nameof(StatusBadgeColor));
                Group.NotifySelectionChanged();
            }
        }

        public string StatusBadge => _isKept ? "KEEP" : "REMOVE";
        public string StatusBadgeColor => _isKept ? "#059669" : "#DC2626";

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public sealed class DuplicateGroupItem : INotifyPropertyChanged
    {
        private readonly Action _onChanged;

        public DuplicateGroupItem(int index, DuplicateGroup group, Action onChanged)
        {
            _onChanged = onChanged;
            Group = group;
            GroupTitle = $"Group {index} ({group.AllFiles.Count} identical files)";
            MatchReason = group.MatchReason;
            FormattedSize = $"{ByteSizeFormatter.Format(group.SizeBytes)} each";
            FullHashTooltip = group.SizeBytes == 0
                ? "All files in this group are 0 bytes (empty)."
                : $"Full SHA-256: {group.ContentHash}\nExact size: {group.SizeBytes:N0} bytes";
        }

        public DuplicateGroup Group { get; }
        public string GroupTitle { get; }
        public string MatchReason { get; }
        public string FormattedSize { get; }
        public string FullHashTooltip { get; }
        public List<DuplicateFileItem> Files { get; } = [];

        public int KeptCount => Files.Count(f => f.IsKept);
        public string KeptCountLabel => KeptCount == 0
            ? "0 kept (all excluded)"
            : $"Keeping {KeptCount} of {Files.Count}";
        public string KeptCountBrush => KeptCount == 0 ? "#F87171" : "#94A3B8";

        public void NotifySelectionChanged()
        {
            OnPropertyChanged(nameof(KeptCount));
            OnPropertyChanged(nameof(KeptCountLabel));
            OnPropertyChanged(nameof(KeptCountBrush));
            _onChanged();
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private readonly List<DuplicateGroupItem> _groups = [];

    public HashSet<string> ConfirmedExcludedFullPaths { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool DeleteSelectedFromSource { get; private set; }
    public bool SendToRecycleBin => RecycleBinCheckBox.IsChecked == true;

    public DuplicatesWindow(IReadOnlyList<DuplicateGroup> groups, IReadOnlySet<string>? existingExcludedPaths = null)
    {
        InitializeComponent();

        bool hasExistingChoices = existingExcludedPaths is not null && existingExcludedPaths.Count > 0;
        int groupNumber = 1;

        foreach (var group in groups.OrderByDescending(g => g.SizeBytes * g.DuplicateFiles.Count))
        {
            var groupItem = new DuplicateGroupItem(groupNumber++, group, UpdateSummary);

            foreach (var file in group.AllFiles)
            {
                bool isKept = hasExistingChoices
                    ? !existingExcludedPaths!.Contains(file.FullPath)
                    : string.Equals(file.FullPath, group.KeptFile.FullPath, StringComparison.OrdinalIgnoreCase);

                groupItem.Files.Add(new DuplicateFileItem
                {
                    Group = groupItem,
                    File = file,
                    IsKept = isKept
                });
            }

            _groups.Add(groupItem);
        }

        GroupsItemsControl.ItemsSource = _groups;
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        int totalFiles = _groups.Sum(g => g.Files.Count);
        int uncheckedCount = _groups.Sum(g => g.Files.Count(f => !f.IsKept));
        long savedBytes = _groups.Sum(g => g.Files.Where(f => !f.IsKept).Sum(f => f.File.SizeBytes));

        SummaryText.Text = $"{_groups.Count:N0} group(s) · Keeping {totalFiles - uncheckedCount:N0}, removing {uncheckedCount:N0} ({ByteSizeFormatter.Format(savedBytes)} saved)";
        ExcludeOnlyButton.Content = uncheckedCount > 0
            ? $"Exclude Only ({uncheckedCount:N0})"
            : "Keep All Files";
        DeleteDuplicatesButton.IsEnabled = uncheckedCount > 0;
        DeleteDuplicatesButton.Content = uncheckedCount > 0
            ? $"Delete Duplicates ({uncheckedCount:N0})"
            : "Delete Duplicates (0)";
    }

    private void KeepOnlyThis_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DuplicateFileItem chosen })
        {
            foreach (var item in chosen.Group.Files)
                item.IsKept = ReferenceEquals(item, chosen);
        }
    }

    private void KeepAllInGroup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DuplicateGroupItem group })
        {
            foreach (var item in group.Files)
                item.IsKept = true;
        }
    }

    private void KeepShortest_Click(object sender, RoutedEventArgs e)
    {
        foreach (var group in _groups)
        {
            var best = group.Files
                .OrderBy(f => f.RelativePath.Length)
                .ThenBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
                .First();
            foreach (var item in group.Files)
                item.IsKept = ReferenceEquals(item, best);
        }
    }

    private void KeepNewest_Click(object sender, RoutedEventArgs e)
    {
        foreach (var group in _groups)
        {
            var best = group.Files
                .OrderByDescending(f => f.File.LastWriteTimeUtc)
                .ThenBy(f => f.RelativePath.Length)
                .First();
            foreach (var item in group.Files)
                item.IsKept = ReferenceEquals(item, best);
        }
    }

    private void KeepOldest_Click(object sender, RoutedEventArgs e)
    {
        foreach (var group in _groups)
        {
            var best = group.Files
                .OrderBy(f => f.File.LastWriteTimeUtc)
                .ThenBy(f => f.RelativePath.Length)
                .First();
            foreach (var item in group.Files)
                item.IsKept = ReferenceEquals(item, best);
        }
    }

    private void KeepAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var group in _groups)
        {
            foreach (var item in group.Files)
                item.IsKept = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void ExcludeOnly_Click(object sender, RoutedEventArgs e)
    {
        ConfirmedExcludedFullPaths = _groups
            .SelectMany(g => g.Files)
            .Where(f => !f.IsKept)
            .Select(f => f.FullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        DeleteSelectedFromSource = false;
        DialogResult = true;
        Close();
    }

    private void DeleteDuplicates_Click(object sender, RoutedEventArgs e)
    {
        var toDelete = _groups
            .SelectMany(g => g.Files)
            .Where(f => !f.IsKept)
            .ToList();

        if (toDelete.Count == 0)
            return;

        long totalBytes = toDelete.Sum(f => f.File.SizeBytes);
        int zeroKeptGroups = _groups.Count(g => g.KeptCount == 0);
        string actionText = SendToRecycleBin
            ? "move the following duplicate file(s) to the Recycle Bin"
            : "PERMANENTLY DELETE the following duplicate file(s) from disk";

        string message = $"Are you sure you want to {actionText}?\n\n" +
                         $"Files to delete: {toDelete.Count:N0}\n" +
                         $"Space freed: {ByteSizeFormatter.Format(totalBytes)}";

        if (zeroKeptGroups > 0)
        {
            message += $"\n\nWARNING: {zeroKeptGroups:N0} group(s) have 0 copies marked KEEP — deleting will remove ALL copies of those files!";
        }

        var confirm = MessageBox.Show(
            this,
            message,
            SendToRecycleBin ? "Confirm Move to Recycle Bin" : "Confirm Permanent Delete",
            MessageBoxButton.YesNo,
            zeroKeptGroups > 0 || !SendToRecycleBin ? MessageBoxImage.Warning : MessageBoxImage.Question,
            MessageBoxResult.No);

        if (confirm != MessageBoxResult.Yes)
            return;

        ConfirmedExcludedFullPaths = toDelete
            .Select(f => f.FullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        DeleteSelectedFromSource = true;
        DialogResult = true;
        Close();
    }
}
