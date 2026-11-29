using System.Text;
using ImageMagick;
using UndertaleModLib;
using UndertaleModLib.Util;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Chinese font generator: builds a GameMaker font resource package usable by Neutraled from a system TTF.
///
/// Why it is needed: the fonts shipped with DELTARUNE are ASCII only, so CJK text in the Neutraled console/UI cannot be drawn (blank/boxes).
/// The output matches the FontImport schema (fonts/&lt;name&gt;.json + sheet PNG) and uses **sheet mode**
/// (glyphs sliced by sx/sy/sw/sh out of one large image), avoiding twenty thousand separate PNGs.
///
/// ★ Performance note: **never invoke label: once per character** -- ImageMagick rereads the whole font file every time
///   (simhei.ttf is 9.5MB), and measured, 2000 characters took 7 minutes and still had not finished. CJK/full-width characters advance identically in a font,
///   so render them in batches of **64 characters per row and then slice the cells**; only ASCII/Latin is rendered per character (95 of them, cheap).</summary>
public static class CjkFont
{
    private const int SheetW = 4096;
    private const int MaxSheetH = 4096;
    private const int Batch = 64;

    public static List<int> Charset(string kind, string? scanRoot, string? charList = null)
    {
        // ★ list mode: emit only the characters named in --chars.
        //   Use: some cells in the font package are **blank** (missing from the localized font / absent in the system font), and appear as empty space in the UI.
        //   Re-render just those characters from a system font on demand (e.g. --chars "한국어⚠✓" --font C:/Windows/Fonts/segoeui.ttf),
        //   and merge-fonts.mjs on the build machine (not shipped) replaces the blank cells.
        if (kind == "list")
        {
            var only = new SortedSet<int>();
            foreach (var ch in charList ?? "") if (ch >= 0x20) only.Add(ch);
            return only.ToList();
        }
        var set = new SortedSet<int>();
        if (kind == "used" && !string.IsNullOrEmpty(scanRoot))
            foreach (var ch in ScanUsed(scanRoot)) set.Add(ch);
        for (int c = 0x20; c <= 0x7E; c++) set.Add(c);
        for (int c = 0xA0; c <= 0xFF; c++) set.Add(c);
        for (int c = 0x2000; c <= 0x206F; c++) set.Add(c);
        for (int c = 0x3000; c <= 0x303F; c++) set.Add(c);
        for (int c = 0xFF00; c <= 0xFFEF; c++) set.Add(c);
        // ---- Glyphs for "non-Chinese scripts" needed by the multilingual UI ----
        // ★ The immediate reason for this batch: after switching the UI language to ru the in-game console went **entirely blank** --
        //   the language pack worked (the text really was Russian), but the font package had not a single Cyrillic glyph, so draw_text drew nothing.
        //   The same cause also affects Japanese (kana/kanji gaps), French (œ Œ) and the symbol row (← → ↑ ↓ ■ ⚠).
        for (int c = 0x100; c <= 0x24F; c++) set.Add(c);    // Latin Extended A/B (œ Œ š ž ł đ ď)
        for (int c = 0x370; c <= 0x3FF; c++) set.Add(c);    // Greek letters
        for (int c = 0x400; c <= 0x52F; c++) set.Add(c);    // Cyrillic + supplement (Russian/Ukrainian)
        for (int c = 0x2190; c <= 0x21FF; c++) set.Add(c);  // Arrows ← → ↑ ↓
        for (int c = 0x2500; c <= 0x257F; c++) set.Add(c);  // Box drawing ─ │ ┌ ┐
        for (int c = 0x25A0; c <= 0x25FF; c++) set.Add(c);  // Geometric shapes ■ □ ● ◆ ▶
        for (int c = 0x2600; c <= 0x26FF; c++) set.Add(c);  // Miscellaneous symbols ⚠ ★
        for (int c = 0x3040; c <= 0x30FF; c++) set.Add(c);  // Hiragana / Katakana (Japanese UI)
        if (kind == "hangul")                                // Hangul (Korean UI) -- absent from CJK fonts, must be generated separately from malgun.ttf
        {
            for (int c = 0x1100; c <= 0x11FF; c++) set.Add(c);
            for (int c = 0x3130; c <= 0x318F; c++) set.Add(c);
            for (int c = 0xAC00; c <= 0xD7A3; c++) set.Add(c);  // Hangul syllables, 11172 characters
            return set.ToList();
        }
        // ---- "extra": emit only the characters **not yet present in the existing font package** ----
        // ★ Use: a font moved over from a localization mod is a **Simplified** Chinese set (3580 glyphs), and Traditional Chinese characters are
        //   entirely absent => the screen is full of holes after switching to zh-TW (measured in a screenshot). Here we compute the gap set and render
        //   a supplementary sheet from a system TTF, then merge-fonts.mjs on the build machine (not shipped) appends it to the main package (**without overwriting** existing glyphs).
        if (kind == "extra")
        {
            // ★ First merge "the characters actually used by this project" and "the CJK basic block", then subtract what the main package already has -- otherwise the set is empty
            //   (above, the ScanUsed / CJK ranges are only added when kind=="used" / kind!="used" respectively;
            //    measured, taking them only from set produced "0 characters in total" and failed).
            //   Only the basic block (0x4E00-0x9FFF) is taken: msyh does not fully cover Extended A, and missing glyphs render as empty boxes.
            if (!string.IsNullOrEmpty(scanRoot))
                foreach (var ch in ScanUsed(scanRoot)) set.Add(ch);
            for (int c = 0x4E00; c <= 0x9FFF; c++) set.Add(c);
            var have = new HashSet<int>();
            try
            {
                var baseJson = Path.Combine(scanRoot ?? ".", "fonts", "ntl_font_cjk.json");
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(baseJson));
                foreach (var g in doc.RootElement.GetProperty("Glyphs").EnumerateArray())
                    have.Add(g.GetProperty("Char").GetInt32());
                Paths.Log(L("  补充字体: 现有字体包已有 {0} 个字形", have.Count));
            }
            catch (Exception ex) { Paths.Log(L("  补充字体: 读不到已有字形集（按空处理）: ") + ex.Message); }
            set.RemoveWhere(c => have.Contains(c));
            return set.ToList();
        }
        // ---- "latin": emit only "Latin letters + common punctuation", for re-rendering with the game's own font (8bitoperator JVE) ----
        // ★ Reason: the Latin glyphs we added used to be rendered from a system TTF (YaHei), which is **stylistically inconsistent** with the ASCII
        //   (6x13 pixel style) taken from the vanilla fnt_main in the base CJK font -- in the same word 'd','r','c','k' look game-style while
        //   'ü' is YaHei, visible to the eye (user report: the game uses 8-Bit Operator JVE).
        //   Here we take only the ranges 8bit actually has (ASCII + Latin-1 + Latin Extended + common punctuation + €),
        //   leaving Cyrillic/Greek/arrows/box drawing/kana/CJK to the scripts package, so blank glyphs never overwrite good ones.
        if (kind == "latin")
        {
            var lat = new SortedSet<int>();
            for (int c = 0x20; c <= 0x7E; c++) lat.Add(c);
            for (int c = 0xA0; c <= 0x24F; c++) lat.Add(c);
            for (int c = 0x2000; c <= 0x206F; c++) lat.Add(c);
            lat.Add(0x20AC);                                  // €
            return lat.ToList();
        }
        if (kind == "scripts") return set.ToList();             // Emit only the "non-Chinese scripts" batch, for appending to an existing CJK font package
        if (kind != "used")
        {
            for (int c = 0x4E00; c <= 0x9FFF; c++) set.Add(c);   // CJK basic block, 20902 characters
            for (int c = 0x3400; c <= 0x4DBF; c++) set.Add(c);   // CJK Extended A, 6592 characters
        }
        return set.ToList();
    }

    private static IEnumerable<int> ScanUsed(string root)
    {
        var exts = new[] { ".gml", ".md", ".json", ".txt", ".ntl" };
        var files = new List<string>();
        try
        {
            // ★ lang/ must be included: if characters from an external language pack (especially non-Simplified glyphs) are not in the glyph set,
            //   the whole screen text cannot be drawn after switching to that language -- measured, zh-TW cells were all holes.
            foreach (var sub in new[] { "api", "docs", "lang", "themes", "templates", "plugins", "web", "sdk", "scripts", "live" })
            {
                var d = Path.Combine(root, sub);
                if (Directory.Exists(d)) files.AddRange(Directory.GetFiles(d, "*", SearchOption.AllDirectories));
            }
        }
        catch { }
        var seen = new HashSet<int>();
        foreach (var f in files)
        {
            if (!exts.Contains(Path.GetExtension(f).ToLowerInvariant())) continue;
            string text;
            try { text = File.ReadAllText(f); } catch { continue; }
            foreach (var ch in text)
            {
                if (ch < 0x80) continue;
                // ★ Skip UTF-16 surrogate pairs (U+D800-U+DFFF): iterating a string yields char (UTF-16 code units), so
                //   astral-plane characters (emoji etc., which do occur in docs/lang) each contribute an isolated surrogate code unit,
                //   and feeding that to an ImageMagick label throws
                //   "A valid UTF32 value is between 0x000000 and 0x10ffff ... (Parameter 'utf32')"
                //   => the whole font generation fails. The glyph set only takes BMP; surrogate code units are always skipped.
                if (ch >= 0xD800 && ch <= 0xDFFF) continue;
                if (seen.Add(ch)) yield return ch;
            }
        }
    }

    /// <summary>Render a batch of characters and return the sliced thumbnails (identical advance).</summary>
    private static List<(int ch, MagickImage img, int shift, int w, int h)> RenderBatch(
        List<int> cps, MagickReadSettings rs, bool uniform, int sizePt, List<int> dropped)
    {
        var outp = new List<(int, MagickImage, int, int, int)>();
        if (cps.Count == 0) return outp;
        if (!uniform)
        {
            int spaceW = Math.Max(3, sizePt / 2 + 1);
            foreach (var cp in cps)
            {
                // ★ Spaces must be given a fixed width: label:" " renders 0 wide, which makes
                //   English words all stick together (measured: "NeutraledConsole[F2close]").
                if (cp == 0x20 || cp == 0xA0 || cp == 0x3000)
                {
                    var blank = new MagickImage(MagickColors.Transparent, (uint)spaceW, (uint)Math.Max(1, sizePt));
                    blank.Format = MagickFormat.Png32;
                    outp.Add((cp, blank, spaceW, spaceW, Math.Max(1, sizePt)));
                    continue;
                }
                try
                {
                    var im = new MagickImage("label:" + LabelLiteral(char.ConvertFromUtf32(cp)), rs);
                    if (im.Width == 0 || im.Height == 0) { im.Dispose(); continue; }
                    // ★ Ink gate: when the font has no such character, ImageMagick gives back a fully transparent image;
                    //   keeping it = a blank in the UI (and "covered" would still count it).
                    var _rgba = PageRgba(im);
                    if (_rgba != null && !HasInkIn(_rgba, (int)im.Width, 0, 0, (int)im.Width, (int)im.Height))
                    { im.Dispose(); dropped.Add(cp); continue; }
                    outp.Add((cp, im, (int)im.Width + 1, (int)im.Width, (int)im.Height));
                }
                catch { }
            }
            return outp;
        }
        // ★★ The full-width group must also be rendered **per character**: early versions concatenated a batch of 64 characters into one label: line and then sliced it
        //   evenly by step = round(row width / character count). As soon as one glyph's advance differs from the average in a batch
        //   (full-width punctuation, characters rendered blank because the source font lacks them), **the slice boundaries of every following cell in that batch drift**:
        //   measured, 14 of 20 sampled cells in the main package held a different character (the cell for U+FF08 ( held U+FF09),
        //   while CJK characters in the same batch, whose advance happened to equal size, looked fine -- hence "punctuation misplaced, CJK fine".
        //   Rendering per character gives each glyph its own exact rectangle, so cell placement no longer depends on any average.
        //   The advance is still uniformly size (full-width characters advance by size in the game; CJK cell width must not use the ink width).
        foreach (var cp in cps)
        {
            if (cp == 0x20 || cp == 0xA0 || cp == 0x3000)
            {
                var blank = new MagickImage(MagickColors.Transparent, (uint)Math.Max(1, sizePt), (uint)Math.Max(1, sizePt));
                blank.Format = MagickFormat.Png32;
                outp.Add((cp, blank, sizePt, sizePt, sizePt));
                continue;
            }
            try
            {
                var im = new MagickImage("label:" + LabelLiteral(char.ConvertFromUtf32(cp)), rs);
                if (im.Width == 0 || im.Height == 0) { im.Dispose(); continue; }
                var _rgba = PageRgba(im);
                if (_rgba != null && !HasInkIn(_rgba, (int)im.Width, 0, 0, (int)im.Width, (int)im.Height))
                { im.Dispose(); dropped.Add(cp); continue; }
                outp.Add((cp, im, sizePt, (int)im.Width, (int)im.Height));
            }
            catch { }
        }
        return outp;
    }

    public static (int glyphs, int sheets) Make(string outDir, string ttf, int size, string charset, string fontName, string? scanRoot, string? charList = null)
    {
        if (!File.Exists(ttf)) throw new FileNotFoundException(L("找不到字体文件: ") + ttf);
        Directory.CreateDirectory(outDir);

        var chars = Charset(charset, scanRoot, charList);
        Paths.Log(L("  中文字体: 字符集={0} 共 {1} 个字符，源字体={2}，字号={3}", charset, chars.Count, Path.GetFileName(ttf), size));

        var rs = new MagickReadSettings
        {
            Font = ttf,
            FontPointsize = size,
            BackgroundColor = MagickColors.Transparent,
            FillColor = MagickColors.White
        };

        // Full-width group (CJK/punctuation/full-width, identical advance) and narrow group (ASCII/Latin, rendered per character)
        var wide = chars.Where(c => c >= 0x2E80).ToList();
        var narrow = chars.Where(c => c < 0x2E80).ToList();
        Paths.Log(L("  渲染: 全宽 {0} 个（每批 {1}），窄体 {2} 个", wide.Count, Batch, narrow.Count));

        var items = new List<(int ch, MagickImage img, int shift, int w, int h)>();
        var dropped = new List<int>();
        items.AddRange(RenderBatch(narrow, rs, false, size, dropped));
        for (int i = 0; i < wide.Count; i += Batch)
        {
            var slice = wide.GetRange(i, Math.Min(Batch, wide.Count - i));
            items.AddRange(RenderBatch(slice, rs, true, size, dropped));
            if (i % (Batch * 20) == 0) Paths.Log(L("    …已渲染 {0} 个字形", items.Count));
        }
        if (dropped.Count > 0)
            Paths.Log(L("  ★ 跳过 {0} 个空白字形（源字体里没有这些字，留下只会在界面上画空白）: {1}", dropped.Count, SampleChars(dropped)));
        if (items.Count == 0) throw new Exception(L("没有渲染出任何字形（字体可能不支持这些字符）"));
        Paths.Log(L("  渲染完成: {0} 个字形", items.Count));

        int lineH = items.Max(x => x.h) + 2;
        int descentPad = Math.Max(1, (int)Math.Round(size * 0.2));

        // ★ Vertical alignment (on-device evidence from 2026-10-02, do not walk back into this again): GameMaker draws text on "top of the line + ink row inside the trimmed block"
        //   (model M1: a block's top line is shared by the whole font; neither SourceHeight nor Offset produces vertical displacement), so **the ink's row number inside the
        //   block** is exactly the position on screen. The Latin ink bottom of the game's own fnt_main (8bitoperator JVE) is on row 12; while
        //   ImageMagick's label: rendering places the baseline of TTFs such as Ark higher up (measured ink bottom on row 9) => everything sits 3 px too high on screen,
        //   which the user sees as "the fixed characters are shifted up" (user report: accented letters ä ü ß é ñ ç are 3 px higher than ASCII on the same line).
        //   => After generating/replacing a font package you must re-check: non-descender glyphs (A a H Ä ä ß é ñ) have ink bottom = 12, descender glyphs (g y p ç j) = 14.
        //   Check/fix script: tools/font-align-fix.py (--apply shifts the whole package's ink down to the target row, SH only grows, never shrinks).
        //   Artifact-level check command: ntl-gui.exe --font-probe <chapter data.win> <output directory>

        // Shelf-style layout
        var plan = new List<List<(int ch, MagickImage img, int x, int y, int shift, int w, int h)>>();
        var cur = new List<(int ch, MagickImage img, int x, int y, int shift, int w, int h)>();
        int cx = 0, cy = 0;
        foreach (var (ch, img, shift, w, h) in items)
        {
            // ★ Layout step = max(declared advance, ink width) + 1: a full-width glyph's ink can be 1px wider than size,
            //   and placing by shift would make adjacent cells overlap and the right-edge glyph get covered by the next cell (Copy composition).
            int adv = Math.Max(shift, w) + 1;
            if (cx + adv > SheetW) { cx = 0; cy += lineH + 2; }
            if (cy + lineH > MaxSheetH) { plan.Add(cur); cur = new(); cx = 0; cy = 0; }
            int gy = cy + Math.Max(0, lineH - descentPad - h);
            cur.Add((ch, img, cx, gy, shift, w, h));
            cx += adv;
        }
        if (cur.Count > 0) plan.Add(cur);

        var glyphDefs = new List<GlyphDef>();
        var sheetFiles = new List<string>();
        int sheets = 0;
        for (int si = 0; si < plan.Count; si++)
        {
            var list = plan[si];
            int usedH = list.Max(g => g.y + g.h) + 4;
            int usedW = list.Max(g => g.x + g.w) + 4;
            int pageW = NextPow2(Math.Min(SheetW, Math.Max(1, usedW)));
            int pageH = NextPow2(Math.Min(MaxSheetH, Math.Max(1, usedH)));
            using var canvas = new MagickImage(MagickColors.Transparent, (uint)pageW, (uint)pageH) { Format = MagickFormat.Png32 };
            foreach (var g in list)
                if (g.x + g.w <= pageW && g.y + g.h <= pageH)
                    canvas.Composite(g.img, g.x, g.y, CompositeOperator.Copy);
            var name = $"{fontName}_sheet{si}.png";
            canvas.Write(Path.Combine(outDir, name), MagickFormat.Png32);
            sheetFiles.Add(name);
            foreach (var g in list)
            {
                if (g.x + g.w > pageW || g.y + g.h > pageH) continue;
                glyphDefs.Add(new GlyphDef
                {
                    Char = g.ch, File = "", Sheet = name,
                    SX = g.x, SY = g.y, SW = g.w, SH = g.h,
                    Shift = g.shift, Offset = 0
                });
            }
            Paths.Log(L("  sheet {0}/{1}: {2} 字形, {3}x{4}", si + 1, plan.Count, list.Count, pageW, pageH));
            sheets++;
        }
        foreach (var (_, img, _, _, _) in items) img.Dispose();

        var def = new FontDef
        {
            Name = fontName, EmSize = size, LineHeight = lineH,
            Ascender = (int)Math.Round(size * 0.88), ScaleX = 1, ScaleY = 1, Glyphs = glyphDefs,
            // With a single page, use "pre-paged": the whole sheet becomes the texture page directly, saving the import side's trimming/paging/re-encoding
            Page = sheetFiles.Count == 1 ? sheetFiles[0] : ""
        };
        File.WriteAllText(Path.Combine(outDir, fontName + ".json"),
            System.Text.Json.JsonSerializer.Serialize(def, Paths.Json), new UTF8Encoding(false));
        Paths.Log(L("  字体包已写入 {0}（{1} 字形 / {2} 张 sheet）", outDir, glyphDefs.Count, sheets));
        return (glyphDefs.Count, sheets);
    }


    /// <summary>★ Move a **font** (glyph bitmaps included) out of an existing data.win into a Neutraled font package.
    ///
    /// Use: CJK glyphs should match the vanilla style -- the localization mod (mods/hanhua) replaced the game font with
    /// a "vanilla pixel style + 3500+ common CJK characters" version (measured fnt_main 96 -> 3580 glyphs, AA=0, 12px, metrics unchanged).
    /// Borrowing its glyphs directly is **far more style-consistent** than re-rendering with a system sans-serif font.
    ///
    /// The output also uses the "pre-paged" format (one PNG + per-glyph coordinates), which the import side handles in 30ms.</summary>
    public static (int glyphs, int sheets) FromDataWin(string outDir, string winPath, string sourceFont, string packName)
        => FromFont(outDir, Injector.Load(winPath), sourceFont, packName);

    /// <summary>Same as above, but the source data is **already in memory**.
    /// Deploy time (FontNative) borrows the glyphs of "the data currently being patched": saves a full parse
    /// (chapter data.win can be up to 160MB), and what it borrows is exactly the glyphs on this machine.</summary>
    public static (int glyphs, int sheets) FromFont(string outDir, UndertaleData data, string sourceFont, string packName)
    {
        Directory.CreateDirectory(outDir);
        UndertaleModLib.Models.UndertaleFont? font = null;
        if (!string.IsNullOrEmpty(sourceFont))
            font = data.Fonts.FirstOrDefault(f => f.Name?.Content == sourceFont);
        if (font == null)
            font = data.Fonts.OrderByDescending(f => f.Glyphs.Count).FirstOrDefault();
        if (font == null) throw new Exception(L("源 data.win 里没有字体"));
        var gm = font.Texture?.TexturePage?.TextureData?.Image;
        if (gm == null) throw new Exception(L("字体 {0} 没有可用的纹理页", font.Name?.Content));

        // ★ TPI origin: glyph coordinates (SourceX/Y) are **relative to this font's own TPI sub-rectangle**, while what is exported below is the **whole texture page**,
        //   so pixel reads must add the TPI's SourceX/SourceY.
        //   Evidence (0-mod startup screenshot from 2026-10-03: Latin glyphs in the chapter selector all blurry, CJK fine):
        //   fnt_main of the vanilla root data.win is just a 128x128 sub-rectangle of a shared 2048x2048 texture page
        //   (TPI src=(1806,1162)), and glyph 'A' has relative coordinates (2,36). Ignoring the TPI origin copies the wrong
        //   fragment of another glyph at (2,36) on the page (pixel comparison matches exactly); the real 'A' is at (1806+2, 1162+36).
        //   Runtime GMS2 sampling = TPI.Source + glyph Source (builder/FontMerge.cs:102,107 and
        //   builder/PackExport.cs:453,498 all follow this convention, which is also why vanilla fonts draw correctly).
        //   Note: with a TPI origin of (0,0) this formula is the identity -- the localization baseline case "the whole page is the font's own page" was always correct.
        int ox = 0, oy = 0;
        if (font.Texture != null) { ox = font.Texture.SourceX; oy = font.Texture.SourceY; }

        Paths.Log(L("  源字体: {0}  EmSize={1} AA={2} 字形={3}", font.Name?.Content, font.EmSize, font.AntiAliasing, font.Glyphs.Count));

        // ★ Copy verbatim: export the source texture page directly as PNG and use it as our page, **without changing a single glyph coordinate**.
        //   Early versions rearranged the glyphs onto a new sheet, which produced "wrong spacing + quote-like specks" (the space glyph pointed at 0,0,
        //   which happened to land on a CJK character cell). Rearranging brings no benefit and only introduces coordinate bugs.
        using var srcImg = gm.GetMagickImage();
        int srcW = (int)srcImg.Width, srcH = (int)srcImg.Height;
        if (srcW > SheetW || srcH > MaxSheetH)
            throw new Exception(L("源纹理页 {0}x{1} 超过 {2} 上限，无法原样搬运", srcW, srcH, SheetW));
        var sheetName = packName + "_page.png";
        srcImg.Write(Path.Combine(outDir, sheetName), MagickFormat.Png32);
        Paths.Log(L("  源纹理页已原样导出: {0} {1}x{2}（字形坐标不改）", sheetName, srcW, srcH));

        // ★ Ink gate: when the source font's cell is **empty** (missing from the localized font) it must be skipped.
        //   Copying it over only makes the layer above believe "this character exists" while the screen shows blank (measured: 1414/1938 cells blank on the ja page).
        var pageRgba = PageRgba(srcImg);
        var glyphs = new List<GlyphDef>();
        var seen = new HashSet<int>();
        int skipped = 0, noInk = 0;
        var noInkSample = new List<int>();
        foreach (var g in font.Glyphs)
        {
            int ch = g.Character;
            if (!seen.Add(ch)) continue;
            int w = g.SourceWidth, h = g.SourceHeight;
            // **Absolute** coordinate inside the page = TPI origin + glyph relative coordinate (see the ★ TPI origin explanation above)
            int sx = ox + g.SourceX, sy = oy + g.SourceY;
            if (w <= 0 || h <= 0 || sx + w > srcW || sy + h > srcH) { skipped++; continue; }
            if (pageRgba != null && !HasInkIn(pageRgba, srcW, sx, sy, w, h))
            {
                noInk++;
                if (noInkSample.Count < 40) noInkSample.Add(ch);
                continue;
            }
            glyphs.Add(new GlyphDef
            {
                Char = ch, File = "", Sheet = sheetName,
                SX = sx, SY = sy, SW = w, SH = h,
                Shift = g.Shift, Offset = g.Offset
            });
        }
        if (glyphs.Count == 0) throw new Exception(L("一个字形都没搬过来"));
        // Source fonts often lack the space or have a very narrow one (measured shift=3, looks like no space on screen) -> synthesize a transparent one + widen
        int _half = Math.Max(3, (int)font.EmSize / 2 + 1);
        var _byCh = new Dictionary<int, int>();
        for (int i = 0; i < glyphs.Count; i++) _byCh[glyphs[i].Char] = i;
        foreach (var sc in new[] { 0x20, 0xA0, 0x3000 })
        {
            int w = sc == 0x3000 ? Math.Max(4, (int)font.EmSize) : _half;
            if (_byCh.TryGetValue(sc, out var idx))
            {
                var gg = glyphs[idx];
                if (gg.Shift < w)
                {
                    glyphs[idx] = new GlyphDef
                    {
                        Char = gg.Char, File = "", Sheet = sheetName,
                        SX = gg.SX, SY = gg.SY, SW = gg.SW, SH = gg.SH,
                        Shift = w, Offset = gg.Offset
                    };
                }
            }
            else
            {
                // Point at a blank area in the bottom-right corner of the page (source pages are generally not full)
                glyphs.Add(new GlyphDef
                {
                    Char = sc, File = "", Sheet = sheetName,
                    SX = srcW - 1, SY = srcH - 1, SW = 1, SH = 1, Shift = w, Offset = 0
                });
            }
        }

        var def = new FontDef
        {
            Name = packName,
            EmSize = font.EmSize,
            // ★ Metrics must be **copied verbatim from the source font** (write 0 when the source has 0):
            //   we once filled in "plausible-looking" 9/18 and the glyphs ended up vertically misaligned with vanilla, causing line jitter on screen.
            LineHeight = (int)font.LineHeight,
            Ascender = (int)font.Ascender,
            ScaleX = font.ScaleX == 0 ? 1 : font.ScaleX,
            ScaleY = font.ScaleY == 0 ? 1 : font.ScaleY,
            Page = sheetName,
            Glyphs = glyphs
        };
        File.WriteAllText(Path.Combine(outDir, packName + ".json"),
            System.Text.Json.JsonSerializer.Serialize(def, Paths.Json), new UTF8Encoding(false));
        Paths.Log(L("  搬字形完成: {0} 个（跳过 {1}，其中源里就是空白格 {2}），页 {3}x{4}", def.Glyphs.Count, skipped, noInk, srcW, srcH));
        if (noInk > 0)
            Paths.Log(L("  ★ 空白格已丢弃（源字体里没有墨迹）: {0} 个，样例: {1}", noInk, SampleChars(noInkSample)));
        return (def.Glyphs.Count, 1);
    }

    private static int NextPow2(int v) { int p = 1; while (p < v) p <<= 1; return p; }

    /// <summary>Raw RGBA bytes of the whole page; returns null when the bit depth is not 8 (i.e. give up detection: better not to judge than to kill real glyphs).</summary>
    private static byte[]? PageRgba(MagickImage img)
    {
        try
        {
            var bytes = img.ToByteArray(MagickFormat.Rgba);
            if (bytes.Length != (int)img.Width * (int)img.Height * 4) return null;
            return bytes;
        }
        catch { return null; }
    }

    /// <summary>Whether the rectangle has any "opaque and not pure black" pixel -- this is the criterion for "this character really draws in the font".</summary>
    private static bool HasInkIn(byte[] rgba, int pageW, int x0, int y0, int w, int h)
    {
        int pw = Math.Max(1, pageW);
        int ph = rgba.Length / 4 / pw;
        for (int y = y0; y < y0 + h; y++)
        {
            if (y < 0 || y >= ph) continue;
            for (int x = x0; x < x0 + w; x++)
            {
                if (x < 0 || x >= pw) continue;
                int i = (y * pw + x) * 4;
                if (rgba[i + 3] > 8 && Math.Max(rgba[i], Math.Max(rgba[i + 1], rgba[i + 2])) > 8) return true;
            }
        }
        return false;
    }

    /// <summary>ImageMagick's label:/caption: interprets the text once more as a "file name escape":
    /// a single backslash gets eaten (TranslateText treats it as the start of an escape) => the render is a fully transparent image,
    /// so the ASCII glyph for "backslash" can never enter the font package
    /// (measured: --chars "\\" reports "no glyphs were rendered", while the same character is silently skipped in the full 5666-character table).
    /// Here the backslash is doubled per IM rules so that the literal character is rendered.</summary>
    internal static string LabelLiteral(string s) => s.Replace("\\", "\\\\");

    private static string SampleChars(List<int> cps)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < cps.Count && i < 12; i++) if (cps[i] >= 0x20) sb.Append(char.ConvertFromUtf32(cps[i]));
        return sb.Length > 0 ? sb.ToString() : L("（都是控制字符）");
    }
}
