using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ImageMagick;
using UndertaleModLib;
using UndertaleModLib.Models;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Resource pack exporter - the inverse of SpriteImport / SoundImport / FontImport.
/// Exports sprites/sounds/fonts from data.win into the mods/&lt;mod&gt;/&lt;author&gt;/&lt;chapter&gt;/{sprites,sounds,fonts}/ structure.
///
/// The JSON schema **shares the same DTO types** with the three importers (SpriteDef / SpriteFrameDef / SoundDef /
/// FontDef / GlyphDef), so field names and types match the importers by construction (aligned at compile time, no drift).
/// Writing uses a copy of Paths.Json (the same options as the reading side, plus WriteIndented).
///
/// Diff-export (baselineWin != null) criteria (export too much rather than too little):
///   sprites: no same-name entry in the baseline -> export; width/height/origin/margin/bbox mode/frame count differ -> export;
///         frame target position and size (Source/Target/Bounding) differ -> export; if all of the above match, compare frame pixels
///         (FNV-1a 64 hash of the RGBA region cropped by the texture page SourceX/Y/W/H), different pixels -> export;
///         pixels unavailable on both sides (texture page decode failure / crop out of bounds) -> treated as "changed" -> export;
///         both sides structurally pixel-less (frame has no TexturePageItem / source size 0) -> treated as unchanged (avoids exporting nine-slice sprites as 1x1 placeholders);
///         the base already has a same-name resource but the source-side frame is structurally texture-less -> skip and record loudly (the schema cannot express it, forcing an export would break the base).
///   sounds: no same-name entry in the baseline -> export; the embedded audio bytes' (length, FNV-1a 64) or Volume/Pitch/Preload/Type differ -> export.
///   fonts: no same-name entry in the baseline -> export; EmSize/LineHeight/Ascender/ScaleX/ScaleY/glyph count differ -> export;
///         glyph (char, rectangle relative to the texture page, shift, offset) or glyph pixel hash differs -> export.
///
/// Not exported (inexpressible, all recorded loudly): external texture pages (TextureExternal), sounds without embedded data,
/// non-ordinary sprite types (Spine/SWF/Vector), 0-frame sprites, 0-glyph fonts, resources that only the baseline has (the importer does not support deletion).</summary>
public static class PackExport
{
    /// <summary>Options for writing JSON: based on Paths.Json (the same set as the importer), plus indentation.</summary>
    private static readonly JsonSerializerOptions JsonOut = new(Paths.Json) { WriteIndented = true };

    /// <summary>Number of texture-page decode cache entries (a single 2048x2048 RGBA page is ~16MB; caps peak memory).</summary>
    private const int PageCacheLimit = 4;

    /// <summary>How many detail lines to print at most per problem class (the rest are folded into a one-line count: no spam, but not silent).</summary>
    private const int WarnDetailLimit = 20;

    /// <summary>Export a resource pack from sourceWin into outDir (sprites/ sounds/ fonts/).
    /// When baselineWin is not null, export only the resources that are "new or changed relative to the baseline" (diff export);
    /// when it is null, export everything. Returns the total number of exported resources (sprites+sounds+fonts);
    /// hard failures (bad arguments/missing files, data.win read failure, exception) return -1; per-resource problems are only logged and do not change the return value.</summary>
    public static int Export(string sourceWin, string? baselineWin, string outDir,
                             bool sprites = true, bool sounds = true, bool fonts = true)
    {
        try
        {
            return ExportCore(sourceWin, baselineWin, outDir, sprites, sounds, fonts);
        }
        catch (Exception ex)
        {
            Paths.Log(L("  [错误] 资源包导出失败: {0}: {1}", ex.GetType().Name, ex.Message));
            return -1;
        }
    }

