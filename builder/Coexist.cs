using System.IO;
using System.Text;
using System.Text.Json;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>
/// 多整包 data.win 共存：一个章节只能选一个「整包基底」（<c>references.assets=inherit</c>），
/// 其余整包 mod 的 data.win 内容过去会被静默忽略，玩家看到的就是「只有汉化能用」。
///
/// 这里把其余整包 mod 自动替换成等价的**源码级差异层**（<c>--layer-from-base</c> 的产物）：
///   * 层不声明 <c>references.assets</c>，所以不抢基底位；
///   * 层按现有注入顺序叠加到主基底上，脚本/资源/files 覆盖照常生效；
///   * 找不到可表达的层时保留整包 mod 并响亮警告（内容仍无法进入产物，避免假装成功）。
///
/// ★ 必须在 DeploySignature / 缓存签名之前调用：层是 Enabled=true 的普通 mod，
///   签名里的 mod 目录指纹会覆盖层内容；否则 --launch 会命中「没有层」的旧缓存。
/// ★ Resolve 返回**克隆**后的列表：Mods.ScanMods 命中内存缓存时返回的是共享 ModEntry 对象，
///   原地清 RefAssets 会污染后续扫描（GUI 连续部署多个章节时尤其明显）。
/// </summary>
public static class Coexist
{
    public sealed class Resolution
    {
        /// <summary>解析后的部署列表（无额外整包时就是传入的原列表）。</summary>
        public List<ModEntry> Mods { get; set; } = new();
        public List<ModEntry> Layers { get; } = new();
        public List<ModEntry> Converted { get; } = new();
        public List<ModEntry> Unresolved { get; } = new();
        public string? PrimaryId { get; set; }
        public bool Changed => Layers.Count > 0 || Converted.Count > 0 || Unresolved.Count > 0;
    }

