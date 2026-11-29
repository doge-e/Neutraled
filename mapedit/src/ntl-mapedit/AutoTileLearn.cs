using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Statistics from learning autotile rules from a room selection. The dialog's bottom line "scanned non-empty cells N / rules generated M / skipped K"
/// all come from here; the skipped ones are center tiles with too few samples (<see cref="AutoTileLearn.MinSamples"/>).
/// </summary>
public sealed class AutoTileLearnResult
{
    public List<AutoTileRule> Rules { get; } = new();
    public int GeneratedRules => Rules.Count;

    /// <summary>Number of scanned non-empty cells (within the selection, across all layers taking part in learning).</summary>
    public int ScannedCells { get; set; }

    /// <summary>Number of distinct center tiles seen.</summary>
    public int TotalCenters { get; set; }

    /// <summary>Number of center tiles skipped for too few samples.</summary>
    public int SkippedCenters { get; set; }

    /// <summary>Skipped center tile ids (ascending).</summary>
    public List<int> SkippedTileIds { get; } = new();
}

/// <summary>
/// P0-6b autotile rule learning: turns an "already-drawn room region" back into a rule table.
///
/// Semantics (conservative first):
/// - Sample = each **non-empty** cell (x,y) in the selection, center tile T = TileId(tile(x,y)), then read its 8-neighborhood (<see cref="AutoTile.ReadNeighbors"/>).
/// - Group by T; skip any T whose sample count &lt; <see cref="MinSamples"/> (low confidence, no rule generated).
/// - For each T × direction d, count neighbor-value frequencies: a constraint is written only when the most frequent value is non-zero, untied, and its frequency is ≥ threshold
///   otherwise that direction is set to 0 + IgnoredDirections[d] = true (= unconstrained).
/// - Each direction is decided independently, so half-rules like "top must be A, left unconstrained" can also be learned.
///
/// The learned rule also carries <see cref="AutoTileRule.Confidence"/> (this run's threshold) and
/// <see cref="AutoTileRule.SampleCount"/>, written into the JSON so a later look shows how confident the rule was when learned.
/// </summary>
public static class AutoTileLearn
{
    /// <summary>Minimum samples needed to generate a rule (number of occurrences of the center tile).</summary>
    public const int MinSamples = 8;

    /// <summary>Default confidence threshold (configurable).</summary>
    public const float DefaultThreshold = 0.85f;
    public const float MinThreshold = 0.5f;
    public const float MaxThreshold = 1f;

