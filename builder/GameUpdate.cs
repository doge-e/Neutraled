using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Game update detection and "version adoption" (--update-check / --adopt-current).
///
/// Why this is needed: the injection chain itself has no notion of the game version. The base is always **the vanilla copy backed up at first install**,
/// so after a Steam update it still injects and still runs, but the product is a hybrid of "new game files + old-version body content"
/// (a silent rollback of the game version), and neither self-checks nor the cache can detect it. This code turns "has the game been updated?" into a decidable,
/// reportable, and manually adoptable fact.
///
/// Criteria (ordered by reliability; all are local, dependency-free checks, no UTMT decoding needed):
///  1) **Is the live data.win our product?** The product always contains the three plaintext markers
///     obj_ntl_core / scr_ntl_init / ntl_product_scope (data.win's string table is plaintext, so a byte scan suffices).
///  2) The live file is vanilla and **byte-for-byte different** from the vanilla copy in backup => Steam replaced the game body (or it was replaced manually).
///  3) The Steam appmanifest's buildid / InstalledDepots manifest, and DELTARUNE.exe's size + timestamp.
///  4) The previous baseline in Neutraled/deploy-state.json (chapter set, per-slot vanilla/product fingerprints, full-package base mod fingerprint).
///
/// Discipline: **detection only reports, and never modifies the game body automatically**. When --deploy/--deploy-all/--launch hit "needs confirmation",
/// they stop and print the handling steps; the new vanilla is adopted only when the user explicitly passes --yes (or first runs --adopt-current --yes manually).
/// Old backups are always **moved** to Neutraled/backup/history/&lt;buildid&gt;/ and never deleted.</summary>
public static class GameUpdate
{
    public const string StateFileName = "deploy-state.json";
    public const string HistoryDirName = "history";

    /// <summary>Product markers: present only in data.win after Neutraled injection.
    /// These three were chosen because they are the least likely to collide with another mod's names: the injector-created root object, the bootstrap script, and the content-level self-check script.</summary>
    static readonly string[] Markers = { "obj_ntl_core", "scr_ntl_init", "ntl_product_scope" };

    // ==================== Data types ====================

    /// <summary>Steam-side metadata (the appmanifest_*.acf whose installdir matches this game's directory name).</summary>
    public sealed class SteamInfo
    {
        public bool Found;
        public string AcfPath = "";
        public string AppId = "";
        public string Name = "";
        public string InstallDir = "";
        public string BuildId = "";
        public string DepotManifest = "";
        public long LastUpdated;
        public long SizeOnDisk;
    }

    /// <summary>One slot record in deploy-state.json.</summary>
    public sealed class StateSlot
    {
        [JsonPropertyName("slot")] public string Slot { get; set; } = "";
        [JsonPropertyName("rel")] public string Rel { get; set; } = "";
        [JsonPropertyName("vanillaFp")] public string VanillaFp { get; set; } = "";
        [JsonPropertyName("productFp")] public string ProductFp { get; set; } = "";
        [JsonPropertyName("seenAt")] public string SeenAt { get; set; } = "";
    }

    /// <summary>Neutraled/deploy-state.json: the factual record of the last "confirmed game version".
    /// The first run only establishes a baseline and reports nothing false; this file is also the sole source of "have the new chapters been confirmed by the user".</summary>
    public sealed class DeployState
    {
        [JsonPropertyName("version")] public int Version { get; set; } = 1;
        [JsonPropertyName("apiVersion")] public string ApiVersion { get; set; } = "";
        [JsonPropertyName("steamAppId")] public string SteamAppId { get; set; } = "";
        [JsonPropertyName("steamBuildId")] public string SteamBuildId { get; set; } = "";
        [JsonPropertyName("steamDepotManifest")] public string SteamDepotManifest { get; set; } = "";
        [JsonPropertyName("steamLastUpdated")] public long SteamLastUpdated { get; set; }
        [JsonPropertyName("exeFp")] public string ExeFp { get; set; } = "";
        [JsonPropertyName("confirmedChapters")] public List<string> ConfirmedChapters { get; set; } = new();
        [JsonPropertyName("slots")] public List<StateSlot> Slots { get; set; } = new();
        [JsonPropertyName("baseModId")] public string BaseModId { get; set; } = "";
        [JsonPropertyName("baseModFp")] public string BaseModFp { get; set; } = "";
        [JsonPropertyName("baseModGameFp")] public string BaseModGameFp { get; set; } = "";
        [JsonPropertyName("history")] public List<string> History { get; set; } = new();
        [JsonPropertyName("updatedAt")] public string UpdatedAt { get; set; } = "";
    }

    public enum SlotKind { Missing, Vanilla, Product }

    public sealed class SlotReport
    {
        public string Slot = "";
        public string Rel = "";
        public string LivePath = "";
        public bool LiveExists;
        public SlotKind Kind = SlotKind.Missing;
        public string LiveFp = "missing";
        public string BackupPath = "";
        public bool BackupExists;
        public string BackupFp = "missing";
        public bool Recorded;
        public string RecordedVanillaFp = "";
        public string RecordedProductFp = "";
        public bool Confirmed = true;
        /// <summary>Live is vanilla and differs from the backup => Steam replaced the game body.</summary>
        public bool VanillaChanged;
        /// <summary>Live is vanilla and there is no backup => a baseline must be established (first install / backup deleted).</summary>
        public bool NeedsBaseline;
        /// <summary>Live is a product and differs from the recorded product fingerprint => reinstalled/rewritten (cache hits must be invalidated accordingly).</summary>
        public bool ProductStale;

        public string Describe()
        {
            if (Kind == SlotKind.Missing) return BackupExists ? L("产物丢失（有原版备份）") : L("缺失");
            if (Kind == SlotKind.Product) return ProductStale ? L("产物（已被改写）") : L("产物（已部署）");
            if (NeedsBaseline) return L("原版（无备份）");
            return VanillaChanged ? L("★ 原版已变（疑似游戏更新）") : L("原版（与备份一致）");
        }
    }

