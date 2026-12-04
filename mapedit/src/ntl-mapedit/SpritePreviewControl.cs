using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Reads one sprite's frames back from its texture page and shows them centred, with a play/pause
/// toggle so an author can see the frame strip without starting the game. Purely a viewer: the frame
/// bitmaps come from <see cref="GameData.Frame"/> and are shared with the rest of the editor, so this
/// control never disposes them and never writes anything.
///
/// It shows RESOURCE frames at a fixed interval. It does not simulate a room instance's image_speed —
/// that is runtime data, not sprite metadata, and pretending otherwise would show a rate the game may
/// never use.
/// </summary>
internal sealed class SpritePreviewControl : Control
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 120 };
    private GameData? _game;
    private UndertaleSprite? _spr;
    private Bitmap? _frame;
    private int _index;
    private bool _playing;

    public SpritePreviewControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg0;
        ForeColor = Theme.TextDim;
        Font = Theme.UI(8.5f);
        _timer.Tick += (_, _) => TickForTest();
        // The control owns nothing else; a tick only advances a frame index.
    }

    public int FrameIndex => _index;
    public int FrameCount => _spr?.Textures?.Count ?? 0;

    /// <summary>False for an empty or single-frame sprite: the frame buttons must be disabled, not no-ops.</summary>
    public bool CanNavigate => FrameCount > 1;

    /// <summary>Raised after the visible frame changes (tick, manual step, or a fresh sprite).</summary>
    public event Action? FrameChanged;

    public bool Playing
    {
        get => _playing;
        set
        {
            _playing = value && FrameCount > 1;
            if (_playing) _timer.Start();
            else _timer.Stop();
        }
    }

    public int IntervalMs
    {
        get => _timer.Interval;
        set => _timer.Interval = Math.Clamp(value, 30, 2000);
    }

    /// <summary>Point the strip at a sprite; frame 0 is shown immediately and playback stops.</summary>
    public void SetSprite(GameData? game, UndertaleSprite? spr)
    {
        _game = game;
        _spr = spr;
        _index = 0;
        Playing = false;
        _frame = LoadFrame();
        Invalidate();
        FrameChanged?.Invoke();
    }

    /// <summary>Manual browsing: step forward one frame and pause, so a running tick cannot undo the click.</summary>
    public void NextFrame() => Step(1);

    /// <summary>Manual browsing: step back one frame (wraps to the last frame) and pause.</summary>
    public void PreviousFrame() => Step(-1);

    /// <summary>Play/pause toggle; a single-frame sprite stays paused because there is nothing to animate.</summary>
    public void TogglePlay()
    {
        if (!CanNavigate) { Playing = false; return; }
        Playing = !Playing;
        // The frame does not move here, but the host caption follows Playing, so it needs a refresh.
        FrameChanged?.Invoke();
    }

    private void Step(int delta)
    {
        if (!CanNavigate) { Playing = false; return; }
        Playing = false;
        _index = ((_index + delta) % FrameCount + FrameCount) % FrameCount;
        _frame = LoadFrame();
        Invalidate();
        FrameChanged?.Invoke();
    }

    /// <summary>One animation step, exposed so a self-test can drive the strip without a message loop.</summary>
    internal void TickForTest()
    {
        if (!CanNavigate)
        {
            Playing = false;
            return;
        }
        _index = (_index + 1) % FrameCount;
        _frame = LoadFrame();
        Invalidate();
        FrameChanged?.Invoke();
    }

    internal void ResetForTest()
    {
        _index = 0;
        _frame = LoadFrame();
        Invalidate();
    }

    private Bitmap? LoadFrame()
    {
        if (_game == null || _spr == null) return null;
        try { return _game.Frame(_spr, _index); }
        catch { return null; }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Bg0);
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;

        var bmp = _frame;
        if (bmp != null && bmp.Width > 0 && bmp.Height > 0)
        {
            float roomW = Math.Max(16, ClientSize.Width - 16);
            float roomH = Math.Max(16, ClientSize.Height - 30);
            float scale = Math.Min(roomW / bmp.Width, roomH / bmp.Height);
            scale = Math.Min(scale, 8f);
            int w = Math.Max(1, (int)(bmp.Width * scale));
            int h = Math.Max(1, (int)(bmp.Height * scale));
            int x = (ClientSize.Width - w) / 2;
            int y = (ClientSize.Height - 30 - h) / 2;
            g.DrawImage(bmp, new Rectangle(x, y, w, h));
            TextRenderer.DrawText(g, MerLang.T("frame {0}/{1} · {2}x{3}", _index + 1, FrameCount, bmp.Width, bmp.Height), Font,
                new Rectangle(4, ClientSize.Height - 24, ClientSize.Width - 8, 20), ForeColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
        else
        {
            string msg = MerLang.T(_spr == null ? "No sprite selected" : "No frame could be decoded for this sprite");
            TextRenderer.DrawText(g, msg, Font, ClientRectangle, ForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Stop();
        base.Dispose(disposing);
    }
}
