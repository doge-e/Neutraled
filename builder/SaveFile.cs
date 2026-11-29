using System.Globalization;
using System.Text;

namespace Neutraled.Builder;

/// <summary>Reading and writing DELTARUNE save files (filech&lt;chapter&gt;_&lt;slot&gt;).
///
/// The format comes from empirical decompilation evidence (scr_saveprocess / scr_load; ch2–ch5 share the same layout, ch1 uses a different old 10318-line format):
///   · Plain text, one field per line, line order identical to scr_saveprocess; numeric lines end with one space (GM's write_real habit),
///     while string lines (line 1, the character name) have no trailing space.
///   · Field layout: 1 character name / 6 othername / 3 char / gold,xp,lv,inv,invc,darkzone / 5×62 (character abilities and items) /
///     3（boltspeed,grazeamt,grazesize）/ 13×2（item,keyitem）/ 48×2（weapon,armor）/ 72（pocketitem）/
///     13 (tension…ladef) / 8×2 (litem,phone) / **2500 lines of global.flag[0..2499]** / plot / currentroom / time.
///   · ⇒ flag[0] is at 0-based line 552 (1-based 553); 3055 lines in total.
///   · currentroom encoding = chapter*10000 + roomIndex (in scr_load the chapter number is only added when &lt;10000).
///
/// Write strategy: **change only the numeric part of the target line, keeping that line's original trailing whitespace**, and leave every other line untouched —
/// this way, even if field counts differ between versions, we never corrupt parts of the player's save that we do not understand.
/// </summary>
public sealed class SaveFile
{
    /// <summary>0-based line number of flag[0] (= the first 16 lines above + 5*62 + 3 + 26 + 96 + 72 + 13 + 16).</summary>
    public const int FlagBase = 552;

    /// <summary>Number of flags in a save (scr_saveprocess always writes 2500 lines).</summary>
    public const int FlagCount = 2500;

    /// <summary>Lines that follow the flag table: plot / currentroom / time.</summary>
    public const int TrailerCount = 3;

    /// <summary>Total line count expected for a ch2–ch5 save.</summary>
    public const int ExpectedLines = FlagBase + FlagCount + TrailerCount;

    /// <summary>The raw lines (without trailing CRLF).</summary>
    public readonly List<string> Lines;

    /// <summary>Source file path (empty means it was constructed in memory).</summary>
    public string SourcePath = "";

    public SaveFile(List<string> lines) => Lines = lines;

    /// <summary>Whether there are enough lines for the flag table (only then can B-side flags be rewritten safely).</summary>
    public bool HasFlags => Lines.Count >= FlagBase + FlagCount;

    /// <summary>Whether this save looks like the ch2–ch5 format (ch1 uses a different, 10318-line layout).</summary>
    public bool LooksModern => Lines.Count == ExpectedLines;

    public static SaveFile Load(string path)
    {
        var text = File.ReadAllText(path, Encoding.UTF8);
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        // A trailing newline at end of file produces one empty string element: keeping it would add a blank line on write-back, so drop it first.
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return new SaveFile(lines) { SourcePath = Path.GetFullPath(path) };
    }

    public void Save(string path)
    {
        // Measured (trailing bytes of vanilla filech2_0 / filech2_2): lines are separated by CRLF, but **the last line has no trailing newline**
        // — ending with "`r`n" would add 2 bytes; the game would not read them, but there is no reason to differ from vanilla.
        File.WriteAllText(path, string.Join("\r\n", Lines), new UTF8Encoding(false));
    }

    public SaveFile Clone() => new(new List<string>(Lines)) { SourcePath = SourcePath };

    /// <summary>Reads a numeric line. Returns 0 if the line is missing or fails to parse (close to the lenient behavior of the game's file_text_read_real).</summary>
    public double GetNumber(int index)
    {
        if (index < 0 || index >= Lines.Count) return 0;
        var t = Lines[index].Trim();
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    /// <summary>Writes a numeric line: replaces the numeric part and keeps the original trailing whitespace (adds one space if there was none, matching the format the game writes).</summary>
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

    /// <summary>Reads global.flag[<paramref name="flagIndex"/>].</summary>
    public double GetFlag(int flagIndex) => GetNumber(FlagBase + flagIndex);

    /// <summary>Writes global.flag[<paramref name="flagIndex"/>]; returns false if the flag area is missing or the index is out of range.</summary>
    public bool SetFlag(int flagIndex, double value)
    {
        if (flagIndex < 0 || flagIndex >= FlagCount || !HasFlags) return false;
        SetNumber(FlagBase + flagIndex, value);
        return true;
    }

    /// <summary>plot immediately follows the first line of the flag area.</summary>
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

    /// <summary>Save line 1 = character name (the Name in dr.ini has the same value).</summary>
    public string PlayerName
    {
        get => Lines.Count > 0 ? Lines[0] : "";
        set { if (Lines.Count > 0) Lines[0] = value; }
    }
}
