using FlashPack.Core.Models;
using FlashPack.Core.Services;

namespace FlashPack.Tests;

public sealed class FileCopyServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "FlashPack_CopyTests_" + Guid.NewGuid().ToString("N"));

    public FileCopyServiceTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    [Fact]
    public async Task CopyPlan_PreservesFolderStructure()
    {
        string src = Path.Combine(_tempRoot, "src");
        string dst = Path.Combine(_tempRoot, "dst");
        Directory.CreateDirectory(Path.Combine(src, "alpha"));
        string filePath = Path.Combine(src, "alpha", "note.txt");
        await File.WriteAllTextAsync(filePath, "structured content");

        var scanned = new ScannedFile
        {
            FullPath = filePath,
            RelativePath = Path.Combine("alpha", "note.txt"),
            FileName = "note.txt",
            RelativeFolder = "alpha",
            Extension = ".txt",
            SizeBytes = new FileInfo(filePath).Length,
            LastWriteTimeUtc = File.GetLastWriteTimeUtc(filePath)
        };

        var plan = new PackingPlan
        {
            SelectedFiles = [new PlannedFile { File = scanned, Reason = SelectionReason.MustInclude }],
            BudgetBytes = 10_000,
            MustIncludeBytes = scanned.SizeBytes,
            TotalSelectedBytes = scanned.SizeBytes,
            DistinctFolders = 1,
            DistinctExtensions = 1,
            Warnings = []
        };

        var copier = new FileCopyService();
        var result = await copier.CopyPlanAsync(plan, new CopyOptions
        {
            DestinationFolder = dst,
            Layout = DestinationLayout.PreserveFolderStructure
        });

        Assert.Equal(1, result.FilesCopied);
        Assert.Equal(0, result.FilesFailed);
        Assert.True(File.Exists(Path.Combine(dst, "alpha", "note.txt")));
    }

    [Fact]
    public async Task CopyPlan_FlattensAndAutoRenamesCollisions()
    {
        string src = Path.Combine(_tempRoot, "src");
        string dst = Path.Combine(_tempRoot, "dst");
        Directory.CreateDirectory(Path.Combine(src, "a"));
        Directory.CreateDirectory(Path.Combine(src, "b"));

        string f1 = Path.Combine(src, "a", "same.txt");
        string f2 = Path.Combine(src, "b", "same.txt");
        await File.WriteAllTextAsync(f1, "first");
        await File.WriteAllTextAsync(f2, "second");

        var s1 = new ScannedFile
        {
            FullPath = f1,
            RelativePath = Path.Combine("a", "same.txt"),
            FileName = "same.txt",
            RelativeFolder = "a",
            Extension = ".txt",
            SizeBytes = 5
        };
        var s2 = new ScannedFile
        {
            FullPath = f2,
            RelativePath = Path.Combine("b", "same.txt"),
            FileName = "same.txt",
            RelativeFolder = "b",
            Extension = ".txt",
            SizeBytes = 6
        };

        var plan = new PackingPlan
        {
            SelectedFiles =
            [
                new PlannedFile { File = s1, Reason = SelectionReason.AssortmentRandom },
                new PlannedFile { File = s2, Reason = SelectionReason.AssortmentRandom }
            ],
            BudgetBytes = 1000,
            MustIncludeBytes = 0,
            TotalSelectedBytes = 11,
            DistinctFolders = 2,
            DistinctExtensions = 1,
            Warnings = []
        };

        var copier = new FileCopyService();
        var result = await copier.CopyPlanAsync(plan, new CopyOptions
        {
            DestinationFolder = dst,
            Layout = DestinationLayout.FlattenToDestination
        });

        Assert.Equal(2, result.FilesCopied);
        Assert.True(File.Exists(Path.Combine(dst, "same.txt")));
        Assert.True(File.Exists(Path.Combine(dst, "same (1).txt")));
        Assert.Empty(Directory.GetDirectories(dst));
    }

    [Fact]
    public async Task CopyPlan_FlattensDeeplyNestedAndRootFilesIntoDestinationRoot()
    {
        string src = Path.Combine(_tempRoot, "src");
        string dst = Path.Combine(_tempRoot, "dst");
        string deepDir = Path.Combine(src, "level1", "level2", "level3");
        Directory.CreateDirectory(deepDir);

        string rootFile = Path.Combine(src, "root.txt");
        string deepFile = Path.Combine(deepDir, "deep.txt");
        await File.WriteAllTextAsync(rootFile, "root");
        await File.WriteAllTextAsync(deepFile, "deep");

        var sRoot = new ScannedFile
        {
            FullPath = rootFile,
            RelativePath = "root.txt",
            FileName = "root.txt",
            RelativeFolder = "(Root)",
            Extension = ".txt",
            SizeBytes = 4
        };
        var sDeep = new ScannedFile
        {
            FullPath = deepFile,
            RelativePath = Path.Combine("level1", "level2", "level3", "deep.txt"),
            FileName = "deep.txt",
            RelativeFolder = Path.Combine("level1", "level2", "level3"),
            Extension = ".txt",
            SizeBytes = 4
        };

        var plan = new PackingPlan
        {
            SelectedFiles =
            [
                new PlannedFile { File = sRoot, Reason = SelectionReason.MustInclude },
                new PlannedFile { File = sDeep, Reason = SelectionReason.AssortmentRandom }
            ],
            BudgetBytes = 1000,
            MustIncludeBytes = 4,
            TotalSelectedBytes = 8,
            DistinctFolders = 2,
            DistinctExtensions = 1,
            Warnings = []
        };

        var copier = new FileCopyService();
        var result = await copier.CopyPlanAsync(plan, new CopyOptions
        {
            DestinationFolder = dst,
            Layout = DestinationLayout.FlattenToDestination
        });

        Assert.Equal(2, result.FilesCopied);
        Assert.True(File.Exists(Path.Combine(dst, "root.txt")));
        Assert.True(File.Exists(Path.Combine(dst, "deep.txt")));
        Assert.Empty(Directory.GetDirectories(dst));
    }
}
