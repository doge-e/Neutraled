using System.Drawing.Drawing2D;
using System.Drawing.Text;
using UndertaleModLib.Models;

namespace NtlMapEdit;

// ---------------------------------------------------------------------------
// Preview data snapshot: built by BattleEditDialog while editing from the current control contents,
// and decoupled from BattleDef (the saved structure) — the preview is read-only and never touches the data being edited.
// ---------------------------------------------------------------------------

/// <summary>Enemy snapshot for the preview.</summary>
public sealed class BattlePreviewEnemy
{
    public string Object = "";
    public string Name = "Enemy";
    public string Sprite = "";
    public int Hp = 60;
    public int MaxHp = 60;
    public int At;
    public int Df;
    public int Exp;
    public int Gold;
    public double X = -1;
    public double Y = -1;
    public string Status = "";
    public string Comment = "";
    public int ActCount;
}

/// <summary>Barrage group snapshot for the preview.</summary>
public sealed class BattlePreviewBarrage
{
    public int Type;
    public int Count = 1;
    public double Damage;
    public int TimerMax = 12;
    public double Ratio = 1;
    public int Delay;
}

/// <summary>Turn snapshot for the preview.</summary>
public sealed class BattlePreviewTurn
{
    public string Message = "";
    public int Duration = 240;
    public List<BattlePreviewBarrage> Barrages = new();
}

/// <summary>Overworld barrage pattern snapshot for the preview.</summary>
public sealed class BattlePreviewPattern
{
    public string Kind = "rain";
    public int Interval = 20;
    public int Count = 3;
    public double Speed = 3;
    public double Spread = 24;
    public int Damage = 4;
    public int Life = 180;
}

/// <summary>Party member snapshot for the preview (there is no party config yet, so only the protagonist is shown by default).</summary>
public sealed class BattlePreviewPartyMember
{
    public string Name = "Hero";
    public int Hp = 100;
    public int MaxHp = 100;
}

/// <summary>Overworld barrage battle snapshot for the preview.</summary>
public sealed class BattlePreviewOverworld
{
    public string Mode = "danmaku";
    public int Duration = 300;
    public int Damage = 4;
    public int Radius = 20;
    public string Sprite = "";
    public List<BattlePreviewPattern> Patterns = new();
}

/// <summary>Read-only preview snapshot of one battle.</summary>
public sealed class BattlePreviewData
{
    public string Id = "";
    public string Name = "";
    public string Kind = "encounter";
    public string TriggerMode = "auto";
    public bool Enabled = true;
    public string StartMessage = "";
    public int RoundLimit;
    public bool LoopLastTurn = true;
    public string ObjectName = "";
    /// <summary>Problems that keep the battle from being saved (drawn with a red frame in the battle box).</summary>
    public string Problem = "";
    /// <summary>Problems that do not block saving but are worth flagging (drawn in orange text).</summary>
    public string Warning = "";
    public List<BattlePreviewEnemy> Enemies = new();
    public List<BattlePreviewTurn> Turns = new();
    public int SelectedTurn = -1;
    public List<BattlePreviewPartyMember> Party = new();
    public BattlePreviewOverworld Overworld = new();
}

/// <summary>
/// Visual preview of the battle screen (GDI+ custom drawing, schematic level).
/// The logical canvas is a fixed 640x480 (DELTARUNE's battle viewport), scaled proportionally and centred in the control,
/// so the layout stays intact however large or small the dialog is. Without data or without GameData it only draws placeholder text and never throws.
/// </summary>
public sealed class BattlePreviewControl : Control
{
    private const float LogicalWidth = 640f;
    private const float LogicalHeight = 480f;

    private static readonly Font FTitle = MakeFont(17f, FontStyle.Bold);
    private static readonly Font FBody = MakeFont(14f);
    private static readonly Font FSmall = MakeFont(11.5f);
    private static readonly Font FTiny = MakeFont(10f);
    private static readonly Font FMicro = MakeFont(9f);

    private static readonly Color BoxBorder = Color.FromArgb(235, 238, 245);
    private static readonly Color PanelFill = Color.FromArgb(28, 31, 39);
    private static readonly Color BulletBlue = Color.FromArgb(120, 200, 255);
    private static readonly Color BulletOrange = Color.FromArgb(255, 170, 120);
    private static readonly Color BulletGreen = Color.FromArgb(150, 240, 160);
    private static readonly Color BulletPurple = Color.FromArgb(220, 170, 255);
    private static readonly Color BulletWhite = Color.FromArgb(240, 240, 250);

    private BattlePreviewData? _data;
    private readonly Dictionary<string, Bitmap?> _spriteCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, UndertaleSprite?> _spriteIndex = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Which data.win is used to resolve enemy sprites; when empty, enemies are drawn as a name + an HP box.</summary>
    public GameData? Game { get; set; }

