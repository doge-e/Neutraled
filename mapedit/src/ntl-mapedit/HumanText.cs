using System.Globalization;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// Translates GameMaker engine terms into wording a complete beginner can understand.
///
/// **Presentation** only: takes no part in condition evaluation, does not change decompiled output, and never writes back to data.win.
/// Event names look like `Other_10` / `Create_0` / `Draw_0` / `KeyPress_90` / `Collision_obj_x`.
///
/// Convention (DELTARUNE's usage, not a GM rule): `Other_10` means "the player presses the interact key (Z)",
/// so it is translated separately as "when the player presses the interact key"; all other Other_* keep their GM numbered meaning.
/// </summary>
public static class HumanText
{
    private static readonly Dictionary<int, string> OtherEvents = new()
    {
        [0] = "离开房间时",
        [1] = "碰到房间边界时",
        [2] = "游戏开始时",
        [3] = "游戏结束时",
        [4] = "进入房间时",
        [5] = "离开房间时",
        [6] = "生命用尽时",
        [7] = "血量耗尽时",
        [8] = "动画播完时",
        [9] = "走到路径终点时",
        [10] = "玩家按交互键时",       // DELTARUNE convention: Other_10 = interact (Z)
        [11] = "玩家拾取/使用时",
        [12] = "用户事件 2（对象自定义）",
        [13] = "用户事件 3（对象自定义）",
        [14] = "用户事件 4（对象自定义）",
        [15] = "用户事件 5（对象自定义）",
    };

    /// <summary>Engine event name → plain words. Returns the input unchanged when unrecognized (never returns empty).</summary>
    public static string Event(string? engineName)
    {
        if (string.IsNullOrWhiteSpace(engineName)) return "";
        string name = engineName.Trim();
        int us = name.IndexOf('_');
        string head = us < 0 ? name : name[..us];
        string tail = us < 0 ? "" : name[(us + 1)..];
        switch (head)
        {
            case "Create": return "实例被创建时";
            case "PreCreate": return "实例创建前";
            case "Destroy": return "实例被销毁时";
            case "CleanUp": return "实例被清理时";
            case "Step":
                return tail switch
                {
                    "0" => "每帧（Step）",
                    "1" => "每帧（Step，在 obj_time 之后）",
                    "2" => "每帧（Step，物理之后）",
                    _ => "每帧（Step " + tail + "）",
                };
            case "Draw":
                return tail switch
                {
                    "0" => "每帧绘制",
                    "64" => "绘制界面（GUI）时",
                    "72" => "绘制前的准备",
                    "73" => "绘制界面前的准备",
                    "74" => "绘制后的收尾",
                    "75" => "绘制界面后的收尾",
                    "76" => "屏幕尺寸变化时",
                    "77" => "窗口尺寸变化时",
                    "78" => "绘制房间开始前",
                    "79" => "绘制房间结束后",
                    _ => "绘制事件 " + tail,
                };
            case "Alarm": return "计时器 " + tail + " 到点时";
            case "KeyPress": return "按下 " + KeyName(tail) + " 时";
            case "KeyRelease": return "松开 " + KeyName(tail) + " 时";
            case "Collision": return "碰到 " + tail + " 时";
            case "Other":
                if (int.TryParse(tail, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
                    && OtherEvents.TryGetValue(n, out var t)) return t;
                return "用户事件 " + tail + "（对象自定义）";
            case "RoomStart": return "进入房间时";
            case "RoomEnd": return "离开房间时";
            case "GameStart": return "游戏开始时";
            case "GameEnd": return "游戏结束时";
            case "User":
            case "UserEvent": return "用户事件 " + tail + "（对象自定义）";
            case "Async": return "异步事件（" + tail + "）";
            case "Boundary": return "碰到房间边界时";
            default: return name;
        }
    }

    /// <summary>Short form (used when there is not enough room in a list).</summary>
    public static string EventShort(string? engineName)
    {
        string full = Event(engineName);
        int p = full.IndexOf('（');
        return p > 0 ? full[..p] : full;
    }

    /// <summary>Virtual key code → key name (KeyPress_90 → Z).</summary>
    public static string KeyName(string vk)
    {
        if (!int.TryParse(vk, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) return "键 " + vk;
        try { return ((Keys)n).ToString(); } catch { return "键 " + vk; }
    }

    /// <summary>Depth → plain words (in GM, a smaller depth draws in front).</summary>
    public static string Depth(int depth)
        => depth == 0 ? "0（默认层）" : depth.ToString() + (depth < 0 ? "（越负越靠前）" : "（越正越靠后）");

    /// <summary>Plain-word name of an object category (reuses ObjectCategory's classification).</summary>
    public static string ObjectKind(ObjectCategory category) => ObjectCategoryInfo.DisplayName(category);

    /// <summary>Simplifies an object name for display: obj_npc_room → npc_room (prefix kept so script objects stay distinguishable).</summary>
    public static string ObjectShort(string? objName)
    {
        if (string.IsNullOrWhiteSpace(objName)) return "";
        string n = objName.Trim();
        if (n.StartsWith("obj_", StringComparison.OrdinalIgnoreCase)) return n[4..];
        return n;
    }
}
