using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// 从房间选区学习自动拼接规则的统计结果。对话框底部的「扫描非空格 N / 生成规则 M / 跳过 K」
/// 全部来自这里；跳过的是样本数不足 <see cref="AutoTileLearn.MinSamples"/> 的中心 tile。
/// </summary>
public sealed class AutoTileLearnResult
{
    public List<AutoTileRule> Rules { get; } = new();
    public int GeneratedRules => Rules.Count;

    /// <summary>扫描到的非空格数（选区内，跨所有参与学习的层）。</summary>
    public int ScannedCells { get; set; }

    /// <summary>出现的不同中心 tile 数。</summary>
    public int TotalCenters { get; set; }

    /// <summary>因样本数不足被跳过的中心 tile 数。</summary>
    public int SkippedCenters { get; set; }

    /// <summary>被跳过的中心 tile id（按升序）。</summary>
    public List<int> SkippedTileIds { get; } = new();
}

/// <summary>
/// P0-6b 自动拼接规则学习：把「已经画好的房间区域」反过来变成规则表。
///
/// 语义（保守优先）：
/// - 样本 = 选区内每个**非空**格 (x,y)，中心 tile T = TileId(tile(x,y))，再读它 8 邻域（<see cref="AutoTile.ReadNeighbors"/>）。
/// - 按 T 分组；T 的样本数 &lt; <see cref="MinSamples"/> 的直接跳过（低置信，不生成规则）。
/// - 每个 T × 每个方向 d 统计邻域值频次：只有当最高频值非 0、没有并列、且频率 ≥ threshold
///   时才写成约束；否则该方向置 0 + IgnoredDirections[d] = true（= 不约束）。
/// - 每个方向单独判定，所以「上边必须是 A、左边不限制」这类半规则也能学出来。
///
/// 学出来的规则还带 <see cref="AutoTileRule.Confidence"/>（本次阈值）与
/// <see cref="AutoTileRule.SampleCount"/>，写进 JSON，日后回看能知道这条规则是几成把握学的。
/// </summary>
public static class AutoTileLearn
{
    /// <summary>生成规则所需的最少样本数（中心 tile 出现次数）。</summary>
    public const int MinSamples = 8;

    /// <summary>默认置信度阈值（可配）。</summary>
    public const float DefaultThreshold = 0.85f;
    public const float MinThreshold = 0.5f;
    public const float MaxThreshold = 1f;

    /// <summary>
    /// 学习规则。<paramref name="cellRect"/> 为 null 时退化为「这些层里所有非空格」。
    /// 多个层可以一起参与（跨层同类 tile 合并成同一份样本），这样「无选区」时可以扫全房间。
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

        // 中心 tile → 样本位置（同一 tile 在不同层上的样本合并）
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
                    // 低频、并列、或主导值是 0（邻格空）→ 都不约束；宁可不补，也不乱补。
                    rule.NeighborTileIds[d] = 0;
                    rule.IgnoredDirections[d] = true;
                }
            }

            result.Rules.Add(rule);
        }
        return result;
    }

    /// <summary>一条规则里「哪些方向有约束」的中文摘要（对话框表格用）。</summary>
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
        return parts.Count == 0 ? "（无约束，不参与补格）" : string.Join("，", parts);
    }

    /// <summary>把学到的规则并进现有规则集：同名（「tile N」）替换，其余保留。返回合并条数。</summary>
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
