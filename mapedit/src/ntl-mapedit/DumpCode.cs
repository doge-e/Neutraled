using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Full decompile export (the static layer of agent mode): data.win -> a grep-able .gml text tree + metadata.
///
/// Output layout (under outDir):
///   scripts/&lt;name&gt;.gml        script resources (root entries)
///   objects/&lt;name&gt;.gml        object events, split internally by // ======== Event_N ========
///   rooms/&lt;name&gt;.gml          room creation code + instance create / pre-create code
///   child/&lt;name&gt;.gml          child entries (anonymous functions / coroutine wrappers): content = the owning root's full decompile
///   orphan/&lt;name&gt;.gml         root code entries not referenced by any of the above (fallback)
///   index.tsv                 one line per code entry: kind owner event codeName rootName relpath chars sha1
///   strings.txt / functions.txt / globals.txt
///   summary.txt / failures.txt
///   assets.tsv                index -> name lookup table (sprite / object / sound / font / background / room)
///
/// Key point: Underanalyzer can only decompile root entries (ParentEntry == null); child entries must be traced back to a root,
/// otherwise it always throws "Expected code entry to be root level". A child entry's function body is already in the root text,
/// so child/ stores the full root text + a header comment, keeping each file self-contained.
///
/// Name resolution (on by default, --no-names disables it): resource references in the decompiled text are all numeric indexes (with (351) /
/// sprite_index = 121), which an agent cannot read, and copying them into a mod points at the wrong resources once indexes shift after deployment. Here,
/// using data.win's asset tables, we swap in names at the positions that "syntactically definitely take a resource index". Hard constraint: never do a global numeric
/// replacement (depth / image_index / room_speed / array indexes / loop counters all keep their numbers), and keep the number when no name is found.
///
/// Reads data.win only, never writes back.
/// </summary>
public static class DumpCode
{
    private static readonly string[] EventTypeNames =
    {
        "Create", "Destroy", "Alarm", "Step", "Collision", "Keyboard", "Mouse", "Other",
        "Draw", "KeyPress", "KeyRelease", "Trigger", "CleanUp", "Gesture", "PreCreate",
    };

    private static readonly UTF8Encoding Utf8 = new(false);

    private const string Usage = "dump-code <data.win> <outDir> [--only all|scripts|objects|rooms|meta] [--no-names]";

    /// <summary>Header comment for rewritten .gml files: tells the reader explicitly "the vanilla is not like this"; not added with --no-names.</summary>
    private const string NamesNote = "// Resource indexes were resolved to names from data.win (unresolved ones keep their numeric index)\n";

