using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>One-click mod install / update (F6) - closing the last mile on the player side.
///
/// Three kinds of input:
///   1) **.ntlmod files** (Neutraled's own package format, i.e. a zip)
///   2) **zip files** (the usual mod archive)
///   3) **a directory** (an already-extracted mod)
///
/// Install flow:
///   1) Identify the mod root directory (the level that contains mod.json)
///   2) Read id / name / author / version
///   3) Check whether it is already installed -> if so treat it as an "update" and back up the old version
///   4) Copy to mods/<name>/<author>/<chapter>/
///   5) Write install.json (recording the source, time and version) for update checks
///
/// Update check:
///   --mod-updates   compare the local install.json against the remote manifest
/// </summary>
public static class ModInstall
{
    public sealed class Installed
    {
        public string Id = "";
        public string Name = "";
        public string Author = "";
        public string Version = "";
        public string Source = "";      // Source URL or file path
        public string InstalledAt = "";
        public string Dir = "";
    }

    /// <summary>Install or update one mod package</summary>
    public static int Install(string gameRoot, string packagePath, bool force = false)
    {
        if (PackageRouter.RejectWorkspaceMarker(packagePath)) return 3;
        var ntlRoot = Paths.NeutraledRoot(gameRoot);
        var modsRoot = Path.Combine(ntlRoot, "mods");

        Console.WriteLine(L("===== mod 安装 ====="));
        Console.WriteLine(L("  包: {0}", packagePath));

        string stageDir;

        // ---------- 1) Extract to a temporary directory ----------
        try
        {
            stageDir = Path.Combine(Path.GetTempPath(), "ntl-install-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(stageDir);

            if (Directory.Exists(packagePath))
            {
                // Already a directory -> copy it directly
                CopyDir(packagePath, stageDir);
            }
            else if (File.Exists(packagePath))
            {
                ZipFile.ExtractToDirectory(packagePath, stageDir, true);
            }
            else { Console.WriteLine(L("[错误] 找不到包")); return 1; }
        }
        catch (Exception ex) { Console.WriteLine(L("[错误] 解压失败: {0}", ex.Message)); return 1; }

        try
        {
            // ---------- 2) Locate mod.json ----------
            var modJson = FindFile(stageDir, "mod.json");
            if (modJson == null)
            {
                Console.WriteLine(L("[错误] 包里没有 mod.json（不是有效的 Neutraled/Kristal mod）"));
                return 1;
            }
            var modRoot = Path.GetDirectoryName(modJson)!;
            if (PackageRouter.RejectWorkspaceMarker(modRoot)) return 3;
            Console.WriteLine(L("  mod 根目录: {0}", Path.GetRelativePath(stageDir, modRoot)));

            // ---------- 3) Read the metadata ----------
            string id = Path.GetFileName(modRoot), name = id, author = "unknown", version = "1.0.0";
            string chapterHint = "";   // The chapter field of mod.json (a hint for the leaf name); see the target-directory derivation below
            try
            {
                var doc = JsonDocument.Parse(File.ReadAllText(modJson),
                    new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                var r = doc.RootElement;
                if (r.TryGetProperty("id", out var a)) id = a.GetString() ?? id;
                if (r.TryGetProperty("name", out var b)) name = b.GetString() ?? name;
                if (r.TryGetProperty("author", out var c)) author = c.GetString() ?? author;
                if (r.TryGetProperty("authors", out var c2) && c2.ValueKind == JsonValueKind.Array && c2.GetArrayLength() > 0)
                    author = c2[0].GetString() ?? author;
                if (r.TryGetProperty("version", out var d)) version = d.GetString() ?? version;
                if (r.TryGetProperty("chapter", out var e))
                    chapterHint = (e.ValueKind == JsonValueKind.Number) ? ("chapter" + e.GetRawText()) : (e.GetString() ?? "");
            }
            catch { }

            Console.WriteLine(L("  名称: {0}  作者: {1}  版本: {2}  id: {3}", name, author, version, id));

            // ---------- 4) Target directory ----------
            // ★ Fixed 2026-11-05 (B6): the directory name must use the **mod id**, not the display name.
            // The convention is mods/<id>/<author>/<leaf>/mod.json (manual installs, --import-mod and MER-generated mods all follow it).
            // Using the display name creates mods/<display name>/... alongside the existing mods/<id>/... -> the same id is scanned twice
            // (--mod-list emits two rows, and the deduplication at Mods.cs:493-500 drops one of them in enumeration order), so the deployed result depends on directory-name
            // ordering rather than on version; in practice this dropped the "new version with roomPatches" and the output silently regressed to the old one (walk-through:
            // after first installing into mods\Neutraled Battle\..., the output width regressed from 328 to 320).
            var dirKey = string.IsNullOrWhiteSpace(id) ? name : id;
            var safeName = Sanitize(dirKey);
            var safeAuthor = Sanitize(author);
            // ★ Fixed 2026-09-26 (B2): the code used to write straight into mods/<name>/<author>/ (**with no leaf level**), while the scanner
            // Mods.cs:300-329 only recognizes mods/<mod>/<author>/<leaf>/mod.json (Mods.cs:454-456: the leaf must be
            // root or chapterN) -> an installed mod had zero candidates and zero warnings and silently entered no output (the native entry point
            // documented in docs/PIPELINE.md was effectively a no-op). The leaf comes from, in order: the package file-name hint (--pack defaults to <mod>-chapterN.ntlmod,
            // with the same regex as Mods.cs:287) -> the chapter field of mod.json -> fall back to root with a loud warning.
            var leaf = "";
            var pkgBase = Path.GetFileNameWithoutExtension(packagePath);
            var mLeaf = System.Text.RegularExpressions.Regex.Match(pkgBase,
                @"(?:^|[_-])(chapter\d|root)(?:$|[_-])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (mLeaf.Success) leaf = mLeaf.Groups[1].Value.ToLowerInvariant();
            if (leaf == "" && chapterHint != "")
            {
                var _ch = chapterHint.Trim().ToLowerInvariant();
                if (System.Text.RegularExpressions.Regex.IsMatch(_ch, @"^\d+$")) _ch = "chapter" + _ch;
                if (System.Text.RegularExpressions.Regex.IsMatch(_ch, @"^(chapter\d+|root)$")) leaf = _ch;
            }
            if (leaf == "")
            {
                leaf = "root";
                Console.WriteLine(L("  [警告] 包名与 mod.json 都没有章节提示（chapterN / root）。"));
                Console.WriteLine(L("          已按 root 目标安装 —— 章节 mod 请把包改名成 <名字>-chapterN.ntlmod，"));
                Console.WriteLine(L("          或在 mod.json 里加 \"chapter\": \"chapterN\"，否则它不会进入对应章节产物。"));
            }
            Console.WriteLine(L("  部署目标（叶子）: {0}", leaf));

            // Detect whether it is already installed (by id)
            var existing = FindInstalled(ntlRoot).FirstOrDefault(x => x.Id == id);

            // ★ 2026-11-05: when updating an existing mod, **install it back into its original location**; do not create another directory from the id/name.
            // Otherwise a manually installed mod (with an author-chosen directory name) becomes two copies after one --mod-install update,
            // and the deduplication at Mods.cs:493-505 drops one of them in enumeration order -> the user sees "the update had no effect".
            string targetRoot;
            if (existing != null && !string.IsNullOrEmpty(existing.Dir))
            {
                var existingLeaf = Path.GetFileName(existing.Dir.TrimEnd('\\', '/'));
                var existingModRoot = Path.GetDirectoryName(existing.Dir.TrimEnd('\\', '/'));
                targetRoot = (existingModRoot != null && existingLeaf == leaf)
                    ? existing.Dir
                    : (existingModRoot != null ? Path.Combine(existingModRoot, leaf) : Path.Combine(modsRoot, safeName, safeAuthor, leaf));
                Console.WriteLine(L("  更新已有安装: {0}", targetRoot));
            }
            else
            {
                targetRoot = Path.Combine(modsRoot, safeName, safeAuthor, leaf);
            }
            if (PackageRouter.HasWorkspaceAncestor(targetRoot, modsRoot))
            {
                Console.Error.WriteLine(PackageRouter.ReasonText("workspace_manifest"));
                return 3;
            }
            if (existing != null && !force)
            {
                Console.WriteLine(L("  已安装（版本 {0}）→ 将更新到 {1}", existing.Version, version));
                // Back up the old version
                try
                {
                    var bakDir = Path.Combine(ntlRoot, ".mod-backup", safeName + "-" + existing.Version);
                    if (Directory.Exists(Path.Combine(modsRoot, safeName)) && !Directory.Exists(bakDir))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(bakDir)!);
                        CopyDir(Path.Combine(modsRoot, safeName), bakDir);
                        Console.WriteLine(L("  旧版本已备份: {0}", bakDir));
                    }
                }
                catch (Exception ex) { Console.WriteLine(L("  [警告] 备份失败: {0}", ex.Message)); }
            }

            // ---------- 5) Copy ----------
            Directory.CreateDirectory(targetRoot);
            CopyDir(modRoot, targetRoot);
            Console.WriteLine(L("  已安装到: {0}", targetRoot));

            // ---------- 6) Write the install record ----------
            var rec = new JsonObject
            {
                ["id"] = id,
                ["name"] = name,
                ["author"] = author,
                ["version"] = version,
                ["source"] = packagePath,
                ["installedAt"] = DateTime.Now.ToString("s"),
                ["dir"] = targetRoot
            };
            File.WriteAllText(Path.Combine(targetRoot, "install.json"),
                rec.ToJsonString(new JsonSerializerOptions(Paths.Json) { WriteIndented = true }));

            Console.WriteLine();
            Console.WriteLine(L("  ✅ 安装完成"));
            Console.WriteLine(L("  下一步: 运行 launch.ps1 部署并启动（默认 root；-Chapter chapter1 指定章节）"));
            return 0;
        }
        finally
        {
            try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true); } catch { }
        }
    }

    /// <summary>List the installed mods (with version information)</summary>
    public static List<Installed> FindInstalled(string ntlRoot)
    {
        var list = new List<Installed>();
        var modsRoot = Path.Combine(ntlRoot, "mods");
        if (!Directory.Exists(modsRoot)) return list;

        foreach (var rec in Directory.GetFiles(modsRoot, "install.json", SearchOption.AllDirectories))
        {
            try
            {
                if (PackageRouter.HasWorkspaceAncestor(Path.GetDirectoryName(rec)!, modsRoot)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(rec));
                var r = doc.RootElement;
                list.Add(new Installed
                {
                    Id = r.TryGetProperty("id", out var a) ? (a.GetString() ?? "") : "",
                    Name = r.TryGetProperty("name", out var b) ? (b.GetString() ?? "") : "",
                    Author = r.TryGetProperty("author", out var c) ? (c.GetString() ?? "") : "",
                    Version = r.TryGetProperty("version", out var d) ? (d.GetString() ?? "") : "",
                    Source = r.TryGetProperty("source", out var e) ? (e.GetString() ?? "") : "",
                    InstalledAt = r.TryGetProperty("installedAt", out var f) ? (f.GetString() ?? "") : "",
                    Dir = Path.GetDirectoryName(rec) ?? ""
                });
            }
            catch { }
        }

        // Also scan mods that have no install.json (installed by hand)
        foreach (var mj in Directory.GetFiles(modsRoot, "mod.json", SearchOption.AllDirectories))
        {
            var dir = Path.GetDirectoryName(mj)!;
            if (File.Exists(Path.Combine(dir, "install.json")) || PackageRouter.HasWorkspaceAncestor(dir, modsRoot)) continue;
            try
            {
                var doc = JsonDocument.Parse(File.ReadAllText(mj),
                    new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                var r = doc.RootElement;
                list.Add(new Installed
                {
                    Id = r.TryGetProperty("id", out var a) ? (a.GetString() ?? "") : "",
                    Name = r.TryGetProperty("name", out var b) ? (b.GetString() ?? Path.GetFileName(dir)) : "",
                    Version = r.TryGetProperty("version", out var d) ? (d.GetString() ?? "?") : "?",
                    Source = L("（手动放置）"),
                    Dir = dir
                });
            }
            catch { }
        }

        return list;
    }

    public static void ListInstalled(string gameRoot)
    {
        // C4 P1-13: "installed mods" must be the **same result** as the deploy scan.
        // The old implementation recursively found every mod.json (Directory.GetFiles(..., AllDirectories)) and counted
        // nested subdirectories such as mods/kanacole/unknown/chapter1/kristal/mod.json as separate mods (72), while the
        // deploy scan only accepted the leaf rule (root / chapterN, 71) -- two numbers that disagreed on the same machine,
        // and users thought "a mod shown in the list was not deployed". It now goes through ModScanner (the single implementation of the rule).
        var modsRoot = Path.Combine(Paths.NeutraledRoot(gameRoot), "mods");
        var list = ModScanner.ReadAll(modsRoot);
        Console.WriteLine(L("===== 已安装的 mod（与部署扫描同源）====="));
        if (list.Count == 0) { Console.WriteLine(L("  （无）")); return; }
        foreach (var m in list)
        {
            var flag = m.Enabled ? " " : L("禁用");
            Console.WriteLine($"  {m.Name,-24} v{m.Version,-10} {m.Author,-14} {m.Chapter,-10} {flag}");
        }
        Console.WriteLine();
        Console.WriteLine(L("  共 {0} 个（启用 {1} 个）", list.Count, list.Count(x => x.Enabled)));
    }

    // ---------- Helpers ----------
    private static string Sanitize(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        var t = new string(s.Where(c => !bad.Contains(c)).ToArray()).Trim();
        return t.Length == 0 ? "unknown" : t;
    }

    private static string? FindFile(string dir, string name)
    {
        var direct = Path.Combine(dir, name);
        if (File.Exists(direct)) return direct;
        foreach (var f in Directory.GetFiles(dir, name, SearchOption.AllDirectories)) return f;
        return null;
    }

    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src))
        {
            try { File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true); } catch { }
        }
        foreach (var d in Directory.GetDirectories(src))
            CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
    }
}
