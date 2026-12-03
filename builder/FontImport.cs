using System.Text.Json;
using ImageMagick;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

public sealed class GlyphDef
{
    public int Char { get; set; }
    /// <summary>File name when there is one PNG per glyph (relative to fontsDir). Leave empty in sheet / pre-packed page mode.</summary>
    public string File { get; set; } = "";
    /// <summary>Sheet mode: the full-page PNG containing the glyph (relative to fontsDir).</summary>
    public string Sheet { get; set; } = "";
    public int SX { get; set; }
    public int SY { get; set; }
    public int SW { get; set; }
    public int SH { get; set; }
    /// <summary>Glyph horizontal advance. **Nullable**: omitted (null) → defaults to the glyph width; explicit 0 → stays 0.</summary>
    public int? Shift { get; set; }
    public int Offset { get; set; }
}

public sealed class FontDef
{
    public string Name { get; set; } = "";
    public float EmSize { get; set; } = 16;
    public int LineHeight { get; set; } = 20;
    public int Ascender { get; set; } = 14;
    public float ScaleX { get; set; } = 1;
    public float ScaleY { get; set; } = 1;
    /// <summary>★ Pre-packed page mode: glyphs are already laid out in one PNG (arranged by the generator), so use it directly as the texture page —
    /// skips "per-glyph cropping + page repacking + PNG re-encoding" (measured: 28190 glyphs take 10.6 s: decode 4.0 + repack 1.7 + re-encode 4.9).
    /// If empty, fall back to the old path (the per-glyph file format of --export-packs).</summary>
    public string Page { get; set; } = "";
    public List<GlyphDef> Glyphs { get; set; } = new();
}

/// <summary>Font pack import (fonts/*.json). Three sources:
///   1) **Pre-packed page** (Page field): the page PNG is used directly as the texture page — fastest; CJK fonts take this path;
///   2) **sheet mode** (per-glyph Sheet + sx/sy/sw/sh): repacks the page; compatible with hand-written packs;
///   3) one PNG per glyph (File field): the format exported by --export-packs.
/// The texture page size is a power of two based on actual usage (the old implementation fixed 4096×4096 = 67 MB of VRAM).</summary>
public static class FontImport
{
    private const int MaxPage = 4096;

