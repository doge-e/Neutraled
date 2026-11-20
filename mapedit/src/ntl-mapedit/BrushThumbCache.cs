using System.Drawing;

namespace NtlMapEdit;

/// <summary>
/// P1-13：笔刷历史缩略图缓存（按 <see cref="BrushHistory"/> 的 key 判等 + 超量淘汰）。
/// 从 <see cref="EditorForm"/> 抽出：渲染留在界面层（<c>MakeTileThumb</c> / <c>GameData.Tile</c> 需要当前文件），
/// 这里只负责「同一 key 只画一次」「超上限时清掉已不在历史里的条目」「换文件时统一释放」；
/// 调用方不持有 <see cref="Bitmap"/> 的所有权，控件只借用。
/// </summary>
public sealed class BrushThumbCache : IDisposable
{
    private readonly Dictionary<string, Bitmap?> _cache = new(StringComparer.Ordinal);
    private readonly Func<BrushHistory.Entry, Bitmap?> _render;
    private readonly int _capacity;

    /// <param name="render">
    /// 把一个历史项画成缩略图。返回 null 表示此项没有预览图（null 也会被缓存，避免每帧重试）。
    /// </param>
    /// <param name="capacity">缓存条目上限；超过后清掉 <c>alive</c> 判定已不在历史里的条目。</param>
    public BrushThumbCache(Func<BrushHistory.Entry, Bitmap?> render, int capacity = 64)
    {
        _render = render;
        _capacity = capacity;
    }

    /// <summary>当前缓存的条目数（诊断/自测用）。</summary>
    public int Count => _cache.Count;

    /// <summary>取历史项的缩略图：命中直接复用，未命中才调用 <c>render</c>。</summary>
    /// <param name="entry">历史项。</param>
    /// <param name="alive">
    /// 淘汰时判断「这个 key 是否还在历史里」；为 null 时跳过淘汰（只新增，便于无界面场景）。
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

    /// <summary>释放全部缩略图（换 data.win / 关闭窗口时用）。可重复调用。</summary>
    public void Clear()
    {
        foreach (var kv in _cache) kv.Value?.Dispose();
        _cache.Clear();
    }

    /// <inheritdoc />
    public void Dispose() => Clear();

    /// <summary>清掉 <paramref name="alive"/> 判定为不存在的条目。</summary>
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