    public static int Run(string[] args)
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine("Usage: ntl-gui.exe mapedit " + Usage);
            Console.Error.WriteLine("  Decompile every code entry in data.win into a .gml text tree for grep/agent use (read-only).");
            return 2;
        }

        var src = Path.GetFullPath(args[1]);
        var outDir = Path.GetFullPath(args[2]);
        if (!File.Exists(src))
        {
            Console.Error.WriteLine("[error] data.win not found: " + src);
            return 2;
        }

        string only = "all";
        bool namesEnabled = true;   // Resolve resource indexes to names by default; --no-names is only for comparing against the raw output
        for (int i = 3; i < args.Length; i++)
        {
            if (args[i] == "--only" && i + 1 < args.Length) { only = args[++i].ToLowerInvariant(); continue; }
            if (args[i] == "--no-names") { namesEnabled = false; continue; }
            Console.Error.WriteLine("[error] unknown argument: " + args[i]);
            Console.Error.WriteLine("Usage: ntl-gui.exe mapedit " + Usage);
            return 2;
        }

        var sw = Stopwatch.StartNew();
        // Source identity: MER uses it to tell whether the cached tree still matches the current data.win (every deploy rewrites data.win).
        long srcLen = 0, srcTicks = 0;
        string srcSha1 = "";
        try
        {
            var srcInfo = new FileInfo(src);
            srcLen = srcInfo.Length;
            srcTicks = srcInfo.LastWriteTimeUtc.Ticks;
            using var fs = File.OpenRead(src);
            srcSha1 = Convert.ToHexString(SHA1.HashData(fs));
        }
        catch { /* Leave it empty when the identity is unavailable; the reader treats it as "unverified" */ }
        Console.WriteLine("[dump-code] reading " + src + " (" + (new FileInfo(src).Length / 1024) + " KB)");
        GameData gd;
        try
        {
            // Use GameData rather than raw UndertaleData: it calls room.SetupRoom() internally, so room/layer/instance code is in place.
            gd = new GameData(src);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[error] failed to read data.win: " + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
        var data = gd.Data;
        Console.WriteLine($"[dump-code] loaded in {sw.ElapsedMilliseconds} ms: code {data.Code?.Count ?? 0} / scripts {data.Scripts?.Count ?? 0} / objects {data.GameObjects?.Count ?? 0} / rooms {data.Rooms?.Count ?? 0}");

        // Build the index -> name table regardless of the flag: assets.tsv is for agent lookups, --no-names just keeps names out of the .gml files.
        var names = new AssetNames(data);
        Console.WriteLine("[dump-code] name resolution " + (namesEnabled ? "on" : "off (--no-names, keeps numeric indexes)") +
            $": sprites {names.SpriteCount} / objects {names.ObjectCount} / sounds {names.SoundCount} / fonts {names.FontCount} / backgrounds {names.BackgroundCount} / rooms {names.RoomCount}");

        var vc = new VanillaCode(data, src);
        foreach (var sub in new[] { "scripts", "objects", "rooms", "child", "orphan" })
            Directory.CreateDirectory(Path.Combine(outDir, sub));

        var index = new StringBuilder("kind\towner\tevent\tcodeName\trootCodeName\trelpath\tchars\tsha1\r\n");
        var done = new HashSet<UndertaleCode>();     // Root entries whose text has already been produced
        var failures = new HashSet<string>(StringComparer.Ordinal);
        int total = 0, totalChars = 0, empty = 0;

        // Child entry -> root (Underanalyzer only accepts roots)
        UndertaleCode Root(UndertaleCode c)
        {
            int guard = 0;
            while (c.ParentEntry != null && guard++ < 64) c = c.ParentEntry;
            return c;
        }

        // Cache name-resolved text per root: the same root is reused by root / child / orphan,
        // so without caching the same script of tens of thousands of characters would run the regexes 8 times over.
        var named = new Dictionary<UndertaleCode, (string? Text, int Hits)>();

        // Returns the (optionally name-resolved) text; hits = number of resource references successfully replaced in this text (0 = not a single character changed).
        string? Text(UndertaleCode code, string where, out int hits)
        {
            var root = Root(code);
            hits = 0;
            if (named.TryGetValue(root, out var cached)) { hits = cached.Hits; return cached.Text; }
            var t = vc.Decompile(root);
            if (t == null)
            {
                failures.Add(where + " <- " + (vc.DecompileError ?? "unknown"));
                named[root] = (null, 0);
                return null;
            }
            done.Add(root);
            if (namesEnabled) t = names.Apply(t, out hits);
            named[root] = (t, hits);
            return t;
        }

        void Emit(string kind, string owner, string ev, UndertaleCode code, UndertaleCode root, string rel, string text)
        {
            index.Append(kind).Append('\t').Append(owner).Append('\t').Append(ev).Append('\t')
                 .Append(GameData.Name(code.Name)).Append('\t')
                 .Append(root == code ? "" : GameData.Name(root.Name)).Append('\t')
                 .Append(rel).Append('\t')
                 .Append(text.Length).Append('\t')
                 .Append(Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text)))).Append("\r\n");
            total++;
            totalChars += text.Length;
            if (text.Trim().Length == 0) empty++;
        }

        // Dump a child entry separately (content = full root text), returns the relative path; root entries themselves are not written here.
        string? WriteChild(UndertaleCode code, UndertaleCode root, string text, int hits)
        {
            if (code == root) return null;
            var name = GameData.Name(code.Name);
            var rel = "child/" + Safe(name) + ".gml";
            var body = (hits > 0 ? NamesNote : "") +
                       "// child entry " + name + "\n// belongs to root: " + GameData.Name(root.Name) +
                       "\n// the root's full decompilation follows (child function bodies are included)\n\n" + text;
            File.WriteAllText(Path.Combine(outDir, rel), body, Utf8);
            Emit("child", GameData.Name(root.Name), "", code, root, rel, body);
            return rel;
        }

        // ---- scripts ----
        if (only is "all" or "scripts")
        {
            int n = 0, nc = 0;
            foreach (var s in data.Scripts ?? new List<UndertaleScript>())
            {
                var name = GameData.Name(s.Name);
                if (s.Code == null || name.Length == 0) continue;
                var text = Text(s.Code, "script:" + name, out int hits);
                if (text == null) continue;
                if (s.Code.ParentEntry != null) { if (WriteChild(s.Code, Root(s.Code), text, hits) != null) nc++; continue; }
                var rel = "scripts/" + Safe(name) + ".gml";
                var body = hits > 0 ? NamesNote + text : text;
                File.WriteAllText(Path.Combine(outDir, rel), body, Utf8);
                Emit("script", name, "", s.Code, s.Code, rel, body);
                n++;
            }
            Console.WriteLine($"[dump-code] scripts: {n} (plus {nc} child entries)");
        }

        // ---- objects ----
        if (only is "all" or "objects")
        {
            int n = 0, evs = 0, nc = 0, fileHits = 0;
            foreach (var obj in data.GameObjects ?? new List<UndertaleGameObject>())
            {
                var name = GameData.Name(obj.Name);
                if (name.Length == 0 || obj.Events == null) continue;
                var sb = new StringBuilder();
                var pending = new List<(string evName, UndertaleCode code, string text)>();
                for (int i = 0; i < obj.Events.Count; i++)
                {
                    var sub = obj.Events[i];
                    if (sub == null) continue;
                    for (int j = 0; j < sub.Count; j++)
                    {
                        var ev = sub[j];
                        if (ev?.Actions == null) continue;
                        UndertaleCode? code = null;
                        for (int a = 0; a < ev.Actions.Count; a++)
                        {
                            var act = ev.Actions[a];
                            if (act?.CodeId != null) { code = act.CodeId; break; }
                        }
                        if (code == null) continue;
                        string type = i < EventTypeNames.Length ? EventTypeNames[i] : "Event" + i;
                        string evName = type + "_" + (int)ev.EventSubtype;
                        var text = Text(code, "object:" + name + "/" + evName, out int hits);
                        if (text == null) continue;
                        if (code.ParentEntry != null) { if (WriteChild(code, Root(code), text, hits) != null) nc++; continue; }
                        fileHits += hits;
                        sb.Append("// ======== ").Append(evName).Append(" ======== [")
                          .Append(GameData.Name(code.Name)).Append("]\n");
                        sb.Append(text).Append('\n');
                        pending.Add((evName, code, text));
                        evs++;
                    }
                }
                if (pending.Count == 0) continue;
                var rel = "objects/" + Safe(name) + ".gml";
                var body = sb.ToString();
                if (fileHits > 0) body = NamesNote + body;   // Only add the note line to files that were really renamed
                File.WriteAllText(Path.Combine(outDir, rel), body, Utf8);
                foreach (var (evName, code, text) in pending) Emit("object", name, evName, code, code, rel, text);
                n++;
            }
            Console.WriteLine($"[dump-code] objects: {n} objects / {evs} events (plus {nc} child entries)");
        }

        // ---- rooms ----
        if (only is "all" or "rooms")
        {
            int n = 0, parts = 0, fileHits = 0;
            foreach (var room in data.Rooms ?? new List<UndertaleRoom>())
            {
                var name = GameData.Name(room.Name);
                if (name.Length == 0) continue;
                var sb = new StringBuilder();
                var pending = new List<(string evName, UndertaleCode code, string text)>();
                int local = 0;

                void AddPart(string label, UndertaleCode code)
                {
                    var t = Text(code, "room:" + name + "/" + label, out int th);
                    if (t == null) return;
                    if (code.ParentEntry != null) { WriteChild(code, Root(code), t, th); return; }
                    fileHits += th;
                    sb.Append("// ======== ").Append(label).Append(" ======== [")
                      .Append(GameData.Name(code.Name)).Append("]\n").Append(t).Append("\n\n");
                    pending.Add((label, code, t));
                    local++;
                }

                if (room.CreationCodeId != null) AddPart("Room creation code", room.CreationCodeId);

                if (room.Layers != null)
                {
                    foreach (var layer in room.Layers)
                    {
                        var insts = layer.InstancesData?.Instances;
                        if (insts == null) continue;
                        foreach (var inst in insts)
                        {
                            var oname = GameData.Name(inst.ObjectDefinition?.Name);
                            if (inst.CreationCode != null) AddPart("Instance #" + inst.InstanceID + " " + oname + " create", inst.CreationCode);
                            if (inst.PreCreateCode != null) AddPart("Instance #" + inst.InstanceID + " " + oname + " PreCreate", inst.PreCreateCode);
                        }
                    }
                }

                if (local == 0) continue;
                var rel = "rooms/" + Safe(name) + ".gml";
                var body = sb.ToString();
                if (fileHits > 0) body = NamesNote + body;
                File.WriteAllText(Path.Combine(outDir, rel), body, Utf8);
                foreach (var (evName, code, text) in pending) Emit("room", name, evName, code, code, rel, text);
                n++; parts += local;
            }
            Console.WriteLine($"[dump-code] rooms: {n} rooms / {parts} code sections");
        }

        // ---- orphan ----
        if (only is "all" or "orphan")
        {
            int n = 0, nc = 0;
            foreach (var code in data.Code ?? new List<UndertaleCode>())
            {
                if (code == null) continue;
                var name = GameData.Name(code.Name);
                if (name.Length == 0) continue;
                var root = Root(code);
                if (done.Contains(root)) continue;
                var text = Text(code, "orphan:" + name, out int hits);
                if (text == null) continue;
                if (code.ParentEntry != null) { if (WriteChild(code, root, text, hits) != null) nc++; continue; }
                if (text.Trim().Length == 0) continue;
                var rel = "orphan/" + Safe(name) + ".gml";
                var body = hits > 0 ? NamesNote + text : text;
                File.WriteAllText(Path.Combine(outDir, rel), body, Utf8);
                Emit("orphan", name, "", code, code, rel, body);
                n++;
            }
            Console.WriteLine($"[dump-code] orphan: {n} roots (plus {nc} child entries)");
        }

        // ---- meta ----
        if (only is "all" or "meta")
        {
            var sb = new StringBuilder();
            for (int i = 0; i < (data.Strings?.Count ?? 0); i++)
            {
                var s = GameData.Name(data.Strings[i]);
                sb.Append(i).Append('\t').Append(s.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n")).Append('\n');
            }
            File.WriteAllText(Path.Combine(outDir, "strings.txt"), sb.ToString(), Utf8);

            sb.Clear();
            foreach (var f in data.Functions ?? new List<UndertaleFunction>())
                sb.Append(GameData.Name(f.Name)).Append('\n');
            File.WriteAllText(Path.Combine(outDir, "functions.txt"), sb.ToString(), Utf8);

            sb.Clear();
            foreach (var v in data.Variables ?? new List<UndertaleVariable>())
                sb.Append(GameData.Name(v.Name)).Append('\t').Append(v.InstanceType).Append('\t').Append(v.VarID).Append('\n');
            File.WriteAllText(Path.Combine(outDir, "globals.txt"), sb.ToString(), Utf8);
        }

        // Index -> name lookup table for the six asset kinds (pure metadata, written in full even with --no-names: it is for agent lookups,
        // regardless of whether names are swapped into the .gml).
        File.WriteAllText(Path.Combine(outDir, "assets.tsv"), names.AssetsTsv(), Utf8);

        File.WriteAllText(Path.Combine(outDir, "index.tsv"), index.ToString(), Utf8);

        var failPath = Path.Combine(outDir, "failures.txt");
        if (failures.Count > 0) File.WriteAllText(failPath, string.Join("\r\n", failures), Utf8);

        var summary = new StringBuilder();
        summary.Append("source\t").Append(src).Append('\n');
        summary.Append(VanillaSource.KeyLength).Append('\t').Append(srcLen).Append('\n');
        summary.Append(VanillaSource.KeyMtime).Append('\t').Append(srcTicks).Append('\n');
        summary.Append(VanillaSource.KeySha1).Append('\t').Append(srcSha1).Append('\n');
        // data.win was swapped during the export (e.g. a concurrent deploy): this tree may mix two versions, so mark it explicitly instead of passing it off as one consistent version.
        try
        {
            var now = new FileInfo(src);
            if (now.Exists && (now.Length != srcLen || now.LastWriteTimeUtc.Ticks != srcTicks))
            {
                summary.Append(VanillaSource.KeyChangedDuringExport).Append("\tyes\n");
                Console.Error.WriteLine("[warning] data.win changed during export (size or modification time differs); this tree may mix two versions, so re-run the export");
            }
        }
        catch { }
        summary.Append("outDir\t").Append(outDir).Append('\n');
        summary.Append("entries\t").Append(total).Append('\n');
        summary.Append("chars\t").Append(totalChars).Append('\n');
        summary.Append("empty\t").Append(empty).Append('\n');
        summary.Append("failures\t").Append(failures.Count).Append('\n');
        summary.Append("names\t").Append(namesEnabled ? "on" : "off").Append('\n');
        summary.Append("namesHits\t").Append(names.TotalHits).Append('\n');
        for (int r = 0; r < AssetNames.RuleNames.Length; r++)
            summary.Append("namesHit\t").Append(AssetNames.RuleNames[r]).Append('\t').Append(names.RuleHits[r]).Append('\n');
        summary.Append("decompileError\t").Append((vc.DecompileError ?? "").Split('\n')[0]).Append('\n');
        summary.Append("elapsedMs\t").Append(sw.ElapsedMilliseconds).Append('\n');
        File.WriteAllText(Path.Combine(outDir, "summary.txt"), summary.ToString(), Utf8);

        Console.WriteLine($"[dump-code] done: {total} entries / {totalChars} chars / {failures.Count} failed / {sw.ElapsedMilliseconds} ms");
        Console.WriteLine("[dump-code] name replacement hits: " + names.HitSummary());
        Console.WriteLine("[dump-code] output: " + outDir);
        if (failures.Count > 0) Console.WriteLine("[dump-code] failure details: " + failPath);
        gd.Dispose();
        return failures.Count > 20 ? 1 : 0;
    }

    /// <summary>
    /// Index -> name table + a context-limited rewriter. In data.win the numbers after with / sprite_index / room etc.
    /// are asset table indexes; copying them into a mod points at the wrong resources after a redeploy (resource indexes shift), so swap in names before writing to disk.
    /// Only the 8 hardcoded contexts below are rewritten (the order of RuleNames), never numbers globally - depth / image_index /
    /// room_speed / array indexes / loop counters must not be touched. When no name is found, or the name is not a valid identifier, keep the original number
    /// (better to rewrite too little than to rewrite wrongly).
    /// </summary>
    private sealed class AssetNames
    {
        /// <summary>Rule names, in the same order as the internal rule table; used for statistics.</summary>
        public static readonly string[] RuleNames =
        {
            "with", "sprite_index", "object_index", "room",
            "instance_create_depth", "instance_create_layer", "audio_play_sound", "sound_play",
        };

        private sealed class Rule
        {
            public readonly Regex Re;
            public readonly int Group;       // The capture group to replace with the name (the number itself)
            public readonly string[] Table;  // The asset table this rule corresponds to (out of range = not found)
            public Rule(Regex re, int group, string[] table) { Re = re; Group = group; Table = table; }
        }

        private readonly string[] _sprites, _objects, _sounds, _fonts, _backgrounds, _rooms;
        private readonly Rule[] _rules;

        public int SpriteCount => _sprites.Length;
        public int ObjectCount => _objects.Length;
        public int SoundCount => _sounds.Length;
        public int FontCount => _fonts.Length;
        public int BackgroundCount => _backgrounds.Length;
        public int RoomCount => _rooms.Length;

        /// <summary>Cumulative hit count per rule (index matches RuleNames).</summary>
        public int[] RuleHits { get; } = new int[RuleNames.Length];
        /// <summary>Cumulative hit count over all rules (= number of rewritten resource references).</summary>
        public int TotalHits { get; private set; }

        public AssetNames(UndertaleData data)
        {
            var sprites = data.Sprites ?? new List<UndertaleSprite>();
            var objects = data.GameObjects ?? new List<UndertaleGameObject>();
            var sounds = data.Sounds ?? new List<UndertaleSound>();
            var fonts = data.Fonts ?? new List<UndertaleFont>();
            var backgrounds = data.Backgrounds ?? new List<UndertaleBackground>();
            var rooms = data.Rooms ?? new List<UndertaleRoom>();

            _sprites = Build(sprites.Count, i => sprites[i].Name);
            _objects = Build(objects.Count, i => objects[i].Name);
            _sounds = Build(sounds.Count, i => sounds[i].Name);
            _fonts = Build(fonts.Count, i => fonts[i].Name);
            _backgrounds = Build(backgrounds.Count, i => backgrounds[i].Name);
            _rooms = Build(rooms.Count, i => rooms[i].Name);

            // The prefix lookbehind keeps things like my_sprite_index / c_audio_play_sound from being hit by mistake;
            // each rule only accepts its own explicit context, every other numeric reference is left alone.
            _rules = new[]
            {
                new Rule(new Regex(@"(?<![A-Za-z0-9_.])with\s*\(\s*([0-9]+)\s*\)"), 1, _objects),
                new Rule(new Regex(@"(?<![A-Za-z0-9_])sprite_index\s*(?:=+|==|!=)\s*([0-9]+)"), 1, _sprites),
                new Rule(new Regex(@"(?<![A-Za-z0-9_])object_index\s*(?:==|!=)\s*([0-9]+)"), 1, _objects),
                new Rule(new Regex(@"(?<![A-Za-z0-9_])room\s*(?:==|!=|=)\s*([0-9]+)"), 1, _rooms),
                new Rule(new Regex(@"(?<![A-Za-z0-9_])instance_create_depth\(([^)]*),\s*([0-9]+)\s*\)"), 2, _objects),
                new Rule(new Regex(@"(?<![A-Za-z0-9_])instance_create_layer\(([^,]*),([^,]*),([^,]*),\s*([0-9]+)\s*\)"), 4, _objects),
                new Rule(new Regex(@"(?<![A-Za-z0-9_])audio_play_sound\(\s*([0-9]+)"), 1, _sounds),
                new Rule(new Regex(@"(?<![A-Za-z0-9_])sound_play\(\s*([0-9]+)"), 1, _sounds),
            };
        }

        /// <summary>Rewrites the allowed spots of a whole decompiled text from index to name; hits = number of successful replacements.</summary>
        public string Apply(string text, out int hits)
        {
            hits = 0;
            if (text.Length == 0) return text;
            var cur = text;
            string? mask = null;   // String/comment mask; reusable when the text is unchanged
            for (int r = 0; r < _rules.Length; r++)
            {
                var rule = _rules[r];
                mask ??= Mask(cur);
                var ms = rule.Re.Matches(mask);
                if (ms.Count == 0) continue;
                var sb = new StringBuilder(cur.Length + 16);
                int pos = 0, n = 0;
                foreach (Match m in ms)
                {
                    var g = m.Groups[rule.Group];
                    var name = Lookup(rule.Table, g.Value);
                    if (name == null) continue;   // Not found: keep it as is
                    sb.Append(cur, pos, g.Index - pos).Append(name);
                    pos = g.Index + g.Length;
                    n++;
                }
                if (n == 0) continue;
                sb.Append(cur, pos, cur.Length - pos);
                cur = sb.ToString();
                hits += n;
                RuleHits[r] += n;
                mask = null;   // The text changed, so later rules need a fresh mask
            }
            TotalHits += hits;
            return cur;
        }

        /// <summary>Full assets.tsv: kind / index / name, listing all six asset kinds (including empty-name rows, for agent lookups).</summary>
        public string AssetsTsv()
        {
            var sb = new StringBuilder(64 * 1024);
            sb.Append("kind\tindex\tname\r\n");
            AppendTable(sb, "sprite", _sprites);
            AppendTable(sb, "gameobject", _objects);
            AppendTable(sb, "sound", _sounds);
            AppendTable(sb, "font", _fonts);
            AppendTable(sb, "background", _backgrounds);
            AppendTable(sb, "room", _rooms);
            return sb.ToString();
        }

        /// <summary>One-line statistics for the console, e.g. "with=806 sprite_index=944 ... total=2352".</summary>
        public string HitSummary()
        {
            var parts = new List<string>(RuleNames.Length);
            for (int i = 0; i < RuleNames.Length; i++)
                if (RuleHits[i] > 0) parts.Add(RuleNames[i] + "=" + RuleHits[i]);
            return string.Join(" ", parts) + " total=" + TotalHits;
        }

        private static void AppendTable(StringBuilder sb, string kind, string[] names)
        {
            for (int i = 0; i < names.Length; i++)
                sb.Append(kind).Append('\t').Append(i).Append('\t').Append(names[i]).Append("\r\n");
        }

        private static string[] Build(int count, Func<int, UndertaleString?> at)
        {
            var a = new string[count];
            for (int i = 0; i < count; i++) a[i] = GameData.Name(at(i));
            return a;
        }

        /// <summary>
        /// Masks string literals and comments wholesale into an equal-length U+0001. The mask length equals the original, so match indexes can be
        /// mapped straight back to the original; that way text such as "sprite_index = 12" inside strings/comments is never changed.
        /// </summary>
        private static string Mask(string s)
        {
            var a = s.ToCharArray();
            int i = 0, n = a.Length;
            while (i < n)
            {
                char ch = a[i];
                if (ch == '"' || ch == '\'')
                {
                    int j = i + 1;
                    while (j < n && a[j] != ch)
                    {
                        if (a[j] == '\\') { j++; if (j >= n) break; }   // Supports escapes such as \"
                        j++;
                    }
                    j = Math.Min(n, j + 1);
                    for (int k = i; k < j; k++) a[k] = '\u0001';
                    i = j;
                }
                else if (ch == '/' && i + 1 < n && a[i + 1] == '/')
                {
                    int j = i;
                    while (j < n && a[j] != '\n') j++;
                    for (int k = i; k < j; k++) a[k] = '\u0001';
                    i = j;
                }
                else if (ch == '/' && i + 1 < n && a[i + 1] == '*')
                {
                    int j = i + 2;
                    while (j + 1 < n && !(a[j] == '*' && a[j + 1] == '/')) j++;
                    j = Math.Min(n, j + 2);
                    for (int k = i; k < j; k++) a[k] = '\u0001';
                    i = j;
                }
                else i++;
            }
            return new string(a);
        }

        /// <summary>Index -> name; returns null (keep the number) when out of range, the name is empty, or the name is not directly usable as a GML identifier.</summary>
        private static string? Lookup(string[] table, string digits)
        {
            if (digits.Length == 0 || digits.Length > 9) return null;
            for (int k = 0; k < digits.Length; k++)
                if (digits[k] < '0' || digits[k] > '9') return null;
            int idx = int.Parse(digits, CultureInfo.InvariantCulture);
            if (idx < 0 || idx >= table.Length) return null;
            var name = table[idx];
            return IsGmlIdent(name) ? name : null;
        }

        // Asset names occasionally contain spaces/Chinese, which would be a syntax error once pasted into code - those are not rewritten.
        private static bool IsGmlIdent(string? s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            char c0 = s![0];
            if (!((c0 >= 'A' && c0 <= 'Z') || (c0 >= 'a' && c0 <= 'z') || c0 == '_')) return false;
            for (int i = 1; i < s.Length; i++)
            {
                char c = s[i];
                if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_'))
                    return false;
            }
            return true;
        }
    }

    /// <summary>
    /// File-name sanitizing. Besides replacing illegal characters it must also cap the length: ch5 contains nested anonymous function names
    /// (gml_Script_anon_anon_... up to 300+ characters) that would hit Windows MAX_PATH if used as file names directly.
    /// When too long, keep the first 90 characters + a 10-digit content hash, which stays unique and reproducible; the full codeName is in index.tsv.
    /// </summary>
    private static string Safe(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
            sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.' ? c : '_');
        var s = sb.Length == 0 ? "unnamed" : sb.ToString();
        if (s.Length > 100)
        {
            var h = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(name)));
            s = s.Substring(0, 90) + "_" + h.Substring(0, 10);
        }
        return s;
    }
}
