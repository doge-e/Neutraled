using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Decompiler;
using Underanalyzer.Decompiler;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>
/// Source-level diff layer - turns a "whole-package data.win" mod into a **stackable source patch layer**.
///
/// Why this is needed: whole-package mods are mutually exclusive by nature (one data.win base per chapter). Coexisting means merging,
/// and bytecode-level merging dies on "resource-pool indexes are not portable" (Deltamod/GM3P packaging rebuilds the resource pool;
/// measured: strings +278 / functions +8 / variables +252, every index-typed operand shifts).
///
/// This module takes another route: **move source, not bytecode**.
///   1) instruction-level diff -> candidate set (fast, but full of "index shift" noise)
///   2) decompile the candidate objects -> **compare the decompiled text**. Index shifts do not change the decompiled text (indexes are already resolved to names),
///      only real semantic changes do -> the noise filters itself out
///   3) objects that really changed -> export as GML source + the patches section of mod.json
///      -> the **target base recompiles it itself** at deploy time, indexes are assigned by the target, and the index problem disappears completely
///
/// Output:
///   mods/NAME/AUTHOR/chapterN/mod.json      (patches list, no references.assets)
///   mods/NAME/AUTHOR/chapterN/patches/*.gml (one file per changed object)
///   mods/NAME/AUTHOR/chapterN/LAYER_REPORT.txt
/// </summary>
public static class LayerFromBase
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static int Extract(string gameRoot, string sourceWin, string? chapter, string? name, string? author,
        string? baselineOverride = null, bool dryRun = false, int maxObjects = 4000, bool verbose = false)
    {
        Console.WriteLine(L("===== 源码级差异层提取（--layer-from-base）====="));
        if (!File.Exists(sourceWin)) { Console.WriteLine(L("[错误] 找不到: ") + sourceWin); return 1; }

        chapter ??= DiffLayer.InferChapterFromPath(sourceWin);
        if (chapter == null) { Console.WriteLine(L("[错误] 无法推断章节，请用 --chapter chapterN")); return 1; }
        chapter = chapter.ToLowerInvariant();

        var baselinePath = baselineOverride ?? Paths.BackupDataWin(gameRoot, chapter);
        if (!File.Exists(baselinePath)) { Console.WriteLine(L("[错误] 缺少官方基线: ") + baselinePath); return 1; }

        Console.WriteLine(L("  源:   ") + sourceWin);
        Console.WriteLine(L("  基线: ") + baselinePath);
        Console.WriteLine(L("  章节: ") + chapter);

        var baseData = Injector.Load(baselinePath);
        var modData = Injector.Load(sourceWin);

        // ---------- 1) instruction-level diff -> candidates ----------
        var baseByName = new Dictionary<string, UndertaleCode>(StringComparer.Ordinal);
        foreach (var c in baseData.Code)
        {
            var n = c.Name?.Content;
            if (!string.IsNullOrEmpty(n)) baseByName[n] = c;
        }

        var candidates = new List<(string name, UndertaleCode mod, UndertaleCode? bas)>();
        int addedCount = 0, changedCount = 0, metaOnly = 0, childSkipped = 0;
        foreach (var c in modData.Code)
        {
            var n = c.Name?.Content;
            if (string.IsNullOrEmpty(n)) continue;
            // ★ Sub-entries (nested struct/closure/anonymous functions inside a function) are not emitted separately: their source comes out with the parent entry's decompiled
            //   text (measured on DOJO: gml_Script____struct___1_... and gml_Script_dj_xxx are both sub-entries;
            //   decompiling them on their own reports "Expected code entry to be root level").
            if (c.ParentEntry != null) { childSkipped++; continue; }
            if (!baseByName.TryGetValue(n, out var b)) { candidates.Add((n, c, null)); addedCount++; continue; }
            // Only the local-variable table and similar metadata differ -> not a behavior change, not a candidate (otherwise 60fps would report 6000+ false positives)
            if (PreWriteRepairs.SameInstructions(b, c)) { metaOnly++; continue; }
            candidates.Add((n, c, b)); changedCount++;
        }
        Console.WriteLine(L("  指令级候选: 改动 {0} + 新增 {1} = {2}（另排除 {3} 个纯元数据差异、{4} 个子条目）", changedCount, addedCount, candidates.Count, metaOnly, childSkipped));

        if (candidates.Count > maxObjects)
        {
            Console.WriteLine(L("  [警告] 候选超过上限 {0}，只处理前 {1} 个（其余见报告）", maxObjects, maxObjects));
            candidates = candidates.Take(maxObjects).ToList();
        }

        // ---------- 2) decompile + source-text comparison (noise filter) ----------
        var gctxBase = new GlobalDecompileContext(baseData);
        var gctxMod = new GlobalDecompileContext(modData);

        var real = new List<(string name, string source)>();
        var failed = new List<(string name, string reason)>();
        var samples = new List<(string name, string diff)>();
        var noise = 0;

        for (int i = 0; i < candidates.Count; i++)
        {
            var (nm, modCode, baseCode) = candidates[i];
            if ((i + 1) % 500 == 0) Console.WriteLine(L("    ...已处理 {0}/{1}", i + 1, candidates.Count));

            string src;
            try { src = Decompile(gctxMod, modCode); }
            catch (Exception ex) { failed.Add((nm, Short(ex.Message))); continue; }
            if (string.IsNullOrWhiteSpace(src)) { failed.Add((nm, "decompile result is empty")); continue; }

            if (baseCode == null) { real.Add((nm, src)); continue; }   // New object: a real change to begin with

            string baseSrc;
            try { baseSrc = Decompile(gctxBase, baseCode); }
            catch (Exception ex) { failed.Add((nm, "baseline decompile failed: " + Short(ex.Message))); continue; }

            var ns = Normalize(src); var nb = Normalize(baseSrc);
            if (ns != nb)
            {
                real.Add((nm, src));
                if (samples.Count < 5) samples.Add((nm, FirstDiff(nb, ns)));
                if (verbose && real.Count <= 12)
                    Console.WriteLine(L("    [真改动] {0}（{1} 字符）", nm, src.Length));
            }
            else noise++;
        }

        Console.WriteLine(L("  源码级过滤: 真实改动 {0} / 索引噪声 {1} / 反编译失败 {2}", real.Count, noise, failed.Count));

        // ---------- 2.5) new rooms ----------
        //   ★ Rooms **do not appear** in the instruction-level diff (they are ROOM-section resources, not code entries), which is why the earlier dojo conversion reported
        //     "0 cannot be expressed" while still missing room_dojo - a code diff simply cannot see it. Here we compare room-name sets explicitly.
        //   Rooms that already exist in the baseline are left untouched; new ones are expressed only as **empty rooms** (the room of an entry-type mod is just a canvas; the scenery is all drawn
        //   by the objects' own Draw). Rooms with instances/tiles/layers/creation code/enabled background need full room serialization => report.
        var roomDecls = new List<Dictionary<string, object?>>();
        var roomRich = new List<string>();
        foreach (var r in modData.Rooms)
        {
            var rn = r.Name?.Content;
            if (string.IsNullOrEmpty(rn)) continue;
            if (baseData.Rooms.Any(b => string.Equals(b.Name?.Content, rn, StringComparison.Ordinal))) continue;
            int inst = r.GameObjects?.Count ?? 0, tiles = r.Tiles?.Count ?? 0, layers = r.Layers?.Count ?? 0;
            int bgOn = r.Backgrounds?.Count(b => b.Enabled) ?? 0;
            bool hasCode = r.CreationCodeId != null;
            if (inst > 0 || tiles > 0 || layers > 0 || bgOn > 0 || hasCode)
            {
                roomRich.Add($"  {rn}  instances {inst} / tiles {tiles} / layers {layers} / backgrounds enabled {bgOn} / creation code {(hasCode ? "yes" : "no")}");
                continue;
            }
            var rd = new Dictionary<string, object?>
            {
                ["name"] = rn,
                ["width"] = r.Width,
                ["height"] = r.Height,
                ["speed"] = r.Speed,
                ["persistent"] = r.Persistent,
                ["flags"] = (int)r.Flags,
                ["backgroundColor"] = (long)r.BackgroundColor,
                ["drawBackgroundColor"] = r.DrawBackgroundColor
            };
            var vws = new List<Dictionary<string, object?>>();
            if (r.Views != null)
                for (int vi = 0; vi < r.Views.Count; vi++)
                {
                    var v = r.Views[vi];
                    if (!v.Enabled) continue;
                    var vd = new Dictionary<string, object?>
                    {
                        ["index"] = vi,
                        ["portX"] = v.PortX, ["portY"] = v.PortY,
                        ["portWidth"] = v.PortWidth, ["portHeight"] = v.PortHeight,
                        ["viewX"] = v.ViewX, ["viewY"] = v.ViewY,
                        ["viewWidth"] = v.ViewWidth, ["viewHeight"] = v.ViewHeight,
                        ["speedX"] = v.SpeedX, ["speedY"] = v.SpeedY,
                        ["borderX"] = v.BorderX, ["borderY"] = v.BorderY
                    };
                    var vo = v.ObjectId?.Name?.Content;
                    if (!string.IsNullOrEmpty(vo)) vd["object"] = vo;
                    vws.Add(vd);
                }
            if (vws.Count > 0) rd["views"] = vws;
            roomDecls.Add(rd);
        }
        if (roomDecls.Count > 0) Console.WriteLine(L("  新增房间: {0} 个（空房间，写入 mod.json 的 rooms 段）", roomDecls.Count));
        if (roomRich.Count > 0) Console.WriteLine(L("  [房间有内容] {0} 个新增房间带实例/图块/层，暂时表达不了（见报告）", roomRich.Count));

        if (real.Count == 0 && roomDecls.Count == 0 && roomRich.Count == 0)
        {
            Console.WriteLine(L("[结论] 相对基线没有真实语义改动（差异全是索引位移噪声），无需生成层"));
            return 0;
        }

        // ---------- 3) output ----------
        var layerName = string.IsNullOrWhiteSpace(name) ? "layer_" + Path.GetFileName(Path.GetDirectoryName(sourceWin) ?? "mod") : name!;
        var layerAuthor = string.IsNullOrWhiteSpace(author) ? "converted" : author!;
        var id = "layer." + DeltaImport.Sanitize(layerName) + "." + DeltaImport.Sanitize(layerAuthor);
        var modRoot = Path.Combine(Paths.NeutraledRoot(gameRoot), "mods", DeltaImport.Sanitize(layerName), DeltaImport.Sanitize(layerAuthor), chapter);

        Console.WriteLine(L("  层: {0} / {1} / {2}  id={3}", layerName, layerAuthor, chapter, id));
        if (dryRun) { Console.WriteLine(L("  [dry-run] 不写盘")); return 0; }

        var patchDir = Path.Combine(modRoot, "patches");
        var gmlDir = Path.Combine(modRoot, "gml");
        var objectsDir = Path.Combine(modRoot, "objects");   // event source of new objects (referenced by the objects section of mod.json)
        Directory.CreateDirectory(patchDir);
        Directory.CreateDirectory(gmlDir);

        // The two kinds of artifacts go through **different mechanisms** (this was learned the hard way):
        //   changed (already exists in the target) -> patches: whole-script overwrite, the target must exist
        //   new (absent in the target) -> gml/: imported by the Injector as a **new script** (gml_Script_<name>)
        //                       note that only gml_Script_* can be expressed this way; gml_Object_* events and the like have no such mechanism -> go into the report
        var patches = new List<Dictionary<string, object?>>();
        var newScripts = new List<string>();
        // New objects (including new events attached to existing objects) -> the objects section of mod.json; key = object name
        var objByName = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
        var objEventCount = 0;
        var missingRefs = new List<string>();        // resources referenced by new objects but missing from the baseline (sprites/parent objects/masks)
        var headDiffs = new List<string>();          // header differences of existing objects (the layer cannot express them; the base's values are used at deploy time)
        var headChecked = new HashSet<string>(StringComparer.Ordinal);   // headers are compared only once
        var unexpressible = new List<string>();
        var conflicts = new List<string>();          // collides with a built-in Neutraled patch -> write patch_skip
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (nm, src) in real.OrderBy(x => x.name, StringComparer.Ordinal))
        {
            bool isAdded = !baseByName.ContainsKey(nm);
            if (isAdded)
            {
                // ★ Both prefixes count as a "new script": gml_Script_xxx and gml_GlobalScript_xxx (DELTARUNE stores most of its function library
                //   under the latter - all 150 dj_* functions of DOJO are gml_GlobalScript_*; early versions only recognized the former => they all landed in "cannot express").
                var stripped = StripScriptPrefix(nm);
                if (stripped != null)
                {
                    var file = SafeFileName(stripped) + ".gml";
                    var kk = 1;
                    while (!used.Add("g:" + file)) { file = SafeFileName(stripped) + "_" + (kk++) + ".gml"; }
                    File.WriteAllText(Path.Combine(gmlDir, file), src);
                    newScripts.Add(nm);
                    continue;
                }
                // ★ New object events (dojo's obj_dojo_Create_0 and the like) -> the objects section of mod.json:
                //   the Injector 2.6 section really creates/reuses the object in data.win and attaches this source as compiled event code.
                //   Two gates decide: "code entry name + the object really exists in the mod data". An entry whose name matches but whose object does not exist
                //   (for example the Create code of a new room) must not be guessed; it still goes into "cannot express".
                if (ObjectEvents.TrySplitCodeName(nm, out var ownerName, out var evType, out var evSub)
                    && modData.GameObjects.ByName(ownerName) != null)
                {
                    var of = nm + ".gml";    // use the code entry name as the file name: unique, and it lines up with the entry in data.win at a glance
                    Directory.CreateDirectory(objectsDir);   // create the directory only when there really are new objects (avoids empty-directory noise)
                    File.WriteAllText(Path.Combine(objectsDir, of), src);
                    var decl = GetObjectDecl(objByName, ownerName);
                    ((List<Dictionary<string, object?>>)decl["events"]!).Add(new Dictionary<string, object?>
                    {
                        ["type"] = evType,
                        ["subtype"] = evSub,
                        ["file"] = "objects/" + of
                    });
                    objEventCount++;

                    // ★ Header fields are written only when "the object does not exist in the baseline" (= genuinely new); existing objects only get events, and their headers stay as the base has them
                    //   (otherwise the baseline object's header would be rewritten with the mod's values, which silently modifies an object we do not own).
                    var baseObj = baseData.GameObjects.ByName(ownerName);
                    if (baseObj == null)
                    {
                        if (!decl.ContainsKey("visible"))
                        {
                            var mo = modData.GameObjects.ByName(ownerName)!;
                            decl["visible"] = mo.Visible;
                            decl["solid"] = mo.Solid;
                            decl["persistent"] = mo.Persistent;
                            decl["depth"] = mo.Depth;
                            var spName = mo.Sprite?.Name?.Content;
                            var paName = mo.ParentId?.Name?.Content;
                            var mkName = mo.TextureMaskId?.Name?.Content;
                            if (!string.IsNullOrEmpty(spName)) decl["sprite"] = spName;
                            if (!string.IsNullOrEmpty(paName)) decl["parent"] = paName;
                            if (!string.IsNullOrEmpty(mkName)) decl["mask"] = mkName;

                            // resource gap: sprites/parent objects/masks referenced by the new object are missing from the baseline
                            // => this layer must ship its own sprites/ pack (--export-packs), otherwise the object "exists but cannot be drawn".
                            if (!string.IsNullOrEmpty(spName) && baseData.Sprites.ByName(spName!) == null)
                                missingRefs.Add(ownerName + ": missing sprite " + spName);
                            if (!string.IsNullOrEmpty(paName) && baseData.GameObjects.ByName(paName!) == null)
                                missingRefs.Add(ownerName + ": missing parent object " + paName);
                            if (!string.IsNullOrEmpty(mkName) && baseData.Sprites.ByName(mkName!) == null)
                                missingRefs.Add(ownerName + ": missing mask " + mkName);
                        }
                    }
                    else if (headChecked.Add(ownerName))
                    {
                        // existing object: the layer can only add events and cannot express header changes => compare field by field and report any difference (never drop it silently)
                        var mo = modData.GameObjects.ByName(ownerName)!;
                        var diffs = new List<string>();
                        if (mo.Visible != baseObj.Visible) diffs.Add($"visible {baseObj.Visible}→{mo.Visible}");
                        if (mo.Solid != baseObj.Solid) diffs.Add($"solid {baseObj.Solid}→{mo.Solid}");
                        if (mo.Persistent != baseObj.Persistent) diffs.Add($"persistent {baseObj.Persistent}→{mo.Persistent}");
                        if (mo.Depth != baseObj.Depth) diffs.Add($"depth {baseObj.Depth}→{mo.Depth}");
                        var s1 = mo.Sprite?.Name?.Content; var s0 = baseObj.Sprite?.Name?.Content;
                        if (!string.Equals(s1, s0, StringComparison.Ordinal)) diffs.Add($"sprite {s0 ?? "(none)"}→{s1 ?? "(none)"}");
                        var p1 = mo.ParentId?.Name?.Content; var p0 = baseObj.ParentId?.Name?.Content;
                        if (!string.Equals(p1, p0, StringComparison.Ordinal)) diffs.Add($"parent {p0 ?? "(none)"}→{p1 ?? "(none)"}");
                        var m1 = mo.TextureMaskId?.Name?.Content; var m0 = baseObj.TextureMaskId?.Name?.Content;
                        if (!string.Equals(m1, m0, StringComparison.Ordinal)) diffs.Add($"mask {m0 ?? "(none)"}→{m1 ?? "(none)"}");
                        if (diffs.Count > 0) headDiffs.Add(ownerName + ": " + string.Join(", ", diffs));
                    }
                    continue;
                }
                unexpressible.Add(nm);   // other new entries (sequences/other new resources, and code entries belonging to no known object): neither patch nor gml can express them
                continue;
            }

            // ★ targets that collide with built-in Neutraled patches: Neutraled itself does find/replace on these objects
            //   (the "Mod settings" row in the settings menu / modulo / key dispatch, the save-menu loop, audio hooks...), and a whole-script overwrite would wipe out those
            //   injection points too - measured: after the 60 FPS layer overwrote obj_darkcontroller_Draw_0,
            //   the "Mod settings" row and "Return to Title" in the settings menu overlapped on the same y (4 rows stacked at y=395).
            //   => no patch file is produced; instead the target is written into patch_skip in mod.json (the Injector prints [skipped] at deploy time).
            if (Injector.IsReservedPatchTarget(nm)) { conflicts.Add(nm); continue; }

            var pf = SafeFileName(nm) + ".gml";
            var k = 1;
            while (!used.Add("p:" + pf)) { pf = SafeFileName(nm) + "_" + (k++) + ".gml"; }
            File.WriteAllText(Path.Combine(patchDir, pf), src);
            patches.Add(new Dictionary<string, object?> { ["target"] = nm, ["file"] = "patches/" + pf });
        }

        var modJson = new Dictionary<string, object?>
        {
            ["id"] = id,
            ["name"] = layerName,
            ["author"] = layerAuthor,
            ["version"] = "1.0.0",
            ["enabled"] = true,
            ["description"] = $"Source-level diff layer: extracted by decompiling {Path.GetFileName(sourceWin)} against the official baseline (changed {patches.Count} objects → patches; new scripts {newScripts.Count} → gml/"
                + (objByName.Count > 0 ? $"; new objects {objByName.Count} / events {objEventCount} → objects/" : "")
                + (roomDecls.Count > 0 ? $"; new rooms {roomDecls.Count} → rooms" : "")
                + (conflicts.Count > 0 ? $"; {conflicts.Count} targets collide with Neutraled built-in patches → patch_skip" : ""),
            ["patches"] = patches
        };
        if (conflicts.Count > 0) modJson["patch_skip"] = conflicts;
        // New objects (including new events attached to existing objects) -> the Injector 2.6 section creates the object in data.win accordingly
        if (objByName.Count > 0) modJson["objects"] = objByName.Values.ToList();
        // New rooms -> the Injector 2.7 section creates empty rooms and appends them to RoomOrder (the room_goto index is the position in RoomOrder)
        if (roomDecls.Count > 0) modJson["rooms"] = roomDecls;
        File.WriteAllText(Path.Combine(modRoot, "mod.json"), JsonSerializer.Serialize(modJson, JsonOpts));

        var report = new System.Text.StringBuilder();
        report.AppendLine("===== Source-Level Diff Layer Report =====");
        report.AppendLine("Source:      " + sourceWin);
        report.AppendLine("Baseline:    " + baselinePath);
        report.AppendLine("Chapter:     " + chapter);
        report.AppendLine("Instruction-level candidates: changed " + changedCount + " / added " + addedCount + " (excluded " + metaOnly + " metadata-only differences)");
        report.AppendLine("Source-level filter: real changes " + real.Count + " / index noise " + noise + " / failed " + failed.Count);
        report.AppendLine();
        if (samples.Count > 0)
        {
            report.AppendLine("--- Change samples (baseline → modified, first differing line of each) ---");
            foreach (var (nm, d) in samples) { report.AppendLine("  " + nm); report.AppendLine("    " + d); }
            report.AppendLine();
        }
        if (objByName.Count > 0)
        {
            report.AppendLine("--- New objects / new events (written to the objects section of mod.json; Injector 2.6 creates the object or attaches the event) ---");
            foreach (var (on, decl) in objByName.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                report.AppendLine("  " + on
                    + (decl.ContainsKey("sprite") ? "  sprite " + decl["sprite"] : "")
                    + (decl.ContainsKey("parent") ? "  parent " + decl["parent"] : "")
                    + (decl.ContainsKey("visible")
                        ? "  [new] visible=" + decl["visible"] + " solid=" + decl["solid"] + " persistent=" + decl["persistent"] + " depth=" + decl["depth"]
                        : "  [object already in baseline, only adding events]"));
                foreach (var ev in (List<Dictionary<string, object?>>)decl["events"]!)
                    report.AppendLine("    " + ev["type"] + "(" + ev["subtype"] + ") ← " + ev["file"]);
            }
            report.AppendLine();
        }
        if (roomDecls.Count > 0)
        {
            report.AppendLine("--- New rooms (written to the rooms section of mod.json; Injector 2.7 creates empty rooms and appends them to the end of RoomOrder) ---");
            report.AppendLine("    Rooms do not appear in the instruction-level diff (ROOM-section resources, not code entries) ⇒ earlier versions missed them,");
            report.AppendLine("    yet entry-type mods (dojo's room_goto(147)) depend on them. Index = its position in RoomOrder.");
            foreach (var rd in roomDecls)
                report.AppendLine("  " + rd["name"] + "  " + rd["width"] + "x" + rd["height"]
                    + "  speed " + rd["speed"] + "  persistent " + rd["persistent"] + "  flags " + rd["flags"]
                    + ((rd.ContainsKey("views") ? "  views enabled: " + ((List<Dictionary<string, object?>>)rd["views"]!).Count : "")));
            report.AppendLine();
        }
        if (roomRich.Count > 0)
        {
            report.AppendLine("--- New rooms with content (the layer cannot express these yet) ---");
            report.AppendLine("    The layer only creates **empty rooms**: rooms with instances/tiles/layers/creation code/enabled backgrounds need full room serialization,");
            report.AppendLine("    so for now they can only be expressed by a full-package base. The rooms below **do not exist** after deployment (room_goto will fail).");
            foreach (var x in roomRich) report.AppendLine(x);
            report.AppendLine();
        }
        if (missingRefs.Count > 0)
        {
            report.AppendLine("--- Missing resources (new objects reference resources absent from the baseline) ---");
            report.AppendLine("    After deployment these objects will exist but cannot be drawn / cannot find their parent objects;");
            report.AppendLine("    this layer needs to bundle its own asset pack (export sprites/ with Neutraled\\builder --export-packs), or make sure the base really contains these names.");
            foreach (var x in missingRefs) report.AppendLine("  " + x);
            report.AppendLine();
        }
        if (headDiffs.Count > 0)
        {
            report.AppendLine("--- Header differences (header changes of existing objects; the layer cannot express them) ---");
            report.AppendLine("    The layer only adds events to existing objects; it does not change their visible/solid/persistent/depth/sprite/parent/mask;");
            report.AppendLine("    after deployment these fields keep the **base** values (= the change is lost). If it matters, put the object into a full-package base mod.");
            foreach (var x in headDiffs) report.AppendLine("  " + x);
            report.AppendLine();
        }
        if (unexpressible.Count > 0)
        {
            report.AppendLine("--- New entries that cannot be expressed (first 100) ---");
            report.AppendLine("    These are entries added by the mod that are not gml_Script_*/gml_GlobalScript_* and do not belong to any **known object**");
            report.AppendLine("    (for example new rooms, sequences, other resource tables). patch needs an existing target, gml/ only adds scripts, the objects section only handles object events");
            report.AppendLine("    → so for now they can only be expressed by a full-package base.");
            foreach (var n in unexpressible.Take(100)) report.AppendLine("  " + n);
            if (unexpressible.Count > 100) report.AppendLine("  ... (" + (unexpressible.Count - 100) + " more omitted)");
            report.AppendLine();
        }
        if (conflicts.Count > 0)
        {
            report.AppendLine("--- Collisions with Neutraled built-in patches (written to patch_skip in mod.json; these changes **do not take effect**) ---");
            report.AppendLine("    Neutraled itself find/replaces these code objects (the Mod Settings row in the settings menu / modulo / key dispatch,");
            report.AppendLine("    the save-menu loop, audio hooks...). A whole-script overwrite would wipe out those injection points too (real incident: in the settings menu");
            report.AppendLine("    the Mod Settings row and Return to Title overlapped at the same y) ⇒ the layer gives up on these targets.");
            foreach (var n in conflicts.OrderBy(x => x, StringComparer.Ordinal)) report.AppendLine("  " + n);
            report.AppendLine();
        }
        report.AppendLine("--- Real changed objects (patch generated) ---");
        foreach (var (nm, src) in real.OrderBy(x => x.name)) report.AppendLine("  " + nm + "  (" + src.Length + " chars)");
        if (failed.Count > 0)
        {
            report.AppendLine();
            report.AppendLine("--- Decompile failures (these changes **do not take effect** and need separate handling) ---");
            foreach (var (nm, rs) in failed.Take(200)) report.AppendLine("  " + nm + "  ← " + rs);
            if (failed.Count > 200) report.AppendLine("  ... (" + (failed.Count - 200) + " more omitted)");
        }
        report.AppendLine();
        report.AppendLine("Note: this layer has no references.assets, so it **does not compete as a base** and can be stacked on any base.");
        report.AppendLine("      If another mod changes the same object, the deployment conflict report will point it out; exclude it with patch_skip when needed.");
        File.WriteAllText(Path.Combine(modRoot, "LAYER_REPORT.txt"), report.ToString());

        Console.WriteLine(L("  产物: ") + modRoot);
        Console.WriteLine(L("    patches/  {0} 个 .gml（覆盖已存在对象）", patches.Count));
        Console.WriteLine(L("    gml/      {0} 个 .gml（作为新脚本导入）", newScripts.Count));
        if (objByName.Count > 0)
            Console.WriteLine(L("    objects/  {0} 个 .gml（{1} 个新增对象 / {2} 个事件，写入 mod.json 的 objects 段）", objEventCount, objByName.Count, objEventCount));
        if (roomDecls.Count > 0)
            Console.WriteLine(L("    rooms      {0} 个空房间（写入 mod.json 的 rooms 段；Injector 2.7 段建房间 + 追加 RoomOrder）", roomDecls.Count));
        if (missingRefs.Count > 0)
            Console.WriteLine(L("    [资源缺口] {0} 处新对象引用的资源基线里没有（见报告；该层需要自带 sprites/ 资源包）", missingRefs.Count));
        if (unexpressible.Count > 0)
            Console.WriteLine(L("    [无法表达] {0} 个新增资源（非脚本条目，patch/gml 都覆盖不到，见报告）", unexpressible.Count));
        if (conflicts.Count > 0)
            Console.WriteLine(L("    [撞车] {0} 个目标与 Neutraled 内置补丁冲突（已写入 patch_skip，改动不生效）", conflicts.Count));
        Console.WriteLine("    LAYER_REPORT.txt");
        if (failed.Count > 0) Console.WriteLine(L("  [注意] {0} 个对象反编译失败，改动不会生效（见报告）", failed.Count));
        return 0;
    }

    /// <summary>Get (or create) the objects declaration skeleton of an object. The key order is fixed so reports and diffs stay easy for humans to read.</summary>
    private static Dictionary<string, object?> GetObjectDecl(Dictionary<string, Dictionary<string, object?>> map, string objectName)
    {
        if (map.TryGetValue(objectName, out var d)) return d;
        d = new Dictionary<string, object?>
        {
            ["name"] = objectName,
            ["events"] = new List<Dictionary<string, object?>>()
        };
        map[objectName] = d;
        return d;
    }

    private static string Decompile(GlobalDecompileContext gctx, UndertaleCode code)
    {
        // ⚠ The third argument is IDecompileSettings, not the parent entry (writing code.ParentEntry does not compile, CS1503).
        //   Sub-entries (nested functions/struct constructors inside a parent entry) are emitted inline by the **parent entry's** decompiled text,
        //   and decompiling them on their own throws "Expected code entry to be root level." - so callers skip sub-entries outright.
        var dctx = new Underanalyzer.Decompiler.DecompileContext(gctx, code, null!);
        return dctx.DecompileToString();
    }

    /// <summary>gml_Script_xxx / gml_GlobalScript_xxx -> xxx; returns null when the entry is not a script.</summary>
    private static string? StripScriptPrefix(string nm)
    {
        foreach (var sp in new[] { "gml_GlobalScript_", "gml_Script_" })
            if (nm.StartsWith(sp, StringComparison.Ordinal)) return nm[sp.Length..];
        return null;
    }

    /// <summary>Normalize decompiled text: index shifts do not affect the text (indexes are already resolved to names); only real changes differ.</summary>
    private static string Normalize(string src)
    {
        var lines = src.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return string.Join("\n", lines.Select(l => l.TrimEnd())).Trim();
    }

    private static string SafeFileName(string s)
    {
        var t = Regex.Replace(s, @"[^\w\-]+", "_").Trim('_');
        if (t.Length > 80) t = t[..80];
        return t.Length == 0 ? "code" : t;
    }

    private static string Short(string s) => s.Length <= 120 ? s : s[..120] + "...";

    /// <summary>Get the first differing line of two sources so a human can check "is this really a semantic change?".</summary>
    private static string FirstDiff(string a, string b)
    {
        var la = a.Split('\n'); var lb = b.Split('\n');
        int n = Math.Min(la.Length, lb.Length);
        for (int i = 0; i < n; i++)
            if (la[i] != lb[i]) return $"line {i + 1}: baseline '{Clip(la[i])}' → modified '{Clip(lb[i])}'";
        return $"line count differs: baseline {la.Length} lines / modified {lb.Length} lines";
    }

    private static string Clip(string s) { s = s.Trim(); return s.Length <= 90 ? s : s[..90] + "..."; }
}
