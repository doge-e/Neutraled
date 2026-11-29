using UndertaleModLib;
using UndertaleModLib.Models;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>
/// Bytecode-level copying of code objects (references.codes).
/// Copies the specified code objects from a mod's ref/data.win into the target base, including:
///   - function remapping (looks up the target Functions by name, creating missing ones)
///   - variable remapping (keyed by both InstanceType + Name)
///   - string remapping (looked up by content in the target string pool)
///   - child entries (attached to the parent code and kept adjacent in the Code list)
///   - object index remapping (TypeInst / PushI immediates)
/// </summary>
public static class RefCopy
{
    public static int Copy(UndertaleData dst, UndertaleData src, IEnumerable<string> codeNames,
        HashSet<string> overrideNames, HashSet<string>? baseModified)
    {
        var strPool = new Dictionary<string, UndertaleString>(StringComparer.Ordinal);
        var varMap = new Dictionary<(int, string), UndertaleVariable>();
        var fnMap = new Dictionary<string, UndertaleFunction>(StringComparer.Ordinal);
        var copied = new List<string>();
        int skipped = 0, replaced = 0;

        foreach (var name in codeNames.Distinct())
        {
            if (baseModified != null && baseModified.Contains(name) && !overrideNames.Contains(name))
            {
                Paths.Log(L("    [跳过] {0}（基底已改动，未声明 override）", name));
                skipped++;
                continue;
            }

            var srcCode = src.Code.FirstOrDefault(c => c.Name?.Content == name);
            if (srcCode == null) { Paths.Log(L("    [警告] 源缺少代码对象: {0}", name)); skipped++; continue; }

            // Important: **the existing entry with the same name must be reused**; never create a new one with CreateEmptyEntry.
            // Measured (--verify-refcopy, 20 samples): creating one leaves a duplicate entry with the same name, and deployment/the game look up Code.ByName()
            // which returns the **first** one (the old, unmodified entry) → changes to references.codes silently have no effect.
            var dstCode = dst.Code.FirstOrDefault(c => c.Name?.Content == name);
            if (dstCode == null) dstCode = UndertaleCode.CreateEmptyEntry(dst, name);
            var reused = dstCode.Instructions.Count > 0;
            dstCode.Instructions.Clear();
            dstCode.ArgumentsCount = srcCode.ArgumentsCount;
            dstCode.LocalsCount = srcCode.LocalsCount;
            dstCode.WeirdLocalFlag = srcCode.WeirdLocalFlag;
            if (reused) replaced++;

            foreach (var ins in srcCode.Instructions)
                dstCode.Instructions.Add(CopyInstruction(ins, dst, src, strPool, varMap, fnMap));

            // Copy the child entries (attached right after the target code so they stay adjacent in the Code list)
            if (srcCode.ChildEntries?.Count > 0)
            {
                int parentIdx = dst.Code.IndexOf(dstCode);
                foreach (var child in srcCode.ChildEntries)
                {
                    var cname = child.Name?.Content;
                    if (string.IsNullOrEmpty(cname)) continue;
                    var existing = dst.Code.FirstOrDefault(c => c.Name?.Content == cname);
                    if (existing != null) continue;

                    var dstChild = UndertaleCode.CreateEmptyEntry(dst, cname);
                    dstChild.Instructions.Clear();
                    dstChild.ArgumentsCount = child.ArgumentsCount;
                    dstChild.LocalsCount = child.LocalsCount;
                    dstChild.WeirdLocalFlag = child.WeirdLocalFlag;
                    foreach (var ins in child.Instructions)
                        dstChild.Instructions.Add(CopyInstruction(ins, dst, src, strPool, varMap, fnMap));

                    // Move it right after the parent (UTMT associates children by adjacent index in the Code list when reading back)
                    dst.Code.Remove(dstChild);
                    parentIdx = dst.Code.IndexOf(dstCode);
                    if (parentIdx >= 0) dst.Code.Insert(parentIdx + 1, dstChild);
                }
            }

            copied.Add(name);
        }

        Paths.Log(L("    引用复制: {0} 个代码对象（其中 {1} 个是**替换**已有条目）/ {2} 跳过（函数补 {3} 个）", copied.Count, replaced, skipped, fnMap.Count));
        if (copied.Count > 0 && replaced == 0)
            Paths.Log(L("    [警告] 没有任何条目被替换 —— 若目标里本该有同名对象，说明复制成了新增而不是覆盖（会静默失效）"));
        RepairFunctions(dst);
        return copied.Count;
    }

