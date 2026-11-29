using System.Text.Json;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Compiler;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using Underanalyzer.Decompiler;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>**Compile self-check**: compile the GML sources of a mod/layer directory into one CodeImportGroup using the **same layout rules** as deployment,
/// reporting per file "which .gml files fail a real compile" and printing the source near the reported lines.
///
/// ★ Why it exists: --layer-from-base is "decompile → save .gml → recompile at deploy time", and the decompiler's
///   output is **not guaranteed** to compile back verbatim (measured: dojo's gml_Script_dj_form_apply only blew up
///   during the [4/5] injection step of deployment with "Expression floating outside of any statement around line 23",
///   wasting several minutes). This command loads data.win, compiles file by file, and pinpoints file and line in seconds.
///
/// Usage: ntl-gui.exe --gml-check &lt;data.win&gt; &lt;mod chapter directory&gt;
/// Exit code: 0 = all pass (or files are missing) / 1 = some compile failure (CI friendly)</summary>
public static class GmlCheck
{
    public static int Run(string dataWin, string modDir, string? mode = null)
    {
        Opt opt;
        try { opt = Opt.Parse(mode); }
        catch (Exception ex) { Console.WriteLine(L("[错误] ") + ex.Message); return 1; }
        if (!File.Exists(dataWin)) { Console.WriteLine(L("找不到: ") + dataWin); return 1; }

        Console.WriteLine(L("编译自检: {0}", dataWin));
        Console.WriteLine(L("  层: {0}", modDir));
        if (opt.Any) Console.WriteLine(L("  模拟部署差异: {0}", opt.Describe));

        var data = LoadData(dataWin);
        var used = new HashSet<string>(data.Scripts.Select(s => s.Name?.Content ?? ""), StringComparer.Ordinal);
        var items = new List<(string CodeName, string Path, string What)>();
        var dirs = modDir.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        int nPatch = 0, nEvt = 0;
        foreach (var dir in dirs)
        {
            var jsonPath = Path.Combine(dir, "mod.json");
            if (!File.Exists(jsonPath)) { Console.WriteLine(L("找不到: ") + jsonPath); return 1; }
            ModEntry meta;
            try { meta = JsonSerializer.Deserialize<ModEntry>(File.ReadAllText(jsonPath), Paths.Json)!; }
            catch (Exception ex) { Console.WriteLine(L("[错误] mod.json 解析失败: ") + ex.Message); return 1; }
            if (meta == null) { Console.WriteLine(L("[错误] mod.json 是空的")); return 1; }
            var got = Collect(data, meta, dir, opt, used);
            items.AddRange(got);
            nPatch += meta.Patches.Count;
            nEvt += meta.Objects.Sum(o => o.Events.Count);
            if (dirs.Length > 1) Console.WriteLine(L("  + {0}: 排入 {1} 条", meta.Id, got.Count));
        }
        Console.WriteLine(L("  待编译: {0} 条（新脚本 {1} / patch {2} / 对象事件 {3}）",
            items.Count, items.Count(x => x.What == "new script"), nPatch, nEvt));

        // First pass: exactly like deployment (lay everything into one group)
        var bad = new List<string>();
        var oneShot = TryOneGroup(data, items, opt, dirs, out var bigError);
        if (oneShot)
        {
            Console.WriteLine(L("  [通过] 全部 {0} 条一次性编译成功", items.Count));
            return 0;
        }

        Console.WriteLine(L("  [失败] 整批编译不通过，改为逐个文件定位（只报失败项）"));
        Console.WriteLine("         " + string.Join("\n         ", FirstLines(bigError, 4)));

        // Second pass: reload data.win (the first pass's Import may already have modified in-memory data), then compile file by file
        data = LoadData(dataWin);
        var seen = new HashSet<int>();
        int ok = 0, missing = 0;
        foreach (var it in items)
        {
            if (!File.Exists(it.Path)) { missing++; Console.WriteLine(L("  [缺文件] {0} ← {1}", it.CodeName, it.Path)); continue; }
            var src = File.ReadAllText(it.Path);
            if (TryOne(data, it, src, opt, out var err)) { ok++; continue; }
            bad.Add(it.CodeName);
            Console.WriteLine(L("  [失败] {0}（{1}）", it.CodeName, it.What));
            Console.WriteLine("         " + it.Path);
            foreach (var l in FirstLines(err, 6)) Console.WriteLine("         " + l);
            foreach (Match m in Regex.Matches(err ?? "", @"line (\d+)"))
            {
                if (!int.TryParse(m.Groups[1].Value, out var ln) || !seen.Add(ln)) continue;
                foreach (var t in Around(src, ln)) Console.WriteLine("         " + t);
            }
        }
        Console.WriteLine(L("  逐个编译: 通过 {0} / 失败 {1} / 缺文件 {2}", ok, bad.Count, missing));
        if (bad.Count > 0)
        {
            Console.WriteLine(L("  [结论] {0} 个文件编译不过 ⇒ 部署会在 [4/5] 注入处直接失败（游戏不会更新）", bad.Count));
            foreach (var b in bad) Console.WriteLine("    " + b);
            return 1;
        }
        return 0;
    }

