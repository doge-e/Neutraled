using System.Text.Json;
using System.Text.Json.Nodes;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>The **single** scanning rule for the mods/ directory (C4 P1-13).
///
/// Background: the rule for "which directories count as a mod leaf" used to be written three times —
///   · ScanMods in builder/Mods.cs (used for deployment, with caching)
///   · FindInstalled in builder/ModInstall.cs (used for install records)
///   · RefreshMods in gui/MainForm.cs (used for the list; the GUI does not reference the builder project)
/// As soon as the three implementations drifted apart, ghost problems like "visible in the GUI but not scanned during deployment" appeared.
/// The rule is now defined only here:
///   · Mods.ScanMods (deployment) calls <see cref="DiscoverLeaves"/> directly
///   · CLI JSON output such as --mod-list --json / --profile-* uses <see cref="ReadAll"/>
///   · the GUI reads the same result through the CLI's JSON (gui/ProfilesDialog, --mod-list --json)
///
/// Leaf rules (verbatim-identical to the historical behavior in Mods.cs; changes alter deployment output, so do not touch them casually):
///   A. Old format mods/&lt;chapter&gt;/&lt;mod&gt;/
///   B. New format mods/&lt;mod&gt;/&lt;author&gt;/&lt;chapter&gt;/
///   C. Old format (no leaf level) mods/&lt;mod&gt;/mod.json — still found by the builder (backward compatibility)
///   Here chapter = "root", or a directory name starting with "chapter" and longer than 7 characters.</summary>
public static class ModScanner
{
    /// <summary>A candidate mod leaf (directory + chapter/name/author derived from the path).</summary>
    public sealed record Leaf(string Dir, string Chapter, string ModName, string Author);

    /// <summary>A displayable/countable mod entry (for JSON output; deployment still uses ModEntry from Mods.ScanMods).</summary>
    public sealed record Entry(
        string Path, string Dir, string Id, string Name, string Author,
        string Chapter, string Version, bool Enabled);

    /// <summary>Chapter leaf directory name: "root", or a name starting with "chapter" and longer than 7 characters (i.e. chapter1..chapterN, excluding a bare "chapter").</summary>
    public static bool IsChapterFolder(string name) =>
        name.Equals("root", StringComparison.OrdinalIgnoreCase) ||
        (name.StartsWith("chapter", StringComparison.OrdinalIgnoreCase) && name.Length > 7);