    private static UndertaleInstruction CopyInstruction(UndertaleInstruction src, UndertaleData dst, UndertaleData srcData,
        Dictionary<string, UndertaleString> strPool, Dictionary<(int, string), UndertaleVariable> varMap,
        Dictionary<string, UndertaleFunction> fnMap)
    {
        // ⚠ Assignment order is life-or-death (measured conclusion, see --probe-selftest):
        //    ValueInt / ValueLong / ValueDouble share the same 8 bytes of storage;
        //    and **the ReferenceType setter rewrites that storage** (re-encodes the value according to the type).
        //    Therefore: all "metadata fields" must be set first and the **value field last**, otherwise double constants get corrupted
        //    (denormal garbage like 0.7 → 8.49E-315).
        //    This once corrupted every numeric literal that references.codes copied across files.
        var ni = new UndertaleInstruction
        {
            Kind = src.Kind,
            ComparisonKind = src.ComparisonKind,
            Type1 = src.Type1,
            Type2 = src.Type2,
            TypeInst = src.TypeInst,
            ReferenceType = src.ReferenceType,   // ← must come before the value fields
            // The jump-chain encoding fields must be **copied verbatim** (measured: zeroing them makes all 60/60 fail to decompile).
            // They encode the jump chain from the source file and are exactly why the remaining 7% of control flow still fails when copies cross files;
            // for such objects use --layer-from-base instead (source-level recompilation, unaffected by the encoding).
            JumpOffset = src.JumpOffset,
            ArgumentsCount = src.ArgumentsCount,
            Extra = src.Extra,
            SwapExtra = src.SwapExtra,
            ExtendedKind = src.ExtendedKind,
            IntArgument = src.IntArgument,
            // ---- Value fields: set last, in order Short → Int → Long → Double ----
            ValueShort = src.ValueShort,
            ValueInt = src.ValueInt,
            ValueLong = src.ValueLong,
            ValueDouble = src.ValueDouble
        };

        // Function reference
        if (src.ValueFunction != null)
        {
            var fname = src.ValueFunction.Name?.Content;
            if (!string.IsNullOrEmpty(fname))
            {
                var fn = dst.Functions.FirstOrDefault(f => f.Name?.Content == fname);
                if (fn == null)
                {
                    fn = new UndertaleFunction
                    {
                        Name = dst.Strings.MakeString(fname),
                        Occurrences = 0,
                        FirstAddress = null
                    };
                    dst.Functions.Add(fn);
                }
                ni.ValueFunction = fn;
                fnMap[fname] = fn;
            }
        }

        // Variable reference (keyed by InstanceType + Name)
        if (src.ValueVariable != null)
        {
            var vname = src.ValueVariable.Name?.Content;
            var itype = (int)src.ValueVariable.InstanceType;
            if (!string.IsNullOrEmpty(vname))
            {
                var key = (itype, vname);
                if (!varMap.TryGetValue(key, out var v))
                {
                    v = dst.Variables.FirstOrDefault(x =>
                        (int)x.InstanceType == itype && x.Name?.Content == vname);
                    if (v == null)
                    {
                        v = new UndertaleVariable
                        {
                            Name = dst.Strings.MakeString(vname),
                            InstanceType = src.ValueVariable.InstanceType,
                            VarID = (int)dst.VarCount1
                        };
                        dst.Variables.Add(v);
                        dst.VarCount1++;
                        dst.VarCount2++;
                    }
                    varMap[key] = v;
                }
                ni.ValueVariable = v;
            }
        }

        // String reference
        if (src.ValueString?.Resource != null)
        {
            var content = src.ValueString.Resource.Content;
            if (content != null)
            {
                if (!strPool.TryGetValue(content, out var s))
                {
                    s = dst.Strings.MakeString(content);
                    strPool[content] = s;
                }
                ni.ValueString = new UndertaleResourceById<UndertaleString, UndertaleChunkSTRG>(s);
            }
        }

        return ni;
    }

    /// <summary>Fills in Occurrences/FirstAddress for referenced functions that have occ=0 (needed by UTMT when writing and by the game when loading).</summary>
    public static void RepairFunctions(UndertaleData data)
    {
        int fixedCount = 0;
        foreach (var fn in data.Functions)
        {
            var name = fn.Name?.Content;
            if (string.IsNullOrEmpty(name)) continue;
            if (fn.Occurrences > 0 && fn.FirstAddress != null) continue;

            // Find the code objects that reference this function
            foreach (var code in data.Code)
            {
                bool found = false;
                foreach (var ins in code.Instructions)
                {
                    if (ins.ValueFunction == fn) { found = true; break; }
                }
                if (found)
                {
                    fn.Occurrences = 1;
                    fn.FirstAddress = code.Instructions.Count > 0 ? code.Instructions[0] : null;
                    fixedCount++;
                    break;
                }
            }
        }
        if (fixedCount > 0) Paths.Log(L("    函数修复: {0} 个补齐 Occurrences", fixedCount));
    }
}
