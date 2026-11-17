using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// 画布右键菜单的目标快照：在菜单弹出的瞬间把「右键点到的那个实体」固定下来。
/// </summary>
/// <remarks>
/// 为什么需要它：画布右键菜单是同一个 ContextMenuStrip 反复复用，菜单打开期间用户还可能点地图、
/// 撤销、删实例，_doc.Selection 随时会变；旧实现里菜单动作读的是 _doc.Selection[0]，于是
/// 「右键 A」最后可能编辑了 B。这里只信任右键那一刻抓到的目标：
/// - 房间切换 / 文档更换 / 目标被删 → 解析为 null，菜单动作直接提示，绝不回落到当前选择；
/// - 撤销/重做（EditorDocument.Restore）会整体 Clone 房间实例，GameObject 引用失效但 InstanceID
///   不变 → 按 InstanceID 在当前房间找回同一个实体。
/// </remarks>
public sealed class CanvasMenuTarget
{
    /// <summary>右键所在的房间名：同一文档内换了房间，旧目标就作废。</summary>
    public string RoomName { get; }

    /// <summary>右键时的实例 ID（撤销/重做重建实例后靠它找回）；0 表示房间级菜单（点在空白处）。</summary>
    public uint InstanceId { get; }

    /// <summary>右键时实例的对象名，只用于菜单标题显示。</summary>
    public string ObjectName { get; }

    /// <summary>右键时的 GameData 身份：打开另一个 data.win 后旧目标一律作废（防止同房间同 ID 撞车）。</summary>
    private readonly GameData? _game;

    /// <summary>右键时的实例引用：仍然有效时优先用它，省掉按 ID 的二次查找。</summary>
    private readonly UndertaleRoom.GameObject? _instance;

    private CanvasMenuTarget(GameData? game, string roomName, string objectName, uint instanceId,
        UndertaleRoom.GameObject? instance)
    {
        _game = game;
        RoomName = roomName;
        ObjectName = objectName;
        InstanceId = instanceId;
        _instance = instance;
    }

    /// <summary>点的是空白处：房间级菜单（原版对话覆盖等），不含任何实体动作。</summary>
    public static CanvasMenuTarget RoomLevel(EditorDocument? doc)
        => new(doc?.Game, doc?.RoomName() ?? "", "", 0, null);

    /// <summary>把右键命中的实例抓成快照；没命中（或拿到的是别的房间的旧对象）就是房间级菜单。</summary>
    public static CanvasMenuTarget Capture(EditorDocument? doc, UndertaleRoom.GameObject? inst)
    {
        if (doc?.Room == null || inst == null) return RoomLevel(doc);
        // 只认同「此刻就在当前房间里」的实例。跨房间的旧引用直接降级成房间级：
        // 照抄 InstanceID 去当前房间找，可能正好撞上另一个实体（正是要修的那个 bug）。
        if (RoomEdit.LayerOf(doc.Room, inst) == null) return RoomLevel(doc);
        return new CanvasMenuTarget(doc.Game, doc.RoomName(), GameData.Name(inst.ObjectDefinition?.Name),
            inst.InstanceID, inst);
    }

    /// <summary>当前是否是一个实体目标（空白处右键为 false）。</summary>
    public bool IsInstance => _instance != null;

    /// <summary>
    /// 把快照解析成当前文档里的实例。任何不确定都返回 null —— 调用方必须提示「目标不在了」，
    /// 不能退回到 _doc.Selection（那正是旧 bug：菜单动作编辑了别的实体）。
    /// </summary>
    public UndertaleRoom.GameObject? Resolve(EditorDocument? doc)
    {
        if (doc?.Room == null || _instance == null) return null;
        if (!ReferenceEquals(doc.Game, _game)) return null;
        if (!string.Equals(doc.RoomName(), RoomName, StringComparison.OrdinalIgnoreCase)) return null;
        if (IsInRoom(doc.Room, _instance)) return _instance;
        // 引用失效了吗？撤销/重做会清空层实例列表再整体 Clone，旧引用就此成为孤儿（InstanceID 不变）。
        // 只有确认它是孤儿才按 ID 找回；若旧引用还挂在别的房间，说明目标确实不在当前房间，宁可返回 null。
        if (IsInAnyOtherRoom(doc.Game, doc.Room, _instance)) return null;
        foreach (var (_, inst) in RoomEdit.AllInstances(doc.Room))
            if (inst.InstanceID == InstanceId) return inst;
        return null;
    }

    private static bool IsInRoom(UndertaleRoom room, UndertaleRoom.GameObject inst)
        => RoomEdit.LayerOf(room, inst) != null || (room.GameObjects?.Contains(inst) ?? false);

    private static bool IsInAnyOtherRoom(GameData game, UndertaleRoom current, UndertaleRoom.GameObject inst)
    {
        foreach (var room in game.Rooms)
            if (!ReferenceEquals(room, current) && IsInRoom(room, inst)) return true;
        return false;
    }
}
