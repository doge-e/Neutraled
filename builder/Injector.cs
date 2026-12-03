using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using Underanalyzer.Decompiler;
using UndertaleModLib.Models;
using System.Text.RegularExpressions;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Injects the Neutraled core (api scripts + controller object + boot + mod manifest) into data.win.</summary>
public static class Injector
{
    /// <summary>--no-cache: skip reading the input-scan cache (for timing runs).</summary>
    public static bool NoCache = false;

    /// <summary>
    /// Code objects that Neutraled itself rewrites with find/replace (ApplyGamePatches / ApplyBuiltinHooks).
    /// * If the source-level diff layer (--layer-from-base) overwrites a whole script, it wipes out Neutraled's injection points too:
    ///   measured: after the 60 FPS layer overwrote gml_Object_obj_darkcontroller_Draw_0 / _Step_0, in the settings menu
    ///   the "Mod Settings" row and "Return to Title" were squeezed onto the same y (4 rows stacked at 395), and key dispatch was misaligned as well.
    ///   => LayerFromBase automatically records the hit targets in the mod.json patch_skip; this is only a fallback warning.
    /// </summary>
    public static readonly IReadOnlyList<string> ReservedPatchTargets = new[]
    {
        "gml_Object_obj_custommenu_Create_0",    // menu vertical/horizontal wrap
        "gml_Object_obj_savemenu_Draw_0",        // save menu wrap
        "gml_Object_obj_darkcontroller_Step_0",  // settings menu row count / modulo / key dispatch
        "gml_Object_obj_darkcontroller_Draw_0",  // settings menu "Mod Settings" row + panel drawing
        "gml_Object_obj_writer_Draw_0",          // overlong text wrapping
        "gml_GlobalScript_scr_texttype",         // typewriter
        "gml_GlobalScript_snd_play",             // audio hooks
        "gml_GlobalScript_snd_init",
        "gml_GlobalScript_mus_loop",
        "gml_GlobalScript_mus_play",
    };

    public static bool IsReservedPatchTarget(string codeName) =>
        ReservedPatchTargets.Contains(codeName, StringComparer.Ordinal);

    /// <summary>
    /// Resolves the **by-name references** in the objects declarations (sprite / parent object / mask) into instances.
    /// Three rules:
    ///   1) reference not found -> loud warning, but do **not** silently turn it into -1: silence leaves the object
    ///      "present but undrawable", exactly the shape of the "chapter 1 legend all blank" class of incident (symptom in game, no clue anywhere).
    ///   2) only **newly created** objects get their header fields written; existing objects are merely reported when the declaration mismatches the current state, never modified
    ///      (differences in an object header are mostly index/metadata shifts; changing them risks more than it gains).
    ///   3) when the reference is a sprite, the layer's sprites/ pack (Injector section 2.2) has already been imported at this point, so it resolves.
    /// </summary>
    private static void ApplyObjectRefs(UndertaleData data, string modId, ModObject od, UndertaleGameObject o, bool isNew)
    {
        if (!string.IsNullOrWhiteSpace(od.Sprite))
        {
            var sp = data.Sprites.ByName(od.Sprite!);
            if (sp == null)
                Paths.Log(L("    [警告] {0}: 对象 {1} 的精灵不存在: {2} ⇒ 对象会画不出来（该层需要带 sprites/ 资源包，或确认基底已有）",
                    modId, od.Name, od.Sprite!));
            else if (isNew) o.Sprite = sp;
            else if (!ReferenceEquals(o.Sprite, sp))
                Paths.Log(L("    [注意] {0}: 对象 {1} 已存在且精灵不同（声明 {2} / 现状 {3}），保持现状", modId, od.Name, od.Sprite!, o.Sprite?.Name?.Content ?? "(none)"));
        }
        if (!string.IsNullOrWhiteSpace(od.Parent))
        {
            var pa = data.GameObjects.ByName(od.Parent!);
            if (pa == null) Paths.Log(L("    [警告] {0}: 对象 {1} 的父对象不存在: {2}", modId, od.Name, od.Parent!));
            else if (isNew) o.ParentId = pa;
            else if (!ReferenceEquals(o.ParentId, pa))
                Paths.Log(L("    [注意] {0}: 对象 {1} 已存在且父对象不同（声明 {2} / 现状 {3}），保持现状", modId, od.Name, od.Parent!, o.ParentId?.Name?.Content ?? "(none)"));
        }
        if (!string.IsNullOrWhiteSpace(od.Mask))
        {
            var mk = data.Sprites.ByName(od.Mask!);
            if (mk == null) Paths.Log(L("    [警告] {0}: 对象 {1} 的遮罩精灵不存在: {2}", modId, od.Name, od.Mask!));
            else if (isNew) o.TextureMaskId = mk;
        }
    }

    public static UndertaleData Load(string path)
    {
        // ⚠ Do not "optimize" the buffering/FileOptions here: measured, switching the defaults to a 4MB buffer + SequentialScan
        //   turns a chapter5 deploy from 47s into 176s (3.7x slower).
        //   Reason: UTMT seeks back when reading/writing data.win (to patch pointer offsets), and a large buffer has to flush on every seek.
        //   The default File.OpenRead / File.Create are the fastest choice for this scenario.
        using var fs = File.OpenRead(path);
        var data = UndertaleIO.Read(fs, null, m => { });
        return data;
    }

    /// <summary>Decompiles one code entry into GML text (for exact-match replacement).</summary>
    public static string Decompile(UndertaleData data, string codeName)
    {
        var code = data.Code.ByName(codeName) ?? throw new InvalidOperationException(L("找不到代码条目: ") + codeName);
        var gctx = new GlobalDecompileContext(data);
        var dctx = new Underanalyzer.Decompiler.DecompileContext(gctx, code, null!);
        return dctx.DecompileToString();
    }

    /// <summary>Decompile (reusing an already-built global context) — mandatory for batch work.
    /// Rebuilding GlobalDecompileContext scans every resource and is the most expensive part (~3 seconds each).</summary>
    public static string DecompileWith(GlobalDecompileContext gctx, UndertaleData data, string codeName)
    {
        var code = data.Code.ByName(codeName) ?? throw new InvalidOperationException(L("找不到代码条目: ") + codeName);
        var dctx = new Underanalyzer.Decompiler.DecompileContext(gctx, code, null!);
        return dctx.DecompileToString();
    }

    /// <summary>Temp file suffix used by <see cref="Save"/> (kept public so the deploy idempotence path can clean a leftover after a killed process).</summary>
    public const string TmpSuffix = ".ntl-tmp";

