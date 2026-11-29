using System.Drawing;

namespace NtlMapEdit;

/// <summary>
/// P1-13: brush history thumbnail cache (equality by <see cref="BrushHistory"/> key + eviction when over capacity).
/// Extracted from <see cref="EditorForm"/>: rendering stays in the UI layer (<c>MakeTileThumb</c> / <c>GameData.Tile</c> need the current file),
/// so this class only handles "draw each key once", "drop entries no longer in history when over the limit" and "release everything when the file changes";
/// the caller does not own the <see cref="Bitmap"/>; controls only borrow it.
/// </summary>
public sealed class BrushThumbCache : IDisposable
{
    private readonly Dictionary<string, Bitmap?> _cache = new(StringComparer.Ordinal);
    private readonly Func<BrushHistory.Entry, Bitmap?> _render;
    private readonly int _capacity;

    /// <param name="render">
    /// Draw one history entry as a thumbnail. null means the entry has no preview (null is cached as well, to avoid retrying every frame).
    /// </param>
    /// <param name="capacity">Entry limit; once exceeded, entries that <c>alive</c> reports as no longer in history are dropped.</param>
    public BrushThumbCache(Func<BrushHistory.Entry, Bitmap?> render, int capacity = 64)
    {
        _render = render;
        _capacity = capacity;
    }

    /// <summary>Number of cached entries (for diagnostics/self-test).</summary>
    public int Count => _cache.Count;

    /// <summary>Get a history entry's thumbnail: a hit is reused, only a miss calls <c>render</c>.</summary>
    /// <param name="entry">History entry.</param>
    /// <param name="alive">
    /// Used by eviction to tell whether a key is still in history; when null eviction is skipped (add only, handy in headless scenarios).
    /// </param>
    public Bitmap? Get(BrushHistory.Entry entry, Func<string, bool>? alive = null)
    {
        if (_cache.TryGetValue(entry.Key, out var cached)) return cached;
        Bitmap? bmp = null;
        try { bmp = _render(entry); }
        catch { bmp = null; }
        if (_cache.Count > _capacity && alive != null) Trim(alive);
        _cache[entry.Key] = bmp;
        return bmp;
    }

    /// <summary>Release all thumbnails (used when data.win changes / the window closes). Safe to call repeatedly.</summary>
    public void Clear()
    {
        foreach (var kv in _cache) kv.Value?.Dispose();
        _cache.Clear();
    }

    /// <inheritdoc />
    public void Dispose() => Clear();

    /// <summary>Drop the entries that <paramref name="alive"/> reports as gone.</summary>
    private void Trim(Func<string, bool> alive)
    {
        List<string>? dead = null;
        foreach (var key in _cache.Keys)
        {
            if (alive(key)) continue;
            (dead ??= new List<string>()).Add(key);
        }
        if (dead == null) return;
        foreach (var key in dead)
        {
            _cache[key]?.Dispose();
            _cache.Remove(key);
        }
    }
}