    /// <summary>Same as Mods.Sanitize (used to generate fallback ids): keeps alphanumerics only, turns everything else into underscores, and lowercases.</summary>
    public static string Sanitize(string s)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in s) sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '_');
        return sb.ToString().Trim('_');
    }

    /// <summary>Discovers candidate leaves from the directory layout (does not read mod.json and does not touch the cache; order = the traversal order of the historical implementation).</summary>
    public static List<Leaf> DiscoverLeaves(string modsRoot)
    {
        var leaves = new List<Leaf>();
        if (!Directory.Exists(modsRoot)) return leaves;

        foreach (var modDir in Directory.GetDirectories(modsRoot))
        {
            if (PackageRouter.HasWorkspaceMarker(modDir)) continue;
            var modName = Path.GetFileName(modDir);
            if (IsChapterFolder(modName))
            {
                // A. Old format: mods/<chapter>/<mod>/
                foreach (var sub in Directory.GetDirectories(modDir))
                    leaves.Add(new Leaf(sub, modName, Path.GetFileName(sub), ""));
                continue;
            }

            // B. New format: mods/<mod>/<author>/<chapter>/
            bool matchedNew = false;
            foreach (var authorDir in Directory.GetDirectories(modDir))
            {
                if (PackageRouter.HasWorkspaceMarker(authorDir)) continue;
                var author = Path.GetFileName(authorDir);
                foreach (var chDir in Directory.GetDirectories(authorDir))
                {
                    var chName = Path.GetFileName(chDir);
                    if (!IsChapterFolder(chName)) continue;
                    leaves.Add(new Leaf(chDir, chName, modName, author));
                    matchedNew = true;
                }
            }
            if (matchedNew) continue;

            // C. Old format (no leaf level): mods/<mod>/mod.json
            if (File.Exists(Path.Combine(modDir, "mod.json")))
                leaves.Add(new Leaf(modDir, "", modName, ""));
        }
        leaves.RemoveAll(leaf => PackageRouter.HasWorkspaceMarker(leaf.Dir));
        return leaves;
    }

    /// <summary>Reads mod.json for every leaf and returns displayable entries (skips leaves without a mod.json or with an unreadable one).
    /// Chapter comes from the leaf directory name first, then from mod.json's chapter; enabled defaults to true (same as Mods.ModEntry).
    /// Sorted by (chapter, name, id) so JSON output stays stable and easy to diff and assert on in automation.</summary>
    public static List<Entry> ReadAll(string modsRoot, List<string>? warnings = null)
    {
        var list = new List<Entry>();
        foreach (var leaf in DiscoverLeaves(modsRoot))
        {
            var mj = Path.Combine(leaf.Dir, "mod.json");
            if (!File.Exists(mj)) continue;
            try
            {
                var root = JsonNode.Parse(File.ReadAllText(mj), null, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                })?.AsObject();
                if (root == null) continue;
                string Str(string k) => root[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
                string chapter = leaf.Chapter;
                if (string.IsNullOrEmpty(chapter)) chapter = Str("chapter");
                var name = Str("name");
                if (string.IsNullOrEmpty(name)) name = leaf.ModName;
                var author = Str("author");
                if (string.IsNullOrEmpty(author)) author = leaf.Author;
                var id = Str("id");
                if (string.IsNullOrEmpty(id))
                    id = author != "" ? Sanitize(leaf.ModName) + "." + Sanitize(author) : Sanitize(leaf.ModName);
                var enabled = !(root["enabled"] is JsonValue ev && ev.TryGetValue<bool>(out var b) && b == false);
                list.Add(new Entry(mj, leaf.Dir, id, name, author, chapter, Str("version"), enabled));
            }
            catch (Exception ex)
            {
                // JSON output must keep stdout pure JSON: collect warnings into the payload (warnings) instead of mixing them into stdout.
                var msg = L("跳过无法解析的 mod.json: {0}（{1}）", mj, ex.Message);
                if (warnings != null) warnings.Add(msg);
                else Paths.Log("  [Warning] " + msg);
            }
        }
        list.Sort((a, b) =>
        {
            int c = string.CompareOrdinal(a.Chapter, b.Chapter);
            if (c != 0) return c;
            c = string.CompareOrdinal(a.Name, b.Name);
            return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
        });
        return list;
    }

    /// <summary>Data source for --mod-list --json (lets the GUI / external automation read the same scan result).</summary>
    public static JsonObject BuildJson(string gameRoot)
    {
        var modsRoot = Path.Combine(Paths.NeutraledRoot(gameRoot), "mods");
        var warnings = new List<string>();
        var list = ReadAll(modsRoot, warnings);
        var arr = new JsonArray();
        foreach (var m in list)
            arr.Add(new JsonObject
            {
                ["name"] = m.Name,
                ["id"] = m.Id,
                ["author"] = m.Author,
                ["chapter"] = m.Chapter,
                ["version"] = m.Version,
                ["enabled"] = m.Enabled,
                ["path"] = m.Path,
                ["dir"] = m.Dir
            });
        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["gameRoot"] = gameRoot,
            ["modsRoot"] = modsRoot,
            ["count"] = list.Count,
            ["enabledCount"] = list.Count(x => x.Enabled),
            ["warnings"] = new JsonArray(warnings.Select(w => (JsonNode)JsonValue.Create(w)!).ToArray()),
            ["mods"] = arr
        };
    }

    /// <summary>Prints --mod-list --json (indented, non-ASCII kept as-is, unknown keys preserved).</summary>
    public static int CliJson(string gameRoot)
    {
        var opts = new JsonSerializerOptions(Paths.Json) { WriteIndented = true };
        Console.WriteLine(BuildJson(gameRoot).ToJsonString(opts));
        return 0;
    }
}