    private static int ExportCore(string sourceWin, string? baselineWin, string outDir,
                                  bool doSprites, bool doSounds, bool doFonts)
    {
        if (string.IsNullOrWhiteSpace(sourceWin) || !File.Exists(sourceWin))
        {
            Paths.Log(L("  [错误] 源 data.win 不存在: {0}", sourceWin));
            return -1;
        }
        if (string.IsNullOrWhiteSpace(outDir))
        {
            Paths.Log(L("  [错误] 输出目录为空"));
            return -1;
        }
        if (baselineWin != null && !File.Exists(baselineWin))
        {
            Paths.Log(L("  [错误] 基线 data.win 不存在: {0}", baselineWin));
            return -1;
        }
        if (baselineWin != null &&
            string.Equals(Path.GetFullPath(baselineWin), Path.GetFullPath(sourceWin), StringComparison.OrdinalIgnoreCase))
        {
            Paths.Log(L("  [警告] 基线与源是同一个文件 -> 按全量导出"));
            baselineWin = null;
        }

        var sw = Stopwatch.StartNew();
        Paths.Log(baselineWin == null
            ? L("  资源包导出(全量): {0} -> {1}", Path.GetFileName(sourceWin), outDir)
            : L("  资源包导出(差异): {0} - {1} -> {2}", Path.GetFileName(sourceWin), Path.GetFileName(baselineWin), outDir));

        // ---------- 1) baseline fingerprints (computed and released first, so two data.win never sit in memory at once) ----------
        Dictionary<string, SpriteSig>? sprBase = null;
        Dictionary<string, FontSig>? fontBase = null;
        Dictionary<string, SoundSig>? sndBase = null;
        if (baselineWin != null)
        {
            var bdata = LoadData(baselineWin);
            Paths.Log(L("  基线载入: 精灵={0} 声音={1} 字体={2}", bdata.Sprites.Count, bdata.Sounds.Count, bdata.Fonts.Count)
                + L(" 纹理页={0} ({1} ms)", bdata.EmbeddedTextures.Count, sw.ElapsedMilliseconds));
            using (var bcache = new PageCache(L("基线")))
            {
                if (doSprites) sprBase = BuildSpriteIndex(bdata, bcache);
                if (doFonts) fontBase = BuildFontIndex(bdata, bcache);
            }
            if (doSounds) sndBase = BuildSoundIndex(bdata);
            bdata.Dispose();
            Paths.Log(L("  基线指纹: 精灵={0} 字体={1} 声音={2}", sprBase?.Count ?? 0, fontBase?.Count ?? 0, sndBase?.Count ?? 0)
                + $" ({sw.ElapsedMilliseconds} ms)");
        }

        // ---------- 2) load the source and export ----------
        var data = LoadData(sourceWin);
        Paths.Log(L("  源载入: 精灵={0} 声音={1} 字体={2}", data.Sprites.Count, data.Sounds.Count, data.Fonts.Count)
            + L(" 纹理页={0} ({1} ms)", data.EmbeddedTextures.Count, sw.ElapsedMilliseconds));

        int total = 0;
        using (var cache = new PageCache(L("源")))
        {
            if (doSprites) total += ExportSprites(data, sprBase, Path.Combine(outDir, "sprites"), cache);
            if (doSounds) total += ExportSounds(data, sndBase, Path.Combine(outDir, "sounds"));
            if (doFonts) total += ExportFonts(data, fontBase, Path.Combine(outDir, "fonts"), cache);
        }
        data.Dispose();

        Paths.Log(L("  导出完成: 合计 {0} 个资源 ({1} ms) -> {2}", total, sw.ElapsedMilliseconds, outDir));
        return total;
    }

    private static UndertaleData LoadData(string path)
    {
        using var fs = File.OpenRead(path);
        return UndertaleIO.Read(fs,
            (w, important) => Paths.Log(L("    [{0}] 读取 {1}: {2}", (important ? L("警告") : L("提示")), Path.GetFileName(path), w)),
            m => { });
    }

    // ==================================================================
    //  sprites
    // ==================================================================

    private static int ExportSprites(UndertaleData data, Dictionary<string, SpriteSig>? baseline,
                                     string dir, PageCache cache)
    {
        Directory.CreateDirectory(dir);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int exported = 0, unchanged = 0, empty = 0, special = 0, badFrames = 0, noTex = 0, warn = 0;
        long scaledFrames = 0, bboxFrames = 0;
        // diff mode: build the source fingerprints in one pass first (hashing is grouped by texture page internally, avoiding repeated page decodes per sprite)
        var sigs = baseline != null ? BuildSpriteIndex(data, cache) : null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        var pendingFrames = new List<(IMagickImage<byte> img, string path, string label)>();
        foreach (var spr in data.Sprites)
        {
            var name = spr.Name?.Content;
            if (string.IsNullOrEmpty(name)) { if (warn++ < WarnDetailLimit) Paths.Log(L("    [警告] 跳过无名精灵")); continue; }
            if (spr.SSpriteType != UndertaleSprite.SpriteType.Normal)
            {
                special++;
                if (warn++ < WarnDetailLimit) Paths.Log(L("    [警告] 精灵 {0} 类型 {1}（Spine/SWF/Vector），资源包 schema 不表达 -> 跳过", name, spr.SSpriteType));
                continue;
            }
            if (spr.Textures.Count == 0) { empty++; continue; }

            SpriteSig? srcSig = null;
            if (baseline != null)
            {
                sigs!.TryGetValue(name, out srcSig);
                if (seen.Add(name) && srcSig != null && baseline.TryGetValue(name, out var b) && SameSig(srcSig, b))
                { unchanged++; continue; }
                // frame structurally texture-less (nine-slice etc.) and the base already has a same-name sprite: the schema cannot express it and forcing an export would replace the base's whole frame with 1x1 -> skip and record loudly
                if (srcSig != null && baseline.ContainsKey(name) && srcSig.Frames.Exists(f => f.NoTpi))
                {
                    noTex++;
                    if (warn++ < WarnDetailLimit) Paths.Log(L("    [警告] 精灵 {0} 有帧没有纹理页条目（结构无法表达）-> 跳过，保留基底原样", name));
                    continue;
                }
            }

            var safe = SafeName(name, used);
            var def = new SpriteDef
            {
                Name = name,
                Width = Clamp(spr.Width),
                Height = Clamp(spr.Height),
                OriginX = spr.OriginX,
                OriginY = spr.OriginY,
                MarginLeft = spr.MarginLeft,
                MarginRight = spr.MarginRight,
                MarginTop = spr.MarginTop,
                MarginBottom = spr.MarginBottom,
                BBoxMode = Clamp(spr.BBoxMode)
            };

            for (int i = 0; i < spr.Textures.Count; i++)
            {
                var tpi = spr.Textures[i].Texture;
                var file = safe + "_f" + i + ".png";
                var full = Path.Combine(dir, file);
                int tx = 0, ty = 0;
                if (tpi == null)
                {
                    badFrames++;
                    if (warn++ < WarnDetailLimit) Paths.Log(L("    [警告] {0} 帧 {1}: 无 TexturePageItem -> 写 1x1 占位图", name, i));
                    WritePlaceholder(full);
                }
                else
                {
                    tx = tpi.TargetX;
                    ty = tpi.TargetY;
                    if (tpi.TargetWidth != tpi.SourceWidth || tpi.TargetHeight != tpi.SourceHeight) scaledFrames++;
                    if (tpi.BoundingWidth != tpi.SourceWidth || tpi.BoundingHeight != tpi.SourceHeight) bboxFrames++;
                    var crop = cache.TryCrop(tpi.TexturePage, tpi.SourceX, tpi.SourceY, tpi.SourceWidth, tpi.SourceHeight, L("{0} 帧 {1}", name, i));
                    if (crop == null) { badFrames++; WritePlaceholder(full); }
                    else pendingFrames.Add((crop, full, L("{0} 帧 {1}", name, i)));
                }
                def.Frames.Add(new SpriteFrameDef { File = file, TargetX = tx, TargetY = ty });
            }

            File.WriteAllText(Path.Combine(dir, safe + ".json"), JsonSerializer.Serialize(def, JsonOut));
            exported++;
        }

        foreach (var e in WritePngsParallel(pendingFrames))
        {
            badFrames++;
            if (warn++ < WarnDetailLimit) Paths.Log(L("    [警告] 写 PNG 失败 {0}", e));
        }

        Paths.Log(L("    精灵: 导出 {0} / 未变 {1} / 0帧 {2} / 非普通类型 {3} / 坏帧 {4} / 无纹理跳过 {5}", exported, unchanged, empty, special, badFrames, noTex));
        if (scaledFrames > 0) Paths.Log(L("    [警告] {0} 帧 TargetWidth/Height != SourceWidth/Height（缩放帧），导入器 schema 不表达该缩放，往返会丢失", scaledFrames));
        if (bboxFrames > 0) Paths.Log(L("    [警告] {0} 帧 BoundingWidth/Height != 源尺寸（包围盒与帧不同），导入器 schema 不表达，往返会丢失", bboxFrames));
        if (warn > WarnDetailLimit) Paths.Log(L("    [警告] 另有 {0} 条精灵警告已折叠", warn - WarnDetailLimit));
        return exported;
    }

