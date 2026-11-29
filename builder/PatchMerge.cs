using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Decompiler;
using Underanalyzer.Decompiler;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>
/// Line-level three-way merge (diff3) — merges a "whole-script override patch" onto "an object already changed by the base".
///
/// Why this is needed:
///   A patch is a **whole-script override** (content = official baseline + that mod's changes). When the base is not the original version
///   (e.g. using the full-package mod "DOJO" as the base), the override also wipes out the base's changes to this object.
///   Measured (DOJO as base + 60 FPS layer): real change overlaps ch1 10, ch2 15, ch3 18, ch4 16, ch5 18, root 1
///   — core objects such as obj_battlecontroller_Step_0 / obj_heart_Step_0 / scr_gamestart were changed on both sides,
///   so a direct override at best loses the frame-rate adaptation, at worst breaks DOJO's battle logic.
///
/// Approach: base = official baseline source, ours = current base source, theirs = patch source
///   both sides changed different positions → merged together automatically
///   same-position conflict → conservatively take ours (the base) and record it in the conflict report (better to lose one frame-rate tweak
///                     than to wipe out the base's (DOJO's) changes)
/// </summary>
public static class PatchMerge
{
    /// <summary>Line-level three-way merge. Returns the merged text + conflict count + hunk count.</summary>
    ///
    /// Algorithm (compute each side's hunks first, then cluster by base coordinates; not a "step-by-step walk"):
    ///   1. Compute change hunks for baseline↔ours and baseline↔theirs separately (a span of baseline lines + the source lines replacing it)
    ///   2. Cluster both sides' hunks by base coordinates: hunks **sharing baseline lines** go into the same group; a **pure insertion** at the same point joins it too
    ///   3. Group touched by one side only → use that side's replacement text; touched by both → conflict: conservatively take ours (the base) and count it;
    ///      if both sides changed it to exactly the same content, it is not a conflict
    ///   4. Baseline lines between groups are identical on all three sides and are emitted as-is
    /// This way "adjacent but non-overlapping" changes (base edits line 3, patch edits line 4) both land,
    /// and a conflict is declared only when the very same span of baseline lines is modified.
    public static (string text, int conflicts, int hunks) Merge3(string baseText, string oursText, string theirsText)
    {
        var b = SplitLines(baseText);
        var o = SplitLines(oursText);
        var t = SplitLines(theirsText);

        var ho = Hunks(b, o, Align(b, o));
        var ht = Hunks(b, t, Align(b, t));
        var groups = GroupHunks(ho, ht);

        var sb = new System.Text.StringBuilder();
        int conflicts = 0, hunks = 0, i = 0, g = 0;
        while (i < b.Length || g < groups.Count)
        {
            if (g < groups.Count && groups[g].Lo <= i)
            {
                var gr = groups[g++];
                hunks++;
                if (gr.HasO && gr.HasT)
                {
                    var os = Slice(o, gr.OStart, gr.OEnd);
                    var ts = Slice(t, gr.TStart, gr.TEnd);
                    if (SameSeq(os, ts)) Append(sb, os);        // both sides changed it to the same thing → not a conflict
                    else { conflicts++; Append(sb, os); }       // real conflict: conservatively take the base
                }
                else if (gr.HasO) Append(sb, Slice(o, gr.OStart, gr.OEnd));
                else Append(sb, Slice(t, gr.TStart, gr.TEnd));
                if (gr.Hi > i) i = gr.Hi;
                continue;
            }
            if (i < b.Length) { sb.Append(b[i]).Append('\n'); i++; continue; }
            break;
        }
        return (sb.ToString(), conflicts, hunks);
    }

    private struct Hunk { public int B0, B1, S0, S1; }

    /// <summary>Two-way baseline↔one-side diff: returns change hunks (base range [B0,B1) + the source line range replacing it [S0,S1)).</summary>
    private static System.Collections.Generic.List<Hunk> Hunks(string[] b, string[] s, int[] map)
    {
        var list = new System.Collections.Generic.List<Hunk>();
        int i = 0, si = 0;
        while (i < b.Length || si < s.Length)
        {
            if (i < b.Length && si < s.Length && map[i] == si) { i++; si++; continue; }
            int j = i, sA = -1;
            while (j < b.Length) { if (map[j] >= si) { sA = map[j]; break; } j++; }
            if (sA < 0) { j = b.Length; sA = s.Length; }
            list.Add(new Hunk { B0 = i, B1 = j, S0 = si, S1 = sA });
            i = j; si = sA;
        }
        return list;
    }