    public static void Save(UndertaleData data, string path)
    {
        // ★ Write into place with **File.Move (atomic rename on the same volume) instead of File.Copy** —
        //   Copy would duplicate the whole data.win (chapter5 means 229MB of extra read+write ≈ 10 seconds).
        var tmp = path + TmpSuffix;
        try
        {
            WriteTmpAndMove(data, tmp, path);
        }
        catch
        {
            // ★ Measured in task 30: when the live file stays locked the retry inside WriteTmpAndMove gives up, and the 15 MB
            //   data.win.ntl-tmp used to stay next to the game forever. The temp file exists only to protect the live file.
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>Write the product into <paramref name="tmp"/> and rename it over <paramref name="path"/> (the retrying half of Save).</summary>
    static void WriteTmpAndMove(UndertaleData data, string tmp, string path)
    {
        // ⚠ Two pitfalls measured in practice: 1) Flush(true) = fsync, 135 extra seconds for 229MB;
        //   2) a 4MB buffer + SequentialScan is actually 3.7x slower (seek-back workload). Keep the defaults.
        using (var fs = File.Create(tmp)) UndertaleIO.Write(fs, data);

        // ★ Write-in-place retry (measured 2026-09-26): replacing via MoveFileEx(REPLACE_EXISTING) requires the target to be
        //   unopened at that moment and free of the read-only attribute. --deploy-all --force deploying 6 chapters in parallel occasionally failed on chapter1:
        //     [error] Access to the path is denied.
        //     at System.IO.FileSystem.MoveFile(String sourceFullPath, String destFullPath, Boolean overwrite)
        //     at Neutraled.Builder.Injector.Save(...) in Injector.cs:line 52
        //   Antivirus / Steam cloud sync / the game process briefly holding data.win will do this; rerunning the same command succeeded 6/6
        //   (occasional, not stably reproducible). So a short backoff retry is added here (at most 8 attempts, ~4 seconds in total), and before retrying it also
        //   clears the read-only attribute; non-IO/permission exceptions and the final failure are rethrown as before (error message unchanged).
        const int attempts = 8;
        for (int i = 0; ; i++)
        {
            try
            {
                File.Move(tmp, path, true);
                return;
            }
            catch (Exception ex) when (i < attempts - 1 && (ex is IOException || ex is UnauthorizedAccessException))
            {
                try
                {
                    var fi = new FileInfo(path);
                    if (fi.Exists && fi.IsReadOnly) fi.IsReadOnly = false;
                }
                catch { }
                Paths.Log(L("    写入 data.win 被占用，重试 {0}/{1}…（{2}: {3}）", i + 2, attempts, ex.GetType().Name, ex.Message));
                System.Threading.Thread.Sleep(120 * (i + 1));
            }
        }
    }

    /// <summary>Main core injection flow.</summary>
    public static void InjectCore(UndertaleData data, string apiDir, List<ModEntry> mods, string bootCodeName,
        HashSet<string>? baseModified = null, string? gameRoot = null, string? chapter = null)
    {
        var ctx = new GlobalDecompileContext(data);
        IDecompileSettings? settings = null;
        var group = new CodeImportGroup(data, ctx, settings!);

        // ---------- 0) Pre-scan: allocate mod script names (file name first, prefix on conflict) ----------
        var usedNames = new HashSet<string>(data.Scripts.Select(s => s.Name?.Content ?? ""));
        var plan = new List<(string file, string scriptName, bool isMain, ModEntry mod, string source)>();
        int unwrappedFiles = 0, unwrappedFuncs = 0;
        var modMain = new Dictionary<string, string>();
        foreach (var m in mods)
        {
            var gmlDir0 = Path.Combine(m.Dir, "gml");
            if (!Directory.Exists(gmlDir0)) continue;
            var safeId0 = Sanitize(m.Id);
            string? mainName = null;
            // Collect this mod's scripts first: once it is known "which names conflict with existing resources", rewrite the **call sites** as a whole
            // (changing only the script resource name but not the call sites = the second mod's main actually calls the first mod's function:
            //  measured: when battle.demo loads first, battle.selftest's 2 battles / 4 settings items were silently dropped).
            var modPlan = new List<(string file, string scriptName, bool isMain, ModEntry mod, string source)>();
            var rename = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var f0 in Directory.GetFiles(gmlDir0, "*.gml").OrderBy(x => x))
            {
                var baseName0 = Path.GetFileNameWithoutExtension(f0);
                // ★ New script unwrapping: split function name(params) { ... } into a bare-function-body script "script name = function name".
                //   Injecting as-is takes UTMT's function-definition path (which creates another empty shell script to carry the binding; calls by name at runtime
                //   return 0) — measured: this is exactly how dojo's dj_path made chapter1 silently fail ini_open(0) inside scr_84_init_localization
                //   and then report undefined INI from ini_read_*.
                var pieces = ScriptUnwrap.Split(baseName0, File.ReadAllText(f0), out var unote);
                if (unote.Length > 0)
                {
                    unwrappedFiles++;
                    unwrappedFuncs += pieces.Count;
                    // Single function whose name == file name (the vast majority): do not spam one line each, just count it in the summary
                    if (pieces.Count > 1 || !string.Equals(pieces[0].name, baseName0, StringComparison.Ordinal))
                        Paths.Log(L("    [脚本剥壳] {0}: {1} -> {2}", Path.GetFileName(f0), unote,
                            string.Join(", ", pieces.Select(p => p.name))));
                }
                foreach (var (srcName, srcText) in pieces)
                {
                    var scriptName0 = srcName;
                    if (usedNames.Contains(scriptName0))
                    {
                        scriptName0 = $"ntl_{safeId0}_{srcName}";
                        rename[srcName] = scriptName0;
                        Paths.Log(L("    [警告] 脚本名冲突 {0} -> {1}", srcName, scriptName0));
                    }
                    usedNames.Add(scriptName0);
                    // ★ Entry detection must look at the "source name", not the final script resource name: when several mods have gml/main.gml,
                    //   only the first may be called main, the rest get renamed to ntl_<id>_main; judging by the renamed name
                    //   would record their entry as empty => those mods' entries never run (measured: in chapter1, of 3 mods with a main
                    //   only 1 ran).
                    bool isMain0 = string.Equals(srcName, "main", StringComparison.OrdinalIgnoreCase);
                    modPlan.Add((f0, scriptName0, isMain0, m, srcText));
                    if (isMain0) mainName = scriptName0;
                }
            }
            // ★ Renaming must rewrite the call sites too: otherwise a renamed script only changes its resource name while the mod's internal calls still resolve to
            //   the previous mod's script of the same name (with several battle mods installed, the second one's config/commands are silently swallowed).
            if (rename.Count > 0)
            {
                for (int pi = 0; pi < modPlan.Count; pi++)
                {
                    var pe = modPlan[pi];
                    var rewritten = RewriteIdentifiers(pe.source, rename);
                    if (!string.Equals(rewritten, pe.source, StringComparison.Ordinal))
                        modPlan[pi] = (pe.file, pe.scriptName, pe.isMain, pe.mod, rewritten);
                }
                Paths.Log(L("    [脚本调用改写] {0}: {1} 个脚本名（本 mod 自包含，不与其它 mod 抢同名函数）", m.Id, rename.Count));
            }
            plan.AddRange(modPlan);
            modMain[m.Id] = mainName ?? "";
        }

        // ---------- 1) api scripts (each .gml = one script resource of the same name) ----------
        var scriptFiles = Directory.GetFiles(apiDir, "*.gml").OrderBy(f => f).ToList();
        int scriptCount = 0;
        foreach (var f in scriptFiles)
        {
            var name = Path.GetFileNameWithoutExtension(f);
            var content = File.ReadAllText(f);

            // Boot script: inline the mod manifest
            if (name == "scr_ntl_init")
                content = content.Replace("//__NTL_MANIFEST__", BuildManifest(mods, modMain));

            var codeName = "gml_Script_" + name;
            var code = UndertaleCode.CreateEmptyEntry(data, codeName);
            data.Scripts.Add(new UndertaleScript { Name = data.Strings.MakeString(name), Code = code });
            group.QueueReplace(code, content);
            scriptCount++;
        }
        Paths.Log(L("  api 脚本: {0} 个", scriptCount));

        // ---------- 2) mod scripts (compiled with the pre-scanned names) ----------
        int modScripts = 0;
        foreach (var (file, scriptName, isMain, mod, source) in plan)
        {
            var code = UndertaleCode.CreateEmptyEntry(data, "gml_Script_" + scriptName);
            data.Scripts.Add(new UndertaleScript { Name = data.Strings.MakeString(scriptName), Code = code });
            group.QueueReplace(code, source);
            modScripts++;
        }
        Paths.Log(L("  mod 脚本: {0} 个（入口: {1}）", modScripts, string.Join(", ", modMain.Values.Where(v => v != ""))));
        if (unwrappedFiles > 0) Paths.Log(L("  脚本剥壳: {0} 个文件 / {1} 条脚本（函数定义 -> 裸函数体；只有拆分/改名的逐个列出）", unwrappedFiles, unwrappedFuncs));

        // ---------- 2.2) resource pack import (sprites/*.json + PNG) ----------
        int spriteTotal = 0;
        foreach (var m in mods)
        {
            var spDir = Path.Combine(m.Dir, "sprites");
            if (!Directory.Exists(spDir)) continue;
            Paths.Log(L("  精灵资源包: {0}", m.Id));
            spriteTotal += SpriteImport.Import(data, spDir);
        }
        if (spriteTotal > 0) Paths.Log(L("  精灵导入合计: {0}", spriteTotal));

        // ---------- 2.3) sound pack import (sounds/*.json + audio) ----------
        foreach (var m in mods)
        {
            var sndDir = Path.Combine(m.Dir, "sounds");
            if (!Directory.Exists(sndDir)) continue;
            Paths.Log(L("  声音资源包: {0}", m.Id));
            SoundImport.Import(data, sndDir);
        }

        // ---------- 2.4) font pack import (fonts/*.json + glyph PNG) ----------
        foreach (var m in mods)
        {
            var fontDir = Path.Combine(m.Dir, "fonts");
            if (!Directory.Exists(fontDir)) continue;
            Paths.Log(L("  字体资源包: {0}", m.Id));
            FontImport.Import(data, fontDir);
        }

        // ---------- 2.41) Neutraled's own font pack (Chinese etc.) — mod independent, always imported ----------
        //   source: Neutraled/fonts/*.json (generated with --make-cjk-font)
        var ntlFontDir = Path.Combine(Path.GetDirectoryName(apiDir) ?? ".", "fonts");
        if (Directory.Exists(ntlFontDir))
        {
            // ★ Deploy-time "local glyph override": merge the 8bitoperator JVE (Latin) from the user's own data.win
            //   and the localized pixel Han glyphs into a **copy** of the OFL pack — the release pack ships OFL glyphs only, yet looks the same as the game.
            //   (fonts/ntl_native_sources.json declares the ranges; on failure it falls back to the pure OFL pack and never aborts the deploy)
            var ntlGameRoot = gameRoot ?? Path.GetDirectoryName(Path.GetDirectoryName(apiDir) ?? ".") ?? ".";
            var ntlUseDir = FontNative.Prepare(data, ntlGameRoot, ntlFontDir, chapter ?? "root") ?? ntlFontDir;
            var ntlFonts = FontImport.Import(data, ntlUseDir);
            if (ntlFonts > 0) Paths.Log(L("    内置字体包: {0} 个（中文等）", ntlFonts));
        }

        PhaseTimer.Mark("0-2.41 pre-scan + api/mod scripts + sprite/sound/font packs");

        // ---------- 2.42) shader pack import (shaders/*.json) ----------
        //   ★ A layer carries code only, no assets: sprites/sounds/fonts go through --export-packs, shaders used to have no channel,
        //     so a layer's asset_get_index("sh_color_filter") never found anything (silently -1 at runtime,
        //     the whole filter was dead and not a single line appeared in the log). --export-shaders exports them, this imports them.
        int shaderTotal = 0;
        foreach (var m in mods)
        {
            var shDir = Path.Combine(m.Dir, ShaderPack.DirName);
            if (!Directory.Exists(shDir)) continue;
            Paths.Log(L("  着色器资源包: {0}", m.Id));
            shaderTotal += ShaderPack.Import(data, shDir);
        }
        if (shaderTotal > 0) Paths.Log(L("  着色器导入合计: {0}", shaderTotal));

        PhaseTimer.Mark("2.42 shader resource pack");

        // ---------- 2.45) references bytecode copy (copy code objects from the mod's ref/data.win) ----------
        var refCopiedTargets = new HashSet<string>(StringComparer.Ordinal);
        var refSources = new List<UndertaleData>();
        foreach (var m in mods)
        {
            var codes = m.References?.Codes;
            if (codes == null || codes.Count == 0) continue;
            if (string.IsNullOrEmpty(m.RefSource)) { Paths.Log(L("    [警告] {0} 声明了 codes 但缺少 references.source", m.Id)); continue; }
            var refPath = Path.Combine(m.Dir, m.RefSource!);
            if (!File.Exists(refPath)) { Paths.Log(L("    [警告] 引用源缺失: {0}", refPath)); continue; }

            var overrides = new HashSet<string>(m.References!.Override, StringComparer.Ordinal);

            // mod-vs-mod dedup: the target was already copied by an earlier mod and this mod does not declare override -> skip
            var toCopy = new List<string>();
            foreach (var c in codes.Distinct())
            {
                if (refCopiedTargets.Contains(c) && !overrides.Contains(c))
                {
                    Paths.Log(L("    [冲突] {0} 已被前序 mod 复制，{1} 跳过（如需覆盖请声明 references.override）", c, m.Id));
                    continue;
                }
                toCopy.Add(c);
            }
            if (toCopy.Count == 0) continue;

            Paths.Log(L("  引用复制: {0} <- {1}（{2} 个代码对象）", m.Id, m.RefSource, toCopy.Count));
            var srcData = Injector.Load(refPath);
            refSources.Add(srcData);
            RefCopy.Copy(data, srcData, toCopy, overrides, baseModified);
            foreach (var c in toCopy) refCopiedTargets.Add(c);
        }

        PhaseTimer.Mark("2.45 references copy");

        // ---------- 2.5) mod patches (whole-script replacement / local text replace) ----------
        //   When the base is not vanilla (a full-pack mod used as base): a patch also wipes out the base's changes to the same object
        //   ⇒ do a **three-way merge** against the official baseline (base=official / ours=base / theirs=patch); conflicts conservatively keep the base.
        int patchCount = 0, frCount = 0, skipCount = 0;
        //   ★ Fallback: a layer covering Neutraled's own injection targets (ReservedPatchTargets) is three-way merged as well —
        //     otherwise the built-in injection points (settings menu "Mod Settings" row / typewriter / audio hooks) get wiped by the whole-script overwrite.
        var reservedTouched = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
        foreach (var m0 in mods)
            foreach (var p0 in m0.Patches)
                if (IsReservedPatchTarget(p0.Target)) reservedTouched.Add(p0.Target);
        //   ★ Fallback 2: layer vs layer — when several mods patch the same target, the later whole-script overwrite **silently eats** the earlier one's changes.
        //     Example (2026-09-27, chapter1): DEVICE_MENU_Step_0 was contested by the 60fps layer + dojo layer + pct layer,
        //     dojo's dj_open() entry (dojo menu entry) was overwritten wholesale by pct's version ⇒ pressing C could not enter the dojo.
        //     Contested targets are folded into the three-way merge as well (base=official baseline / ours=already applied earlier layers / theirs=this layer's patch).
        var patchOwners = new System.Collections.Generic.Dictionary<string, int>(System.StringComparer.Ordinal);
        foreach (var m0 in mods)
            foreach (var p0 in m0.Patches)
            {
                patchOwners.TryGetValue(p0.Target, out var ownerCount);
                patchOwners[p0.Target] = ownerCount + 1;
            }
        var contestedTargets = new System.Collections.Generic.List<string>();
        foreach (var kv in patchOwners)
            if (kv.Value > 1 && !reservedTouched.Contains(kv.Key)) contestedTargets.Add(kv.Key);
        contestedTargets.Sort(System.StringComparer.Ordinal);
        foreach (var t2 in contestedTargets) reservedTouched.Add(t2);
        var merger = (gameRoot != null && chapter != null)
            ? BasePatchMerger.TryCreate(data, gameRoot, chapter, baseModified, reservedTouched)
            : null;
        if (merger != null) Paths.Log(L("  三方合并: 已启用（基底 ≠ 官方基线，patch 目标重叠时合并）"));
        if (contestedTargets.Count > 0)
        {
            if (merger != null)
            {
                Paths.Log(L("  层间争用: {0} 个对象被多个层 patch，已全部改用三方合并", contestedTargets.Count));
                foreach (var t2 in contestedTargets.Take(10))
                    Paths.Log(L("    [合并] {0} 个层都改 {1}，改用三方合并（避免后一个层整脚本覆盖前一个）", patchOwners[t2], t2));
                if (contestedTargets.Count > 10)
                    Paths.Log(L("    …另有 {0} 个争用对象（未逐条列出）", contestedTargets.Count - 10));
            }
            else
            {
                foreach (var t2 in contestedTargets.Take(10))
                    Paths.Log(L("    [警告] {0} 个层都改 {1}，后一个会整脚本覆盖前一个（缺官方基线备份，无法三方合并）", patchOwners[t2], t2));
            }
        }
        foreach (var m in mods)
        {
            foreach (var p in m.Patches)
            {
                if (m.PatchSkip.Contains(p.Target)) { Paths.Log(L("    [跳过] {0}: {1} (patch_skip)", m.Id, p.Target)); skipCount++; continue; }
                // ★ Fallback warning: a whole-script overwrite of Neutraled's own injection target ⇒ built-in patches get wiped (the worst area for silent failure).
                if (IsReservedPatchTarget(p.Target))
                {
                    if (merger != null)
                        Paths.Log(L("    [合并] {0}: {1} 是 Neutraled 内置补丁目标，已改用三方合并（内置注入点保留）", m.Id, p.Target));
                    else
                        Paths.Log(L("    [警告] {0}: {1} 是 Neutraled 内置补丁目标，整脚本覆盖会冲掉内置注入点（应改用 patch_skip）", m.Id, p.Target));
                }
                var file = Path.Combine(m.Dir, p.File);
                if (!File.Exists(file)) { Paths.Log(L("    [警告] patch 文件缺失: {0}", file)); continue; }
                if (data.Code.ByName(p.Target) == null) { Paths.Log(L("    [警告] patch 目标不存在: {0}", p.Target)); continue; }
                var patchSrc = File.ReadAllText(file);
                if (merger != null) patchSrc = merger.Merge(p.Target, patchSrc);
                group.QueueReplace(p.Target, patchSrc);
                patchCount++;
            }
            foreach (var f in m.FindReplace)
            {
                if (data.Code.ByName(f.Target) == null) { Paths.Log(L("    [警告] find_replace 目标不存在: {0}", f.Target)); continue; }
                group.QueueFindReplace(f.Target, f.Find, f.Replace);
                frCount++;
            }
        }
        Paths.Log(L("  mod patches: {0} 覆盖 / {1} 局部替换 / {2} 跳过", patchCount, frCount, skipCount));
        merger?.WriteSummary(Paths.NeutraledRoot(gameRoot!), chapter!);

        PhaseTimer.Mark("2.5 patches + three-way merge");

        // ---------- 2.6) new objects + events (the objects section of mod.json) ----------
        //   ★ Why this section is needed: mods whose entry is a **new object** (DOJO's obj_dojo / obj_dojo_act_projectile /
        //     obj_dojo_arena_back / obj_dojo_back, several new resources from percentage_color) used to be inexpressible as a layer —
        //     patches require the target to exist, gml/ can only add function scripts, so they all ended up "inexpressible" and the whole pack had to become the base;
        //     and only one base slot exists at a time (this machine has 6 full-pack mods fighting over one slot).
        //     Now a real UndertaleGameObject is created in data.win per declaration and event code is attached to it:
        //     layers produced by --layer-from-base use the **same declaration block** as full-pack mods, so new-object mods can stack too.
        //   Order relative to other sections: 2.2 sprite packs -> 2.6 (sprites referenced here already exist) -> 3)/4) compile.
        int objNew = 0, objReuse = 0, objEvt = 0, objBad = 0;
        foreach (var m in mods)
        {
            if (m.Objects.Count == 0) continue;
            Paths.Log(L("  新增对象: {0}（{1} 条声明）", m.Id, m.Objects.Count));
            foreach (var od in m.Objects)
            {
                if (string.IsNullOrWhiteSpace(od.Name))
                {
                    Paths.Log(L("    [警告] {0}: objects 条目缺 name，跳过", m.Id));
                    objBad++;
                    continue;
                }
                var o = data.GameObjects.ByName(od.Name);
                bool isNew = o == null;
                if (isNew)
                {
                    o = new UndertaleGameObject
                    {
                        Name = data.Strings.MakeString(od.Name),
                        Visible = od.Visible,
                        Solid = od.Solid,
                        Persistent = od.Persistent,
                        Depth = od.Depth ?? 0,
                        Managed = true,
                    };
                    data.GameObjects.Add(o);
                    objNew++;
                    Paths.Log(L("    +对象 {0}（visible={1} solid={2} persistent={3} depth={4}）",
                        od.Name, od.Visible, od.Solid, od.Persistent, od.Depth ?? 0));
                }
                else objReuse++;

                ApplyObjectRefs(data, m.Id, od, o, isNew);

                foreach (var e in od.Events)
                {
                    if (!ObjectEvents.TryParse(e.Type, out var evtType))
                    {
                        Paths.Log(L("    [警告] {0}: 事件类型不认识: {1}（对象 {2}）；支持: {3}", m.Id, e.Type, od.Name, ObjectEvents.Supported));
                        objBad++;
                        continue;
                    }
                    var codeName = ObjectEvents.CodeName(od.Name, e.Type, e.Subtype);
                    if (m.PatchSkip.Contains(codeName)) { Paths.Log(L("    [跳过] {0}: {1} (patch_skip)", m.Id, codeName)); continue; }
                    var file = Path.Combine(m.Dir, e.File);
                    if (!File.Exists(file)) { Paths.Log(L("    [警告] {0}: 事件源文件缺失: {1}", m.Id, file)); objBad++; continue; }

                    // A code entry of the same name already exists (e.g. adding an event to an existing object, or two mods declaring the same event):
                    // reuse the entry itself; LinkEvent attaches it to that object's event table (same type + same subtype is not attached twice).
                    var code = data.Code.ByName(codeName);
                    if (code == null) code = UndertaleCode.CreateEmptyEntry(data, codeName);
                    else Paths.Log(L("    [注意] 事件代码条目已存在，复用: {0}", codeName));
                    group.QueueReplace(code, File.ReadAllText(file));
                    CodeImportGroup.LinkEvent(o, code, evtType, (uint)e.Subtype);
                    objEvt++;
                    Paths.Log(L("    事件 {0}（subtype {1}）← {2}", e.Type, e.Subtype, e.File));
                }
            }
        }
        if (objNew + objReuse > 0 || objEvt > 0)
            Paths.Log(L("  新增对象合计: 新建 {0} / 已存在 {1} / 事件 {2} / 跳过 {3}", objNew, objReuse, objEvt, objBad));

        PhaseTimer.Mark("2.6 new objects + events");

        // ---------- 2.7) new rooms (the rooms section of mod.json) ----------
        //   * Why this section is needed: rooms belong to no code entry — patches (need the target to exist), gml/ (function scripts only)
        //     and the objects section (object events only) all cannot reach them, and a mod that enters its own room via room_goto(N)
        //     (dojo: room_goto(147) in dj_open()) would break at the first jump without this room.
        //   Index = **the index into data.Rooms (the ROOM resource table)** (not the RoomOrder index; on this machine both tables are in the same order so the result is identical,
        //   but room constants in bytecode are decoded with the data.Rooms index; spelled out so nobody later changes RoomOrder alone):
        //   append the room to the end of data.Rooms and RoomOrder, so the new room's number equals the original room count
        //   (vanilla ch1 has 147 => room_dojo gets 147, matching the hardcoded value in dojo's source).
        //   By default a room is only created as an **empty shell** (an entry-style mod's room is just a canvas; the arena is drawn entirely by obj_dojo's own Draw);
        //   if the mod.json rooms entry carries layers (generated when the map editor saves "new room"), then
        //   RoomPatches.FillRoom lays down the initial layers/instances/tiles — so "new room + place things" is fully expressible in a mod as well.
        //   A GMS2 room ships with 8 default views / 8 default backgrounds from new UndertaleRoom(); only the fields of enabled views need overriding.
        int roomNew = 0, roomSkip = 0, roomBad2 = 0;
        foreach (var m in mods)
        {
            if (m.Rooms.Count == 0) continue;
            Paths.Log(L("  新增房间: {0}（{1} 条声明）", m.Id, m.Rooms.Count));
            foreach (var rd in m.Rooms)
            {
                if (string.IsNullOrWhiteSpace(rd.Name))
                {
                    Paths.Log(L("    [警告] {0}: rooms 条目缺 name，跳过", m.Id));
                    roomBad2++;
                    continue;
                }
                if (data.Rooms.Any(r => string.Equals(r.Name?.Content, rd.Name, StringComparison.Ordinal)))
                {
                    roomSkip++;
                    Paths.Log(L("    [跳过] 房间已存在: {0}", rd.Name));
                    continue;
                }
                var room = new UndertaleRoom
                {
                    Name = data.Strings.MakeString(rd.Name),
                    Width = rd.Width,
                    Height = rd.Height,
                    Speed = rd.Speed,
                    Persistent = rd.Persistent,
                    Flags = (UndertaleRoom.RoomEntryFlags)rd.Flags,
                    BackgroundColor = unchecked((uint)rd.BackgroundColor),
                    DrawBackgroundColor = rd.DrawBackgroundColor,
                };
                foreach (var rv in rd.Views)
                {
                    if (room.Views == null || rv.Index < 0 || rv.Index >= room.Views.Count)
                    {
                        Paths.Log(L("    [警告] {0}: 视图下标越界，忽略: {1}", m.Id, rv.Index));
                        roomBad2++;
                        continue;
                    }
                    var v = room.Views[rv.Index];
                    v.Enabled = true;
                    v.PortX = rv.PortX; v.PortY = rv.PortY; v.PortWidth = rv.PortWidth; v.PortHeight = rv.PortHeight;
                    v.ViewX = rv.ViewX; v.ViewY = rv.ViewY; v.ViewWidth = rv.ViewWidth; v.ViewHeight = rv.ViewHeight;
                    v.SpeedX = rv.SpeedX; v.SpeedY = rv.SpeedY;
                    v.BorderX = rv.BorderX; v.BorderY = rv.BorderY;
                    if (!string.IsNullOrWhiteSpace(rv.Object))
                    {
                        var vo = data.GameObjects.ByName(rv.Object!);
                        if (vo == null) Paths.Log(L("    [警告] {0}: 视图跟随对象不存在: {1}", m.Id, rv.Object));
                        else v.ObjectId = vo;
                    }
                }
                data.Rooms.Add(room);
                data.GeneralInfo.RoomOrder.Add(new UndertaleResourceById<UndertaleRoom, UndertaleChunkROOM>(room));
                if (rd.Layers.Count > 0)
                {
                    int filled = RoomPatches.FillRoom(data, m, room, rd);
                    Paths.Log(L("      初始内容: {0} 个图层", filled));
                }
                roomNew++;
                Paths.Log(L("    +房间 {0}（{1}x{2} 速度 {3} 标志 {4}）⇒ room_goto 索引 {5}",
                    rd.Name, rd.Width, rd.Height, rd.Speed, rd.Flags, data.Rooms.Count - 1));
            }
        }
        if (roomNew + roomSkip > 0)
            Paths.Log(L("  新增房间合计: 新建 {0} / 已存在 {1} / 异常 {2}", roomNew, roomSkip, roomBad2));

        PhaseTimer.Mark("2.7 new rooms");

        // ---------- 2.7b) diff patches for existing rooms (the room_patches section of mod.json) ----------
        //   * Generated when the map editor saves "edit the vanilla data directly": room header fields / instance add-remove-modify / native tiles written cell by cell.
        //     Placed after 2.7 so rooms newly created by a mod in the same deploy can be hit by later patches too;
        //     placed before 2.8 so the resource-name guard can check object references introduced by patches.
        RoomPatches.Apply(data, mods);

        PhaseTimer.Mark("2.7b room diff");

        // ---------- 2.7c) vanilla code entry overrides (the codeOverrides section of mod.json) ----------
        //   * Why it is needed: the map editor must be able to edit vanilla entities (dialogue/battle/story/room creation code) just like its own code,
        //     while the objects section is "create a new object / attach an event" — for existing objects you must also declare sprite/parent/depth,
        //     which easily damages vanilla objects, and it cannot reach non-object entries such as gml_Script_* / gml_RoomCC_*.
        //   * Why placed here: Import #1 below actually writes the queue into data.Code, so the later 5.34/5.36 rewrites
        //     (input redirect, face redirect) decompile the code the user modified — enhancement patches still apply on top of it,
        //     so it never happens that "our rewrite overwrote the user's change first".
        //   * Only replaces existing entries by name: a miss is a loud warning, never a create (avoid silently generating a pile of dead code when a name is misspelled).
        try { ApplyCodeOverrides(group, data, mods); }
        catch (Exception ex) { Paths.Log(L("  [警告] 原版代码覆盖失败: {0}", ex.Message)); }

        // ---------- 2.8) resource-name guard (warn only, never abort) ----------
        // By now the product's resource set is final (sprite packs / reference copies / patches / new objects / new rooms are all in),
        // which makes it the right baseline for "does this name exist": a layer carries code but no assets, and string references just silently return -1 at runtime.
        AssetNameGuard.Run(data, mods);

        PhaseTimer.Mark("2.8 asset name guards");

        // ---------- 3) controller event code ----------
        var eventsDir = Path.Combine(apiDir, "events");
        var eventCodes = new Dictionary<string, UndertaleCode>();
        if (Directory.Exists(eventsDir))
        {
            foreach (var f in Directory.GetFiles(eventsDir, "*.gml").OrderBy(x => x))
            {
                var evt = Path.GetFileNameWithoutExtension(f);   // Create_0 / Step_1 / Draw_64
                var codeName = $"gml_Object_obj_ntl_core_{evt}";
                var code = UndertaleCode.CreateEmptyEntry(data, codeName);
                group.QueueReplace(code, File.ReadAllText(f));
                eventCodes[evt] = code;
            }
            Paths.Log(L("  事件代码: {0} 个", eventCodes.Count));
        }

        // ---------- 3.9) function hook wrapping ----------
        try
        {
            var hookDecls = Hooks.Collect(mods);
            if (hookDecls.Count > 0)
            {
                Paths.Log(L("  函数 hook 声明: {0} 条", hookDecls.Count));
                Hooks.Wrap(data, hookDecls, group);
            }
        }
        catch (Exception ex) { Paths.Log(L("  [警告] hook 包装失败: {0}", ex.Message)); }

        // ---------- 4) compile ----------
        PhaseTimer.Mark("3+3.9 controller events + function hook wrappers");
        var result = group.Import(true);
        if (!result.Successful)
        {
            Paths.Log(L("  [错误] 编译失败:"));
            Paths.Log(result.PrintAllErrors(true));
            throw new InvalidOperationException(L("Neutraled 核心编译失败"));
        }
        Paths.Log(L("  编译成功"));
        PhaseTimer.Mark("4 first compile (Import #1)");

        // ---------- 5) controller object ----------
        var coreName = "obj_ntl_core";
        var obj = data.GameObjects.ByName(coreName);
        if (obj == null)
        {
            obj = new UndertaleGameObject
            {
                Name = data.Strings.MakeString(coreName),
                Persistent = true,
                Depth = 100000,
                Visible = true,
                Solid = false,
                Managed = true
            };
            data.GameObjects.Add(obj);
            Paths.Log(L("  对象 {0} 创建", coreName));
        }

        foreach (var (evt, code) in eventCodes)
        {
            var parts = evt.Split('_');
            if (parts.Length < 2) continue;
            var typeName = parts[0];
            var subtype = uint.Parse(parts[1]);
            // Event name -> EventType goes through the shared table (this used to be a second switch here, which easily diverged from the objects section)
            if (!ObjectEvents.TryParse(typeName, out var type))
            {
                Paths.Log(L("  [错误] 事件文件名的事件类型不认识: {0}（支持: {1}）", typeName, ObjectEvents.Supported));
                throw new InvalidOperationException(L("Neutraled 核心事件文件名非法: ") + evt);
            }
            CodeImportGroup.LinkEvent(obj, code, type, subtype);
            Paths.Log(L("  事件绑定 {0}({1})", typeName, subtype));
        }

        // ---------- 5.31) raw code replacement (a mod can rewrite any function/event completely) ----------
        try
        {
            var rawN = RawPatch.Apply(group, data, mods);
            if (rawN > 0) Paths.Log(L("  原始代码替换: {0} 个", rawN));
        }
        catch (Exception ex) { Paths.Log(L("  [警告] 原始代码替换失败: {0}", ex.Message)); }

        // ---------- 5.32) object event hooks (intercept any event of any object) ----------
        try { ApplyObjectHooks(group, data, mods); }
        catch (Exception ex) { Paths.Log(L("  [警告] 对象事件 Hook 失败: {0}", ex.Message)); }

        // ---------- 5.33) built-in function hooks (a mod can intercept any GM built-in function) ----------
        try { ApplyBuiltinHooks(group, data, mods); }
        catch (Exception ex) { Paths.Log(L("  [警告] 内置函数 Hook 失败: {0}", ex.Message)); }

        // ---------- 5.34) input function redirect (console guard) ----------
        // The game has 40+ objects calling keyboard_check_pressed etc. directly, and kbdBlocked does not cover them all.
        // Redirect all input-reading functions to wrapper functions carrying the console guard.
        // [WARN] This step decompiles a large number of code blocks and is the main reason deploy is slow.
        //    Use --fast-deploy to skip it (in-chapter console input blocking stops working, but deploy is much faster).
        PhaseTimer.Mark("5.x controller objects + builtin patches + audio guards");
        if (!FastDeploy)

            RedirectInputFunctions(group, data,

                Path.Combine(Path.GetDirectoryName(apiDir) ?? ".", "cache"));

        PhaseTimer.Mark("5.34 input function redirection");
        // ---------- 5.35) console input blocking patch ----------
        // The game reads input with keyboard_check_direct, which cannot be cleared from the GM side;
        // the only workable way is to patch the game's own input manager: skip directly while the console is open.
        ApplyConsoleInputBlock(group, data);

        // ---------- 5.36) face drawing redirect ----------
        // Vanilla obj_face's Draw contains draw_sprite_ext(face, face_index, ...),
        // and only after redirecting it to ntl_face_draw( can the image be swapped at runtime via Neutraled/faces/index.json
        // (api/ntl_face_override.gml). Without this, changing face images means repacking data.win.
        try { RedirectFaceDraw(group, data); }
        catch (Exception ex) { Paths.Log(L("  [警告] 头像绘制重定向失败: {0}", ex.Message)); }

        // ---------- 5.4) game enhancement patches (menu wrap / save menu wrap / full-width letter spacing) ----------
        ApplyGamePatches(group, data, mods, gameRoot, chapter);

        // ---------- 5.5) audio leak-prevention rewrite ----------
        QueueAudioGuards(group, data, ctx);

        // ---------- 6) boot injection (prepend to the chapter init object) ----------
        var boot = data.Code.ByName(bootCodeName);
        if (boot == null)
            throw new InvalidOperationException(L("找不到引导目标代码条目: {0}", bootCodeName));
        group.QueuePrepend(boot, "scr_ntl_init();\n");
        Paths.Log(L("  引导注入 -> {0}", bootCodeName));

        PhaseTimer.Mark("5.35-6 console blocking + enhance patches + bootstrap injection");
        // ---------- 7) second compile (with event bindings and boot) ----------
        var result2 = group.Import(true);
        if (!result2.Successful)
        {
            Paths.Log(L("  [错误] 编译失败（阶段2）:"));
            Paths.Log(result2.PrintAllErrors(true));
            throw new InvalidOperationException(L("Neutraled 引导注入编译失败"));
        }
        LastRefSources = refSources;
        Paths.Log(L("  注入完成"));
        PhaseTimer.Mark("7 second compile (Import #2)");
    }

    /// <summary>Reference sources used by the most recent injection (for repairs before writing to disk).</summary>
    public static List<UndertaleData> LastRefSources { get; private set; } = new();

    /// <summary>Applies the codeOverrides section of mod.json: recompiles and replaces **existing** entries wholesale by code entry name.
    /// When an entry does not exist it only warns and never creates — a misspelled name should be visible, not quietly become a dead code entry nobody calls in the product.</summary>
    private static void ApplyCodeOverrides(CodeImportGroup group, UndertaleData data, List<ModEntry> mods)
    {
        int repl = 0, miss = 0, skip = 0, noFile = 0;
        foreach (var m in mods)
        {
            if (m.CodeOverrides == null || m.CodeOverrides.Count == 0) continue;
            Paths.Log(L("  原版代码覆盖: {0}（{1} 条声明）", m.Id, m.CodeOverrides.Count));
            foreach (var co in m.CodeOverrides)
            {
                var name = (co.Name ?? "").Trim();
                if (name.Length == 0 || string.IsNullOrWhiteSpace(co.File)) { skip++; continue; }
                var file = Path.Combine(m.Dir, co.File);
                if (!File.Exists(file))
                {
                    Paths.Log(L("    [警告] {0}: 代码源文件缺失: {1}", m.Id, file));
                    noFile++;
                    continue;
                }
                var code = data.Code.ByName(name);
                if (code == null)
                {
                    Paths.Log(L("    [警告] {0}: data.win 里没有代码条目 {1}（codeOverrides 只能改已存在的条目，不会新建）", m.Id, name));
                    miss++;
                    continue;
                }
                group.QueueReplace(code, File.ReadAllText(file));
                repl++;
                Paths.Log(L("    代码 {0} ← {1}", name, co.File));
            }
        }
        if (repl + miss + skip + noFile > 0)
            Paths.Log(L("  代码覆盖合计: 替换 {0} / 条目不存在 {1} / 缺源文件 {2} / 跳过 {3}", repl, miss, noFile, skip));
    }

    /// <summary>Gameplay enhancement patches (a Neutraled feature).</summary>
    private static void ApplyGamePatches(CodeImportGroup group, UndertaleData data, List<ModEntry> mods,
        string? gameRoot, string? chapter)
    {
        void FR(string codeName, string search, string replace, string label)
        {
            if (data.Code.ByName(codeName) == null) { Paths.Log(L("    [跳过] {0}: {1} 不存在", label, codeName)); return; }
            group.QueueFindReplace(codeName, search, replace);
            Paths.Log(L("    增强: {0}", label));
        }

        // 1) generic menu wrap navigation (obj_custommenu default edge behavior 0=clamp -> 1=wrap)
        FR("gml_Object_obj_custommenu_Create_0",
           "menuVEdgeBehavior[i] = 0;", "menuVEdgeBehavior[i] = 1;", "menu vertical loop");
        FR("gml_Object_obj_custommenu_Create_0",
           "menuHEdgeBehavior[i] = 0;", "menuHEdgeBehavior[i] = 1;", "menu horizontal loop");

        // 2) save menu wrap (mpos clamp -> wrap)
        FR("gml_Object_obj_savemenu_Draw_0",
           "mpos = clamp(mpos, 0, 3);",
           "if (mpos < 0) { mpos = 3; } else if (mpos > 3) { mpos = 0; }",
           "save menu loop");

        // 2.5) settings menu / key-binding screen wrap navigation (modulo: the clamp branch never triggers)
        // [WARN] the modulo divisor = the menu's **item count**. Vanilla is 7; after installing a mod that adds an item to the settings menu (e.g. Mod Settings) it is 8,
        //   a wrong divisor means "the last item cannot be selected / the wrap is misaligned". Extracted into a constant here, so a future item count change touches one line.
        const int SettingsEntries = 8;      // vanilla 7 + 1 item appended by mods
        FR("gml_Object_obj_darkcontroller_Step_0",
           "global.submenucoord[30] -= 1;",
           $"global.submenucoord[30] = (global.submenucoord[30] + {SettingsEntries - 1}) % {SettingsEntries};",
           $"settings menu vertical loop (up, {SettingsEntries} entries)");
        FR("gml_Object_obj_darkcontroller_Step_0",
           "global.submenucoord[30] += 1;",
           $"global.submenucoord[30] = (global.submenucoord[30] + 1) % {SettingsEntries};",
           $"settings menu vertical loop (down, {SettingsEntries} entries)");
        // * The modulo is applied only in the "down/up" pair; this clamp block is still vanilla's "clamp back to 6 above 6" => the 8th item is clamped away and can never be selected.
        //   [WARN] This patch was once deleted along with the 2.6 rewrite (the deploy log had no "unclamp" lines = we stepped in it again). Do not delete it again.
        FR("gml_Object_obj_darkcontroller_Step_0",
           "if (global.submenucoord[30] > 6)",
           "if (global.submenucoord[30] > 7)",
           "settings menu entry 8 (unfold-check)");
        FR("gml_Object_obj_darkcontroller_Step_0",
           "global.submenucoord[30] = 6;",
           "global.submenucoord[30] = 7;",
           "settings menu entry 8 (unfold-assign)");

        // 2.6) insert a "Mod Settings" row into the settings menu (coord 5) — following the game's own style exactly
        // * Reference implementation: mods/deltarune_60_fps (BadArtAdventure's "Mod Settings", whose mod.json description says
        //   "...and Fast Text Skip under CONFIG > Mod Settings"). Its approach is:
        //   1) insert the new row as row 6 (y = yy+325), shifting vanilla "Return to Title" and "Back" down by 35 (-> 360 / 395);
        //   2) raise the cursor cap from 6 to 7, and on Z switch global.submenu to its own new id (50);
        //   3) draw the new page with the official layout (row height 35 / heart sprite 3695 / scroll triangles / description row).
        //   We do the same; the submenu id is 51 (vanilla uses 1-7 / 10-14 / 20-22 / 30-36, 60fps uses 50).
        // ** Variant-independent anchors (lesson of 2026-09-27): each chapter's obj_darkcontroller_Draw_0 **is not the same code**!
        //   chapter4: label = draw_text(_xPos, yy + 325, string_hash_to_newline(stringsetloc("Return to Title", "…")));
        //             heart = draw_sprite(3695, 0, _heartXPos, ...), box height = var lang_off = langopt([90, 410, 420], [85, 412, 422]);
        //   chapter1: label = draw_text(_xPos, yy + 325, string_hash_to_newline(scr_84_get_lang_string("obj_darkcontroller_slash_Draw_0_gml_95_0")));
        //             heart = draw_sprite(922, 0, _heartXPos, ...), box height = inline literal draw_rectangle(xx + 60, yy + 90, xx + 580, yy + 410, false)
        //   => the old long searches (with stringsetloc / back_text / heart sprite 3695 / langopt) hit **nothing at all** on chapter1,
        //     and "enhance: {label}" is printed unconditionally => invisible in the log (yet another silent failure; only --dump caught it).
        //   Now only **variant-independent** short prefixes are used: draw_text(_xPos, yy + <row number>, plus the tail of the heart row
        //   , 0, _heartXPos, yy + 160 + (global.submenucoord[30] * 35)); (both are identical in chapter1/chapter4).
        //   * Order is also a contract: first move Back from 360 to 395 (at that moment 360 belongs to Back only),
        //     then move Return to Title from 325 to 360 (360 is now free) — the reverse order cascades rows into the wrong place.
        //   * The box height needs no change: deploy always starts from the vanilla data.win in backup, and the vanilla box height already is [90,410,420]/[85,412,422];
        //     the extra 8th row is accommodated by scrolling (see 2.9). In vanilla, Back already sits near the lower edge of the padding area,
        //     and our ntl_cfg_row(7) hides it when the cursor is not on row 8 (anything outside the window is not drawn).
        FR("gml_Object_obj_darkcontroller_Draw_0",
           "draw_text(_xPos, yy + 360,",
           "draw_text(_xPos, yy + 395,",
           "settings menu row shift down (Back)");
        FR("gml_Object_obj_darkcontroller_Draw_0",
           "draw_text(_xPos, yy + 325,",
           "draw_text(_xPos, yy + 360,",
           "settings menu row shift down (Return to Title)");
        FR("gml_Object_obj_darkcontroller_Draw_0",
           "draw_text(_xPos, yy + 395,",
           "ntl_cfg_row(7); draw_text(_xPos, (yy + 395) - _ntl_cfg_off,",
           "settings menu scroll (row 8 Back)");
        FR("gml_Object_obj_darkcontroller_Draw_0",
           "draw_text(_xPos, yy + 360,",
           "ntl_cfg_row(6); draw_text(_xPos, (yy + 360) - _ntl_cfg_off,",
           "settings menu scroll (row 7 Return to Title)");
        // * This row's label must be drawn inside the **game's Draw**: Neutraled's UI lives entirely on the Draw GUI layer (window coordinates),
        //   while the settings menu uses room coordinates (xx/yy) => the GUI layer cannot align. The heart needs no drawing from us (the official formula lands exactly at y+10 of this row for coord 5).
        //   * The heart formula is also changed to "follow the scroll window", and the scrollbar is drawn after this row too (console/PC branches share the text => both get appended,
        //     only one branch executes at runtime).
        FR("gml_Object_obj_darkcontroller_Draw_0",
           ", 0, _heartXPos, yy + 160 + (global.submenucoord[30] * 35));",
           ", 0, _heartXPos, yy + 160 + ((global.submenucoord[30] - ntl_cfg_scroll()) * 35)); ntl_cfg_row(5); ntl_settings_row_draw(_xPos, _selectXPos, (yy + 325) - _ntl_cfg_off); draw_set_alpha(1); ntl_cfg_scrollbar_draw(xx, yy);",
           "settings menu row 6 draw (Mod settings) + heart follows scroll + scrollbar");

        // * Drawing of the panel page (submenu 51): the anchor is the **empty block** `if (global.submenu == 34)` in Draw (the control-settings page placeholder,
        //   after the menuno==5 block => the panel draws on top of all official rows). It appears exactly once in chapter1/chapter4/the vanilla backup (verified).
        //   * This FR was once deleted wholesale during the 2.6 rewrite, yet the log still printed "enhance: ..." (labels are printed unconditionally after enqueueing) =>
        //     only after self-check (g) was added did it catch "panel drawing missing" on the spot. After changing injection patches you **must check (g)**.
        //   * The leading draw_set_alpha(1): row visibility is implemented with draw_set_alpha, and when the cursor sits at an unscrolled position the last drawn
        //     row 8 (Back) leaves alpha at 0 => the panel/description rows drawn afterwards are fully transparent (hit on real hardware).
        FR("gml_Object_obj_darkcontroller_Draw_0",
           "if (global.submenu == 34)",
           "draw_set_alpha(1); if (global.submenu == 51) { draw_set_alpha(1); ntl_modmenu_page_draw(xx, yy); } if (global.submenu == 34)",
           "Mod settings panel draw (submenu 51)");

        // 2.7) key dispatch for the settings menu: coord 5 = open panel / 6 = Return to Title / 7 = Back
        // * Vanilla binds "Return to Title"/"Back" to coord 5 / 6 in the button1 branch (one copy for console
        //   and one for non-console). Those two checks are changed to the never-matching 105/106, and ntl_settings_row_press() takes over 5/6/7 uniformly
        //   (the call site is inserted before vanilla's `if (global.submenucoord[30] == 0)`, still inside the button1_p() branch
        //   => same frame and same key buffer as the game, so "one keypress eaten twice" cannot happen).
        FR("gml_Object_obj_darkcontroller_Step_0",
           "if (global.submenucoord[30] == 5)",
           "if (global.submenucoord[30] == 105)",
           "settings menu row 6 keys (now dispatched by Neutraled)");
        FR("gml_Object_obj_darkcontroller_Step_0",
           "if (global.submenucoord[30] == 6)",
           "if (global.submenucoord[30] == 106)",
           "settings menu row 7 keys (now dispatched by Neutraled)");
        FR("gml_Object_obj_darkcontroller_Step_0",
           "if (global.submenucoord[30] == 0)",
           "if (ntl_settings_row_press()) { } if (global.submenucoord[30] == 0)",
           "settings menu rows 6/7/8 key takeover");
        // Input of the panel page (submenu 51): inserted before the per-frame block for submenu==34 in Step (inside the menuno==5 block)
        FR("gml_Object_obj_darkcontroller_Step_0",
           "if (global.submenu == 34)",
           "if (global.submenu == 51) { ntl_modmenu_page_step(); } if (global.submenu == 34)",
           "Mod settings panel input (submenu 51)");
        FR("gml_Object_obj_darkcontroller_Step_0",
           "global.submenucoord[35] += 1;",
           "global.submenucoord[35] = (global.submenucoord[35] + 1) % 9;",
           "key binding screen loop (down)");
        FR("gml_Object_obj_darkcontroller_Step_0",
           "global.submenucoord[35] -= 1;",
           "global.submenucoord[35] = (global.submenucoord[35] + 8) % 9;",
           "key binding screen loop (up)");

        // 2.8) dialogue text advance (obj_writer) -- **letter spacing** for CJK characters
        // * vanilla writer does not lay out glyphs by their width: `hspace = 8` in Create, and `wx += hspace;` for every character in Draw,
        //   adding another 8 (16 in the Dark World) px only when `global.lang == "en" && jpused == 1`. fnt_mainbig's CJK glyphs are 22 px wide,
        //   while an 8 px step makes neighbouring Han glyphs eat 14 px of each other => a whole line smears together on real hardware (nat-6/nat-8 screenshots).
        // ** Lesson (do not forget): `enhance: {label}` is printed **unconditionally** once the FR is queued (Injector.cs:390),
        //   so it does not mean the search hit. The first version copied `wx += ((hspace * 7) div 4);` from `Neutraled\_test\alldump\`,
        //   but that alldump was an old artifact produced with a **localization pack as the base**, and the pack ships its own layout code; vanilla (0 mod) chapter1 has no such line
        //   => the FR silently did nothing. To judge whether a search is valid you must `--dump` the object's **current deployed artifact**; an old alldump is useless.
        // Fix (two single-line replacements, avoiding the newline risk of multi-line searches):
        //   A) when non-ASCII and not in a Japanese context, raise this cell's step to "that glyph's actual width * textscale + 2";
        //   B) zero `_hspace` (the extra jpused padding) for wide glyphs, so it is not added a second time after A.
        //   => fnt_mainbig Han: 22+2 = 24 px; fnt_main small text: 11+2 = 13 px (no longer stacking 3 px); Japanese (global.lang == "ja") is left completely untouched.
        // ** Off-by-one lesson from the second version of the patch: the first wrote `if (wx - hspace < _ntlw)`, comparing an **absolute coordinate** (x0) as if it were a **step size**,
        //   so the condition was always false => the patch was "present but had zero effect" in the artifact, exposed only when the nat-10 screenshot was pixel-identical to nat-8.
        //   Lesson: never verify a patch by "the code is in the artifact" alone; verify the **rendering on real hardware** (or at least a probe that changes the output).
        FR("gml_Object_obj_writer_Draw_0",
           "        wx += hspace;",
           "        wx += hspace; if (global.lang != \"ja\" && ord(mychar) > 255) { var _ntlw = (string_width(mychar) * max(textscale, 1)) + 2; if (hspace < _ntlw) { wx += (_ntlw - hspace); } }",
           "text kerning (CJK advances by actual glyph width)");
        FR("gml_Object_obj_writer_Draw_0",
           "var _hspace = (global.darkzone == 1) ? 16 : 8;",
           "var _hspace = (global.darkzone == 1) ? 16 : 8; if (global.lang != \"ja\" && ord(mychar) > 255) { _hspace = 0; }",
           "text kerning (wide chars skip jpused extra padding)");
        // 2.9) make the settings menu hold an 8th row: do **not stretch the window**, use scrolling instead
        // * The user's own words: "the Mod Settings entry and its submenu font is too small; don't stretch the settings window, a scrollbar can hold more content"
        //   1) font: the entry row and the panel switch to the game's own mainbig (EmSize 24, CJK glyphs already merged at deploy time by FontMerge) --
        //      see api/ntl_settings_row_draw.gml / api/ntl_modmenu_page_draw.gml (the old version switched to ntl_font_cjk, half the size);
        //   2) window: the box height stays **vanilla** (deploy starts from the vanilla data.win in backup, it was never stretched);
        //      the extra row is accommodated by scrolling -- the visible window is 7 rows (row height 35), and when the cursor reaches the 8th item (Back) the whole column shifts up by 35.
        //   scroll amount = ntl_cfg_scroll() = clamp(global.submenucoord[30] - 6, 0, 1) (api/ntl_cfg_scroll.gml):
        //     coord <= 6 => window = 0..6 (Back is hidden: it falls just outside the lower edge of the vanilla padding area, exactly the "Back overflows" the user reported);
        //     coord = 7 => window = 1..7 (Back lands exactly at yy+360 where vanilla Back was, and Master Volume gives way).
        // * This section is a **second pass** of FRs: within the same group they apply in queue order to the evolving text -- 2.6 already moved
        //   Back/Return to 395/360 and inserted the "Mod Settings" row, and this adds the scrolling for rows 0..4 and 6/7.
        // ** All searches use **variant-independent** short prefixes draw_text(<column>, yy + <row number>,
        //   (chapter1 uses scr_84_get_lang_string(...), chapter4 uses stringsetloc(...)/back_text,
        //     so a long search including the function name matches only one variant -- exactly how 2.6 silently failed before).
        // * Every label row is prefixed with ntl_cfg_row(<slot>): rows outside the window get draw_set_alpha(0) (api/ntl_cfg_row.gml).
        //   slot: 0 master volume / 1 keys / 2 simplified effects / 3 fullscreen-auto run (console) / 4 auto run-border (console) /
        //         5 Mod Settings / 6 Return to Title / 7 Back (5/6/7 are handled by 2.6's inserted statement and by this section respectively).
        FR("gml_Object_obj_darkcontroller_Draw_0",
           "var _xPos = (global.lang == \"en\") ? (xx + 170) : (xx + 150);",
           "var _xPos = (global.lang == \"en\") ? (xx + 170) : (xx + 150); var _ntl_cfg_off = ntl_cfg_scroll() * 35;",
           "settings menu scroll offset (_ntl_cfg_off)");
        FR("gml_Object_obj_darkcontroller_Draw_0",
           "draw_text(_xPos, yy + 150,",
           "ntl_cfg_row(0); draw_text(_xPos, (yy + 150) - _ntl_cfg_off,",
           "settings menu scroll (row 1 master volume)");
        FR("gml_Object_obj_darkcontroller_Draw_0",
           "draw_text(_selectXPos, yy + 150,",
           "draw_text(_selectXPos, (yy + 150) - _ntl_cfg_off,",
           "settings menu scroll (row 1 value)");
        FR("gml_Object_obj_darkcontroller_Draw_0",
           "draw_text(_xPos, yy + 185,",
           "ntl_cfg_row(1); draw_text(_xPos, (yy + 185) - _ntl_cfg_off,",
           "settings menu scroll (row 2 keys)");
        FR("gml_Object_obj_darkcontroller_Draw_0",
           "draw_text(_xPos, yy + 220,",
           "ntl_cfg_row(2); draw_text(_xPos, (yy + 220) - _ntl_cfg_off,",
           "settings menu scroll (row 3 simplified effects)");
        FR("gml_Object_obj_darkcontroller_Draw_0",
           "draw_text(_selectXPos, yy + 220,",
           "draw_text(_selectXPos, (yy + 220) - _ntl_cfg_off,",
           "settings menu scroll (row 3 value)");
        FR("gml_Object_obj_darkcontroller_Draw_0",
           "draw_text(_xPos, yy + 255,",
           "ntl_cfg_row(3); draw_text(_xPos, (yy + 255) - _ntl_cfg_off,",
           "settings menu scroll (row 4 fullscreen / auto-run (console))");
        FR("gml_Object_obj_darkcontroller_Draw_0",
           "draw_text(_selectXPos, yy + 255,",
           "draw_text(_selectXPos, (yy + 255) - _ntl_cfg_off,",
           "settings menu scroll (row 4 value (console))");
        FR("gml_Object_obj_darkcontroller_Draw_0",
           "draw_text(xx + 430, yy + 255,",
           "draw_text(xx + 430, (yy + 255) - _ntl_cfg_off,",
           "settings menu scroll (row 4 value (fullscreen))");
        FR("gml_Object_obj_darkcontroller_Draw_0",
           "draw_text(_xPos, yy + 290,",
           "ntl_cfg_row(4); draw_text(_xPos, (yy + 290) - _ntl_cfg_off,",
           "settings menu scroll (row 5 auto-run / border (console))");
        FR("gml_Object_obj_darkcontroller_Draw_0",
           "draw_text(_selectXPos, yy + 290,",
           "draw_text(_selectXPos, (yy + 290) - _ntl_cfg_off,",
           "settings menu scroll (row 5 value (console))");
        FR("gml_Object_obj_darkcontroller_Draw_0",
           "draw_text(xx + 430, yy + 290,",
           "draw_text(xx + 430, (yy + 290) - _ntl_cfg_off,",
           "settings menu scroll (row 5 value)");
        // * The scrollbar drawing is deliberately **not** here: it lives in the replace of 2.6's "Mod Settings" row FR (written inside that same replace).
        //   Measured lesson: putting it here and searching for text inserted by 2.6 **silently misses** (not "the prefix does not exist" -- those two
        //   chained Back 360->395 replacements do hit; the cause is unknown, suspected UTMT's FindReplace does not guarantee seeing each other's
        //   insertion results in queue order within one code entry). Conclusion: avoid cross-FR text dependencies entirely; append to the same replace instead.

        // 3) key-rebinding enhancement: a key already used by another action -> reject (vanilla silently swaps); F2 is kept
        FR("gml_Object_obj_darkcontroller_Step_0",
           "global.input_k[dupe] = global.input_k[global.submenucoord[35]];",
           "/* Neutraled: same key rejected (no swap) */",
           "key rebind dedupe (reject duplicate binding)");
        FR("gml_Object_obj_darkcontroller_Step_0",
           "global.input_k[global.submenucoord[35]] = new_key;",
           "if (dupe < 0 && new_key != 113) { global.input_k[global.submenucoord[35]] = new_key; }",
           "key rebind guard (F2 cannot be bound)");

        // 4) full-width letter-spacing compensation (only when a font pack with wide glyphs is loaded, e.g. a Chinese mod)
        bool fullwidth = HasWideGlyphs(data, mods);
        if (fullwidth)
        {
            // widened trigger condition: Japanese or Chinese mod enabled
            FR("gml_GlobalScript_scr_texttype",
               "if (font_set && global.lang == \"ja\")",
               "if (font_set && (global.lang == \"ja\" || (variable_global_exists(\"ntl_fullwidth\") && global.ntl_fullwidth)))",
               "fullwidth kerning condition extension");

            // fold the Chinese font index into the letter-spacing branch (handled the same way as the Japanese font)
            var fMain = IndexOfFont(data, "fnt_main");
            var fBig = IndexOfFont(data, "fnt_mainbig");
            if (fMain >= 0)
                FR("gml_GlobalScript_scr_texttype",
                   "if (myfont == 16)", $"if (myfont == 16 || myfont == {fMain})", $"main font kerning (main={fMain})");
            if (fBig >= 0)
                FR("gml_GlobalScript_scr_texttype",
                   "else if (myfont == 13)", $"else if (myfont == 13 || myfont == {fBig})", $"large font kerning (mainbig={fBig})");

            Paths.Log(L("    全角字距补偿: 已启用（检测到宽字形字体包）"));
        }
        else
        {
            Paths.Log(L("    全角字距补偿: 未启用（无宽字形字体包）"));
        }

        // 5) font completion: localization ships text but no font => merge the built-in font pack's glyphs into the game's own fonts
        //    (rationale/approach in the FontMerge header comment; a pure-ASCII artifact touches no font at all)
        if (!string.IsNullOrEmpty(gameRoot) && !string.IsNullOrEmpty(chapter))
            FontMerge.Run(data, gameRoot!, chapter!, mods);
    }

    /// <summary>Index of the font resource in the Fonts table (-1 = absent).</summary>
    private static int IndexOfFont(UndertaleData data, string name)
    {
        for (int i = 0; i < data.Fonts.Count; i++)
            if (data.Fonts[i].Name?.Content == name) return i;
        return -1;
    }

    /// <summary>Decides whether full-width letter spacing is needed: the mod ships a wide-glyph font pack, or the base font already is a Chinese font (very many glyphs).</summary>
    private static bool HasWideGlyphs(UndertaleData data, List<ModEntry> mods)
    {
        // 1) the base font already covers the full character set (e.g. a localized base) => compensation needed
        foreach (var fname in new[] { "fnt_main", "fnt_mainbig" })
        {
            var f = data.Fonts.FirstOrDefault(x => x.Name?.Content == fname);
            if (f != null && f.Glyphs.Count > 500) return true;
        }

        // 2) the mod's own font pack contains wide glyphs
        foreach (var m in mods)
        {
            var fontDir = Path.Combine(m.Dir, "fonts");
            if (!Directory.Exists(fontDir)) continue;
            foreach (var csv in Directory.GetFiles(fontDir, "*.csv"))
            {
                try
                {
                    foreach (var line in File.ReadLines(csv).Take(4000))
                    {
                        var first = line.Split(';', ',').FirstOrDefault()?.Trim();
                        if (string.IsNullOrEmpty(first)) continue;
                        if (!int.TryParse(first, out var cp)) continue;
                        if (cp >= 0x2E80) return true;   // CJK / kana / Hangul wide glyphs
                    }
                }
                catch { }
            }
            // no CSV: enable conservatively whenever a font pack exists (common for Chinese mods)
            if (Directory.GetFiles(fontDir, "*.json").Length > 0 &&
                Directory.GetFiles(fontDir, "*.png").Length > 0)
                return true;
        }
        return false;
    }

    /// <summary>Audio channel leak prevention: stop existing instances of the same resource before playing loops/short SFX; reuse streams to avoid recreating them.</summary>
    /// <summary>Object event hook: inserts dispatch calls before and after the event code of the given object.</summary>
    private static void ApplyObjectHooks(CodeImportGroup group, UndertaleData data, List<ModEntry> mods)
    {
        var decls = ObjectHooks.Collect(mods);
        if (decls.Count == 0) return;
        Paths.Log(L("  对象事件 Hook 声明: {0} 条", decls.Count));

        var gctx = new GlobalDecompileContext(data);
        var jsonItems = new List<string>();
        int applied = 0;

        // * Fix of 2026-11-04: previously the same event code was wrapped once per **declaration** --
        //   1) declaring the same object event several times (pre + override) wrapped it in extra layers;
        //   2) the generated pre code only called "pre"/"post" and **never "override"** =>
        //     object event hooks with mode:"override" in mod.json never took over (declared but silently inert).
        //   Now grouped by object+event, generating all three dispatch points (pre / override / post) at once.
        var seen = new HashSet<string>();
        foreach (var d in decls)
        {
            // event code block name: gml_Object_<obj>_<Event>
            var codeName = "gml_Object_" + d.Object + "_" + d.Event;
            if (!seen.Add(codeName))
            {
                // this event was already wrapped: only record the declaration, do not insert again
                jsonItems.Add("{\"object\":\"" + d.Object + "\",\"event\":\"" + d.Event +
                              "\",\"mode\":\"" + d.Mode + "\",\"handler\":\"" + d.Handler.Replace("\\", "/") +
                              "\",\"moddir\":\"" + d.ModDir.Replace("\\", "/") + "\"}");
                continue;
            }
            var code = data.Code.ByName(codeName);
            if (code == null)
            {
                Paths.Log(L("    [警告] 找不到对象事件: {0}", codeName));
                continue;
            }

            string src;
            try { src = DecompileWith(gctx, data, codeName); }
            catch { continue; }

            var pre = "var _ntlOev = ntl_oev_run(\"" + d.Object + "\", \"" + d.Event + "\", id, \"pre\");\r\n" +
                      "var _ntlOevO = ntl_oev_run(\"" + d.Object + "\", \"" + d.Event + "\", id, \"override\");\r\n" +
                      "if (_ntlOevO[0] == 1) exit;\r\n" +
                      "if (_ntlOev[0] == 1) exit;\r\n";
            var post = "\r\nntl_oev_run(\"" + d.Object + "\", \"" + d.Event + "\", id, \"post\");\r\n";

            var patched = pre + src + post;
            try
            {
                group.QueueReplace(code, patched);
                applied++;
                jsonItems.Add("{\"object\":\"" + d.Object + "\",\"event\":\"" + d.Event +
                              "\",\"mode\":\"" + d.Mode + "\",\"handler\":\"" + d.Handler.Replace("\\", "/") +
                              "\",\"moddir\":\"" + d.ModDir.Replace("\\", "/") + "\"}");
                Paths.Log(L("    对象事件: {0}.{1} ({2})", d.Object, d.Event, d.Mode));
            }
            catch { }
        }

        // write the registry
        if (jsonItems.Count > 0)
        {
            var regPath = Path.Combine(Paths.NeutraledRoot(Paths.DetectGameRoot()), "object-hooks.json");
            try
            {
                Paths.SafeWrite(regPath, "{\"hooks\":[" + string.Join(",", jsonItems) + "]}");
            }
            catch { }
        }
        Paths.Log(L("    对象事件 Hook 应用: {0} 个", applied));
    }

    /// <summary>Built-in function hook: redirects every call to the given built-in function in the game to a wrapper script.</summary>
    private static void ApplyBuiltinHooks(CodeImportGroup group, UndertaleData data, List<ModEntry> mods)
    {
        var decls = BuiltinHooks.Collect(mods);
        if (decls.Count == 0) return;

        var funcNames = decls.Select(d => d.Func).Distinct().ToList();
        Paths.Log(L("  内置函数 Hook 声明: {0} 条（涉及 {1} 个函数）", decls.Count, funcNames.Count));

        // ---- 1) generate and register the wrapper script ----
        var wrappers = BuiltinHooks.GenerateWrappers(funcNames);
        foreach (var (scriptName, src) in wrappers)
        {
            var codeName = "gml_Script_" + scriptName;
            var code = data.Code.ByName(codeName) ?? UndertaleCode.CreateEmptyEntry(data, codeName);
            group.QueueReplace(code, src);

            var existingScript = data.Scripts.ByName(scriptName);
            if (existingScript == null)
            {
                var s = new UndertaleScript();
                s.Name = data.Strings.MakeString(scriptName);
                s.Code = code;
                data.Scripts.Add(s);
            }
            else existingScript.Code = code;
            Paths.Log(L("    包装: {0}", scriptName));
        }

        // ---- 2) redirect across all code blocks: func( -> ntl_bh_func( ----
        var skipPrefixes = new[] { "gml_Script_ntl_bh_", "gml_Script_ntl_", "gml_Object_obj_ntl_core_" };
        var gctx = new GlobalDecompileContext(data);
        int blocks = 0, repl = 0;

        foreach (var code in data.Code)
        {
            var nm = code.Name?.Content;
            if (string.IsNullOrEmpty(nm)) continue;
            if (skipPrefixes.Any(p => nm.StartsWith(p, StringComparison.Ordinal))) continue;

            string src;
            try { src = DecompileWith(gctx, data, nm); }
            catch { continue; }
            if (string.IsNullOrEmpty(src)) continue;
            if (!funcNames.Any(f => src.Contains(f + "("))) continue;

            var patched = src;
            int local = 0;
            foreach (var fn in funcNames)
            {
                var from = fn + "(";
                var to = "ntl_bh_" + fn + "(";
                int idx;
                while ((idx = patched.IndexOf(from, StringComparison.Ordinal)) >= 0)
                {
                    // avoid double replacement (skip anything already written as ntl_bh_xxx()
                    if (idx >= 7 && patched.Substring(idx - 7, 7) == "ntl_bh_") break;
                    patched = patched.Substring(0, idx) + to + patched.Substring(idx + from.Length);
                    local++;
                    if (local > 3000) break;
                }
            }
            if (local == 0) continue;
            try { group.QueueReplace(code, patched); blocks++; repl += local; }
            catch { }
        }
        Paths.Log(L("    调用重定向: {0} 处（{1} 个代码块）", repl, blocks));
    }

    /// <summary>Face drawing redirect: rewrites draw_sprite_ext( into ntl_face_draw( inside vanilla obj_face's Draw.
    ///
    /// Purpose: make the PNG replacement from Neutraled/faces/index.json take effect at runtime -- swapping face images no longer requires repacking data.win.
    /// Only touches the obj_face family (one Draw event per chapter, a dozen or so call sites), so the cost is negligible;
    /// the wrapper lives under the gml_Script_ntl_ prefix, which the Injector no longer rewrites, so it cannot recurse into itself.
    /// Warns loudly when not found (never prints a fake "applied").</summary>
    private static void RedirectFaceDraw(CodeImportGroup group, UndertaleData data)
    {
        GlobalDecompileContext? gctx = null;
        int totalCodes = 0, totalCalls = 0;
        foreach (var code in data.Code)
        {
            var nm = code.Name?.Content;
            if (string.IsNullOrEmpty(nm)) continue;
            if (!nm.StartsWith("gml_Object_obj_face_", StringComparison.Ordinal)) continue;

            gctx ??= new GlobalDecompileContext(data);
            string src;
            try { src = DecompileWith(gctx, data, nm); }
            catch (Exception ex) { Paths.Log(L("    [警告] {0} 反编译失败: {1}", nm, ex.Message)); continue; }
            if (string.IsNullOrEmpty(src) || !src.Contains("draw_sprite_ext(")) continue;

            var sb = new System.Text.StringBuilder(src.Length);
            int i = 0, n = 0;
            while (true)
            {
                int k = src.IndexOf("draw_sprite_ext(", i, StringComparison.Ordinal);
                if (k < 0) { sb.Append(src, i, src.Length - i); break; }
                sb.Append(src, i, k - i).Append("ntl_face_draw(");
                i = k + "draw_sprite_ext(".Length;
                n++;
            }
            if (n == 0) continue;
            group.QueueReplace(code, sb.ToString());
            Paths.Log(L("    头像绘制: {0}（{1} 处）", nm, n));
            totalCodes++;
            totalCalls += n;
        }
        if (totalCalls == 0)
            Paths.Log(L("    [警告] 没找到 obj_face 的 draw_sprite_ext ⇒ 自定义头像图不会生效"));
        else
            Paths.Log(L("    头像绘制重定向: {0} 个事件 / {1} 处调用", totalCodes, totalCalls));
    }

    /// <summary>Redirects every input-reading function in the game to wrapper functions carrying the console guard.
    ///
    /// Background: the game has 40+ objects calling keyboard_check_pressed / keyboard_check etc. directly,
    /// and kbdBlocked only covers the part that goes through sunkus_kb_check. A global text replacement is the most reliable approach.
    /// Replacement rules (mind the order: longest first, so substrings are not replaced by mistake):
    ///   keyboard_check_pressed(  -> ntl_kb_guard_pressed(
    ///   keyboard_check_released( -> ntl_kb_guard_released(
    ///   keyboard_check_direct(   -> ntl_kb_guard_direct(
    ///   keyboard_check(          -> ntl_kb_guard_check(</summary>

    /// <summary>Code-layout fingerprint: the names and instruction counts of all code objects.
    /// Used as the cache key -- switching the base (a different data.win) necessarily yields a different key, so a stale cache is never reused.</summary>
    private static string InputScanCacheKey(UndertaleData data)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in data.Code)
            sb.Append(c.Name?.Content ?? "").Append('|').Append(c.Instructions.Count).Append('\n');
        var hash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    private static List<string>? InputScanCacheLoad(string cacheDir, string key)
    {
        try
        {
            var p = Path.Combine(cacheDir, "inputscan-" + key + ".txt");
            if (!File.Exists(p)) return null;
            return File.ReadAllLines(p).Where(l => l.Trim().Length > 0).ToList();
        }
        catch { return null; }
    }

