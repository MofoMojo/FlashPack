using FlashPack.Core.Services;

namespace FlashPack.Tests;

public sealed class FileScannerServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "FlashPack_ScanTests_" + Guid.NewGuid().ToString("N"));

    public FileScannerServiceTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    [Fact]
    public async Task ScanAndDeduplicate_RemovesExactDuplicatesAcrossSubfolders()
    {
        byte[] sharedContent = Enumerable.Range(0, 1024).Select(i => (byte)(i % 251)).ToArray();
        string sub = Path.Combine(_tempRoot, "sub");
        Directory.CreateDirectory(sub);

        await File.WriteAllBytesAsync(Path.Combine(_tempRoot, "a.bin"), sharedContent);
        await File.WriteAllBytesAsync(Path.Combine(sub, "copy_of_a.bin"), sharedContent);
        await File.WriteAllTextAsync(Path.Combine(sub, "unique.txt"), "hello flashpack");

        var scanner = new FileScannerService();
        var result = await scanner.ScanAndDeduplicateAsync(_tempRoot, includeSubfolders: true);

        Assert.Equal(3, result.TotalFilesFound);
        Assert.Equal(3, result.AllFiles.Count);
        Assert.Equal(1, result.DuplicatesRemoved);
        Assert.Equal(2, result.UniqueFiles.Count);
        Assert.Single(result.DuplicateGroups);
        Assert.Equal("a.bin", result.DuplicateGroups[0].KeptFile.RelativePath);
        Assert.Single(result.DuplicateGroups[0].DuplicateFiles);
        Assert.Contains("SHA-256", result.DuplicateGroups[0].MatchReason);
        Assert.Contains(Path.Combine("sub", "copy_of_a.bin"), result.DuplicateGroups[0].SkippedPaths);
    }

    [Fact]
    public async Task ScanAndDeduplicate_DoesNotCollapseSameSizeDifferentMiddleBytes()
    {
        // > 8KB so partial hash (first + last 4KB) matches, forcing full SHA-256 verification
        byte[] file1 = new byte[12_000];
        byte[] file2 = new byte[12_000];
        Array.Fill(file1, (byte)0x55);
        Array.Fill(file2, (byte)0x55);
        file2[6_000] = 0x99; // differ only in the middle

        await File.WriteAllBytesAsync(Path.Combine(_tempRoot, "f1.dat"), file1);
        await File.WriteAllBytesAsync(Path.Combine(_tempRoot, "f2.dat"), file2);

        var scanner = new FileScannerService();
        var result = await scanner.ScanAndDeduplicateAsync(_tempRoot, includeSubfolders: true);

        Assert.Equal(2, result.TotalFilesFound);
        Assert.Equal(0, result.DuplicatesRemoved);
        Assert.Equal(2, result.UniqueFiles.Count);
    }

    [Fact]
    public async Task ScanAndDeduplicate_RespectsIncludeSubfoldersFalse()
    {
        string sub = Path.Combine(_tempRoot, "nested");
        Directory.CreateDirectory(sub);

        await File.WriteAllTextAsync(Path.Combine(_tempRoot, "root.txt"), "root");
        await File.WriteAllTextAsync(Path.Combine(sub, "nested.txt"), "nested");

        var scanner = new FileScannerService();
        var result = await scanner.ScanAndDeduplicateAsync(_tempRoot, includeSubfolders: false);

        Assert.Single(result.UniqueFiles);
        Assert.Equal("root.txt", result.UniqueFiles[0].FileName);
    }

    [Fact]
    public async Task ScanFilesThenFindDuplicates_SeparatesScanningFromDeduplication()
    {
        byte[] payload = "duplicate payload bytes"u8.ToArray();
        string sub = Path.Combine(_tempRoot, "archive");
        Directory.CreateDirectory(sub);

        await File.WriteAllBytesAsync(Path.Combine(_tempRoot, "one.txt"), payload);
        await File.WriteAllBytesAsync(Path.Combine(sub, "two.txt"), payload);

        var scanner = new FileScannerService();
        var scan = await scanner.ScanFilesAsync(_tempRoot, includeSubfolders: true);

        Assert.Equal(2, scan.AllFiles.Count);
        Assert.Empty(scan.DuplicateGroups);
        Assert.Equal(0, scan.DuplicatesRemoved);

        var dedupe = await scanner.FindDuplicatesAsync(scan.AllFiles);

        Assert.Single(dedupe.DuplicateGroups);
        Assert.Equal(2, dedupe.DuplicateGroups[0].AllFiles.Count);
        Assert.Equal(1, dedupe.DuplicatesFound);
    }

    [Fact]
    public async Task DuplicateCleanupService_DeletesSelectedDuplicateAndLeavesKeptCopy()
    {
        byte[] payload = "identical file content"u8.ToArray();
        string keptPath = Path.Combine(_tempRoot, "keep_me.txt");
        string dupPath = Path.Combine(_tempRoot, "delete_me.txt");

        await File.WriteAllBytesAsync(keptPath, payload);
        await File.WriteAllBytesAsync(dupPath, payload);

        var cleanup = new DuplicateCleanupService();
        var result = await cleanup.DeleteFilesAsync([dupPath], sendToRecycleBin: false);

        Assert.Equal(1, result.FilesDeleted);
        Assert.Equal(payload.Length, result.BytesFreed);
        Assert.Empty(result.Errors);
        Assert.True(File.Exists(keptPath));
        Assert.False(File.Exists(dupPath));

        var scanner = new FileScannerService();
        var rescan = await scanner.ScanAndDeduplicateAsync(_tempRoot);
        Assert.Empty(rescan.DuplicateGroups);
        Assert.Single(rescan.AllFiles);
    }

    [Fact]
    public async Task ScanFiles_AppliesWildcardFileNameFilter()
    {
        string sub = Path.Combine(_tempRoot, "clips");
        Directory.CreateDirectory(sub);

        await File.WriteAllTextAsync(Path.Combine(_tempRoot, "movie.mp4"), "video1");
        await File.WriteAllTextAsync(Path.Combine(sub, "CLIP_1.MP4"), "video2");
        await File.WriteAllTextAsync(Path.Combine(sub, "bonus.mkv"), "video3");
        await File.WriteAllTextAsync(Path.Combine(_tempRoot, "readme.txt"), "text");

        var scanner = new FileScannerService();

        var mp4Only = await scanner.ScanFilesAsync(_tempRoot, includeSubfolders: true, fileNameFilter: "*.mp4");
        Assert.Equal(2, mp4Only.AllFiles.Count);
        Assert.All(mp4Only.AllFiles, f => Assert.Equal(".mp4", f.Extension));

        var multiPattern = await scanner.ScanFilesAsync(_tempRoot, includeSubfolders: true, fileNameFilter: "*.mp4; *.mkv");
        Assert.Equal(3, multiPattern.AllFiles.Count);
        Assert.DoesNotContain(multiPattern.AllFiles, f => f.Extension == ".txt");

        var questionMark = await scanner.ScanFilesAsync(_tempRoot, includeSubfolders: true, fileNameFilter: "clip_?.mp4");
        Assert.Single(questionMark.AllFiles);
        Assert.Equal("CLIP_1.MP4", questionMark.AllFiles[0].FileName);
    }
}