    /// <summary>Sprite fingerprint (the pixel part only records rectangles to hash, hashed later per texture page).</summary>
    private static SpriteSig BuildSpriteSig(UndertaleSprite spr, List<RectNeed>? needs)
    {
        var sig = new SpriteSig
        {
            W = spr.Width, H = spr.Height, Ox = spr.OriginX, Oy = spr.OriginY,
            Ml = spr.MarginLeft, Mr = spr.MarginRight, Mt = spr.MarginTop, Mb = spr.MarginBottom,
            BBox = spr.BBoxMode
        };
        foreach (var te in spr.Textures)
        {
            var fs = new FrameSig();
            var tpi = te.Texture;
            if (tpi == null) fs.NoTpi = true;
            else
            {
                fs.Sw = tpi.SourceWidth; fs.Sh = tpi.SourceHeight;
                fs.Tx = tpi.TargetX; fs.Ty = tpi.TargetY; fs.Tw = tpi.TargetWidth; fs.Th = tpi.TargetHeight;
                fs.Bw = tpi.BoundingWidth; fs.Bh = tpi.BoundingHeight;
                fs.Zero = tpi.SourceWidth <= 0 || tpi.SourceHeight <= 0;
                if (needs != null && !fs.Zero && tpi.TexturePage != null)
                    needs.Add(new RectNeed(tpi.TexturePage, tpi.SourceX, tpi.SourceY, tpi.SourceWidth, tpi.SourceHeight, fs));
            }
            sig.Frames.Add(fs);
        }
        return sig;
    }

    private static Dictionary<string, SpriteSig> BuildSpriteIndex(UndertaleData data, PageCache cache)
    {
        var map = new Dictionary<string, SpriteSig>(StringComparer.Ordinal);
        var needs = new List<RectNeed>();
        int dup = 0;
        foreach (var spr in data.Sprites)
        {
            var name = spr.Name?.Content;
            if (string.IsNullOrEmpty(name) || spr.SSpriteType != UndertaleSprite.SpriteType.Normal) continue;
            if (!map.TryAdd(name, BuildSpriteSig(spr, needs))) dup++;
        }
        HashRects(needs, cache);
        if (dup > 0) Paths.Log(L("    [警告] 有 {0} 个同名精灵，取首个", dup));
        return map;
    }

