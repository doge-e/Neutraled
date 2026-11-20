using System.Drawing;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// P1-7：房间列表的缩略图缓存（懒渲染 + 内容 hash 判等 + 容量淘汰）。
/// 从 <see cref="EditorForm"/> 抽出：EditorForm 只负责「给这一行取一张图并画出来」，
/// 位图的生命周期（何时重画、何时释放、超上限时清谁）集中在这里，
/// 调用方不再持有 <see cref="Bitmap"/> 的所有权。
/// </summary>
public sealed class RoomThumbCache : IDisposable
{
    private readonly Dictionary<UndertaleRoom, (long Hash, Bitmap? Bmp)> _cache = new();
    private readonly int _size;
    private readonly int _capacity;

    /// <param name="size">缩略图最大边长（房间列表行高 36，留边距后取 32）。</param>
    /// <param name="capacity">缓存的房间条目上限；超过后清掉不在调用方当前行列表里的条目。</param>
    public RoomThumbCache(int size = 32, int capacity = 260)
    {
        _size = size;
        _capacity = capacity;
    }

    /// <summary>当前缓存的房间条目数（诊断/自测用）。</summary>
    public int Count => _cache.Count;

    /// <summary>
    /// 取房间缩略图。只为「正在绘制的行」调用，300+ 房间时不会一次性渲染所有房间；内容 hash 变了才重画。
    /// </summary>
    /// <param name="game">当前 data.win 的 <see cref="GameData"/>；为 null 时返回 null 且不缓存。</param>
    /// <param name="room">目标房间；为 null 时返回 null。</param>
    /// <param name="aliveRooms">
    /// 淘汰时用来判断「仍在线上的房间」——通常是调用方房间列表里所有行的房间。
    /// 为 null 时跳过淘汰（只新增，不清理），便于无 UI 场景使用。
    /// </param>
    public Bitmap? Get(GameData? game, UndertaleRoom? room, Func<IEnumerable<UndertaleRoom?>>? aliveRooms = null)
    {
        if (room == null || game == null) return null;
        long hash = ContentHash(room);
        if (_cache.TryGetValue(room, out var cached) && cached.Hash == hash) return cached.Bmp;
        Bitmap? bmp = null;
        try { bmp = RoomRender.RoomThumbnail(game, room, _size); }
        catch { bmp = null; }
        if (cached.Bmp != null && !ReferenceEquals(cached.Bmp, bmp)) cached.Bmp.Dispose();
        _cache[room] = (hash, bmp);
        // 上限：房间列表变动时（换文件/新增房间）旧条目会一直挂着位图，超过上限就清掉不在当前行里的。
        if (_cache.Count > _capacity && aliveRooms != null) Trim(aliveRooms());
        return bmp;
    }

    /// <summary>释放全部缩略图（换 data.win / 关闭窗口时用）。</summary>
    public void Clear()
    {
        foreach (var kv in _cache) kv.Value.Bmp?.Dispose();
        _cache.Clear();
    }

    /// <inheritdoc />
    public void Dispose() => Clear();

    /// <summary>清掉不在 <paramref name="alive"/> 里的条目。</summary>
    private void Trim(IEnumerable<UndertaleRoom?> alive)
    {
        var keep = new HashSet<UndertaleRoom>(ReferenceEqualityComparer.Instance);
        foreach (var room in alive)
            if (room != null) keep.Add(room);
        List<UndertaleRoom>? dead = null;
        foreach (var room in _cache.Keys)
        {
            if (keep.Contains(room)) continue;
            (dead ??= new List<UndertaleRoom>()).Add(room);
        }
        if (dead == null) return;
        foreach (var room in dead)
        {
            _cache[room].Bmp?.Dispose();
            _cache.Remove(room);
        }
    }

    /// <summary>
    /// 房间内容 hash（尺寸 + 各层类型/显隐/实例坐标）。只折叠足够的字段：
    /// 判等用的是「缩略图会不会看起来一样」，不需要与 data.win 字节级一致。
    /// </summary>
    public static long ContentHash(UndertaleRoom room)
    {
        unchecked
        {
            long h = 1469598103934665603L; // FNV-1a 64 offset basis
            void Mix(long v)
            {
                h ^= v;
                h *= 1099511628211L;
            }
            Mix(room.Width);
            Mix(room.Height);
            Mix(room.Layers?.Count ?? 0);
            if (room.Layers != null)
            {
                foreach (var layer in room.Layers)
                {
                    Mix((int)layer.LayerType);
                    Mix(layer.IsVisible ? 1 : 0);
                    Mix((long)Math.Round(layer.LayerDepth * 100f));
                    var instances = layer.InstancesData?.Instances;
                    Mix(instances?.Count ?? 0);
                    if (instances != null)
                    {
                        int n = 0;
                        foreach (var inst in instances)
                        {
                            if (n++ >= 48) break;
                            Mix(inst.InstanceID);
                            Mix((long)Math.Round(inst.X * 4f));
                            Mix((long)Math.Round(inst.Y * 4f));
                        }
                    }
                    Mix(layer.AssetsData?.LegacyTiles?.Count ?? 0);
                    Mix(layer.TilesData?.TileData?.Length ?? 0);
                }
            }
            return h;
        }
    }
}
