using System.Diagnostics;
using FlashPack.Core.Models;

namespace FlashPack.Core.Services;

public sealed class FileCopyService
{
    private const int CopyBufferSize = 1024 * 1024;
    private const long ProgressReportIntervalMs = 100;

    public Task<CopyResult> CopyPlanAsync(
        PackingPlan plan,
        CopyOptions options,
        IProgress<CopyProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(options);

        if (!plan.IsValid)
            throw new InvalidOperationException(plan.ErrorMessage ?? "Cannot copy an invalid packing plan.");

        if (string.IsNullOrWhiteSpace(options.DestinationFolder))
            throw new ArgumentException("Destination folder is required.", nameof(options));

        return Task.Run(() => CopyPlanCoreAsync(plan, options, progress, cancellationToken), cancellationToken);
    }

    private static async Task<CopyResult> CopyPlanCoreAsync(
        PackingPlan plan,
        CopyOptions options,
        IProgress<CopyProgress>? progress,
        CancellationToken cancellationToken)
    {
        string destRoot = Path.GetFullPath(options.DestinationFolder);
        Directory.CreateDirectory(destRoot);

        int totalFiles = plan.SelectedFiles.Count;
        long totalBytes = plan.TotalSelectedBytes;

        int filesCopied = 0;
        int filesSkipped = 0;
        int filesFailed = 0;
        long bytesCopied = 0;
        long actualBytesTransferred = 0;
        bool wasCancelled = false;
        var errors = new List<string>();
        var claimedDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        byte[] buffer = new byte[CopyBufferSize];
        var totalStopwatch = Stopwatch.StartNew();
        long lastReportMs = -ProgressReportIntervalMs;

        void ReportProgress(
            int currentFileNum,
            int completedCount,
            string currentFile,
            long currentFileBytes,
            long currentFileTotal,
            bool force = false)
        {
            if (progress is null)
                return;

            long nowMs = totalStopwatch.ElapsedMilliseconds;
            if (!force && (nowMs - lastReportMs) < ProgressReportIntervalMs)
                return;

            lastReportMs = nowMs;
            double elapsedSeconds = totalStopwatch.Elapsed.TotalSeconds;
            double speed = elapsedSeconds > 0.05 ? actualBytesTransferred / elapsedSeconds : 0;

            progress.Report(new CopyProgress
            {
                CurrentFileNumber = currentFileNum,
                FilesCompleted = completedCount,
                FilesFailed = filesFailed,
                TotalFiles = totalFiles,
                BytesCopied = bytesCopied,
                TotalBytes = totalBytes,
                CurrentFileBytesCopied = currentFileBytes,
                CurrentFileTotalBytes = currentFileTotal,
                BytesPerSecond = speed,
                CurrentFile = currentFile
            });
        }

        for (int i = 0; i < totalFiles; i++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                wasCancelled = true;
                break;
            }

            var planned = plan.SelectedFiles[i];
            var sourceFile = planned.File;
            int fileNumber = i + 1;

            string targetPath = ResolveTargetPath(destRoot, sourceFile, options, claimedDestinations);

            if (string.Equals(Path.GetFullPath(sourceFile.FullPath), Path.GetFullPath(targetPath), StringComparison.OrdinalIgnoreCase))
            {
                filesSkipped++;
                ReportProgress(fileNumber, i + 1, $"Skipped (same path): {sourceFile.RelativePath}", sourceFile.SizeBytes, sourceFile.SizeBytes, force: true);
                continue;
            }

            if (File.Exists(targetPath) && options.ConflictResolution == ConflictResolution.SkipExisting)
            {
                filesSkipped++;
                bytesCopied += sourceFile.SizeBytes;
                ReportProgress(fileNumber, i + 1, $"Skipped (exists): {sourceFile.RelativePath}", sourceFile.SizeBytes, sourceFile.SizeBytes, force: true);
                continue;
            }

            ReportProgress(fileNumber, i, sourceFile.RelativePath, 0, sourceFile.SizeBytes, force: true);

            try
            {
                string? targetDir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(targetDir))
                    Directory.CreateDirectory(targetDir);

                long fileBytesWritten = 0;
                await using (var srcStream = new FileStream(sourceFile.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.SequentialScan | FileOptions.Asynchronous))
                await using (var dstStream = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None, CopyBufferSize, FileOptions.Asynchronous))
                {
                    int read;
                    while ((read = await srcStream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        await dstStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        fileBytesWritten += read;
                        bytesCopied += read;
                        actualBytesTransferred += read;

                        ReportProgress(fileNumber, i, sourceFile.RelativePath, fileBytesWritten, sourceFile.SizeBytes);
                    }
                }

                // Preserve last write timestamp on copied file
                try
                {
                    File.SetLastWriteTimeUtc(targetPath, sourceFile.LastWriteTimeUtc);
                }
                catch
                {
                    // Non-fatal if destination filesystem restricts timestamp updates
                }

                filesCopied++;
                ReportProgress(fileNumber, i + 1, sourceFile.RelativePath, sourceFile.SizeBytes, sourceFile.SizeBytes, force: true);
            }
            catch (OperationCanceledException)
            {
                // Clean up partial file on cancel
                try { if (File.Exists(targetPath)) File.Delete(targetPath); } catch { }
                wasCancelled = true;
                break;
            }
            catch (Exception ex)
            {
                try { if (File.Exists(targetPath)) File.Delete(targetPath); } catch { }
                filesFailed++;
                errors.Add($"{sourceFile.RelativePath}: {ex.Message}");
                ReportProgress(fileNumber, i + 1, $"Failed: {sourceFile.RelativePath} ({ex.Message})", 0, sourceFile.SizeBytes, force: true);
            }
        }

        return new CopyResult
        {
            FilesCopied = filesCopied,
            FilesSkipped = filesSkipped,
            FilesFailed = filesFailed,
            BytesCopied = bytesCopied,
            WasCancelled = wasCancelled,
            Errors = errors
        };
    }

    private static string ResolveTargetPath(
        string destRoot,
        ScannedFile sourceFile,
        CopyOptions options,
        HashSet<string> claimedDestinations)
    {
        string basePath = options.Layout == DestinationLayout.PreserveFolderStructure
            ? Path.Combine(destRoot, sourceFile.RelativePath)
            : Path.Combine(destRoot, sourceFile.FileName);

        bool mustDisambiguate =
            claimedDestinations.Contains(basePath) ||
            (options.ConflictResolution == ConflictResolution.AutoRename && File.Exists(basePath));

        if (!mustDisambiguate)
        {
            claimedDestinations.Add(basePath);
            return basePath;
        }

        string dir = Path.GetDirectoryName(basePath) ?? destRoot;
        string nameWithoutExt = Path.GetFileNameWithoutExtension(basePath);
        string ext = Path.GetExtension(basePath);

        int suffix = 1;
        while (true)
        {
            string candidate = Path.Combine(dir, $"{nameWithoutExt} ({suffix}){ext}");
            bool taken = claimedDestinations.Contains(candidate) ||
                         (options.ConflictResolution == ConflictResolution.AutoRename && File.Exists(candidate));
            if (!taken)
            {
                claimedDestinations.Add(candidate);
                return candidate;
            }
            suffix++;
        }
    }
}