    private static bool SameSig(SpriteSig a, SpriteSig b)
    {
        if (a.W != b.W || a.H != b.H || a.Ox != b.Ox || a.Oy != b.Oy ||
            a.Ml != b.Ml || a.Mr != b.Mr || a.Mt != b.Mt || a.Mb != b.Mb || a.BBox != b.BBox) return false;
        if (a.Frames.Count != b.Frames.Count) return false;
        for (int i = 0; i < a.Frames.Count; i++)
        {
            var x = a.Frames[i];
            var y = b.Frames[i];
            if (x.Sw != y.Sw || x.Sh != y.Sh || x.Tx != y.Tx || x.Ty != y.Ty ||
                x.Tw != y.Tw || x.Th != y.Th || x.Bw != y.Bw || x.Bh != y.Bh) return false;
            // structurally pixel-less (both sides lack a texture entry / size is 0): identical structure counts as unchanged,
            // otherwise nine-slice sprites would be exported wholesale as 1x1 placeholders and end up breaking the base resources.
            if (x.NoTpi || y.NoTpi) { if (x.NoTpi != y.NoTpi) return false; continue; }
            if (x.Zero || y.Zero) { if (x.Zero != y.Zero) return false; continue; }
            if (!x.HasPix || !y.HasPix) return false;   // pixels not comparable (texture page decode failure/out of bounds) -> treat as changed (export too much rather than too little)
            if (x.Pix != y.Pix) return false;
        }
        return true;
    }

    // ==================================================================
    //  sounds
    // ==================================================================

    private static int ExportSounds(UndertaleData data, Dictionary<string, SoundSig>? baseline, string dir)
    {
        Directory.CreateDirectory(dir);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int exported = 0, unchanged = 0, noData = 0, warn = 0;

        foreach (var snd in data.Sounds)
        {
            var name = snd.Name?.Content;
            if (string.IsNullOrEmpty(name)) { if (warn++ < WarnDetailLimit) Paths.Log(L("    [警告] 跳过无名声音")); continue; }
            var bytes = snd.AudioFile?.Data;
            if (bytes == null || bytes.Length == 0)
            {
                noData++;
                if (warn++ < WarnDetailLimit)
                    Paths.Log(L("    [警告] 声音 {0} 无内嵌数据（外部/audiogroup，File={1}）-> 跳过", name, snd.File?.Content));
                continue;
            }

            var type = snd.Type?.Content ?? "";
            var sig = new SoundSig
            {
                Len = bytes.Length, Hash = Hash64(bytes, 0, bytes.Length),
                Volume = snd.Volume, Pitch = snd.Pitch, Preload = snd.Preload, Type = type
            };
            if (baseline != null && baseline.TryGetValue(name, out var b) && b.Equals(sig)) { unchanged++; continue; }

            var (ext, stype) = AudioFormat(bytes, type, name, ref warn);
            var safe = SafeName(name, used);
            var file = safe + ext;
            File.WriteAllBytes(Path.Combine(dir, file), bytes);

            var def = new SoundDef
            {
                Name = name,
                File = file,
                Volume = snd.Volume,
                Pitch = snd.Pitch,
                Type = stype,
                Preload = snd.Preload
            };
            File.WriteAllText(Path.Combine(dir, safe + ".json"), JsonSerializer.Serialize(def, JsonOut));
            exported++;
        }

        Paths.Log(L("    声音: 导出 {0} / 未变 {1} / 无数据 {2}", exported, unchanged, noData));
        if (warn > WarnDetailLimit) Paths.Log(L("    [警告] 另有 {0} 条声音警告已折叠", warn - WarnDetailLimit));
        return exported;
    }

    private static Dictionary<string, SoundSig> BuildSoundIndex(UndertaleData data)
    {
        var map = new Dictionary<string, SoundSig>(StringComparer.Ordinal);
        int dup = 0, noData = 0;
        foreach (var snd in data.Sounds)
        {
            var name = snd.Name?.Content;
            if (string.IsNullOrEmpty(name)) continue;
            var bytes = snd.AudioFile?.Data;
            if (bytes == null || bytes.Length == 0) { noData++; continue; }
            var sig = new SoundSig
            {
                Len = bytes.Length, Hash = Hash64(bytes, 0, bytes.Length),
                Volume = snd.Volume, Pitch = snd.Pitch, Preload = snd.Preload, Type = snd.Type?.Content ?? ""
            };
            if (!map.TryAdd(name, sig)) dup++;
        }
        if (dup > 0) Paths.Log(L("    [警告] 基线有 {0} 个同名声音，取首个", dup));
        if (noData > 0) Paths.Log(L("    [提示] 基线有 {0} 个声音无内嵌数据（不参与差分）", noData));
        return map;
    }

    /// <summary>Determine the container format from the data magic, returning (extension, type written into JSON). Warns loudly when unrecognized.</summary>
    private static (string ext, string type) AudioFormat(byte[] bytes, string origType, string name, ref int warn)
    {
        string magic = bytes.Length >= 4 ? Encoding.ASCII.GetString(bytes, 0, 4) : "";
        switch (magic)
        {
            case "RIFF": return (".wav", "wav");
            case "OggS": return (".ogg", "ogg");
            case "fLaC": return (".flac", "flac");
            default:
                if (warn++ < WarnDetailLimit)
                    Paths.Log(L("    [警告] 声音 {0} 音频魔数未知 '{1}'（原 Type='{2}'）-> 写 .bin，type 用原值", name, magic, origType));
                return (".bin", string.IsNullOrEmpty(origType) ? "ogg" : origType);
        }
    }

    // ==================================================================
    //  fonts
    // ==================================================================

