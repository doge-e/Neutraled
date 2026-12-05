namespace NtlMapEdit;

/// <summary>
/// Read-only, static dialogue preview. It renders the text and shows the control codes in visible form, but it
/// deliberately does NOT evaluate conditions or flags and it never writes to the project: the orange banner says
/// so, and the only button closes the window. A real in-game preview needs the game; this one is for checking
/// wording, line breaks and codes before saving.
/// </summary>
internal sealed class DialoguePreviewDialog : Form
{
    public DialoguePreviewDialog(string key, string objectName, string eventName, string speaker,
        string condition, string flags, string faceInfo, Image? face, string effectiveText, bool fromOverride)
    {
        Text = "Static dialogue preview — " + key;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(820, 640);
        MinimumSize = new Size(640, 480);
        BackColor = Theme.Bg1;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        MinimizeBox = false;
        Theme.HideConsole();
        Theme.EnableDarkTitleBar(this);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 0,
            Padding = new Padding(12, 10, 12, 10),
            BackColor = Theme.Bg1,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var banner = new Label
        {
            Dock = DockStyle.Fill,
            Height = 54,
            Text = "STATIC PREVIEW — conditions and flags are NOT evaluated.\n"
                 + "Nothing is saved: this window only shows the wording, the line breaks and the control codes.",
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(10, 0, 10, 0),
            BackColor = Theme.Bg2,
            ForeColor = Theme.Orange,
            Font = Theme.UI(9f, FontStyle.Bold),
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        root.Controls.Add(banner, 0, root.RowCount++);

        var head = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.Bg1 };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 118));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var faceBox = new PictureBox
        {
            Dock = DockStyle.Fill,
            Width = 110,
            Height = 110,
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Theme.Bg2,
            BorderStyle = BorderStyle.FixedSingle,
            Image = face,
        };
        head.RowStyles.Add(new RowStyle(SizeType.Absolute, 118));
        head.Controls.Add(faceBox, 0, 0);

        var headText = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Theme.Bg1 };
        var speakerLabel = new Label
        {
            Dock = DockStyle.Fill,
            Text = string.IsNullOrEmpty(speaker) ? "Speaker: (unknown)" : "Speaker: " + speaker,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = Theme.UI(11f, FontStyle.Bold),
        };
        Theme.StyleLabel(speakerLabel, Theme.Text);
        var keyLabel = new Label
        {
            Dock = DockStyle.Fill,
            Text = "lang key: " + key + "   ·   " + objectName + " · " + eventName,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        Theme.StyleLabel(keyLabel, Theme.TextDim);
        var condLabel = new Label
        {
            Dock = DockStyle.Fill,
            Text = "Condition: " + (string.IsNullOrEmpty(condition) ? "(unconditional)" : condition)
                 + "\nFlags: " + (string.IsNullOrEmpty(flags) ? "—" : flags),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        Theme.StyleLabel(condLabel, Theme.TextDim);
        var faceLabel = new Label
        {
            Dock = DockStyle.Fill,
            Text = "Face: " + (string.IsNullOrEmpty(faceInfo) ? "none" : faceInfo)
                 + (fromOverride ? "   ·   source: override text" : "   ·   source: vanilla text"),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        Theme.StyleLabel(faceLabel, Theme.TextDim);
        headText.RowStyles.Add(new RowStyle(SizeType.Percent, 30));
        headText.RowStyles.Add(new RowStyle(SizeType.Percent, 22));
        headText.RowStyles.Add(new RowStyle(SizeType.Percent, 30));
        headText.RowStyles.Add(new RowStyle(SizeType.Percent, 18));
        headText.Controls.Add(speakerLabel, 0, 0);
        headText.Controls.Add(keyLabel, 0, 1);
        headText.Controls.Add(condLabel, 0, 2);
        headText.Controls.Add(faceLabel, 0, 3);
        head.Controls.Add(headText, 1, 0);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 122));
        root.Controls.Add(head, 0, root.RowCount++);

        var renderedTitle = new Label { Text = "What the player would read (static render)", Dock = DockStyle.Fill, Height = 20 };
        Theme.StyleLabel(renderedTitle, Theme.Text);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        root.Controls.Add(renderedTitle, 0, root.RowCount++);

        var rendered = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Bg2,
            ForeColor = Theme.Text,
            Font = Theme.UI(11f),
            Text = VanillaText.Render(effectiveText),
            DetectUrls = false,
            ScrollBars = RichTextBoxScrollBars.Vertical,
        };
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
        root.Controls.Add(rendered, 0, root.RowCount++);

        var rawTitle = new Label
        {
            Text = "Raw text with control codes shown ([C2] = control code, ampersand = line break, pipe = gap, [page] = page break)",
            Dock = DockStyle.Fill,
            Height = 20,
        };
        Theme.StyleLabel(rawTitle, Theme.TextDim);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        root.Controls.Add(rawTitle, 0, root.RowCount++);

        var raw = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Theme.Bg1,
            ForeColor = Theme.Text,
            Font = Theme.UI(9.5f),
            Text = DialogueControlCodes.Visible(effectiveText),
        };
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 34));
        root.Controls.Add(raw, 0, root.RowCount++);

        var codes = new Label
        {
            Dock = DockStyle.Fill,
            Text = "Control codes: " + (DialogueControlCodes.CodesSummary(effectiveText) is { Length: > 0 } s ? s : "none")
                 + "   ·   page break: " + (DialogueControlCodes.HasPageBreak(effectiveText) ? "yes (cannot be saved)" : "no"),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        Theme.StyleLabel(codes, Theme.TextDim);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        root.Controls.Add(codes, 0, root.RowCount++);

        var bottom = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            BackColor = Theme.Bg1,
            Padding = new Padding(0, 6, 0, 0),
        };
        var close = new Button { Text = "Close", Width = 88, Height = 28, DialogResult = DialogResult.OK };
        Theme.StyleButton(close, true);
        bottom.Controls.Add(close);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        root.Controls.Add(bottom, 0, root.RowCount++);

        Controls.Add(root);
        AcceptButton = close;
        CancelButton = close;
    }
}
