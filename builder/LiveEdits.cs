using System.Text.Json;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>live file protection (invariant I5: external modifications are not lost).
///
/// Deploy / cache apply / --restore-chapter all overwrite <gameRoot>\data.win and chapterN_windows\data.win.
/// If the current live is neither "the product fingerprint recorded by the last deploy" nor "the vanilla fingerprint in the baseline ledger", it means it was
/// externally modified after the last deploy (typical: the player edited the live product directly with a map editor, or manually replaced data.win):
/// before overwriting, archive it to Neutraled\live-edits\&lt;slot&gt;\&lt;timestamp&gt;-&lt;sha16&gt;.win (+ .json metadata),
/// so "one deploy wipes the player's changes" is no longer a silent loss (A3 audit: --launch hitting the cache implicitly writes live).
///
/// Archiving failure does not block deployment (safe direction: do not stall startup because the backup directory is unwritable), but it prints loudly.
/// The same content is archived only once (deduplicated by sha16), so repeated --force does not fill the disk.</summary>
public static class LiveEdits
{
    public const string DirName = "live-edits";

    /// <summary>Called before overwriting live: archive it when live does not match the record. Returns whether archiving actually happened.</summary>
    public static bool ArchiveIfEdited(string gameRoot, string chapter, string liveWin, string reason)
    {
        try
        {
            if (!File.Exists(liveWin)) return false;
            var idn = Baseline.Identify(liveWin);
            if (idn == null) return false;
            var id = idn.Value;

            var st = GameUpdate.Load(gameRoot);
            var rec = st.Slots.FirstOrDefault(x => string.Equals(x.Slot, chapter, StringComparison.OrdinalIgnoreCase));
            var expectedProduct = rec?.ProductFp ?? "";
            var expectedVanilla = Baseline.TryGetFp(gameRoot, chapter) ?? rec?.VanillaFp ?? "";
            // No expected value at all (first deploy on a fresh install): cannot tell "who changed it", so do not archive.
            if (expectedProduct.Length == 0 && expectedVanilla.Length == 0) return false;
            // Normal case: live == last deploy's product / live == vanilla baseline ⇒ overwriting loses nothing.
            if (string.Equals(id.Fp, expectedProduct, StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(id.Fp, expectedVanilla, StringComparison.OrdinalIgnoreCase)) return false;

            var dir = Path.Combine(Paths.NeutraledRoot(gameRoot), DirName, chapter);
            var shortSha = id.Sha256.Length >= 16 ? id.Sha256[..16] : id.Sha256;
            if (Directory.Exists(dir) && Directory.GetFiles(dir, "*-" + shortSha + ".win").Length > 0) return false;
            Directory.CreateDirectory(dir);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var dst = Path.Combine(dir, stamp + "-" + shortSha + ".win");
            File.Copy(liveWin, dst, false);

            var meta = new
            {
                slot = chapter,
                fp = id.Fp,
                sha256 = id.Sha256,
                size = id.Size,
                hasProductMarkers = id.HasMarkers,
                mtimeUtc = File.GetLastWriteTimeUtc(liveWin).ToString("o"),
                archivedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                reason,
                expectedProductFp = expectedProduct,
                expectedVanillaFp = expectedVanilla,
                livePath = liveWin
            };
            Paths.SafeWrite(dst + ".json", JsonSerializer.Serialize(meta, new JsonSerializerOptions(Paths.Json) { WriteIndented = true }));
            Console.WriteLine(L("  [归档] {0}: 游戏文件在上次部署后被修改（{1}）→ 已保存 {2}", chapter, id.Fp, dst));
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine(L("  [警告] 归档 live 修改失败（不阻断，继续 {0}）: {1}", reason, ex.Message));
            return false;
        }
    }
}
