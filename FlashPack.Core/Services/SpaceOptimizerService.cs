using FlashPack.Core.Models;

namespace FlashPack.Core.Services;

public sealed class SpaceOptimizerService
{
    public PackingPlan BuildPlan(
        IReadOnlyList<ScannedFile> uniqueFiles,
        IReadOnlySet<string> mustIncludeFullPaths,
        PackingOptions options)
    {
        ArgumentNullException.ThrowIfNull(uniqueFiles);
        ArgumentNullException.ThrowIfNull(mustIncludeFullPaths);
        ArgumentNullException.ThrowIfNull(options);

        long budget = options.UsableBudgetBytes;
        var warnings = new List<string>();

        var mustInclude = new List<ScannedFile>();
        var optionalPool = new List<ScannedFile>();

        foreach (var file in uniqueFiles)
        {
            if (mustIncludeFullPaths.Contains(file.FullPath))
                mustInclude.Add(file);
            else
                optionalPool.Add(file);
        }

        long mustIncludeBytes = mustInclude.Sum(f => f.SizeBytes);

        if (mustIncludeBytes > budget)
        {
            long overage = mustIncludeBytes - budget;
            return new PackingPlan
            {
                SelectedFiles = mustInclude.Select(f => new PlannedFile { File = f, Reason = SelectionReason.MustInclude }).ToList(),
                BudgetBytes = budget,
                MustIncludeBytes = mustIncludeBytes,
                TotalSelectedBytes = mustIncludeBytes,
                DistinctFolders = mustInclude.Select(f => f.RelativeFolder).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                DistinctExtensions = mustInclude.Select(f => f.Extension).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                Warnings = warnings,
                IsValid = false,
                ErrorMessage = $"Must-include files require {ByteSizeFormatter.Format(mustIncludeBytes)}, which exceeds the usable destination space of {ByteSizeFormatter.Format(budget)} by {ByteSizeFormatter.Format(overage)}."
            };
        }

        long remainingAfterMust = budget - mustIncludeBytes;
        var fittingCandidates = optionalPool.Where(f => f.SizeBytes <= remainingAfterMust).ToList();

        if (fittingCandidates.Count == 0)
        {
            if (optionalPool.Count > 0 && remainingAfterMust > 0)
            {
                warnings.Add("No additional files fit into the remaining space after including must-include files.");
            }

            return FinalizePlan(mustInclude, [], budget, mustIncludeBytes, warnings);
        }

        // Fast path: if every candidate fits in the remaining budget, include them all!
        long allCandidatesBytes = fittingCandidates.Sum(f => f.SizeBytes);
        if (allCandidatesBytes <= remainingAfterMust)
        {
            var allPlanned = fittingCandidates
                .Select(f => new PlannedFile { File = f, Reason = SelectionReason.AssortmentRandom })
                .ToList();
            return FinalizePlan(mustInclude, allPlanned, budget, mustIncludeBytes, warnings);
        }

        int totalPossibleFolders = uniqueFiles.Select(f => f.RelativeFolder).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        int totalPossibleExts = uniqueFiles.Select(f => f.Extension).Distinct(StringComparer.OrdinalIgnoreCase).Count();

        int trials = Math.Clamp(options.OptimizationTrials, 1, 100);
        int baseSeed = options.RandomSeed ?? Random.Shared.Next();

        List<PlannedFile>? bestOptionalSelection = null;
        double bestScore = double.NegativeInfinity;

        for (int trial = 0; trial < trials; trial++)
        {
            var rng = new Random(unchecked(baseSeed + trial * 7919));
            var trialSelection = RunSingleTrial(
                fittingCandidates,
                remainingAfterMust,
                options.AssortmentStrategy,
                rng);

            double score = ScoreCandidatePlan(
                mustInclude,
                trialSelection,
                budget,
                totalPossibleFolders,
                totalPossibleExts,
                options.AssortmentStrategy);

            if (score > bestScore)
            {
                bestScore = score;
                bestOptionalSelection = trialSelection;
            }
        }

        return FinalizePlan(mustInclude, bestOptionalSelection ?? [], budget, mustIncludeBytes, warnings);
    }

