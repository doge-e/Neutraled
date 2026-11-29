using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Target snapshot for the canvas context menu: freezes "the entity that was right-clicked" at the moment the menu pops up.
/// </summary>
/// <remarks>
/// Why this exists: the canvas context menu reuses one ContextMenuStrip repeatedly, and while the menu is open the user may still click the map,
/// undo, or delete an instance, so _doc.Selection can change at any moment; the old implementation had menu actions read _doc.Selection[0], so
/// "right-click A" could end up editing B. Only the target captured at the instant of the right-click is trusted:
/// - Room switch / document change / target deleted → resolves to null, the menu action just shows a hint and never falls back to the current selection;
/// - Undo/redo (EditorDocument.Restore) clones the room instances wholesale, so GameObject references go stale but the InstanceID
///   is unchanged → the same entity is found again in the current room by InstanceID.
/// </remarks>
public sealed class CanvasMenuTarget
{
    /// <summary>Room name where the right-click happened: switching rooms within the same document invalidates the old target.</summary>
    public string RoomName { get; }

    /// <summary>Instance ID at right-click time (used to find the instance again after undo/redo rebuilds it); 0 = room-level menu (clicked on empty space).</summary>
    public uint InstanceId { get; }

    /// <summary>Object name of the instance at right-click time, used only for the menu title.</summary>
    public string ObjectName { get; }

    /// <summary>GameData identity at right-click time: after another data.win is opened every old target is void (prevents same room + same ID collisions).</summary>
    private readonly GameData? _game;

    /// <summary>Instance reference at right-click time: used first while still valid, saving a second lookup by ID.</summary>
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

    /// <summary>Empty space was clicked: room-level menu (vanilla dialogue overrides etc.), with no entity actions.</summary>
    public static CanvasMenuTarget RoomLevel(EditorDocument? doc)
        => new(doc?.Game, doc?.RoomName() ?? "", "", 0, null);

    /// <summary>Captures the instance hit by the right-click as a snapshot; no hit (or a stale object from another room) means a room-level menu.</summary>
    public static CanvasMenuTarget Capture(EditorDocument? doc, UndertaleRoom.GameObject? inst)
    {
        if (doc?.Room == null || inst == null) return RoomLevel(doc);
        // Only instances that are "in the current room right now" are accepted. A stale cross-room reference degrades straight to room level:
        // copying the InstanceID to look it up in the current room may hit a different entity (exactly the bug being fixed).
        if (RoomEdit.LayerOf(doc.Room, inst) == null) return RoomLevel(doc);
        return new CanvasMenuTarget(doc.Game, doc.RoomName(), GameData.Name(inst.ObjectDefinition?.Name),
            inst.InstanceID, inst);
    }

    /// <summary>Whether this is an entity target (false for a right-click on empty space).</summary>
    public bool IsInstance => _instance != null;

    /// <summary>
    /// Resolves the snapshot to an instance in the current document. Any uncertainty returns null — the caller must report "the target is gone"
    /// and must not fall back to _doc.Selection (that is exactly the old bug: a menu action edited a different entity).
    /// </summary>
    public UndertaleRoom.GameObject? Resolve(EditorDocument? doc)
    {
        if (doc?.Room == null || _instance == null) return null;
        if (!ReferenceEquals(doc.Game, _game)) return null;
        if (!string.Equals(doc.RoomName(), RoomName, StringComparison.OrdinalIgnoreCase)) return null;
        if (IsInRoom(doc.Room, _instance)) return _instance;
        // Has the reference gone stale? Undo/redo clears the layer instance lists and clones them wholesale, leaving the old reference orphaned (InstanceID unchanged).
        // Only when it is confirmed orphaned is it found again by ID; if the old reference still hangs in another room, the target really is not in the current room, so null is preferred.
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