    public sealed class UpdateReport
    {
        public string GameRoot = "";
        public DeployState State = new();
        public bool HasBaseline;
        public SteamInfo Steam = new();
        public string ExeFp = "";
        public List<string> Discovered = new();
        public List<string> Confirmed = new();
        public List<string> NewChapters = new();
        public List<string> MissingChapters = new();
        public List<SlotReport> Slots = new();
        public bool VanillaChanged;
        public bool ProductsMissing;
        public bool SteamChanged;
        public bool ExeChanged;
        /// <summary>Current vanilla (root) fingerprint: take the live file if it is vanilla, otherwise the backup (the product was deployed from it).</summary>
        public string CurrentVanillaFp = "";
        public string BaseModId = "";
        public string BaseModFile = "";
        public string BaseModFp = "";
        public bool BaseModMissing;
        public bool BaseModChanged;
        public bool BaseModDrift;
        /// <summary>first (no baseline) / update / chapters / ok</summary>
        public string Verdict = "ok";
        /// <summary>Some slot needs "adopt the current vanilla as the new baseline".</summary>
        public bool NeedsAdopt => Slots.Any(s => s.VanillaChanged || s.NeedsBaseline);
    }

    // ==================== Basic utilities ====================

    public static string StatePath(string gameRoot) => Path.Combine(Paths.NeutraledRoot(gameRoot), StateFileName);

    public static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    static JsonSerializerOptions Opts() => new(Paths.Json) { WriteIndented = true };

    static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    static string Stamp(long unix)
    {
        if (unix <= 0) return "?";
        try { return DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime().ToString("yyyy-MM-dd HH:mm"); }
        catch { return "?"; }
    }

    static string Short(string p)
    {
        try
        {
            var ntl = Path.GetFullPath(p);
            var root = Path.GetPathRoot(ntl) ?? "";
            return ntl.Length <= 64 ? ntl : "…" + ntl.Substring(Math.Max(0, ntl.Length - 60));
        }
        catch { return p; }
    }