    private static List<PlannedFile> RunSingleTrial(
        List<ScannedFile> candidates,
        long remainingBudget,
        AssortmentStrategy strategy,
        Random rng)
    {
        var selected = new List<PlannedFile>();
        var selectedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long remaining = remainingBudget;

        // Build buckets according to the selected assortment strategy
        var bucketMap = new Dictionary<string, List<ScannedFile>>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in candidates)
        {
            string key = GetBucketKey(file, strategy);
            if (!bucketMap.TryGetValue(key, out var list))
            {
                list = [];
                bucketMap[key] = list;
            }
            list.Add(file);
        }

        var buckets = bucketMap.Values.ToList();
        Shuffle(buckets, rng);
        foreach (var bucket in buckets)
            Shuffle(bucket, rng);

        // Phase 1: Stratified round-robin random assortment fill.
        // Pick one fitting file per bucket per round so all folders/types get represented.
        int[] bucketIndices = new int[buckets.Count];
        bool addedAny = true;
        while (addedAny && remaining > 0)
        {
            addedAny = false;
            for (int b = 0; b < buckets.Count; b++)
            {
                var bucket = buckets[b];
                int idx = bucketIndices[b];

                while (idx < bucket.Count)
                {
                    var candidate = bucket[idx++];
                    if (candidate.SizeBytes <= remaining)
                    {
                        selected.Add(new PlannedFile { File = candidate, Reason = SelectionReason.AssortmentRandom });
                        selectedSet.Add(candidate.FullPath);
                        remaining -= candidate.SizeBytes;
                        addedAny = true;
                        break;
                    }
                }

                bucketIndices[b] = idx;
            }
        }

        // Phase 2: Best-fit gap fill — scan unselected files largest-first to pack leftover space tightly.
        if (remaining > 0)
        {
            var unselected = candidates
                .Where(c => !selectedSet.Contains(c.FullPath) && c.SizeBytes <= remaining)
                .OrderByDescending(c => c.SizeBytes)
                .ToList();

            foreach (var candidate in unselected)
            {
                if (candidate.SizeBytes <= remaining)
                {
                    selected.Add(new PlannedFile { File = candidate, Reason = SelectionReason.SpaceOptimizerFill });
                    selectedSet.Add(candidate.FullPath);
                    remaining -= candidate.SizeBytes;
                    if (remaining == 0)
                        break;
                }
            }
        }

        // Phase 3: 1-for-1 local swap improvement to squeeze remaining slack closer to 0.
        if (remaining > 0 && selected.Count > 0)
        {
            var unselectedBySize = candidates
                .Where(c => !selectedSet.Contains(c.FullPath))
                .OrderByDescending(c => c.SizeBytes)
                .ToList();

            if (unselectedBySize.Count > 0)
            {
                int maxSwaps = Math.Min(40, selected.Count);
                for (int swapIter = 0; swapIter < maxSwaps && remaining > 0; swapIter++)
                {
                    int bestSelIdx = -1;
                    int bestUnselIdx = -1;
                    long bestGain = 0;

                    // Sample up to 32 selected items to keep O(n) fast on very large collections
                    int sampleCount = Math.Min(32, selected.Count);
                    for (int s = 0; s < sampleCount; s++)
                    {
                        int selIdx = selected.Count <= 32 ? s : rng.Next(selected.Count);
                        long curSize = selected[selIdx].File.SizeBytes;
                        long maxReplacementSize = curSize + remaining;

                        // Binary search in descending-sorted unselectedBySize for largest file <= maxReplacementSize
                        int unselIdx = FindLargestFittingIndex(unselectedBySize, maxReplacementSize);
                        if (unselIdx >= 0)
                        {
                            long gain = unselectedBySize[unselIdx].SizeBytes - curSize;
                            if (gain > bestGain)
                            {
                                bestGain = gain;
                                bestSelIdx = selIdx;
                                bestUnselIdx = unselIdx;
                            }
                        }
                    }

                    if (bestSelIdx < 0 || bestGain <= 0)
                        break;

                    var removed = selected[bestSelIdx].File;
                    var replacement = unselectedBySize[bestUnselIdx];

                    selected[bestSelIdx] = new PlannedFile { File = replacement, Reason = SelectionReason.SpaceOptimizerFill };
                    selectedSet.Remove(removed.FullPath);
                    selectedSet.Add(replacement.FullPath);
                    remaining -= bestGain;

                    unselectedBySize.RemoveAt(bestUnselIdx);
                    InsertDescending(unselectedBySize, removed);
                }
            }
        }