    private struct Group { public int Lo, Hi; public bool HasO, HasT; public int OStart, OEnd, TStart, TEnd; }

    /// <summary>Hunks sharing baseline lines (or pure insertions at the same point) are combined into one group; if both sides touched a group, it is a conflict.</summary>
    private static System.Collections.Generic.List<Group> GroupHunks(
        System.Collections.Generic.List<Hunk> ho, System.Collections.Generic.List<Hunk> ht)
    {
        var groups = new System.Collections.Generic.List<Group>();
        int po = 0, pt = 0;
        while (po < ho.Count || pt < ht.Count)
        {
            bool seedO;
            if (po >= ho.Count) seedO = false;
            else if (pt >= ht.Count) seedO = true;
            else if (ho[po].B0 != ht[pt].B0) seedO = ho[po].B0 < ht[pt].B0;
            else seedO = (ho[po].B1 - ho[po].B0) >= (ht[pt].B1 - ht[pt].B0);   // at the same start consume the longer hunk first, so a pure insertion does not swallow a change

            int lo, hi;
            bool hasO = false, hasT = false;
            int oLo = 0, oHi = 0, oLoBase = 0, oHiBase = 0, tLo = 0, tHi = 0, tLoBase = 0, tHiBase = 0;
            if (seedO)
            {
                var h = ho[po++];
                lo = h.B0; hi = h.B1;
                hasO = true; oLo = h.S0; oHi = h.S1; oLoBase = h.B0; oHiBase = h.B1;
            }
            else
            {
                var h = ht[pt++];
                lo = h.B0; hi = h.B1;
                hasT = true; tLo = h.S0; tHi = h.S1; tLoBase = h.B0; tHiBase = h.B1;
            }

            bool grew = true;
            while (grew)
            {
                grew = false;
                while (po < ho.Count && Overlaps(lo, hi, ho[po]))
                {
                    var h = ho[po++];
                    if (!hasO) { hasO = true; oLo = h.S0; oLoBase = h.B0; }
                    oHi = h.S1; oHiBase = h.B1;
                    if (h.B1 > hi) hi = h.B1;
                    grew = true;
                }
                while (pt < ht.Count && Overlaps(lo, hi, ht[pt]))
                {
                    var h = ht[pt++];
                    if (!hasT) { hasT = true; tLo = h.S0; tLoBase = h.B0; }
                    tHi = h.S1; tHiBase = h.B1;
                    if (h.B1 > hi) hi = h.B1;
                    grew = true;
                }
            }

            groups.Add(new Group
            {
                Lo = lo,
                Hi = hi,
                HasO = hasO,
                HasT = hasT,
                OStart = hasO ? oLo - (oLoBase - lo) : 0,
                OEnd = hasO ? oHi + (hi - oHiBase) : 0,
                TStart = hasT ? tLo - (tLoBase - lo) : 0,
                TEnd = hasT ? tHi + (hi - tHiBase) : 0,
            });
        }
        // A pure insertion at the same base index must sort before changes, otherwise the inserted lines land after the changed block
        groups.Sort((x, y) => x.Lo != y.Lo ? x.Lo.CompareTo(y.Lo) : x.Hi.CompareTo(y.Hi));
        return groups;
    }

    /// <summary>Whether hunk h overlaps the accumulated base range [lo,hi) (shared baseline lines, or a pure insertion at the same point).</summary>
    private static bool Overlaps(int lo, int hi, Hunk h)
    {
        if (lo == hi) return h.B0 == h.B1 && h.B0 == lo;   // the group is a pure insertion: only a pure insertion at the same point overlaps
        if (h.B0 == h.B1) return h.B0 > lo && h.B0 < hi;   // h is a pure insertion: only counts if it lands inside the group
        return h.B0 < hi;                                  // shared baseline lines
    }


    private static void Append(System.Text.StringBuilder sb, string[] lines)
    {
        foreach (var l in lines) sb.Append(l).Append('\n');
    }

