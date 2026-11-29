using System.Text.Json;
using System.Text.Encodings.Web;
using UndertaleModLib;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Build the API registry: vanilla functions/resources + interfaces exported by each mod.
/// Used by IDE autocomplete, dependency resolution, and mod namespace calls.
///
/// Two outputs:
///   api-registry.json —— full version (includes 711 vanilla functions / 1577 objects / 5888 sprites), searched by the console `api` command;
///   ns-registry.json  —— slim runtime version (mods section only), read by ntl_ns_load at boot.
/// Why both exist: see the comment inside Write — GameMaker's string += is O(n^2).</summary>
public static class ApiRegistry
{
    /// <param name="data">Non-null = also write the full version with vanilla resources; null = write only the slim runtime version (top-level data.win resources are incomplete, so it does not qualify as the full version).</param>
    public static void Write(string gameRoot, UndertaleData? data, List<ModEntry> mods)
    {
        var dir = Paths.NeutraledRoot(gameRoot);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "api-registry.json");

        var functions = new List<string>();
        if (data != null)
        {
            foreach (var f in data.Functions)
            {
                var n = f.Name?.Content;
                if (string.IsNullOrEmpty(n)) continue;
                // Filter out compiler-internal symbols and anonymous sub-entries
                if (n.StartsWith("@@") || n.StartsWith("gml_") || n.Contains("_gml_")) continue;
                if (n.StartsWith("anon_")) continue;
                functions.Add(n);
            }
            functions.Sort(StringComparer.OrdinalIgnoreCase);
        }

        string[] Names<T>(IEnumerable<T> items, Func<T, string?> sel) =>
            items.Select(sel).Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).OrderBy(n => n).ToArray();

        var registry = new
        {
            version = 1,
            generated = DateTime.Now.ToString("s"),
            engine = "GameMaker 2023.6.0.0",
            original = new
            {
                functions,
                objects = data == null ? Array.Empty<string>() : Names(data.GameObjects, o => o.Name?.Content),
                rooms   = data == null ? Array.Empty<string>() : Names(data.Rooms, r => r.Name?.Content),
                sprites = data == null ? Array.Empty<string>() : Names(data.Sprites, s => s.Name?.Content),
                sounds  = data == null ? Array.Empty<string>() : Names(data.Sounds, s => s.Name?.Content),
                fonts   = data == null ? Array.Empty<string>() : Names(data.Fonts, f => f.Name?.Content),
                scripts = data == null ? Array.Empty<string>() : Names(data.Scripts, s => s.Name?.Content)
            },
            mods = mods.Select(m => new
            {
                id = m.Id,
                name = m.Name,
                author = m.Author,
                version = m.Version,
                chapter = m.Chapter ?? "",
                ns = m.Api?.Ns ?? Mods.Sanitize(m.Id),
                dependencies = m.Dependencies,
                functions = (m.Api?.Functions ?? new List<ModApiFunction>())
                    .Select(f => new
                    {
                        f.Name,
                        script = !string.IsNullOrEmpty(f.Script)
                            ? f.Script
                            : (m.Api?.Ns ?? Mods.Sanitize(m.Id)) + "_" + f.Name,
                        f.Params, f.Returns, f.Desc
                    }),
                constants = (m.Api?.Constants ?? new List<ModApiConstant>())
                    .Select(c => new { c.Name, c.Value, c.Desc }),
                // Script resources provided by this mod (one per gml file)
                scripts = Directory.Exists(Path.Combine(m.Dir, "gml"))
                    ? Directory.GetFiles(Path.Combine(m.Dir, "gml"), "*.gml")
                        .Select(f => Path.GetFileNameWithoutExtension(f)).OrderBy(x => x).ToArray()
                    : Array.Empty<string>()
            }).ToList()
        };

        // builder-cli-001: previously api-registry.json was written only when data != null (chapter output), but
        // DeploySelfCheck unconditionally requires it to exist ⇒ on a fresh install (the Installer does not copy the registry)
        // the first root deploy failed self-check (e) after writing and aborted, so chapter1 never continued. The root
        // original section may be an empty array (top-level data.win resources are incomplete anyway; the runtime only
        // needs the mods section), but the file must exist and parse strictly.
        // * Written as one compact line: the full version is ~1 MB / 20k lines, while the runtime (console `api` command) reads it via
        //   file_text_open_read + per-line `_txt += ...`; string += copies the whole accumulated string each time (O(n^2)) -> 19.6 s stall measured on real hardware, and single-line output reads only 1 line.
        Paths.SafeWrite(path, JsonSerializer.Serialize(registry, new JsonSerializerOptions
        {
            WriteIndented = false,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));

        var kb = new FileInfo(path).Length / 1024;
        Paths.Log(L("  API 注册表: 函数 {0} / 对象 {1} / ", functions.Count, registry.original.objects.Length) +
                  $"mod {registry.mods.Count} -> {path} ({kb} KB)");

        // * Slim runtime registry: boot initialization (ntl_ns_load) only needs the mods section, not the vanilla
        //   listing in the original section. The file is so small that even line-by-line concatenation takes only
        //   milliseconds, fully avoiding O(n^2), and it also gives a fresh repository that deploys root first a readable file.
        var nsPath = Path.Combine(dir, "ns-registry.json");
        Paths.SafeWrite(nsPath, JsonSerializer.Serialize(new
        {
            version = 1,
            generated = registry.generated,
            mods = registry.mods
        }, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));

        Paths.Log(L("  运行时注册表: mod {0} -> {1} ({2} KB)", registry.mods.Count, nsPath, new FileInfo(nsPath).Length / 1024));
    }
}
