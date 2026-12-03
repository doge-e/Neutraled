using ImageMagick;
using UndertaleModLib.Util;
using UndertaleModLib;
using UndertaleModLib.Models;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Font completion ("font glyph support"): merges glyphs from the built-in font pack ntl_font_cjk into **the game's own fonts**.
///
/// Why it is needed: the localization team only delivers text (lang/lang_*.json), not fonts; and the vanilla fnt_main has just 96 ASCII glyphs.
/// After the Chinese localization pack replaces lang_en.json with Chinese, the Chinese text **cannot draw a single character** in game (that is exactly how
/// the chapter-1 legend text came out completely blank). Previously the only option was a "whole-package data.win" mod carrying the font along; a text-only mod had no solution.
///
/// Approach (the page stays 2048 square, the same spec as the vanilla/localization-pack font pages):
///   1) crop the **tight bounding box** of the old glyph pixels and paste it at (0,0) of the new page, then subtract the box origin from all old glyph coordinates (rebase);
///   2) crop the missing glyphs from the built-in font pack page, scale them by the EmSize ratio and shelf-pack them into the free area after the bounding box;
///   3) after appending the glyph records, **re-sort the whole table by ascending Character** (GMS2 binary-searches the glyph table at runtime; out-of-order entries drop whole runs of characters,
///      see the comment on FontImport.UpsertFont).
/// Lesson (real machine, 2026-09-27): with the whole 2048x2048 old page pasted at (0,0) and the new glyphs placed on a 2048x4096
/// tall page at y>=2048, Chinese was **drawn but sampled wrong** (glyphs came from elsewhere in the atlas) => keep font pages at most 2048 square.
/// Debug switches: NTL_FONTMERGE_MAXSIDE (default 2048, can be set to 4096), NTL_FONTMERGE_SCALED (default 1),
/// NTL_FONTMERGE_FITBOX (default 1: merged glyphs must not exceed the target font's original glyph box height, see the "height cap" comment in Complete).
/// Line-box switch (1.0.7): config.json's font_linebox_extra (or the NTL_FONTMERGE_LINEBOX_EXTRA environment variable) = extra line-box pixels N,
/// **default 0 = 1.0.6 behavior, pixel-identical**; with N>0 the height cap is raised to "original box height + N" and the line spacing loosens by N pixels (see the ceilH comment in Complete).
/// The trigger is "genuinely missing": a pure-ASCII product needs zero glyphs merged into its target fonts => the output is exactly the same as before.
/// </summary>
public static class FontMerge
{
    /// <summary>Target fonts to top up by default (chapter 1's legend uses fnt_legend, body text/menus use fnt_main).</summary>
    public static readonly string[] DefaultTargets = { "fnt_main", "fnt_mainbig", "fnt_small", "fnt_legend" };
    private const string PackName = "ntl_font_cjk";
    private const long MaxPagePixels = 18L * 1024 * 1024;   // per-page pixel limit (roughly the 4096x4096 level); beyond it the page is skipped with a warning

    /// <summary>Deploy-time entry point: take "the characters this product needs to draw" -> merge them into the game fonts. Returns the number of glyphs merged.</summary>
    public static int Run(UndertaleData data, string gameRoot, string chapter, List<ModEntry> mods)
    {
        try
        {
            if (data.Fonts.Count == 0) return 0;
            var win = Paths.ChapterDataWin(gameRoot, chapter);
            var (needed, source) = ContentCheck.NeedChars(gameRoot, chapter, win);
            var extra = CollectModChars(mods);
            if (extra.Count > 0)
            {
                foreach (var c in extra) needed.Add(c);
                source += L(" + mod 的 files/ 语言文件");
            }
            if (needed.Count == 0) { Paths.Log(L("    字体补全: 没有取到文本，跳过")); return 0; }
            Paths.Log(L("    字体补全: 文本来源 {0}（{1} 个字符）", source, needed.Count));
            int linebox = ResolveLineboxExtra(gameRoot);
            if (linebox > 0) Paths.Log(L("    字体行盒: +{0}px（font_linebox_extra）", linebox));
            return Complete(data, needed, null, linebox);
        }
        catch (Exception ex)
        {
            Paths.Log(L("    [警告] 字体补全失败（不改动字体）: {0}", ex.Message));
            return 0;
        }
    }