    /// <summary>Collect the entries to compile: code entry name + source file + category (consistent with the Injector's layout rules).</summary>
    private static List<(string CodeName, string Path, string What)> Collect(UndertaleData data, ModEntry meta, string modDir, Opt opt, HashSet<string> used)
    {
        var items = new List<(string, string, string)>();
        // gml/ → new script: Injector step 0) pre-scan = file name wins; on a name collision with an existing script, prepend the ntl_<id>_ prefix
        var gmlDir = Path.Combine(modDir, "gml");
        if (Directory.Exists(gmlDir))
        {
            var safeId = DeltaImport.Sanitize(meta.Id);
            foreach (var f in Directory.GetFiles(gmlDir, "*.gml").OrderBy(x => x, StringComparer.Ordinal))
            {
                var stem = Path.GetFileNameWithoutExtension(f);
                var sn = stem;
                if (used.Contains(sn)) sn = "ntl_" + safeId + "_" + stem;
                used.Add(sn);
                items.Add(((opt.Global ? "gml_GlobalScript_" : "gml_Script_") + sn, f, "new script"));
            }
        }
        foreach (var p in meta.Patches)
            items.Add((p.Target, Path.Combine(modDir, p.File), "patch"));
        foreach (var o in meta.Objects)
            foreach (var e in o.Events)
                items.Add((ObjectEvents.CodeName(o.Name, e.Type, e.Subtype), Path.Combine(modDir, e.File), "object event " + o.Name));
        return items;
    }

    private static UndertaleData LoadData(string path)
    {
        using var fs = File.OpenRead(path);
        return UndertaleIO.Read(fs, null, m => { });
    }

