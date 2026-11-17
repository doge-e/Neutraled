using System.Drawing;

namespace NtlMapEdit;

/// <summary>
/// 放置工具的拖动连续放置去重器（P0-9）。
///
/// 需求是「按住左键拖过一片区域就沿路各放一个」：按下时先放光标下那一个，之后光标每进入
/// 一个还没放过的格子再放一个；同一格来回拖动不重复放（否则一次拖动会堆出几十个重复实例，
/// 撤起来也很痛苦）。抬起时清空，下一次拖动重新计数。
///
/// 这里做成不依赖 WinForms / 文档的纯逻辑，自测就能直接模拟一串鼠标世界坐标，
/// 断言「落点数 + 去重」而不是靠人去拖窗口。
/// </summary>
public sealed class PlaceDragTracker
{
    private readonly HashSet<(int X, int Y)> _placed = new();

    /// <summary>本次拖动是否处于按住状态（Begin 之后、End 之前）。</summary>
    public bool Active { get; private set; }

    /// <summary>本次拖动已经放置过的格子数（去重后）。</summary>
    public int Count => _placed.Count;

    /// <summary>按下时调用：重置记录并进入按下状态。</summary>
    public void Begin()
    {
        Active = true;
        _placed.Clear();
    }

    /// <summary>抬起时调用：退出按下状态并丢弃记录。</summary>
    public void End()
    {
        Active = false;
        _placed.Clear();
    }

    /// <summary>
    /// 该格是不是本次拖动里第一次到达：是则记账并返回 true（调用方去放置），
    /// 否则返回 false（同一格重复经过 / 还没按下，都不放置）。
    /// </summary>
    public bool ShouldPlace(int cellX, int cellY)
    {
        if (!Active) return false;
        return _placed.Add((cellX, cellY));
    }

    public bool Contains(int cellX, int cellY) => _placed.Contains((cellX, cellY));

    /// <summary>
    /// 世界坐标 → 放置格。用 Round 而不是 Floor：和 <c>CanvasPanel.SnapPoint</c> 的吸附规则一致，
    /// 于是「进入新格子」与「吸附后落点变化」是同一个事件，不会出现光标没变而落点跳格。
    /// 负坐标（房间外）也对称处理；网格尺寸非法时退化成 1px。
    /// </summary>
    public static (int X, int Y) CellOf(PointF world, int gridSize)
    {
        int g = gridSize <= 0 ? 1 : gridSize;
        return ((int)MathF.Round(world.X / g), (int)MathF.Round(world.Y / g));
    }
}
