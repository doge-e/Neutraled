using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Read-only catalogue over every resource family UTMT parsed out of a data.win.
/// Shared by the GUI resource browser and the headless `resource-browser-test` CLI,
/// so "the editor can see it" and "the test proves it" use exactly one implementation.
/// Nothing here writes to disk or mutates the model.
/// </summary>
public static class ResourceCatalog
{
    public sealed record Entry(string Name, string Detail, string Full);

    public sealed record Category(string Key, string Label, Func<UndertaleData, IEnumerable<Entry>> Build);

    private static string N(UndertaleString? s) => s?.Content ?? "(unnamed)";

    /// <summary>Order is what the GUI tree shows; keys are stable for CLI output.</summary>
    public static readonly IReadOnlyList<Category> Categories = new[]
    {
        new Category("rooms", "Rooms", data => data.Rooms.Select(r => new Entry(
            N(r.Name),
            $"{r.Width}x{r.Height}  layers {r.Layers?.Count ?? 0}  instances {CountInstances(r)}",
            $"Room {N(r.Name)}\nSize {r.Width} x {r.Height}\nlayers {r.Layers?.Count ?? 0}  instances {CountInstances(r)}\nCreation code {(r.CreationCodeId == null ? "none" : N(r.CreationCodeId.Name))}\nBackground color #{r.BackgroundColor & 0xFFFFFF:X6}  draw background color {r.DrawBackgroundColor}"))),

        new Category("objects", "Objects", data => data.GameObjects.Select(o => new Entry(
            N(o.Name),
            $"Sprite {N(o.Sprite?.Name)}  depth {o.Depth}  visible {o.Visible}  solid {o.Solid}",
            $"Object {N(o.Name)}\nSprite {N(o.Sprite?.Name)}\nDepth {o.Depth}  visible {o.Visible}  solid {o.Solid}  persistent {o.Persistent}\nEvents {o.Events?.Count ?? 0} groups  parent object {N(o.ParentId?.Name)}"))),

        new Category("sprites", "Sprites", data => data.Sprites.Select(s => new Entry(
            N(s.Name),
            $"{s.Width}x{s.Height}  frames {s.Textures?.Count ?? 0}  origin {s.OriginX},{s.OriginY}",
            $"Sprite {N(s.Name)}\nSize {s.Width} x {s.Height}\nFrames {s.Textures?.Count ?? 0}\nOrigin {s.OriginX}, {s.OriginY}\nBounding box left {s.MarginLeft} right {s.MarginRight} bottom {s.MarginBottom} top {s.MarginTop})"))),

        new Category("backgrounds", "Backgrounds", data => data.Backgrounds.Select(b => new Entry(
            N(b.Name),
            $"Tiles {b.GMS2TileWidth}x{b.GMS2TileHeight}  columns {b.GMS2TileColumns}  total {b.GMS2TileCount}",
            $"Background/tileset {N(b.Name)}\nTile size {b.GMS2TileWidth} x {b.GMS2TileHeight}\nColumns {b.GMS2TileColumns}  total tiles {b.GMS2TileCount}\nTexture page {N(b.Texture?.Name)} source {b.Texture?.SourceX},{b.Texture?.SourceY} {b.Texture?.SourceWidth}x{b.Texture?.SourceHeight}"))),

        new Category("fonts", "Fonts", data => data.Fonts.Select(f => new Entry(
            N(f.Name),
            $"EmSize {f.EmSize}  glyphs {f.Glyphs?.Count ?? 0}  line height {f.LineHeight}",
            $"Font {N(f.Name)}\nDisplay name {N(f.DisplayName)}\nEmSize {f.EmSize}  bold {f.Bold}  italic {f.Italic}\nGlyphs {f.Glyphs?.Count ?? 0}  line height {f.LineHeight}  ascender {f.Ascender}\nRange {f.RangeStart}..{f.RangeEnd}  scale {f.ScaleX},{f.ScaleY}\nTexture page {N(f.Texture?.Name)}"))),

        new Category("sounds", "Sounds", data => data.Sounds.Select(s => new Entry(
            N(s.Name),
            $"File {N(s.File)}  volume {s.Volume}",
            $"Sound {N(s.Name)}\nFile {N(s.File)}\nVolume {s.Volume}  pitch {s.Pitch}  preload {s.Preload}  type {s.Type}\nAudio group {N(s.AudioGroup?.Name)}  length {s.AudioLength}"))),

        new Category("code", "Scripts & Code", BuildCodeEntries),

        new Category("shaders", "Shaders", data => data.Shaders.Select(s => new Entry(
            N(s.Name),
            $"Type {s.Type}  GLSL {Len(s.GLSL_Vertex)}+{Len(s.GLSL_Fragment)}",
            $"Shader {N(s.Name)}\nType {s.Type}\nVersion {s.Version}\nGLSL ES vertex {Len(s.GLSL_ES_Vertex)} bytes / fragment {Len(s.GLSL_ES_Fragment)} bytes\nGLSL vertex {Len(s.GLSL_Vertex)} / fragment {Len(s.GLSL_Fragment)}\nHLSL9 vertex {Len(s.HLSL9_Vertex)} / fragment {Len(s.HLSL9_Fragment)}\nVertex attributes {s.VertexShaderAttributes?.Count ?? 0}"))),

        new Category("sequences", "Sequences", data => data.Sequences.Select(q => new Entry(
            N(q.Name),
            $"Length {q.Length}  size {q.Width}x{q.Height}  tracks {q.Tracks?.Count ?? 0}",
            $"Sequence {N(q.Name)}\nLength {q.Length}  playback speed {q.PlaybackSpeed}  speed type {q.PlaybackSpeedType}\nSize {q.Width} x {q.Height}  origin {q.OriginX},{q.OriginY}\nTracks {q.Tracks?.Count ?? 0}  keyframes {q.Moments?.Count ?? 0}  functions {q.FunctionIDs?.Count ?? 0}  broadcast messages {q.BroadcastMessages?.Count ?? 0}"))),

        new Category("timelines", "Timelines", data => data.Timelines.Select(t => new Entry(
            N(t.Name),
            $"Moments {t.Moments?.Count ?? 0}",
            $"Timeline {N(t.Name)}\nMoments {t.Moments?.Count ?? 0}"))),

        new Category("textures", "Textures", data => data.EmbeddedTextures.Select((t, i) => new Entry(
            N(t.Name) is "(unnamed)" ? $"Texture page #{i}" : N(t.Name),
            $"{t.TextureWidth}x{t.TextureHeight}  external {t.TextureExternal}",
            $"Embedded texture #{i}  {N(t.Name)}\nSize {t.TextureWidth} x {t.TextureHeight}\nScaled {t.Scaled}  generated mipmap {t.GeneratedMips}  external {t.TextureExternal}\nDecoded {(t.TextureData?.Image == null ? "failed/none" : "ok")}"))),

        new Category("paths", "Paths", data => data.Paths.Select(p => new Entry(
            N(p.Name),
            $"Points {p.Points?.Count ?? 0}  closed {p.IsClosed}  smooth {p.IsSmooth}",
            $"Path {N(p.Name)}\nPoints {p.Points?.Count ?? 0}  closed {p.IsClosed}  smooth {p.IsSmooth}  precision {p.Precision}"))),
    };

