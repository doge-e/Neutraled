using System.Drawing;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// 八方向（顺序即规则数组下标，也是 <see cref="AutoTile.Offsets"/> 的顺序）。
/// </summary>
public enum AutoTileDirection
{
    Up = 0,
    UpRight = 1,
    Right = 2,
    DownRight = 3,
    Down = 4,
    DownLeft = 5,
    Left = 6,
    UpLeft = 7,
}

/// <summary>
/// 一条自动拼接规则：中心格该是哪个 tile，以及它八个方向上「应当」是哪个 tile。
///
/// 为什么是手工规则表，而不是 Lönn 那种 8 位邻接掩码：
/// DELTARUNE 的 tileset 是 GameMaker Studio 2 导出的普通「一张图 + tile 尺寸」，
/// 每个 tile 只有 id 和 3 个变换位（bit28-30），**没有任何邻接/掩码元数据**。
/// Lönn 的 8 位掩码来自 Celeste 的 tileset 元数据文件，DELTARUNE 里并不存在；
/// 想凭空推断「哪 8 个 tile 属于同一套拼接块」只能靠猜，而猜错会直接改坏原版美术。
/// 所以第一期只支持**白名单**：只有玩家在瓦片调色板里明确「设为拼接块」的 tile
/// 才参与替换，且默认开关关闭（见 docs/MER_Loenn_GAP.md §P0-6 / §4.4）。
/// </summary>
public sealed class AutoTileRule
{
    /// <summary>规则名（显示用，例如「草地中心」）。</summary>
    public string Name { get; set; } = "";

    /// <summary>中心格的 tile id（必须 &gt; 0）。</summary>
    public int CenterTileId { get; set; }

    /// <summary>
    /// 八个方向期望的 tile id，下标见 <see cref="AutoTileDirection"/>。
    /// 0（或负数）= 该方向不约束，不做任何检查与写入。
    /// </summary>
    public int[] NeighborTileIds { get; set; } = new int[AutoTile.DirectionCount];

    /// <summary>用户在规则对话框里手工勾掉的「忽略方向」（与 NeighborTileIds[d] == 0 等价）。</summary>
    public bool[] IgnoredDirections { get; set; } = new bool[AutoTile.DirectionCount];

    /// <summary>
    /// 学习这条规则时使用的置信度阈值（0..1）；0 = 手工创建的规则，或旧版文件没记录。
    /// 写进 JSON，方便日后回看「这条规则是几成把握学出来的」。
    /// </summary>
    public double Confidence { get; set; }

    /// <summary>学习这条规则时中心 tile 的样本数；0 = 手工规则。</summary>
    public int SampleCount { get; set; }

    /// <summary>有效约束方向数（越大越「具体」，歧义时优先）。不写进 JSON。</summary>
    [JsonIgnore]
    public int ConstraintCount => AutoTile.CountConstraints(this);
}

/// <summary>
/// 一个 tileset 的全部自动拼接规则。落盘在
/// &lt;游戏根&gt;\Neutraled\editor\autotile\&lt;tileset&gt;.json（见 <see cref="AutoTile.RulePath"/>）。
/// </summary>
public sealed class AutoTileRuleSet
{
    public const int CurrentVersion = 1;

    /// <summary>格式版本。读取时容忍未知字段、也容忍未来版本（尽力解析，不抛）。</summary>
    public int Version { get; set; } = CurrentVersion;

    /// <summary>tileset 名（= 背景资源的名字，去掉非法文件名字符）。</summary>
    public string Tileset { get; set; } = "";

    public List<AutoTileRule> Rules { get; set; } = new();
}