    private static string[] Slice(string[] a, int lo, int hi)
    {
        if (hi <= lo) return System.Array.Empty<string>();
        var r = new string[hi - lo];
        System.Array.Copy(a, lo, r, 0, hi - lo);
        return r;
    }

    private static bool SameSeq(string[] a, string[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (!string.Equals(a[i], b[i], System.StringComparison.Ordinal)) return false;
        return true;
    }

    public static string[] SplitLines(string s)
    {
        var lines = s.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (lines.Length > 0 && lines[^1].Length == 0)
            lines = lines[..^1];   // a trailing newline does not count as a line
        return lines;
    }

    /// <summary>Align each line of a to its index in b (no match = -1).</summary>
    public static int[] Align(string[] a, string[] b)
    {
        var map = new int[a.Length];
        System.Array.Fill(map, -1);
        var pairs = new System.Collections.Generic.List<(int a, int b)>();
        AlignRec(a, 0, a.Length, b, 0, b.Length, pairs);
        pairs.Sort((x, y) => x.a.CompareTo(y.a));
        foreach (var p in pairs) map[p.a] = p.b;
        return map;
    }

    private static void AlignRec(string[] a, int alo, int ahi, string[] b, int blo, int bhi,
        System.Collections.Generic.List<(int a, int b)> outp)
    {
        while (alo < ahi && blo < bhi && a[alo] == b[blo]) { outp.Add((alo, blo)); alo++; blo++; }
        var suffix = new System.Collections.Generic.List<(int a, int b)>();
        while (alo < ahi && blo < bhi && a[ahi - 1] == b[bhi - 1]) { ahi--; bhi--; suffix.Add((ahi, bhi)); }

        int na = ahi - alo, nb = bhi - blo;
        if (na > 0 && nb > 0)
        {
            long prod = (long)na * nb;
            if (prod <= 4_000_000) DpAlign(a, alo, ahi, b, blo, bhi, outp);
            else UniqueAnchorAlign(a, alo, ahi, b, blo, bhi, outp);
        }
        suffix.Reverse();
        outp.AddRange(suffix);
    }

    /// <summary>Small scale: standard LCS dynamic programming (common prefix/suffix is trimmed first, so the real size is tiny).</summary>
    private static void DpAlign(string[] a, int alo, int ahi, string[] b, int blo, int bhi,
        System.Collections.Generic.List<(int a, int b)> outp)
    {
        int na = ahi - alo, nb = bhi - blo;
        var dp = new int[(na + 1) * (nb + 1)];
        int W = nb + 1;
        for (int i = na - 1; i >= 0; i--)
            for (int j = nb - 1; j >= 0; j--)
                dp[i * W + j] = a[alo + i] == b[blo + j]
                    ? dp[(i + 1) * W + j + 1] + 1
                    : System.Math.Max(dp[(i + 1) * W + j], dp[i * W + j + 1]);
        int x = 0, y = 0;
        while (x < na && y < nb)
        {
            if (a[alo + x] == b[blo + y]) { outp.Add((alo + x, blo + y)); x++; y++; }
            else if (dp[(x + 1) * W + y] >= dp[x * W + y + 1]) x++;
            else y++;
        }
    }

    /// <summary>Large scale: unique-line anchors (patience) + recursion (regions usually shrink quickly).</summary>
    private static void UniqueAnchorAlign(string[] a, int alo, int ahi, string[] b, int blo, int bhi,
        System.Collections.Generic.List<(int a, int b)> outp)
    {
        var ca = new System.Collections.Generic.Dictionary<string, int>(System.StringComparer.Ordinal);
        for (int i = alo; i < ahi; i++) ca[a[i]] = ca.TryGetValue(a[i], out var c) ? c + 1 : 1;
        var cb = new System.Collections.Generic.Dictionary<string, int>(System.StringComparer.Ordinal);
        for (int j = blo; j < bhi; j++) cb[b[j]] = cb.TryGetValue(b[j], out var c) ? c + 1 : 1;
        var posB = new System.Collections.Generic.Dictionary<string, int>(System.StringComparer.Ordinal);
        for (int j = blo; j < bhi; j++) if (cb[b[j]] == 1) posB[b[j]] = j;

        var cand = new System.Collections.Generic.List<(int a, int b)>();
        for (int i = alo; i < ahi; i++)
            if (ca[a[i]] == 1 && posB.TryGetValue(a[i], out var j) && j >= blo && j < bhi) cand.Add((i, j));

        // Take the LIS of the b sequence in increasing a order (so anchors never cross)
        var tails = new System.Collections.Generic.List<int>();
        var prev = new int[cand.Count];
        var idxOfTail = new System.Collections.Generic.List<int>();
        for (int k = 0; k < cand.Count; k++)
        {
            int v = cand[k].b;
            int lo = 0, hi = tails.Count;
            while (lo < hi) { int mid = (lo + hi) / 2; if (tails[mid] < v) lo = mid + 1; else hi = mid; }
            prev[k] = lo > 0 ? idxOfTail[lo - 1] : -1;
            if (lo == tails.Count) { tails.Add(v); idxOfTail.Add(k); }
            else { tails[lo] = v; idxOfTail[lo] = k; }
        }
        var anchors = new System.Collections.Generic.List<(int a, int b)>();
        if (idxOfTail.Count > 0)
        {
            int cur = idxOfTail[^1];
            while (cur >= 0) { anchors.Add(cand[cur]); cur = prev[cur]; }
            anchors.Reverse();
        }
        if (anchors.Count == 0) return;

        int pa = alo, pb = blo;
        foreach (var (ai, bi) in anchors)
        {
            AlignRec(a, pa, ai, b, pb, bi, outp);
            outp.Add((ai, bi));
            pa = ai + 1; pb = bi + 1;
        }
        AlignRec(a, pa, ahi, b, pb, bhi, outp);
    }
}

/// <summary>
/// Deploy-time "base + patch" merger: when the base is not the original, a three-way merge is done if a patch target overlaps the base's changes.
/// The official baseline source is decompiled from backup/<chapter>_windows/data.win (loaded only once, when actually needed).
/// </summary>
public sealed class BasePatchMerger
{
    private readonly UndertaleData _cur;
    private readonly UndertaleData _van;
    private readonly GlobalDecompileContext _gCur;
    private readonly GlobalDecompileContext _gVan;
    private readonly System.Collections.Generic.HashSet<string> _baseModified;
    //   ★ Chained merging (fixed 2026-09-27): patches are written **queued** via QueueReplace, so the queued text is not yet visible in data.Code
    //     — so when the second layer merges, the ours it sees is still the old text from "before the first layer" ⇒ the merge result lacks the previous layer's changes,
    //     and the layer queued last swallows all the earlier ones (example: chapter1's DEVICE_MENU_Step_0 contended by 60fps+dojo+pct;
    //     only pct's version remained in the product, and dojo's dj_open() menu entry disappeared).
    //     So we keep our own record of "what this target will currently be written as", and later layers chain from it as ours.
    private readonly System.Collections.Generic.Dictionary<string, string> _pending = new(System.StringComparer.Ordinal);
    private readonly System.Collections.Generic.Dictionary<string, string> _curCache = new(System.StringComparer.Ordinal);
    private readonly System.Collections.Generic.Dictionary<string, string> _vanCache = new(System.StringComparer.Ordinal);