    private static void InputScanCacheSave(string cacheDir, string key, List<string> names)
    {
        try
        {
            Directory.CreateDirectory(cacheDir);
            File.WriteAllLines(Path.Combine(cacheDir, "inputscan-" + key + ".txt"), names);
        }
        catch { }
    }

    private static void RedirectInputFunctions(CodeImportGroup group, UndertaleData data, string cacheDir)
    {
        // skip our own scripts (avoid replacing ourselves)
        var skipPrefixes = new[] { "gml_Script_ntl_", "gml_Object_obj_ntl_core_" };
        var rules = new (string from, string to)[]
        {
            ("keyboard_check_pressed(",  "ntl_kb_guard_pressed("),
            ("keyboard_check_released(", "ntl_kb_guard_released("),
            ("keyboard_check_direct(",   "ntl_kb_guard_direct("),
            ("keyboard_check(",          "ntl_kb_guard_check("),
        };

        // ** Performance: this step has to decompile a **huge** number of code blocks (chapter5: ~25k objects, ~20 seconds),
        //    but the result depends only on **the game's own code inside the base data.win**, not on which mods the player enables.
        //    So it caches "which objects contain keyboard_check" by the base's SHA-256,
        //    and from the second run on (e.g. only a mod was changed) it hits the cache and skips those 20 seconds.
        //    [WARN] Tried replacing it with an "instruction-level pre-filter" (reading Call's ValueInt as a function index): not viable --
        //      in this data.win ValueInt is not a function-table index at all (measured 396816 out of range, 7136 resolving to an unrelated script),
        //      and the audit showed it would miss 83 real call sites (coverage 120 blocks -> 37 blocks). That approach was abandoned.
        var baseKey = InputScanCacheKey(data);
        var cachedNames = NoCache ? null : InputScanCacheLoad(cacheDir, baseKey);
        var candidates = new List<UndertaleCode>();
        if (cachedNames != null)
        {
            foreach (var nm2 in cachedNames)
            {
                var c3 = data.Code.ByName(nm2);
                if (c3 != null) candidates.Add(c3);
            }
            Paths.Log(L("    输入扫描: 命中缓存（{0} 个对象，基底 {1}）", candidates.Count, baseKey));
        }
        else
        {
            // ** Structural fast criterion (**proven equivalent against the audit**, see InputScanAudit / --audit-inputscan):
            //   without decompiling, scan the function references attached to the instructions directly (Call.ValueFunction, a strongly typed UndertaleFunction).
            //   Measured on chapter5: decompiling object by object 15.6s -> scanning instructions ~0.3s, candidate set identical (120 = 120, 0 missed, 0 extra).
            //   The earlier failure came from using Call.ValueInt (which is not a function index); ValueFunction is the strong reference UTMT resolved. OK
            foreach (var code in data.Code)
            {
                var nm0 = code.Name?.Content;
                if (string.IsNullOrEmpty(nm0)) continue;
                if (skipPrefixes.Any(p => nm0.StartsWith(p, StringComparison.Ordinal))) continue;
                bool hit = false;
                foreach (var instr in code.Instructions)
                {
                    try
                    {
                        var uf = instr.ValueFunction;
                        if (uf != null && (uf.Name?.Content ?? "").StartsWith("keyboard_", StringComparison.Ordinal)) { hit = true; break; }
                    }
                    catch { }
                }
                if (hit) candidates.Add(code);
            }
        }

        // * Reuse a single global decompile context (rebuilding it is the most expensive part, about 3 seconds each)
        var sharedGctx = new GlobalDecompileContext(data);

        int codeCount = 0, replCount = 0, skipped = 0;
        var foundNames = new List<string>();
        foreach (var code in candidates)
        {
            var nm = code.Name?.Content;
            if (string.IsNullOrEmpty(nm)) continue;

            string src;
            try { src = DecompileWith(sharedGctx, data, nm); }
            catch { continue; }
            if (string.IsNullOrEmpty(src)) continue;
            if (!src.Contains("keyboard_check")) { skipped++; continue; }
            foundNames.Add(nm);

            var patched = src;
            int localRepl = 0;
            foreach (var (from, to) in rules)
            {
                // plain global replacement (these function names never appear in strings)
                int idx;
                while ((idx = patched.IndexOf(from, StringComparison.Ordinal)) >= 0)
                {
                    patched = patched.Substring(0, idx) + to + patched.Substring(idx + from.Length);
                    localRepl++;
                    if (localRepl > 500) break;   // safety cap
                }
            }
            if (localRepl == 0) continue;

            // replace as a whole with ImportGroup (preserving the original bytecode structure)
            try
            {
                group.QueueReplace(code, patched);
                codeCount++;
                replCount += localRepl;
            }
            catch { }
        }
        Paths.Log(L("  输入函数重定向: {0} 处（涉及 {1} 个代码块，字节码预筛跳过 {2} 个）", replCount, codeCount, skipped));
        // on a cache miss, persist the scan result so the next run (same base, only mods changed) can reuse it directly
        if (cachedNames == null)
        {
            InputScanCacheSave(cacheDir, baseKey, foundNames);
            Paths.Log(L("    输入扫描: 已缓存 {0} 个对象（键 {1}）", foundNames.Count, baseKey));
        }
    }