/// <summary>
/// 瓦片自动拼接（P0-6a 第一期）：纯逻辑 + 手工规则表的读写。
/// 设计原则（宁可窄而正确）：
/// - 只在**确认过的** tile 上工作（白名单）；规则表为空时什么都不做；
/// - 落笔后只看落笔格及其 8 邻域，绝不全房间扫描；
/// - **只补空格**，已存在的非空 tile 一律不覆盖（保护原版美术）；
/// - 每个落笔格最多向下扩两层（maxDepth = 2），幂等（重复调用返回 0）；
/// - 本类不碰 undo 栈：一次落笔的所有改动由调用方（CanvasPanel）用同一条 undo 包住。
/// </summary>
public static class AutoTile
{
    public const int DirectionCount = 8;

    /// <summary>八个方向的格偏移，顺序与 <see cref="AutoTileDirection"/> 一致。</summary>
    public static readonly (int Dx, int Dy)[] Offsets =
    {
        (0, -1),   // Up
        (1, -1),   // UpRight
        (1, 0),    // Right
        (1, 1),    // DownRight
        (0, 1),    // Down
        (-1, 1),   // DownLeft
        (-1, 0),   // Left
        (-1, -1),  // UpLeft
    };

    private const int MaxRegionSize = 4;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = null,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    // ------------------------------------------------------------ 方向与邻域

    /// <summary>格偏移 → 方向下标；不在八邻域内返回 -1。</summary>
    public static int DirectionIndex(int dx, int dy)
    {
        for (int i = 0; i < DirectionCount; i++)
        {
            if (Offsets[i].Dx == dx && Offsets[i].Dy == dy) return i;
        }
        return -1;
    }

    /// <summary>方向的中文名（规则对话框与日志用）。</summary>
    public static string DirectionName(AutoTileDirection direction)
    {
        return direction switch
        {
            AutoTileDirection.Up => "上",
            AutoTileDirection.UpRight => "右上",
            AutoTileDirection.Right => "右",
            AutoTileDirection.DownRight => "右下",
            AutoTileDirection.Down => "下",
            AutoTileDirection.DownLeft => "左下",
            AutoTileDirection.Left => "左",
            AutoTileDirection.UpLeft => "左上",
            _ => direction.ToString(),
        };
    }

    /// <summary>读某格 8 邻域的 tile id（越界或空格 = 0）。</summary>
    public static int[] ReadNeighbors(UndertaleRoom.Layer? layer, int x, int y)
    {
        var ids = new int[DirectionCount];
        if (layer == null) return ids;
        for (int d = 0; d < DirectionCount; d++)
        {
            ids[d] = NativeTiles.TileId(NativeTiles.Get(layer, x + Offsets[d].Dx, y + Offsets[d].Dy));
        }
        return ids;
    }

    /// <summary>
    /// 该规则在某方向上是否「有约束」：没有被忽略，且期望 tile id &gt; 0。
    /// 空/未定义邻居（0）永远视为不约束。
    /// </summary>
    public static bool IsConstrained(AutoTileRule? rule, AutoTileDirection direction)
    {
        if (rule == null) return false;
        int i = (int)direction;
        if (i < 0 || i >= DirectionCount) return false;
        var ids = rule.NeighborTileIds;
        if (ids == null || i >= ids.Length) return false;
        var ignored = rule.IgnoredDirections;
        if (ignored != null && i < ignored.Length && ignored[i]) return false;
        return ids[i] > 0;
    }

    /// <summary>有效约束方向数（歧义时「更具体者优先」的依据）。</summary>
    public static int CountConstraints(AutoTileRule? rule)
    {
        if (rule == null) return 0;
        int n = 0;
        for (int d = 0; d < DirectionCount; d++)
        {
            if (IsConstrained(rule, (AutoTileDirection)d)) n++;
        }
        return n;
    }