    public int MergedObjects;
    public int Conflicts;
    public int Failed;
    public readonly System.Collections.Generic.List<string> Report = new();

    private BasePatchMerger(UndertaleData cur, UndertaleData van, System.Collections.Generic.HashSet<string> baseModified)
    {
        _cur = cur; _van = van; _baseModified = baseModified;
        _gCur = new GlobalDecompileContext(cur);
        _gVan = new GlobalDecompileContext(van);
    }

    /// <summary>Created only when the base is not the original; any failing step returns null (falling back to today's whole-override behavior).
    /// ★ extraTargets: objects into which Neutraled itself injected code (ReservedPatchTargets) must be merged too — a layer's whole-script override
    ///   would wipe out the built-in injection points (bossrush's obj_darkcontroller_Draw_0 / _Step_0 is an example), and such targets
    ///   are not part of the "changed by the base" set, so they are passed in separately.</summary>
    public static BasePatchMerger? TryCreate(UndertaleData cur, string gameRoot, string chapter,
        System.Collections.Generic.HashSet<string>? baseModified,
        System.Collections.Generic.IEnumerable<string>? extraTargets = null)
    {
        var set = new System.Collections.Generic.HashSet<string>(
            baseModified ?? new System.Collections.Generic.HashSet<string>(), System.StringComparer.Ordinal);
        if (extraTargets != null) foreach (var t in extraTargets) set.Add(t);
        if (set.Count == 0) return null;
        try
        {
            var backup = Paths.BackupDataWin(gameRoot, chapter);
            if (!System.IO.File.Exists(backup)) { Paths.Log(L("  [合并] 缺少官方基线，跳过三方合并: ") + backup); return null; }
            var van = Injector.Load(backup);
            return new BasePatchMerger(cur, van, set);
        }
        catch (System.Exception ex)
        {
            Paths.Log(L("  [警告] 三方合并初始化失败（patch 将整体覆盖）: {0}", ex.Message));
            return null;
        }
    }