    public static int Import(UndertaleData data, string fontsDir)
    {
        var jsonFiles = Directory.GetFiles(fontsDir, "*.json", SearchOption.TopDirectoryOnly);
        if (jsonFiles.Length == 0) return 0;

        int done = 0;
        foreach (var jf in jsonFiles)
        {
            FontDef? def;
            try { def = JsonSerializer.Deserialize<FontDef>(File.ReadAllText(jf), Paths.Json); }
            catch (Exception ex) { Paths.Log(L("    [警告] 解析失败 {0}: {1}", Path.GetFileName(jf), ex.Message)); continue; }
            if (def == null || string.IsNullOrEmpty(def.Name) || def.Glyphs.Count == 0) continue;

            // ---------- 1) Pre-packed page: use the page image directly, zero image processing ----------
            if (!string.IsNullOrEmpty(def.Page))
            {
                var pp = Path.Combine(fontsDir, def.Page);
                if (!File.Exists(pp)) { Paths.Log(L("    [警告] {0}: 找不到页图 {1}", def.Name, def.Page)); continue; }
                var bytes = File.ReadAllBytes(pp);
                int pw = 0, ph = 0;
                if (bytes.Length > 24)
                {
                    pw = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
                    ph = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
                }
                if (pw <= 0 || ph <= 0) { Paths.Log(L("    [警告] {0}: 页图尺寸读不出来", def.Name)); continue; }
                var placed0 = def.Glyphs.Select(g => (g, g.SX, g.SY, g.SW, g.SH)).ToList();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                if (UpsertFont(data, def, bytes, pw, ph, placed0))
                {
                    Paths.Log(L("    字体: {0} {1} 字形，纹理页 {2}x{3}（预拼页直用，{4}ms）", def.Name, placed0.Count, pw, ph, sw.ElapsedMilliseconds));
                    done++;
                }
                continue;
            }

            // ---------- 2/3) Old path: take glyph images → layout → repack page ----------
            var sources = new List<(GlyphDef g, MagickImage img)>();
            var sheets = new Dictionary<string, MagickImage>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in def.Glyphs)
            {
                MagickImage? img = null;
                try
                {
                    if (!string.IsNullOrEmpty(g.Sheet))
                    {
                        if (!sheets.TryGetValue(g.Sheet, out var sheet))
                        {
                            var sp = Path.Combine(fontsDir, g.Sheet);
                            if (!File.Exists(sp)) continue;
                            sheet = new MagickImage(sp);
                            sheets[g.Sheet] = sheet;
                        }
                        img = (MagickImage)sheet.Clone();
                        img.Crop(new MagickGeometry(g.SX, g.SY, (uint)Math.Max(1, g.SW), (uint)Math.Max(1, g.SH)));
                    }
                    else
                    {
                        var path = Path.Combine(fontsDir, g.File);
                        if (!File.Exists(path)) continue;
                        img = new MagickImage(path);
                    }
                }
                catch { img?.Dispose(); continue; }
                sources.Add((g, img));
            }
            if (sources.Count == 0) { foreach (var s in sheets.Values) s.Dispose(); continue; }

            int cx = 0, cy = 0, rowH = 0, usedW = 0, usedH = 0;
            var placed = new List<(GlyphDef g, int x, int y, int w, int h)>();
            foreach (var (g, img) in sources)
            {
                int w = (int)img.Width, h = (int)img.Height;
                if (cx + w > MaxPage) { cx = 0; cy += rowH + 1; rowH = 0; }
                placed.Add((g, cx, cy, w, h));
                cx += w + 1;
                if (h > rowH) rowH = h;
                if (cx > usedW) usedW = cx;
                if (cy + h > usedH) usedH = cy + h;
            }
            int pageW = NextPow2(Math.Min(MaxPage, Math.Max(1, usedW)));
            int pageH = NextPow2(Math.Min(MaxPage, Math.Max(1, usedH)));
            using var page = new MagickImage(MagickColors.Transparent, (uint)pageW, (uint)pageH) { Format = MagickFormat.Png32 };
            var kept = new List<(GlyphDef g, int x, int y, int w, int h)>();
            for (int i = 0; i < sources.Count; i++)
            {
                var (g, img) = sources[i];
                var p = placed[i];   // Must use the loop index: kept.Count drifts out of sync with sources once glyphs get culled
                if (p.x + p.w > pageW || p.y + p.h > pageH) { img.Dispose(); continue; }
                page.Composite(img, p.x, p.y, CompositeOperator.Copy);
                kept.Add(p);
                img.Dispose();
            }
            foreach (var s in sheets.Values) s.Dispose();
            if (kept.Count == 0) continue;
            // Strip metadata before encoding: ImageMagick stamps tIME / date:create into every PNG,
            // so the same pixels would produce different bytes on each deploy (same fix as PackExport).
            page.Strip();
            var png = page.ToByteArray(MagickFormat.Png32);
            if (UpsertFont(data, def, png, pageW, pageH, kept))
            {
                Paths.Log(L("    字体: {0} {1} 字形，纹理页 {2}x{3}", def.Name, kept.Count, pageW, pageH));
                done++;
            }
        }
        return done;
    }

    /// <summary>Write the texture page + TPI + font resources + glyph table (shared by both paths).</summary>
    private static bool UpsertFont(UndertaleData data, FontDef def, byte[] pngBytes, int pageW, int pageH,
                                   List<(GlyphDef g, int x, int y, int w, int h)> placed)
    {
        if (placed.Count == 0) return false;
        var tex = new UndertaleEmbeddedTexture
        {
            // Seed from the layout, not the PNG bytes: ImageMagick's encoder is not byte-stable
            // across runs, and a name that follows the encoder would keep the artifact irreproducible.
            Name = data.Strings.MakeString(DeterministicName.Of("ntl_font_",
                def.Name + "|" + pageW + "x" + pageH + "|" + placed.Count + "|" + placed[0].g.Char + "," + placed[^1].g.Char)),
            Scaled = 1,
            GeneratedMips = 0,
            TextureExternal = false,
            TextureWidth = pageW,
            TextureHeight = pageH
        };
        tex.TextureData = new UndertaleEmbeddedTexture.TexData { Image = GMImage.FromPng(pngBytes, true) };
        data.EmbeddedTextures.Add(tex);

        var tpi = new UndertaleTexturePageItem
        {
            Name = data.Strings.MakeString(DeterministicName.Of("ntl_fonttpi_",
                def.Name + "|" + pageW + "x" + pageH + "|" + placed.Count + "|" + placed[0].g.Char + "," + placed[^1].g.Char)),
            SourceX = 0, SourceY = 0,
            SourceWidth = (ushort)pageW, SourceHeight = (ushort)pageH,
            TargetX = 0, TargetY = 0,
            TargetWidth = (ushort)pageW, TargetHeight = (ushort)pageH,
            BoundingWidth = (ushort)pageW, BoundingHeight = (ushort)pageH,
            TexturePage = tex
        };
        data.TexturePageItems.Add(tpi);

        var font = data.Fonts.FirstOrDefault(f => f.Name?.Content == def.Name);
        if (font == null)
        {
            font = new UndertaleFont { Name = data.Strings.MakeString(def.Name) };
            data.Fonts.Add(font);
        }
        font.DisplayName = data.Strings.MakeString(def.Name);
        font.EmSize = def.EmSize;
        font.EmSizeIsFloat = false;
        font.Bold = false;
        font.Italic = false;
        font.Charset = 0;
        font.AntiAliasing = 0;
        font.RangeStart = 0;
        font.RangeEnd = 0;
        font.Texture = tpi;
        font.ScaleX = def.ScaleX;
        font.ScaleY = def.ScaleY;
        font.Ascender = (uint)def.Ascender;
        font.LineHeight = (uint)def.LineHeight;
        font.SDFSpread = 0;
        font.AscenderOffset = 0;

        /// The glyph table **must be written in ascending Character order**: at runtime GMS2 binary-searches an ordered array of glyphs;
        /// out of order, two misplaced "block boundaries" are enough to make a whole batch of characters (Han/kana/Cyrillic) unfindable ⇒ the UI goes blank,
        /// while ASCII (the ordered head segment) and Hangul (the ordered tail segment) still work. Merging packs from multiple sheets needs extra care.
        placed.Sort((a, b) => a.g.Char.CompareTo(b.g.Char));

        font.Glyphs.Clear();
        foreach (var (g, x, y, w, h) in placed)
        {
            font.Glyphs.Add(new UndertaleFont.Glyph
            {
                Character = (ushort)g.Char,
                SourceX = (ushort)x,
                SourceY = (ushort)y,
                SourceWidth = (ushort)w,
                SourceHeight = (ushort)h,
                Shift = (short)(g.Shift ?? w),
                Offset = (short)g.Offset
            });
        }
        return true;
    }

    private static int NextPow2(int v) { int p = 1; while (p < v) p <<= 1; return p; }
}