    /// <summary>Merge the glyphs that are missing from the target font but present in the built-in pack from needed; returns the total number of glyphs merged.</summary>
    /// <param name="lineboxExtra">Extra line-box pixels (config.json's font_linebox_extra / NTL_FONTMERGE_LINEBOX_EXTRA):
    /// 0 = 1.0.6 behavior; with N&gt;0 the glyph box height cap is raised to "original box height + N" and the line spacing loosens by N pixels. See the ceilH comment below.</param>
    public static int Complete(UndertaleData data, HashSet<char> needed, IEnumerable<string>? targets = null, int lineboxExtra = 0)
    {
        var pack = data.Fonts.FirstOrDefault(f => f.Name?.Content == PackName);
        if (pack == null)
        {
            Paths.Log(L("    字体补全: 内置字体包 {0} 不存在，跳过（可用 --make-cjk-font 生成）", PackName));
            return 0;
        }
        var packGlyph = new Dictionary<int, UndertaleFont.Glyph>();
        foreach (var g in pack.Glyphs) if (!packGlyph.ContainsKey((int)g.Character)) packGlyph[(int)g.Character] = g;
        var packImage = pack.Texture?.TexturePage?.TextureData?.Image;
        if (packImage == null) { Paths.Log(L("    字体补全: 内置字体包没有纹理页，跳过")); return 0; }
        using var srcPage = packImage.GetMagickImage();
        if (srcPage.Width == 0 || srcPage.Height == 0) { Paths.Log(L("    字体补全: 内置字体包纹理页尺寸为 0，跳过")); return 0; }

        int totalAdded = 0;
        foreach (var name in targets ?? DefaultTargets)
        {
            var font = data.Fonts.FirstOrDefault(f => f.Name?.Content == name);
            if (font == null) continue;

            var have = new HashSet<int>();
            foreach (var g in font.Glyphs) have.Add((int)g.Character);
            var miss = new List<UndertaleFont.Glyph>();
            foreach (var c in needed)
                if (!have.Contains(c) && packGlyph.TryGetValue(c, out var pg)) miss.Add(pg);
            if (miss.Count == 0) continue;

            var oldImage = font.Texture?.TexturePage?.TextureData?.Image;
            if (oldImage == null) { Paths.Log(L("    字体补全 {0}: 字体没有纹理页，跳过", name)); continue; }
            var oldTpi = font.Texture;

            double ratio = 1.0;
            if (pack.EmSize > 0 && font.EmSize > 0) ratio = (double)font.EmSize / pack.EmSize;
            if (ratio < 0.5) ratio = 0.5;
            if (ratio > 2.5) ratio = 2.5;

            // ★ Height cap (1.0.6): merged glyphs **must not be taller than the target font's existing glyphs**.
            //   Runtime line spacing/positioning is computed from "the font's maximum glyph height" - our ntl_root_draw.gml uses string_height to derive bar heights,
            //   and the game's own obj_savemenu_Draw_0.gml uses (string_height(...) / 4) to place the cursor; and string_height's height is
            //   **font-level** (even when the string is pure ASCII). A few very tall glyphs in the built-in font pack (U+23F3 ⏳ 22, U+2714/U+2717/U+2718
            //   ✔✗✘ 22, U+AD6D/U+C5B4/U+D55C 국어한 19) push fnt_main's line box from the original 16 up to 22
            //   (fnt_mainbig 32->44, fnt_small 7->11) => on a real machine that means "larger line spacing / body text covering the next column / misplaced cursor".
            //   Here the too-tall glyphs are scaled into boxH by the same ratio (w/Shift/Offset scaled together, keeping the visual proportions).
            //   Han glyphs themselves are only 14 high (< 16) => completely unaffected; Chinese rendering is pixel-identical to 1.0.5.
            //   NTL_FONTMERGE_FITBOX=0 turns this off (back to 1.0.5 behavior).
            int boxH = 0;
            foreach (var g0 in font.Glyphs) if (g0.SourceHeight > boxH) boxH = (int)g0.SourceHeight;
            bool fitBox = EnvUInt("NTL_FONTMERGE_FITBOX", 1) != 0;
            // ★ Line box +N px (1.0.7; default N=0 = pixel-identical to 1.0.6): in both the vanilla and the localization-pack fonts these three main fonts have
            //   LineHeight/Ascender **both 0**, so the runtime line box = the maximum glyph height (fnt_main 16 / mainbig 32 / small 7).
            //   Therefore "loosen the line spacing by N pixels" means raising the height cap from boxH to boxH+N: the tall glyphs that were squeezed into the box
            //   (⏳✔✗ etc.) grow to boxH+N along with it => the box height becomes boxH+N deterministically and the line spacing loosens by N.
            //   Why not write font.LineHeight/Ascender: the lesson at docs/PIPELINE.md:937 is "copy the metrics from the source font;
            //   inventing them yourself shifts glyph vertical positions" - and Ascender cannot be invented alongside it, changing only LineHeight would distort the baseline ratio.
            int lineN = lineboxExtra > 0 ? lineboxExtra : 0;
            int ceilH = boxH > 0 ? boxH + lineN : 0;   // 0 = no height cap
            int clamped = 0;

            using var oldPage = oldImage.GetMagickImage();
            int oldW = (int)oldPage.Width, oldH = (int)oldPage.Height;
            if (oldW <= 0 || oldH <= 0) { Paths.Log(L("    字体补全 {0}: 原纹理页尺寸异常，跳过", name)); continue; }

            // ★ Tight bounding box of the old glyph pixels (absolute page coordinates). Glyph coordinates are relative to the **old TPI sub-rectangle**,
            //   so once the box is cropped and pasted at (0,0) of the new page, the old glyphs stay valid as long as the box origin is subtracted from all of them
            //   - this step also fixes the old bug where "changing the TPI without rebasing => old ASCII glyphs point at the wrong pixels".
            int ox = oldTpi?.SourceX ?? 0, oy = oldTpi?.SourceY ?? 0;
            int bx0 = int.MaxValue, by0 = int.MaxValue, bx1 = -1, by1 = -1;
            foreach (var g0 in font.Glyphs)
            {
                if (g0.SourceWidth == 0 || g0.SourceHeight == 0) continue;
                int ax = ox + g0.SourceX, ay = oy + g0.SourceY;
                if (ax < bx0) bx0 = ax;
                if (ay < by0) by0 = ay;
                if (ax + g0.SourceWidth > bx1) bx1 = ax + g0.SourceWidth;
                if (ay + g0.SourceHeight > by1) by1 = ay + g0.SourceHeight;
            }
            if (bx1 < 0)                                    // no glyph carries pixels: fall back to the old TPI sub-rectangle
            {
                bx0 = ox; by0 = oy;
                bx1 = ox + (oldTpi?.SourceWidth ?? (ushort)oldW);
                by1 = oy + (oldTpi?.SourceHeight ?? (ushort)oldH);
            }
            bx0 = Math.Max(0, bx0); by0 = Math.Max(0, by0);
            bx1 = Math.Min(oldW, bx1); by1 = Math.Min(oldH, by1);
            int cropW = Math.Max(1, bx1 - bx0), cropH = Math.Max(1, by1 - by0);

            var items = new List<(UndertaleFont.Glyph g, int w, int h, double k)>();
            foreach (var g in miss)
            {
                double k = ratio;
                if (fitBox && ceilH > 0 && g.SourceHeight * ratio > ceilH)
                {
                    k = ratio * ceilH / (g.SourceHeight * ratio);   // scale to the box height (+N), keeping the visual proportions
                    clamped++;
                }
                int w = Math.Max(1, (int)Math.Round(g.SourceWidth * k));
                int h = Math.Max(1, (int)Math.Round(g.SourceHeight * k));
                if (ceilH > 0 && h > ceilH) h = ceilH;             // integer-rounding guard: never exceed the box height (+N)
                items.Add((g, w, h, k));
            }
            items.Sort((a, b) => b.h.CompareTo(a.h));       // tallest first, the shelf packs tighter

            // ★ Page geometry (redone 2026-09-27): this game's runtime font pages are exactly 2048x2048 (both the vanilla pages and the localization-pack pages).
            //   The old approach "paste the whole old page at (0,0) + place new glyphs on a 2048x4096 tall page below" sampled **the wrong pixels** on a real machine
            //   (Chinese was drawn, but the glyphs were other things from the atlas) => pages are now limited to maxSide (default 2048) square:
            //   old glyph pixels are cropped to (0,0) and new glyphs are shelf-packed after them; only when they do not fit do we widen first (wide pages verified usable) and then heighten.
            int maxSide = EnvInt("NTL_FONTMERGE_MAXSIDE", 2048);
            if (maxSide < 512) maxSide = 512;
            int pageW = NextPow2(Math.Max(cropW, 1024));
            int pageH = NextPow2(Math.Max(cropH, 1024));
            List<(UndertaleFont.Glyph g, int x, int y, int w, int h, double k)> placed = new();
            int skipped = 0;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                placed.Clear();
                skipped = 0;
                int cx = 0, cy = cropH, rowH = 0;
                foreach (var (g, w, h, k) in items)
                {
                    if (cx + w > pageW) { cx = 0; cy += rowH + 1; rowH = 0; }
                    if (cy + h > pageH) { skipped++; continue; }
                    placed.Add((g, cx, cy, w, h, k));
                    cx += w + 1;
                    if (h > rowH) rowH = h;
                }
                if (skipped == 0) break;
                if (pageW < 4096) { pageW = NextPow2(pageW * 2); continue; }
                if (pageH < 4096) { pageH = NextPow2(pageH * 2); continue; }
                break;
            }
            if (placed.Count == 0) { Paths.Log(L("    字体补全 {0}: 新纹理页装不下（跳过 {1} 字形）", name, skipped)); continue; }
            if ((long)pageW * pageH > MaxPagePixels)
            {
                Paths.Log(L("    字体补全 {0}: 需要的新纹理页过大（{1}x{2}），跳过", name, pageW, pageH));
                continue;
            }

            using var canvas = new MagickImage(MagickColors.Transparent, (uint)pageW, (uint)pageH) { Format = MagickFormat.Png32 };
            using (var oldCrop = oldPage.CloneArea(bx0, by0, (uint)cropW, (uint)cropH))
                canvas.Composite(oldCrop, 0, 0, CompositeOperator.Over);
            foreach (var g in font.Glyphs)                  // rebase all old glyphs to the origin of the new page
            {
                int nx = ox + g.SourceX - bx0; if (nx < 0) nx = 0;
                int ny = oy + g.SourceY - by0; if (ny < 0) ny = 0;
                g.SourceX = (ushort)nx; g.SourceY = (ushort)ny;
            }
            foreach (var (g, x, y, w, h, k) in placed)
            {
                using var crop = srcPage.CloneArea(g.SourceX, g.SourceY, g.SourceWidth, g.SourceHeight);
                if (Math.Abs(k - 1.0) > 0.001)
                {
                    crop.FilterType = FilterType.Point;      // pixel font: point sampling, do not blur
                    crop.Resize(new MagickGeometry((uint)w, (uint)h) { IgnoreAspectRatio = true });
                }
                canvas.Composite(crop, x, y, CompositeOperator.Over);
            }

            byte[] png;
            canvas.Strip();   // tIME / date:create would make the same pixels encode to different bytes
            using (var ms = new MemoryStream()) { canvas.Write(ms, MagickFormat.Png32); png = ms.ToArray(); }

            var tex = new UndertaleEmbeddedTexture
            {
                Name = data.Strings.MakeString(DeterministicName.Of("ntl_fontmerge_",
                    name + "|" + pageW + "x" + pageH + "|" + placed.Count)),
                Scaled = EnvUInt("NTL_FONTMERGE_SCALED", 1),
                GeneratedMips = 0,
                TextureExternal = false,
                TextureWidth = pageW,
                TextureHeight = pageH
            };
            tex.TextureData = new UndertaleEmbeddedTexture.TexData { Image = GMImage.FromPng(png, true) };
            data.EmbeddedTextures.Add(tex);
            var tpi = new UndertaleTexturePageItem
            {
                Name = data.Strings.MakeString(DeterministicName.Of("ntl_fontmergetpi_",
                    name + "|" + pageW + "x" + pageH + "|" + placed.Count)),
                SourceX = 0, SourceY = 0,
                SourceWidth = (ushort)pageW, SourceHeight = (ushort)pageH,
                TargetX = 0, TargetY = 0,
                TargetWidth = (ushort)pageW, TargetHeight = (ushort)pageH,
                BoundingWidth = (ushort)pageW, BoundingHeight = (ushort)pageH,
                TexturePage = tex
            };
            data.TexturePageItems.Add(tpi);
            font.Texture = tpi;

            foreach (var (g, x, y, w, h, k) in placed)
            {
                font.Glyphs.Add(new UndertaleFont.Glyph
                {
                    Character = g.Character,
                    SourceX = (ushort)x,
                    SourceY = (ushort)y,
                    SourceWidth = (ushort)w,
                    SourceHeight = (ushort)h,
                    Shift = (short)Math.Max(0, Math.Round(g.Shift * k)),
                    Offset = (short)Math.Round(g.Offset * k)
                });
            }
            // ★ the glyph table must be sorted by ascending Character (GMS2 binary-searches it at runtime)
            var all = font.Glyphs.ToList();
            all.Sort((a, b) => a.Character.CompareTo(b.Character));
            font.Glyphs.Clear();
            foreach (var g in all) font.Glyphs.Add(g);

            totalAdded += placed.Count;
            Paths.Log(L("    字体补全 {0}: +{1} 字形（{2} -> {3}；旧页 {4}x{5} 裁到 {6}x{7} -> 新页 {8}x{9}，缩放 {10:0.##}x{11}）",
                name, placed.Count, have.Count, have.Count + placed.Count, oldW, oldH, cropW, cropH, pageW, pageH, ratio,
                skipped > 0 ? L("，另有 {0} 个放不下", skipped) : ""));
            if (fitBox && clamped > 0)
                Paths.Log(lineN > 0
                    ? L("      限高 {0}px（原版盒高 {1} + 行盒 {2}px）：{3} 个超高字形已缩进盒内", ceilH, boxH, lineN, clamped)
                    : L("      限高 {0}px：{1} 个超高字形已缩进盒内（原版字形盒高，行距不变）", boxH, clamped));
        }
        if (totalAdded == 0) Paths.Log(L("    字体补全: 无需补（目标字体已覆盖所需字符）"));
        return totalAdded;
    }

    /// <summary>Language files carried by the mod's files/ overrides (file overrides happen after injection, so they are read here as well).</summary>
    public static HashSet<char> CollectModChars(List<ModEntry> mods)
    {
        var chars = new HashSet<char>();
        foreach (var m in mods)
        {
            var files = Path.Combine(m.Dir, "files");
            if (!Directory.Exists(files)) continue;
            foreach (var f in Directory.GetFiles(files, "lang_*.json", SearchOption.AllDirectories))
            {
                try { ContentCheck.AddJsonStrings(chars, f); } catch { }
            }
        }
        return chars;
    }

    /// <summary>Current value of "line box +N px" (default 0): the NTL_FONTMERGE_LINEBOX_EXTRA environment variable wins
    /// (0 is accepted, so it can be switched off temporarily), otherwise the game root's config.json font_linebox_extra is read. Upper limit 64:
    /// anything larger makes the line spacing absurd, and the squeezed glyphs grow with it, tightening the texture page further.</summary>
    public static int ResolveLineboxExtra(string? gameRoot)
    {
        var raw = Environment.GetEnvironmentVariable("NTL_FONTMERGE_LINEBOX_EXTRA");
        if (raw != null && int.TryParse(raw, out var ev) && ev >= 0) return Math.Min(ev, 64);
        if (string.IsNullOrWhiteSpace(gameRoot))
        {
            try { gameRoot = Paths.DetectGameRoot(); } catch { gameRoot = null; }
        }
        int v = 0;
        if (!string.IsNullOrWhiteSpace(gameRoot))
        {
            try { v = ConfigFile.GetInt(gameRoot!, "font_linebox_extra") ?? 0; } catch { v = 0; }
        }
        if (v < 0) v = 0;
        return Math.Min(v, 64);
    }

    /// <summary>Signature entry (see Cache.SignatureRaw): the line-box switch goes into the cache key - after changing N you must redeploy,
    /// otherwise --deploy silently skips it as "content unchanged" and the game keeps the old line spacing (1.0.6 hit the same trap on fast/fonts).</summary>
    public static string LineboxSig(string? gameRoot) => ResolveLineboxExtra(gameRoot).ToString();

    /// <summary>Environment-variable integer (for debugging/experiments; falls back to the default when no positive integer is given).</summary>
    private static int EnvInt(string name, int def)
    {
        var v = Environment.GetEnvironmentVariable(name);
        return int.TryParse(v, out var n) && n > 0 ? n : def;
    }

    /// <summary>Environment-variable unsigned integer (for debugging/experiments; falls back to the default when not given).</summary>
    private static uint EnvUInt(string name, uint def)
    {
        var v = Environment.GetEnvironmentVariable(name);
        return uint.TryParse(v, out var n) ? n : def;
    }

    private static int NextPow2(int v)
    {
        int p = 1;
        while (p < v && p < (1 << 15)) p <<= 1;
        return p;
    }
}
