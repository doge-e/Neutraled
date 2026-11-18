using System.Text.Json;
using System.Text.RegularExpressions;

namespace NtlMapEdit;

/// <summary>
/// 一个「运行时创建点」：某段代码在某个条件下把目标对象 instance_create 出来。
/// 例：obj_town_mid_sans_w 由 obj_room_town_mid 的 <c>if (scr_sideb_active())</c> 分支创建。
/// </summary>
public sealed class SpawnSite
{
    /// <summary>被创建的对象名。</summary>
    public string Spawned = "";
    /// <summary>创建者：对象名（Kind=o）或房间名（Kind=r）。</summary>
    public string Creator = "";
    /// <summary>"o" = 对象事件，"r" = 房间创建代码。</summary>
    public string Kind = "o";
    /// <summary>源码里离创建调用最近的一条 if 条件（可能为空）。</summary>
    public string Condition = "";
    /// <summary>该创建调用在 dump 文件里的行号（仅供人读）。</summary>
    public int Line;

    public string KindText => Kind == "r" ? "房间" : "对象";

    /// <summary>给表格显示的一行：创建者 · 条件。</summary>
    public string Where => Creator + (Condition.Length > 0 ? " · " + Condition : "");
}

/// <summary>
/// 动态实例索引 —— 回答「这个对象不是房间里摆的，那它是谁在什么时候创建的」。
///
/// 为什么需要：很多实体的对白/战斗挂在「由房间控制器按剧情分支动态创建」的对象上
/// （例：ch5 room_town_mid 的 obj_town_mid_sans_w 只在 scr_sideb_active() 为真时出现）。
/// 这类对象在房间实例表里一条都没有，光靠静态实例反查会得到「0 个房间」，用户就点不开。
/// 有了创建点，MER 就能两跳定位：台词所属对象 → 创建者对象 → 创建者所在房间。
///
/// 数据来源：对各章 data.win 的对象事件与房间创建代码扫 <c>instance_create / instance_create_depth / instance_create_layer</c>
/// 的最后一个参数，把数字索引还原成对象名。扫描结果缓存在
/// <c>%APPDATA%\Neutraled\mapedit\spawn-ch&lt;N&gt;.json</c>，MER 只读缓存（避免每次启动都反编译上千个对象）。
/// 缓存由 tools 里的扫描脚本生成；缓存不存在时这里返回空表，调用方按「未索引」处理即可。
/// </summary>
public static class SpawnIndex
{
    private static readonly Dictionary<int, Dictionary<string, List<SpawnSite>>> _loaded = new();
    /// <summary>反向索引：创建者 → 它创建出来的对象（懒建，和 _loaded 一起失效）。</summary>
    private static readonly Dictionary<int, Dictionary<string, List<SpawnSite>>> _byCreator = new();

    /// <summary>某章缓存文件路径。</summary>
    public static string CacheFile(int chapter)
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(root, "Neutraled", "mapedit", "spawn-ch" + chapter + ".json");
    }

    /// <summary>读某章索引（进程内缓存；文件缺失 = 空表）。</summary>
    public static Dictionary<string, List<SpawnSite>> Load(int chapter)
    {
        if (_loaded.TryGetValue(chapter, out var cached)) return cached;
        var map = new Dictionary<string, List<SpawnSite>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string path = CacheFile(chapter);
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("sites", out var arr)
                    && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var e in arr.EnumerateArray())
                    {
                        if (e.ValueKind != JsonValueKind.Object) continue;
                        var site = new SpawnSite
                        {
                            Spawned = Str(e, "s"),
                            Creator = Str(e, "c"),
                            Kind = Str(e, "k") is { Length: > 0 } k ? k : "o",
                            Line = Num(e, "l"),
                            Condition = Str(e, "q"),
                        };
                        if (site.Spawned.Length == 0 || site.Creator.Length == 0) continue;
                        if (!map.TryGetValue(site.Spawned, out var list))
                            map[site.Spawned] = list = new List<SpawnSite>();
                        list.Add(site);
                    }
                }
            }
        }
        catch
        {
            // 缓存坏掉不该让编辑器挂掉：当成「没有索引」。
        }
        _loaded[chapter] = map;
        return map;
    }

    private static string Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int Num(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;

    /// <summary>某对象的全部运行时创建点。</summary>
    public static IReadOnlyList<SpawnSite> CreatorsOf(int chapter, string objName)
    {
        if (chapter <= 0 || objName.Length == 0) return Array.Empty<SpawnSite>();
        var map = Load(chapter);
        return map.TryGetValue(objName, out var list) ? list : Array.Empty<SpawnSite>();
    }

    /// <summary>
    /// 某个对象 / 房间在运行时创建出来的对象（反向索引）。
    /// 用途：房间视图里「本房间会出现哪些实体」——除了静态实例，还要列出房间控制器按剧情创建的动态实体。
    /// </summary>
    public static IReadOnlyList<SpawnSite> SpawnsBy(int chapter, string creator)
    {
        if (chapter <= 0 || string.IsNullOrEmpty(creator)) return Array.Empty<SpawnSite>();
        if (!_byCreator.TryGetValue(chapter, out var rev))
        {
            rev = new Dictionary<string, List<SpawnSite>>(StringComparer.OrdinalIgnoreCase);
            foreach (var list in Load(chapter).Values)
            {
                foreach (var site in list)
                {
                    if (!rev.TryGetValue(site.Creator, out var bucket))
                        rev[site.Creator] = bucket = new List<SpawnSite>();
                    bucket.Add(site);
                }
            }
            _byCreator[chapter] = rev;
        }
        return rev.TryGetValue(creator, out var found) ? found : Array.Empty<SpawnSite>();
    }

    /// <summary>该章是否有索引数据（false = 还没生成缓存，UI 应说明「未索引」而不是谎报「仅全局对象」）。</summary>
    public static bool HasData(int chapter) => chapter > 0 && Load(chapter).Count > 0;

    /// <summary>清掉进程内缓存（重建缓存后调用）。</summary>
    public static void Invalidate(int chapter)
    {
        _loaded.Remove(chapter);
        _byCreator.Remove(chapter);
    }
}
