using System.Drawing;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// P1-7: thumbnail cache for the room list (lazy rendering + content-hash equality + capacity eviction).
/// Extracted from <see cref="EditorForm"/>: EditorForm only "gets an image for this row and draws it",
/// while bitmap lifetime (when to redraw, when to release, whom to drop when over the limit) lives here,
/// and the caller no longer owns the <see cref="Bitmap"/>.
/// </summary>
public sealed class RoomThumbCache : IDisposable
{
    private readonly Dictionary<UndertaleRoom, (long Hash, Bitmap? Bmp)> _cache = new();
    private readonly int _size;
    private readonly int _capacity;

    /// <param name="size">Max thumbnail edge (room list rows are 36 high, 32 after margins).</param>
    /// <param name="capacity">Cached room entry limit; once exceeded, entries not in the caller's current row list are dropped.</param>
    public RoomThumbCache(int size = 32, int capacity = 260)
    {
        _size = size;
        _capacity = capacity;
    }

    /// <summary>Number of cached room entries (for diagnostics/self-test).</summary>
    public int Count => _cache.Count;

    /// <summary>
    /// Get a room thumbnail. Called only for "the row being painted", so with 300+ rooms not every room is rendered at once; redraw only when the content hash changes.
    /// </summary>
    /// <param name="game">The current data.win's <see cref="GameData"/>; null returns null and caches nothing.</param>
    /// <param name="room">Target room; null returns null.</param>
    /// <param name="aliveRooms">
    /// Used by eviction to tell which rooms are still live — usually the rooms of every row in the caller's room list.
    /// null skips eviction (add only, no cleanup), which helps non-UI scenarios.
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
        // Limit: when the room list changes (file switch / new rooms) old entries keep holding bitmaps, so once over the limit those not in the current rows are dropped.
        if (_cache.Count > _capacity && aliveRooms != null) Trim(aliveRooms());
        return bmp;
    }

    /// <summary>Release all thumbnails (used when data.win changes / the window closes).</summary>
    public void Clear()
    {
        foreach (var kv in _cache) kv.Value.Bmp?.Dispose();
        _cache.Clear();
    }

    /// <inheritdoc />
    public void Dispose() => Clear();

    /// <summary>Drop the entries not present in <paramref name="alive"/>.</summary>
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
    /// Room content hash (size + per-layer type/visibility/instance coordinates). Only enough fields are folded in:
    /// equality means "would the thumbnails look the same", not byte-identical with data.win.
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