    /// <summary>File fingerprint: first 16 bytes of sha256 + length (same scheme as the product fingerprint in the deploy signature).</summary>
    public static string FileFp(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return "missing";
            using var fs = File.OpenRead(path);
            var h = SHA256.HashData(fs);
            return Convert.ToHexString(h)[..16].ToLowerInvariant() + ":" + fi.Length;
        }
        catch { return "?"; }
    }

    /// <summary>Scan the plaintext markers to decide "is this data.win a Neutraled product". Chunked streaming read; about 50 ms for 126 MB.</summary>
    public static bool HasProductMarkers(string path)
    {
        try
        {
            const int Chunk = 4 << 20;
            var needles = new byte[Markers.Length][];
            for (int i = 0; i < Markers.Length; i++) needles[i] = Encoding.UTF8.GetBytes(Markers[i]);
            var buf = new byte[Chunk + 64];
            int carry = 0;
            using var fs = File.OpenRead(path);
            while (true)
            {
                int read = fs.Read(buf, carry, Chunk);
                int total = carry + read;
                if (total > 0)
                {
                    var span = new ReadOnlySpan<byte>(buf, 0, total);
                    foreach (var n in needles) if (span.IndexOf(n) >= 0) return true;
                }
                if (read <= 0) break;
                carry = Math.Min(64, total);
                Array.Copy(buf, total - carry, buf, 0, carry);
                if (read < Chunk) break;
            }
        }
        catch { return false; }
        return false;
    }

    public static string RelDataWin(string gameRoot, string slot)
        => Path.GetRelativePath(gameRoot, Paths.ChapterDataWin(gameRoot, slot)).Replace('\\', '/');

    static string ExeFp(string gameRoot)
    {
        try
        {
            var exe = Path.Combine(gameRoot, "DELTARUNE.exe");
            if (!File.Exists(exe)) return "noexe";
            // ★ Read only the file content, not the timestamp: Steam verification/copying changes mtime while the content stays the same,
            //   and the old implementation falsely reported a "game update" because of it, blocking ordinary launches before deploy (measured on a new machine, 2026-11-08).
            return FileFp(exe);
        }
        catch { return "?"; }
    }

    /// <summary>Compare the recorded exe fingerprint. Compatible with the old format "length@mtimeTicks" (length only, because content was not stored then);
    /// the new format is FileFp (first 16 hex chars of sha256:length).</summary>
    static bool ExeFpMatches(string recorded, string gameRoot, string current)
    {
        if (string.Equals(recorded, current, StringComparison.Ordinal)) return true;
        if (recorded.Length == 0 || recorded.IndexOf('@') < 0) return false;
        var parts = recorded.Split('@');
        if (parts.Length != 2 || !long.TryParse(parts[0], out var len)) return false;
        try
        {
            var fi = new FileInfo(Path.Combine(gameRoot, "DELTARUNE.exe"));
            if (!fi.Exists) return false;
            // The old format cannot distinguish "same length, different content", so compare length only: this avoids falsely blocking the first deploy after upgrading to this version.
            return fi.Length == len;
        }
        catch { return false; }
    }

    // ==================== Chapter directory discovery ====================

    /// <summary>Probe the chapter directories under the game root (chapter&lt;n&gt;_&lt;platform suffix&gt; containing data.win) and return slot names in ascending chapter order.</summary>
    /// <summary>Probe the chapter directories under the game root, **including ones whose data.win is missing**.
    /// DiscoverChapters used to hide a chapter whose data.win was deleted, so --deploy-state all (and anything else driven by
    /// it) could not report that chapter as missing at all (task 30). Deploy target selection still uses the strict list.</summary>
    public static List<(string Slot, bool HasDataWin)> DiscoverChapterDirs(string gameRoot)
    {
        var found = new List<(int N, string Slot, bool HasDataWin)>();
        try
        {
            foreach (var dir in Directory.GetDirectories(gameRoot))
            {
                var name = Path.GetFileName(dir);
                var m = Regex.Match(name, @"^chapter(\d+)_(windows|linux|unix|macos)$", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                if (!int.TryParse(m.Groups[1].Value, out var n)) continue;
                var slot = "chapter" + n;
                bool hasWin = File.Exists(Path.Combine(dir, "data.win"));
                int at = found.FindIndex(x => x.Slot == slot);
                // Two platform directories can map to the same slot (chapter1_windows + chapter1_macos): any data.win counts.
                if (at < 0) found.Add((n, slot, hasWin));
                else if (hasWin && !found[at].HasDataWin) found[at] = (found[at].N, slot, true);
            }
        }
        catch { }
        return found.OrderBy(x => x.N).Select(x => (x.Slot, x.HasDataWin)).ToList();
    }

    /// <summary>Probe the chapter directories (chapter&lt;n&gt;_&lt;platform suffix&gt; containing data.win) and return slot names in ascending chapter order.</summary>
    public static List<string> DiscoverChapters(string gameRoot)
        => DiscoverChapterDirs(gameRoot).Where(x => x.HasDataWin).Select(x => x.Slot).ToList();

    /// <summary>Highest chapter number found by probing (needed for parallel deploy sharding; once a new chapter appears beyond the official 5, hard-coding 7 no longer works).</summary>
    public static int DiscoveredSlotCount(string gameRoot)
    {
        int max = 0;
        foreach (var s in DiscoverChapters(gameRoot))
            if (s.StartsWith("chapter", StringComparison.Ordinal) && int.TryParse(s[7..], out var n) && n > max) max = n;
        return max;
    }

    // ==================== Steam metadata ====================

    static string AcfVal(string txt, string key)
    {
        // Steam appmanifest key casing is not uniform (measured: lastupdated is all lowercase, the others are PascalCase)
        var m = Regex.Match(txt, "\"" + Regex.Escape(key) + "\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : "";
    }

    /// <summary>The depot:manifest list in the InstalledDepots block (with multiple depots, sorted by depot number and joined).</summary>
    static string DepotManifests(string txt)
    {
        var list = new List<string>();
        foreach (Match m in Regex.Matches(txt, "\"(?<depot>\\d+)\"\\s*\\{\\s*\"manifest\"\\s*\"(?<man>\\d+)\""))
            list.Add(m.Groups["depot"].Value + ":" + m.Groups["man"].Value);
        if (list.Count == 0)
        {
            var one = AcfVal(txt, "manifest");
            if (one.Length > 0) list.Add(one);
        }
        list.Sort(StringComparer.Ordinal);
        return string.Join("+", list);
    }

    /// <summary>Read the Steam appmanifest: scan every acf in the library's steamapps directory and take the one whose installdir == the game directory name.
    /// Do not hard-code the appid (1671210): a new chapter/new DLC may use **another appid**, and only matching by installdir can discover it.</summary>
    public static SteamInfo ReadSteam(string gameRoot)
    {
        var info = new SteamInfo();
        try
        {
            var dir = new DirectoryInfo(Path.GetFullPath(gameRoot).TrimEnd('\\', '/'));
            if (!dir.Exists) return info;
            var want = dir.Name;
            var cands = new List<string>();
            // Typical layout: <library>/steamapps/common/<installdir> => steamapps is two levels up
            var common = dir.Parent;
            var steamapps = common?.Parent;
            if (steamapps != null && steamapps.Exists) cands.Add(steamapps.FullName);
            // Fallback: walk up to 5 levels looking for a directory containing appmanifest_*.acf (atypical/custom layouts)
            var up = dir;
            for (int i = 0; i < 5 && up?.Parent != null; i++)
            {
                up = up.Parent;
                var acfs = Directory.Exists(up.FullName) ? Directory.GetFiles(up.FullName, "appmanifest_*.acf") : Array.Empty<string>();
                if (acfs.Length > 0 && !cands.Contains(up.FullName)) { cands.Add(up.FullName); break; }
            }
            foreach (var sa in cands)
            {
                foreach (var acf in Directory.GetFiles(sa, "appmanifest_*.acf"))
                {
                    string txt;
                    try { txt = File.ReadAllText(acf); } catch { continue; }
                    var inst = AcfVal(txt, "installdir");
                    if (!string.Equals(inst, want, StringComparison.OrdinalIgnoreCase)) continue;
                    info.Found = true;
                    info.AcfPath = acf;
                    info.AppId = AcfVal(txt, "appid");
                    info.Name = AcfVal(txt, "name");
                    info.InstallDir = inst;
                    info.BuildId = AcfVal(txt, "buildid");
                    info.DepotManifest = DepotManifests(txt);
                    long.TryParse(AcfVal(txt, "LastUpdated"), out info.LastUpdated);
                    long.TryParse(AcfVal(txt, "SizeOnDisk"), out info.SizeOnDisk);
                    return info;
                }
            }
        }
        catch { }
        return info;
    }

    // ==================== State I/O ====================

    static DeployState? _cache;
    static string _cacheKey = "";

    public static DeployState Load(string gameRoot)
    {
        var path = StatePath(gameRoot);
        string key;
        try { key = path + "|" + (File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks.ToString() : "none"); }
        catch { key = path; }
        if (_cache != null && _cacheKey == key) return _cache;
        var st = new DeployState();
        try
        {
            if (File.Exists(path))
            {
                var parsed = JsonSerializer.Deserialize<DeployState>(File.ReadAllText(path), Opts());
                if (parsed != null) st = parsed;
            }
        }
        catch { /* Treat a corrupt file as absent: detection is read-only and must never crash on a damaged state file */ }
        _cache = st;
        _cacheKey = key;
        return st;
    }

    public static void Save(string gameRoot, DeployState st)
    {
        try
        {
            st.Version = 1;
            st.ApiVersion = Paths.ApiVersion();
            st.UpdatedAt = Now();
            var dir = Paths.NeutraledRoot(gameRoot);
            Directory.CreateDirectory(dir);
            Paths.SafeWrite(StatePath(gameRoot), JsonSerializer.Serialize(st, Opts()));
            _cache = st;
            _cacheKey = StatePath(gameRoot) + "|" + File.GetLastWriteTimeUtc(StatePath(gameRoot)).Ticks;
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 写 {0} 失败: {1}", StateFileName, ex.Message)); }
    }

    /// <summary>Whether a slot is "confirmed" (it may be deployed/injected). Official chapters 1..5 are always confirmed;
    /// any new chapter added later is registered only after the user runs --adopt-current --yes once, matching "new chapters are only registered, and run only after confirmation".</summary>
    public static bool IsConfirmed(string gameRoot, string chapter)
    {
        var m = Regex.Match(chapter ?? "", @"^chapter(\d+)$");
        if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && n >= 1 && n <= Chapters.OfficialCount) return true;
        var st = Load(gameRoot);
        return st.ConfirmedChapters.Contains(chapter ?? "");
    }

    // ==================== Check ====================

    public static UpdateReport Check(string gameRoot)
    {
        var rep = new UpdateReport { GameRoot = gameRoot };
        var st = Load(gameRoot);
        rep.State = st;
        rep.HasBaseline = st.Slots.Count > 0;
        rep.Steam = ReadSteam(gameRoot);
        rep.ExeFp = ExeFp(gameRoot);

        var discovered = DiscoverChapters(gameRoot);
        rep.Discovered = discovered;
        rep.Confirmed = st.ConfirmedChapters.Count > 0
            ? new List<string>(st.ConfirmedChapters)
            : DefaultConfirmed(discovered);
        foreach (var c in discovered) if (!rep.Confirmed.Contains(c)) rep.NewChapters.Add(c);
        foreach (var c in rep.Confirmed) if (c != "root" && !discovered.Contains(c)) rep.MissingChapters.Add(c);

        var slots = new List<string> { "root" };
        foreach (var c in discovered) if (!slots.Contains(c)) slots.Add(c);
        foreach (var c in rep.Confirmed) if (!slots.Contains(c)) slots.Add(c);

        foreach (var slot in slots)
        {
            var live = Paths.ChapterDataWin(gameRoot, slot);
            var bk = Paths.BackupDataWin(gameRoot, slot);
            var bkReal = File.Exists(bk) && !SamePath(bk, live);
            var sr = new SlotReport
            {
                Slot = slot,
                Rel = RelDataWin(gameRoot, slot),
                LivePath = live,
                LiveExists = File.Exists(live),
                BackupPath = bkReal ? bk : "",
                BackupExists = bkReal,
                Confirmed = rep.Confirmed.Contains(slot)
            };
            if (sr.LiveExists)
            {
                sr.Kind = HasProductMarkers(live) ? SlotKind.Product : SlotKind.Vanilla;
                sr.LiveFp = FileFp(live);
            }
            if (bkReal) sr.BackupFp = FileFp(bk);
            var rec = st.Slots.FirstOrDefault(x => x.Slot == slot);
            if (rec != null) { sr.Recorded = true; sr.RecordedVanillaFp = rec.VanillaFp; sr.RecordedProductFp = rec.ProductFp; }
            if (sr.Kind == SlotKind.Vanilla)
            {
                if (!sr.BackupExists) sr.NeedsBaseline = true;
                else if (!string.Equals(sr.BackupFp, sr.LiveFp, StringComparison.Ordinal)) sr.VanillaChanged = true;
            }
            else if (sr.Kind == SlotKind.Product && sr.Recorded && sr.RecordedProductFp.Length > 0
                     && !string.Equals(sr.RecordedProductFp, sr.LiveFp, StringComparison.Ordinal))
                sr.ProductStale = true;
            rep.Slots.Add(sr);
        }

        rep.VanillaChanged = rep.Slots.Any(s => s.VanillaChanged);
        rep.ProductsMissing = rep.Slots.Any(s => s.Kind == SlotKind.Missing && s.BackupExists);
        rep.SteamChanged = rep.HasBaseline && rep.Steam.Found &&
            ((st.SteamBuildId.Length > 0 && !string.Equals(st.SteamBuildId, rep.Steam.BuildId, StringComparison.Ordinal)) ||
             (st.SteamDepotManifest.Length > 0 && !string.Equals(st.SteamDepotManifest, rep.Steam.DepotManifest, StringComparison.Ordinal)));
        rep.ExeChanged = rep.HasBaseline && st.ExeFp.Length > 0 && !ExeFpMatches(st.ExeFp, gameRoot, rep.ExeFp);

        var rootSlot = rep.Slots.First(s => s.Slot == "root");
        rep.CurrentVanillaFp = rootSlot.Kind == SlotKind.Vanilla && rootSlot.LiveExists ? rootSlot.LiveFp
                             : (rootSlot.BackupExists ? rootSlot.BackupFp : "");

        rep.BaseModId = (ConfigFile.GetString(gameRoot, "base_mod") ?? "").Trim();
        // none = an explicit "no full-package base", not "this mod could not be found"
        if (string.Equals(rep.BaseModId, "none", StringComparison.OrdinalIgnoreCase)) rep.BaseModId = "";
        if (rep.BaseModId.Length > 0)
        {
            rep.BaseModFile = ResolveBaseModFile(gameRoot, rep.BaseModId);
            if (rep.BaseModFile.Length > 0 && File.Exists(rep.BaseModFile))
            {
                rep.BaseModFp = FileFp(rep.BaseModFile);
                // "Full-package mod updated by its author": fingerprint differs from the last record => treat it as adapted to the current game version and clear the drift.
                rep.BaseModChanged = st.BaseModFp.Length > 0 && !string.Equals(st.BaseModFp, rep.BaseModFp, StringComparison.Ordinal);
                // "Full-package base drift": this mod file is unchanged, but the game's vanilla build has changed (buildid/body changed)
                // => deploying with it as the base amounts to rolling the game body back to old-version content.
                rep.BaseModDrift = st.BaseModGameFp.Length > 0 && rep.CurrentVanillaFp.Length > 0
                                   && !string.Equals(st.BaseModGameFp, rep.CurrentVanillaFp, StringComparison.Ordinal)
                                   && !rep.BaseModChanged;
            }
            else rep.BaseModMissing = true;
        }

        rep.Verdict = !rep.HasBaseline ? "first"
                    : (rep.VanillaChanged || rep.SteamChanged || rep.ExeChanged) ? "update"
                    : (rep.NewChapters.Count > 0 || rep.MissingChapters.Count > 0) ? "chapters"
                    : "ok";
        return rep;
    }

    /// <summary>"Confirmed chapters" on first run = those among official 1..5 that actually exist (new chapters await user confirmation).</summary>
    static List<string> DefaultConfirmed(List<string> discovered)
    {
        var list = new List<string>();
        foreach (var c in discovered)
        {
            var m = Regex.Match(c, @"^chapter(\d+)$");
            if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && n >= 1 && n <= Chapters.OfficialCount) list.Add(c);
        }
        return list;
    }

    /// <summary>Resolve config.json's base_mod (Id / name / parent directory name) to the full-package mod's data.win path.</summary>
    public static string ResolveBaseModFile(string gameRoot, string baseModId)
    {
        if (string.IsNullOrWhiteSpace(baseModId)) return "";
        if (string.Equals(baseModId.Trim(), "none", StringComparison.OrdinalIgnoreCase)) return "";
        try
        {
            var modsRoot = Path.Combine(Paths.NeutraledRoot(gameRoot), "mods");
            // A full-package mod has one leaf per target (root/chapter1...), each with a different ref/data.win.
            // The root leaf must be preferred here: deploy-state's baseModFp records only the root base,
            // and if chapter1's ref were picked in scan order, the fingerprints would never match and an unchanged mod would be falsely reported as "updated".
            var mods = Mods.ScanMods(modsRoot, "root", true, true);
            var matches = mods.Where(m => string.Equals(m.Id, baseModId, StringComparison.OrdinalIgnoreCase)
                                       || string.Equals(m.Name, baseModId, StringComparison.OrdinalIgnoreCase)
                                       || string.Equals(Path.GetFileName(m.Dir), baseModId, StringComparison.OrdinalIgnoreCase))
                               .ToList();
            var hit = matches.FirstOrDefault(m => string.Equals(Path.GetFileName(m.Dir), "root", StringComparison.OrdinalIgnoreCase))
                   ?? matches.FirstOrDefault();
            if (hit == null) return "";
            var rel = !string.IsNullOrWhiteSpace(hit.RefSource) ? hit.RefSource! : "ref/data.win";
            var path = Path.Combine(hit.Dir, rel.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(path) ? path : "";
        }
        catch { return ""; }
    }

    // ==================== Report ====================

    public static void Print(UpdateReport r)
    {
        Console.WriteLine(L("===== 游戏更新检测 ====="));
        Console.WriteLine(L("  游戏目录 : {0}", r.GameRoot));
        if (r.Steam.Found)
            Console.WriteLine(L("  Steam    : appid {0}（{1}）buildid {2}  depot {3}  更新于 {4}",
                r.Steam.AppId, r.Steam.Name, r.Steam.BuildId, r.Steam.DepotManifest.Length > 0 ? r.Steam.DepotManifest : "?", Stamp(r.Steam.LastUpdated)));
        else
            Console.WriteLine(L("  Steam    : 未找到 appmanifest（非 Steam 安装 / 库在别处）—— 只用 data.win 与章节目录判定"));
        Console.WriteLine(L("  基线     : {0}", r.HasBaseline
            ? L("{0}（记录于 {1}）", StateFileName, r.State.UpdatedAt)
            : L("无 —— 首次运行，本次只建基线、不报更新")));
        Console.WriteLine(L("  可注入槽位: {0}", r.Slots.Count == 0 ? L("（无）") : string.Join(", ", r.Slots.Select(s => s.Slot))));
        foreach (var s in r.Slots)
        {
            var detail = s.Kind == SlotKind.Product
                ? L("产物 {0}", s.LiveFp)
                : L("活跃 {0}  备份 {1}", s.LiveFp, s.BackupFp);
            Console.WriteLine(L("    [{0}] {1}  {2}", s.Slot.PadRight(9), s.Describe(), detail));
        }
        if (r.NewChapters.Count > 0)
            Console.WriteLine(L("  新章节   : {0}（已登记，等待确认后才注入）", string.Join(", ", r.NewChapters)));
        if (r.MissingChapters.Count > 0)
            Console.WriteLine(L("  章节消失 : {0}（已确认但目录不见了）", string.Join(", ", r.MissingChapters)));
        if (r.SteamChanged) Console.WriteLine(L("  Steam    : buildid/depot 与上次记录不同 ⇒ 游戏本体更新过"));
        if (r.ExeChanged) Console.WriteLine(L("  可执行   : DELTARUNE.exe 变了（{0}）", r.ExeFp));
        if (r.ProductsMissing) Console.WriteLine(L("  注意     : 有槽位的产物丢了（只剩原版备份）⇒ 部署即可恢复"));

        if (r.BaseModId.Length > 0)
        {
            if (r.BaseModMissing)
                Console.WriteLine(L("  整包基底 : config.json 的 base_mod=「{0}」没找到 ⇒ 部署会退回用原版备份（该 mod 的内容会丢）", r.BaseModId));
            else
            {
                Console.WriteLine(L("  整包基底 : {0} → {1}  指纹 {2}", r.BaseModId, Short(r.BaseModFile), r.BaseModFp));
                if (r.BaseModDrift)
                {
                    Console.WriteLine(L("  ⛔ 基底漂移: 这个整包 mod 的文件没变，但游戏原版已经换过 ⇒ 现在部署会用它的**旧版本内容**当基底，等于把游戏本体回退到更新前。"));
                    Console.WriteLine(L("     处理：① 等该 mod 作者更新（推荐，更新后本检测会自动解除）"));
                    Console.WriteLine(L("           ② ntl-gui.exe --deploy-all --force --base-mod none（用新原版做基底：不丢游戏版本，但会失去该 mod 的整包内容，例如汉化字体/剧情文本）"));
                    Console.WriteLine(L("           ③ 明知风险继续：加 --accept-base-drift（只在游戏已能跑、你确认过差异时才用）"));
                }
                else if (r.BaseModChanged)
                    Console.WriteLine(L("    （该 mod 的文件与上次记录不同 ⇒ 视为已适配当前游戏版本）"));
            }
        }

        switch (r.Verdict)
        {
            case "first":
                Console.WriteLine(L("  ℹ 结论：还没有基线。用 --deploy（或 --adopt-current）建立基线后，后续更新就能被判出来。"));
                break;
            case "update":
                Console.WriteLine(L("  ⛔ 结论：检测到游戏更新（原版数据 / Steam 元数据 / 可执行文件有变化）"));
                Console.WriteLine(L("     直接部署会用**旧的原版备份**当基底 ⇒ 静默回退游戏版本。按顺序处理："));
                Console.WriteLine(L("       1) 退出游戏"));
                Console.WriteLine(L("       2) ntl-gui.exe --adopt-current --yes      采纳当前原版为新基底（旧备份移到 backup/{0}/，不删）", HistoryDirName));
                Console.WriteLine(L("       3) ntl-gui.exe --deploy-all --force      重新注入（字体/文本/注册表按新版本重建）"));
                Console.WriteLine(L("       4) 想回滚：备份都在 Neutraled/backup/{0}/ 里，拷回对应路径即可", HistoryDirName));
                break;
            case "chapters":
                Console.WriteLine(L("  ℹ 结论：游戏本体没变，但章节集合变了（见上）。新章节需要确认后才注入：--adopt-current --yes"));
                break;
            default:
                Console.WriteLine(L("  ✅ 结论：没有检测到游戏更新（{0} 个槽位的原版备份与当前一致）", r.Slots.Count));
                break;
        }
    }

    // ==================== Baseline / adoption ====================

    /// <summary>Establish the baseline (first run): record facts only + add a backup for vanilla slots that lack one. Returns whether anything was written.
    /// Since C2 this no longer writes backups itself: backup creation/registration/read-only protection all go through Baseline (single writer, see PrepareForDeploy).</summary>
    public static bool EstablishBaseline(string gameRoot, UpdateReport rep)
    {
        foreach (var s in rep.Slots)
        {
            if (s.Kind != SlotKind.Vanilla || !s.LiveExists) continue;
            try
            {
                if (!Baseline.PrepareForDeploy(gameRoot, s.Slot))
                {
                    Console.WriteLine(L("  [警告] {0}: 原版基线校验未通过，跳过建立备份", s.Slot));
                    continue;
                }
                var b = Baseline.Evaluate(gameRoot, s.Slot);
                s.BackupExists = b.PrimaryExists || b.MirrorExists;
                s.BackupPath = b.PrimaryExists ? b.PrimaryPath : b.MirrorPath;
                s.BackupFp = b.PrimaryFp.Length > 0 ? b.PrimaryFp : b.MirrorFp;
                s.NeedsBaseline = !b.IsHealthy;
                Console.WriteLine(L("  [基线] 已为 {0} 补一份原版备份: {1}", s.Slot, Short(s.BackupPath)));
            }
            catch (Exception ex) { Console.WriteLine(L("  [警告] 备份 {0} 失败: {1}", s.Slot, ex.Message)); }
        }
        RecordState(gameRoot, rep, baseModUsed: true);
        return true;
    }

    /// <summary>Adopt the currently live vanilla as the new baseline: move the old backup into backup/history/ (never delete it), and copy the live vanilla to the new backup.</summary>
    public static int AdoptCurrent(string gameRoot, bool yes, bool force)
    {
        var rep = Check(gameRoot);
        Print(rep);

        if (!yes)
        {
            Console.WriteLine(L("  ⚠ 预览：未加 --yes，什么都没改。确认无误后重跑：ntl-gui.exe --adopt-current --yes"));
            return 0;
        }

        // Guard 1: the live file must not be our product (in that case uninstall/restore first; never treat a product as vanilla)
        var products = rep.Slots.Where(s => s.Kind == SlotKind.Product && (s.VanillaChanged || s.Confirmed)).ToList();
        var blocking = rep.Slots.Where(s => s.Kind == SlotKind.Product).ToList();
        if (rep.NeedsAdopt && blocking.Count > 0)
        {
            var overlap = blocking.Where(s => s.VanillaChanged).ToList();
            if (overlap.Count > 0 && !force)
            {
                Console.WriteLine(L("  ⛔ 拒绝采纳：这些槽位的产物还在活跃位置，不能把产物当原版备份：{0}", string.Join(", ", overlap.Select(s => s.Slot))));
                Console.WriteLine(L("     先 ntl-gui.exe --uninstall（或 --restore-chapter &lt;章&gt;）还原原版，再重跑本命令。"));
                return 3;
            }
        }

        if (!rep.NeedsAdopt)
        {
            Console.WriteLine(L("  ✅ 无需采纳：没有「活跃原版与备份不一致」的槽位（只刷新基线记录）"));
            RecordState(gameRoot, rep, baseModUsed: true, confirmDiscovered: true);
            return 0;
        }

        var label = rep.Steam.BuildId.Length > 0 ? rep.Steam.BuildId : DateTime.Now.ToString("yyyyMMdd-HHmmss");
        int adopted = 0, archived = 0;
        foreach (var s in rep.Slots)
        {
            if (s.Kind != SlotKind.Vanilla || !s.LiveExists) continue;
            if (!s.VanillaChanged && !s.NeedsBaseline) continue;
            try
            {
                // Single writer: archiving old backups / the new backup / the ledger / read-only protection all happen inside Baseline (C2)
                if (!Baseline.AdoptLiveAsBaseline(gameRoot, s.Slot, label)) return 1;
                if (s.VanillaChanged) archived++;
                adopted++;
                Console.WriteLine(L("  [采纳] {0}: 新原版 {1}（旧备份已存入 backup/{2}/{3}/）", s.Slot, s.LiveFp, HistoryDirName, label));
            }
            catch (Exception ex) { Console.WriteLine(L("  [错误] 采纳 {0} 失败: {1}", s.Slot, ex.Message)); return 1; }
        }
        // Clean up the old cache directory: the signature scheme includes the game version, so after adoption old entries can never be hit again and would only waste space
        try { Program.CacheClear(gameRoot, quiet: true); } catch { }
        // --yes semantics = the user has confirmed "this current chapter set" (including newly appeared chapters)
        RecordState(gameRoot, rep, baseModUsed: true, confirmDiscovered: true);
        Console.WriteLine(L("  ✅ 已采纳 {0} 个槽位的原版为新基线（归档 {1} 份旧备份）", adopted, archived));
        Console.WriteLine(L("     下一步：ntl-gui.exe --deploy-all --force"));
        return 0;
    }

    /// <summary>Refresh deploy-state.json from the report (record the current steam/exe/chapters/slots/base facts).</summary>
    public static void RecordState(string gameRoot, UpdateReport rep, bool baseModUsed, bool confirmDiscovered = false)
    {
        var st = Load(gameRoot);
        st.SteamAppId = rep.Steam.AppId;
        st.SteamBuildId = rep.Steam.BuildId;
        st.SteamDepotManifest = rep.Steam.DepotManifest;
        st.SteamLastUpdated = rep.Steam.LastUpdated;
        st.ExeFp = rep.ExeFp;

        var confirmed = new List<string>(st.ConfirmedChapters);
        foreach (var c in rep.Confirmed) if (!confirmed.Contains(c) && c != "root") confirmed.Add(c);
        if (confirmDiscovered) foreach (var c in rep.Discovered) if (!confirmed.Contains(c) && c != "root") confirmed.Add(c);
        if (confirmed.Count == 0) confirmed = DefaultConfirmed(rep.Discovered);
        st.ConfirmedChapters = confirmed;

        foreach (var s in rep.Slots)
        {
            var rec = st.Slots.FirstOrDefault(x => x.Slot == s.Slot);
            if (rec == null) { rec = new StateSlot { Slot = s.Slot }; st.Slots.Add(rec); }
            rec.Rel = s.Rel;
            rec.SeenAt = Now();
            if (s.Kind == SlotKind.Product) rec.ProductFp = s.LiveFp;
            else if (s.Kind == SlotKind.Vanilla) { rec.ProductFp = ""; rec.VanillaFp = s.LiveFp; }
            if (s.BackupExists && s.Kind != SlotKind.Vanilla) rec.VanillaFp = s.BackupFp;
            // The baseline ledger (Neutraled/baseline.json) is the sole source of truth for "which file is the vanilla":
            // prefer it over "whatever file currently sits in the backup directory" -- the latter has been overwritten by a product before (2026-10-31).
            var knownFp = Baseline.TryGetFp(gameRoot, s.Slot);
            if (!string.IsNullOrEmpty(knownFp)) rec.VanillaFp = knownFp;
        }
        if (baseModUsed && rep.BaseModFp.Length > 0)
        {
            st.BaseModId = rep.BaseModId;
            st.BaseModFp = rep.BaseModFp;
            st.BaseModGameFp = rep.CurrentVanillaFp;
        }
        st.History.Add("adopt/buildid=" + rep.Steam.BuildId + " @" + Now());
        if (st.History.Count > 40) st.History.RemoveRange(0, st.History.Count - 40);
        Save(gameRoot, st);
    }

    /// <summary>Sync a slot's vanilla fingerprint into deploy-state.json (called after Baseline registration/repair/self-healing).
    /// Only VanillaFp is changed; product fingerprints and Steam facts are left untouched.</summary>
    public static void SyncVanillaFp(string gameRoot, string chapter, string fp)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(chapter) || string.IsNullOrWhiteSpace(fp)) return;
            var st = Load(gameRoot);
            var rec = st.Slots.FirstOrDefault(x => x.Slot == chapter);
            if (rec == null) { rec = new StateSlot { Slot = chapter }; st.Slots.Add(rec); }
            rec.Rel = RelDataWin(gameRoot, chapter);
            rec.VanillaFp = fp;
            rec.SeenAt = Now();
            Save(gameRoot, st);
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 同步原版指纹失败: {0}", ex.Message)); }
    }

    /// <summary>Called after a slot is deployed successfully: record the product fingerprint and the current vanilla fingerprint (including the full-package base pairing used for drift detection).</summary>
    public static void RecordSlotAfterDeploy(string gameRoot, string chapter, string? baseModId, string? baseModFile)
    {
        try
        {
            var live = Paths.ChapterDataWin(gameRoot, chapter);
            var bk = Paths.BackupDataWin(gameRoot, chapter);
            var bkReal = File.Exists(bk) && !SamePath(bk, live);

            var st = Load(gameRoot);
            var rec = st.Slots.FirstOrDefault(x => x.Slot == chapter);
            if (rec == null) { rec = new StateSlot { Slot = chapter }; st.Slots.Add(rec); }
            rec.Rel = RelDataWin(gameRoot, chapter);
            rec.ProductFp = FileFp(live);
            if (bkReal) rec.VanillaFp = FileFp(bk);
            // Same as above: if a baseline ledger exists, trust it, to avoid freezing a "product-overwritten backup" into the vanilla fingerprint
            var knownFp = Baseline.TryGetFp(gameRoot, chapter);
            if (!string.IsNullOrEmpty(knownFp)) rec.VanillaFp = knownFp;
            rec.SeenAt = Now();

            var steam = ReadSteam(gameRoot);
            if (steam.Found)
            {
                st.SteamAppId = steam.AppId;
                st.SteamBuildId = steam.BuildId;
                st.SteamDepotManifest = steam.DepotManifest;
                st.SteamLastUpdated = steam.LastUpdated;
            }
            st.ExeFp = ExeFp(gameRoot);

            var conf = new List<string>(st.ConfirmedChapters);
            foreach (var c in DiscoverChapters(gameRoot)) if (!conf.Contains(c) && c != "root") conf.Add(c);
            if (conf.Count == 0) conf = DefaultConfirmed(DiscoverChapters(gameRoot));
            st.ConfirmedChapters = conf;

            if (chapter == "root")
            {
                if (!string.IsNullOrWhiteSpace(baseModFile) && File.Exists(baseModFile!))
                {
                    st.BaseModId = baseModId ?? "";
                    st.BaseModFp = FileFp(baseModFile!);
                    st.BaseModGameFp = bkReal ? FileFp(bk) : FileFp(live);
                }
                else if (string.Equals((baseModId ?? "").Trim(), "none", StringComparison.OrdinalIgnoreCase))
                {
                    // Explicitly no full-package base: clear the pairing so no false drift is reported later
                    st.BaseModId = "";
                    st.BaseModFp = "";
                    st.BaseModGameFp = "";
                }
            }
            if (st.ApiVersion.Length == 0) st.ApiVersion = Paths.ApiVersion();
            Save(gameRoot, st);
        }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 记录部署状态失败: {0}", ex.Message)); }
    }

    /// <summary>For --deploy-all wrap-up / --doctor: rescan everything and refresh the baseline (no adoption, no backup).</summary>
    public static int Refresh(string gameRoot)
    {
        var rep = Check(gameRoot);
        Print(rep);
        RecordState(gameRoot, rep, baseModUsed: false);
        return rep.Verdict == "update" || rep.BaseModDrift ? 2 : 0;
    }

    /// <summary>--update-check: read-only detection (writes no files).
    /// Exit codes: 0 = no update detected / 2 = user action required (update, new chapters, base drift, missing products) / 3 = the detection itself failed.</summary>
    public static int CheckCli(string gameRoot)
    {
        UpdateReport rep;
        try { rep = Check(gameRoot); }
        catch (Exception ex)
        {
            Console.WriteLine(L("  [错误] 更新检测失败: {0}", ex.Message));
            return 3;
        }
        Print(rep);
        if (rep.Verdict == "first")
        {
            Console.WriteLine(L("  （--update-check 只读：本次没有写任何文件；跑一次 --deploy 会建立基线）"));
            return 0;
        }
        bool need = rep.Verdict == "update" || rep.BaseModDrift || rep.Verdict == "chapters" || rep.ProductsMissing;
        if (need)
        {
            Console.WriteLine(L("  退出码 2 = 需要处理：更新 ⇒ --adopt-current --yes；基底漂移 ⇒ --base-mod none 或 --accept-base-drift；新章节 ⇒ --adopt-current --yes；产物缺失 ⇒ --deploy-all"));
            return 2;
        }
        Console.WriteLine(L("  退出码 0 = 没有检测到更新"));
        return 0;
    }

    /// <summary>Pre-deploy/pre-launch gate check.
    /// Returns true = may continue; false = user confirmation required (guidance has been printed; the caller should return non-zero directly).
    /// Rules: on "game update" an explicit --yes is required (--yes adopts the new vanilla first, then continues);
    /// on "full-package base drift" --base-mod none or --accept-base-drift is required (otherwise deploying necessarily rolls the game version back).</summary>
    public static bool Gate(string gameRoot, bool yes, string what)
    {
        UpdateReport rep;
        try { rep = Check(gameRoot); }
        catch (Exception ex) { Console.WriteLine(L("  [警告] 更新检测失败（{0}）⇒ 继续", ex.Message)); return true; }

        if (rep.Verdict == "first")
        {
            Console.WriteLine(L("  [更新检测] 首次运行：建立基线（不报更新）"));
            try { EstablishBaseline(gameRoot, rep); } catch { }
            return true;
        }

        bool updated = rep.Verdict == "update";
        bool drift = rep.BaseModDrift;
        if (!updated && !drift)
        {
            if (rep.Verdict == "chapters")
            {
                Print(rep);
                Console.WriteLine(L("  [更新检测] 有新章节未确认 ⇒ 本次不注入它们（确认：--adopt-current --yes）"));
            }
            else if (rep.NewChapters.Count == 0 && rep.MissingChapters.Count == 0 && rep.ProductsMissing)
                Console.WriteLine(L("  [更新检测] 产物缺失（{0}）⇒ 本次会重建", string.Join(", ", rep.Slots.Where(s => s.Kind == SlotKind.Missing).Select(s => s.Slot))));
            return true;
        }

        Print(rep);
        // Writing base_mod=none in config.json is equivalent to the command-line --base-mod none (the latter is expanded in Program)
        var cfgBase = "";
        try { cfgBase = (ConfigFile.GetString(gameRoot, "base_mod") ?? "").Trim(); } catch { }
        bool baseNone = Program.BaseModNone || string.Equals(cfgBase, "none", StringComparison.OrdinalIgnoreCase);
        if (drift && !(baseNone || Program.AcceptBaseDrift))
        {
            Console.WriteLine(L("  ⛔ 停止（--{0} 前置检测）：整包基底 mod 与当前游戏版本不匹配，继续部署会把游戏本体回退到更新前。", what));
            Console.WriteLine(L("     要么等该 mod 更新，要么显式选择：--base-mod none（用新原版）或 --accept-base-drift（明知风险继续）。"));
            return false;
        }
        if (updated && !yes)
        {
            Console.WriteLine(L("  ⛔ 停止（--{0} 前置检测）：检测到游戏更新，需要你确认。", what));
            Console.WriteLine(L("     确认后：ntl-gui.exe --{0} --yes（会先 --adopt-current，再继续）", what));
            Console.WriteLine(L("     或手动两步：--adopt-current --yes 然后 --deploy-all --force"));
            return false;
        }
        if (rep.NeedsAdopt)
        {
            var rc = AdoptCurrent(gameRoot, yes: true, force: true);
            if (rc != 0) return false;
        }
        else
        {
            Console.WriteLine(L("  [更新检测] data.win 未被 Steam 改写（更新在别处）⇒ 刷新基线后继续"));
            RecordState(gameRoot, rep, baseModUsed: false);
        }
        return true;
    }
}
