namespace FlashPack.Core.Models;

public enum AssortmentStrategy
{
    /// <summary>Balances both subfolder diversity and file-type diversity.</summary>
    BalancedFolderAndType,
    /// <summary>Spreads selection evenly across subfolders.</summary>
    ByFolder,
    /// <summary>Spreads selection evenly across file extensions.</summary>
    ByFileType,
    /// <summary>Pure random sampling with space optimization.</summary>
    PureRandom
}

public sealed class PackingOptions
{
    /// <summary>Total free bytes currently available on the destination volume.</summary>
    public long AvailableBytes { get; init; }

    /// <summary>Optional safety buffer to leave unused on the destination (e.g., 16 MB).</summary>
    public long ReserveBytes { get; init; }

    /// <summary>Optional user-defined cap on how many bytes to pack. Null means use all usable space.</summary>
    public long? MaxTargetBytes { get; init; }

    /// <summary>How to diversify the random assortment of files.</summary>
    public AssortmentStrategy AssortmentStrategy { get; init; } = AssortmentStrategy.BalancedFolderAndType;

    /// <summary>Number of randomized trials to run when searching for the best space + diversity packing.</summary>
    public int OptimizationTrials { get; init; } = 24;

    /// <summary>Optional seed for deterministic testing; null uses a random seed.</summary>
    public int? RandomSeed { get; init; }

    public long UsableBudgetBytes
    {
        get
        {
            long afterReserve = Math.Max(0, AvailableBytes - Math.Max(0, ReserveBytes));
            return MaxTargetBytes.HasValue
                ? Math.Min(afterReserve, Math.Max(0, MaxTargetBytes.Value))
                : afterReserve;
        }
    }
}
