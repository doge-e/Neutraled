using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

// The plugin contracts (PluginPermissions / PluginStates / PluginManifest / INeutraledPlugin / IPluginContext /
// PluginHooks / IHookDeclaringPlugin / PluginBase) live **only** in sdk\Neutraled.PluginSdk\Contract.cs,
// which builder\Neutraled.Builder.csproj links and compiles into the main program via <Compile Include ... Link>.
// Both assemblies share the same name (ntl-builder) → at runtime, TypeRefs inside plugin DLLs are resolved by PluginHost's Resolving hook
// back to the single copy of the type in the main program, so there is only one INeutraledPlugin.
// This file keeps only host-side logic: scanning / enable-disable / install / printing.

/// <summary>The result of one plugins/* scan.</summary>
public sealed class PluginEntry
{
    public string Id { get; set; } = "";
    public string Dir { get; set; } = "";
    /// <summary>See PluginStates.</summary>
    public string State { get; set; } = "";
    public PluginManifest? Manifest { get; set; }
    /// <summary>Human-readable list of problems (does not abort the scan; printed by --plugin-list / --plugin-info).</summary>
    public List<string> Diagnostics { get; set; } = new();

    /// <summary>Whether it is in the enabled state (true only when State == enabled).</summary>
    public bool IsEnabled => string.Equals(State, PluginStates.Enabled, StringComparison.Ordinal);
}

/// <summary>C# DLL plugin system (the Plugins half of SPEC §3.5).
///
/// Directory layout: &lt;game root&gt;/Neutraled/plugins/&lt;id&gt;/plugin.json (+ the plugin's own dll and data)
///   · Only first-level subdirectories are recognized; one manifest per directory;
///   · Enable state = the manifest's "enabled" field (read-modify-write, default true);
///   · Deleting/overwriting is allowed only inside the plugins root (prefix check + id whitelist + archive entry path whitelist).
///
/// Lessons learned the hard way (these are scars, not design purism):
///   1) A manifest id that differs from the directory name is an entry point for directory traversal/cloning (Enable would write into someone else's directory),
///      so they must match **before any write**; on mismatch everything is rejected with the reason explained.
///   2) Archive entries must be path-checked one by one (absolute path / .. / drive letter / reserved name / trailing space or dot),
///      otherwise a single ../.. writes files outside Neutraled (such entries are very common in zips).
///   3) Writing plugin.json must always be a **read-modify-write** (JsonNode preserves unknown keys as-is),
///      otherwise config keys added by the plugin author are silently wiped on enable/disable.</summary>
public static class Plugins
{
    /// <summary>Plugin root directory (Neutraled/plugins).</summary>
    public static string Root(string gameRoot) => Paths.PluginsRoot(gameRoot);

    /// <summary>Shared serialization options for writing manifests / enable state (indented + non-ASCII unescaped, same convention as config.json).</summary>
    private static readonly JsonSerializerOptions ManifestJson = new(Paths.Json) { WriteIndented = true };

    /// <summary>Windows reserved device names (used as file/directory names, they are truncated or rejected by the system).</summary>
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>Path comparison mode: case-insensitive on Windows, case-sensitive elsewhere (via Platform.IsWindows; business code does not test the OS).</summary>
    private static StringComparison PathCmp =>
        Platform.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // ---------------------------------------------------------------- Scanning