    /// <summary>
    /// Learns rules. When <paramref name="cellRect"/> is null this degrades to "all non-empty cells in these layers".
    /// Several layers can take part together (same tile type across layers merges into one sample set), so with no selection the whole room can be scanned.
    /// </summary>
    public static AutoTileLearnResult Learn(
        IEnumerable<UndertaleRoom.Layer?>? layers,
        Rectangle? cellRect = null,
        float threshold = DefaultThreshold,
        int minSamples = MinSamples)
    {
        var result = new AutoTileLearnResult();
        if (layers == null) return result;

        float conf = Math.Clamp(threshold, MinThreshold, MaxThreshold);
        if (minSamples < 1) minSamples = 1;

        // Center tile → sample positions (samples of the same tile on different layers are merged)
        var samples = new Dictionary<int, List<(UndertaleRoom.Layer Layer, int X, int Y)>>();
        foreach (var layer in layers)
        {
            if (layer == null || !NativeTiles.IsNative(layer)) continue;
            foreach (var cell in EnumerateCells(layer, cellRect))
            {
                int id = NativeTiles.TileId(NativeTiles.Get(layer, cell.X, cell.Y));
                if (id <= 0) continue;
                result.ScannedCells++;
                if (!samples.TryGetValue(id, out var list))
                {
                    list = new List<(UndertaleRoom.Layer, int, int)>();
                    samples[id] = list;
                }
                list.Add((layer, cell.X, cell.Y));
            }
        }

        result.TotalCenters = samples.Count;
        foreach (var pair in samples.OrderBy(p => p.Key))
        {
            var list = pair.Value;
            if (list.Count < minSamples)
            {
                result.SkippedCenters++;
                result.SkippedTileIds.Add(pair.Key);
                continue;
            }

            var rule = new AutoTileRule
            {
                Name = "tile " + pair.Key,
                CenterTileId = pair.Key,
                Confidence = conf,
                SampleCount = list.Count,
            };

            for (int d = 0; d < AutoTile.DirectionCount; d++)
            {
                var counts = new Dictionary<int, int>();
                foreach (var (layer, x, y) in list)
                {
                    int neighbor = AutoTile.ReadNeighbors(layer, x, y)[d];
                    counts[neighbor] = counts.TryGetValue(neighbor, out int c) ? c + 1 : 1;
                }

                int bestValue = 0;
                int bestCount = 0;
                bool tie = false;
                foreach (var kv in counts)
                {
                    if (kv.Value > bestCount)
                    {
                        bestValue = kv.Key;
                        bestCount = kv.Value;
                        tie = false;
                    }
                    else if (kv.Value == bestCount)
                    {
                        tie = true;
                    }
                }

                float ratio = bestCount / (float)list.Count;
                if (!tie && bestValue > 0 && ratio >= conf)
                {
                    rule.NeighborTileIds[d] = bestValue;
                    rule.IgnoredDirections[d] = false;
                }
                else
                {
                    // Low frequency, a tie, or a dominant value of 0 (empty neighbor) → no constraint; better to leave a gap than patch wrongly.
                    rule.NeighborTileIds[d] = 0;
                    rule.IgnoredDirections[d] = true;
                }
            }

            result.Rules.Add(rule);
        }
        return result;
    }

    /// <summary>Chinese-language summary of "which directions are constrained" for one rule (used by the dialog table).</summary>
    public static string DescribeConstraints(AutoTileRule? rule)
    {
        if (rule == null) return "";
        var parts = new List<string>();
        for (int d = 0; d < AutoTile.DirectionCount; d++)
        {
            if (rule.NeighborTileIds == null || d >= rule.NeighborTileIds.Length) continue;
            if (rule.NeighborTileIds[d] <= 0) continue;
            if (rule.IgnoredDirections != null && d < rule.IgnoredDirections.Length && rule.IgnoredDirections[d]) continue;
            parts.Add($"{AutoTile.DirectionName((AutoTileDirection)d)}={rule.NeighborTileIds[d]}");
        }
        return parts.Count == 0 ? "(no constraints, not used for autotiling)" : string.Join(", ", parts);
    }

    /// <summary>Merges learned rules into the existing rule set: same-name ("tile N") entries are replaced, the rest kept. Returns the number merged.</summary>
    public static int Merge(AutoTileRuleSet? set, IEnumerable<AutoTileRule>? rules)
    {
        if (set == null || rules == null) return 0;
        set.Rules ??= new List<AutoTileRule>();
        int merged = 0;
        foreach (var rule in rules)
        {
            if (rule == null || rule.CenterTileId <= 0) continue;
            string name = string.IsNullOrEmpty(rule.Name) ? "tile " + rule.CenterTileId : rule.Name;
            set.Rules.RemoveAll(r => r != null && r.Name == name);
            set.Rules.Add(rule);
            merged++;
        }
        return merged;
    }

    private static IEnumerable<Point> EnumerateCells(UndertaleRoom.Layer layer, Rectangle? cellRect)
    {
        if (cellRect is { Width: > 0, Height: > 0 } rect)
        {
            for (int y = rect.Y; y < rect.Bottom; y++)
            {
                for (int x = rect.X; x < rect.Right; x++)
                {
                    yield return new Point(x, y);
                }
            }
            yield break;
        }

        int rows = NativeTiles.Rows(layer);
        for (int y = 0; y < rows; y++)
        {
            int cols = NativeTiles.Cols(layer, y);
            for (int x = 0; x < cols; x++)
            {
                yield return new Point(x, y);
            }
        }
    }
}