    private static bool TryOneGroup(UndertaleData data, List<(string CodeName, string Path, string What)> items, Opt opt, string[] dirs, out string? error)
    {
        error = null;
        try
        {
            var group = NewGroup(data);
            foreach (var it in items)
            {
                if (!File.Exists(it.Path)) continue;
                var code = GetOrCreate(data, it.CodeName, it.What, opt);
                group.QueueReplace(code, File.ReadAllText(it.Path));
            }
            if (opt.Res) ImportResources(data, opt, dirs);
            group.Import(true);
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    private static bool TryOne(UndertaleData data, (string CodeName, string Path, string What) it, string src, Opt opt, out string? error)
    {
        error = null;
        try
        {
            var group = NewGroup(data);
            var code = GetOrCreate(data, it.CodeName, it.What, opt);
            group.QueueReplace(code, src);
            group.Import(true);
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    /// <summary>Create or fetch code entries per mode differences (deployment is "unconditional CreateEmptyEntry + create script resource").</summary>
    private static UndertaleCode GetOrCreate(UndertaleData data, string codeName, string what, Opt opt)
    {
        var code = opt.Dup
            ? UndertaleCode.CreateEmptyEntry(data, codeName)
            : (data.Code.ByName(codeName) ?? UndertaleCode.CreateEmptyEntry(data, codeName));
        if (opt.Asset && what.StartsWith("new script", StringComparison.Ordinal))
        {
            var asset = AssetName(codeName);
            if (asset != null && !data.Scripts.Any(s => string.Equals(s.Name?.Content, asset, StringComparison.Ordinal)))
                data.Scripts.Add(new UndertaleScript { Name = data.Strings.MakeString(asset), Code = code });
        }
        return code;
    }

    private static string? AssetName(string codeName)
    {
        if (codeName.StartsWith("gml_Script_", StringComparison.Ordinal)) return codeName.Substring("gml_Script_".Length);
        if (codeName.StartsWith("gml_GlobalScript_", StringComparison.Ordinal)) return codeName.Substring("gml_GlobalScript_".Length);
        return null;
    }

    /// <summary>Emulate deployment's entry semantics: asset / dup / global, combinable with commas; deploy = asset+dup.</summary>
    private sealed class Opt
    {
        public bool Asset, Dup, Global;
        public bool Sprites, Sounds;
        public bool Res => Sprites || Sounds;
        public bool Any => Asset || Dup || Global || Res;
        public string Describe => string.Join("+", new[] { Asset ? "asset" : null, Dup ? "dup" : null, Global ? "global" : null, Sprites ? "sprites" : null, Sounds ? "sounds" : null }.Where(x => x != null));

        public static Opt Parse(string? mode)
        {
            var o = new Opt();
            if (string.IsNullOrWhiteSpace(mode)) return o;
            foreach (var t in mode.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                switch (t.ToLowerInvariant())
                {
                    case "check": break;
                    case "asset": o.Asset = true; break;
                    case "dup": o.Dup = true; break;
                    case "global": o.Global = true; break;
                    case "deploy": o.Asset = true; o.Dup = true; break;
                    case "res": o.Sprites = true; o.Sounds = true; break;
                    case "sprites": o.Sprites = true; break;
                    case "sounds": o.Sounds = true; break;
                    default: throw new ArgumentException("unknown mode: " + t + " (available: check / asset / dup / global / deploy / res / sprites / sounds, comma-separated)");
                }
            return o;
        }
    }

    /// <summary>Emulate deployment segments 2.2/2.3: import sprite/sound resource packs after the queue is laid out and before compiling (the key step for reproducing "resource import + compile" combination bugs).</summary>
    private static void ImportResources(UndertaleData data, Opt opt, string[] dirs)
    {
        foreach (var dir in dirs)
        {
            if (opt.Sprites)
            {
                var spDir = Path.Combine(dir, "sprites");
                if (Directory.Exists(spDir))
                {
                    Console.WriteLine(L("  资源: 精灵包 {0}", spDir));
                    SpriteImport.Import(data, spDir);
                }
            }
            if (opt.Sounds)
            {
                var sndDir = Path.Combine(dir, "sounds");
                if (Directory.Exists(sndDir))
                {
                    Console.WriteLine(L("  资源: 声音包 {0}", sndDir));
                    SoundImport.Import(data, sndDir);
                }
            }
        }
    }

    private static CodeImportGroup NewGroup(UndertaleData data)
    {
        IDecompileSettings? settings = null;
        return new CodeImportGroup(data, new GlobalDecompileContext(data), settings!);
    }

    private static IEnumerable<string> FirstLines(string? text, int n)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
        return text.Replace("\r", "").Split('\n').Where(x => x.Trim().Length > 0).Take(n).Select(x => x.TrimEnd());
    }

    /// <summary>Print the source around the error line (with line numbers), saving a file open.</summary>
    private static IEnumerable<string> Around(string src, int line)
    {
        var all = src.Replace("\r", "").Split('\n');
        int from = Math.Max(1, line - 3), to = Math.Min(all.Length, line + 3);
        for (int i = from; i <= to; i++)
            yield return (i == line ? "  > " : "    ") + i.ToString().PadLeft(4) + "| " + all[i - 1];
    }
}
