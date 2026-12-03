using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Deployment cache system
///
/// Purpose: a deployment takes 30~60 s (a single chapter writes 128 MB to disk). Cache the deployment output of "a given mod configuration" so
/// the next identical configuration can be reused via hard links, skipping the deployment.
///
/// Hit condition (all must match): Neutraled version + game version + target chapters + enabled mod set (with each version)
///
/// Directory layout:
///   Neutraled/cache/
///     index.json          ← index (signature → metadata/size/last used/hit count)
///     &lt;first 16 chars of the signature&gt;/
///         manifest.json   ← metadata of this cache entry
///         data/&lt;target name&gt;/data.win
///         data/&lt;target name&gt;/products/...  (chapter/hook/API registries and other deployment output)
/// </summary>
public static class Cache
{
    /// <summary>--no-cache: reserved placeholder (the deployment cache mainly serves --launch).</summary>
    public static bool NoCache = false;

    public const long DefaultMaxBytes = 4L * 1024 * 1024 * 1024;   // 4 GB

    public sealed class Entry
    {
        public string Sig = "";
        public string Created = "";
        public string LastUsed = "";
        public long Size;
        public int Hits;
        public List<string> Targets = new();      // root / chapter4 / ...
        public Dictionary<string,string> Mods = new();
        public string GameVersion = "";
        public string NtlVersion = "";
    }

