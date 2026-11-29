using UndertaleModLib;
using UndertaleModLib.Util;
using ImageMagick;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>List the fonts and metrics in data.win and export texture-page samples (for analyzing the original font style).</summary>
public static class FontProbe
{
    public static int Run(string winPath, string outDir)
    {
        Directory.CreateDirectory(outDir);
        if (string.IsNullOrWhiteSpace(winPath) || !File.Exists(winPath))
        {
            Console.WriteLine(L("  [错误] 找不到 {0}", string.IsNullOrWhiteSpace(winPath) ? "data.win" : winPath));
            return 2;
        }
        var data = Injector.Load(winPath);
        Console.WriteLine(L("字体数: {0}", data.Fonts.Count));
        foreach (var f in data.Fonts)
        {
            Console.WriteLine($"  {f.Name?.Content}  EmSize={f.EmSize} LineHeight={f.LineHeight} Ascender={f.Ascender} " +
                              $"Scale=({f.ScaleX},{f.ScaleY}) AA={f.AntiAliasing} Glyphs={f.Glyphs.Count} Charset={f.Charset}");
            var g0 = f.Glyphs.FirstOrDefault(g => g.Character == 'A') ?? f.Glyphs.FirstOrDefault();
            if (g0 != null)
                Console.WriteLine(L("      样例 '{0}': {1}x{2} @({3},{4}) Shift={5} Offset={6}", (char)g0.Character, g0.SourceWidth, g0.SourceHeight, g0.SourceX, g0.SourceY, g0.Shift, g0.Offset));
            // Texture page geometry (diagnostic): Glyph rects are ultimately interpreted against this page, and Scaled decides whether the runtime reads them at 2x
            var tpi0 = f.Texture;
            var tex0 = tpi0?.TexturePage;
            if (tpi0 != null)
                Console.WriteLine($"      TPI src=({tpi0.SourceX},{tpi0.SourceY}) {tpi0.SourceWidth}x{tpi0.SourceHeight} tgt=({tpi0.TargetX},{tpi0.TargetY}) {tpi0.TargetWidth}x{tpi0.TargetHeight} bound={tpi0.BoundingWidth}x{tpi0.BoundingHeight}");
            if (tex0 != null)
                Console.WriteLine($"      TEX {tex0.Name?.Content} {tex0.TextureWidth}x{tex0.TextureHeight} Scaled={tex0.Scaled} Mips={tex0.GeneratedMips} External={tex0.TextureExternal}");
            var im0 = tex0?.TextureData?.Image;
            if (im0 != null)
                Console.WriteLine($"      IMG stored bitmap {im0.Width}x{im0.Height} (declared {tex0!.TextureWidth}x{tex0.TextureHeight}; ratio {tex0.TextureWidth / (double)Math.Max(1, im0.Width):0.###})");
        }
        foreach (var f in data.Fonts)
        {
            var pg = f.Texture?.TexturePage;
            var gm = pg?.TextureData?.Image;
            if (gm == null) continue;
            try
            {
                using var mi = gm.GetMagickImage();
                var p = Path.Combine(outDir, "font_" + Sanitize(f.Name?.Content ?? "x") + ".png");
                mi.Write(p, MagickFormat.Png32);
                Console.WriteLine(L("样张: {0}  {1}x{2}", Path.GetFileName(p), mi.Width, mi.Height));
            }
            catch (Exception ex) { Console.WriteLine(L("  样张失败 {0}: {1}", f.Name?.Content, ex.Message)); }
        }
        // Export each font's character table (for coverage analysis)
        foreach (var f in data.Fonts)
        {
            var name = Sanitize(f.Name?.Content ?? "x");
            var codes = f.Glyphs.Select(g => (int)g.Character).OrderBy(x => x).ToList();
            File.WriteAllText(Path.Combine(outDir, "chars_" + name + ".txt"), string.Join(",", codes));
        }
        // diag: key glyph records + glyph table self-check (temporary diagnostic, read-only)
        foreach (var f in data.Fonts)
        {
            var nm = f.Name?.Content ?? "?";
            // diag2: walk every font and find which ones have Latin-1 / Cyrillic
            int inversions = 0; ushort prevCh = 0;
            var dupChars = new List<int>();
            var seenCh = new HashSet<int>();
            foreach (var g in f.Glyphs)
            {
                if (g.Character < prevCh) inversions++;
                prevCh = g.Character;
                if (!seenCh.Add(g.Character)) dupChars.Add(g.Character);
            }
            Console.WriteLine($"  [self-check] {nm}: glyphs {f.Glyphs.Count} inversions {inversions} duplicate chars {dupChars.Count}" +
                              (dupChars.Count > 0 ? " e.g.: " + string.Join(",", dupChars.Take(8).Select(c => "U+" + c.ToString("X4"))) : ""));
            bool interesting = f.Glyphs.Any(x => x.Character == 0xE4 || x.Character == 0x416 || x.Character == 0x8FD9);
            if (!nm.StartsWith("ntl_font") && !interesting) continue;
            foreach (var cp in new int[] { 0x41, 0x75, 0x67, 0xE4, 0xFC, 0xDF, 0x430, 0x432, 0x7BC0, 0x8FD9, 0x662F, 0x4F46, 0x82E5, 0x5E73, 0x8861, 0x88AB })
            {
                var gl = f.Glyphs.FirstOrDefault(x => x.Character == cp);
                if (gl == null) { Console.WriteLine($"        missing U+{cp:X4}"); continue; }
                Console.WriteLine($"        U+{cp:X4} -> {gl.SourceWidth}x{gl.SourceHeight} @({gl.SourceX},{gl.SourceY}) Shift={gl.Shift} Offset={gl.Offset}");
            }
        }
        // Glyph rect table (for the external "probe-exported page + per-cell ink" check: verify the font after deployment can really draw them)
        foreach (var f in data.Fonts)
        {
            var gname = Sanitize(f.Name?.Content ?? "x");
            // sh/of = Shift/Offset: the deploy-time local glyph override lays out by Shift, so the probe must carry them out
            var rows = f.Glyphs.Select(g => "{\"c\":" + (int)g.Character + ",\"x\":" + g.SourceX + ",\"y\":" + g.SourceY +
                ",\"w\":" + g.SourceWidth + ",\"h\":" + g.SourceHeight + ",\"sh\":" + g.Shift + ",\"of\":" + g.Offset + "}");
            File.WriteAllText(Path.Combine(outDir, "glyphs_" + gname + ".json"), "[" + string.Join(",", rows) + "]");
        }
        Console.WriteLine(L("字符表已导出 chars_*.txt"));
        return 0;
    }
    private static string Sanitize(string s) => new string(s.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray());
}
