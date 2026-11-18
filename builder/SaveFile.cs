using System.Globalization;
using System.Text;

namespace Neutraled.Builder;

/// <summary>DELTARUNE 存档文件（filech&lt;chapter&gt;_&lt;slot&gt;）的读写。
///
/// 格式来自反编译实证（scr_saveprocess / scr_load，ch2–ch5 共用同一套；ch1 是另一种 10318 行的旧格式）：
///   · 纯文本，每行一个字段，行序与 scr_saveprocess 完全一致；数字行末尾带一个空格（GM 的 write_real 习惯），
///     字符串行（第 1 行角色名）不带尾随空格。
///   · 字段布局：1 角色名 / 6 othername / 3 char / gold,xp,lv,inv,invc,darkzone / 5×62（角色能力与物品）/
///     3（boltspeed,grazeamt,grazesize）/ 13×2（item,keyitem）/ 48×2（weapon,armor）/ 72（pocketitem）/
///     13（tension…ladef）/ 8×2（litem,phone）/ **2500 行 global.flag[0..2499]** / plot / currentroom / time。
///   · ⇒ flag[0] 在 0-based 行号 552（1-based 553）；共 3055 行。
///   · currentroom 编码 = chapter*10000 + roomIndex（scr_load 里只有 &lt;10000 才补章号）。
///
/// 写入策略：**只改目标行的数字部分，保留原行的尾随空白**，其余行原样不动 ——
/// 这样即使不同版本字段数有差异，也不会破坏玩家存档里我们看不懂的部分。
/// </summary>
public sealed class SaveFile
{
    /// <summary>flag[0] 的 0-based 行号（= 上面前 16 + 5*62 + 3 + 26 + 96 + 72 + 13 + 16）。</summary>
    public const int FlagBase = 552;

    /// <summary>存档里的 flag 数量（scr_saveprocess 固定写 2500 行）。</summary>
    public const int FlagCount = 2500;

    /// <summary>flag 表之后的跟随行：plot / currentroom / time。</summary>
    public const int TrailerCount = 3;

    /// <summary>ch2–ch5 存档应有的总行数。</summary>
    public const int ExpectedLines = FlagBase + FlagCount + TrailerCount;

    /// <summary>原始行（不含行尾 CRLF）。</summary>
    public readonly List<string> Lines;

    /// <summary>源文件路径（为空表示内存里构造的）。</summary>
    public string SourcePath = "";

    public SaveFile(List<string> lines) => Lines = lines;

    /// <summary>行数是否够放 flag 表（够才能安全改写 B 面标记）。</summary>
    public bool HasFlags => Lines.Count >= FlagBase + FlagCount;

    /// <summary>这个存档看起来是不是 ch2–ch5 的格式（ch1 是 10318 行的另一套）。</summary>
    public bool LooksModern => Lines.Count == ExpectedLines;

    public static SaveFile Load(string path)
    {
        var text = File.ReadAllText(path, Encoding.UTF8);
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        // 文件末尾的换行会产生一个空串元素：留着会让写回多一行空行，先去掉。
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return new SaveFile(lines) { SourcePath = Path.GetFullPath(path) };
    }

    public void Save(string path)
    {
        // 实测（原版 filech2_0 / filech2_2 的尾部字节）：行间是 CRLF，但**最后一行末尾没有换行**
        // —— 写成 "`r`n" 结尾会多 2 字节，游戏虽然不会读到它，但没必要和原版不一样。
        File.WriteAllText(path, string.Join("\r\n", Lines), new UTF8Encoding(false));
    }

    public SaveFile Clone() => new(new List<string>(Lines)) { SourcePath = SourcePath };

    /// <summary>读一个数字行。行不存在/解析失败返回 0（与游戏 file_text_read_real 的宽松行为接近）。</summary>
    public double GetNumber(int index)
    {
        if (index < 0 || index >= Lines.Count) return 0;
        var t = Lines[index].Trim();
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    /// <summary>写一个数字行：换掉数字部分，尾随空白沿用原行（原本没有尾随空白就补一个空格，与游戏写出的格式一致）。</summary>
    public void SetNumber(int index, double value)
    {
        if (index < 0 || index >= Lines.Count) return;
        var old = Lines[index];
        var trimmed = old.TrimEnd();
        var trailing = old[trimmed.Length..];
        if (trailing.Length == 0) trailing = " ";
        var num = value == Math.Floor(value)
            ? ((long)value).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.####", CultureInfo.InvariantCulture);
        Lines[index] = num + trailing;
    }

    /// <summary>读 global.flag[<paramref name="flagIndex"/>]。</summary>
    public double GetFlag(int flagIndex) => GetNumber(FlagBase + flagIndex);

    /// <summary>写 global.flag[<paramref name="flagIndex"/>]；flag 区不存在或越界返回 false。</summary>
    public bool SetFlag(int flagIndex, double value)
    {
        if (flagIndex < 0 || flagIndex >= FlagCount || !HasFlags) return false;
        SetNumber(FlagBase + flagIndex, value);
        return true;
    }

    /// <summary>flag 区起始行之后紧跟 plot。</summary>
    public double Plot
    {
        get => GetNumber(FlagBase + FlagCount);
        set => SetNumber(FlagBase + FlagCount, value);
    }

    /// <summary>currentroom = chapter*10000 + roomIndex。</summary>
    public double CurrentRoom
    {
        get => GetNumber(FlagBase + FlagCount + 1);
        set => SetNumber(FlagBase + FlagCount + 1, value);
    }

    public double Time
    {
        get => GetNumber(FlagBase + FlagCount + 2);
        set => SetNumber(FlagBase + FlagCount + 2, value);
    }

    /// <summary>存档第 1 行 = 角色名（dr.ini 的 Name 与它同值）。</summary>
    public string PlayerName
    {
        get => Lines.Count > 0 ? Lines[0] : "";
        set { if (Lines.Count > 0) Lines[0] = value; }
    }
}
