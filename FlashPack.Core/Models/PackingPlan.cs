namespace FlashPack.Core.Models;

public enum SelectionReason
{
    MustInclude,
    AssortmentRandom,
    SpaceOptimizerFill
}

public sealed class PlannedFile
{
    public required ScannedFile File { get; init; }
    public required SelectionReason Reason { get; init; }
}

public sealed class PackingPlan
{
    public required IReadOnlyList<PlannedFile> SelectedFiles { get; init; }
    public required long BudgetBytes { get; init; }
    public required long MustIncludeBytes { get; init; }
    public required long TotalSelectedBytes { get; init; }
    public required int DistinctFolders { get; init; }
    public required int DistinctExtensions { get; init; }
    public required IReadOnlyList<string> Warnings { get; init; }
    public bool IsValid { get; init; } = true;
    public string? ErrorMessage { get; init; }

    public long RemainingBytes => Math.Max(0, BudgetBytes - TotalSelectedBytes);
    public double UtilizationPercent => BudgetBytes <= 0 ? 0 : Math.Min(100.0, (double)TotalSelectedBytes / BudgetBytes * 100.0);
    public int MustIncludeCount => SelectedFiles.Count(f => f.Reason == SelectionReason.MustInclude);
    public int AutoSelectedCount => SelectedFiles.Count(f => f.Reason != SelectionReason.MustInclude);
}
