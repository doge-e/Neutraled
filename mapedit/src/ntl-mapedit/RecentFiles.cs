using System.Text.Json;

namespace NtlMapEdit;

/// <summary>
/// 「文件 → 最近打开」的持久列表（P1-3）。最多 <see cref="Limit"/> 条，最新的在最前。
///
/// 为什么单独一个类：EditorForm 只该管「显示菜单 / 打开失败就删一条」，
/// 读写 JSON、去重、压缩路径这些琐事放这里，自测也能脱离窗体直接跑。
///
/// 位置固定在 &lt;gameRoot&gt;\Neutraled\editor\recent.json（和自动拼接规则共用 editor 目录，
/// 不往游戏根散文件）；拿不到游戏根（未打开过任何文件）时退回
/// %LOCALAPPDATA%\DRMapEditor\recent-files.json，避免往只读目录写。
/// 所有 IO 失败都当成「没有历史」处理，绝不阻塞打开流程。
/// </summary>
public sealed class RecentFiles
{
    public const int Limit = 8;

    private readonly List<string> _paths = new();

    public IReadOnlyList<string> Paths => _paths;
    public int Count => _paths.Count;

    /// <summary>最近文件记录的位置：优先进游戏根下的 editor 目录，其次用户本地应用数据。</summary>
    public static string FilePath(string? gameRoot) => string.IsNullOrWhiteSpace(gameRoot)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DRMapEditor", "recent-files.json")
        : Path.Combine(gameRoot!, "Neutraled", "editor", "recent.json");

    /// <summary>统一成绝对路径（失败就保留原始输入），保证去重与菜单显示看到的同一条。</summary>
    public static string Normalize(string? path)
    {
        string text = (path ?? string.Empty).Trim();
        if (text.Length == 0) return text;
        try { return Path.GetFullPath(text); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return text;
        }
    }

    /// <summary>记录一次成功打开（移到首位）。返回 true 表示这条是新出现/被提前的。</summary>
    public bool Record(string? path)
    {
        string full = Normalize(path);
        if (full.Length == 0) return false;
        bool wasFirst = _paths.Count > 0 && string.Equals(_paths[0], full, StringComparison.OrdinalIgnoreCase);
        _paths.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
        _paths.Insert(0, full);
        Trim();
        return !wasFirst;
    }

    /// <summary>把一条从列表里删掉（打开失败时用）。返回是否真的存在。</summary>
    public bool Remove(string? path)
    {
        string full = Normalize(path);
        if (full.Length == 0) return false;
        return _paths.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    public void Clear() => _paths.Clear();

    private void Trim()
    {
        while (_paths.Count > Limit) _paths.RemoveAt(_paths.Count - 1);
    }

    /// <summary>读列表。文件不存在/损坏一律返回空表，不抛异常。</summary>
    public static RecentFiles Load(string? path)
    {
        var list = new RecentFiles();
        string file = string.IsNullOrWhiteSpace(path) ? FilePath(null) : path!;
        try
        {
            if (!File.Exists(file)) return list;
            var loaded = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(file));
            if (loaded == null) return list;
            foreach (var entry in loaded)
            {
                string full = Normalize(entry);
                if (full.Length == 0) continue;
                if (list._paths.Exists(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase))) continue;
                list._paths.Add(full);
                if (list._paths.Count >= Limit) break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Console.Error.WriteLine("[recent] load failed: " + ex.Message);
            list._paths.Clear();
        }
        return list;
    }

    /// <summary>写列表（先写 .tmp 再整体替换，半截写入不会毁掉旧列表）。失败返回 false 并打日志。</summary>
    public bool Save(string? path)
    {
        string file = string.IsNullOrWhiteSpace(path) ? FilePath(null) : path!;
        try
        {
            string? dir = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(_paths, new JsonSerializerOptions { WriteIndented = true });
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, file, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Console.Error.WriteLine("[recent] save failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>菜单里的一行文字：章节（+ 原版标记）+ 中间省略的目录。</summary>
    public static string Describe(string? path, int maxPathChars = 52)
    {
        string full = Normalize(path);
        if (full.Length == 0) return "（未知路径）";
        int chapter = StartupSettings.GuessChapter(full);
        string chapterText = chapter > 0 ? "Chapter " + chapter : "未识别章节";
        string baseline = StartupSettings.IsBaselinePath(full) ? "（原版基线）" : string.Empty;
        string dir = Path.GetDirectoryName(full) ?? string.Empty;
        return chapterText + baseline + " · " + CompactMiddle(dir, maxPathChars);
    }

    /// <summary>超长路径中间省略：保留头尾，中间用 ... 代替（tooltip 里始终给完整路径）。</summary>
    public static string CompactMiddle(string? text, int maxChars)
    {
        string s = text ?? string.Empty;
        if (maxChars < 5) maxChars = 5;
        if (s.Length <= maxChars) return s;
        int keep = maxChars - 3;
        int head = (keep + 1) / 2;
        int tail = keep - head;
        return s[..head] + "..." + s[^tail..];
    }
}