    /// <summary>Scan plugins/* (one manifest per first-level subdirectory); a missing directory yields an empty list (no throw, no directory creation).</summary>
    public static List<PluginEntry> List(string gameRoot)
    {
        var list = new List<PluginEntry>();
        var root = Root(gameRoot);
        if (!Directory.Exists(root)) return list;

        foreach (var dir in Directory.GetDirectories(root)
                     .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
        {
            var dirName = Path.GetFileName(dir);
            var manifestPath = Path.Combine(dir, "plugin.json");
            if (!File.Exists(manifestPath))
            {
                // No manifest: register as a "local plugin" only if DLLs are present (a pure data directory is not a plugin, to avoid noise)
                if (Directory.GetFiles(dir, "*.dll", SearchOption.TopDirectoryOnly).Length == 0) continue;
                list.Add(new PluginEntry
                {
                    Id = dirName,
                    Dir = dir,
                    State = PluginStates.LocalOnly,
                    Diagnostics = { L("[插件] 目录里没有 plugin.json，只有 DLL —— 仅本地可见，不会被加载") }
                });
                continue;
            }
            list.Add(ReadEntry(root, dir, dirName, manifestPath));
        }
        return list;
    }

    /// <summary>Read the entry for one plugin directory (a broken manifest still returns an entry with State=broken + Diagnostics explaining why).</summary>
    private static PluginEntry ReadEntry(string pluginsRoot, string dir, string dirName, string manifestPath)
    {
        // Build the entry as broken first: every fatal branch below returns immediately, and anything that makes it all the way must be switched back to a loadable state in CheckEntry.
        var e = new PluginEntry { Id = dirName, Dir = dir, State = PluginStates.Broken };

        var m = ReadManifest(manifestPath, out var perr);
        if (m == null)
        {
            e.Diagnostics.Add(L("清单解析失败: {0}", perr));
            return e;
        }
        e.Manifest = m;

        // The directory name itself must be a valid id (Install only creates valid directories; invalid = manually edited → mark broken immediately)
        if (!IsSafeId(dirName, out var whyDir))
        {
            e.Diagnostics.Add(L("目录名不合法: {0}", whyDir));
            return e;
        }

        if (string.IsNullOrWhiteSpace(m.Id))
        {
            e.Diagnostics.Add(L("清单 id 为空，已用目录名当 id"));
            m.Id = dirName;
        }
        var id = m.Id.Trim();
        e.Id = id;
        if (!IsSafeId(id, out var whyId))
        {
            e.Diagnostics.Add(L("清单 id 不合法: {0}", whyId));
            return e;
        }
        if (!string.Equals(id, dirName, PathCmp))
        {
            e.Diagnostics.Add(L("清单 id 与目录名不一致: 目录 {0}，清单 {1}（拒绝启用/禁用，防目录穿越）", dirName, id));
            return e;
        }

        var minBroken = false;
        if (!CheckMinBuilder(m, out var verNote))
        {
            e.Diagnostics.Add(verNote);
            e.State = PluginStates.Broken;          // Insufficient version = guaranteed load failure; mark broken immediately
            minBroken = true;
        }

        CheckPermissions(m, e);
        CheckEntry(m, dir, e, minBroken);

        // Dependencies are only recorded as diagnostics; the real decision happens in PluginHost.Load -- only then is it known "who actually loaded successfully"
        // (a manifest existing ≠ the plugin loads successfully; load order still relies on topological sorting)
        foreach (var req in m.Requires)
        {
            var dep = (req ?? "").Trim();
            if (dep.Length == 0) continue;
            var depDir = Path.Combine(pluginsRoot, dep);
            if (!Directory.Exists(depDir)) e.Diagnostics.Add(L("依赖的插件不存在: {0}", dep));
            else if (!ReadEnabledFlag(Path.Combine(depDir, "plugin.json"))) e.Diagnostics.Add(L("依赖的插件已禁用: {0}", dep));
        }

        if (e.State == PluginStates.Broken) return e;                       // Already marked broken: do not let the code below overwrite that
        if (!ReadEnabledFlag(manifestPath)) { e.State = PluginStates.Disabled; return e; }
        if (e.State != PluginStates.Installed) e.State = PluginStates.Enabled;
        return e;
    }

    /// <summary>Entry assembly check: the path must be inside the plugin directory and the file must exist.</summary>
    private static void CheckEntry(PluginManifest m, string dir, PluginEntry e, bool minBroken)
    {
        if (string.IsNullOrWhiteSpace(m.Entry))
        {
            e.Diagnostics.Add(L("清单没有 entry（无法加载）"));
            e.State = PluginStates.Broken;
            return;
        }
        var rel = m.Entry.Trim().Replace('\\', '/');
        if (!IsSafeEntry(rel, out var why))
        {
            e.Diagnostics.Add(L("入口路径不合法（越出插件目录）: {0}", m.Entry));
            e.State = PluginStates.Broken;
            return;
        }
        var full = Path.GetFullPath(Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar)));
        if (!IsUnder(Path.GetFullPath(dir), full) || !File.Exists(full))
        {
            e.Diagnostics.Add(L("入口程序集缺失: {0}", m.Entry));
            e.State = PluginStates.Installed;
            return;
        }