    private static int ExportFonts(UndertaleData data, Dictionary<string, FontSig>? baseline,
                                   string dir, PageCache cache)
    {
        Directory.CreateDirectory(dir);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int exported = 0, unchanged = 0, noGlyph = 0, badGlyph = 0, warn = 0;
        var sigs = baseline != null ? BuildFontIndex(data, cache) : null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var font in data.Fonts)
        {
            var name = font.Name?.Content;
            if (string.IsNullOrEmpty(name)) { if (warn++ < WarnDetailLimit) Paths.Log(L("    [警告] 跳过无名字体")); continue; }
            if (font.Glyphs.Count == 0) { noGlyph++; continue; }
            var tpi = font.Texture;
            if (tpi == null)
            {
                noGlyph++;
                if (warn++ < WarnDetailLimit) Paths.Log(L("    [警告] 字体 {0} 无纹理页 -> 跳过", name));
                continue;
            }

            FontSig? srcSig = null;
            if (baseline != null)
            {
                sigs!.TryGetValue(name, out srcSig);
                if (seen.Add(name) && srcSig != null && baseline.TryGetValue(name, out var b) && SameSig(srcSig, b))
                { unchanged++; continue; }
                if (srcSig != null && baseline.ContainsKey(name) && srcSig.Glyphs.Exists(g => g.NoTpi))
                {
                    noGlyph++;
                    if (warn++ < WarnDetailLimit) Paths.Log(L("    [警告] 字体 {0} 没有纹理页条目（结构无法表达）-> 跳过，保留基底原样", name));
                    continue;
                }
            }

            var safe = SafeName(name, used);
            var glyphDir = Path.Combine(dir, safe);
            Directory.CreateDirectory(glyphDir);
            var def = new FontDef
            {
                Name = name,
                EmSize = font.EmSize,
                LineHeight = Clamp(font.LineHeight),
                Ascender = Clamp(font.Ascender),
                ScaleX = font.ScaleX,
                ScaleY = font.ScaleY
            };

            var usedGlyph = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pendingGlyphs = new List<(IMagickImage<byte> img, string path, string label)>();
            foreach (var g in font.Glyphs)
            {
                var gname = SafeName("g" + g.Character, usedGlyph) + ".png";
                var rel = safe + "/" + gname;                       // always use forward slashes inside JSON
                var full = Path.Combine(glyphDir, gname);
                int px = tpi.SourceX + g.SourceX;
                int py = tpi.SourceY + g.SourceY;
                var crop = cache.TryCrop(tpi.TexturePage, px, py, g.SourceWidth, g.SourceHeight,
                                         L("{0} 字形 {1}", name, g.Character));
                if (crop == null) { badGlyph++; WritePlaceholder(full); }
                else pendingGlyphs.Add((crop, full, L("{0} 字形 {1}", name, g.Character)));
                def.Glyphs.Add(new GlyphDef { Char = g.Character, File = rel, Shift = g.Shift, Offset = g.Offset });
            }

            foreach (var e in WritePngsParallel(pendingGlyphs))
            {
                badGlyph++;
                if (warn++ < WarnDetailLimit) Paths.Log(L("    [警告] 字体 {0} 写 PNG 失败 {1}", name, e));
            }

            File.WriteAllText(Path.Combine(dir, safe + ".json"), JsonSerializer.Serialize(def, JsonOut));
            exported++;
        }

