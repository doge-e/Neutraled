using System.Security.Cryptography;
using System.Text;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>One editable sprite frame: a texture-page reference plus the optional collision mask bytes.</summary>
internal sealed class SpriteFrameState
{
    public SpriteFrameState(UndertaleTexturePageItem? texture)
    {
        Texture = texture;
    }

    public UndertaleTexturePageItem? Texture { get; set; }
    public bool HasTexture => Texture != null;

    public SpriteFrameState Clone() => new(Texture);
}

/// <summary>
/// Detached, testable sprite editing model. It copies the metadata, frame references and collision mask bytes out of
/// the loaded sprite; frame/metadata edits therefore cannot mutate the vanilla resource by accident. Applying the
/// document is deliberately a separate step (not part of this foundation), so "protected original" is a property of
/// the model, not a convention in the UI.
/// </summary>
internal sealed class SpriteDocument
{
    public string Name { get; }
    public ResourceLayer Layer { get; }
    public string Source { get; }
    public uint Width { get; private set; }
    public uint Height { get; private set; }
    public int OriginX { get; private set; }
    public int OriginY { get; private set; }
    public int MarginLeft { get; private set; }
    public int MarginRight { get; private set; }
    public int MarginTop { get; private set; }
    public int MarginBottom { get; private set; }
    public uint BBoxMode { get; private set; }
    public string SepMasks { get; private set; }
    public bool NineSlice { get; private set; }

    public List<SpriteFrameState> Frames { get; }
    /// <summary>Collision masks in frame order. Empty is valid (the sprite carries no masks).</summary>
    public List<byte[]?> Masks { get; }
    public int OriginalFrameCount { get; }
    public string BaselineFingerprint { get; private set; }

    private SpriteDocument(string name, ResourceLayer layer, string source, UndertaleSprite spr,
        List<SpriteFrameState> frames, List<byte[]?> masks)
    {
        Name = name;
        Layer = layer;
        Source = source;
        Width = spr.Width;
        Height = spr.Height;
        OriginX = spr.OriginX;
        OriginY = spr.OriginY;
        MarginLeft = spr.MarginLeft;
        MarginRight = spr.MarginRight;
        MarginTop = spr.MarginTop;
        MarginBottom = spr.MarginBottom;
        BBoxMode = spr.BBoxMode;
        SepMasks = spr.SepMasks.ToString();
        NineSlice = spr.V3NineSlice is { Enabled: true };
        Frames = frames;
        Masks = masks;
        OriginalFrameCount = frames.Count;
        BaselineFingerprint = Fingerprint();
    }

    public static SpriteDocument FromSprite(UndertaleSprite spr, ResourceLayer layer = ResourceLayer.Vanilla,
        string source = "game")
    {
        ArgumentNullException.ThrowIfNull(spr);
        var frames = new List<SpriteFrameState>();
        foreach (var entry in spr.Textures ?? Enumerable.Empty<UndertaleSprite.TextureEntry>())
            frames.Add(new SpriteFrameState(entry?.Texture));
        var masks = new List<byte[]?>();
        if (spr.CollisionMasks != null)
            foreach (var mask in spr.CollisionMasks)
                masks.Add(mask?.Data?.ToArray());
        // Masks belong to frames by position; a mask table with a different length is a pre-existing inconsistency,
        // kept as-is so Validate can report it instead of silently dropping data.
        return new SpriteDocument(GameData.Name(spr.Name), layer, source, spr, frames, masks);
    }

    public bool IsDirty => !string.Equals(Fingerprint(), BaselineFingerprint, StringComparison.Ordinal);
    public string OverrideWarning => Layer == ResourceLayer.Vanilla
        ? "This document is detached: edits never mutate the loaded vanilla sprite. Applying it is a separate step."
        : "Edits target the " + Layer + " layer; the vanilla sprite stays untouched. Applying it is a separate step.";

    public void ResetBaseline() => BaselineFingerprint = Fingerprint();

    public bool AddFrame(UndertaleTexturePageItem? texture, byte[]? mask, out string error)
    {
        error = "";
        if (!CanEditFrames(out error)) return false;
        Frames.Add(new SpriteFrameState(texture));
        if (Masks.Count > 0) Masks.Add(mask); // preserve frame/mask alignment; a null mask is reported by Validate
        else if (mask != null)
        {
            // Starting a mask table on a sprite that had none: older frames get a null entry and Validate reports it,
            // rather than silently dropping the one mask the caller supplied.
            while (Masks.Count < Frames.Count - 1) Masks.Add(null);
            Masks.Add(mask);
        }
        return true;
    }

    public bool RemoveFrame(int index, out string error)
    {
        error = "";
        if (!CanEditFrames(out error)) return false;
        if (index < 0 || index >= Frames.Count) { error = "frame index " + index + " is outside 0.." + (Frames.Count - 1); return false; }
        if (Frames.Count <= 1) { error = "a sprite must keep at least one frame"; return false; }
        Frames.RemoveAt(index);
        if (Masks.Count == Frames.Count + 1) Masks.RemoveAt(index);
        return true;
    }