        return selected;
    }

    private static double ScoreCandidatePlan(
        List<ScannedFile> mustInclude,
        List<PlannedFile> optionalSelected,
        long budget,
        int totalPossibleFolders,
        int totalPossibleExts,
        AssortmentStrategy strategy)
    {
        long totalBytes = mustInclude.Sum(f => f.SizeBytes) + optionalSelected.Sum(p => p.File.SizeBytes);
        double utilization = budget <= 0 ? 1.0 : (double)totalBytes / budget;

        if (strategy == AssortmentStrategy.PureRandom)
            return utilization;

        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var f in mustInclude)
        {
            folders.Add(f.RelativeFolder);
            exts.Add(f.Extension);
        }
        foreach (var p in optionalSelected)
        {
            folders.Add(p.File.RelativeFolder);
            exts.Add(p.File.Extension);
        }

        double folderDiversity = totalPossibleFolders <= 1 ? 1.0 : (double)folders.Count / totalPossibleFolders;
        double extDiversity = totalPossibleExts <= 1 ? 1.0 : (double)exts.Count / totalPossibleExts;

        double diversityScore = strategy switch
        {
            AssortmentStrategy.ByFolder => folderDiversity,
            AssortmentStrategy.ByFileType => extDiversity,
            _ => (folderDiversity + extDiversity) * 0.5
        };

        // Heavily prioritize space utilization (82%) while strongly rewarding diverse assortment (18%)
        return utilization * 0.82 + diversityScore * 0.18;
    }

    private static PackingPlan FinalizePlan(
        List<ScannedFile> mustInclude,
        List<PlannedFile> optionalSelected,
        long budget,
        long mustIncludeBytes,
        List<string> warnings)
    {
        var combined = new List<PlannedFile>(mustInclude.Count + optionalSelected.Count);
        combined.AddRange(mustInclude.Select(f => new PlannedFile { File = f, Reason = SelectionReason.MustInclude }));
        combined.AddRange(optionalSelected);

        long totalSelectedBytes = combined.Sum(p => p.File.SizeBytes);
        int distinctFolders = combined.Select(p => p.File.RelativeFolder).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        int distinctExts = combined.Select(p => p.File.Extension).Distinct(StringComparer.OrdinalIgnoreCase).Count();

        return new PackingPlan
        {
            SelectedFiles = combined,
            BudgetBytes = budget,
            MustIncludeBytes = mustIncludeBytes,
            TotalSelectedBytes = totalSelectedBytes,
            DistinctFolders = distinctFolders,
            DistinctExtensions = distinctExts,
            Warnings = warnings,
            IsValid = true
        };
    }

    private static string GetBucketKey(ScannedFile file, AssortmentStrategy strategy) => strategy switch
    {
        AssortmentStrategy.ByFolder => file.RelativeFolder,
        AssortmentStrategy.ByFileType => file.Extension,
        AssortmentStrategy.BalancedFolderAndType => $"{file.RelativeFolder}|{file.Extension}",
        _ => "ALL"
    };

    private static int FindLargestFittingIndex(List<ScannedFile> descendingList, long maxBytes)
    {
        int lo = 0;
        int hi = descendingList.Count - 1;
        int result = -1;

        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (descendingList[mid].SizeBytes <= maxBytes)
            {
                result = mid;
                hi = mid - 1; // look left for an even larger file that still fits
            }
            else
            {
                lo = mid + 1;
            }
        }

        return result;
    }

    private static void InsertDescending(List<ScannedFile> descendingList, ScannedFile item)
    {
        int lo = 0;
        int hi = descendingList.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (descendingList[mid].SizeBytes > item.SizeBytes)
                lo = mid + 1;
            else
                hi = mid;
        }
        descendingList.Insert(lo, item);
    }

    private static void Shuffle<T>(List<T> list, Random rng)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}