    /// <summary>Console input blocking: patch the game's input manager to return early while the console is open.
    ///
    /// Background: DELTARUNE reads input with keyboard_check_direct (straight from the hardware),
    /// and GM's keyboard_clear / keyboard_set_map have no effect on it. The only workable approach is
    /// to make the game's own input functions skip directly when they see "the console is open".</summary>
    /// <summary>Fast deploy mode: skips the input function redirect (faster deploy, but console input blocking stops working in-chapter)</summary>
    public static bool FastDeploy = false;

    private static void ApplyConsoleInputBlock(CodeImportGroup group, UndertaleData data)
    {
        // * The right approach: use the game's own kbdBlocked flag (see sunkus_kb_check),
        //    which is set in BeginStep and through which all of the game's input is filtered.
        //    Here we only add a safety net for the few objects that call keyboard_check_direct directly.
        var targets = new[] {
            "gml_Object_obj_overworld_darkness_bullet_maker_Step_0",
            "gml_Object_obj_bullettester_new_Step_0",
            "gml_Object_obj_bullettester_Step_0"
        };
        int patched = 0;
        foreach (var name in targets)
        {
            var code = data.Code.ByName(name);
            if (code == null) continue;
            string src;
            try { src = Decompile(data, name); }
            catch { continue; }

            // insert the blocking logic at the start of the function body
            // note: F2 (113) must not be cleared, otherwise the console itself cannot be opened
            var guard = "if (variable_global_exists(\"ntl_console_open\") && global.ntl_console_open) " +
                        "{ keyboard_clear(vk_enter); keyboard_clear(vk_escape); keyboard_clear(vk_space); " +
                        "keyboard_clear(vk_left); keyboard_clear(vk_right); keyboard_clear(vk_up); keyboard_clear(vk_down); " +
                        "keyboard_clear(ord(\"Z\")); keyboard_clear(ord(\"X\")); keyboard_clear(ord(\"C\")); " +
                        "keyboard_string = \"\"; return 0; }\r\n";

            // insertion point: for script resources, right after the first {; for event code, straight at the beginning
            string patchedSrc;
            if (name.StartsWith("gml_Object_"))
            {
                patchedSrc = guard + src;
            }
            else
            {
                var idx = src.IndexOf('{');
                if (idx < 0) continue;
                patchedSrc = src.Insert(idx + 1, "\r\n" + guard);
            }

            group.QueueReplace(code, patchedSrc);
            patched++;
            Paths.Log(L("  控制台输入屏蔽: {0}", name));
        }
        if (patched == 0) Paths.Log(L("  [提示] 未找到 scr_input_manager，控制台输入屏蔽跳过"));
    }

