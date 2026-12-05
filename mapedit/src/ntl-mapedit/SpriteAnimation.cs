using System.Text;

namespace NtlMapEdit;

internal enum SpritePlayMode
{
    Loop = 0,
    Once = 1,
    PingPong = 2,
}

/// <summary>
/// Editable playback timing for one sprite preview. This is deliberately separate from UndertaleSprite:
/// image_speed is instance runtime data, not sprite metadata, and preview timing must never mark the resource
/// dirty. The serialized form is a small deterministic line so a saved preview setup can be reloaded exactly.
/// </summary>
internal sealed class SpriteAnimation
{
    public const int MinDurationMs = 30;
    public const int MaxDurationMs = 2000;
    public const int DefaultDurationMs = 120;

    private readonly List<int> _durations;

    private SpriteAnimation(List<int> durations, int defaultDurationMs, SpritePlayMode mode)
    {
        _durations = durations;
        DefaultMs = Math.Clamp(defaultDurationMs, MinDurationMs, MaxDurationMs);
        Mode = mode;
    }

    public SpritePlayMode Mode { get; set; }
    public int DefaultMs { get; }
    public int FrameCount => _durations.Count;
    public int TotalDurationMs
    {
        get
        {
            int total = 0;
            foreach (int d in _durations) total += d;
            return total;
        }
    }

    public IReadOnlyList<int> Durations => _durations;

    public static SpriteAnimation Create(int frameCount, int defaultDurationMs = DefaultDurationMs,
        SpritePlayMode mode = SpritePlayMode.Loop)
    {
        int ms = Math.Clamp(defaultDurationMs, MinDurationMs, MaxDurationMs);
        var list = new List<int>(Math.Max(0, frameCount));
        for (int i = 0; i < frameCount; i++) list.Add(ms);
        return new SpriteAnimation(list, ms, mode);
    }

    public int DurationOf(int index) =>
        index >= 0 && index < _durations.Count ? _durations[index] : DefaultMs;

    public bool SetDuration(int index, int milliseconds)
    {
        if (index < 0 || index >= _durations.Count) return false;
        if (milliseconds < MinDurationMs || milliseconds > MaxDurationMs) return false;
        _durations[index] = milliseconds;
        return true;
    }

    public void SetAllDurations(int milliseconds)
    {
        int ms = Math.Clamp(milliseconds, MinDurationMs, MaxDurationMs);
        for (int i = 0; i < _durations.Count; i++) _durations[i] = ms;
    }

    /// <summary>
    /// One playback step. Loop wraps, Once stops on the final frame, PingPong reverses at both ends.
    /// <paramref name="direction"/> is the current ping-pong direction (1 forward, -1 backward).
    /// </summary>
    public int Advance(int index, ref int direction, out bool stopped)
    {
        stopped = false;
        if (_durations.Count == 0) { stopped = true; return 0; }
        if (_durations.Count == 1) { stopped = Mode == SpritePlayMode.Once; return 0; }
        index = Math.Clamp(index, 0, _durations.Count - 1);
        switch (Mode)
        {
            case SpritePlayMode.Once:
                if (index >= _durations.Count - 1) { stopped = true; return index; }
                return index + 1;
            case SpritePlayMode.PingPong:
                if (direction >= 0)
                {
                    int next = index + 1;
                    if (next >= _durations.Count) { direction = -1; next = _durations.Count - 2; }
                    return Math.Max(0, next);
                }
                else
                {
                    int next = index - 1;
                    if (next < 0) { direction = 1; next = 1; }
                    return Math.Min(_durations.Count - 1, next);
                }
            default:
                return (index + 1) % _durations.Count;
        }
    }

    public string Describe() => Mode + " · " + _durations.Count + " frame(s) · " + TotalDurationMs + " ms total";

    /// <summary>Deterministic persistence line: mode, default, explicit per-frame durations.</summary>
    public string Serialize()
    {
        var sb = new StringBuilder("sprite-anim-v1|mode=");
        sb.Append(Mode).Append("|default=").Append(DefaultMs).Append("|durations=");
        for (int i = 0; i < _durations.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(_durations[i]);
        }
        return sb.ToString();
    }

    public static bool TryParse(string? text, out SpriteAnimation? animation, out string error)
    {
        animation = null;
        error = "";
        if (string.IsNullOrWhiteSpace(text)) { error = "empty animation text"; return false; }
        var parts = text.Split('|');
        if (parts.Length != 4 || parts[0] != "sprite-anim-v1") { error = "unknown animation header"; return false; }
        if (!parts[1].StartsWith("mode=", StringComparison.Ordinal) ||
            !Enum.TryParse(parts[1]["mode=".Length..], out SpritePlayMode mode) ||
            !Enum.IsDefined(mode))
        {
            error = "unknown play mode";
            return false;
        }
        if (!parts[2].StartsWith("default=", StringComparison.Ordinal) ||
            !int.TryParse(parts[2]["default=".Length..], out int defaultMs) ||
            defaultMs < MinDurationMs || defaultMs > MaxDurationMs)
        {
            error = "default duration is outside " + MinDurationMs + ".." + MaxDurationMs;
            return false;
        }
        if (!parts[3].StartsWith("durations=", StringComparison.Ordinal)) { error = "missing durations"; return false; }
        string body = parts[3]["durations=".Length..];
        var durations = new List<int>();
        if (body.Length > 0)
        {
            foreach (string piece in body.Split(','))
            {
                if (!int.TryParse(piece, out int ms) || ms < MinDurationMs || ms > MaxDurationMs)
                {
                    error = "duration '" + piece + "' is outside " + MinDurationMs + ".." + MaxDurationMs;
                    return false;
                }
                durations.Add(ms);
            }
        }
        animation = new SpriteAnimation(durations, defaultMs, mode);
        return true;
    }
}
