using System.Text.Json;
using ImageMagick;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

public sealed class SpriteFrameDef
{
    public string File { get; set; } = "";
    public int TargetX { get; set; }
    public int TargetY { get; set; }
}

public sealed class SpriteDef
{
    public string Name { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public int OriginX { get; set; }
    public int OriginY { get; set; }
    public int MarginLeft { get; set; }
    public int MarginRight { get; set; }
    public int MarginTop { get; set; }
    public int MarginBottom { get; set; }
    public int BBoxMode { get; set; }
    public List<SpriteFrameDef> Frames { get; set; } = new();
}

/// <summary>Sprite asset pack import (sprites/*.json + PNG).
/// Rule: for an existing sprite only the frame textures are replaced, CollisionMasks/SepMasks are left alone (so collision keeps working);
/// a new sprite gets a complete asset (including an all-solid bounding-box mask).</summary>
public static class SpriteImport
{
    private const int PageSize = 2048;

    public static int Import(UndertaleData data, string spritesDir)
    {
        var jsonFiles = Directory.GetFiles(spritesDir, "*.json", SearchOption.TopDirectoryOnly);
        // Directory.GetFiles order is a filesystem detail (NTFS usually returns name order; other filesystems and
        // network shares do not promise it) and that order decides the packed layout and therefore the product bytes.
        // Sort explicitly so one pack produces the same page layout on every machine (task 41).
        Array.Sort(jsonFiles, StringComparer.Ordinal);
        if (jsonFiles.Length == 0) { Paths.Log(L("    [跳过] 无 json 定义")); return 0; }

        var defs = new List<(SpriteDef def, string dir)>();
        foreach (var jf in jsonFiles)
        {
            try
            {
                var d = JsonSerializer.Deserialize<SpriteDef>(File.ReadAllText(jf), Paths.Json);
                if (d != null && !string.IsNullOrEmpty(d.Name) && d.Frames.Count > 0) defs.Add((d, Path.GetDirectoryName(jf)!));
            }
            catch (Exception ex) { Paths.Log(L("    [警告] 解析失败 {0}: {1}", Path.GetFileName(jf), ex.Message)); }
        }
        if (defs.Count == 0) { Paths.Log(L("    [跳过] 无有效定义")); return 0; }

        // 1) Collect every frame image and pack them all into one new texture page
        var placed = new List<(SpriteDef def, SpriteFrameDef frame, int pageIndex, int srcX, int srcY, MagickImage img, string file)>();
        int pageIndex = 0, curX = 0, curY = 0, rowH = 0;
        var pages = new List<MagickImage> { new MagickImage(MagickColors.Transparent, PageSize, PageSize) };
        pages[0].Format = MagickFormat.Png32;

        int newCount = 0, replacedCount = 0, skipped = 0;
        foreach (var (def, dir) in defs)
        {
            foreach (var fr in def.Frames)
            {
                var path = Path.Combine(dir, fr.File);
                if (!File.Exists(path)) { Paths.Log(L("    [警告] 帧缺失: {0}", fr.File)); skipped++; continue; }
                MagickImage img;
                try { img = new MagickImage(path); } catch (Exception ex) { Paths.Log(L("    [警告] 读图失败 {0}: {1}", fr.File, ex.Message)); skipped++; continue; }

                int w = (int)img.Width, h = (int)img.Height;
                if (curX + w > PageSize) { curX = 0; curY += rowH + 1; rowH = 0; }
                if (curY + h > PageSize)
                {
                    pages.Add(new MagickImage(MagickColors.Transparent, PageSize, PageSize) { Format = MagickFormat.Png32 });
                    pageIndex++; curX = 0; curY = 0; rowH = 0;
                }
                // Use Copy(src) instead of Over: Over normalizes the hidden RGB at alpha=0 and rounds alpha,
                // which makes a pixel-by-pixel comparison differ after an "export→import" round trip (measured: 572 sprites differ, all in invisible pixels).
                // Frames do not overlap (each keeps a 1px gap), so Copy semantics are entirely safe and byte-exact.
                pages[pageIndex].Composite(img, curX, curY, CompositeOperator.Copy);
                placed.Add((def, fr, pageIndex, curX, curY, img, fr.File));
                curX += w + 1;
                if (h > rowH) rowH = h;
            }
        }

        // 2) Write the texture pages (EmbeddedTexture)
        var pageItems = new List<UndertaleEmbeddedTexture>();
        for (int pageIdx = 0; pageIdx < pages.Count; pageIdx++)
        {
            var pg = pages[pageIdx];
            pg.Strip();   // tIME / date:create would make the same pixels encode to different bytes
            var png = pg.ToByteArray(MagickFormat.Png32);
            var tex = new UndertaleEmbeddedTexture
            {
                // No Name: a GMS texture page has no name field, so UndertaleModLib drops it on write and the reader
                // re-creates "Texture N". Naming the page only appended an unreferenced string to the string table
                // (measured task 41: a write/read round trip lost the name). What identifies a page is its layout.
                Scaled = 1,
                GeneratedMips = 0,
                TextureExternal = false,
                TextureWidth = PageSize,
                TextureHeight = PageSize
            };
            tex.TextureData = new UndertaleEmbeddedTexture.TexData
            {
                Image = GMImage.FromPng(png, true)
            };
            data.EmbeddedTextures.Add(tex);
            pageItems.Add(tex);
        }

        // 3) Create a TexturePageItem per frame and write it into the sprite
        foreach (var (def, fr, pi, sx, sy, img, file) in placed)
        {
            int w = (int)img.Width, h = (int)img.Height;
            var tpi = new UndertaleTexturePageItem
            {
                // Same as the page above: texture page items carry no persisted name either (the reader shows "PageItem N").
                SourceX = (ushort)sx,
                SourceY = (ushort)sy,
                SourceWidth = (ushort)w,
                SourceHeight = (ushort)h,
                TargetX = (ushort)Math.Max(0, fr.TargetX),
                TargetY = (ushort)Math.Max(0, fr.TargetY),
                TargetWidth = (ushort)w,
                TargetHeight = (ushort)h,
                BoundingWidth = (ushort)w,
                BoundingHeight = (ushort)h,
                TexturePage = pageItems[pi]
            };
            data.TexturePageItems.Add(tpi);

            var spr = data.Sprites.FirstOrDefault(s => s.Name?.Content == def.Name);
            int frameIdx = def.Frames.IndexOf(fr);

            if (spr == null)
            {
                // Frame 0: create the complete sprite asset (later frames go through the shared "append" branch below)
                spr = new UndertaleSprite
                {
                    Name = data.Strings.MakeString(def.Name),
                    Width = (uint)Math.Max(1, def.Width),
                    Height = (uint)Math.Max(1, def.Height),
                    MarginLeft = (int)def.MarginLeft,
                    MarginRight = (int)def.MarginRight,
                    MarginTop = (int)def.MarginTop,
                    MarginBottom = (int)def.MarginBottom,
                    OriginX = def.OriginX,
                    OriginY = def.OriginY,
                    BBoxMode = (uint)def.BBoxMode,
                    SepMasks = UndertaleSprite.SepMaskType.AxisAlignedRect,
                    Transparent = true,
                    Smooth = false,
                    Preload = false
                };
                data.Sprites.Add(spr);
                newCount++;
            }

            // Frame placement: existing frame → replace; exactly the next frame → append; out of range → skip
            // ⚠ This used to be "a new sprite only got frame 0, frames 1..N fell into skipped and were silently dropped" —
            //    measured: of 1851 new sprites, 999 multi-frame sprites were left with only frame 0 (see the round-trip verification in docs/PIPELINE.md).
            if (frameIdx < spr.Textures.Count)
            {
                spr.Textures[frameIdx].Texture = tpi;
                replacedCount++;
            }
            else if (frameIdx == spr.Textures.Count)
            {
                spr.Textures.Add(new UndertaleSprite.TextureEntry { Texture = tpi });
                replacedCount++;
            }
            else skipped++;
        }

        Paths.Log(L("    精灵: {0} 新增 / {1} 帧替换 / {2} 跳过（纹理页 {3} 张）", newCount, replacedCount, skipped, pages.Count));
        foreach (var pg in pages) pg.Dispose();
        foreach (var (_, _, _, _, _, img, _) in placed) img.Dispose();
        return newCount + replacedCount;
    }
}