    private static int CountInstances(UndertaleRoom r) => r.Layers?.Sum(l => l.InstancesData?.Instances?.Count ?? 0) ?? 0;

    private static int Len(UndertaleString? s) => s?.Content?.Length ?? 0;

    private static IEnumerable<Entry> BuildCodeEntries(UndertaleData data)
    {
        var byCode = new Dictionary<UndertaleCode, string>();
        if (data.Scripts != null)
        {
            foreach (var sc in data.Scripts)
            {
                if (sc?.Code != null) byCode[sc.Code] = N(sc.Name);
            }
        }

        if (data.Scripts != null)
        {
            foreach (var sc in data.Scripts)
            {
                var code = sc?.Code;
                yield return new Entry(
                    N(sc!.Name),
                    $"Script -> {N(code?.Name)}  {code?.Length ?? 0} bytes  instructions {code?.Instructions?.Count ?? 0}",
                    $"Script {N(sc.Name)}\nCode entry {N(code?.Name)}\nBytes {code?.Length ?? 0}  instructions {code?.Instructions?.Count ?? 0}\nLocals {code?.LocalsCount ?? 0}  arguments {code?.ArgumentsCount ?? 0}");
            }
        }

        if (data.Code == null) yield break;
        foreach (var code in data.Code)
        {
            if (code == null) continue;
            byCode.TryGetValue(code, out var script);
            var owner = script == null ? "code" : "in script " + script;
            yield return new Entry(
                N(code.Name),
                $"{owner}  {code.Length} bytes  instructions {code.Instructions?.Count ?? 0}",
                $"Code entry {N(code.Name)}\n{owner}\nBytes {code.Length}  instructions {code.Instructions?.Count ?? 0}\nLocals {code.LocalsCount}  arguments {code.ArgumentsCount}\nOffset {code.Offset}");
        }
    }

    public static IEnumerable<Entry> Enumerate(UndertaleData data, string key)
    {
        var cat = Categories.FirstOrDefault(c => c.Key == key);
        return cat?.Build(data) ?? Array.Empty<Entry>();
    }

    /// <summary>Category -> entry count; used by the CLI self-check and the tree labels.</summary>
    public static (string Key, string Label, int Count)[] Counts(UndertaleData data)
    {
        var list = new List<(string, string, int)>();
        foreach (var cat in Categories)
        {
            int n;
            try { n = cat.Build(data).Count(); }
            catch (Exception ex) { Console.Error.WriteLine($"[catalog] {cat.Key}: {ex.Message}"); n = -1; }
            list.Add((cat.Key, cat.Label, n));
        }
        return list.ToArray();
    }
}