    /// <summary>Audio leak-prevention rewrite.
    /// * 1.0.1: switched to "decompile -> regex/text rewrite -> replace the whole entry", and it **only reports success when the source really changed**.
    ///   The old implementation used QueueFindReplace with hardcoded search strings: when the shape did not match, UndertaleModLib silently skipped it,
    ///   yet the log still printed "audio leak prevention: xxx" => ch2-ch5's snd_init / snd_free_all were never patched
    ///   (the actual shape of each chapter measured with sdump on 2026-10-02; the full localization-pack base is byte-identical to the vanilla backup):
    ///     snd_init    : the holder object id differs per chapter (ch1=134/ch2=186/ch3=1293/ch4=1160/ch5=1302),
    ///                   and ch2+ has one extra line `_astream.songname = arg0;`
    ///     snd_free_all: `with (134|186|1293|1160|1302)`, ch5 has one more `with (40)`, root uses `with (obj_astream)`
    ///     snd_play    : ch1/ch2 only have `return audio_play_sound(arg0, 50, 0);`;
    ///                   ch3/ch4/ch5 have 3 wrapper functions each with `var _snd = audio_play_sound(arg0, 50, 0);`
    ///     mus_loop/mus_play: same shape across all chapters (a text replacement suffices)
    /// </summary>
    private static void QueueAudioGuards(CodeImportGroup group, UndertaleData data, GlobalDecompileContext gctx)
    {
        // single entry point: warn loudly when it cannot be changed (never print a fake "patched")
        void Patch(string codeName, Func<string, (string? src, int n)> rewrite, string what)
        {
            var code = data.Code.ByName(codeName);
            if (code == null) { Paths.Log(L("    [跳过] {0} 不存在（{1}）", codeName, what)); return; }

            string src;
            try { src = DecompileWith(gctx, data, codeName); }
            catch (Exception ex) { Paths.Log(L("    [警告] {0} 反编译失败，{1} 未生效: {2}", codeName, what, ex.Message)); return; }

            string? outp; int n;
            try { (outp, n) = rewrite(src); }
            catch (Exception ex) { Paths.Log(L("    [警告] {0} 改写异常，{1} 未生效: {2}", codeName, what, ex.Message)); return; }

            if (outp == null || n == 0 || string.Equals(outp, src, StringComparison.Ordinal))
            {
                Paths.Log(L("    [警告] {0} 形状不匹配 ⇒ {1} **未生效**（该章节形状变了，需补候选串/改锚点）", codeName, what));
                return;
            }
            group.QueueReplace(code, outp);
            Paths.Log(L("    {0}: {1}（改写 {2} 处）", what, codeName, n));
        }

        static int CountOf(string hay, string needle)
        {
            int n = 0;
            for (int i = 0; (i = hay.IndexOf(needle, i, StringComparison.Ordinal)) >= 0; i += needle.Length) n++;
            return n;
        }

        // ---- short SFX: keep exactly one instance of the same sound at any time ----
        // shape A (ch1/ch2): return audio_play_sound(arg0, 50, 0);
        // shape B (ch3/ch4/ch5): one line each in the snd_play / soundplay / sound_play wrapper functions
        Patch("gml_GlobalScript_snd_play", s =>
        {
            var rx = new Regex(@"(?m)^([ \t]*)(var _snd = |return )audio_play_sound\(arg0, 50, 0\);");
            int n = rx.Matches(s).Count;
            if (n == 0) return (null, 0);
            var outp = rx.Replace(s, m => m.Groups[1].Value + "audio_stop_sound(arg0);\n"
                                       + m.Groups[1].Value + m.Groups[2].Value + "audio_play_sound(arg0, 50, 0);");
            return (outp, n);
        }, L("音频防泄漏(snd_play)"));

        // ---- music loops / BGM (same shape in every chapter) ----
        foreach (var (codeName, fn, needle) in new[] {
            ("gml_GlobalScript_mus_loop", "mus_loop", "_xsndinstance = audio_play_sound(arg0, 90, 1);"),
            ("gml_GlobalScript_mus_play", "mus_play", "_xsndinstance = audio_play_sound(arg0, 90, 0);") })
        {
            Patch(codeName, s =>
            {
                int n = CountOf(s, needle);
                if (n == 0) return (null, 0);
                return (s.Replace(needle, "audio_stop_sound(arg0);\n    " + needle), n);
            }, L("音频防泄漏({0})", fn));
        }

        // ---- stream reuse: do not recreate a stream with the same name (prevents handle leaks) ----
        // * What is cached is the **holder instance**, not the stream handle: snd_free / snd_free_all destroy the
        //   obj_astream holding it (obj_astream_Destroy_0 = audio_destroy_stream(mystream)), so caching the stream handle
        //   yields a dead stream (symptom: "music does not play / music lags behind"). Instead it checks liveness with instance_exists and reuses,
        //   rebuilding the stream once the holder has been destroyed.
        Patch("gml_GlobalScript_snd_init", s =>
        {
            var rx = new Regex(@"_mystream = audio_create_stream\(initsongvar\);\r?\n([ \t]*)_astream = instance_create\(0, 0, (\d+)\);\r?\n[ \t]*_astream\.mystream = _mystream;");
            int n = rx.Matches(s).Count;
            if (n == 0) return (null, 0);
            var outp = rx.Replace(s, m =>
                "if (!variable_global_exists(\"ntl_stream_cache\")) global.ntl_stream_cache = ds_map_create();\n" +
                "    _astream = noone;\n" +
                "    if (ds_map_exists(global.ntl_stream_cache, initsongvar))\n" +
                "    {\n" +
                "        _astream = ds_map_find_value(global.ntl_stream_cache, initsongvar);\n" +
                "        if (!instance_exists(_astream)) { ds_map_delete(global.ntl_stream_cache, initsongvar); _astream = noone; }\n" +
                "    }\n" +
                "    if (_astream == noone)\n" +
                "    {\n" +
                "        _mystream = audio_create_stream(initsongvar);\n" +
                "        _astream = instance_create(0, 0, " + m.Groups[2].Value + ");\n" +
                "        _astream.mystream = _mystream;\n" +
                "        ds_map_add(global.ntl_stream_cache, initsongvar, _astream);\n" +
                "    }\n" +
                "    else\n" +
                "    {\n" +
                "        _mystream = _astream.mystream;\n" +
                "    }");
            return (outp, n);
        }, L("音频防泄漏(snd_init)"));

        // ---- release: clear the cache along with it, so no destroyed holder instance is left behind ----
        // covers 6 actual shapes (the `with (<id>)` of ch1-ch5 and the root's `with (obj_astream)`):
        // match the function header only, not the destroy body; insert at the first line of the function body (the self-healing logic covers ordering issues too).
        Patch("gml_GlobalScript_snd_free_all", s =>
        {
            var rx = new Regex(@"function snd_free_all\(\)\r?\n\{\r?\n");
            if (!rx.IsMatch(s)) return (null, 0);
            var outp = rx.Replace(s,
                "function snd_free_all()\n{\n    if (variable_global_exists(\"ntl_stream_cache\")) ds_map_clear(global.ntl_stream_cache);\n", 1);
            return (outp, 1);
        }, L("音频防泄漏(snd_free_all)"));
    }

