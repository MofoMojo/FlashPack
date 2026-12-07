namespace FlashPack.Core.Models;

public sealed class DuplicateGroup
{
    public required string ContentHash { get; init; }
    public required long SizeBytes { get; init; }
    public required ScannedFile KeptFile { get; init; }
    public required IReadOnlyList<ScannedFile> DuplicateFiles { get; init; }
    public IReadOnlyList<ScannedFile> AllFiles => [KeptFile, .. DuplicateFiles];
    public IReadOnlyList<string> SkippedPaths => DuplicateFiles.Select(f => f.RelativePath).ToList();

    public string ShortHash => ContentHash.Length >= 12 ? ContentHash[..12] : ContentHash;

    public string MatchReason => SizeBytes == 0
        ? "Empty files (0 bytes)"
        : $"Identical SHA-256 ({ShortHash}…) · {SizeBytes:N0} bytes";
}

public sealed class DuplicateScanResult
{
    public required IReadOnlyList<ScannedFile> UniqueFiles { get; init; }
    public required IReadOnlyList<DuplicateGroup> DuplicateGroups { get; init; }
    public required IReadOnlyList<string> Warnings { get; init; }
    public int DuplicatesFound => DuplicateGroups.Sum(g => g.DuplicateFiles.Count);
    public long DuplicateBytesSaved => DuplicateGroups.Sum(g => g.SizeBytes * g.DuplicateFiles.Count);
}

public sealed class ScanProgress
{
    public required string Stage { get; init; }
    public int FilesProcessed { get; init; }
    public int TotalFiles { get; init; }
    public string? CurrentFile { get; init; }
}

public sealed class ScanResult
{
    public required string SourceFolder { get; init; }
    public string? FileNameFilter { get; init; }
    public required IReadOnlyList<ScannedFile> AllFiles { get; init; }
    public required IReadOnlyList<ScannedFile> UniqueFiles { get; init; }
    public required IReadOnlyList<DuplicateGroup> DuplicateGroups { get; init; }
    public required IReadOnlyList<string> Warnings { get; init; }
    public int TotalFilesFound { get; init; }
    public int DuplicatesRemoved { get; init; }
    public long TotalUniqueBytes => UniqueFiles.Sum(f => f.SizeBytes);
    public long DuplicateBytesSaved => DuplicateGroups.Sum(g => g.SizeBytes * g.DuplicateFiles.Count);
}
