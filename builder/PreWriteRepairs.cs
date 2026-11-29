using UndertaleModLib;
using UndertaleModLib.Models;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Three mandatory fixes before writing to disk (to avoid UTMT serialization / game-load failures).</summary>
public static class PreWriteRepairs
{
    /// <summary>1) Deduplicate CodeLocals (duplicate names trigger the "same key" assertion on write).</summary>
    public static int DedupeCodeLocals(UndertaleData data)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int removed = 0;
        for (int i = data.CodeLocals.Count - 1; i >= 0; i--)
        {
            var name = data.CodeLocals[i].Name?.Content;
            if (string.IsNullOrEmpty(name)) continue;
            if (!seen.Add(name)) { data.CodeLocals.RemoveAt(i); removed++; }
        }
        if (removed > 0) Paths.Log(L("  CodeLocals 去重: {0} 个", removed));
        return removed;
    }

    /// <summary>2) Rebuild function entries that are referenced but have occ=0 / an empty FirstAddress.</summary>
    public static int RebuildDeadFunctionReferences(UndertaleData data)
    {
        var refs = new Dictionary<UndertaleFunction, UndertaleCode>();
        foreach (var code in data.Code)
        {
            foreach (var ins in code.Instructions)
            {
                if (ins.ValueFunction != null && !refs.ContainsKey(ins.ValueFunction))
                    refs[ins.ValueFunction] = code;
            }
        }

        int fixedCount = 0;
        foreach (var fn in data.Functions)
        {
            if (fn.Occurrences > 0 && fn.FirstAddress != null) continue;
            if (string.IsNullOrEmpty(fn.Name?.Content)) continue;
            if (!refs.TryGetValue(fn, out var code)) continue;
            fn.Occurrences = Math.Max(fn.Occurrences, 1);
            if (fn.FirstAddress == null && code.Instructions.Count > 0)
                fn.FirstAddress = code.Instructions[0];
            fixedCount++;
        }
        if (fixedCount > 0) Paths.Log(L("  函数引用修复: {0} 个", fixedCount));
        return fixedCount;
    }

    /// <summary>3) Fill in child functions that target code references but that are missing from the target, using reference sources (they can get lost when a GML patch overwrites them).</summary>
    public static int RepairMissingChildFunctions(UndertaleData dst, IEnumerable<UndertaleData> refSources)
    {
        var missing = new HashSet<string>(StringComparer.Ordinal);
        foreach (var code in dst.Code)
        {
            foreach (var ins in code.Instructions)
            {
                var fname = ins.ValueFunction?.Name?.Content;
                if (string.IsNullOrEmpty(fname)) continue;
                if (dst.Code.FirstOrDefault(c => c.Name?.Content == fname) == null)
                    missing.Add(fname);
            }
        }
        if (missing.Count == 0) return 0;

        int repaired = 0;
        foreach (var src in refSources)
        {
            foreach (var name in missing.ToList())
            {
                var srcCode = src.Code.FirstOrDefault(c => c.Name?.Content == name);
                if (srcCode == null) continue;

                var dstCode = UndertaleCode.CreateEmptyEntry(dst, name);
                dstCode.Instructions.Clear();
                dstCode.ArgumentsCount = srcCode.ArgumentsCount;
                dstCode.LocalsCount = srcCode.LocalsCount;
                foreach (var ins in srcCode.Instructions)
                {
                    // Same as RefCopy.CopyInstruction: set metadata fields first, value fields last
                    // (the ReferenceType setter overwrites the 8-byte storage shared by Value and Long/Double)
                    var ni = new UndertaleInstruction
                    {
                        Kind = ins.Kind, ComparisonKind = ins.ComparisonKind,
                        Type1 = ins.Type1, Type2 = ins.Type2, TypeInst = ins.TypeInst,
                        ReferenceType = ins.ReferenceType, JumpOffset = ins.JumpOffset,
                        ArgumentsCount = ins.ArgumentsCount, Extra = ins.Extra,
                        SwapExtra = ins.SwapExtra, ExtendedKind = ins.ExtendedKind,
                        IntArgument = ins.IntArgument,
                        ValueShort = ins.ValueShort, ValueInt = ins.ValueInt,
                        ValueLong = ins.ValueLong, ValueDouble = ins.ValueDouble
                    };
                    dstCode.Instructions.Add(ni);
                }

                // After the parent code (adjacent in the Code table)
                if (srcCode.ParentEntry != null)
                {
                    var parentName = srcCode.ParentEntry.Name?.Content;
                    var dstParent = parentName != null ? dst.Code.FirstOrDefault(c => c.Name?.Content == parentName) : null;
                    if (dstParent != null)
                    {
                        dst.Code.Remove(dstCode);
                        int pIdx = dst.Code.IndexOf(dstParent);
                        if (pIdx >= 0) dst.Code.Insert(pIdx + 1, dstCode);
                        dstCode.ParentEntry = dstParent;
                    }
                }
                missing.Remove(name);
                repaired++;
            }
        }
        if (repaired > 0) Paths.Log(L("  缺失 child 函数补齐: {0} 个", repaired));
        return repaired;
    }

    /// <summary>For diagnostics: returns a description of the "first semantic difference" between two code objects (including instruction index and field name).</summary>
    public static string? FirstDifference(UndertaleCode a, UndertaleCode b)
    {
        if (a.ArgumentsCount != b.ArgumentsCount) return $"ArgumentsCount {a.ArgumentsCount}->{b.ArgumentsCount}";
        if (a.LocalsCount != b.LocalsCount) return $"LocalsCount {a.LocalsCount}->{b.LocalsCount}";
        if (a.Instructions.Count != b.Instructions.Count) return L("指令数 {0}->{1}", a.Instructions.Count, b.Instructions.Count);
        for (int i = 0; i < a.Instructions.Count; i++)
        {
            var x = a.Instructions[i]; var y = b.Instructions[i];
            if (x.Kind != y.Kind) return $"[{i}] Kind {x.Kind}->{y.Kind}";
            if (x.ComparisonKind != y.ComparisonKind) return $"[{i}] Cmp {x.ComparisonKind}->{y.ComparisonKind}";
            if (x.Type1 != y.Type1) return $"[{i}] Type1 {x.Type1}->{y.Type1}";
            if (x.Type2 != y.Type2) return $"[{i}] Type2 {x.Type2}->{y.Type2}";
            if (x.TypeInst != y.TypeInst) return $"[{i}] TypeInst {x.TypeInst}->{y.TypeInst}";
            if (x.ValueShort != y.ValueShort) return $"[{i}] ValueShort {x.ValueShort}->{y.ValueShort}";
            if (x.ValueInt != y.ValueInt) return $"[{i}] ValueInt {x.ValueInt}->{y.ValueInt}";
            if (x.ValueLong != y.ValueLong) return $"[{i}] ValueLong {x.ValueLong}->{y.ValueLong}";
            if (!Nullable.Equals(x.ValueDouble, y.ValueDouble)) return $"[{i}] ValueDouble {x.ValueDouble}->{y.ValueDouble}";
            if (x.ReferenceType != y.ReferenceType) return $"[{i}] ReferenceType {x.ReferenceType}->{y.ReferenceType}";
            if (x.ArgumentsCount != y.ArgumentsCount) return $"[{i}] ArgumentsCount {x.ArgumentsCount}->{y.ArgumentsCount}";
            if (x.ExtendedKind != y.ExtendedKind) return $"[{i}] ExtendedKind {x.ExtendedKind}->{y.ExtendedKind}";
            var fx = x.ValueFunction?.Name?.Content ?? ""; var fy = y.ValueFunction?.Name?.Content ?? "";
            if (fx != fy) return $"[{i}] Function '{fx}'->'{fy}'";
            var vx = x.ValueVariable?.Name?.Content ?? ""; var vy = y.ValueVariable?.Name?.Content ?? "";
            if (vx != vy) return $"[{i}] Variable '{vx}'->'{vy}'";
            if ((int?)x.ValueVariable?.InstanceType != (int?)y.ValueVariable?.InstanceType) return $"[{i}] VarInstance";
            var sx = x.ValueString?.Resource?.Content ?? ""; var sy = y.ValueString?.Resource?.Content ?? "";
            if (sx != sy) return $"[{i}] String '{sx}'->'{sy}'";
        }
        return null;
    }

    /// <summary>**Semantic-level** bytecode comparison: compares what each instruction does, not how it is encoded in the file.
    ///
    /// Key lesson (measured data speaks): mods packed by Deltamod / GM3P re-serialize the whole data.win with UTMT,
    /// so **the encoded form of jump chains gets normalized** — semantics unchanged, bytes changed. Measured: for 60fps (frame rate only),
    /// a byte-and-field comparison reported 6046 objects as "changed"; semantic comparison left only single digits.
    /// Treating encoding noise as changes would bloat the diff layer to tens of thousands of objects, slow deployment down, and misreport mod conflicts.
    ///
    /// Therefore **pure encoding fields are ignored**: JumpOffset / Extra / SwapExtra / IntArgument (encoded form of jump chains and multi-word operands,
    /// regenerated by UTMT on write). All semantic fields are kept: Kind / Type1 / Type2 / ComparisonKind / TypeInst /
    /// ValueShort / ValueInt / ValueLong / ValueDouble / ReferenceType / ArgumentsCount /
    /// function references / variable references (name + InstanceType) / string references (content).</summary>
    public static bool SameCodeContent(UndertaleCode a, UndertaleCode b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.ArgumentsCount != b.ArgumentsCount || a.LocalsCount != b.LocalsCount) return false;
        return SameInstructions(a, b);
    }

    /// <summary>Compares only the **instruction stream**, ignoring **metadata** such as ArgumentsCount / LocalsCount.
    ///
    /// Why the distinction matters: GM3P/Deltamod repacking changes the local variable table, so many objects "look changed"
    /// while not a single instruction changed (a pure metadata difference with no behavioral impact).
    /// Measured for 60fps: SameCodeContent reports 6046 changed objects,
    /// most of which differ only in metadata; filtering by instruction stream shrinks the candidates dramatically, which is what makes source-level filtering meaningful.</summary>
    public static bool SameInstructions(UndertaleCode a, UndertaleCode b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Instructions.Count != b.Instructions.Count) return false;
        for (int i = 0; i < a.Instructions.Count; i++)
        {
            var x = a.Instructions[i]; var y = b.Instructions[i];
            if (x.Kind != y.Kind || x.ComparisonKind != y.ComparisonKind) return false;
            if (x.Type1 != y.Type1 || x.Type2 != y.Type2 || x.TypeInst != y.TypeInst) return false;
            if (x.ValueShort != y.ValueShort || x.ValueInt != y.ValueInt || x.ValueLong != y.ValueLong) return false;
            if (!Nullable.Equals(x.ValueDouble, y.ValueDouble)) return false;
            if (x.ReferenceType != y.ReferenceType || x.ArgumentsCount != y.ArgumentsCount) return false;
            if (x.ExtendedKind != y.ExtendedKind) return false;
            if ((x.ValueFunction?.Name?.Content ?? "") != (y.ValueFunction?.Name?.Content ?? "")) return false;
            if ((x.ValueVariable?.Name?.Content ?? "") != (y.ValueVariable?.Name?.Content ?? "")) return false;
            if ((int?)x.ValueVariable?.InstanceType != (int?)y.ValueVariable?.InstanceType) return false;
            if ((x.ValueString?.Resource?.Content ?? "") != (y.ValueString?.Resource?.Content ?? "")) return false;
        }
        return true;
    }

    /// <summary>Compares two data.win files and returns the set of code object names changed relative to the baseline (including additions).</summary>
    public static HashSet<string> DiffCodeObjects(UndertaleData baseline, UndertaleData modified)
    {
        var changed = new HashSet<string>(StringComparer.Ordinal);
        var byName = new Dictionary<string, UndertaleCode>(StringComparer.Ordinal);
        foreach (var c in baseline.Code)
        {
            var n = c.Name?.Content;
            if (!string.IsNullOrEmpty(n)) byName[n] = c;
        }
        foreach (var m in modified.Code)
        {
            var name = m.Name?.Content;
            if (string.IsNullOrEmpty(name)) continue;
            if (!byName.TryGetValue(name, out var b) || !SameCodeContent(b, m)) changed.Add(name);
        }
        return changed;
    }
}