    private static string BuildManifest(List<ModEntry> mods, Dictionary<string, string> modMain)
    {
        if (mods.Count == 0) return "// (no mods)";
        var sb = new System.Text.StringBuilder();
        foreach (var m in mods)
        {
            var entry = modMain.TryGetValue(m.Id, out var e) ? e : "";
            sb.Append($"ntl_mod_register(\"{Escape(m.Id)}\", \"{Escape(m.Name)}\", \"{Escape(m.Version)}\", \"{entry}\");\n");
        }
        return sb.ToString().TrimEnd('\n');
    }

    public static string Sanitize(string s)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in s) sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '_');
        return sb.ToString();
    }

    /// <summary>
    /// Also rewrites references to a renamed script throughout the source (the neighbouring characters must not be identifier characters or '.',
    /// to avoid touching member accesses such as global.xxx). Only used **inside a single mod's own scripts**,
    /// so it never breaks another mod's calls to a script of the same name.
    /// </summary>
    private static string RewriteIdentifiers(string src, Dictionary<string, string> rename)
    {
        var result = src;
        foreach (var kv in rename)
        {
            var rx = "(?<![A-Za-z0-9_.])" + System.Text.RegularExpressions.Regex.Escape(kv.Key) + "(?![A-Za-z0-9_])";
            result = System.Text.RegularExpressions.Regex.Replace(result, rx, kv.Value);
        }
        return result;
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
}