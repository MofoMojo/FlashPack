namespace FlashPack.Core.Models;

public sealed class ScannedFile
{
    public required string FullPath { get; init; }
    public required string RelativePath { get; init; }
    public required string FileName { get; init; }
    public required string RelativeFolder { get; init; }
    public required string Extension { get; init; }
    public required long SizeBytes { get; init; }
    public DateTime LastWriteTimeUtc { get; init; }
    public string? ContentHash { get; set; }
    public List<string> DuplicatePaths { get; } = [];
    public int DuplicateCount => DuplicatePaths.Count;
}
