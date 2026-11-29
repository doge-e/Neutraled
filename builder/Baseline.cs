using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Original-baseline (backup) hygiene and invariants.
///
/// Background (2026-10-31 evidence): <game root>\backup\chapter2_windows\data.win was once overwritten by a **deployed artifact**
/// (66,949,366 B vs 66,949,110 B for the original), and deploy-state.json treated the polluted file's fingerprint as the original fingerprint.
/// One cause was that "[1/5] back up the original" in Program.Deploy only checked whether a backup existed, not whether it really was the original;
/// another was GameUpdate.RecordState trusting the backup fingerprint unconditionally. So the "original as fallback" promise actually failed,
/// and restoring would overwrite live with the polluted "original", effectively baking the mod into the baseline forever.
///
/// This class turns "original as fallback" into verifiable invariants:
///   I1 Both backups (<game root>\backup and Neutraled\backup) must hash-match, and both must be the original.
///   I2 Once registered (Neutraled\baseline.json) the original baseline is the single source of truth and is **never rewritten implicitly**.
///   I3 backup is read-only: deployment only writes live (<game root>\data.win / chapterN_*_windows\data.win) and Neutraled\.
///   I4 First registration requires evidence: the two match / only the mirror exists / only the primary exists and has no artifact markers / live is the original.
///   I5 On validation failure **abort deployment** (write no artifacts) and print actionable repair commands.
///   I6 Repair copies only from "trusted sources": the side whose fingerprint matches the ledger, or live (and live has no artifact markers).
///   I7 Timeline/sandbox artifacts (outDirOverride) are not registered in the ledger and do not write backup.
///   I8 --update-check/--adopt-current are the only entry points that change the original determination (adopt a new original after a game update).
///
/// Artifact markers: an injected data.win contains obj_ntl_core / scr_ntl_init / ntl_product_scope in plain text.
/// They distinguish "original" from "artifact" and keep artifacts from being taken as originals (which is exactly the 2026-10-31 contamination pattern).</summary>
public static class Baseline
{
    public const string LedgerFileName = "baseline.json";
    public const int LedgerVersion = 1;

    // ==================== Data model ====================

    public sealed class HistoryEntry
    {
        [JsonPropertyName("fp")] public string Fp { get; set; } = "";
        [JsonPropertyName("source")] public string Source { get; set; } = "";
        [JsonPropertyName("at")] public string At { get; set; } = "";
    }

    public sealed class SlotRecord
    {
        [JsonPropertyName("slot")] public string Slot { get; set; } = "";
        [JsonPropertyName("rel")] public string Rel { get; set; } = "";
        [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";
        [JsonPropertyName("size")] public long Size { get; set; }
        [JsonPropertyName("fp")] public string Fp { get; set; } = "";
        [JsonPropertyName("source")] public string Source { get; set; } = "";
        [JsonPropertyName("establishedAt")] public string EstablishedAt { get; set; } = "";
        [JsonPropertyName("history")] public List<HistoryEntry> History { get; set; } = new();
    }

