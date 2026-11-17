using System.Drawing;

namespace NtlMapEdit;

/// <summary>
/// 原生 GMS2 tile 的翻转/旋转位（P0-7）。
///
/// 位定义必须和 <see cref="GameData.FlagsToRotateFlip"/> 严格一致，否则编辑器里看到的
/// 和游戏运行时渲染出来的会不一样：
///   bit0 (1) = 水平镜像，bit1 (2) = 垂直镜像，bit2 (4) = 顺时针 90°。
///
/// 为什么用 XOR：这三个操作都是自身的逆运算，而且彼此可交换，正好构成 GF(2)^3 的 8 元素群。
/// 于是「再翻一次」就是同一个位再异或一次，任意顺序组合的结果都一致（flags=3 即 180°，
/// 连续四次旋转 90° 回到 0），不需要维护变换矩阵，也不会出现越界值。
/// </summary>
public static class TileFlags
{
    /// <summary>合法的位掩码（GMS2 只用了低 3 位）。</summary>
    public const int Mask = 0b111;

    public const int HorizontalBit = 1;
    public const int VerticalBit = 2;
    public const int Rotate90Bit = 4;

    /// <summary>一次翻转/旋转动作。写进 Inspector 的三个按钮和 Keymap 的三条命令共用。</summary>
    public enum Op
    {
        FlipHorizontal,
        FlipVertical,
        Rotate90,
    }

    /// <summary>动作对应的位（互斥的单一生成元）。</summary>
    public static int BitOf(Op op) => op switch
    {
        Op.FlipHorizontal => HorizontalBit,
        Op.FlipVertical => VerticalBit,
        Op.Rotate90 => Rotate90Bit,
        _ => 0,
    };

    /// <summary>
    /// 在已有 flags 上叠加一次动作，返回新的 flags（保留在低 3 位）。
    /// 对任意 8 种输入与 3 种动作，连续做两次同一动作都会回到原值 —— 自测按这个不变量断言。
    /// </summary>
    public static int Toggle(int flags, Op op) => (flags & Mask) ^ BitOf(op);

    /// <summary>该 flags 是否含某个位（Inspector 显示当前状态用）。</summary>
    public static bool Has(int flags, Op op) => (flags & BitOf(op)) != 0;

    /// <summary>
    /// 人类可读描述，用中文列出当前位（属性面板里代替原来的「翻转/旋转位」占位文字）。
    /// 只描述实际设置过的位，不在心里把 水平+垂直 化简成 180° 之外的东西 —— 位是原样存盘的。
    /// </summary>
    public static string Describe(int flags)
    {
        int f = flags & Mask;
        if (f == 0) return "无翻转";
        var parts = new List<string>(3);
        if ((f & HorizontalBit) != 0) parts.Add("水平镜像");
        if ((f & VerticalBit) != 0) parts.Add("垂直镜像");
        if ((f & Rotate90Bit) != 0) parts.Add("顺时针 90°");
        string text = string.Join(" + ", parts);
        if (f == (HorizontalBit | VerticalBit)) text += "（等效 180° 旋转）";
        return text;
    }
}
