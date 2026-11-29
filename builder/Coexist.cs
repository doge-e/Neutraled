using System.IO;
using System.Text;
using System.Text.Json;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>
/// Coexistence of multiple full-package data.win files: a chapter can select only one "full-package base" (<c>references.assets=inherit</c>),
/// and the data.win contents of the other full-package mods used to be silently ignored, so all the player saw was "only the localization works".
///
/// Here the remaining full-package mods are automatically replaced with equivalent **source-level diff layers** (products of <c>--layer-from-base</c>):
///   * a layer does not declare <c>references.assets</c>, so it does not take over the base slot;
///   * layers are stacked on top of the main base in the existing injection order, and script/asset/files overrides keep working as usual;
///   * when no expressible layer can be found, the full-package mod is kept and a loud warning is emitted (its content still cannot enter the output, so this does not fake success).
///
/// ★ Must be called before DeploySignature / the cache signature: a layer is an ordinary mod with Enabled=true,
///   so the mod-directory fingerprint in the signature covers the layer contents; otherwise --launch hits the stale cache from "no layers".
/// ★ Resolve returns a **cloned** list: when Mods.ScanMods hits the in-memory cache it returns shared ModEntry objects,
///   and clearing RefAssets in place would pollute later scans (especially noticeable when the GUI deploys several chapters in a row).
/// </summary>
public static class Coexist
{
    public sealed class Resolution
    {
        /// <summary>The resolved deploy list (the original list passed in when there are no extra full packages).</summary>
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

    /// <summary>Difference-layer detection: the id starts with layer., or the directory contains LAYER_REPORT.txt (an output of --extract-diff).</summary>
    public static bool IsLayer(ModEntry m) =>
        m.Id.StartsWith("layer.", StringComparison.OrdinalIgnoreCase) ||
        File.Exists(Path.Combine(m.Dir, "LAYER_REPORT.txt"));

    /// <summary>
    /// Resolve the extra full-package mods of this chapter: those that can be matched to a layer are converted into layers and added to the deploy list, the rest are kept and reported.
    /// <paramref name="mods"/> is not modified; see <see cref="Resolution.Mods"/> for the result.
    /// </summary>
    /// <param name="baseModId">Explicitly set by --base-mod (may be null, in which case base_mod from config.json is read).</param>
    /// <param name="baseModNone">--base-mod none / config base_mod=none: explicitly use no full-package base and skip entirely.</param>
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

        // Clone the whole list first: RefAssets/RefSource are modified below, and the shared objects from ScanMods must never be touched.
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
            // LAYER_REPORT is written into the layer directory, while for a full-package mod the report is the mod itself; prefer the report in the full-package directory.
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
                clone.Enabled = true;   // Layers are disabled by default; joining the deploy list requires enabling them, otherwise Cache.Signature ignores them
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

    /// <summary>Extra cache-signature entries: the directories of all layers in this chapter + the LAYER_REPORT fingerprints (changed layer content requires redeployment).</summary>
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

    /// <summary>Read the ref/data.win path of the full package a layer came from, out of the layer's LAYER_REPORT.txt.</summary>
    public static string LayerSource(string layerDir)
    {
        try
        {
            var report = Path.Combine(layerDir, "LAYER_REPORT.txt");
            if (!File.Exists(report)) return "";
            foreach (var raw in File.ReadLines(report, Encoding.UTF8).Take(12))
            {
                var line = raw.Trim();
                if (line.StartsWith("Source:", StringComparison.Ordinal) ||
                    line.StartsWith("source:", StringComparison.Ordinal))
                    return line.Substring("Source:".Length).Trim();
            }
        }
        catch { }
        return "";
    }

    /// <summary>A full-package directory may also contain a LAYER_REPORT (when --extract-diff writes back into the original mod directory); prefer its own copy.</summary>
    private static string LayerSourceOf(string dir) => LayerSource(dir);

    private static ModEntry Clone(ModEntry m)
    {
        try
        {
            var json = JsonSerializer.Serialize(m, Paths.Json);
            var copy = JsonSerializer.Deserialize<ModEntry>(json, Paths.Json)!;
            copy.Dir = m.Dir;      // Dir is not a config item and must be preserved as-is (it points to the chapter directory on disk)
            copy.Enabled = m.Enabled;
            return copy;
        }
        catch
        {
            // Extreme case (contains a non-serializable node): fall back to a shallow copy of the fields so the flow at least does not crash.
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
        // Paths in the report are usually "relative to the Neutraled root" or absolute paths from another machine;
        // resolve them as relative paths first, then do one conservative match on the trailing mods/... segment (only accept tails with 5+ matching segments).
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