        Paths.Log(L("    字体: 导出 {0} / 未变 {1} / 无字形或纹理 {2} / 坏字形 {3}", exported, unchanged, noGlyph, badGlyph));
        if (warn > WarnDetailLimit) Paths.Log(L("    [警告] 另有 {0} 条字体警告已折叠", warn - WarnDetailLimit));
        return exported;
    }

    private static FontSig BuildFontSig(UndertaleFont font, List<RectNeed>? needs)
    {
        var sig = new FontSig
        {
            EmSize = font.EmSize, LineHeight = font.LineHeight, Ascender = font.Ascender,
            ScaleX = font.ScaleX, ScaleY = font.ScaleY
        };
        var tpi = font.Texture;
        foreach (var g in font.Glyphs)
        {
            var gs = new GlyphSig
            {
                Char = g.Character, X = g.SourceX, Y = g.SourceY,
                W = g.SourceWidth, H = g.SourceHeight, Shift = g.Shift, Offset = g.Offset
            };
            if (tpi == null) gs.NoTpi = true;
            else
            {
                gs.Zero = g.SourceWidth <= 0 || g.SourceHeight <= 0;
                // glyph coordinates are relative to the font's own texture page item (verified: e.g. fnt_small TPI=(1546,1422,128x64), the glyphs live only inside it)
                if (needs != null && !gs.Zero && tpi.TexturePage != null)
                    needs.Add(new RectNeed(tpi.TexturePage, tpi.SourceX + g.SourceX, tpi.SourceY + g.SourceY,
                                           g.SourceWidth, g.SourceHeight, gs));
            }
            sig.Glyphs.Add(gs);
        }
        return sig;
    }

    private static Dictionary<string, FontSig> BuildFontIndex(UndertaleData data, PageCache cache)
    {
        var map = new Dictionary<string, FontSig>(StringComparer.Ordinal);
        var needs = new List<RectNeed>();
        int dup = 0;
        foreach (var font in data.Fonts)
        {
            var name = font.Name?.Content;
            if (string.IsNullOrEmpty(name) || font.Glyphs.Count == 0) continue;
            if (!map.TryAdd(name, BuildFontSig(font, needs))) dup++;
        }
        HashRects(needs, cache);
        if (dup > 0) Paths.Log(L("    [警告] 有 {0} 个同名字体，取首个", dup));
        return map;
    }

    // ==================================================================
    //  pixel hashing grouped by texture page (each page is decoded only once)
    // ==================================================================

    /// <summary>Rectangle to hash: points at a target slot in the fingerprint; written back directly once hashed.</summary>
    private abstract class PixelSlot
    {
        public abstract void Set(ulong hash);
    }

    private sealed class FrameSlot : PixelSlot
    {
        private readonly FrameSig _s;
        public FrameSlot(FrameSig s) { _s = s; }
        public override void Set(ulong hash) { _s.Pix = hash; _s.HasPix = true; }
    }

    private sealed class GlyphSlot : PixelSlot
    {
        private readonly GlyphSig _s;
        public GlyphSlot(GlyphSig s) { _s = s; }
        public override void Set(ulong hash) { _s.Pix = hash; _s.HasPix = true; }
    }

    private sealed class RectNeed
    {
        public readonly UndertaleEmbeddedTexture Page;
        public readonly int X, Y, W, H;
        public readonly PixelSlot Slot;
        public RectNeed(UndertaleEmbeddedTexture page, int x, int y, int w, int h, FrameSig s)
        { Page = page; X = x; Y = y; W = w; H = h; Slot = new FrameSlot(s); }
        public RectNeed(UndertaleEmbeddedTexture page, int x, int y, int w, int h, GlyphSig s)
        { Page = page; X = x; Y = y; W = w; H = h; Slot = new GlyphSlot(s); }
    }

    /// <summary>Region hashing grouped by texture page: each page is decoded/pixel-fetched once, far faster than random access per resource.</summary>
    private static void HashRects(List<RectNeed> needs, PageCache cache)
    {
        if (needs.Count == 0) return;
        foreach (var group in needs.GroupBy(n => n.Page))
        {
            var px = cache.AcquireRgba(group.Key, L("差异比较"));
            var buf = px.Buf;
            if (buf != null)
            {
                foreach (var n in group)
                {
                    if (n.X < 0 || n.Y < 0 || n.X + n.W > px.W || n.Y + n.H > px.H) continue;
                    ulong h = 14695981039346656037UL;
                    int rowBytes = n.W * 4;
                    for (int row = 0; row < n.H; row++)
                    {
                        int off = ((n.Y + row) * px.W + n.X) * 4;
                        for (int i = 0; i < rowBytes; i++) { h ^= buf[off + i]; h *= 1099511628211UL; }
                    }
                    n.Slot.Set(h);
                }
            }
            cache.Release(group.Key);
        }
    }

    private static bool SameSig(FontSig a, FontSig b)
    {
        if (a.EmSize != b.EmSize || a.LineHeight != b.LineHeight || a.Ascender != b.Ascender ||
            a.ScaleX != b.ScaleX || a.ScaleY != b.ScaleY) return false;
        if (a.Glyphs.Count != b.Glyphs.Count) return false;
        for (int i = 0; i < a.Glyphs.Count; i++)
        {
            var x = a.Glyphs[i];
            var y = b.Glyphs[i];
            if (x.Char != y.Char || x.X != y.X || x.Y != y.Y || x.W != y.W || x.H != y.H ||
                x.Shift != y.Shift || x.Offset != y.Offset) return false;
            if (x.NoTpi || y.NoTpi) { if (x.NoTpi != y.NoTpi) return false; continue; }
            if (x.Zero || y.Zero) { if (x.Zero != y.Zero) return false; continue; }
            if (!x.HasPix || !y.HasPix) return false;   // pixels not comparable -> treat as changed (export too much rather than too little)
            if (x.Pix != y.Pix) return false;
        }
        return true;
    }

    // ==================================================================
    //  texture page cache / cropping / hashing
    // ==================================================================

    /// <summary>On-demand texture-page decoding + LRU cache (caps peak memory), providing cropping and region hashing.</summary>
    private sealed class PageCache : IDisposable
    {
        private readonly string _tag;
        private readonly Dictionary<UndertaleEmbeddedTexture, Entry> _map = new();
        private readonly List<UndertaleEmbeddedTexture> _order = new();
        private UndertaleEmbeddedTexture? _pinned;
        private int _warn;

        public PageCache(string tag) { _tag = tag; }

        private sealed class Entry
        {
            public MagickImage? Img;
            public byte[]? Rgba;
            public int W, H;
            public bool RgbaTried;
            public bool Failed;
        }

        private Entry? Get(UndertaleEmbeddedTexture? page, string where)
        {
            if (page == null)
            {
                if (_warn++ < WarnDetailLimit) Paths.Log(L("    [警告] {0}: {1} 无纹理页", _tag, where));
                return null;
            }
            if (_map.TryGetValue(page, out var e))
            {
                _order.Remove(page);
                _order.Add(page);
                return e.Failed ? null : e;
            }
            if (page.TextureExternal && _warn++ < WarnDetailLimit)
                Paths.Log(L("    [警告] {0}: {1} 纹理页 {2} 标记为外部纹理(TextureExternal)", _tag, where, page.Name?.Content));
            var ne = new Entry();
            try
            {
                var gm = page.TextureData?.Image;
                if (gm == null) { ne.Failed = true; }
                else
                {
                    ne.Img = gm.GetMagickImage();
                    ne.W = (int)ne.Img.Width;
                    ne.H = (int)ne.Img.Height;
                    if (ne.W <= 0 || ne.H <= 0) ne.Failed = true;
                }
            }
            catch (Exception ex)
            {
                ne.Failed = true;
                if (_warn++ < WarnDetailLimit)
                    Paths.Log(L("    [警告] {0}: {1} 纹理页 {2} 解码失败 {3}: {4}", _tag, where, page.Name?.Content, ex.GetType().Name, ex.Message));
            }
            if (ne.Failed && _warn++ < WarnDetailLimit)
                Paths.Log(L("    [警告] {0}: {1} 纹理页 {2} 无像素数据", _tag, where, page.Name?.Content));

            _map[page] = ne;
            _order.Add(page);
            while (_order.Count > PageCacheLimit)
            {
                var old = _order.FirstOrDefault(p => !ReferenceEquals(p, _pinned));
                if (old == null) break;                     // only the page pinned by AcquireRgba is left
                _order.Remove(old);
                if (_map.Remove(old, out var oe)) Dispose(oe);
            }
            return ne.Failed ? null : ne;
        }

        /// <summary>Crop [x,y,w,h); out-of-bounds/zero size/decode failure return null (the caller writes a placeholder and records it loudly).</summary>
        public IMagickImage<byte>? TryCrop(UndertaleEmbeddedTexture? page, int x, int y, int w, int h, string where)
        {
            var e = Get(page, where);
            if (e?.Img == null) return null;
            if (w <= 0 || h <= 0)
            {
                if (_warn++ < WarnDetailLimit)
                    Paths.Log(L("    [警告] {0}: {1} 源尺寸为 0 ({2}x{3}) -> 写 1x1 占位图", _tag, where, w, h));
                return null;
            }
            if (x < 0 || y < 0 || x + w > e.W || y + h > e.H)
            {
                if (_warn++ < WarnDetailLimit)
                    Paths.Log(L("    [警告] {0}: {1} 裁切越界 ({2},{3},{4}x{5}) 超出纹理页 {6}x{7} -> 写 1x1 占位图", _tag, where, x, y, w, h, e.W, e.H));
                return null;
            }
            try { return e.Img.CloneArea(x, y, (uint)w, (uint)h); }
            catch (Exception ex)
            {
                if (_warn++ < WarnDetailLimit)
                    Paths.Log(L("    [警告] {0}: {1} 裁切失败 {2}: {3}", _tag, where, ex.GetType().Name, ex.Message));
                return null;
            }
        }

        /// <summary>Full-page RGBA pixel view (Ok=false when RawImage is unavailable).</summary>
        public readonly struct Pixels
        {
            public readonly byte[]? Buf;
            public readonly int W, H;
            public Pixels(byte[] buf, int w, int h) { Buf = buf; W = w; H = h; }
            public bool Ok => Buf != null;
        }

        /// <summary>Fetch the whole page's RGBA (decode/pixel-fetch once, stays resident until Release); returns Ok=false on failure.</summary>
        public Pixels AcquireRgba(UndertaleEmbeddedTexture? page, string where)
        {
            _pinned = page;
            var e = Get(page, where);
            if (e?.Img == null) return default;
            if (!e.RgbaTried)
            {
                e.RgbaTried = true;
                try
                {
                    var b = e.Img.ToByteArray(MagickFormat.Rgba);
                    if (b.Length == e.W * e.H * 4) e.Rgba = b;
                    else if (_warn++ < WarnDetailLimit)
                        Paths.Log(L("    [警告] {0}: 纹理页 {1} RGBA 长度 {2} != {3}，跳过像素差分", _tag, page?.Name?.Content, b.Length, e.W * e.H * 4));
                }
                catch (Exception ex)
                {
                    if (_warn++ < WarnDetailLimit)
                        Paths.Log(L("    [警告] {0}: 纹理页 {1} 取像素失败 {2}，跳过像素差分", _tag, page?.Name?.Content, ex.Message));
                }
            }
            return e.Rgba == null ? default : new Pixels(e.Rgba, e.W, e.H);
        }

        /// <summary>Release the texture page pinned by AcquireRgba (reclaim memory immediately).</summary>
        public void Release(UndertaleEmbeddedTexture? page)
        {
            if (page == null) return;
            if (ReferenceEquals(_pinned, page)) _pinned = null;
            if (_map.Remove(page, out var e)) { _order.Remove(page); Dispose(e); }
        }

        public void Dispose()
        {
            foreach (var e in _map.Values) Dispose(e);
            _map.Clear();
            _order.Clear();
            if (_warn > WarnDetailLimit)
                Paths.Log(L("    [警告] {0}: 另有 {1} 条纹理页警告已折叠", _tag, _warn - WarnDetailLimit));
        }

        private static void Dispose(Entry e)
        {
            try { e.Img?.Dispose(); } catch { }
            e.Img = null;
            e.Rgba = null;
        }
    }

    private static ulong Hash64(byte[] buf, int offset, int count)
    {
        ulong h = 14695981039346656037UL;
        for (int i = 0; i < count; i++)
        {
            h ^= buf[offset + i];
            h *= 1099511628211UL;
        }
        return h;
    }

    /// <summary>Write a 1x1 transparent PNG placeholder (keeps the frame/glyph count identical to the source, never silently drops a frame).</summary>
    /// <summary>Write PNGs in parallel. PNG encoding is the CPU bulk of an export (measured: 1851 sprites/8258 frames take ~290 seconds),
    /// while the crop phase must stay **single-threaded** (the shared texture-page cache is not thread-safe) -
    /// so the flow is: crop sequentially -> collect pending writes -> encode and write to disk in parallel here, in one pass.
    /// Returns error messages (the caller counts/logs them, so parallelism does not change the existing warning semantics).</summary>
    private static List<string> WritePngsParallel(
        List<(IMagickImage<byte> img, string path, string label)> items)
    {
        var errs = new System.Collections.Concurrent.ConcurrentQueue<string>();
        System.Threading.Tasks.Parallel.ForEach(items,
            new System.Threading.Tasks.ParallelOptions
            {
                // with NTL_EXPORT_SEQ=1 this degrades to serial - used for byte-for-byte "parallel vs serial" verification
                MaxDegreeOfParallelism = Environment.GetEnvironmentVariable("NTL_EXPORT_SEQ") == "1"
                    ? 1
                    : Math.Max(2, Environment.ProcessorCount)
            },
            it =>
            {
                try
                {
                    // ★ strip metadata before writing: ImageMagick by default stuffs tIME / date:create / date:modify into PNGs,
                    //   making **the same pixels produce different bytes on every export** (measured: two exports, all 8258 PNGs differ,
                    //   even the serial version is not self-consistent). After stripping, the output is deterministic, reproducible, and slightly smaller.
                    it.img.Strip();
                    it.img.Write(it.path, MagickFormat.Png32);
                }
                catch (Exception ex)
                {
                    errs.Enqueue(it.label + ": " + ex.Message);
                    try { WritePlaceholder(it.path); } catch { }
                }
                finally { try { it.img.Dispose(); } catch { } }
            });
        return errs.ToList();
    }

    private static void WritePlaceholder(string path)
    {
        try
        {
            using var img = new MagickImage(MagickColors.Transparent, 1, 1) { Format = MagickFormat.Png32 };
        img.Strip();
            img.Write(path, MagickFormat.Png32);
        }
        catch (Exception ex) { Paths.Log(L("    [警告] 占位图写入失败 {0}: {1}", path, ex.Message)); }
    }

    // ==================================================================
    //  fingerprint types / filename safety / small helpers
    // ==================================================================

    private sealed class FrameSig
    {
        public int Sw, Sh, Tx, Ty, Tw, Th, Bw, Bh;
        public ulong Pix;
        public bool HasPix;
        public bool NoTpi;   // the frame has no TexturePageItem (no pixels to export on either side, e.g. nine-slice structures)
        public bool Zero;    // source size is 0
    }

    private sealed class SpriteSig
    {
        public uint W, H, BBox;
        public int Ox, Oy, Ml, Mr, Mt, Mb;
        public List<FrameSig> Frames = new();
    }

    private sealed class GlyphSig
    {
        public int Char, X, Y, W, H, Shift, Offset;
        public ulong Pix;
        public bool HasPix;
        public bool NoTpi;   // the font has no texture page entry
        public bool Zero;    // glyph source size is 0
    }

    private sealed class FontSig
    {
        public float EmSize, ScaleX, ScaleY;
        public uint LineHeight, Ascender;
        public List<GlyphSig> Glyphs = new();
    }

    private sealed class SoundSig
    {
        public int Len;
        public ulong Hash;
        public float Volume, Pitch;
        public bool Preload;
        public string Type = "";

        public bool Equals(SoundSig o) =>
            Len == o.Len && Hash == o.Hash && Volume == o.Volume && Pitch == o.Pitch &&
            Preload == o.Preload && string.Equals(Type, o.Type, StringComparison.Ordinal);
    }

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>Resource name -> safe file name (replaces illegal characters, avoids Windows reserved names, strips trailing dots, limits length, de-duplicates).</summary>
    private static string SafeName(string raw, HashSet<string> used)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var c in raw) sb.Append(IsInvalid(c) ? '_' : c);
        var s = sb.ToString().Trim().TrimEnd('.', ' ');
        if (s.Length == 0) s = "unnamed";
        if (s.Length > 120) s = s[..120];
        if (ReservedNames.Contains(s)) s = "_" + s;
        var candidate = s;
        int n = 2;
        while (!used.Add(candidate)) candidate = s + "_" + n++;
        return candidate;
    }

    private static bool IsInvalid(char c) => c < 32 || c == '<' || c == '>' || c == ':' || c == '"' ||
                                             c == '/' || c == '\\' || c == '|' || c == '?' || c == '*';

    private static int Clamp(uint v) => v > int.MaxValue ? int.MaxValue : (int)v;
}