    /// <summary>Returns the source that should actually be written (returns patch unchanged when a merge is impossible).</summary>
    public string Merge(string target, string patchText)
    {
        if (!_baseModified.Contains(target)) return patchText;
        var van = _van.Code.ByName(target);
        if (van == null) return patchText;
        try
        {
            // ours: prefer "the text queued by the previous layer", otherwise use the current text in the product.
            string oursText;
            if (_pending.TryGetValue(target, out var prevText))
            {
                oursText = prevText;
            }
            else
            {
                var cur = _cur.Code.ByName(target);
                if (cur == null) return patchText;
                if (PreWriteRepairs.SameInstructions(van, cur))                    // index shift only → override as-is
                {
                    _pending[target] = patchText;
                    return patchText;
                }
                if (_curCache.TryGetValue(target, out var cachedCur)) oursText = cachedCur;
                else { oursText = Decompile(_gCur, cur); _curCache[target] = oursText; }
            }
            string vanSrc;
            if (_vanCache.TryGetValue(target, out var cachedVan)) vanSrc = cachedVan;
            else { vanSrc = Decompile(_gVan, van); _vanCache[target] = vanSrc; }
            if (Norm(oursText) == Norm(vanSrc))                                 // identical text → no real change
            {
                _pending[target] = patchText;
                return patchText;
            }
            var (merged, conflicts, hunks) = PatchMerge.Merge3(vanSrc, oursText, patchText);
            _pending[target] = merged;
            MergedObjects++;
            Conflicts += conflicts;
            if (conflicts > 0)
            {
                Report.Add("  [Conflict] " + target + L("：冲突 {0} 处 / 改动块 {1} 处（已保守保留基底版本）", conflicts, hunks));
                Paths.Log(L("    [合并冲突] {0}: {1} 处（保留基底版本）", target, conflicts));
            }
            else
            {
                Report.Add("  [Merge] " + target + L("：改动块 {0} 处，无冲突", hunks));
            }
            return merged;
        }
        catch (System.Exception ex)
        {
            Failed++;
            Report.Add("  [Failed] " + target + " ← " + ex.Message);
            return patchText;
        }
    }

    public void WriteSummary(string neutraledRoot, string chapter)
    {
        if (MergedObjects == 0 && Failed == 0) return;
        Paths.Log(L("  三方合并: {0} 个对象（冲突 {1} 处）/ 失败 {2} 个", MergedObjects, Conflicts, Failed));
        try
        {
            var dir = System.IO.Path.Combine(neutraledRoot, "cache");
            System.IO.Directory.CreateDirectory(dir);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("===== patch three-way merge report (" + chapter + ") =====");
            sb.AppendLine("Base: non-official baseline (whole-package mod used as the base)");
            sb.AppendLine("Merged objects: " + MergedObjects + " / conflicts: " + Conflicts + " / failures: " + Failed + "");
            sb.AppendLine("Note: base = official baseline sources, ours = base sources, theirs = patch sources;");
            sb.AppendLine("      Changes at different places merge automatically; on a same-point conflict ours (the base) is kept conservatively.");
            sb.AppendLine();
            foreach (var l in Report) sb.AppendLine(l);
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "merge-" + chapter + ".txt"), sb.ToString());
        }
        catch { }
    }

    private static string Decompile(GlobalDecompileContext gctx, UndertaleCode code)
    {
        var dctx = new DecompileContext(gctx, code, null!);
        return dctx.DecompileToString();
    }

    private static string Norm(string src)
    {
        var lines = src.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return string.Join("\n", System.Linq.Enumerable.Select(lines, l => l.TrimEnd())).Trim();
    }
}
