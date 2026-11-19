using System.Globalization;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// 把 GameMaker 的引擎名词翻译成「零基础用户能懂」的说法。
///
/// 只做**呈现**：不参与条件求值、不改变反编译结果、不写回 data.win。
/// 事件名形如 `Other_10` / `Create_0` / `Draw_0` / `KeyPress_90` / `Collision_obj_x`。
///
/// 约定（DELTARUNE 的用法，不是 GM 规范）：`Other_10` 是「玩家按交互键（Z）」，
/// 所以它单独译成「玩家按交互键时」，其余 Other_* 保留 GM 编号含义。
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
        [10] = "玩家按交互键时",       // DELTARUNE 约定：Other_10 = 交互（Z）
        [11] = "玩家拾取/使用时",
        [12] = "用户事件 2（对象自定义）",
        [13] = "用户事件 3（对象自定义）",
        [14] = "用户事件 4（对象自定义）",
        [15] = "用户事件 5（对象自定义）",
    };

    /// <summary>引擎事件名 → 人话。认不出时原样返回（绝不返回空）。</summary>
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

    /// <summary>短版（列表里空间不够时用）。</summary>
    public static string EventShort(string? engineName)
    {
        string full = Event(engineName);
        int p = full.IndexOf('（');
        return p > 0 ? full[..p] : full;
    }

    /// <summary>虚拟键编号 → 键名（KeyPress_90 → Z）。</summary>
    public static string KeyName(string vk)
    {
        if (!int.TryParse(vk, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) return "键 " + vk;
        try { return ((Keys)n).ToString(); } catch { return "键 " + vk; }
    }

    /// <summary>深度 → 人话（GM 里越小的 depth 越靠前）。</summary>
    public static string Depth(int depth)
        => depth == 0 ? "0（默认层）" : depth.ToString() + (depth < 0 ? "（越负越靠前）" : "（越正越靠后）");

    /// <summary>对象类别的人话名（复用 ObjectCategory 的分类结果）。</summary>
    public static string ObjectKind(ObjectCategory category) => ObjectCategoryInfo.DisplayName(category);

    /// <summary>把对象名简化显示：obj_npc_room → npc_room（保留前缀区分脚本对象）。</summary>
    public static string ObjectShort(string? objName)
    {
        if (string.IsNullOrWhiteSpace(objName)) return "";
        string n = objName.Trim();
        if (n.StartsWith("obj_", StringComparison.OrdinalIgnoreCase)) return n[4..];
        return n;
    }
}