    /// <summary>
    /// 纯函数：邻域是否满足这条规则。约束方向要求 tile id 完全相等，
    /// 非约束方向（0 / 被忽略 / 数组缺项）不参与比较。空邻居（0）不满足任何约束方向。
    /// </summary>
    public static bool Match(AutoTileRule? rule, IReadOnlyList<int>? neighborIds)
    {
        if (rule == null || neighborIds == null) return false;
        for (int d = 0; d < DirectionCount; d++)
        {
            if (!IsConstrained(rule, (AutoTileDirection)d)) continue;
            int actual = d < neighborIds.Count ? neighborIds[d] : 0;
            if (actual != rule.NeighborTileIds[d]) return false;
        }
        return true;
    }

    /// <summary>
    /// 纯函数：在「中心 id == centerTileId」的规则里挑最合适的一条。
    /// 先按约束数降序，再按声明顺序（相等时保留先出现的），返回第一条 Match 的规则。
    /// 没有任何规则命中 → null。
    /// </summary>
    public static AutoTileRule? FindBestRule(AutoTileRuleSet? ruleSet, int centerTileId, IReadOnlyList<int>? neighborIds)
    {
        if (ruleSet?.Rules == null || neighborIds == null) return null;
        AutoTileRule? best = null;
        int bestCount = -1;
        foreach (var rule in ruleSet.Rules)
        {
            if (rule == null || rule.CenterTileId != centerTileId) continue;
            int count = CountConstraints(rule);
            if (count < bestCount) continue;
            if (!Match(rule, neighborIds)) continue;
            if (count > bestCount)
            {
                best = rule;
                bestCount = count;
            }
        }
        return best;
    }

    /// <summary>
    /// 纯函数：判定这个中心格在给定邻域下是否「合规」，合规时返回该格应当保留的 tile id，
    /// 没有可命中的规则时返回 null（调用方据此不做任何改动）。
    /// 注意：第一期不会主动替换中心格本身 —— FixNeighbors 只补空格。
    /// </summary>
    public static int? Resolve(AutoTileRuleSet? ruleSet, int centerTileId, IReadOnlyList<int>? neighborIds)
    {
        var rule = FindBestRule(ruleSet, centerTileId, neighborIds);
        return rule?.CenterTileId;
    }

    /// <summary>该中心 tile 是否有任何规则（白名单判断）。</summary>
    public static bool IsKnownCenter(AutoTileRuleSet? ruleSet, int centerTileId)
    {
        if (ruleSet?.Rules == null) return false;
        foreach (var rule in ruleSet.Rules)
        {
            if (rule != null && rule.CenterTileId == centerTileId) return true;
        }
        return false;
    }

    /// <summary>约束最多的规则（用于补全时的模板）。没有规则返回 null。</summary>
    public static AutoTileRule? FindTemplateByCenter(AutoTileRuleSet? ruleSet, int centerTileId)
    {
        if (ruleSet?.Rules == null) return null;
        AutoTileRule? best = null;
        int bestCount = -1;
        foreach (var rule in ruleSet.Rules)
        {
            if (rule == null || rule.CenterTileId != centerTileId) continue;
            int count = CountConstraints(rule);
            if (count > bestCount)
            {
                best = rule;
                bestCount = count;
            }
        }
        return best;
    }

    // ------------------------------------------------------------ 从调色板区域生成规则

