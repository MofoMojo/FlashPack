using System.IO.Enumeration;
using System.Security.Cryptography;
using FlashPack.Core.Models;

namespace FlashPack.Core.Services;

public sealed class FileScannerService
{
    private const int PartialHashChunkSize = 4096;

    public async Task<ScanResult> ScanFilesAsync(
        string sourceFolder,
        bool includeSubfolders = true,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default,
        string? fileNameFilter = null)
    {
        if (string.IsNullOrWhiteSpace(sourceFolder))
            throw new ArgumentException("Source folder path is required.", nameof(sourceFolder));

        string normalizedRoot = Path.GetFullPath(sourceFolder);
        if (!Directory.Exists(normalizedRoot))
            throw new DirectoryNotFoundException($"Source folder does not exist: {normalizedRoot}");

        string[] filterPatterns = ParseFilterPatterns(fileNameFilter);
        string? normalizedFilter = filterPatterns.Length > 0 ? string.Join("; ", filterPatterns) : null;

        var warnings = new List<string>();
        var allFiles = new List<ScannedFile>();

        progress?.Report(new ScanProgress
        {
            Stage = "Enumerating files...",
            FilesProcessed = 0,
            TotalFiles = 0
        });

        await Task.Run(() => EnumerateFiles(normalizedRoot, normalizedRoot, includeSubfolders, filterPatterns, allFiles, warnings, progress, cancellationToken), cancellationToken);

        allFiles.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath));

        return new ScanResult
        {
            SourceFolder = normalizedRoot,
            FileNameFilter = normalizedFilter,
            AllFiles = allFiles,
            UniqueFiles = allFiles,
            DuplicateGroups = [],
            Warnings = warnings,
            TotalFilesFound = allFiles.Count,
            DuplicatesRemoved = 0
        };
    }

    public async Task<DuplicateScanResult> FindDuplicatesAsync(
        IReadOnlyList<ScannedFile> sourceFiles,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourceFiles);

        var warnings = new List<string>();
        var orderedFiles = sourceFiles.ToList();

        foreach (var file in orderedFiles)
            file.DuplicatePaths.Clear();

        // Sort deterministically so default kept file is the shortest/earliest canonical path
        orderedFiles.Sort((a, b) =>
        {
            int depthCompare = a.RelativePath.Length.CompareTo(b.RelativePath.Length);
            return depthCompare != 0
                ? depthCompare
                : StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath);
        });

        // Stage 1: Group by file size. Files with unique sizes cannot be duplicates.
        var sizeGroups = orderedFiles.GroupBy(f => f.SizeBytes).ToList();
        var uniqueFiles = new List<ScannedFile>(orderedFiles.Count);
        var duplicateGroups = new List<DuplicateGroup>();

        int candidatesToHash = sizeGroups.Where(g => g.Count() > 1).Sum(g => g.Count());
        int hashedCount = 0;

        foreach (var sizeGroup in sizeGroups)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var groupItems = sizeGroup.ToList();
            if (groupItems.Count == 1)
            {
                uniqueFiles.Add(groupItems[0]);
                continue;
            }

            // Stage 2a: Quick partial hash (first + last 4 KB) to avoid full-reading non-duplicates of same size
            var partialBuckets = new Dictionary<string, List<ScannedFile>>(StringComparer.Ordinal);
            foreach (var file in groupItems)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    string partialHash = await ComputePartialHashAsync(file.FullPath, file.SizeBytes, cancellationToken);
                    if (!partialBuckets.TryGetValue(partialHash, out var bucket))
                    {
                        bucket = [];
                        partialBuckets[partialHash] = bucket;
                    }
                    bucket.Add(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    warnings.Add($"Could not read '{file.RelativePath}' for deduplication: {ex.Message}");
                    uniqueFiles.Add(file);
                }
            }

            // Stage 2b: Full SHA-256 hash only for files that share both size AND partial hash
            foreach (var bucket in partialBuckets.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (bucket.Count == 1)
                {
                    hashedCount++;
                    uniqueFiles.Add(bucket[0]);
                    continue;
                }

                var fullHashBuckets = new Dictionary<string, List<ScannedFile>>(StringComparer.Ordinal);
                foreach (var file in bucket)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    hashedCount++;
                    progress?.Report(new ScanProgress
                    {
                        Stage = "Finding duplicates...",
                        FilesProcessed = hashedCount,
                        TotalFiles = candidatesToHash,
                        CurrentFile = file.RelativePath
                    });

                    try
                    {
                        string fullHash = await ComputeFullSha256Async(file.FullPath, cancellationToken);
                        file.ContentHash = fullHash;
                        if (!fullHashBuckets.TryGetValue(fullHash, out var hashBucket))
                        {
                            hashBucket = [];
                            fullHashBuckets[fullHash] = hashBucket;
                        }
                        hashBucket.Add(file);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        warnings.Add($"Could not hash '{file.RelativePath}': {ex.Message}");
                        uniqueFiles.Add(file);
                    }
                }

                foreach (var (hash, duplicates) in fullHashBuckets)
                {
                    var keeper = duplicates[0];
                    if (duplicates.Count > 1)
                    {
                        var duplicateFiles = new List<ScannedFile>(duplicates.Count - 1);
                        for (int i = 1; i < duplicates.Count; i++)
                        {
                            keeper.DuplicatePaths.Add(duplicates[i].RelativePath);
                            duplicateFiles.Add(duplicates[i]);
                        }

                        duplicateGroups.Add(new DuplicateGroup
                        {
                            ContentHash = hash,
                            SizeBytes = keeper.SizeBytes,
                            KeptFile = keeper,
                            DuplicateFiles = duplicateFiles
                        });
                    }

                    uniqueFiles.Add(keeper);
                }
            }
        }

        uniqueFiles.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath));

        return new DuplicateScanResult
        {
            UniqueFiles = uniqueFiles,
            DuplicateGroups = duplicateGroups,
            Warnings = warnings
        };
    }

    public async Task<ScanResult> ScanAndDeduplicateAsync(
        string sourceFolder,
        bool includeSubfolders = true,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default,
        string? fileNameFilter = null)
    {
        var scan = await ScanFilesAsync(sourceFolder, includeSubfolders, progress, cancellationToken, fileNameFilter);
        var dedupe = await FindDuplicatesAsync(scan.AllFiles, progress, cancellationToken);

        var combinedWarnings = new List<string>(scan.Warnings.Count + dedupe.Warnings.Count);
        combinedWarnings.AddRange(scan.Warnings);
        combinedWarnings.AddRange(dedupe.Warnings);

        return new ScanResult
        {
            SourceFolder = scan.SourceFolder,
            FileNameFilter = scan.FileNameFilter,
            AllFiles = scan.AllFiles,
            UniqueFiles = dedupe.UniqueFiles,
            DuplicateGroups = dedupe.DuplicateGroups,
            Warnings = combinedWarnings,
            TotalFilesFound = scan.TotalFilesFound,
            DuplicatesRemoved = dedupe.DuplicatesFound
        };
    }

    public static string[] ParseFilterPatterns(string? fileNameFilter)
    {
        if (string.IsNullOrWhiteSpace(fileNameFilter))
            return [];

        var patterns = fileNameFilter
            .Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (patterns.Any(p => p is "*" or "*.*"))
            return [];

        return patterns;
    }

    public static bool MatchesFilter(string fileName, string[] filterPatterns)
    {
        if (filterPatterns.Length == 0)
            return true;

        foreach (string pattern in filterPatterns)
        {
            if (FileSystemName.MatchesSimpleExpression(pattern, fileName, ignoreCase: true))
                return true;
        }

        return false;
    }

    private static void EnumerateFiles(
        string rootFolder,
        string currentFolder,
        bool includeSubfolders,
        string[] filterPatterns,
        List<ScannedFile> results,
        List<string> warnings,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(currentFolder);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            warnings.Add($"Skipped folder '{currentFolder}': {ex.Message}");
            return;
        }

        foreach (string filePath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                string fileName = Path.GetFileName(filePath);
                if (!MatchesFilter(fileName, filterPatterns))
                    continue;

                var info = new FileInfo(filePath);
                if (!info.Exists)
                    continue;

                string relativePath = Path.GetRelativePath(rootFolder, filePath);
                string relativeFolder = Path.GetDirectoryName(relativePath) ?? string.Empty;
                string ext = info.Extension;

                results.Add(new ScannedFile
                {
                    FullPath = info.FullName,
                    RelativePath = relativePath,
                    FileName = info.Name,
                    RelativeFolder = string.IsNullOrEmpty(relativeFolder) ? "(Root)" : relativeFolder,
                    Extension = string.IsNullOrEmpty(ext) ? "(No Ext)" : ext.ToLowerInvariant(),
                    SizeBytes = info.Length,
                    LastWriteTimeUtc = info.LastWriteTimeUtc
                });

                if (results.Count % 100 == 0)
                {
                    progress?.Report(new ScanProgress
                    {
                        Stage = "Enumerating files...",
                        FilesProcessed = results.Count,
                        TotalFiles = 0,
                        CurrentFile = relativePath
                    });
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                warnings.Add($"Skipped file '{filePath}': {ex.Message}");
            }
        }

        if (!includeSubfolders)
            return;

        IEnumerable<string> subdirs;
        try
        {
            subdirs = Directory.EnumerateDirectories(currentFolder);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            warnings.Add($"Could not list subfolders in '{currentFolder}': {ex.Message}");
            return;
        }

        foreach (string subdir in subdirs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var dirInfo = new DirectoryInfo(subdir);
                // Avoid infinite loops from directory symlinks / junctions
                if ((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
            }
            catch
            {
                continue;
            }

            EnumerateFiles(rootFolder, subdir, true, filterPatterns, results, warnings, progress, cancellationToken);
        }
    }

    private static async Task<string> ComputePartialHashAsync(string filePath, long fileSize, CancellationToken cancellationToken)
    {
        if (fileSize == 0)
            return "EMPTY";

        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, useAsync: true);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        byte[] buffer = new byte[PartialHashChunkSize];
        int firstRead = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(PartialHashChunkSize, fileSize)), cancellationToken);
        sha.AppendData(buffer, 0, firstRead);

        if (fileSize > PartialHashChunkSize)
        {
            long tailOffset = Math.Max(PartialHashChunkSize, fileSize - PartialHashChunkSize);
            stream.Seek(tailOffset, SeekOrigin.Begin);
            int lastRead = await stream.ReadAsync(buffer.AsMemory(0, PartialHashChunkSize), cancellationToken);
            sha.AppendData(buffer, 0, lastRead);
        }

        return Convert.ToHexString(sha.GetHashAndReset());
    }

    private static async Task<string> ComputeFullSha256Async(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash);
    }
}