    public bool MoveFrame(int from, int to, out string error)
    {
        error = "";
        if (!CanEditFrames(out error)) return false;
        if (from < 0 || from >= Frames.Count || to < 0 || to >= Frames.Count)
        {
            error = "frame move " + from + " -> " + to + " is outside 0.." + (Frames.Count - 1);
            return false;
        }
        if (from == to) return true;
        var frame = Frames[from];
        Frames.RemoveAt(from);
        Frames.Insert(to, frame);
        if (Masks.Count == Frames.Count)
        {
            var mask = Masks[from];
            Masks.RemoveAt(from);
            Masks.Insert(to, mask);
        }
        return true;
    }

    public bool SetFrameTexture(int index, UndertaleTexturePageItem? texture, out string error)
    {
        error = "";
        if (index < 0 || index >= Frames.Count) { error = "frame index " + index + " is outside 0.." + (Frames.Count - 1); return false; }
        Frames[index].Texture = texture;
        return true;
    }

    public bool SetMetadata(uint width, uint height, int originX, int originY,
        int marginLeft, int marginRight, int marginTop, int marginBottom, uint bboxMode, out string error)
    {
        error = "";
        if (width == 0 || height == 0) { error = "width and height must be positive"; return false; }
        if (marginLeft < 0 || marginRight < 0 || marginTop < 0 || marginBottom < 0)
        {
            error = "margins cannot be negative";
            return false;
        }
        if (bboxMode > 3) { error = "bbox mode must be 0..3 (got " + bboxMode + ")"; return false; }
        Width = width; Height = height; OriginX = originX; OriginY = originY;
        MarginLeft = marginLeft; MarginRight = marginRight; MarginTop = marginTop; MarginBottom = marginBottom;
        BBoxMode = bboxMode;
        return true;
    }

    public bool CanEditFrames(out string error)
    {
        error = "";
        if (Masks.Count != 0 && Masks.Count != Frames.Count)
        {
            error = "the collision-mask table has " + Masks.Count + " entries but the sprite has " + Frames.Count +
                    " frames; refusing structural edits until they line up";
            return false;
        }
        return true;
    }

    /// <summary>Structural and data consistency checks; errors block applying, warnings are information.</summary>
    public List<string> Validate()
    {
        var issues = new List<string>();
        if (Frames.Count == 0) issues.Add("error: sprite has no frames");
        if (Width == 0 || Height == 0) issues.Add("error: width/height is zero");
        if (Masks.Count != 0 && Masks.Count != Frames.Count)
            issues.Add("error: mask table has " + Masks.Count + " entries for " + Frames.Count + " frames");
        for (int i = 0; i < Frames.Count; i++)
        {
            if (!Frames[i].HasTexture) issues.Add("error: frame " + i + " has no texture-page item");
            if (Masks.Count > 0 && i < Masks.Count && Masks[i] == null)
                issues.Add("warn: frame " + i + " has no collision mask");
        }
        return issues;
    }

    public string Describe()
    {
        int errors = Validate().Count(x => x.StartsWith("error:", StringComparison.Ordinal));
        return Name + " · " + Layer + " · " + Frames.Count + " frame(s) · " + Width + "x" + Height +
               " px · masks " + Masks.Count + " · " + (IsDirty ? "modified" : "unchanged") +
               (errors > 0 ? " · " + errors + " error(s)" : "");
    }

    /// <summary>Stable within one run; used for dirty tracking and deterministic operation tests.</summary>
    public string Fingerprint()
    {
        var sb = new StringBuilder();
        sb.Append(Name).Append('|').Append(Width).Append('x').Append(Height).Append('|')
          .Append(OriginX).Append(',').Append(OriginY).Append('|')
          .Append(MarginLeft).Append('/').Append(MarginRight).Append('/').Append(MarginTop).Append('/').Append(MarginBottom).Append('|')
          .Append(BBoxMode).Append('|').Append(SepMasks).Append('|').Append(NineSlice ? '1' : '0').Append('|');
        foreach (var frame in Frames)
        {
            var t = frame.Texture;
            if (t == null) sb.Append("null");
            else sb.Append(t.SourceX).Append(',').Append(t.SourceY).Append(',').Append(t.SourceWidth).Append(',')
                   .Append(t.SourceHeight).Append(',').Append(t.TargetX).Append(',').Append(t.TargetY).Append(',')
                   .Append(t.TargetWidth).Append(',').Append(t.TargetHeight);
            sb.Append(';');
        }
        sb.Append('|');
        foreach (var mask in Masks)
            sb.Append(mask == null ? "null" : Convert.ToHexString(mask)).Append(';');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }
}