    public BattlePreviewControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        DoubleBuffered = true;
        BackColor = Color.Black;
        TabStop = false;
        AccessibleName = "Battle preview";
    }

    public BattlePreviewData? Preview => _data;

    /// <summary>Replaces the preview snapshot and repaints (null = nothing to preview).</summary>
    public void SetPreview(BattlePreviewData? data)
    {
        _data = data;
        Invalidate();
    }

    private static Font MakeFont(float pixelSize, FontStyle style = FontStyle.Regular)
    {
        try
        {
            var family = new FontFamily(Theme.UI(9f).FontFamily.Name);
            return new Font(family, pixelSize, style, GraphicsUnit.Pixel);
        }
        catch
        {
            return new Font(FontFamily.GenericSansSerif, pixelSize, style, GraphicsUnit.Pixel);
        }
    }

    // ------------------------------------------------------------------ paint

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;

        using (var bg = new SolidBrush(Theme.Bg1))
            g.FillRectangle(bg, ClientRectangle);

        if (ClientSize.Width < 40 || ClientSize.Height < 30) return;

        float scale = Math.Min(ClientSize.Width / LogicalWidth, ClientSize.Height / LogicalHeight);
        if (scale <= 0.001f) return;
        float ox = (ClientSize.Width - LogicalWidth * scale) / 2f;
        float oy = (ClientSize.Height - LogicalHeight * scale) / 2f;

        var state = g.Save();
        try
        {
            g.TranslateTransform(ox, oy);
            g.ScaleTransform(scale, scale);
            g.SetClip(new RectangleF(0, 0, LogicalWidth, LogicalHeight), CombineMode.Intersect);

            var d = _data;
            if (d == null) DrawNoDataScreen(g);
            else if (string.Equals(d.Kind, "overworld", StringComparison.OrdinalIgnoreCase)) DrawOverworld(g, d);
            else DrawEncounter(g, d);
        }
        catch (Exception ex)
        {
            // The preview must never crash the editor or the dialog: if drawing fails, it falls back to text.
            try
            {
                g.ResetClip();
                using var br = new SolidBrush(Theme.Red);
                g.DrawString("Preview draw failed: " + ex.Message, FSmall, br, new RectangleF(14, 200, 612, 90));
            }
            catch { /* ignore */ }
        }
        finally
        {
            g.Restore(state);
        }

        using (var edge = new Pen(Color.FromArgb(72, 78, 92), 1f))
        {
            g.DrawRectangle(edge, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            // A thin border around the padding outside the 4:3 preview canvas, so it does not look like missing rendering.
            if (scale > 0.001f)
                g.DrawRectangle(edge, ox, oy, LogicalWidth * scale, LogicalHeight * scale);
        }
    }

    private static void DrawNoDataScreen(Graphics g)
    {
        using var br = new SolidBrush(Color.FromArgb(60, 66, 80));
        g.FillRectangle(br, 0, 0, LogicalWidth, LogicalHeight);
        DrawText(g, "(No battle to preview)", new RectangleF(40, 200, 560, 30), FBody, Theme.TextDim, StringAlignment.Center);
        DrawText(g, "Fill in enemies / turns on the left and a live battle preview appears here.",
            new RectangleF(40, 234, 560, 24), FTiny, Theme.TextDim, StringAlignment.Center);
    }

    // ------------------------------------------------------------- encounter

    private void DrawEncounter(Graphics g, BattlePreviewData d)
    {
        using (var lg = new LinearGradientBrush(new RectangleF(0, 0, LogicalWidth, LogicalHeight),
                   Color.FromArgb(9, 10, 14), Color.FromArgb(26, 28, 36), 90f))
        {
            g.FillRectangle(lg, 0, 0, LogicalWidth, LogicalHeight);
        }

        DrawHeader(g, d);
        DrawTurnRail(g, d);

        int shown = Math.Min(3, d.Enemies.Count);
        // Enemies are stacked vertically (in-game default x=540, y=160+80*i): Y is mapped roughly onto the preview height, with at least 58px spacing so names and HP bars do not cover each other.
        var cys = new float[shown];
        for (int i = 0; i < shown; i++)
        {
            var e = d.Enemies[i];
            float cy = e.Y >= 0 ? 88f + ((float)e.Y - 160f) * 0.46f : 88f + i * 58f;
            cys[i] = Math.Clamp(cy, 88f, 204f);
        }
        for (int i = 1; i < shown; i++)
        {
            if (cys[i] < cys[i - 1] + 58f) cys[i] = cys[i - 1] + 58f;
        }
        float overflow = shown > 0 ? cys[shown - 1] - 204f : 0f;
        if (overflow > 0f)
        {
            for (int i = 0; i < shown; i++) cys[i] -= overflow;
        }
        if (shown > 0 && cys[0] < 88f)
        {
            for (int i = 0; i < shown; i++) cys[i] = 88f + i * 58f;
        }
        for (int i = 0; i < shown; i++)
        {
            var e = d.Enemies[i];
            float cx = e.X >= 0 ? Math.Clamp((float)e.X, 60f, 610f) : 540f;
            DrawEnemy(g, e, cx, cys[i]);
        }
        if (d.Enemies.Count > 3)
        {
            DrawText(g, "and " + (d.Enemies.Count - 3) + " more enemies not shown (only the first 3 appear in battle)",
                new RectangleF(168, 236, 400, 15), FMicro, Theme.Orange);
        }
        else if (shown == 0)
        {
            DrawText(g, "(No enemies: add them on the Enemies tab on the left)", new RectangleF(168, 200, 400, 18),
                FSmall, Theme.Orange, StringAlignment.Center);
        }

        BattlePreviewTurn? selTurn = d.SelectedTurn >= 0 && d.SelectedTurn < d.Turns.Count
            ? d.Turns[d.SelectedTurn] : null;

        string msg = selTurn?.Message ?? "";
        if (d.Turns.Count == 0)
        {
            DrawText(g, "*(No turns configured yet)", new RectangleF(152, 230, 416, 18), FSmall, Theme.Orange);
        }
        else if (string.IsNullOrWhiteSpace(msg))
        {
            DrawText(g, "*(No hint text for this turn)", new RectangleF(152, 230, 416, 18), FSmall, Theme.TextDim);
        }
        else
        {
            DrawText(g, "* " + msg, new RectangleF(152, 230, 416, 18), FSmall, Theme.Text);
        }

        var box = new RectangleF(150, 252, 420, 168);
        FillRound(g, box, 6, Color.FromArgb(8, 9, 12), BoxBorder, 2.4f);
        DrawBattleBoxContents(g, d, selTurn, box);

        DrawActionButtons(g);
        DrawPartyHp(g, d);
        DrawBadges(g, d);

        if (!string.IsNullOrWhiteSpace(d.Problem)) DrawProblemBadge(g, d.Problem);
        if (!string.IsNullOrWhiteSpace(d.Warning))
        {
            DrawText(g, "⚠ " + d.Warning, new RectangleF(132, 64, 336, 16), FMicro, Theme.Orange);
        }
    }

    private static void DrawHeader(Graphics g, BattlePreviewData d)
    {
        DrawText(g, string.IsNullOrWhiteSpace(d.Id) ? "(ID not set)" : d.Id,
            new RectangleF(14, 7, 116, 19), FBody, Theme.Text);
        string sub = string.IsNullOrWhiteSpace(d.ObjectName) ? d.Name : d.Name + " · " + d.ObjectName;
        DrawText(g, sub, new RectangleF(14, 27, 116, 14), FMicro, Theme.TextDim);

        var mr = new RectangleF(134, 7, 330, 54);
        FillRound(g, mr, 8, Color.FromArgb(27, 29, 37), Theme.Line, 1.2f);
        bool empty = string.IsNullOrWhiteSpace(d.StartMessage);
        DrawText(g, empty ? "(Start message not set: the game falls back to the enemy ACT text or \"...\")" : d.StartMessage,
            new RectangleF(mr.X + 10, mr.Y + 5, mr.Width - 20, mr.Height - 10),
            FSmall, empty ? Theme.TextDim : Theme.Text, StringAlignment.Near, StringAlignment.Center, wrap: true);
    }

    private static void DrawBadges(Graphics g, BattlePreviewData d)
    {
        float right = 628f;
        string kind = string.Equals(d.Kind, "overworld", StringComparison.OrdinalIgnoreCase) ? "Overworld barrage" : "Encounter";
        BadgeRight(g, kind, right, 7, Color.White, Theme.AccentDim, FMicro);
        string trig = string.Equals(d.TriggerMode, "interact", StringComparison.OrdinalIgnoreCase)
            ? "trigger interact (press Z / Enter)" : "trigger auto (on room enter / inside radius)";
        BadgeRight(g, trig, right, 26, Theme.Text, Color.FromArgb(40, 45, 56), FMicro);
        BadgeRight(g, d.Enabled ? "Enabled" : "Disabled", right, 45,
            d.Enabled ? Theme.Green : Theme.Red, Color.FromArgb(40, 45, 56), FMicro);
        if (d.RoundLimit > 0)
        {
            BadgeRight(g, "Round limit " + d.RoundLimit, right, 64, Theme.TextDim, Color.FromArgb(40, 45, 56), FMicro);
        }
    }

    private static void DrawTurnRail(Graphics g, BattlePreviewData d)
    {
        var rail = new RectangleF(10, 86, 132, 158);
        FillRound(g, rail, 6, Color.FromArgb(21, 23, 29), Theme.Line, 1f);
        DrawText(g, "Turns (" + d.Turns.Count + ")", new RectangleF(rail.X + 8, rail.Y + 4, rail.Width - 16, 14),
            FMicro, Theme.TextDim);
        float y = rail.Y + 21;
        int maxRows = 6;
        for (int i = 0; i < d.Turns.Count && i < maxRows; i++)
        {
            var tr = new RectangleF(rail.X + 5, y, rail.Width - 10, 17);
            if (i == d.SelectedTurn) FillRound(g, tr, 3, Theme.AccentDim);
            string count = d.Turns[i].Barrages.Count == 0 ? "no barrages" : d.Turns[i].Barrages.Count + " sets";
            DrawText(g, (i + 1) + " · " + count + " · " + d.Turns[i].Duration + "f",
                new RectangleF(tr.X + 4, tr.Y, tr.Width - 8, tr.Height), FMicro,
                i == d.SelectedTurn ? Color.White : Theme.TextDim);
            y += 18;
        }
        if (d.Turns.Count == 0)
        {
            DrawText(g, "(No turns)", new RectangleF(rail.X + 8, y, rail.Width - 16, 16), FMicro, Theme.Orange);
        }
        else if (d.Turns.Count > maxRows)
        {
            DrawText(g, "… " + (d.Turns.Count - maxRows) + " more turns",
                new RectangleF(rail.X + 8, y, rail.Width - 16, 16), FMicro, Theme.TextDim);
        }

        int totalHp = 0, totalMax = 0;
        foreach (var en in d.Enemies)
        {
            totalHp += Math.Max(0, en.Hp);
            totalMax += Math.Max(1, en.MaxHp);
        }
        DrawText(g, "Enemies " + d.Enemies.Count + " · HP " + totalHp + "/" + totalMax,
            new RectangleF(rail.X + 8, rail.Bottom - 19, rail.Width - 16, 14), FMicro, Theme.TextDim);
    }

    private void DrawEnemy(Graphics g, BattlePreviewEnemy e, float cx, float cy)
    {
        var bmp = ResolveSprite(string.IsNullOrWhiteSpace(e.Sprite) ? e.Object : e.Sprite, e.Object);
        var art = new RectangleF(cx - 27, cy - 27, 54, 54);
        if (bmp != null)
        {
            DrawSpriteFit(g, bmp, art);
        }
        else
        {
            var r = new RectangleF(cx - 24, cy - 24, 48, 48);
            FillRound(g, r, 7, Color.FromArgb(118, 52, 56), Color.FromArgb(196, 88, 94), 1.6f);
            string initial = string.IsNullOrWhiteSpace(e.Name) ? "?" : e.Name.Substring(0, 1).ToUpperInvariant();
            DrawText(g, initial, new RectangleF(r.X, r.Y + 2, r.Width, r.Height - 14), FBody, Color.White,
                StringAlignment.Center);
            DrawText(g, "No sprite", new RectangleF(r.X, r.Bottom - 13, r.Width, 11), FMicro,
                Color.FromArgb(255, 220, 220), StringAlignment.Center);
        }

        // Name / state / HP bar / value: a compact 3-line block (about 50px in total), right-aligned to the left of the sprite, so three enemies never overlap.
        float lx = Math.Max(8f, cx - 218f);
        float nameY = cy - 30f;
        DrawText(g, string.IsNullOrWhiteSpace(e.Name) ? e.Object : e.Name,
            new RectangleF(lx, nameY, 152, 15), FSmall, Theme.Text, StringAlignment.Far);
        if (!string.IsNullOrWhiteSpace(e.Status))
        {
            DrawText(g, e.Status, new RectangleF(lx, nameY + 14, 152, 12), FMicro, Theme.Orange, StringAlignment.Far);
        }
        var hp = new RectangleF(lx, cy - 3, 152, 9);
        FillRound(g, hp, 4, Color.FromArgb(58, 21, 25));
        float ratio = e.MaxHp <= 0 ? 0f : Math.Clamp(e.Hp / (float)e.MaxHp, 0f, 1f);
        if (ratio > 0)
        {
            FillRound(g, new RectangleF(hp.X, hp.Y, Math.Max(3f, hp.Width * ratio), hp.Height), 4,
                ratio > 0.5f ? Theme.Green : ratio > 0.25f ? Theme.Orange : Theme.Red);
        }
        DrawText(g, "HP " + e.Hp + "/" + e.MaxHp + "   AT " + e.At + "   DF " + e.Df,
            new RectangleF(lx, cy + 9, 152, 12), FMicro, Theme.TextDim, StringAlignment.Far);
    }

    private void DrawBattleBoxContents(Graphics g, BattlePreviewData d, BattlePreviewTurn? turn, RectangleF box)
    {
        if (string.IsNullOrWhiteSpace(turn?.Message) == false)
        {
            // The turn text is already above the box, so keep the inside of the box clean.
        }

        if (turn != null && turn.Barrages.Count > 0)
        {
            // "Visual barrage design": draws the shape for each type inside the battle box (overlaying every barrage group of the whole turn),
            // instead of squashing each group into a row of small dots — the position/count/delay of each group makes the ordering obvious at a glance.
            // The shapes are only a schematic of the common groupings (the real meaning of a type is decided by obj_dbulletcontroller in the target chapter, see "vanilla barrage info...").
            for (int gi = 0; gi < turn.Barrages.Count; gi++)
            {
                DrawBarrageGroup(g, turn.Barrages[gi], box, gi);
            }
            // Legend: type / count / damage / delay (at most 6 groups, so the box is not filled up)
            float ly = box.Y + 5;
            int shown = 0;
            for (int gi = 0; gi < turn.Barrages.Count && shown < 6; gi++, shown++)
            {
                var b = turn.Barrages[gi];
                string line = $"type {b.Type} ×{b.Count}"
                    + (b.Damage > 0 ? $"  dmg {(int)Math.Round(b.Damage)}" : "")
                    + (b.Delay > 0 ? $"  delay {b.Delay}f" : "");
                DrawText(g, line, new RectangleF(box.X + 10, ly, 190, 14), FMicro, BulletColor(b.Type));
                ly += 13;
            }
            if (turn.Barrages.Count > shown)
            {
                DrawText(g, $"… {turn.Barrages.Count - shown} more",
                    new RectangleF(box.X + 10, ly, 190, 14), FMicro, Theme.TextDim);
            }
        }
        else if (turn != null)
        {
            DrawText(g, "No barrages this turn: the red soul can move freely inside the box",
                new RectangleF(box.X + 12, box.Y + 26, box.Width - 24, 18), FSmall, Theme.TextDim,
                StringAlignment.Center);
        }
        else
        {
            DrawText(g, "(No turn to preview yet)", new RectangleF(box.X + 12, box.Y + 26, box.Width - 24, 18),
                FSmall, Theme.TextDim, StringAlignment.Center);
        }

        DrawHeart(g, box.X + box.Width / 2f, box.Bottom - 24f, 15f);

        if (turn != null)
        {
            DrawText(g, turn.Duration + " frames ≈ " + (turn.Duration / 60.0).ToString("0.0") + " s",
                new RectangleF(box.Right - 156, box.Y + 4, 144, 14), FMicro, Theme.TextDim, StringAlignment.Far);
        }
    }

    /// <summary>Draws one barrage group into the battle box as a schematic of its type's common grouping (ring / top and bottom edges / radial / side walls).</summary>
    private static void DrawBarrageGroup(Graphics g, BattlePreviewBarrage b, RectangleF box, int gi)
    {
        int cnt = Math.Clamp(b.Count, 1, 24);
        Color core = BulletColor(b.Type);
        Color col = Color.FromArgb(b.Delay > 0 ? 150 : 230, core);
        float cx = box.X + box.Width / 2f;
        float cy = box.Y + box.Height / 2f + 10f;
        float rx = Math.Min(box.Width * 0.42f, 150f);
        float ry = Math.Min(box.Height * 0.36f, 88f);
        int shape = ((b.Type % 4) + 4) % 4;
        using var br = new SolidBrush(col);
        using var pen = new Pen(Color.FromArgb(90, core), 1f);
        for (int i = 0; i < cnt; i++)
        {
            float x, y;
            switch (shape)
            {
                case 0: // Ring: one circle around the SOUL (type 0 is the most common)
                {
                    double ang = Math.PI * 2 * i / cnt + gi * 0.35;
                    x = cx + (float)Math.Cos(ang) * rx;
                    y = cy + (float)Math.Sin(ang) * ry;
                    break;
                }
                case 1: // Top and bottom edges: one horizontal row, split half and half between the top and bottom
                {
                    float t = cnt == 1 ? 0.5f : i / (float)(cnt - 1);
                    x = box.X + 26 + t * (box.Width - 52);
                    y = i % 2 == 0 ? box.Y + 18 : box.Bottom - 30;
                    break;
                }
                case 2: // Radial: spreads outwards from the centre
                {
                    double ang = Math.PI * 2 * i / cnt;
                    float d = 34f + (i % 3) * 22f;
                    x = cx + (float)Math.Cos(ang) * d;
                    y = cy + (float)Math.Sin(ang) * d;
                    break;
                }
                default: // Side walls: columns advancing from the left and right sides
                {
                    int col2 = i % 2;
                    x = col2 == 0 ? box.X + 22 : box.Right - 22;
                    y = box.Y + 22 + (i / 2) * Math.Max(12f, (box.Height - 44) / Math.Max(1, (cnt + 1) / 2));
                    y = Math.Min(y, box.Bottom - 24);
                    break;
                }
            }
            if (x < box.X + 6 || x > box.Right - 6 || y < box.Y + 4 || y > box.Bottom - 4) continue;
            g.FillEllipse(br, x - 5, y - 5, 10, 10);
            if (b.Damage > 0) g.DrawEllipse(pen, x - 7, y - 7, 14, 14);
        }
    }

    private static Color BulletColor(int type) => (type & 0x7) switch
    {
        0 => BulletWhite,
        1 => BulletBlue,
        2 => BulletOrange,
        3 => BulletGreen,
        4 => BulletPurple,
        5 => Theme.Orange,
        6 => Theme.Accent,
        _ => Theme.Red,
    };

    private static void DrawHeart(Graphics g, float cx, float cy, float size)
    {
        using var br = new SolidBrush(Color.FromArgb(255, 58, 68));
        float s = size;
        g.FillEllipse(br, cx - s * 0.52f, cy - s * 0.46f, s * 0.56f, s * 0.56f);
        g.FillEllipse(br, cx - s * 0.04f, cy - s * 0.46f, s * 0.56f, s * 0.56f);
        g.FillPolygon(br, new[]
        {
            new PointF(cx - s * 0.50f, cy - s * 0.12f),
            new PointF(cx + s * 0.50f, cy - s * 0.12f),
            new PointF(cx, cy + s * 0.55f),
        });
    }

    private static void DrawActionButtons(Graphics g)
    {
        string[] labels = { "FIGHT", "ACT", "ITEM", "SPARE" };
        for (int i = 0; i < labels.Length; i++)
        {
            var r = new RectangleF(18 + i * 82, 428, 74, 42);
            bool active = i == 0;
            FillRound(g, r, 7,
                active ? Color.FromArgb(48, 66, 100) : Color.FromArgb(29, 32, 40),
                active ? Theme.Accent : Theme.Line, active ? 1.8f : 1.1f);
            DrawText(g, labels[i], r, FSmall, active ? Color.White : Theme.Text, StringAlignment.Center);
        }
    }

    private static void DrawPartyHp(Graphics g, BattlePreviewData d)
    {
        var members = d.Party.Count > 0
            ? d.Party
            : new List<BattlePreviewPartyMember> { new() { Name = "Hero", Hp = 100, MaxHp = 100 } };
        int n = Math.Min(3, members.Count);
        for (int i = 0; i < n; i++)
        {
            var m = members[i];
            float y = 420 + i * 20;
            DrawText(g, m.Name, new RectangleF(358, y, 58, 17), FSmall, Theme.Text);
            var bar = new RectangleF(418, y + 4, 118, 10);
            FillRound(g, bar, 5, Color.FromArgb(46, 30, 33));
            float ratio = m.MaxHp <= 0 ? 0f : Math.Clamp(m.Hp / (float)m.MaxHp, 0f, 1f);
            if (ratio > 0)
            {
                FillRound(g, new RectangleF(bar.X, bar.Y, Math.Max(3f, bar.Width * ratio), bar.Height), 5,
                    ratio > 0.5f ? Theme.Green : ratio > 0.25f ? Theme.Orange : Theme.Red);
            }
            DrawText(g, m.Hp + "/" + m.MaxHp, new RectangleF(540, y, 82, 17), FMicro, Theme.TextDim,
                StringAlignment.Far);
        }
        if (d.Party.Count == 0)
        {
            DrawText(g, "Party HP preview defaults to 100/100", new RectangleF(358, 420 + n * 20, 264, 13),
                FMicro, Theme.TextDim);
        }
    }

    private static void DrawProblemBadge(Graphics g, string problem)
    {
        var r = new RectangleF(168, 296, 384, 54);
        FillRound(g, r, 6, Color.FromArgb(72, 28, 30), Theme.Red, 1.4f);
        DrawText(g, problem, new RectangleF(r.X + 12, r.Y + 6, r.Width - 24, r.Height - 12),
            FSmall, Color.FromArgb(255, 220, 220), StringAlignment.Center, StringAlignment.Center, wrap: true);
    }

    // ------------------------------------------------------------- overworld

    private void DrawOverworld(Graphics g, BattlePreviewData d)
    {
        using (var lg = new LinearGradientBrush(new RectangleF(0, 0, LogicalWidth, LogicalHeight),
                   Color.FromArgb(11, 14, 21), Color.FromArgb(23, 27, 38), 90f))
        {
            g.FillRectangle(lg, 0, 0, LogicalWidth, LogicalHeight);
        }

        var map = new RectangleF(8, 8, 624, 464);
        FillRound(g, map, 8, Color.FromArgb(15, 18, 25), Theme.Line, 1.2f);
        using (var grid = new Pen(Color.FromArgb(30, 35, 45), 1f))
        {
            for (float x = map.X + 16; x < map.Right; x += 32) g.DrawLine(grid, x, map.Y + 2, x, map.Bottom - 2);
            for (float y = map.Y + 16; y < map.Bottom; y += 32) g.DrawLine(grid, map.X + 2, y, map.Right - 2, y);
        }

        var ow = d.Overworld;
        DrawText(g, "Overworld barrage mode" + (string.IsNullOrWhiteSpace(d.Name) ? "" : " · " + d.Name),
            new RectangleF(20, 14, 340, 18), FBody, Theme.Text);
        DrawText(g, "Duration " + ow.Duration + " frames ≈ " + (ow.Duration / 60.0).ToString("0.0") +
                   " s   ·   contact damage " + ow.Damage + "   ·   enemy radius " + ow.Radius,
            new RectangleF(20, 34, 430, 15), FMicro, Theme.TextDim);

        float listY = map.Bottom - 24 - Math.Min(4, ow.Patterns.Count) * 18;
        DrawText(g, "Barrage patterns (" + ow.Patterns.Count + ")", new RectangleF(20, listY - 18, 240, 14),
            FMicro, Theme.TextDim);
        if (ow.Patterns.Count == 0)
        {
            DrawText(g, "(No barrage patterns configured: no barrages will spawn in battle)", new RectangleF(20, listY, 330, 16),
                FMicro, Theme.Orange);
        }
        else
        {
            for (int i = 0; i < ow.Patterns.Count && i < 4; i++)
            {
                var p = ow.Patterns[i];
                DrawText(g, (i + 1) + ". " + p.Kind + "   ×" + p.Count + " / " + p.Interval + " frames / damage " + p.Damage,
                    new RectangleF(20, listY + i * 18, 330, 16), FMicro, Theme.Text);
            }
        }

        var player = new PointF(96, 264);
        var enemy = new PointF(492, 240);
        DrawPlayerMarker(g, player);
        DrawOverworldEnemy(g, d, enemy);

        for (int i = 0; i < ow.Patterns.Count; i++)
        {
            DrawBulletPattern(g, ow.Patterns[i], i, enemy, player, map);
        }

        DrawBadges(g, d);
        if (!string.IsNullOrWhiteSpace(d.Problem)) DrawProblemBadge(g, d.Problem);
        if (!string.IsNullOrWhiteSpace(d.Warning))
        {
            DrawText(g, "⚠ " + d.Warning, new RectangleF(20, 52, 430, 15), FMicro, Theme.Orange);
        }
    }

    private static void DrawPlayerMarker(Graphics g, PointF p)
    {
        var body = new RectangleF(p.X - 12, p.Y - 16, 24, 32);
        FillRound(g, body, 4, Color.FromArgb(240, 242, 248), Color.FromArgb(160, 168, 184), 1.2f);
        DrawHeart(g, p.X, p.Y + 2, 13f);
        DrawText(g, "Player", new RectangleF(p.X - 30, p.Y + 20, 60, 14), FMicro, Theme.TextDim,
            StringAlignment.Center);
    }

    private void DrawOverworldEnemy(Graphics g, BattlePreviewData d, PointF p)
    {
        var ow = d.Overworld;
        var bmp = ResolveSprite(ow.Sprite, "");
        var art = new RectangleF(p.X - 46, p.Y - 46, 92, 92);
        if (bmp != null)
        {
            DrawSpriteFit(g, bmp, art);
        }
        else
        {
            var r = new RectangleF(p.X - 30, p.Y - 30, 60, 60);
            FillRound(g, r, 8, Color.FromArgb(118, 52, 56), Color.FromArgb(196, 88, 94), 1.6f);
            DrawText(g, "Enemy", new RectangleF(r.X, r.Y + 20, r.Width, 18), FSmall, Color.White,
                StringAlignment.Center);
        }

        float radius = Math.Max(12, ow.Radius);
        using (var pen = new Pen(Color.FromArgb(180, 255, 120, 120), 1.6f))
        {
            pen.DashStyle = DashStyle.Dash;
            g.DrawEllipse(pen, p.X - radius, p.Y - radius, radius * 2, radius * 2);
        }
        DrawText(g, "Contact damage " + ow.Damage + " · radius " + ow.Radius,
            new RectangleF(p.X - 100, p.Y + 52, 200, 14), FMicro, Color.FromArgb(255, 180, 180),
            StringAlignment.Center);
        DrawText(g, string.IsNullOrWhiteSpace(ow.Sprite) ? "(overworld enemy sprite not set)" : ow.Sprite,
            new RectangleF(p.X - 100, p.Y - 66, 200, 14), FMicro, Theme.TextDim, StringAlignment.Center);
    }

    private static void DrawBulletPattern(Graphics g, BattlePreviewPattern p, int index, PointF enemy,
        PointF player, RectangleF map)
    {
        var col = index switch
        {
            0 => BulletBlue,
            1 => BulletOrange,
            2 => BulletGreen,
            _ => BulletPurple,
        };
        using var br = new SolidBrush(col);
        string kind = (p.Kind ?? "").Trim().ToLowerInvariant();
        int count = Math.Clamp(p.Count, 1, 8);
        switch (kind)
        {
            case "rain":
                for (int i = 0; i < count * 3; i++)
                {
                    float x = map.X + 30 + ((i * 97 + index * 53) % Math.Max(40, (int)(map.Width - 60)));
                    float y = map.Y + 50 + ((i * 71 + index * 37) % Math.Max(40, (int)(map.Height - 140)));
                    g.FillEllipse(br, x - 4, y - 4, 8, 8);
                }
                break;
            case "ring":
                for (int i = 0; i < count * 3; i++)
                {
                    double ang = Math.PI * 2 * i / (count * 3) + index * 0.7;
                    float rad = 58 + (i % 2) * 20;
                    g.FillEllipse(br, enemy.X + (float)Math.Cos(ang) * rad - 4,
                        enemy.Y + (float)Math.Sin(ang) * rad - 4, 8, 8);
                }
                break;
            case "aim":
                for (int i = 0; i < count * 4; i++)
                {
                    float t = i / (float)Math.Max(1, count * 4);
                    float x = enemy.X + (player.X - enemy.X) * t;
                    float y = enemy.Y + (player.Y - enemy.Y) * t;
                    g.FillEllipse(br, x - 4, y - 4, 8, 8);
                }
                break;
            case "wall":
                for (int i = 0; i < count * 4; i++)
                {
                    float x = (i % 2 == 0) ? map.X + 10 : map.Right - 10;
                    float y = enemy.Y - 110 + i * 18;
                    if (y > map.Y + 10 && y < map.Bottom - 10) g.FillEllipse(br, x - 4, y - 4, 8, 8);
                }
                break;
            default:
                for (int i = 0; i < count * 2; i++)
                {
                    float x = map.X + 40 + ((i * 113 + index * 41) % Math.Max(40, (int)(map.Width - 80)));
                    float y = map.Y + 40 + ((i * 61 + index * 29) % Math.Max(40, (int)(map.Height - 120)));
                    g.FillEllipse(br, x - 4, y - 4, 8, 8);
                }
                break;
        }
    }

    // ------------------------------------------------------------- sprites

    /// <summary>Resolves a sprite by sprite name / object name and takes frame 0; the result is cached and the bitmap belongs to GameData (never disposed).</summary>
    private Bitmap? ResolveSprite(string spriteName, string objectName)
    {
        string key = spriteName + "|" + objectName;
        if (_spriteCache.TryGetValue(key, out var cached)) return cached;

        var gd = Game;
        Bitmap? bmp = null;
        if (gd != null)
        {
            try
            {
                var spr = FindSprite(gd, spriteName);
                if (spr == null && !string.IsNullOrWhiteSpace(objectName))
                {
                    var obj = gd.GameObjects.FirstOrDefault(o =>
                        string.Equals(GameData.Name(o.Name), objectName.Trim(), StringComparison.OrdinalIgnoreCase));
                    spr = obj?.Sprite;
                }
                if (spr != null) bmp = gd.Frame(spr, 0);
            }
            catch
            {
                bmp = null;
            }
        }
        _spriteCache[key] = bmp;
        return bmp;
    }

    private UndertaleSprite? FindSprite(GameData gd, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string key = name.Trim();
        if (_spriteIndex.TryGetValue(key, out var hit)) return hit;
        UndertaleSprite? spr = gd.Sprites.FirstOrDefault(s =>
            string.Equals(GameData.Name(s.Name), key, StringComparison.OrdinalIgnoreCase));
        _spriteIndex[key] = spr;
        return spr;
    }

    private static void DrawSpriteFit(Graphics g, Bitmap bmp, RectangleF box)
    {
        if (bmp.Width <= 0 || bmp.Height <= 0) return;
        float s = Math.Min(box.Width / bmp.Width, box.Height / bmp.Height);
        float w = bmp.Width * s, h = bmp.Height * s;
        var r = new RectangleF(box.X + (box.Width - w) / 2f, box.Y + (box.Height - h) / 2f, w, h);
        var old = g.InterpolationMode;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImage(bmp, r);
        g.InterpolationMode = old;
    }

    // ------------------------------------------------------------- primitives

    private static GraphicsPath RoundPath(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Max(0, Math.Min(radius * 2f, Math.Min(r.Width, r.Height)));
        if (d <= 0.2f)
        {
            path.AddRectangle(r);
            return path;
        }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static void FillRound(Graphics g, RectangleF r, float radius, Color fill)
        => FillRound(g, r, radius, fill, null, 0f);

    private static void FillRound(Graphics g, RectangleF r, float radius, Color fill, Color? border, float borderWidth)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        using var path = RoundPath(r, radius);
        using var br = new SolidBrush(fill);
        g.FillPath(br, path);
        if (border.HasValue && borderWidth > 0)
        {
            using var pen = new Pen(border.Value, borderWidth);
            g.DrawPath(pen, path);
        }
    }

    private static void DrawText(Graphics g, string? text, RectangleF r, Font font, Color color,
        StringAlignment align = StringAlignment.Near, StringAlignment lineAlign = StringAlignment.Center,
        bool wrap = false)
    {
        if (string.IsNullOrEmpty(text) || r.Width <= 0 || r.Height <= 0) return;
        using var br = new SolidBrush(color);
        using var sf = new StringFormat
        {
            Alignment = align,
            LineAlignment = lineAlign,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = wrap ? 0 : StringFormatFlags.NoWrap,
        };
        g.DrawString(text, font, br, r, sf);
    }

    private static void BadgeRight(Graphics g, string text, float right, float y, Color fg, Color bg, Font font)
    {
        var size = g.MeasureString(text, font, 4096, StringFormat.GenericTypographic);
        float w = size.Width + 14f, h = size.Height + 4f;
        var r = new RectangleF(right - w, y, w, h);
        FillRound(g, r, h / 2f, bg);
        DrawText(g, text, r, font, fg, StringAlignment.Center);
    }
}
