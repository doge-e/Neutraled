using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// 全量反编译导出（agent 模式的静态层）：data.win -> 可 grep 的 .gml 文本树 + 元数据。
///
/// 产出结构（outDir 下）：
///   scripts/&lt;name&gt;.gml        脚本资源（root 条目）
///   objects/&lt;name&gt;.gml        对象事件，内部按 // ======== Event_N ======== 分段
///   rooms/&lt;name&gt;.gml          房间创建代码 + 实例创建/预创建代码
///   child/&lt;name&gt;.gml          子条目（匿名函数 / 协程包装）：内容 = 所属 root 的完整反编译
///   orphan/&lt;name&gt;.gml        未被上面几类引用的 root 代码条目（兜底）
///   index.tsv                 每条代码一行：kind owner event codeName rootName relpath chars sha1
///   strings.txt / functions.txt / globals.txt
///   summary.txt / failures.txt
///   assets.tsv                索引 -> 名字反查表（sprite / object / sound / font / background / room）
///
/// 关键点：Underanalyzer 只能反编译 root 条目（ParentEntry == null），子条目必须追溯到 root，
/// 否则一律抛 "Expected code entry to be root level"。子条目的函数体本来就在 root 文本里，
/// 所以 child/ 里存 root 全文 + 头注释，保证单文件自包含。
///
/// 名字解析（默认开启，--no-names 关闭）：反编译文本里的资源引用全是数字索引（with (351) /
/// sprite_index = 121），agent 读不懂，抄进 mod 还会因为部署后资源索引变化指错资源。这里按 data.win
/// 的资产表在这些「语法上确定取资源索引」的位置换成名字。硬约束：绝不做全局数字替换
/// （depth / image_index / room_speed / 数组下标 / 循环计数器一律保留数字），查不到名字也保留数字。
///
/// 只读 data.win，不写回。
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

    /// <summary>被改写过的 .gml 文件头注释：明确告诉读的人「原版不是这样」，--no-names 时不加。</summary>
    private const string NamesNote = "// 资源索引已按 data.win 解析为名字（解析不到则保留数字）\n";

    public static int Run(string[] args)
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine("用法: ntl-gui.exe mapedit " + Usage);
            Console.Error.WriteLine("  把 data.win 里所有代码条目反编译成 .gml 文本树，供 grep/agent 使用（只读）。");
            return 2;
        }

        var src = Path.GetFullPath(args[1]);
        var outDir = Path.GetFullPath(args[2]);
        if (!File.Exists(src))
        {
            Console.Error.WriteLine("[错误] data.win 不存在: " + src);
            return 2;
        }

        string only = "all";
        bool namesEnabled = true;   // 默认把资源索引解析成名字；--no-names 只用于对比原始输出
        for (int i = 3; i < args.Length; i++)
        {
            if (args[i] == "--only" && i + 1 < args.Length) { only = args[++i].ToLowerInvariant(); continue; }
            if (args[i] == "--no-names") { namesEnabled = false; continue; }
            Console.Error.WriteLine("[错误] 未知参数: " + args[i]);
            Console.Error.WriteLine("用法: ntl-gui.exe mapedit " + Usage);
            return 2;
        }

        var sw = Stopwatch.StartNew();
        // 来源身份：MER 据此判断缓存树是否还对应当前 data.win（每次部署都会重写 data.win）。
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
        catch { /* 拿不到身份就留空，读取方按「未校验」处理 */ }
        Console.WriteLine("[dump-code] 读取 " + src + " (" + (new FileInfo(src).Length / 1024) + " KB)");
        GameData gd;
        try
        {
            // 用 GameData 而不是裸 UndertaleData：它内部调用 room.SetupRoom()，房间层/实例代码才会就位。
            gd = new GameData(src);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[错误] 读取 data.win 失败: " + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
        var data = gd.Data;
        Console.WriteLine($"[dump-code] 载入完成 {sw.ElapsedMilliseconds} ms: 代码 {data.Code?.Count ?? 0} / 脚本 {data.Scripts?.Count ?? 0} / 对象 {data.GameObjects?.Count ?? 0} / 房间 {data.Rooms?.Count ?? 0}");

        // 索引 -> 名字表无论开关都建：assets.tsv 要给 agent 反查，--no-names 只是不往 .gml 里写名字。
        var names = new AssetNames(data);
        Console.WriteLine("[dump-code] 名字解析" + (namesEnabled ? "开启" : "关闭 --no-names（保留数字索引）") +
            $": 精灵 {names.SpriteCount} / 对象 {names.ObjectCount} / 声音 {names.SoundCount} / 字体 {names.FontCount} / 背景 {names.BackgroundCount} / 房间 {names.RoomCount}");

        var vc = new VanillaCode(data, src);
        foreach (var sub in new[] { "scripts", "objects", "rooms", "child", "orphan" })
            Directory.CreateDirectory(Path.Combine(outDir, sub));

        var index = new StringBuilder("kind\towner\tevent\tcodeName\trootCodeName\trelpath\tchars\tsha1\r\n");
        var done = new HashSet<UndertaleCode>();     // 已产出文本的 root 条目
        var failures = new HashSet<string>(StringComparer.Ordinal);
        int total = 0, totalChars = 0, empty = 0;

        // 子条目 -> root（Underanalyzer 只认 root）
        UndertaleCode Root(UndertaleCode c)
        {
            int guard = 0;
            while (c.ParentEntry != null && guard++ < 64) c = c.ParentEntry;
            return c;
        }

        // 名字解析后的文本按 root 缓存：同一个 root 会被 root / child / orphan 多处复用，
        // 不缓存的话同一份几万字的脚本要重复跑 8 遍正则。
        var named = new Dictionary<UndertaleCode, (string? Text, int Hits)>();

        // 返回（按需解析成名字的）文本；hits = 本段文本里成功替换的资源引用数（0 = 一个字都没动）。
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

        // 子条目单独落盘（内容 = root 全文），返回相对路径；root 条目本身不在这里写。
        string? WriteChild(UndertaleCode code, UndertaleCode root, string text, int hits)
        {
            if (code == root) return null;
            var name = GameData.Name(code.Name);
            var rel = "child/" + Safe(name) + ".gml";
            var body = (hits > 0 ? NamesNote : "") +
                       "// 子条目 " + name + "\n// 所属 root: " + GameData.Name(root.Name) +
                       "\n// 下面是 root 的完整反编译（子函数体就在其中）\n\n" + text;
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
            Console.WriteLine($"[dump-code] scripts: {n} 个（另有 {nc} 个子条目）");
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
                if (fileHits > 0) body = NamesNote + body;   // 只有真改过名字的文件才加说明行
                File.WriteAllText(Path.Combine(outDir, rel), body, Utf8);
                foreach (var (evName, code, text) in pending) Emit("object", name, evName, code, code, rel, text);
                n++;
            }
            Console.WriteLine($"[dump-code] objects: {n} 个对象 / {evs} 个事件（另有 {nc} 个子条目）");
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

                if (room.CreationCodeId != null) AddPart("房间创建代码", room.CreationCodeId);

                if (room.Layers != null)
                {
                    foreach (var layer in room.Layers)
                    {
                        var insts = layer.InstancesData?.Instances;
                        if (insts == null) continue;
                        foreach (var inst in insts)
                        {
                            var oname = GameData.Name(inst.ObjectDefinition?.Name);
                            if (inst.CreationCode != null) AddPart("实例 #" + inst.InstanceID + " " + oname + " 创建", inst.CreationCode);
                            if (inst.PreCreateCode != null) AddPart("实例 #" + inst.InstanceID + " " + oname + " PreCreate", inst.PreCreateCode);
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
            Console.WriteLine($"[dump-code] rooms: {n} 个房间 / {parts} 段代码");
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
            Console.WriteLine($"[dump-code] orphan: {n} 个 root（另有 {nc} 个子条目）");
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

        // 六类资产的索引 -> 名字反查表（纯元数据，--no-names 也全量写：它是给 agent 反查用的，
        // 和 .gml 里换不换名字无关）。
        File.WriteAllText(Path.Combine(outDir, "assets.tsv"), names.AssetsTsv(), Utf8);

        File.WriteAllText(Path.Combine(outDir, "index.tsv"), index.ToString(), Utf8);

        var failPath = Path.Combine(outDir, "failures.txt");
        if (failures.Count > 0) File.WriteAllText(failPath, string.Join("\r\n", failures), Utf8);

        var summary = new StringBuilder();
        summary.Append("source\t").Append(src).Append('\n');
        summary.Append(VanillaSource.KeyLength).Append('\t').Append(srcLen).Append('\n');
        summary.Append(VanillaSource.KeyMtime).Append('\t').Append(srcTicks).Append('\n');
        summary.Append(VanillaSource.KeySha1).Append('\t').Append(srcSha1).Append('\n');
        // 导出期间 data.win 被换掉（例如同时在部署）：这棵树可能是两版混合，明确标出来，别让它冒充一致版本。
        try
        {
            var now = new FileInfo(src);
            if (now.Exists && (now.Length != srcLen || now.LastWriteTimeUtc.Ticks != srcTicks))
            {
                summary.Append(VanillaSource.KeyChangedDuringExport).Append("\tyes\n");
                Console.Error.WriteLine("[警告] 导出期间 data.win 被修改过（大小/修改时间变了），这棵树可能混了两个版本；建议重新导出");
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

        Console.WriteLine($"[dump-code] 完成: {total} 条 / {totalChars} 字符 / 失败 {failures.Count} / {sw.ElapsedMilliseconds} ms");
        Console.WriteLine("[dump-code] 名字替换命中: " + names.HitSummary());
        Console.WriteLine("[dump-code] 输出: " + outDir);
        if (failures.Count > 0) Console.WriteLine("[dump-code] 失败明细: " + failPath);
        gd.Dispose();
        return failures.Count > 20 ? 1 : 0;
    }

    /// <summary>
    /// 索引 -> 名字表 + 上下文限定的替换器。data.win 里 with / sprite_index / room 等后面的数字
    /// 是资源表下标；直接抄进 mod 会在重新部署后指错资源（资源索引会变），所以落盘前换成名字。
    /// 只替换下面 8 种写死的上下文（RuleNames 的顺序），绝不全局替换数字 —— depth / image_index /
    /// room_speed / 数组下标 / 循环计数器都不能碰。查不到名字、或名字不是合法标识符时保留原数字
    /// （宁可少换，不可错换）。
    /// </summary>
    private sealed class AssetNames
    {
        /// <summary>替换规则名，顺序与内部规则表一致；用来出统计。</summary>
        public static readonly string[] RuleNames =
        {
            "with", "sprite_index", "object_index", "room",
            "instance_create_depth", "instance_create_layer", "audio_play_sound", "sound_play",
        };

        private sealed class Rule
        {
            public readonly Regex Re;
            public readonly int Group;       // 要替换成名字的捕获组（就是那个数字）
            public readonly string[] Table;  // 该规则对应的资产表（越界即查不到）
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

        /// <summary>各规则的累计命中数（下标同 RuleNames）。</summary>
        public int[] RuleHits { get; } = new int[RuleNames.Length];
        /// <summary>全部规则累计命中数（= 被改写的资源引用数）。</summary>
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

            // 前缀 lookbehind 防止 my_sprite_index / c_audio_play_sound 之类误伤；
            // 每条规则只认它那一个明确上下文，其余数字引用一概不动。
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

        /// <summary>把整段反编译文本里允许换的地方从索引换成名字；hits = 成功替换数。</summary>
        public string Apply(string text, out int hits)
        {
            hits = 0;
            if (text.Length == 0) return text;
            var cur = text;
            string? mask = null;   // 字符串/注释遮罩，文本没变时可复用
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
                    if (name == null) continue;   // 查不到就原样保留
                    sb.Append(cur, pos, g.Index - pos).Append(name);
                    pos = g.Index + g.Length;
                    n++;
                }
                if (n == 0) continue;
                sb.Append(cur, pos, cur.Length - pos);
                cur = sb.ToString();
                hits += n;
                RuleHits[r] += n;
                mask = null;   // 文本改过了，后面的规则要重新遮罩
            }
            TotalHits += hits;
            return cur;
        }

        /// <summary>assets.tsv 全文：kind / index / name，六类资产全列（含空名行，供 agent 反查）。</summary>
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

        /// <summary>控制台用的一行统计，例如 "with=806 sprite_index=944 ... 合计=2352"。</summary>
        public string HitSummary()
        {
            var parts = new List<string>(RuleNames.Length);
            for (int i = 0; i < RuleNames.Length; i++)
                if (RuleHits[i] > 0) parts.Add(RuleNames[i] + "=" + RuleHits[i]);
            return string.Join(" ", parts) + " 合计=" + TotalHits;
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
        /// 把字符串字面量和注释整段遮成等长的 U+0001。遮罩长度与原文一致，所以匹配下标可以直接
        /// 映射回原文；这样 "sprite_index = 12" 这种出现在字符串/注释里的文字绝不会被改。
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
                        if (a[j] == '\\') { j++; if (j >= n) break; }   // 支持 \" 之类的转义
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

        /// <summary>索引 -> 名字；越界、空名、或名字不能直接当 GML 标识符时返回 null（保留数字）。</summary>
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

        // 资产名偶尔会有空格/中文之类，直接塞进代码会变成语法错误 —— 这种就不换。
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
    /// 文件名安全化。除了替换非法字符，还必须限制长度：ch5 里存在嵌套匿名函数名
    /// （gml_Script_anon_anon_... 长达 300+ 字符），直接当文件名会撞 Windows MAX_PATH。
    /// 超长时保留前 90 字符 + 10 位内容哈希，保证唯一且可复现；完整 codeName 在 index.tsv 里。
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
