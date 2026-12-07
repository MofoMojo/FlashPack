using FlashPack.Core.Models;
using FlashPack.Core.Services;

namespace FlashPack.Tests;

public sealed class SpaceOptimizerServiceTests
{
    private static ScannedFile MakeFile(string folder, string name, string ext, long size) => new()
    {
        FullPath = Path.Combine(@"C:\Source", folder, name + ext),
        RelativePath = Path.Combine(folder, name + ext),
        FileName = name + ext,
        RelativeFolder = folder,
        Extension = ext,
        SizeBytes = size
    };

    [Fact]
    public void BuildPlan_AlwaysIncludesMustIncludeFiles()
    {
        var must1 = MakeFile("Docs", "important", ".pdf", 300);
        var must2 = MakeFile("Photos", "favorite", ".jpg", 400);
        var files = new List<ScannedFile>
        {
            must1,
            must2,
            MakeFile("Music", "track1", ".mp3", 250),
            MakeFile("Music", "track2", ".mp3", 250),
            MakeFile("Video", "clip", ".mp4", 600)
        };

        var optimizer = new SpaceOptimizerService();
        var plan = optimizer.BuildPlan(
            files,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { must1.FullPath, must2.FullPath },
            new PackingOptions { AvailableBytes = 1000, RandomSeed = 42 });

        Assert.True(plan.IsValid);
        Assert.Contains(plan.SelectedFiles, p => p.File.FullPath == must1.FullPath && p.Reason == SelectionReason.MustInclude);
        Assert.Contains(plan.SelectedFiles, p => p.File.FullPath == must2.FullPath && p.Reason == SelectionReason.MustInclude);
        Assert.True(plan.TotalSelectedBytes <= 1000);
        Assert.Equal(950, plan.TotalSelectedBytes); // 300 + 400 + 250
    }

    [Fact]
    public void BuildPlan_ReturnsInvalidWhenMustIncludeExceedsBudget()
    {
        var must = MakeFile("Video", "huge", ".mkv", 5000);
        var optimizer = new SpaceOptimizerService();

        var plan = optimizer.BuildPlan(
            [must],
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { must.FullPath },
            new PackingOptions { AvailableBytes = 2000, ReserveBytes = 500 });

        Assert.False(plan.IsValid);
        Assert.NotNull(plan.ErrorMessage);
        Assert.Contains("exceeds", plan.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildPlan_OptimizesSpaceAndGetsAssortmentAcrossFoldersAndTypes()
    {
        var files = new List<ScannedFile>();
        string[] folders = ["FolderA", "FolderB", "FolderC", "FolderD"];
        string[] exts = [".mp3", ".jpg", ".txt", ".pdf"];
        var rng = new Random(123);

        for (int i = 0; i < 80; i++)
        {
            string folder = folders[i % folders.Length];
            string ext = exts[(i / folders.Length) % exts.Length];
            long size = rng.Next(100, 1200);
            files.Add(MakeFile(folder, $"file_{i}", ext, size));
        }

        var optimizer = new SpaceOptimizerService();
        var plan = optimizer.BuildPlan(
            files,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            new PackingOptions
            {
                AvailableBytes = 10_000,
                ReserveBytes = 0,
                AssortmentStrategy = AssortmentStrategy.BalancedFolderAndType,
                OptimizationTrials = 24,
                RandomSeed = 99
            });

        Assert.True(plan.IsValid);
        Assert.True(plan.TotalSelectedBytes <= 10_000);
        Assert.True(plan.UtilizationPercent >= 98.0, $"Expected >=98% utilization, got {plan.UtilizationPercent:0.00}%");
        Assert.Equal(4, plan.DistinctFolders);
        Assert.Equal(4, plan.DistinctExtensions);
    }

    [Fact]
    public void BuildPlan_RespectsReserveAndMaxCap()
    {
        var files = Enumerable.Range(1, 20)
            .Select(i => MakeFile("Root", $"f{i}", ".bin", 100))
            .ToList();

        var optimizer = new SpaceOptimizerService();
        var plan = optimizer.BuildPlan(
            files,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            new PackingOptions
            {
                AvailableBytes = 5000,
                ReserveBytes = 1000,
                MaxTargetBytes = 750,
                RandomSeed = 7
            });

        Assert.True(plan.IsValid);
        Assert.Equal(750, plan.BudgetBytes);
        Assert.Equal(700, plan.TotalSelectedBytes);
        Assert.Equal(7, plan.SelectedFiles.Count);
    }
}