    /// <summary>
    /// 从调色板里框选的一块 N×N 区域生成规则（3×3 或 4×4）。
    /// 3×3：中心固定为 (1,1)，四角四边一一对应 8 方向；
    /// 4×4：中心可以是四个中间格之一，**只取与中心紧邻（切比雪夫距离 1）的一圈**，
    ///       更外圈的格子忽略（第一期保守策略：说不清角映射时不猜）。
    /// 区域的 tile id 为 0（空格）的方向视为不约束。中心格 id &lt;= 0 时返回 null。
    /// </summary>
    public static AutoTileRule? FromRegion(string name, int size, int centerCol, int centerRow, IReadOnlyList<int>? regionTileIds)
    {
        if (size != 3 && size != MaxRegionSize) return null;
        if (regionTileIds == null || regionTileIds.Count < size * size) return null;
        if (centerCol < 0 || centerCol >= size || centerRow < 0 || centerRow >= size) return null;
        int center = regionTileIds[centerRow * size + centerCol];
        if (center <= 0) return null;

        var rule = new AutoTileRule { Name = name ?? "", CenterTileId = center };
        for (int row = 0; row < size; row++)
        {
            for (int col = 0; col < size; col++)
            {
                int dx = col - centerCol;
                int dy = row - centerRow;
                if (dx == 0 && dy == 0) continue;
                if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1) continue; // 4×4 的外圈直接忽略
                int dir = DirectionIndex(dx, dy);
                if (dir < 0) continue;
                int id = regionTileIds[row * size + col];
                if (id <= 0)
                {
                    rule.NeighborTileIds[dir] = 0;
                    rule.IgnoredDirections[dir] = true;
                    continue;
                }
                rule.NeighborTileIds[dir] = id;
                rule.IgnoredDirections[dir] = false;
            }
        }
        return rule;
    }

    // ------------------------------------------------------------ 落笔后的邻域修正

    /// <summary>
    /// 落笔后修正邻域（第一期核心）。
    /// - 只处理 paintedCells（刚落笔的格）以及由它们补出来的格，绝不全房间扫描；
    /// - 中心格必须是白名单里的 tile；邻域已经满足某条规则 → 不动；
    /// - 否则用该中心「约束最多」的规则做模板，把**仍是空格**的约束方向补成规则要求的 tile；
    /// - 已经非空的格一律不覆盖（宁可少补，也不改坏原版美术）；
    /// - 补出来的格再作为中心向下处理一层，最多 2 层（paintedCells 深度 0，补出的格深度 1），
    ///   因此不会无限扩散；
    /// - 幂等：重复调用时要么邻域已匹配、要么没有空格可补，返回 0。
    /// 本方法不碰 undo 栈，调用方负责用一条 undo 包住整次落笔。
    /// </summary>
    public static int FixNeighbors(UndertaleRoom? room, UndertaleRoom.Layer? layer, IEnumerable<Point>? paintedCells,
        AutoTileRuleSet? ruleSet, int maxDepth = 2)
    {
        if (room == null || layer == null || paintedCells == null) return 0;
        if (ruleSet?.Rules == null || ruleSet.Rules.Count == 0) return 0;
        if (!NativeTiles.IsNative(layer) || maxDepth <= 0) return 0;

        var queue = new Queue<(int X, int Y, int Depth)>();
        var seen = new HashSet<(int X, int Y)>();
        foreach (var cell in paintedCells)
        {
            if (seen.Add((cell.X, cell.Y))) queue.Enqueue((cell.X, cell.Y, 0));
        }

        int changed = 0;
        while (queue.Count > 0)
        {
            var (x, y, depth) = queue.Dequeue();
            int center = NativeTiles.TileId(NativeTiles.Get(layer, x, y));
            if (center <= 0) continue; // 空中心（0 = 空格）不参与匹配

            var neighbors = ReadNeighbors(layer, x, y);
            if (FindBestRule(ruleSet, center, neighbors) != null) continue; // 邻域已合规

            var template = FindTemplateByCenter(ruleSet, center);
            if (template == null) continue; // 白名单外

            for (int d = 0; d < DirectionCount; d++)
            {
                if (!IsConstrained(template, (AutoTileDirection)d)) continue;
                int nx = x + Offsets[d].Dx;
                int ny = y + Offsets[d].Dy;
                if (NativeTiles.TileId(NativeTiles.Get(layer, nx, ny)) != 0) continue; // 已有内容不覆盖
                uint value = NativeTiles.Value(template.NeighborTileIds[d], 0);
                if (!WriteCell(layer, nx, ny, value)) continue;
                changed++;
                if (depth + 1 < maxDepth && seen.Add((nx, ny))) queue.Enqueue((nx, ny, depth + 1));
            }
        }

        if (changed > 0) layer.TilesData!.TileDataUpdated();
        return changed;
    }

    /// <summary>写一个格子但不立刻 TileDataUpdated（批量最后由 FixNeighbors 统一调一次，避免逐格全量重算）。</summary>
    private static bool WriteCell(UndertaleRoom.Layer layer, int x, int y, uint value)
    {
        var rows = layer.TilesData?.TileData;
        if (rows == null || y < 0 || y >= rows.Length) return false;
        var row = rows[y];
        if (row == null || x < 0 || x >= row.Length) return false;
        row[x] = value;
        return true;
    }

    // ------------------------------------------------------------ 规则表 IO

    /// <summary>
    /// tileset 的规则文件名（= 背景资源名去掉非法文件名字符）。空名回落 "default"。
    /// </summary>
    public static string TilesetKey(UndertaleBackground? background)
    {
        string raw = background == null ? "" : GameData.Name(background.Name);
        return SanitizeFileName(raw);
    }

    /// <summary>把任意名字收拾成安全的文件名（保留字母数字与 - _ .，其余换 _）。</summary>
    public static string SanitizeFileName(string? name)
    {
        var sb = new StringBuilder();
        foreach (char ch in name ?? "")
        {
            if (char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' || ch == '.') sb.Append(ch);
            else sb.Append('_');
        }
        var s = sb.ToString().Trim('_', '.', ' ');
        return s.Length == 0 ? "default" : s;
    }

    /// <summary>写盘目录：游戏根优先（与 Neutraled/editor 下其它产物一致）；没有游戏根时退到 %LOCALAPPDATA%。</summary>
    public static string PrimaryDirectory(string? gameRoot)
    {
        if (!string.IsNullOrWhiteSpace(gameRoot))
        {
            return Path.Combine(gameRoot!, "Neutraled", "editor", "autotile");
        }
        return LocalDirectory();
    }

    /// <summary>%LOCALAPPDATA%\DRMapEditor\autotile（与 logs 同根，见 Program.cs）。</summary>
    public static string LocalDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DRMapEditor", "autotile");

    /// <summary>%APPDATA%\Neutraled\autotile（与 Keymap 的 %APPDATA%\Neutraled 同根，只读容错用）。</summary>
    public static string AppDataDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Neutraled", "autotile");

    /// <summary>规则文件的主路径（写入位置）。</summary>
    public static string RulePath(string tilesetKey, string? gameRoot = null) =>
        Path.Combine(PrimaryDirectory(gameRoot), SanitizeFileName(tilesetKey) + ".json");

    /// <summary>读取候选路径：游戏根 → 本地 → APPDATA（去重，保持优先级）。</summary>
    public static IReadOnlyList<string> CandidatePaths(string tilesetKey, string? gameRoot = null)
    {
        string file = SanitizeFileName(tilesetKey) + ".json";
        var list = new List<string>();
        void Add(string path)
        {
            if (!list.Contains(path, StringComparer.OrdinalIgnoreCase)) list.Add(path);
        }
        if (!string.IsNullOrWhiteSpace(gameRoot)) Add(Path.Combine(gameRoot!, "Neutraled", "editor", "autotile", file));
        Add(Path.Combine(LocalDirectory(), file));
        Add(Path.Combine(AppDataDirectory(), file));
        return list;
    }

    /// <summary>
    /// 读一个 tileset 的规则表：按候选路径找第一个存在且解析出规则的；都失败则返回空表
    /// （空表 = 关闭自动拼接效果，绝不抛异常）。
    /// </summary>
    public static AutoTileRuleSet Load(string tilesetKey, string? gameRoot = null)
    {
        foreach (var path in CandidatePaths(tilesetKey, gameRoot))
        {
            if (!File.Exists(path)) continue;
            var set = LoadFile(path);
            if (set.Rules.Count > 0) return set;
        }
        return new AutoTileRuleSet { Tileset = SanitizeFileName(tilesetKey) };
    }

    /// <summary>
    /// 读规则文件。损坏（JSON 语法错、类型错）时打印一行日志并返回空表；未知字段自动忽略，
    /// 缺失字段用默认值补齐（version &lt;= 0 补成当前版本），因此旧/新文件都不会让编辑器崩。
    /// </summary>
    public static AutoTileRuleSet LoadFile(string path)
    {
        try
        {
            string json = File.ReadAllText(path);
            var set = JsonSerializer.Deserialize<AutoTileRuleSet>(json, JsonOptions);
            return Normalize(set, Path.GetFileNameWithoutExtension(path));
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                   ex is JsonException || ex is NotSupportedException)
        {
            Console.Error.WriteLine($"[autotile] load failed: {path}: {ex.Message}");
            return new AutoTileRuleSet();
        }
    }

    /// <summary>写规则表：默认写到 <see cref="RulePath"/>；失败只打日志返回 false，不影响编辑器其它功能。</summary>
    public static bool Save(AutoTileRuleSet? set, string? gameRoot = null, string? path = null)
    {
        if (set == null) return false;
        Normalize(set, set.Tileset);
        try
        {
            string target = path ?? RulePath(set.Tileset, gameRoot);
            string? dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(target, JsonSerializer.Serialize(set, JsonOptions));
            return true;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
        {
            Console.Error.WriteLine($"[autotile] save failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>补齐/裁剪规则里的定长数组，容忍手写或旧版 JSON（version 不匹配也按尽力解析）。</summary>
    public static AutoTileRuleSet Normalize(AutoTileRuleSet? set, string tilesetKey)
    {
        set ??= new AutoTileRuleSet();
        if (string.IsNullOrWhiteSpace(set.Tileset)) set.Tileset = SanitizeFileName(tilesetKey);
        if (set.Version <= 0) set.Version = AutoTileRuleSet.CurrentVersion;
        set.Rules ??= new List<AutoTileRule>();
        foreach (var rule in set.Rules)
        {
            if (rule == null) continue;
            rule.Name ??= "";
            rule.NeighborTileIds = PadInts(rule.NeighborTileIds);
            rule.IgnoredDirections = PadBools(rule.IgnoredDirections);
            if (double.IsNaN(rule.Confidence)) rule.Confidence = 0d;
            rule.Confidence = Math.Clamp(rule.Confidence, 0d, 1d);
            if (rule.SampleCount < 0) rule.SampleCount = 0;
        }
        return set;
    }

    private static int[] PadInts(int[]? values)
    {
        var result = new int[DirectionCount];
        if (values != null)
        {
            int n = Math.Min(values.Length, DirectionCount);
            for (int i = 0; i < n; i++) result[i] = values[i] > 0 ? values[i] : 0;
        }
        return result;
    }

    private static bool[] PadBools(bool[]? values)
    {
        var result = new bool[DirectionCount];
        if (values != null)
        {
            int n = Math.Min(values.Length, DirectionCount);
            for (int i = 0; i < n; i++) result[i] = values[i];
        }
        return result;
    }

    /// <summary>规则集里所有出现的 tile id（调试/日志用，去重排序）。</summary>
    public static List<int> AllTileIds(AutoTileRuleSet? set)
    {
        var ids = new SortedSet<int>();
        if (set?.Rules == null) return ids.ToList();
        foreach (var rule in set.Rules)
        {
            if (rule == null) continue;
            if (rule.CenterTileId > 0) ids.Add(rule.CenterTileId);
            var neighbors = rule.NeighborTileIds;
            if (neighbors == null) continue;
            for (int d = 0; d < neighbors.Length; d++)
            {
                if (neighbors[d] > 0 && IsConstrained(rule, (AutoTileDirection)d)) ids.Add(neighbors[d]);
            }
        }
        return ids.ToList();
    }
}