    public sealed class Ledger
    {
        [JsonPropertyName("version")] public int Version { get; set; } = LedgerVersion;
        [JsonPropertyName("createdAt")] public string CreatedAt { get; set; } = "";
        [JsonPropertyName("updatedAt")] public string UpdatedAt { get; set; } = "";
        [JsonPropertyName("slots")] public Dictionary<string, SlotRecord> Slots { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The assessment verdict for one slot.</summary>
    public enum SlotState
    {
        Ok,                 // primary/mirror/ledger all agree
        AutoHeal,           // One side is missing or changed but the other matches the ledger -> can be repaired safely
        EstablishAgreement, // Not registered, but primary and mirror agree
        EstablishPrimary,   // Not registered, only the primary copy exists and it has no artifact markers
        EstablishMirror,    // Not registered, only the mirror copy exists and it has no artifact markers
        Drift,              // Does not match the ledger (no artifact markers: possibly a game update/external rewrite)
        Polluted,           // Does not match the ledger and has artifact markers (the original baseline was overwritten by an artifact)
        Missing,            // Missing from both places
        Unreadable,         // ledger is corrupt
    }

    public sealed class SlotReport
    {
        public string Slot = "";
        public string Rel = "";
        public string PrimaryPath = "";
        public string MirrorPath = "";
        public bool PrimaryExists;
        public bool MirrorExists;
        public bool PrimaryHasMarkers;
        public bool MirrorHasMarkers;
        public string PrimaryFp = "missing";
        public string MirrorFp = "missing";
        public string ExpectedFp = "";
        public SlotState State = SlotState.Missing;
        public string Detail = "";

        public bool IsHealthy => State == SlotState.Ok;
        public bool CanAutoHeal => State is SlotState.AutoHeal or SlotState.EstablishAgreement
                                          or SlotState.EstablishPrimary or SlotState.EstablishMirror;
    }

    /// <summary>Result of one "file identity" read: sha256 + length + whether artifact markers are present.</summary>
    public readonly struct Identity
    {
        public readonly string Sha256;
        public readonly long Size;
        public readonly bool HasMarkers;
        public Identity(string sha, long size, bool hasMarkers) { Sha256 = sha; Size = size; HasMarkers = hasMarkers; }
        public string Fp => MakeFp(Sha256, Size);
    }

    // ==================== Paths ====================

    public static string RelOf(string gameRoot, string chapter) =>
        chapter.Equals("root", StringComparison.OrdinalIgnoreCase)
            ? "data.win"
            : chapter + "_" + Paths.ChapterSuffix(gameRoot) + "/data.win";

    /// <summary>Primary location: <game root>\backup\...</summary>
    public static string PrimaryPath(string gameRoot, string chapter) =>
        Path.Combine(gameRoot, "backup", RelOf(gameRoot, chapter).Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Mirror location: Neutraled\backup\... (the copy --install writes; reinstalling Steam wipes the primary location).</summary>
    public static string MirrorPath(string gameRoot, string chapter) =>
        Path.Combine(Paths.NeutraledRoot(gameRoot), "backup", RelOf(gameRoot, chapter).Replace('/', Path.DirectorySeparatorChar));

    public static string LedgerPath(string gameRoot) => Path.Combine(Paths.NeutraledRoot(gameRoot), LedgerFileName);

    static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
    static string EmptyFp => "missing";

    public static string MakeFp(string sha256, long size) =>
        string.IsNullOrEmpty(sha256) ? EmptyFp : sha256[..Math.Min(16, sha256.Length)].ToLowerInvariant() + ":" + size;

    // ==================== Identity read (sha256 + artifact markers in one pass) ====================

    static readonly byte[][] MarkerBytes =
    {
        Encoding.ASCII.GetBytes("obj_ntl_core"),
        Encoding.ASCII.GetBytes("scr_ntl_init"),
        Encoding.ASCII.GetBytes("ntl_product_scope"),
    };

    sealed class CachedIdentity
    {
        public long Size;
        public long MtimeTicks;
        public Identity Id;
        public bool Valid;
    }

    static readonly Dictionary<string, CachedIdentity> IdentityCache = new(StringComparer.OrdinalIgnoreCase);
    static readonly object IdentityLock = new();

    /// <summary>One disk read yields sha256, length and artifact markers together (large files are not read twice).
    /// Returns null on failure (file locked/no permission); the caller treats it as "cannot verify".</summary>
    public static Identity? Identify(string path, bool useCache = true)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return null;
            lock (IdentityLock)
            {
                if (useCache && IdentityCache.TryGetValue(path, out var hit) && hit.Valid
                    && hit.Size == fi.Length && hit.MtimeTicks == fi.LastWriteTimeUtc.Ticks)
                    return hit.Id;
            }

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
            using var sha = SHA256.Create();
            var buf = new byte[1 << 20];
            var tail = new byte[64];      // Overlap window across block boundaries (markers are at most 16 bytes)
            int tailLen = 0;
            bool markers = false;
            long total = 0;
            int n;
            while ((n = fs.Read(buf, 0, buf.Length)) > 0)
            {
                if (!markers)
                {
                    sha.TransformBlock(buf, 0, n, null, 0);
                    // Search for markers over tail+buf
                    var window = new byte[tailLen + n];
                    Buffer.BlockCopy(tail, 0, window, 0, tailLen);
                    Buffer.BlockCopy(buf, 0, window, tailLen, n);
                    foreach (var m in MarkerBytes)
                    {
                        if (IndexOf(window, m) >= 0) { markers = true; break; }
                    }
                    tailLen = Math.Min(tail.Length, window.Length);
                    Buffer.BlockCopy(window, window.Length - tailLen, tail, 0, tailLen);
                }
                else
                {
                    sha.TransformBlock(buf, 0, n, null, 0);
                }
                total += n;
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            var hex = Convert.ToHexString(sha.Hash!).ToLowerInvariant();
            var id = new Identity(hex, total, markers);
            lock (IdentityLock)
            {
                IdentityCache[path] = new CachedIdentity { Size = fi.Length, MtimeTicks = fi.LastWriteTimeUtc.Ticks, Id = id, Valid = true };
            }
            return id;
        }
        catch { return null; }
    }

    static int IndexOf(byte[] hay, byte[] needle)
    {
        int last = hay.Length - needle.Length;
        for (int i = 0; i <= last; i++)
        {
            int j = 0;
            while (j < needle.Length && hay[i + j] == needle[j]) j++;
            if (j == needle.Length) return i;
        }
        return -1;
    }

    /// <summary>Whether the file is an "injected artifact" (contains artifact markers in plain text). Returns false when the file does not exist.</summary>
    public static bool IsProduct(string path) => Identify(path)?.HasMarkers ?? false;

    public static string? Sha256Of(string path) => Identify(path)?.Sha256;

    // ==================== ledger read/write ====================

    public static Ledger? LoadLedger(string gameRoot, out bool unreadable)
    {
        unreadable = false;
        var path = LedgerPath(gameRoot);
        if (!File.Exists(path)) return new Ledger { CreatedAt = Now(), UpdatedAt = Now() };
        try
        {
            var parsed = JsonSerializer.Deserialize<Ledger>(File.ReadAllText(path), Opts());
            if (parsed == null) { unreadable = true; return new Ledger(); }
            parsed.Slots ??= new Dictionary<string, SlotRecord>(StringComparer.OrdinalIgnoreCase);
            if (parsed.CreatedAt.Length == 0) parsed.CreatedAt = Now();
            return parsed;
        }
        catch { unreadable = true; return new Ledger(); }
    }

    static JsonSerializerOptions Opts() => new(Paths.Json) { WriteIndented = true };

    static void SaveLedger(string gameRoot, Ledger ledger)
    {
        ledger.Version = LedgerVersion;
        ledger.UpdatedAt = Now();
        Directory.CreateDirectory(Paths.NeutraledRoot(gameRoot));
        Paths.SafeWrite(LedgerPath(gameRoot), JsonSerializer.Serialize(ledger, Opts()));
    }

    /// <summary>The original fingerprint registered in the ledger (null when there is no ledger/entry). Serves as the truth source for GameUpdate.</summary>
    public static string? TryGetFp(string gameRoot, string chapter)
    {
        var ledger = LoadLedger(gameRoot, out var bad);
        if (bad) return null;
        return ledger.Slots.TryGetValue(chapter, out var rec) && rec.Fp.Length > 0 ? rec.Fp : null;
    }

    public static IEnumerable<string> SlotsOf(string gameRoot)
    {
        yield return "root";
        foreach (var c in GameUpdate.DiscoverChapters(gameRoot)) yield return c;
    }

    // ==================== Assessment ====================

    public static SlotReport Evaluate(string gameRoot, string chapter)
    {
        chapter = string.IsNullOrWhiteSpace(chapter) ? "root" : chapter.Trim();
        var ledger = LoadLedger(gameRoot, out var unreadable);
        var rep = new SlotReport
        {
            Slot = chapter,
            Rel = RelOf(gameRoot, chapter),
            PrimaryPath = PrimaryPath(gameRoot, chapter),
            MirrorPath = MirrorPath(gameRoot, chapter),
        };
        if (unreadable)
        {
            rep.State = SlotState.Unreadable;
            rep.Detail = L("Neutraled/baseline.json 解析失败（已忽略）—— 请检查该文件或删掉后重建");
            return rep;
        }

        var pid = Identify(rep.PrimaryPath);
        var mid = Identify(rep.MirrorPath);
        rep.PrimaryExists = pid != null;
        rep.MirrorExists = mid != null;
        rep.PrimaryHasMarkers = pid?.HasMarkers ?? false;
        rep.MirrorHasMarkers = mid?.HasMarkers ?? false;
        rep.PrimaryFp = pid?.Fp ?? EmptyFp;
        rep.MirrorFp = mid?.Fp ?? EmptyFp;
        ledger.Slots.TryGetValue(chapter, out var rec);
        rep.ExpectedFp = rec?.Fp ?? "";

        if (rec != null && rec.Fp.Length > 0)
        {
            bool pOk = pid != null && pid.Value.Sha256 == rec.Sha256;
            bool mOk = mid != null && mid.Value.Sha256 == rec.Sha256;
            if (pOk && mOk) { rep.State = SlotState.Ok; rep.Detail = L("规范/镜像/基线三方一致"); return rep; }
            if (pOk && !mOk)
            {
                rep.State = SlotState.AutoHeal;
                rep.Detail = mid == null ? L("镜像副本缺失，可从规范副本补建") : L("镜像副本与基线不一致（{0}），可从规范副本补建", rep.MirrorFp);
                return rep;
            }
            if (!pOk && mOk && mid != null)
            {
                rep.State = SlotState.AutoHeal;
                rep.Detail = pid == null ? L("规范副本缺失，可从镜像副本恢复") : L("规范副本与基线不一致（{0}），可从镜像副本恢复", rep.PrimaryFp);
                return rep;
            }
            // Neither side is a known original
            bool marker = rep.PrimaryHasMarkers || rep.MirrorHasMarkers;
            rep.State = marker ? SlotState.Polluted : SlotState.Drift;
            rep.Detail = marker
                ? L("副本里含产物标记（原版基线被部署产物覆盖：规范 {0} / 镜像 {1}，期望 {2}）", rep.PrimaryFp, rep.MirrorFp, rec.Fp)
                : L("副本与基线不一致（规范 {0} / 镜像 {1}，期望 {2}）：可能是游戏更新或外部改动", rep.PrimaryFp, rep.MirrorFp, rec.Fp);
            return rep;
        }

        // Not registered: the baseline can only be established from 'evidence'
        if (pid != null && mid != null)
        {
            if (pid.Value.Sha256 == mid.Value.Sha256)
            {
                if (pid.Value.HasMarkers)
                {
                    rep.State = SlotState.Polluted;
                    rep.Detail = L("两处副本一致但都是产物（含产物标记）—— 不能登记为原版；请用 --adopt-current --yes 或指定 --from 修复");
                }
                else
                {
                    rep.State = SlotState.EstablishAgreement;
                    rep.Detail = L("两处副本一致（{0}），可登记为原版基线", rep.PrimaryFp);
                }
                return rep;
            }
            bool marker = rep.PrimaryHasMarkers || rep.MirrorHasMarkers;
            rep.State = marker ? SlotState.Polluted : SlotState.Drift;
            rep.Detail = marker
                ? L("两处副本不一致且含产物标记（规范 {0} / 镜像 {1}）", rep.PrimaryFp, rep.MirrorFp)
                : L("两处副本不一致（规范 {0} / 镜像 {1}），无法判断谁是原版", rep.PrimaryFp, rep.MirrorFp);
            return rep;
        }
        if (pid != null)
        {
            if (pid.Value.HasMarkers)
            {
                rep.State = SlotState.Polluted;
                rep.Detail = L("只有规范副本 {0}，但它含产物标记（不是原版）", rep.PrimaryFp);
            }
            else
            {
                rep.State = SlotState.EstablishPrimary;
                rep.Detail = L("只有规范副本 {0}（无产物标记），可登记为原版基线", rep.PrimaryFp);
            }
            return rep;
        }
        if (mid != null)
        {
            if (mid.Value.HasMarkers)
            {
                rep.State = SlotState.Polluted;
                rep.Detail = L("只有镜像副本 {0}，但它含产物标记（不是原版）", rep.MirrorFp);
            }
            else
            {
                rep.State = SlotState.EstablishMirror;
                rep.Detail = L("只有镜像副本 {0}（无产物标记），可登记为原版基线", rep.MirrorFp);
            }
            return rep;
        }
        rep.State = SlotState.Missing;
        rep.Detail = L("两处都没有原版备份");
        return rep;
    }

    // ==================== Repair and establishment ====================

    static bool CopyFile(string from, string to)
    {
        try
        {
            // Source and target are the same file: when --from file:<primary path> repairs one side, that side is meant to be kept anyway, so treat it as success
            if (string.Equals(Path.GetFullPath(from), Path.GetFullPath(to), StringComparison.OrdinalIgnoreCase))
                return File.Exists(to);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            Unprotect(to);                        // Backups are read-only (to prevent in-place external rewrite), so clear the attribute before copying
            File.Copy(from, to, true);
            try { File.SetAttributes(to, File.GetAttributes(to) | FileAttributes.ReadOnly); } catch { }
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine(L("  [错误] 复制失败 {0} -> {1}: {2}", from, to, ex.Message));
            return false;
        }
    }

    /// <summary>Backup read-only protection: blocks accidents such as "an editor/script rewrites the original backup in place as a document" (the 2026-10-31 contamination pattern).
    /// Read-only is not a security boundary (admins/attributes can bypass it), but it is enough to make File.Write / File.Copy(overwrite) fail outright.</summary>
    static void Protect(SlotReport rep)
    {
        foreach (var p in new[] { rep.PrimaryPath, rep.MirrorPath })
        {
            try
            {
                if (!File.Exists(p)) continue;
                var at = File.GetAttributes(p);
                if ((at & FileAttributes.ReadOnly) == 0)
                {
                    File.SetAttributes(p, at | FileAttributes.ReadOnly);
                    Console.WriteLine(L("  [提示] {0}: 已设为只读（防原地重写）：{1}", rep.Slot, p));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine(L("  [警告] 设置只读失败 {0}: {1}", p, ex.Message));
            }
        }
    }

    static void Unprotect(string path)
    {
        try { if (File.Exists(path)) File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly); }
        catch { }
    }

    /// <summary>Backup directory hygiene: no stray files left by editors/old deployments (.bak / *.ntlbattle.json / *.orig / *.tmp).
    /// Such files mean "the backup was treated as a writable document" -- the contamination entry the A2 audit identified on 2026-10-31.</summary>
    public static List<string> StrayBackupFiles(string gameRoot)
    {
        var found = new List<string>();
        var roots = new[] { Path.Combine(gameRoot, "backup"), Path.Combine(Paths.NeutraledRoot(gameRoot), "backup") };
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                {
                    var name = Path.GetFileName(f);
                    if (name.Equals("data.win", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.Contains(".bak", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("ntlbattle", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith(".orig", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                        found.Add(f);
                }
            }
            catch { }
        }
        return found;
    }

    /// <summary>Applies the assessment: fills in copies and registers the ledger (only with sufficient evidence). Returns whether it is healthy.
    /// allowLiveFallback: when neither backup exists, whether "live is the original" may establish the baseline (needed on the deploy path, not on the verify path).</summary>
    static bool Apply(string gameRoot, SlotReport rep, bool allowLiveFallback, string origin)
    {
        var ledger = LoadLedger(gameRoot, out var bad);
        if (bad) return false;
        var chapter = rep.Slot;

        void Record(Identity id, string source)
        {
            ledger.Slots.TryGetValue(chapter, out var old);
            var rec = new SlotRecord
            {
                Slot = chapter,
                Rel = rep.Rel,
                Sha256 = id.Sha256,
                Size = id.Size,
                Fp = id.Fp,
                Source = source,
                EstablishedAt = Now(),
                History = old?.History ?? new List<HistoryEntry>(),
            };
            rec.History.Add(new HistoryEntry { Fp = id.Fp, Source = source, At = Now() });
            if (rec.History.Count > 20) rec.History.RemoveRange(0, rec.History.Count - 20);
            ledger.Slots[chapter] = rec;
            SaveLedger(gameRoot, ledger);
            Console.WriteLine(L("  [提示] {0}: 已登记原版基线 {1}（来源：{2}）", chapter, id.Fp, source));
            GameUpdate.SyncVanillaFp(gameRoot, chapter, id.Fp);
        }

        switch (rep.State)
        {
            case SlotState.Ok:
                return true;

            case SlotState.AutoHeal:
            {
                ledger.Slots.TryGetValue(chapter, out var expectRec);
                var expectSha = expectRec?.Sha256 ?? "";
                if (expectSha.Length == 0)
                {
                    Console.WriteLine(L("  [错误] {0}: 基线账本缺少该槽位指纹，无法自愈", chapter));
                    return false;
                }
                var p = Identify(rep.PrimaryPath);
                var m = Identify(rep.MirrorPath);
                var good = p != null && p.Value.Sha256 == expectSha ? p : m;
                if (good == null) return false;
                if (!rep.PrimaryExists || p?.Sha256 != good.Value.Sha256)
                    if (!CopyFile(rep.MirrorPath, rep.PrimaryPath)) return false;
                if (!rep.MirrorExists || m?.Sha256 != good.Value.Sha256)
                    if (!CopyFile(rep.PrimaryPath, rep.MirrorPath)) return false;
                // Re-check after copying
                var np = Identify(rep.PrimaryPath, useCache: false);
                var nm = Identify(rep.MirrorPath, useCache: false);
                if (np == null || nm == null || np.Value.Sha256 != nm.Value.Sha256 || np.Value.Sha256 != good.Value.Sha256)
                {
                    Console.WriteLine(L("  [错误] {0}: 补建副本后校验仍不一致（规范 {1} / 镜像 {2}）", chapter, np?.Fp, nm?.Fp));
                    return false;
                }
                Console.WriteLine(L("  [提示] {0}: 已按基线补建副本（{1}）", chapter, good.Value.Fp));
                return true;
            }

            case SlotState.EstablishAgreement:
                Record(Identify(rep.PrimaryPath)!.Value, "agreement");
                SaveLedger(gameRoot, ledger);
                return true;

            case SlotState.EstablishPrimary:
            {
                var id = Identify(rep.PrimaryPath)!.Value;
                if (!CopyFile(rep.PrimaryPath, rep.MirrorPath)) return false;
                Record(id, origin + ":primary");
                return true;
            }

            case SlotState.EstablishMirror:
            {
                var id = Identify(rep.MirrorPath)!.Value;
                if (!CopyFile(rep.MirrorPath, rep.PrimaryPath)) return false;
                Record(id, origin + ":mirror");
                return true;
            }

            case SlotState.Missing:
            {
                if (!allowLiveFallback) return false;
                var live = Path.Combine(Paths.ChapterDir(gameRoot, chapter), "data.win");
                var lid = Identify(live);
                if (lid == null)
                {
                    Console.WriteLine(L("  [错误] {0}: 两处原版备份都缺失，且找不到 live data.win（{1}）", chapter, live));
                    return false;
                }
                if (lid.Value.HasMarkers)
                {
                    Console.WriteLine(L("  [错误] {0}: 两处原版备份都缺失，而 live 是部署产物（含产物标记）—— 无法凭空重建原版", chapter));
                    Console.WriteLine(L("         修复：用 Steam 校验文件完整性，或用 --repair-backup --from file:<干净的原版 data.win> --yes"));
                    return false;
                }
                if (!CopyFile(live, rep.PrimaryPath)) return false;
                if (!CopyFile(live, rep.MirrorPath)) return false;
                Record(lid.Value, origin + ":live-vanilla");
                return true;
            }

            default:
                return false;
        }
    }

    /// <summary>Called before deployment: ensures backup is a **verified original**, otherwise deployment is aborted.
    /// First registration / rebuilding copies / fixing deploy-state are all done in one pass (idempotent, safe to call repeatedly).</summary>
    public static bool PrepareForDeploy(string gameRoot, string chapter)
    {
        chapter = string.IsNullOrWhiteSpace(chapter) ? "root" : chapter.Trim();
        var rep = Evaluate(gameRoot, chapter);
        if (rep.State == SlotState.Ok) { Protect(rep); return true; }
        if (Apply(gameRoot, rep, allowLiveFallback: true, origin: "deploy"))
        {
            Protect(rep);
            if (rep.State == SlotState.EstablishAgreement)
                Console.WriteLine(L("  [提示] {0}: 两处备份一致，已登记为原版基线（{1}）", chapter, rep.PrimaryFp));
            else if (rep.State is SlotState.EstablishPrimary or SlotState.EstablishMirror)
                Console.WriteLine(L("  [警告] {0}: 首次登记原版基线（只有一侧副本，已复制到另一侧）：{1}", chapter, rep.PrimaryFp));
            else if (rep.State == SlotState.Missing)
                Console.WriteLine(L("  [警告] {0}: 原版备份缺失，已用 live（确认无产物标记）建立两处备份：{1}", chapter, rep.PrimaryFp));
            return true;
        }

        Console.WriteLine(L("  [错误] {0}: 原版备份校验未通过 —— {1}", chapter, rep.Detail));
        Console.WriteLine(L("         规范位置: {0}", rep.PrimaryPath));
        Console.WriteLine(L("         镜像位置: {0}", rep.MirrorPath));
        if (rep.State == SlotState.Polluted || rep.State == SlotState.Drift || rep.State == SlotState.Missing)
        {
            Console.WriteLine(L("         修复：1) --verify-backup 查看全部槽位；2) --repair-backup --from mirror|live|file:<路径> --yes"));
            Console.WriteLine(L("               游戏更新后确认是新原版：--adopt-current --yes"));
        }
        return false;
    }

    /// <summary>After a game update, "adopt live as the new original" -- one of the only entry points that change the original determination (the other is --repair-backup).
    /// Only allows live to be a **marker-free original** (a deployed artifact can never become the original); both old backups are archived wholesale to
    /// Neutraled\backup\history\<label>\{game|neutraled}\<rel>, then both backups <- live, the ledger is rewritten, and a final re-check runs.
    /// Callers: GameUpdate.AdoptCurrent (--adopt-current / update check with --yes).</summary>
    public static bool AdoptLiveAsBaseline(string gameRoot, string chapter, string label)
    {
        chapter = string.IsNullOrWhiteSpace(chapter) ? "root" : chapter.Trim();
        label = string.IsNullOrWhiteSpace(label) ? DateTime.Now.ToString("yyyyMMdd-HHmmss") : label.Trim();
        var live = Paths.ChapterDataWin(gameRoot, chapter);
        if (!File.Exists(live))
        {
            Console.WriteLine(L("  [错误] {0}: 找不到 live data.win，无法采纳（{1}）", chapter, live));
            return false;
        }
        var lid = Identify(live, useCache: false);
        if (lid == null)
        {
            Console.WriteLine(L("  [错误] {0}: live data.win 读取失败，无法采纳（{1}）", chapter, live));
            return false;
        }
        var id = lid.Value;
        if (id.HasMarkers)
        {
            Console.WriteLine(L("  [错误] {0}: live 含产物标记（已部署），拒绝采纳为原版", chapter));
            return false;
        }

        var rep = Evaluate(gameRoot, chapter);
        var rel = rep.Rel;
        var histRoot = Path.Combine(Paths.NeutraledRoot(gameRoot), "backup", GameUpdate.HistoryDirName, label);
        if (!ArchiveBackup(rep.PrimaryPath, Path.Combine(histRoot, "game", rel), chapter)) return false;
        if (!ArchiveBackup(rep.MirrorPath, Path.Combine(histRoot, "neutraled", rel), chapter)) return false;
        if (!CopyFile(live, rep.PrimaryPath)) return false;
        if (!CopyFile(live, rep.MirrorPath)) return false;

        var ledger = LoadLedger(gameRoot, out var bad);
        if (bad) return false;
        ledger.Slots.TryGetValue(chapter, out var oldRec);
        var rec = new SlotRecord
        {
            Slot = chapter,
            Rel = rel,
            Sha256 = id.Sha256,
            Size = id.Size,
            Fp = id.Fp,
            Source = "adopt:" + label,
            EstablishedAt = Now(),
            History = oldRec?.History ?? new List<HistoryEntry>(),
        };
        rec.History.Add(new HistoryEntry { Fp = id.Fp, Source = "adopt:" + label, At = Now() });
        if (rec.History.Count > 20) rec.History.RemoveRange(0, rec.History.Count - 20);
        ledger.Slots[chapter] = rec;
        SaveLedger(gameRoot, ledger);
        Console.WriteLine(L("  [提示] {0}: 已登记原版基线 {1}（来源：{2}）", chapter, id.Fp, "adopt:" + label));
        GameUpdate.SyncVanillaFp(gameRoot, chapter, id.Fp);

        var check = Evaluate(gameRoot, chapter);
        if (check.State != SlotState.Ok)
        {
            Console.WriteLine(L("  [错误] {0}: 采纳后校验未通过：{1}", chapter, check.Detail));
            return false;
        }
        Protect(check);
        return true;
    }

    /// <summary>Archives the old backup before adoption (move, never delete; delete the target first if a same-named one exists).</summary>
    static bool ArchiveBackup(string from, string to, string chapter)
    {
        try
        {
            if (!File.Exists(from)) return true;
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            Unprotect(from);
            if (File.Exists(to)) { Unprotect(to); File.Delete(to); }
            File.Move(from, to);
            Console.WriteLine(L("  [提示] {0}: 旧备份已归档 -> {1}", chapter, to));
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine(L("  [错误] {0}: 归档旧备份失败 {1} -> {2}: {3}", chapter, from, to, ex.Message));
            return false;
        }
    }

    // ==================== CLI: --verify-backup ====================

    public static int VerifyCli(string gameRoot, string chapterArg, bool json = false)
    {
        var slots = ResolveSlots(gameRoot, chapterArg);
        if (slots == null) return 1;
        if (json) return VerifyJson(gameRoot, slots);
        Console.WriteLine(L("===== 原版备份校验（baseline） ====="));
        Console.WriteLine(L("  账本: {0}", LedgerPath(gameRoot)));
        Console.WriteLine(L("  严格校验不修改任何文件；--repair-backup 才会写盘"));
        int bad = 0, unledgered = 0;
        foreach (var chapter in slots)
        {
            var rep = Evaluate(gameRoot, chapter);
            var tag = rep.State switch
            {
                SlotState.Ok => L("[通过]"),
                SlotState.EstablishAgreement or SlotState.EstablishPrimary or SlotState.EstablishMirror => L("[未登记]"),
                SlotState.AutoHeal => L("[可修复]"),
                _ => L("[失败]"),
            };
            var line = "  " + tag + " " + chapter + L(": ");
            switch (rep.State)
            {
                case SlotState.Ok:
                    line += L("原版备份 {0}（规范/镜像/基线一致）", rep.PrimaryFp);
                    break;
                case SlotState.EstablishAgreement:
                    line += L("尚未登记基线，但两处副本一致 {0}（部署时会自动登记）", rep.PrimaryFp);
                    unledgered++;
                    break;
                case SlotState.EstablishPrimary:
                case SlotState.EstablishMirror:
                    line += L("尚未登记基线，只有一侧副本 {0}（部署时会补另一侧）", rep.PrimaryFp == EmptyFp ? rep.MirrorFp : rep.PrimaryFp);
                    unledgered++;
                    break;
                case SlotState.AutoHeal:
                    line += rep.Detail;
                    bad++;
                    break;
                default:
                    line += rep.Detail;
                    bad++;
                    break;
            }
            Console.WriteLine(line);
            if (!rep.IsHealthy && rep.State is not (SlotState.EstablishAgreement or SlotState.EstablishPrimary or SlotState.EstablishMirror))
            {
                Console.WriteLine(L("         规范: {0}", rep.PrimaryPath));
                Console.WriteLine(L("         镜像: {0}", rep.MirrorPath));
                if (rep.ExpectedFp.Length > 0) Console.WriteLine(L("         期望: {0}", rep.ExpectedFp));
            }
        }
        var stray = StrayBackupFiles(gameRoot);
        if (stray.Count > 0)
        {
            Console.WriteLine(L("  [提示] 备份目录里有 {0} 个非原版旁支文件（编辑器/旧部署残留，建议移走或删掉）：", stray.Count));
            foreach (var f in stray) Console.WriteLine("    " + f);
        }
        Console.WriteLine();
        if (bad == 0)
        {
            Console.WriteLine(unledgered > 0
                ? L("结果: 0 个槽位有问题；{0} 个槽位尚未登记基线（部署时会自动登记）", unledgered)
                : L("结果: 全部槽位原版备份健康 ✓"));
            return 0;
        }
        Console.WriteLine(L("结果: {0} 个槽位有问题（见上）—— 部署会在这些槽位上中止，直到修复", bad));
        Console.WriteLine(L("修复: --repair-backup [--chapter X|all] --from mirror|live|file:<路径> --yes"));
        return 3;
    }

    /// <summary>--verify-backup --json / --baseline verify --json: machine-readable result (same source and same verdict as the text output).</summary>
    static int VerifyJson(string gameRoot, List<string> slots)
    {
        var rows = new List<object>();
        int bad = 0, unledgered = 0;
        foreach (var chapter in slots)
        {
            var rep = Evaluate(gameRoot, chapter);
            var healthy = rep.IsHealthy || rep.State is SlotState.EstablishAgreement or SlotState.EstablishPrimary or SlotState.EstablishMirror;
            if (!healthy) bad++;
            if (rep.State is SlotState.EstablishAgreement or SlotState.EstablishPrimary or SlotState.EstablishMirror) unledgered++;
            rows.Add(new
            {
                slot = chapter,
                state = rep.State.ToString(),
                ok = rep.State == SlotState.Ok,
                healthy,
                primaryPath = rep.PrimaryPath,
                mirrorPath = rep.MirrorPath,
                primaryFp = rep.PrimaryFp,
                mirrorFp = rep.MirrorFp,
                expectedFp = rep.ExpectedFp,
                detail = rep.Detail,
            });
        }
        var stray = StrayBackupFiles(gameRoot);
        var payload = new
        {
            schemaVersion = 1,
            ledgerPath = LedgerPath(gameRoot),
            slots = rows,
            strayFiles = stray,
            bad,
            unledgered,
            ok = bad == 0,
        };
        Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }));
        return bad == 0 ? 0 : 3;
    }

    // ==================== CLI: --repair-backup ====================

    public static int RepairCli(string gameRoot, string chapterArg, string from, bool yes)
    {
        var slots = ResolveSlots(gameRoot, chapterArg);
        if (slots == null) return 1;
        if (!yes)
        {
            Console.WriteLine(L("===== 修复原版备份（repair-backup，预演） ====="));
            bool needFix = false;
            foreach (var c in slots)
            {
                var rep = Evaluate(gameRoot, c);
                if (rep.State != SlotState.Ok) needFix = true;
                Console.WriteLine("  " + c + L(": ") + DescribeFix(rep, from));
            }
            // builder-cli-016: previously it exited 1 even when everything was healthy (and hinted "writes need --yes"), so scripts misjudged failures.
            if (!needFix)
            {
                Console.WriteLine(L("结果: 全部备份正常，无需修复（不需要 --yes）"));
                return 0;
            }
            Console.WriteLine(L("需要 --yes 才会写盘（先看 --verify-backup 的报告）"));
            return 1;
        }

        Console.WriteLine(L("===== 修复原版备份（repair-backup） ====="));
        int fixedCount = 0, bad = 0;
        foreach (var chapter in slots)
        {
            var rep = Evaluate(gameRoot, chapter);
            if (rep.State == SlotState.Ok) { Protect(rep); Console.WriteLine(L("  [跳过] {0}: 备份正常，无需修复（已确保只读保护）", chapter)); continue; }
            var ok = RepairOne(gameRoot, rep, from);
            if (ok) { Protect(rep); fixedCount++; Console.WriteLine(L("  [完成] {0}: 已修复原版备份（{1}）", chapter, rep.PrimaryFp)); }
            else { bad++; Console.WriteLine(L("  [错误] {0}: 无法修复 —— {1}", chapter, rep.Detail)); }
        }
        Console.WriteLine(L("结果: {0} 个槽位修复成功，{1} 个仍有问题", fixedCount, bad));
        return bad == 0 ? 0 : 3;
    }

    static string DescribeFix(SlotReport rep, string from)
    {
        var plan = rep.State switch
        {
            SlotState.Ok => L("无需修复"),
            SlotState.AutoHeal => L("从与基线一致的一侧补建另一侧"),
            SlotState.EstablishAgreement or SlotState.EstablishPrimary or SlotState.EstablishMirror => L("登记基线并补齐两处副本"),
            SlotState.Polluted => L("丢弃产物副本，按基线指纹重建（需要可信来源）"),
            SlotState.Drift => L("副本与基线不一致：需人工确认是游戏更新还是被改写"),
            SlotState.Missing => L("两处都缺失：需指定 --from file:<原版 data.win>"),
            _ => rep.Detail,
        };
        return from.Length == 0 ? plan : plan + L("（来源参数：{0}）", from);
    }

    static bool RepairOne(string gameRoot, SlotReport rep, string from)
    {
        var chapter = rep.Slot;
        var ledger = LoadLedger(gameRoot, out var bad);
        if (bad) return false;

        // 1) Restore from the given source (file:<path> / mirror / live)
        string? srcPath = null;
        if (from.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            var p = from[5..].Trim().Trim('"');
            if (File.Exists(p)) srcPath = p;
        }
        else if (from.Equals("mirror", StringComparison.OrdinalIgnoreCase) && rep.MirrorExists) srcPath = rep.MirrorPath;
        else if (from.Equals("live", StringComparison.OrdinalIgnoreCase))
        {
            var live = Path.Combine(Paths.ChapterDir(gameRoot, chapter), "data.win");
            if (File.Exists(live) && !(Identify(live)?.HasMarkers ?? true)) srcPath = live;
        }

        if (srcPath != null)
        {
            var id = Identify(srcPath);
            if (id == null) return false;
            // Whether the source is trusted: with an existing ledger entry => the fingerprint must match; not registered => it must have no artifact markers
            if (ledger.Slots.TryGetValue(chapter, out var rec) && rec.Fp.Length > 0)
            {
                if (id.Value.Sha256 != rec.Sha256)
                {
                    Console.WriteLine(L("  [错误] {0}: 来源 {1} 的指纹 {2} 与基线 {3} 不一致，拒绝覆盖", chapter, srcPath, id.Value.Fp, rec.Fp));
                    return false;
                }
            }
            else if (id.Value.HasMarkers)
            {
                Console.WriteLine(L("  [错误] {0}: 来源 {1} 含产物标记，拒绝登记为原版", chapter, srcPath));
                return false;
            }
            // For slots without a registered baseline, --from mirror|live is a "guess"; when the two copies disagree we must not guess --
            // A wrong guess registers a rewritten copy as the original (the accident prototype). Only an explicit file:<path> counts as evidence.
            if (!ledger.Slots.TryGetValue(chapter, out var known) || known.Fp.Length == 0)
            {
                var isGuess = !from.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
                if (isGuess && rep.PrimaryExists && rep.MirrorExists && !rep.PrimaryFp.Equals(rep.MirrorFp, StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine(L("  [错误] {0}: 两处副本不一致且尚未登记基线，无法判断谁是原版——请用 --from file:<干净的原版 data.win>", chapter));
                    return false;
                }
            }
            if (!CopyFile(srcPath, rep.PrimaryPath)) return false;
            if (!CopyFile(srcPath, rep.MirrorPath)) return false;
            var after = Identify(rep.PrimaryPath, useCache: false);
            if (after == null || after.Value.Sha256 != id.Value.Sha256) return false;
            if (!ledger.Slots.ContainsKey(chapter)) RecordLedger(gameRoot, ledger, chapter, rep.Rel, id.Value, "repair:" + Path.GetFileName(srcPath));
            return true;
        }

        // 2) No source argument: self-heal from the baseline
        if (string.IsNullOrEmpty(from))
        {
            var applied = Apply(gameRoot, rep, allowLiveFallback: false, origin: "repair");
            if (applied) return true;
        }
        return false;
    }

    static void RecordLedger(string gameRoot, Ledger ledger, string chapter, string rel, Identity id, string source)
    {
        ledger.Slots.TryGetValue(chapter, out var old);
        var rec = new SlotRecord
        {
            Slot = chapter, Rel = rel, Sha256 = id.Sha256, Size = id.Size, Fp = id.Fp,
            Source = source, EstablishedAt = Now(), History = old?.History ?? new List<HistoryEntry>(),
        };
        rec.History.Add(new HistoryEntry { Fp = id.Fp, Source = source, At = Now() });
        ledger.Slots[chapter] = rec;
        SaveLedger(gameRoot, ledger);
        GameUpdate.SyncVanillaFp(gameRoot, chapter, id.Fp);
    }

    static List<string>? ResolveSlots(string gameRoot, string chapterArg)
    {
        if (string.IsNullOrWhiteSpace(chapterArg) || chapterArg.Equals("all", StringComparison.OrdinalIgnoreCase))
            return SlotsOf(gameRoot).ToList();
        var c = chapterArg.Trim();
        if (c != "root" && !c.StartsWith("chapter", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine(L("[错误] 章节名无效: {0}（应为 root|chapterN|all）", chapterArg));
            return null;
        }
        return new List<string> { c };
    }
}