        // Entry file present = loadable: switch the "default broken" back to a loadable state; enabled/disabled is decided by the enabled field (see the end of ReadEntry).
        // Keep broken only when the minimum version is not satisfied (minBroken) -- that case is guaranteed to fail loading.
        if (!minBroken) e.State = PluginStates.Enabled;
    }

    /// <summary>Minimum builder version check (Paths.ApiVersion). Returns false = not satisfied (broken).</summary>
    private static bool CheckMinBuilder(PluginManifest m, out string note)
    {
        note = "";
        if (string.IsNullOrWhiteSpace(m.MinBuilder)) return true;
        var need = m.MinBuilder.Trim();
        var have = Paths.ApiVersion();
        if (CompareVersion(have, need) >= 0) return true;
        note = L("最低 builder 版本 {0}，当前 {1} —— 需要升级 Neutraled", need, have);
        return false;
    }

    /// <summary>Lenient version comparison: compare numerically when both parse as Version, otherwise compare ordinal strings (never misjudge just because the format is odd).</summary>
    private static int CompareVersion(string a, string b)
    {
        if (Version.TryParse(a, out var va) && Version.TryParse(b, out var vb)) return va.CompareTo(vb);
        return string.CompareOrdinal(a, b);
    }

    /// <summary>Unknown permissions only produce a warning (plugins may define their own namespaces).</summary>
    private static void CheckPermissions(PluginManifest m, PluginEntry e)
    {
        foreach (var p in m.Permissions)
        {
            var t = (p ?? "").Trim();
            if (t.Length == 0 || t == "*") continue;
            if (!PluginPermissions.All.Contains(t, StringComparer.OrdinalIgnoreCase))
                e.Diagnostics.Add(L("未知权限: {0}", t));
        }
    }

    // ---------------------------------------------------------------- Enable / disable

    /// <summary>Enable a plugin (writes enabled=true to plugin.json). Returns 0 success / 1 failure / 2 rejected (invalid id or id does not match the directory).</summary>
    public static int Enable(string gameRoot, string id) => SetEnabled(gameRoot, id, true);

    /// <summary>Disable a plugin (writes enabled=false to plugin.json). Return codes are the same as Enable.</summary>
    public static int Disable(string gameRoot, string id) => SetEnabled(gameRoot, id, false);

    private static int SetEnabled(string gameRoot, string id, bool enabled)
    {
        var dir = ResolveDir(gameRoot, id, out var err);
        if (dir == null) { Paths.Log(err); return 2; }

        var manifestPath = Path.Combine(dir, "plugin.json");
        if (!File.Exists(manifestPath)) { Paths.Log(L("[错误] 找不到插件清单: {0}", manifestPath)); return 1; }

        // ★ Before writing, verify "manifest id == directory name": on mismatch this write could land in someone else's directory (directory traversal/cloning)
        var m = ReadManifest(manifestPath, out var perr);
        if (m == null) { Paths.Log(L("[错误] 插件清单解析失败: {0}", perr)); return 1; }
        var declared = (m.Id ?? "").Trim();
        var dirName = Path.GetFileName(dir);
        if (declared.Length > 0 && !string.Equals(declared, dirName, PathCmp))
        {
            Paths.Log(L("[错误] 清单 id 与目录名不一致: 目录 {0}，清单 {1}（拒绝写入，防目录穿越）", dirName, declared));
            return 2;
        }

        JsonObject obj;
        try
        {
            obj = JsonNode.Parse(File.ReadAllText(manifestPath)) as JsonObject ?? new JsonObject();
        }
        catch (Exception ex) { Paths.Log(L("[错误] 插件清单解析失败: {0}", ex.Message)); return 1; }

        obj["enabled"] = enabled;   // Read-modify-write: keys owned by the plugin author are preserved as-is
        try { Paths.SafeWrite(manifestPath, obj.ToJsonString(ManifestJson)); }
        catch (Exception ex) { Paths.Log(L("[错误] 写 plugin.json 失败: {0}", ex.Message)); return 1; }

        Paths.Log(enabled ? L("[插件] 已启用 {0}", id) : L("[插件] 已禁用 {0}", id));
        return 0;
    }

    /// <summary>Read the manifest's enabled field (default true; a broken manifest or a missing key also counts as true, matching gui/MainForm.cs's treatment of mod.json).</summary>
    internal static bool ReadEnabledFlag(string manifestPath)
    {
        try
        {
            if (!File.Exists(manifestPath)) return true;
            var node = JsonNode.Parse(File.ReadAllText(manifestPath));
            var v = node?["enabled"];
            if (v == null) return true;
            try { return v.GetValue<bool>(); } catch { }
            var s = v.ToString();
            return !s.Equals("false", StringComparison.OrdinalIgnoreCase) && s != "0";
        }
        catch { return true; }
    }

    // ---------------------------------------------------------------- Info

    /// <summary>Print all information about one plugin. Returns 0 found / 1 not found / 2 rejected (invalid id).</summary>
    public static int Info(string gameRoot, string id)
    {
        var dir = ResolveDir(gameRoot, id, out var err);
        if (dir == null) { Paths.Log(err); return 2; }

        var e = List(gameRoot).FirstOrDefault(x => string.Equals(x.Id, id, PathCmp));
        if (e == null) { Paths.Log(L("[错误] 找不到插件: {0}", id)); return 1; }

        Paths.Log(L("===== 插件: {0} =====", e.Id));
        Paths.Log(L("  状态: {0}", e.State));
        Paths.Log(L("  目录: {0}", e.Dir));
        var m = e.Manifest;
        if (m == null) { PrintDiagnostics(e); return 0; }

        Paths.Log(L("  名称: {0}", Str(m.Name)));
        Paths.Log(L("  版本: {0}", Str(m.Version)));
        Paths.Log(L("  作者: {0}", Str(m.Author)));
        Paths.Log(L("  描述: {0}", Str(m.Description)));
        Paths.Log(L("  入口: {0}", Str(m.Entry)));
        Paths.Log(L("  类型: {0}", string.IsNullOrWhiteSpace(m.Type) ? L("（自动探测）") : m.Type));
        Paths.Log(L("  权限: {0}", m.Permissions.Count == 0 ? L("（无）") : string.Join(", ", m.Permissions)));
        Paths.Log(L("  依赖: {0}", m.Requires.Count == 0 ? L("（无）") : string.Join(", ", m.Requires)));
        Paths.Log(L("  冲突: {0}", m.Conflicts.Count == 0 ? L("（无）") : string.Join(", ", m.Conflicts)));
        if (!string.IsNullOrWhiteSpace(m.MinBuilder)) Paths.Log(L("  最低 builder: {0}", m.MinBuilder.Trim()));
        PrintDiagnostics(e);
        return 0;
    }

    private static void PrintDiagnostics(PluginEntry e)
    {
        if (e.Diagnostics.Count == 0) return;
        Paths.Log(L("  诊断:"));
        foreach (var d in e.Diagnostics) Paths.Log(L("    - {0}", d));
    }

    private static string Str(string? s) => string.IsNullOrWhiteSpace(s) ? L("（无）") : s.Trim();

    // ---------------------------------------------------------------- Install / remove

    /// <summary>Install a plugin from a directory or archive (.ntlplugin / .zip / 7z / rar, handled by SharpCompress).
    /// Returns 0 success / 1 failure / 2 already exists and --force is required.</summary>
    public static int Install(string gameRoot, string pathOrZip, bool force = false)
    {
        var root = Root(gameRoot);
        Directory.CreateDirectory(root);
        Paths.Log(L("===== 插件安装 ====="));
        Paths.Log(L("  来源: {0}", pathOrZip));

        if (!Directory.Exists(pathOrZip) && !File.Exists(pathOrZip))
        {
            Paths.Log(L("[错误] 找不到: {0}", pathOrZip));
            return 1;
        }

        var stage = Path.Combine(Paths.NeutraledRoot(gameRoot), ".tmp", "plugin-" + Guid.NewGuid().ToString("N")[..8]);
        var staged = false;
        try
        {
            string srcDir;
            if (Directory.Exists(pathOrZip)) srcDir = Path.GetFullPath(pathOrZip);
            else
            {
                Directory.CreateDirectory(stage);
                staged = true;
                var n = ExtractSafe(pathOrZip, stage);
                if (n < 0) return 1;
                Paths.Log(L("  已解压 {0} 个文件", n));
                srcDir = stage;
            }

            var manifestPath = FindManifest(srcDir);
            if (manifestPath == null)
            {
                Paths.Log(L("[错误] 包里没有 plugin.json（不是有效的 Neutraled 插件包）"));
                return 1;
            }
            var srcRoot = Path.GetFullPath(Path.GetDirectoryName(manifestPath)!);

            var m = ReadManifest(manifestPath, out var perr);
            if (m == null) { Paths.Log(L("[错误] 插件清单无效: {0}", perr)); return 1; }

            var id = (m.Id ?? "").Trim();
            if (id.Length == 0)
            {
                var pkgName = Path.GetFileNameWithoutExtension(pathOrZip.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                id = Mods.Sanitize(pkgName);
                Paths.Log(L("清单 id 为空，已用目录名当 id"));
            }
            if (!IsSafeId(id, out var whyId))
            {
                Paths.Log(L("[错误] 插件 id 不合法: {0}（{1}）", id, whyId));
                return 1;
            }

            var target = Path.GetFullPath(Path.Combine(root, id));
            if (!IsUnder(Path.GetFullPath(root), target))
            {
                Paths.Log(L("[错误] 插件目录越出 plugins 根，已拒绝: {0}", target));
                return 2;
            }
            if (string.Equals(srcRoot, target, PathCmp) || IsUnder(srcRoot, target))
            {
                Paths.Log(L("[错误] 源目录与目标相同或嵌套，已拒绝: {0}", srcRoot));
                return 2;
            }

            if (Directory.Exists(target))
            {
                if (!force)
                {
                    Paths.Log(L("[提示] 插件已存在: {0} —— 加 --force 覆盖", target));
                    return 2;
                }
                if (!RemoveDirSafe(target, root, out var derr))
                {
                    Paths.Log(L("[错误] 删除失败: {0}", derr));
                    return 1;
                }
                Paths.Log(L("  已覆盖旧版本（--force）"));
            }

            CopyDir(srcRoot, target);
            Paths.Log(L("  插件 id: {0}  名称: {1}  版本: {2}", id, Str(m.Name), Str(m.Version)));
            Paths.Log(L("  已安装到: {0}", target));
            Paths.Log(L("  启用状态由 plugin.json 的 enabled 决定（缺省为启用）"));
            return 0;
        }
        catch (Exception ex) { Paths.Log(L("[错误] 安装失败: {0}", ex.Message)); return 1; }
        finally
        {
            if (staged) { try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { } }
        }
    }

    /// <summary>Remove a plugin directory (only direct subdirectories of the plugins root are allowed).
    /// **Refused by default**: destructive operations require --force; without it, only a hint on how to force is printed.</summary>
    public static bool Remove(string gameRoot, string id, bool force = false)
    {
        var root = Path.GetFullPath(Root(gameRoot));
        var dir = ResolveDir(gameRoot, id, out var err);
        if (dir == null) { Paths.Log(err); return false; }
        if (!Directory.Exists(dir)) { Paths.Log(L("[错误] 找不到插件: {0}", id)); return false; }

        if (!force)
        {
            Paths.Log(L("[提示] 删除插件会移除它的全部文件: {0}", dir));
            Paths.Log(L("       确认后加 --force: --plugin-remove {0} --force", id));
            return false;
        }
        if (!RemoveDirSafe(dir, root, out var derr)) { Paths.Log(L("[错误] 删除失败: {0}", derr)); return false; }
        Paths.Log(L("  已删除: {0}", dir));
        return true;
    }

    /// <summary>Human-readable output for --plugin-list (state words are ASCII, so they can be grepped directly).
    /// With no plugins, only two hint lines are printed (no noise, making script checks easy).</summary>
    public static void PrintList(string gameRoot)
    {
        var list = List(gameRoot);
        Paths.Log(L("===== 插件 ====="));
        if (list.Count == 0)
        {
            Paths.Log(L("  （无插件）"));
            Paths.Log(L("  装法: ntl-gui.exe --plugin-install <目录或 .ntlplugin>"));
            return;
        }

        foreach (var e in list)
        {
            var m = e.Manifest;
            var name = m == null || string.IsNullOrWhiteSpace(m.Name) ? e.Id : m.Name;
            var ver = m == null || string.IsNullOrWhiteSpace(m.Version) ? "-" : m.Version;
            var author = m == null || string.IsNullOrWhiteSpace(m.Author) ? "-" : m.Author;
            Paths.Log($"  {e.State,-10} {e.Id,-24} {ver,-10} {name,-24} {author}");
            foreach (var d in e.Diagnostics) Paths.Log(L("    - {0}", d));
        }

        var en = list.Count(x => x.State == PluginStates.Enabled);
        var dis = list.Count(x => x.State == PluginStates.Disabled);
        var br = list.Count(x => x.State == PluginStates.Broken);
        Paths.Log("");
        Paths.Log(L("  共 {0} 个插件（启用 {1} / 禁用 {2} / 损坏 {3}）", list.Count, en, dis, br));
        Paths.Log(L("  提示: --plugin-enable <id> / --plugin-disable <id> / --plugin-info <id> / --plugin-remove <id> --force"));
    }

    // ---------------------------------------------------------------- Internal: path safety

    /// <summary>Plugin id whitelist check: only letters/digits/dot/underscore/hyphen are allowed; . and .., path separators, and system reserved names are rejected.
    /// This is the first gate for every "build a path from an id" entry point (prevents ../ escapes).</summary>
    internal static bool IsSafeId(string? id, out string reason)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(id)) { reason = L("空 id"); return false; }
        var t = id.Trim();
        if (t.Length > 64) { reason = L("id 过长（超过 64 字符）"); return false; }
        if (t == "." || t == "..") { reason = L("id 不能是 . 或 .."); return false; }
        if (t.StartsWith('.') || t.EndsWith('.')) { reason = L("id 以点开头或结尾"); return false; }
        foreach (var c in t)
        {
            if (char.IsAsciiLetterOrDigit(c) || c == '.' || c == '_' || c == '-') continue;
            reason = L("id 含非法字符（只允许字母、数字、点、下划线、连字符）: {0}", c);
            return false;
        }
        if (ReservedNames.Contains(t.Split('.')[0])) { reason = L("id 是系统保留名: {0}", t); return false; }
        return true;
    }

    /// <summary>Resolve an id to an absolute directory under the plugins root (validates id + prefix; on failure, error is a line ready to print).</summary>
    internal static string? ResolveDir(string gameRoot, string id, out string error)
    {
        error = "";
        if (!IsSafeId(id, out var why))
        {
            error = L("[错误] 非法插件 id: {0}（{1}）", id, why);
            return null;
        }
        var rootFull = Path.GetFullPath(Root(gameRoot));
        var full = Path.GetFullPath(Path.Combine(rootFull, id.Trim()));
        if (!IsUnder(rootFull, full))
        {
            error = L("[错误] 插件目录越出 plugins 根，已拒绝: {0}", full);
            return null;
        }
        return full;
    }

    /// <summary>Whether candidate is strictly under rootFull (rootFull itself does not count).</summary>
    internal static bool IsUnder(string rootFull, string candidate)
    {
        var r = rootFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
        return candidate.Length > r.Length && candidate.StartsWith(r, PathCmp);
    }

    /// <summary>Delete a directory, but only paths under the plugins root are allowed (the root itself is refused).</summary>
    internal static bool RemoveDirSafe(string target, string root, out string error)
    {
        error = "";
        var t = Path.GetFullPath(target);
        var r = Path.GetFullPath(root);
        if (!IsUnder(r, t)) { error = L("[错误] 目标不在 plugins 根下，拒绝删除: {0}", t); return false; }
        try { Directory.Delete(t, true); return true; }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    /// <summary>Archive entry path whitelist: reject absolute paths / drive letters / backtracking / invalid characters / reserved names / trailing space or dot.
    /// Measured: "../" or "C:\" entries are common in zips; never just Path.Combine them and write to disk.</summary>
    internal static bool IsSafeEntry(string rawKey, out string reason)
    {
        reason = "";
        if (string.IsNullOrEmpty(rawKey)) { reason = L("空路径"); return false; }
        if (rawKey.Contains('\0')) { reason = L("含空字符"); return false; }
        if (rawKey.StartsWith('/') || rawKey.StartsWith('\\')) { reason = L("绝对路径"); return false; }
        if (rawKey.Length >= 2 && char.IsAsciiLetter(rawKey[0]) && rawKey[1] == ':') { reason = L("盘符路径"); return false; }

        foreach (var seg in rawKey.Replace('\\', '/').Split('/'))
        {
            if (seg.Length == 0 || seg == ".") continue;      // Duplicate slashes / current directory: no side effects
            if (seg == "..") { reason = L("路径回溯 .."); return false; }
            if (seg.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { reason = L("含非法字符"); return false; }
            if (seg.EndsWith(' ') || seg.EndsWith('.')) { reason = L("名字以空格或点结尾（Windows 上会被截断）"); return false; }
            if (ReservedNames.Contains(seg.Split('.')[0])) { reason = L("系统保留名"); return false; }
        }
        return true;
    }

    /// <summary>Extract to destDir (unified SharpCompress entry point covering zip/7z/rar), validating each entry's path.
    /// Returns the number of files written; -1 = failure (the reason has been printed).</summary>
    internal static int ExtractSafe(string archivePath, string destDir)
    {
        try
        {
            var destFull = Path.GetFullPath(destDir);
            var n = 0;
            using var archive = SharpCompress.Archives.ArchiveFactory.OpenArchive(archivePath);
            foreach (var entry in archive.Entries)
            {
                if (entry.IsDirectory) continue;
                var key = (entry.Key ?? "").Replace('\\', '/');
                if (key.Length == 0) continue;
                if (!IsSafeEntry(key, out var why))
                {
                    Paths.Log(L("[错误] 压缩包内含不安全路径，已拒绝: {0}（{1}）", key, why));
                    return -1;
                }
                var dest = Path.GetFullPath(Path.Combine(destFull, key.Replace('/', Path.DirectorySeparatorChar)));
                if (!IsUnder(destFull, dest))
                {
                    Paths.Log(L("[错误] 压缩包内含不安全路径，已拒绝: {0}（{1}）", key, L("路径回溯 ..")));
                    return -1;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                using var es = entry.OpenEntryStream();
                using var fs = File.Create(dest);
                es.CopyTo(fs);
                n++;
            }
            return n;
        }
        catch (Exception ex) { Paths.Log(L("[错误] 解压失败: {0}", ex.Message)); return -1; }
    }

    /// <summary>Find the manifest in the extracted directory: prefer the root, then any depth; if several exist, take the shallowest one (and say so).</summary>
    private static string? FindManifest(string dir)
    {
        var direct = Path.Combine(dir, "plugin.json");
        if (File.Exists(direct)) return direct;

        string[] all;
        try { all = Directory.GetFiles(dir, "plugin.json", SearchOption.AllDirectories); }
        catch { return null; }
        if (all.Length == 0) return null;
        if (all.Length == 1) return all[0];

        var shallow = all
            .OrderBy(p => p.Count(c => c == Path.DirectorySeparatorChar))
            .ThenBy(p => p, StringComparer.Ordinal)
            .First();
        Paths.Log(L("  包里有 {0} 个 plugin.json，取最外层: {1}", all.Length, Path.GetRelativePath(dir, shallow)));
        return shallow;
    }

    /// <summary>Read a manifest (on failure, error is a printable one-line message).</summary>
    internal static PluginManifest? ReadManifest(string manifestPath, out string error)
    {
        error = "";
        try
        {
            var text = File.ReadAllText(manifestPath);
            var m = JsonSerializer.Deserialize<PluginManifest>(text, Paths.Json);
            if (m == null) { error = L("清单为空"); return null; }
            m.Id = (m.Id ?? "").Trim();
            m.Entry = (m.Entry ?? "").Trim();
            m.Type = (m.Type ?? "").Trim();
            m.Permissions ??= new List<string>();
            m.Requires ??= new List<string>();
            m.Conflicts ??= new List<string>();
            return m;
        }
        catch (Exception ex) { error = ex.Message; return null; }
    }

    /// <summary>Recursively copy a directory (plugin content may include data files; copy everything as-is).</summary>
    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src))
        {
            var target = Path.Combine(dst, Path.GetFileName(f));
            try { File.Copy(f, target, true); }
            catch (IOException)
            {
                // A same-named file is in use (usually an antivirus scan): back off, retry once, then give up, to avoid a half-copied plugin directory
                Thread.Sleep(120);
                File.Copy(f, target, true);
            }
        }
        foreach (var d in Directory.GetDirectories(src))
            CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
    }
}
