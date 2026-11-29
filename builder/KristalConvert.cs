using System.Text;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Kristal Lua -> NTL Lua 辅助转换（F7）
/// 扫描 Kristal mod 的 Lua 脚本，标出可自动改写 / 需人工确认 / 不支持的地方。</summary>
public static class KristalConvert
{
    public sealed class Report
    {
        public int Files = 0;
        public int Converted = 0;
        public List<string> Mechanical = new();
        public List<string> Manual = new();
        public List<string> Unsupported = new();
    }

    // 关键词 -> 说明（用 Contains 检测，避免正则转义问题）
    private static readonly string[,] ManualPatterns = new[,]
    {
        { "require(", "require path: Kristal uses scripts.xxx; NTL needs a mod-relative path" },
        { "love.graphics.", "LOVE2D graphics: only basic drawing is bridged; images/fonts/canvases must use GM sprites" },
        { "love.audio.", "LOVE2D audio: use Kristal.playSound / Music.play instead" },
        { "Assets.", "Asset loading: convert the assets into an NTL asset pack first" },
        { "Registry.", "Kristal Registry: partially bridged; verify complex usages" },
        { "Stage(", "Stage object: not bridged" },
        { "Textbox", "Textbox: not bridged (use DELTARUNE dialogue boxes instead)" },
        { "Game.world:addChild", "world:addChild is bridged" },
        { "Game.battle", "battle field: partially bridged" },
    };

    private static readonly string[,] UnsupportedPatterns = new[,]
    {
        { "love.window.", "Window operations: NTL runs inside GM, so there is no window control" },
        { "love.event.", "LOVE event system: use NTL on_* events instead" },
        { "love.thread.", "Threads: not supported" },
        { "os.execute", "External processes: not supported for security reasons" },
        { "io.popen", "External processes: not supported for security reasons" },
    };

    public static Report Convert(string srcDir, string outDir)
    {
        var rep = new Report();
        if (!Directory.Exists(srcDir)) { Console.WriteLine(L("[错误] 目录不存在: ") + srcDir); return rep; }

        Directory.CreateDirectory(outDir);
        var files = Directory.GetFiles(srcDir, "*.lua", SearchOption.AllDirectories);
        Console.WriteLine(L("扫描 ") + files.Length + L(" 个 .lua 文件..."));

        foreach (var f in files)
        {
            rep.Files++;
            var rel = Path.GetRelativePath(srcDir, f);
            var src = File.ReadAllText(f);
            var orig = src;

            // 唯一安全的机械替换
            if (src.Contains("love.graphics.print("))
            {
                src = src.Replace("love.graphics.print(", "ntl_console_log(");
                rep.Mechanical.Add(rel + ": love.graphics.print -> ntl_console_log");
            }

            for (int i = 0; i < ManualPatterns.GetLength(0); i++)
                if (src.Contains(ManualPatterns[i, 0]))
                    rep.Manual.Add(rel + ": " + ManualPatterns[i, 1]);

            for (int i = 0; i < UnsupportedPatterns.GetLength(0); i++)
                if (src.Contains(UnsupportedPatterns[i, 0]))
                    rep.Unsupported.Add(rel + ": " + UnsupportedPatterns[i, 1]);

            var outPath = Path.Combine(outDir, rel);
            var outParent = Path.GetDirectoryName(outPath);
            if (outParent != null) Directory.CreateDirectory(outParent);
            var nl = Environment.NewLine;
            var header = "-- Converted by Neutraled KristalConvert (original file: " + rel + ")" + nl +
                         "-- Converted at: " + DateTime.Now.ToString("s") + nl +
                         "-- See CONVERSION.md for the places that need manual review" + nl + nl;
            File.WriteAllText(outPath, header + src);
            if (src != orig) rep.Converted++;
        }

        var sb = new StringBuilder();
        var br = Environment.NewLine;
        sb.Append("# Kristal -> Neutraled Conversion Report" + br + br);
        sb.Append("- Files scanned: " + rep.Files + br);
        sb.Append("- Auto-rewritten: " + rep.Converted + br);
        sb.Append("- Needs manual review: " + rep.Manual.Count + br);
        sb.Append("- Unsupported: " + rep.Unsupported.Count + br + br);

        if (rep.Mechanical.Count > 0)
        {
            sb.Append("## Auto-rewritten" + br);
            foreach (var m in rep.Mechanical.Distinct().Take(50)) sb.Append("- " + m + br);
            sb.Append(br);
        }
        if (rep.Manual.Count > 0)
        {
            sb.Append("## Needs manual review (important)" + br);
            foreach (var m in rep.Manual.Distinct().Take(80)) sb.Append("- " + m + br);
            sb.Append(br);
        }
        if (rep.Unsupported.Count > 0)
        {
            sb.Append("## Unsupported (needs rewriting)" + br);
            foreach (var m in rep.Unsupported.Distinct().Take(50)) sb.Append("- " + m + br);
            sb.Append(br);
        }

        File.WriteAllText(Path.Combine(outDir, "CONVERSION.md"), sb.ToString());

        Console.WriteLine(L("===== Kristal 转换完成 ====="));
        Console.WriteLine(L("  文件: ") + rep.Files + L("  自动改写: ") + rep.Converted);
        Console.WriteLine(L("  需人工确认: ") + rep.Manual.Count + L("  不支持: ") + rep.Unsupported.Count);
        Console.WriteLine(L("  输出: ") + outDir);
        return rep;
    }
}