    /// <summary>Locates the Neutraled asset root (the directory that contains both api/ and fonts/).
    ///
    /// Why this is needed: ApiFingerprint/FontsFingerprint used to locate assets only via the dev layout
    /// Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "api"),
    /// which implicitly required the exe to live in &lt;Neutraled&gt;\gui\bin\Release\net9.0-windows\.
    /// The release/install layout is &lt;Neutraled&gt;\bin\ntl-gui.exe, and climbing 4 levels lands on
    /// &lt;gameRoot&gt;\..\api (which does not exist) ⇒ the fingerprints were always "noapi"/"nofonts"
    /// ⇒ after editing api/*.gml or a font pack the deployment signature did not change ⇒ --launch/--deploy hit the old cache and
    /// silently ran the old API scripts (measured: the release build's --cache-check printed "api fingerprint: noapi",
    /// while the dev build printed a normal 16-char hash for the same api/).
    ///
    /// Strategy: climb up to 8 levels from the exe's directory looking for a directory that "contains an api subdirectory and also has one of
    /// builder/fonts/lang next to it"; return null when none is found and the caller falls back to the old behavior,
    /// so unusual layouts (e.g. running a copy of the exe somewhere else) do not produce new exceptions.</summary>
    private static string? AssetRoot()
    {
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int depth = 0; dir != null && depth < 8; depth++, dir = dir.Parent)
            {
                if (!Directory.Exists(Path.Combine(dir.FullName, "api"))) continue;
                if (Directory.Exists(Path.Combine(dir.FullName, "builder")) ||
                    Directory.Exists(Path.Combine(dir.FullName, "fonts")) ||
                    Directory.Exists(Path.Combine(dir.FullName, "lang")))
                    return dir.FullName;
            }
        }
        catch { }
        return null;
    }

    /// <summary>Content fingerprint of the api/ directory (file name + size + modification time).</summary>
    public static string ApiFingerprint()
    {
        try
        {
            var root = AssetRoot();
            var apiDir = root != null
                ? Path.Combine(root, "api")
                : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "api"));
            if (!Directory.Exists(apiDir)) return "noapi";
            var files = Directory.GetFiles(apiDir, "*.gml", SearchOption.AllDirectories)
                                 .OrderBy(f => f, StringComparer.Ordinal).ToArray();
            var sb = new StringBuilder();
            foreach (var f in files)
            {
                var fi = new FileInfo(f);
                sb.Append(fi.Name).Append(':').Append(fi.Length).Append(':')
                  .Append(fi.LastWriteTimeUtc.Ticks).Append(';');
            }
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
            return Convert.ToHexString(hash)[..16].ToLowerInvariant();
        }
        catch { return "err"; }
    }

    /// <summary>Content fingerprint of the fonts/ directory (file name + size + modification time).
    /// Why it is required: the font packs (ntl_font_cjk.json and the sheet PNGs) are not covered by the api/ fingerprint,
    /// so after adding glyphs or fixing glyph offsets --deploy printed "content unchanged" and skipped outright,
    /// leaving the old fonts in game (field-tested: the zh-TW traditional glyph holes and the German umlaut baseline were both silently skipped).</summary>
    public static string FontsFingerprint()
    {
        try
        {
            var root = AssetRoot();
            var dir = root != null
                ? Path.Combine(root, "fonts")
                : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fonts"));
            if (!Directory.Exists(dir)) return "nofonts";
            // ★ Only count files that **affect rendering** (*.json and *.png): the license documents under fonts/ (OFL-NOTICE.txt,
            //   ofl/*.txt) are unrelated to rendering, and including them would make "editing the docs" trigger an unnecessary full rebuild
            //   (a medium found in an independent review: adding OFL-NOTICE.txt already forced root/chapter1/chapter2 to rebuild).
            var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
                                 .Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                                          || f.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                                 .OrderBy(f => f, StringComparer.Ordinal).ToArray();
            var sb = new StringBuilder();
            foreach (var f in files)
            {
                var fi = new FileInfo(f);
                sb.Append(fi.Name).Append(':').Append(fi.Length).Append(':')
                  .Append(fi.LastWriteTimeUtc.Ticks).Append(';');
            }
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
            return Convert.ToHexString(hash)[..16].ToLowerInvariant();
        }
        catch { return "err"; }
    }

    /// <summary>Game version fingerprint.
    /// ⚠️ Must use **the original data.win inside backup**: the top-level data.win is rewritten by deployment,
    ///    and using it would change the signature after every deployment, so the cache would never hit.</summary>
    public static string GameVersion(string gameRoot)
    {
        // ★ The Steam signal (buildid + depot manifest) also feeds into the version: after a game update the buildid changes ⇒ the signature changes ⇒
        //   the cache stops hitting automatically. Past pitfall: the signature only looked at backup's data.win, while a Steam update replaces only the active files and
        //   leaves our backup alone ⇒ the old signature kept hitting ⇒ the old output was hard-linked into place = silently rolling back the game version.
        var steam = "";
        try
        {
            var si = GameUpdate.ReadSteam(gameRoot);
            if (si.Found) steam = "steam-" + si.BuildId + "-" + si.DepotManifest + "_";
        }
        catch { }

        var candidates = new[]
        {
            Path.Combine(gameRoot, "backup", "data.win"),
            Path.Combine(gameRoot, "backup", "DELTARUNE", "data.win"),
        };
        foreach (var p in candidates)
        {
            try
            {
                if (!File.Exists(p)) continue;
                var fi = new FileInfo(p);
                return steam + $"{fi.Length}-{fi.LastWriteTimeUtc.Ticks}";
            }
            catch { }
        }
        // Fallback: use the game executable's version (also stable)
        try
        {
            var exe = Path.Combine(gameRoot, "DELTARUNE.exe");
            if (File.Exists(exe))
            {
                var fi = new FileInfo(exe);
                return steam + $"exe-{fi.Length}-{fi.LastWriteTimeUtc.Ticks}";
            }
        }
        catch { }
        return steam.Length > 0 ? steam + "unknown" : "unknown";
    }

    private static string CacheRoot(string gameRoot) => Path.Combine(Paths.NeutraledRoot(gameRoot), "cache");
    private static string IndexPath(string gameRoot) => Path.Combine(CacheRoot(gameRoot), "index.json");

    /// <summary>Computes the configuration signature.</summary>
    /// <summary>The builder's own fingerprint (assembly size + modification time): once the deployment/injection logic changes ⇒ a redeploy is mandatory.
    ///
    /// Why not just Environment.ProcessPath: the dev layout starts via dotnet ntl-gui.dll, and ProcessPath
    /// points at the dotnet host exe (fixed length/mtime) ⇒ after rebuilding the dll the signature stays the same ⇒ --launch/--deploy hit the old cache.
    /// Neither can it count only the entry assembly: the entry is ntl-gui.dll (tiny, rarely changes) while the real deployment/injection logic lives in
    /// ntl-builder.dll ⇒ counting only the entry means the signature still stays the same after editing builder sources and rebuilding ntl-builder.dll
    /// (measured: touching ntl-gui.dll or ntl-builder.dll left the state signature from --cache-check unchanged).
    /// So both the entry assembly and this assembly are included here; in a single-file publish both Locations are empty, so it falls back to
    /// ProcessPath (= the published exe itself, same behavior as before).</summary>
    private static string BuilderFingerprint()
    {
        try
        {
            var paths = new List<string>();
            try
            {
                var loc = System.Reflection.Assembly.GetEntryAssembly()?.Location;
                if (!string.IsNullOrEmpty(loc) && File.Exists(loc)) paths.Add(loc);
            }
            catch { }
            try
            {
                var core = typeof(Cache).Assembly.Location;
                if (!string.IsNullOrEmpty(core) && File.Exists(core) && !paths.Contains(core)) paths.Add(core);
            }
            catch { }
            if (paths.Count == 0)
            {
                var self = Environment.ProcessPath;
                if (string.IsNullOrEmpty(self) || !File.Exists(self)) return "nobuild";
                paths.Add(self);
            }
            var parts = new List<string>(paths.Count);
            foreach (var p in paths)
            {
                var fi = new FileInfo(p);
                parts.Add(fi.Length.ToString() + "@" + fi.LastWriteTimeUtc.Ticks.ToString());
            }
            return string.Join("|", parts);
        }
        catch { return "err"; }
    }

    public static string Signature(string gameVersion, string chapter, IEnumerable<ModEntry> mods, string extra = "", string linebox = "")
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SignatureRaw(gameVersion, chapter, mods, extra, linebox)))).ToLowerInvariant();

    /// <summary>Raw signature text (not hashed). Only for diagnostics with NTL_SIG_DEBUG=1:
    /// when "the signature changes every round and skipping never takes effect", diffing the raw text at check time against the text written back shows which input is moving.
    /// Do not compare it on the normal path (it is long: it contains the full file list of every mod directory).</summary>
    public static string SignatureRaw(string gameVersion, string chapter, IEnumerable<ModEntry> mods, string extra = "", string linebox = "")
    {
        var sb = new StringBuilder();
        sb.Append("ntl=").Append(Paths.ApiVersion()).Append('|');
        // Content fingerprint of the api/ directory: editing any GML script changes the signature, preventing hits on the old cache
        sb.Append("api=").Append(ApiFingerprint()).Append('|');
        // ★ fonts/ directory fingerprint: when only a font pack changes (adding traditional glyphs, fixing glyph offsets) api/ is unchanged,
        //   so this term must invalidate the cache; otherwise the deployment is skipped as "content unchanged" (field-tested).
        sb.Append("fonts=").Append(FontsFingerprint()).Append('|');
        sb.Append("game=").Append(gameVersion).Append('|');
        sb.Append("chapter=").Append(chapter).Append('|');
        // extra: an extra fingerprint supplied by the caller (e.g. an external chapter list) — when it changes a redeploy is mandatory,
        // otherwise the work is skipped as "content unchanged" (hit before: after registering external chapters, deploy simply skipped).
        if (!string.IsNullOrEmpty(extra)) sb.Append("extra=").Append(extra).Append('|');
        // ★ The deployment mode must be included: otherwise both modes share one cache key — with the switch turned off the old accelerated output is still reused,
        //   players think it is restored while input blocking is still broken (found by developer 1 in testing).
        sb.Append("fast=").Append(Injector.FastDeploy ? '1' : '0').Append('|');
        // ★ The line-box +N px must also go into the signature (config.json's font_linebox_extra / the NTL_FONTMERGE_LINEBOX_EXTRA environment variable,
        //   see FontMerge.LineboxSig for the values): when only N changes and no other input, without this term --deploy skips as "content unchanged"
        //   and the in-game line spacing never changes (fast / fonts / basemod all hit the same pit).
        sb.Append("linebox=").Append(linebox).Append('|');
        // ★ The **builder's own** fingerprint must also be included: once an injected patch (the FR find/replace in Injector.cs) changes,
        //   neither api/ nor fonts/ changes, so the cache hits the old output — new patches were added yet skipped outright as "content unchanged"
        //   (field-tested: after adding patches such as the settings menu 6th-row drawing / the 8th item unclamping, --deploy simply said the content was unchanged).
        sb.Append("build=").Append(BuilderFingerprint()).Append('|');
        // Mods are sorted by id so the order does not matter
        // ★ The **content fingerprint of a full-package base** must also be included (size+time of ref/data.win):
        //   full-package mods such as translations often keep the same version number when updated, so counting only Id@Version makes the cache hit the old output
        //   — field-tested: after swapping the translation fonts --launch still reused the old cache and the Chinese text stayed blank in the chapter.
        foreach (var m in mods.Where(m => m.Enabled).OrderBy(m => m.Id, StringComparer.Ordinal))
        {
            sb.Append(m.Id).Append('@').Append(m.Version);
            try
            {
                var rf = Path.Combine(m.Dir ?? "", "ref", "data.win");
                if (File.Exists(rf))
                {
                    var fi = new FileInfo(rf);
                    sb.Append('#').Append(fi.Length).Append('@').Append(fi.LastWriteTimeUtc.Ticks);
                }
            }
            catch { }
            // ★ The file list of the mod directory **itself** must go into the signature too: previously only id@version + ref/data.win were counted,
            //   so editing gml/*.gml without bumping the version made --deploy skip silently as "content unchanged",
            //   and the game kept running the old scripts (field-tested — task-5).
            AppendModDirFingerprint(sb, m);
            sb.Append(';');
        }
        // A base specified explicitly/in config must go into the signature too (switching bases must invalidate the cache)
        sb.Append("basemod=").Append(Program.BaseModId ?? "").Append('|');
        return sb.ToString();
    }

    /// <summary>File-count limit for one mod directory's fingerprint: above it the degraded branch is used (see AppendModDirFingerprint).
    /// On this machine the largest enabled mod directory measured 337 files, normally far below this value.</summary>
    private const int MaxFingerprintFilesPerMod = 5000;

    /// <summary>Files up to this size contribute a content hash to the signature (task 40).
    /// Rationale: size+timestamp alone misses an edit that keeps the length AND the timestamp — a sync tool
    /// that restores mtimes (robocopy /COPY:DAT, git checkout -q, archive extraction) produces exactly that,
    /// and the deploy then says "content unchanged" while the old scripts keep running. Scripts are small,
    /// so hashing them costs almost nothing; a multi-megabyte data.win is still covered by size+timestamp.</summary>
    private const long ContentHashLimit = 256 * 1024;

    /// <summary>Appends the file list of the mod **directory itself** to the signature (relative path + size + modification time).
    ///
    /// Why it is required: the signature previously had only id@version + ref/data.win, so editing gml/*.gml without bumping the version made
    /// --deploy print "content unchanged" and skip outright → the change never took effect (field-tested).
    /// Why "size + modification time" instead of content hashing: a full-package mod's data/data.win is 13 MB,
    /// and byte-by-byte hashing on every signature computation is too slow; size+timestamp is sensitive enough for changes like "editing a script" and stays stable.
    /// Why .backup* / *.bak* / .tmp / bin / obj are excluded: deployment writes backup files itself, and
    /// without the exclusion the signature would change every round and idempotent skipping would break permanently.
    /// Degraded mode (file count &gt; MaxFingerprintFilesPerMod): only "relative path+size" are written per entry,
    /// plus the sum of timestamps — it still covers additions/deletions/size changes/mtime changes, just without per-entry times, so the signature string cannot grow to the MB range.</summary>
    private static void AppendModDirFingerprint(StringBuilder sb, ModEntry m)
    {
        var dir = m.Dir;
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) { sb.Append("#nodir"); return; }
        try
        {
            var list = new List<(string rel, long len, long ticks, string hash)>();
            long tickSum = 0;
            CollectModFiles(dir, "", 0, list, ref tickSum);
            // Sorting is mandatory: directory enumeration order is decided by the file system, and without sorting identical content would produce different signatures
            list.Sort(static (a, b) => string.CompareOrdinal(a.rel, b.rel));
            if (list.Count <= MaxFingerprintFilesPerMod)
            {
                sb.Append('#').Append(list.Count);
                foreach (var e in list)
                    sb.Append('#').Append(e.rel).Append(':').Append(e.len).Append('@').Append(e.ticks).Append(e.hash);
            }
            else
            {
                sb.Append("#big=").Append(list.Count).Append('@').Append(tickSum);
                foreach (var e in list)
                    sb.Append('#').Append(e.rel).Append(':').Append(e.len);
            }
        }
        catch (Exception ex)
        {
            // When unreadable, record a **stable** error marker: it must never carry a timestamp, otherwise every round's signature differs and idempotent skipping breaks permanently
            sb.Append("#direrr=").Append(ex.GetType().Name);
        }
    }

    /// <summary>Recursively collects the files in a mod directory (per-directory tolerance: an unreadable subdirectory is skipped,
    /// so the whole fingerprint does not degrade to a constant; a depth limit guards against junction cycles).</summary>
    private static void CollectModFiles(string dir, string relBase, int depth,
        List<(string rel, long len, long ticks, string hash)> list, ref long tickSum)
    {
        if (depth > 24) return;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                var name = Path.GetFileName(f);
                var rel = relBase.Length == 0 ? name : relBase + "/" + name;
                if (IsBuildArtifact(rel)) continue;
                var fi = new FileInfo(f);
                long length = fi.Length;
                list.Add((rel, length, fi.LastWriteTimeUtc.Ticks, length <= ContentHashLimit ? ContentHash(f) : ""));
                tickSum += fi.LastWriteTimeUtc.Ticks;
            }
        }
        catch { }
        try
        {
            foreach (var d in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(d);
                var rel = relBase.Length == 0 ? name : relBase + "/" + name;
                if (IsBuildArtifact(rel)) continue;
                CollectModFiles(d, rel, depth + 1, list, ref tickSum);
            }
        }
        catch { }
    }

    /// <summary>Short content fingerprint (":h" + 16 hex chars) for a file small enough to hash cheaply.
    /// A read failure yields a **stable** marker: an exception type name would be stable too, but it also hides
    /// the fact that this file is not covered, so the marker keeps the signature comparable across runs.</summary>
    private static string ContentHash(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var hex = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
            return ":h" + hex[..16];
        }
        catch (Exception ex) { return ":h-" + ex.GetType().Name; }
    }

    /// <summary>Build/backup by-products: not part of the signature.</summary>
    private static bool IsBuildArtifact(string relPath)
    {
        foreach (var seg in relPath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (seg.Length == 0 || seg == "." || seg == "..") continue;
            if (seg.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                seg.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                seg.Equals(".tmp", StringComparison.OrdinalIgnoreCase)) return true;
            if (seg.StartsWith(".backup", StringComparison.OrdinalIgnoreCase)) return true;
            if (seg.Contains(".bak", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public static string SigShort(string sig) => sig.Length >= 16 ? sig[..16] : sig;

    /// <summary>Reads the index (returns an empty table when it does not exist).</summary>
    public static Dictionary<string, Entry> LoadIndex(string gameRoot)
    {
        var dict = new Dictionary<string, Entry>();
        var p = IndexPath(gameRoot);
        if (!File.Exists(p)) return dict;
        try
        {
            var j = JsonNode.Parse(File.ReadAllText(p)) as JsonObject;
            if (j?["entries"] is not JsonArray arr) return dict;
            foreach (var n in arr)
            {
                if (n is not JsonObject o) continue;
                var e = new Entry
                {
                    Sig = o["sig"]?.ToString() ?? "",
                    Created = o["created"]?.ToString() ?? "",
                    LastUsed = o["lastUsed"]?.ToString() ?? "",
                    Size = o["size"]?.GetValue<long>() ?? 0,
                    Hits = o["hits"]?.GetValue<int>() ?? 0,
                    GameVersion = o["gameVersion"]?.ToString() ?? "",
                    NtlVersion = o["ntlVersion"]?.ToString() ?? ""
                };
                if (o["targets"] is JsonArray ta)
                    foreach (var t in ta) if (t != null) e.Targets.Add(t.ToString());
                if (o["mods"] is JsonObject mo)
                    foreach (var kv in mo) e.Mods[kv.Key] = kv.Value?.ToString() ?? "";
                if (!string.IsNullOrEmpty(e.Sig)) dict[e.Sig] = e;
            }
        }
        catch (Exception ex) { Paths.Log(L("  [警告] 缓存索引读取失败: {0}", ex.Message)); }
        return dict;
    }

    public static void SaveIndex(string gameRoot, Dictionary<string, Entry> index)
    {
        Directory.CreateDirectory(CacheRoot(gameRoot));
        var arr = new JsonArray();
        foreach (var e in index.Values.OrderByDescending(x => x.LastUsed))
        {
            var mo = new JsonObject();
            foreach (var kv in e.Mods) mo[kv.Key] = kv.Value;
            arr.Add(new JsonObject
            {
                ["sig"] = e.Sig,
                ["created"] = e.Created,
                ["lastUsed"] = e.LastUsed,
                ["size"] = e.Size,
                ["hits"] = e.Hits,
                ["targets"] = new JsonArray(e.Targets.Select(t => (JsonNode)t!).ToArray()),
                ["mods"] = mo,
                ["gameVersion"] = e.GameVersion,
                ["ntlVersion"] = e.NtlVersion
            });
        }
        var root = new JsonObject { ["version"] = 1, ["maxBytes"] = MaxBytes(gameRoot), ["entries"] = arr };
        Paths.SafeWrite(IndexPath(gameRoot), root.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));
    }

    /// <summary>Cache limit set by the player (config.json's cache_max_mb, default 4096).</summary>
    public static long MaxBytes(string gameRoot)
    {
        try
        {
            // ★ Go through ConfigFile (the single entry point, which also self-heals duplicate keys); a bare JsonNode.Parse throws its duplicate-key exception
            //   only when the index is accessed, see the comment on ConfigFile.Load.
            var mb = ConfigFile.GetInt(gameRoot, "cache_max_mb");
            if (mb.HasValue && mb.Value > 0) return (long)mb.Value * 1024 * 1024;
        }
        catch { }
        return DefaultMaxBytes;
    }

    /// <summary>Looks up the cache: returns the entry on a hit, null otherwise.</summary>
    public static Entry? Lookup(string gameRoot, string sig)
    {
        var idx = LoadIndex(gameRoot);
        if (!idx.TryGetValue(sig, out var e)) return null;
        // The directory must really exist
        var dir = Path.Combine(CacheRoot(gameRoot), SigShort(sig));
        if (!Directory.Exists(dir)) return null;
        // Every target must have a data.win, and the **active** data.win must really be our output, with a length matching the cached copy.
        // The old implementation that only checked "exists" would still hard-link the old output after a game update / restoring the original build (a silent
        // rollback plus literally "starting the game without having deployed"), field-tested; here existence is upgraded to a content check (see the Cache.GameVersion comment).
        foreach (var t in e.Targets)
        {
            var cached = Path.Combine(dir, "data", t, "data.win");
            if (!File.Exists(cached)) return null;
            var live = Paths.ChapterDataWin(gameRoot, t);
            if (!File.Exists(live)) return null;
            if (!GameUpdate.HasProductMarkers(live)) return null;
            try { if (new FileInfo(live).Length != new FileInfo(cached).Length) return null; } catch { return null; }
        }
        return e;
    }

    /// <summary>Stores the current deployment output in the cache.</summary>
    public static Entry Store(string gameRoot, string sig, string gameVersion,
                              string chapter, IEnumerable<ModEntry> mods, IEnumerable<string> targets)
    {
        var idx = LoadIndex(gameRoot);
        var dir = Path.Combine(CacheRoot(gameRoot), SigShort(sig));
        var dataDir = Path.Combine(dir, "data");
        Directory.CreateDirectory(dataDir);

        var entry = idx.TryGetValue(sig, out var old) ? old : new Entry { Sig = sig, Created = DateTime.Now.ToString("s") };
        entry.GameVersion = gameVersion;
        entry.NtlVersion = Paths.ApiVersion();
        entry.LastUsed = DateTime.Now.ToString("s");
        entry.Targets = targets.Distinct().ToList();
        entry.Mods = new Dictionary<string, string>();
        foreach (var m in mods.Where(m => m.Enabled))
            entry.Mods[m.Id] = m.Version;   // for multiple chapter entries with the same id the later one wins (avoids a duplicate-key exception)

        long total = 0;
        foreach (var t in entry.Targets)
        {
            var dst = Path.Combine(dataDir, t);
            Directory.CreateDirectory(dst);
            // Target file (top-level data.win or <chapter dir>/data.win)
            var win = t == "root" ? Paths.RootDataWin(gameRoot) : Paths.ChapterDataWin(gameRoot, t);
            if (File.Exists(win))
            {
                var target = Path.Combine(dst, "data.win");
                File.Copy(win, target, true);
                total += new FileInfo(target).Length;
            }
            // Output generated by deployment (registries etc.)
            foreach (var prod in new[] { "chapters.json", "hook-registry.json", "api-registry.json", "ns-registry.json" })
            {
                var src = Path.Combine(Paths.NeutraledRoot(gameRoot), prod);
                if (File.Exists(src))
                {
                    var pd = Path.Combine(dst, "products");
                    Directory.CreateDirectory(pd);
                    File.Copy(src, Path.Combine(pd, prod), true);
                    total += new FileInfo(Path.Combine(pd, prod)).Length;
                }
            }
        }
        entry.Size = total;
        idx[sig] = entry;
        File.WriteAllText(Path.Combine(dir, "manifest.json"),
            JsonSerializer.Serialize(entry, new JsonSerializerOptions(Paths.Json) { WriteIndented = true }));
        SaveIndex(gameRoot, idx);
        EnforceLimit(gameRoot, idx);
        Paths.Log(L("  缓存已保存: {0} ({1} MB, 目标 {2} 个)", SigShort(sig), total / 1024 / 1024, entry.Targets.Count));
        return entry;
    }

    /// <summary>Applies the cached output to the chapter directories (hard links: 0 seconds, 0 extra space).</summary>
    public static int Apply(string gameRoot, Entry entry)
    {
        var dir = Path.Combine(CacheRoot(gameRoot), SigShort(entry.Sig));
        int n = 0;
        foreach (var t in entry.Targets)
        {
            var src = Path.Combine(dir, "data", t, "data.win");
            if (!File.Exists(src)) continue;
            var dst = t == "root" ? Paths.RootDataWin(gameRoot) : Paths.ChapterDataWin(gameRoot, t);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            // C2: applying the cache is an implicit write to live (when --launch hits the cache) — archive live modified externally before overwriting (invariant I5)
            if (File.Exists(dst)) LiveEdits.ArchiveIfEdited(gameRoot, t, dst, "cache-apply");
            if (File.Exists(dst)) { try { File.SetAttributes(dst, FileAttributes.Normal); File.Delete(dst); } catch { } }
            try
            {
                if (Platform.TryHardLink(dst, src)) { n++; continue; }   // cross-platform: Windows CreateHardLinkW / Unix link()
            }
            catch { }
            // Hard link failed (cross-volume etc.) → fall back to copying
            File.Copy(src, dst, true);
            n++;
        }
        // Apply the deployment output
        foreach (var t in entry.Targets)
        {
            var pd = Path.Combine(dir, "data", t, "products");
            if (!Directory.Exists(pd)) continue;
            foreach (var f in Directory.GetFiles(pd))
                File.Copy(f, Path.Combine(Paths.NeutraledRoot(gameRoot), Path.GetFileName(f)), true);
        }
        // Update the hit statistics
        var idx = LoadIndex(gameRoot);
        if (idx.TryGetValue(entry.Sig, out var e))
        {
            e.Hits++;
            e.LastUsed = DateTime.Now.ToString("s");
            SaveIndex(gameRoot, idx);
        }
        return n;
    }

    /// <summary>LRU eviction: deletes the least recently used cache entries when the limit is exceeded.</summary>
    public static int EnforceLimit(string gameRoot, Dictionary<string, Entry>? idx = null)
    {
        idx ??= LoadIndex(gameRoot);
        var max = MaxBytes(gameRoot);
        long total = idx.Values.Sum(e => e.Size);
        if (total <= max) return 0;

        int removed = 0;
        foreach (var e in idx.Values.OrderBy(x => x.LastUsed).ToList())
        {
            if (total <= max) break;
            var dir = Path.Combine(CacheRoot(gameRoot), SigShort(e.Sig));
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            total -= e.Size;
            idx.Remove(e.Sig);
            removed++;
            Paths.Log(L("  缓存淘汰: {0} (释放 {1} MB)", SigShort(e.Sig), e.Size / 1024 / 1024));
        }
        SaveIndex(gameRoot, idx);
        return removed;
    }

}
