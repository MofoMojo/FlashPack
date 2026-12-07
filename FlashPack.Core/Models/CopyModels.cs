namespace FlashPack.Core.Models;

public enum DestinationLayout
{
    PreserveFolderStructure,
    FlattenToDestination
}

public enum ConflictResolution
{
    SkipExisting,
    Overwrite,
    AutoRename
}

public sealed class CopyOptions
{
    public required string DestinationFolder { get; init; }
    public DestinationLayout Layout { get; init; } = DestinationLayout.PreserveFolderStructure;
    public ConflictResolution ConflictResolution { get; init; } = ConflictResolution.SkipExisting;
}

public sealed class CopyProgress
{
    public int CurrentFileNumber { get; init; }
    public int FilesCompleted { get; init; }
    public int FilesFailed { get; init; }
    public int TotalFiles { get; init; }
    public long BytesCopied { get; init; }
    public long TotalBytes { get; init; }
    public long CurrentFileBytesCopied { get; init; }
    public long CurrentFileTotalBytes { get; init; }
    public double BytesPerSecond { get; init; }
    public string? CurrentFile { get; init; }
    public double PercentComplete => TotalBytes <= 0
        ? (TotalFiles <= 0 ? 0 : (double)FilesCompleted / TotalFiles * 100.0)
        : Math.Min(100.0, (double)BytesCopied / TotalBytes * 100.0);
    public double CurrentFilePercent => CurrentFileTotalBytes <= 0
        ? 100.0
        : Math.Min(100.0, (double)CurrentFileBytesCopied / CurrentFileTotalBytes * 100.0);

    public TimeSpan? EstimatedRemaining
    {
        get
        {
            long remainingBytes = TotalBytes - BytesCopied;
            if (remainingBytes <= 0)
                return TimeSpan.Zero;
            if (BytesPerSecond <= 1)
                return null;
            double seconds = remainingBytes / BytesPerSecond;
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds > TimeSpan.FromDays(99).TotalSeconds)
                return null;
            return TimeSpan.FromSeconds(seconds);
        }
    }
}

public sealed class CopyResult
{
    public int FilesCopied { get; init; }
    public int FilesSkipped { get; init; }
    public int FilesFailed { get; init; }
    public long BytesCopied { get; init; }
    public bool WasCancelled { get; init; }
    public required IReadOnlyList<string> Errors { get; init; }
}