    private static bool IsInherit(ModEntry m) =>
        string.Equals(m.RefAssets, "inherit", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(m.RefSource) &&
        File.Exists(Path.Combine(m.Dir, m.RefSource!));

    /// <summary>差异层判定：id 以 layer. 开头，或目录里有 LAYER_REPORT.txt（--extract-diff 的产物）。</summary>
    public static bool IsLayer(ModEntry m) =>
        m.Id.StartsWith("layer.", StringComparison.OrdinalIgnoreCase) ||
        File.Exists(Path.Combine(m.Dir, "LAYER_REPORT.txt"));

    /// <summary>
    /// 解析本章的额外整包 mod：能匹配到层的转成层并加入部署列表，其余保留并报告。
    /// <paramref name="mods"/> 不会被修改；结果见 <see cref="Resolution.Mods"/>。
    /// </summary>
    /// <param name="baseModId">--base-mod 显式指定（可为 null，此时读取 config.json 的 base_mod）。</param>
    /// <param name="baseModNone">--base-mod none / config base_mod=none：显式不用整包基底，直接跳过。</param>
    public static Resolution Resolve(string gameRoot, string chapter, List<ModEntry> mods,
        string? baseModId, bool baseModNone = false)
    {
        var res = new Resolution { Mods = mods };
        if (baseModNone) return res;

        var inheritAll = mods.Where(IsInherit)
            .OrderBy(m => m.Id, StringComparer.Ordinal)
            .ToList();
        if (inheritAll.Count <= 1) return res;

        string? effectiveBase = baseModId;
        if (string.IsNullOrEmpty(effectiveBase))
        {
            try
            {
                var bm = ConfigFile.GetString(gameRoot, "base_mod");
                if (!string.IsNullOrWhiteSpace(bm)) effectiveBase = bm;
            }
            catch { }
        }
        if (!string.IsNullOrEmpty(effectiveBase) &&
            string.Equals(effectiveBase!.Trim(), "none", StringComparison.OrdinalIgnoreCase))
            return res;

        ModEntry primary;
        if (!string.IsNullOrEmpty(effectiveBase))
        {
            primary = inheritAll.FirstOrDefault(m =>
                string.Equals(m.Id, effectiveBase, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(m.Name, effectiveBase, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileName(Path.GetDirectoryName(m.Dir) ?? ""), effectiveBase,
                    StringComparison.OrdinalIgnoreCase)) ?? inheritAll[0];
        }
        else primary = inheritAll[0];
        res.PrimaryId = primary.Id;

        var extra = inheritAll.Where(m => !ReferenceEquals(m, primary)).ToList();
        if (extra.Count == 0) return res;

        // 先克隆整张列表：下面要改 RefAssets/RefSource，绝不能碰 ScanMods 的共享对象。
        var effective = mods.Select(Clone).ToList();
        var primaryClone = effective.FirstOrDefault(m =>
            string.Equals(m.Dir, primary.Dir, StringComparison.OrdinalIgnoreCase)) ?? primary;
        var extraDirs = new HashSet<string>(
            extra.Select(m => Normalize(m.Dir)), StringComparer.OrdinalIgnoreCase);
        var extraClones = effective.Where(m =>
            extraDirs.Contains(Normalize(m.Dir)) && IsInherit(m)).ToList();

        var modsRoot = Path.Combine(Paths.NeutraledRoot(gameRoot), "mods");
        List<ModEntry> allLayers;
        try
        {
            allLayers = Mods.ScanMods(modsRoot, chapter, includeDisabled: true, allChapters: false)
                .Where(IsLayer)
                .ToList();
        }
        catch (Exception ex)
        {
            foreach (var m in extraClones) res.Unresolved.Add(m);
            Console.WriteLine(L("[共存] 扫描差异层失败（{0}），额外整包保持原状", ex.Message));
            res.Mods = effective;
            return res;
        }

        var present = new HashSet<string>(
            effective.Select(m => m.Id + "|" + Normalize(m.Dir)), StringComparer.OrdinalIgnoreCase);
        var addedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var whole in extraClones)
        {
            var expected = Path.GetFullPath(Path.Combine(whole.Dir, whole.RefSource!));
            var src = LayerSourceOf(whole.Dir);
            // LAYER_REPORT 写在层目录里，而整包的报告就是它自己；优先用整包目录里的报告。
            var matched = allLayers.Where(l => SourceMatches(LayerSource(l.Dir), expected, src)).ToList();
            if (matched.Count == 0)
            {
                res.Unresolved.Add(whole);
                Console.WriteLine(L("[共存] ✘ {0} 的 data.win 无法转成差异层：找不到 LAYER_REPORT 匹配的层", whole.Id));
                Console.WriteLine(L("        → 先运行 --extract-diff \"{0}\" 生成可叠加层，或 --base-mod {1} 指定它为基底",
                    Path.Combine(whole.Dir, whole.RefSource!), whole.Id));
                continue;
            }

            int added = 0;
            foreach (var layer in matched)
            {
                var key = layer.Id + "|" + Normalize(layer.Dir);
                if (!present.Add(key)) continue;
                var clone = Clone(layer);
                clone.Enabled = true;   // 层默认禁用；加入部署必须启用，否则 Cache.Signature 不计入
                effective.Add(clone);
                added++;
                if (addedDirs.Add(Normalize(layer.Dir))) res.Layers.Add(clone);
            }

            whole.RefAssets = null;
            whole.RefSource = null;
            res.Converted.Add(whole);
            Console.WriteLine(L("[共存] ✔ {0} 的 data.win 已转成 {1} 个差异层（其余整包不再抢基底位）", whole.Id, added));
        }

        if (res.Converted.Count > 0)
            Console.WriteLine(L("[共存] 主基底: {0}；本章生效层: {1} 个", primaryClone.Id, res.Layers.Count));
        if (res.Unresolved.Count > 0)
            Console.WriteLine(L("[共存] [警告] {0} 个整包 mod 的内容仍无法进入产物（见上）", res.Unresolved.Count));

        res.Mods = effective;
        return res;
    }

    /// <summary>缓存签名附加项：本章所有层的目录 + LAYER_REPORT 指纹（层内容变了就要重部署）。</summary>
    public static string SignatureExtra(string gameRoot, string chapter)
    {
        try
        {
            var modsRoot = Path.Combine(Paths.NeutraledRoot(gameRoot), "mods");
            var layers = Mods.ScanMods(modsRoot, chapter, includeDisabled: true, allChapters: false)
                .Where(IsLayer)
                .OrderBy(m => m.Id, StringComparer.Ordinal)
                .ToList();
            if (layers.Count == 0) return "";
            var sb = new StringBuilder("|coexist=");
            foreach (var l in layers)
            {
                var report = Path.Combine(l.Dir, "LAYER_REPORT.txt");
                var fi = new FileInfo(report);
                sb.Append(Normalize(l.Dir)).Append(':')
                  .Append(fi.Exists ? fi.Length : 0).Append('@')
                  .Append(fi.Exists ? fi.LastWriteTimeUtc.Ticks : 0).Append(';');
            }
            return sb.ToString();
        }
        catch { return ""; }
    }

    /// <summary>从层的 LAYER_REPORT.txt 读出它来源的整包 ref/data.win 路径。</summary>
    public static string LayerSource(string layerDir)
    {
        try
        {
            var report = Path.Combine(layerDir, "LAYER_REPORT.txt");
            if (!File.Exists(report)) return "";
            foreach (var raw in File.ReadLines(report, Encoding.UTF8).Take(12))
            {
                var line = raw.Trim();
                if (line.StartsWith("源:", StringComparison.Ordinal) ||
                    line.StartsWith("源：", StringComparison.Ordinal))
                    return line.Substring(2).Trim();
            }
        }
        catch { }
        return "";
    }

    /// <summary>整包目录里也可能有 LAYER_REPORT（--extract-diff 写回原 mod 目录时），优先用它自己那份。</summary>
    private static string LayerSourceOf(string dir) => LayerSource(dir);

    private static ModEntry Clone(ModEntry m)
    {
        try
        {
            var json = JsonSerializer.Serialize(m, Paths.Json);
            var copy = JsonSerializer.Deserialize<ModEntry>(json, Paths.Json)!;
            copy.Dir = m.Dir;      // Dir 不是配置项，必须原样保留（它指向磁盘上的章节目录）
            copy.Enabled = m.Enabled;
            return copy;
        }
        catch
        {
            // 极端情况（含不可序列化节点）退回浅拷贝字段，至少保证流程不崩。
            return new ModEntry
            {
                Id = m.Id, Name = m.Name, Author = m.Author, Version = m.Version,
                Enabled = m.Enabled, Chapter = m.Chapter, Main = m.Main, Dir = m.Dir,
                Patches = m.Patches, FindReplace = m.FindReplace, PatchSkip = m.PatchSkip,
                Objects = m.Objects, Rooms = m.Rooms, RoomPatches = m.RoomPatches,
                CodeOverrides = m.CodeOverrides,
                RefSource = m.RefSource, RefAssets = m.RefAssets, References = m.References,
                Adapt = m.Adapt, KristalExternal = m.KristalExternal,
                LoadAfter = m.LoadAfter, LoadBefore = m.LoadBefore,
                ChaptersRaw = m.ChaptersRaw, HooksRaw = m.HooksRaw, Api = m.Api,
                Dependencies = m.Dependencies
            };
        }
    }

    private static bool SourceMatches(string layerSource, string expectedFullPath, string? fallbackSource = null)
    {
        if (SourceMatchesOne(layerSource, expectedFullPath)) return true;
        return !string.IsNullOrWhiteSpace(fallbackSource) && SourceMatchesOne(fallbackSource!, expectedFullPath);
    }

    private static bool SourceMatchesOne(string layerSource, string expectedFullPath)
    {
        if (string.IsNullOrWhiteSpace(layerSource)) return false;
        var expected = Normalize(Path.GetFullPath(expectedFullPath));
        var src = layerSource.Trim().Trim('"');
        if (Path.IsPathRooted(src))
        {
            try
            {
                if (string.Equals(Normalize(Path.GetFullPath(src)), expected, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch { }
        }
        // 报告里的路径通常是「相对 Neutraled 根」或旧机器的绝对路径；
        // 先按相对路径解析，再用尾部 mods/... 片段做一次保守匹配（只认 5 段以上相同的尾巴）。
        foreach (var candidate in new[]
                 {
                     src,
                     Path.Combine("Neutraled", src),
                     Path.Combine(Path.GetDirectoryName(expected) ?? "", src),
                 })
        {
            try
            {
                var full = Normalize(Path.GetFullPath(candidate));
                if (string.Equals(full, expected, StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch { }
        }
        var a = Tail(expected, 5);
        var b = Tail(Normalize(src), 5);
        return a.Length > 0 && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static string Tail(string normalizedPath, int count)
    {
        var parts = normalizedPath.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < count) return "";
        return string.Join("\\", parts.Skip(parts.Length - count));
    }

    private static string Normalize(string path) =>
        path.Replace('/', '\\').TrimEnd('\\');
}
