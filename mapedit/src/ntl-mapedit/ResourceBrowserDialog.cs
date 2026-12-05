using System.Drawing;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Read-only browser over every resource family the loader parsed (rooms, objects, sprites,
/// backgrounds, fonts, sounds, scripts/code, shaders, sequences, timelines, texture pages, paths).
/// It never edits or saves anything: it exists so custom/rare resources are inspectable instead
/// of silently invisible, and so authors can copy exact values out. Data comes from
/// <see cref="ResourceCatalog"/> (same implementation the CLI self-check uses).
/// </summary>
internal sealed class ResourceBrowserDialog : Form
{
    private readonly GameData _gd;
    private readonly TreeView _tree = new();
    private readonly ListView _list = new();
    private readonly TextBox _detail = new();
    private readonly Label _summary = new();
    private readonly Dictionary<string, List<ResourceCatalog.Entry>> _cache = new();
    private List<ResourceCatalog.Entry> _rows = new();
    private string _currentKey = "";
    // Built once per dialog, off the UI thread when possible (see the Shown handler): on chapter 4/5 the
    // one-shot reference index costs ~1-2 s, which used to freeze the dialog on the first objects/sprites click.
    private readonly Lazy<ResourceUsage.Report> _usage;

    // Resource workbench (task: Creator Studio MVP): a read-only side panel with a frame strip and the
    // references we can actually prove. The index below memoises the two-hop sprite -> object -> room walk.
    private readonly ResourceWorkbenchIndex _index;
    private readonly Action<string>? _openRoom;
    private readonly Action<string>? _findDialogue;
    private readonly TableLayoutPanel _side = new();
    private readonly SpritePreviewControl _preview = new();
    private readonly PictureBox _roomThumb = new();
    private readonly TableLayoutPanel _frameBar = new();
    private readonly Label _frameLabel = new();
    private readonly Label _frameInfo = new();
    private readonly Button _prevFrame = new();
    private readonly Button _nextFrame = new();
    private readonly Button _playPause = new();
    private readonly ComboBox _playMode = new();
    private readonly NumericUpDown _frameMs = new();
    private bool _syncAnimation;
    private readonly RoomThumbnailCache _thumbs;
    private readonly Label _refsTitle = new();
    private readonly ListBox _refs = new();
    private readonly List<string?> _refTags = new();
    private readonly Button _findDialogueButton = new();
    // Task 58: GML scanning is on demand and runs off the UI thread; the button doubles as its status line.
    private readonly Button _scanGmlButton = new();
    // Task 66: multi-hop dependency trace, also off the UI thread; the run id drops stale answers.
    private readonly Button _traceButton = new();
    private readonly Label _coverage = new();
    private int _traceRun;
    private UndertaleSprite? _currentSprite;
    private string? _selectedObjectName;
    private bool _gmlScanning;

    public ResourceBrowserDialog(GameData gd) : this(gd, null, null) { }

    /// <param name="openRoom">Optional: jump to a room by name (the editor closes this dialog and navigates).</param>
    /// <param name="findDialogue">Optional: open the dialogue text search pre-filled with an object name.</param>
    public ResourceBrowserDialog(GameData gd, Action<string>? openRoom, Action<string>? findDialogue)
    {
        _gd = gd;
        _index = new ResourceWorkbenchIndex(gd.Data);
        _thumbs = new RoomThumbnailCache(gd);
        _openRoom = openRoom;
        _findDialogue = findDialogue;
        _usage = new Lazy<ResourceUsage.Report>(() => ResourceUsage.Build(gd.Data));
        // The file name makes this string dynamic, so it cannot be a whole-string translation: the fixed
        // part goes through T() and the path stays verbatim.
        Text = MerLang.T("Resource Browser (read-only)") + " — " + Path.GetFileName(gd.SourcePath);
        FormBorderStyle = FormBorderStyle.SizableToolWindow;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        // Logical size, not pixels: at 125-150% scaling 1280 wide overflows a 1700px screen and the
        // fixed workbench column gets clipped, so keep the window inside a normal laptop desktop.
        ClientSize = new Size(1000, 600);
        MinimumSize = new Size(820, 500);
        BackColor = Theme.Bg1;
        ForeColor = Theme.Text;
        Font = Theme.UI(9f);
        KeyPreview = true;

        _tree.Dock = DockStyle.Fill;
        _tree.BackColor = Theme.Bg0;
        _tree.ForeColor = Theme.Text;
        _tree.BorderStyle = BorderStyle.None;
        _tree.HideSelection = false;
        _tree.ItemHeight = 22;
        _tree.AfterSelect += (s, e) => LoadCategory();
        PopulateTree();

        _list.Dock = DockStyle.Fill;
        _list.View = View.Details;
        _list.VirtualMode = true;
        _list.FullRowSelect = true;
        _list.GridLines = false;
        _list.BorderStyle = BorderStyle.None;
        _list.BackColor = Theme.Bg0;
        _list.ForeColor = Theme.Text;
        _list.Columns.Add(MerLang.T("Name"), 320);
        _list.Columns.Add(MerLang.T("Summary"), 560);
        _list.RetrieveVirtualItem += RetrieveItem;
        _list.SelectedIndexChanged += (s, e) => ShowDetail();
        _list.MultiSelect = false;

        _detail.Dock = DockStyle.Bottom;
        _detail.Height = 150;
        _detail.Multiline = true;
        _detail.ReadOnly = true;
        _detail.ScrollBars = ScrollBars.Vertical;
        _detail.BackColor = Theme.Bg0;
        _detail.ForeColor = Theme.TextDim;
        _detail.BorderStyle = BorderStyle.None;
        _detail.Font = Theme.UI(9f);
        _detail.Text = MerLang.T("Select a category on the left to browse its resources; this window is read-only and never writes data.win.");

        _summary.Dock = DockStyle.Bottom;
        _summary.Height = 28;
        _summary.TextAlign = ContentAlignment.MiddleLeft;
        _summary.Padding = new Padding(10, 0, 0, 0);
        Theme.StyleLabel(_summary, Theme.TextDim);

        BuildSidePanel();

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            FixedPanel = FixedPanel.Panel1,
            BackColor = Theme.Line,
        };
        split.Panel1.BackColor = Theme.Bg1;
        split.Panel2.BackColor = Theme.Bg1;
        split.Panel1.Controls.Add(_tree);

        // The list/detail pair keeps its old layout; the workbench panel is a fixed-width third column so
        // browsing categories never squeezes the frame strip away.
        var right = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            FixedPanel = FixedPanel.Panel2,
            BackColor = Theme.Line,
        };
        right.Panel1.BackColor = Theme.Bg1;
        right.Panel2.BackColor = Theme.Bg1;
        right.Panel1.Controls.Add(_list);
        right.Panel1.Controls.Add(_detail);
        right.Panel2.Controls.Add(_side);
        split.Panel2.Controls.Add(right);

        var buttons = new Panel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(10, 8, 10, 8), BackColor = Theme.Bg1 };
        var close = new Button { Text = MerLang.T("Close"), Dock = DockStyle.Right, Width = 96, DialogResult = DialogResult.Cancel };
        Theme.StyleButton(close, true);
        buttons.Controls.Add(close);

        Controls.Add(split);
        Controls.Add(buttons);
        Controls.Add(_summary);
        CancelButton = close;

        Shown += (s, e) =>
        {
            // SplitterDistance can only be applied once the containers have their real width: at
            // construction time they are still 150 px wide, and asking for a wider splitter then throws
            // "SplitterDistance must be between Panel1MinSize and Width - Panel2MinSize".
            try { split.SplitterDistance = Math.Max(160, Math.Min(230, split.Width - 320)); } catch (InvalidOperationException) { }
            try
            {
                right.Panel1MinSize = 240;
                right.Panel2MinSize = 240;
                right.SplitterDistance = Math.Max(260, right.Width - 300);
            }
            catch (InvalidOperationException) { }
            Theme.EnableDarkTitleBar(this);
            // Warm the reference index in the background while the user browses categories; the read is
            // read-only and loads no textures. If the build throws, Lazy caches the exception and the UI
            // thread sees it on first use, exactly as it would have without the warm-up.
            _ = Task.Run(() => { try { _ = _usage.Value; } catch { } });
        };
    }

    private void BuildSidePanel()
    {
        _side.Dock = DockStyle.Fill;
        _side.ColumnCount = 1;
        _side.RowCount = 7;
        _side.BackColor = Theme.Bg1;
        _side.Padding = new Padding(8);
        _side.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _side.RowStyles.Add(new RowStyle(SizeType.Absolute, 170)); // sprite frame or room thumbnail
        _side.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));  // frame buttons + mode/speed + current frame/page
        _side.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));  // references title
        _side.RowStyles.Add(new RowStyle(SizeType.Percent, 100));  // references list
        _side.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));  // find dialogue / GML scan
        _side.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));  // dependency trace
        _side.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));  // coverage note

        // Two views share the top cell; only one is visible at a time. The room thumbnail is a normal
        // PictureBox, not the editor canvas, so the workbench never re-implements room editing.
        _preview.Dock = DockStyle.Fill;
        _preview.IntervalMs = 120;
        _preview.FrameChanged += UpdateFrameUi;
        _side.Controls.Add(_preview, 0, 0);

        _roomThumb.Dock = DockStyle.Fill;
        _roomThumb.Visible = false;
        _roomThumb.BackColor = Theme.Bg0;
        _roomThumb.SizeMode = PictureBoxSizeMode.Zoom;
        _side.Controls.Add(_roomThumb, 0, 0);

        BuildFrameBar();
        _side.Controls.Add(_frameBar, 0, 1);

        _refsTitle.Dock = DockStyle.Fill;
        _refsTitle.TextAlign = ContentAlignment.MiddleLeft;
        _refsTitle.Text = MerLang.T("References");
        Theme.StyleLabel(_refsTitle, Theme.TextDim);
        _side.Controls.Add(_refsTitle, 0, 2);

        _refs.Dock = DockStyle.Fill;
        _refs.BackColor = Theme.Bg0;
        _refs.ForeColor = Theme.Text;
        _refs.BorderStyle = BorderStyle.None;
        _refs.IntegralHeight = false;
        _refs.DoubleClick += (_, _) => ActivateReference();
        _side.Controls.Add(_refs, 0, 3);

        // Two actions share the row: dialogue lookup (object page) and the on-demand GML scan (sprite/object page).
        var actions = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Theme.Bg1,
        };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));

        _findDialogueButton.Dock = DockStyle.Fill;
        _findDialogueButton.Text = MerLang.T("Find dialogue in the text index");
        _findDialogueButton.Visible = false;
        _findDialogueButton.Margin = new Padding(0, 0, 4, 0);
        Theme.StyleButton(_findDialogueButton);
        _findDialogueButton.Click += (_, _) =>
        {
            if (_selectedObjectName == null || _findDialogue == null) return;
            _findDialogue(_selectedObjectName);
            DialogResult = DialogResult.OK;
            Close();
        };
        actions.Controls.Add(_findDialogueButton, 0, 0);

        _scanGmlButton.Dock = DockStyle.Fill;
        _scanGmlButton.Text = MerLang.T("Scan GML references");
        _scanGmlButton.Visible = false;
        Theme.StyleButton(_scanGmlButton);
        _scanGmlButton.Click += (_, _) => StartGmlScan();
        actions.Controls.Add(_scanGmlButton, 1, 0);

        _side.Controls.Add(actions, 0, 4);

        _traceButton.Dock = DockStyle.Fill;
        _traceButton.Text = MerLang.T("Trace dependencies (2 hops)");
        _traceButton.Visible = false;
        _traceButton.Margin = new Padding(0, 0, 0, 2);
        Theme.StyleButton(_traceButton);
        _traceButton.Click += (_, _) => StartDependencyTrace();
        _side.Controls.Add(_traceButton, 0, 5);

        _coverage.Dock = DockStyle.Fill;
        _coverage.Text = MerLang.T(ResourceWorkbenchIndex.CoverageNote);
        _coverage.TextAlign = ContentAlignment.TopLeft;
        Theme.StyleLabel(_coverage, Theme.TextDim);
        _side.Controls.Add(_coverage, 0, 6);
    }

    /// <summary>
    /// Manual frame navigation: prev/next/play plus the current frame's texture-page identity. Kept on its
    /// own row so the strip stays usable at 125-150% scaling where a single 170 px cell would clip.
    /// </summary>
    private void BuildFrameBar()
    {
        _frameBar.Dock = DockStyle.Fill;
        _frameBar.ColumnCount = 4;
        _frameBar.RowCount = 3;
        _frameBar.BackColor = Theme.Bg1;
        _frameBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72));
        _frameBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72));
        _frameBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
        _frameBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _frameBar.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        _frameBar.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        _frameBar.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));

        _prevFrame.Text = MerLang.T("Prev");
        _prevFrame.Dock = DockStyle.Fill;
        _prevFrame.Margin = new Padding(0, 0, 4, 0);
        Theme.StyleButton(_prevFrame);
        _prevFrame.Click += (_, _) => _preview.PreviousFrame();
        _frameBar.Controls.Add(_prevFrame, 0, 0);

        _nextFrame.Text = MerLang.T("Next");
        _nextFrame.Dock = DockStyle.Fill;
        _nextFrame.Margin = new Padding(0, 0, 4, 0);
        Theme.StyleButton(_nextFrame);
        _nextFrame.Click += (_, _) => _preview.NextFrame();
        _frameBar.Controls.Add(_nextFrame, 1, 0);

        _playPause.Text = MerLang.T("Play");
        _playPause.Dock = DockStyle.Fill;
        _playPause.Margin = new Padding(0, 0, 6, 0);
        Theme.StyleButton(_playPause);
        _playPause.Click += (_, _) => _preview.TogglePlay();
        _frameBar.Controls.Add(_playPause, 2, 0);

        _frameLabel.Dock = DockStyle.Fill;
        _frameLabel.TextAlign = ContentAlignment.MiddleLeft;
        Theme.StyleLabel(_frameLabel, Theme.TextDim);
        _frameBar.Controls.Add(_frameLabel, 3, 0);

        _playMode.Dock = DockStyle.Fill;
        _playMode.DropDownStyle = ComboBoxStyle.DropDownList;
        _playMode.FlatStyle = FlatStyle.Flat;
        _playMode.BackColor = Theme.Bg0;
        _playMode.ForeColor = Theme.Text;
        _playMode.Margin = new Padding(0, 0, 4, 2);
        _playMode.Items.Add(MerLang.T("Loop"));
        _playMode.Items.Add(MerLang.T("Once"));
        _playMode.Items.Add(MerLang.T("Ping-pong"));
        _playMode.SelectedIndex = 0;
        _playMode.SelectedIndexChanged += (_, _) =>
        {
            if (_syncAnimation) return;
            _preview.PlayMode = (SpritePlayMode)Math.Max(0, _playMode.SelectedIndex);
            UpdateFrameUi();
        };
        _frameBar.Controls.Add(_playMode, 0, 1);
        _frameBar.SetColumnSpan(_playMode, 2);

        var msLabel = new Label
        {
            Text = MerLang.T("ms/frame"),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
        };
        Theme.StyleLabel(msLabel, Theme.TextDim);
        _frameBar.Controls.Add(msLabel, 2, 1);

        _frameMs.Dock = DockStyle.Fill;
        _frameMs.Minimum = SpriteAnimation.MinDurationMs;
        _frameMs.Maximum = SpriteAnimation.MaxDurationMs;
        _frameMs.Increment = 10;
        _frameMs.Value = SpriteAnimation.DefaultDurationMs;
        _frameMs.Margin = new Padding(4, 0, 0, 2);
        _frameMs.BackColor = Theme.Bg0;
        _frameMs.ForeColor = Theme.Text;
        _frameMs.BorderStyle = BorderStyle.FixedSingle;
        _frameMs.ValueChanged += (_, _) =>
        {
            if (_syncAnimation) return;
            // A single speed field applies to every frame; per-frame durations remain available to the model.
            _preview.SetAllFrameDurations((int)_frameMs.Value);
            UpdateFrameUi();
        };
        _frameBar.Controls.Add(_frameMs, 3, 1);

        _frameInfo.Dock = DockStyle.Fill;
        _frameInfo.TextAlign = ContentAlignment.MiddleLeft;
        _frameInfo.Font = Theme.UI(8f);
        Theme.StyleLabel(_frameInfo, Theme.TextDim);
        _frameBar.Controls.Add(_frameInfo, 0, 2);
        _frameBar.SetColumnSpan(_frameInfo, 4);
    }

    private void ResetSidePanel()
    {
        _currentSprite = null;
        _preview.SetSprite(null, null);
        _preview.Visible = true;
        _frameBar.Visible = false;
        _frameLabel.Text = "";
        _frameInfo.Text = "";
        _roomThumb.Visible = false;
        // Detach only: the bitmap belongs to RoomThumbnailCache, never to the PictureBox.
        _roomThumb.Image = null;
        _refs.Items.Clear();
        _refTags.Clear();
        _refsTitle.Text = MerLang.T("References");
        _findDialogueButton.Visible = false;
        _scanGmlButton.Visible = false;
        _scanGmlButton.Enabled = true;
        _scanGmlButton.Text = MerLang.T("Scan GML references");
        _selectedObjectName = null;
        // A running trace must not land in a panel that now describes another row.
        _traceRun++;
        _traceButton.Visible = false;
        _traceButton.Enabled = true;
        _traceButton.Text = MerLang.T("Trace dependencies (2 hops)");
        _coverage.Text = MerLang.T(ResourceWorkbenchIndex.CoverageNote);
    }

    private void UpdateFrameUi()
    {
        bool can = _preview.CanNavigate;
        _prevFrame.Enabled = can;
        _nextFrame.Enabled = can;
        _playPause.Enabled = can;
        _playPause.Text = MerLang.T(_preview.Playing ? "Pause" : "Play");
        _playMode.Enabled = can;
        _frameMs.Enabled = can;
        _frameLabel.Text = _preview.FrameCount == 0
            ? MerLang.T("no frames")
            : MerLang.T("frame {0}/{1}", _preview.FrameIndex + 1, _preview.FrameCount);
        _frameInfo.Text = FrameSlotText(ResourceWorkbenchIndex.DescribeSlot(_gd.Data, _currentSprite, _preview.FrameIndex)) +
            (can ? " · " + _preview.FrameDurationMs + " ms" : "");
        _syncAnimation = true;
        try
        {
            _playMode.SelectedIndex = Math.Clamp((int)_preview.PlayMode, 0, 2);
            int ms = Math.Clamp(_preview.FrameDurationMs, SpriteAnimation.MinDurationMs, SpriteAnimation.MaxDurationMs);
            if ((int)_frameMs.Value != ms) _frameMs.Value = ms;
        }
        finally { _syncAnimation = false; }
    }

    private static string FrameSlotText(SpriteTextureSlot slot)
    {
        if (slot.FrameCount == 0) return MerLang.T("no frame data");
        if (!slot.HasEntry)
            return MerLang.T("frame {0}/{1} has no texture entry", slot.FrameIndex + 1, slot.FrameCount);
        if (!slot.HasTexturePageItem)
            return MerLang.T("frame {0}/{1} · texture page item unavailable", slot.FrameIndex + 1, slot.FrameCount);
        if (slot.TpagIndex < 0)
            return MerLang.T("frame {0}/{1} · TPAG not in data.TexturePageItems", slot.FrameIndex + 1, slot.FrameCount);
        if (!slot.HasTexturePage || slot.PageIndex < 0)
            return MerLang.T("frame {0}/{1} · TPAG #{2} has no embedded page", slot.FrameIndex + 1, slot.FrameCount, slot.TpagIndex);
        return MerLang.T("TPAG #{0} · page #{1} ({2}x{3}) · source {4}x{5} @ {6},{7}",
            slot.TpagIndex, slot.PageIndex, slot.PageWidth, slot.PageHeight,
            slot.SourceWidth, slot.SourceHeight, slot.SourceX, slot.SourceY);
    }

    private void ShowSpritePreview(UndertaleSprite? spr)
    {
        _currentSprite = spr;
        _roomThumb.Visible = false;
        _preview.Visible = true;
        _frameBar.Visible = true;
        _preview.SetSprite(_gd, spr);
        _preview.Playing = _preview.FrameCount > 1;
        UpdateFrameUi();
    }

    /// <summary>Render the room into the shared thumbnail cell; false when the renderer threw.</summary>
    private bool ShowRoomPreview(UndertaleRoom? room)
    {
        _currentSprite = null;
        _preview.SetSprite(null, null);
        _preview.Visible = false;
        _frameBar.Visible = false;
        _roomThumb.Visible = true;
        try
        {
            _roomThumb.Image = room == null ? null : _thumbs.Get(room);
            return room != null;
        }
        catch
        {
            _roomThumb.Image = null;
            return false;
        }
    }

    private void AddReference(string text, string? roomName)
    {
        _refs.Items.Add(text);
        _refTags.Add(roomName);
    }

    private const int MaxGmlRows = 200;
    private const int MaxAssetLayerRows = 50;
    private const int MaxTileRows = 50;
    private const int MaxBackgroundRows = 50;
    private const int MaxSequenceRows = 50;

    /// <summary>
    /// Task 58 (T58-C): append the GML hits below the model-derived object/room list and say, in the title,
    /// how many were found in the scanned code range. A zero result is worded as "nothing found in the
    /// scanned range", never as "unused": the scan is static and only covers scripts, object events and
    /// room creation code.
    /// </summary>
    private void AppendGmlReferences(string spriteName, string title)
    {
        _scanGmlButton.Visible = true;
        var index = _gd.GmlReferences;
        if (!index.Scanned)
        {
            _refsTitle.Text = title + " · " + MerLang.T("GML: not scanned yet");
            AddReference(MerLang.T("(GML code has not been scanned yet — press \"Scan GML references\")"), null);
            return;
        }
        var hits = index.ReferencesFor(spriteName);
        int low = index.NameOnlyCount(spriteName);
        _refsTitle.Text = title + " · " + MerLang.T("GML: {0} reference(s)", hits.Count);
        int shown = 0;
        foreach (var hit in hits)
        {
            if (shown >= MaxGmlRows) break;
            AddReference(ResourceWorkbenchIndex.GmlReferenceLine(hit), null);
            shown++;
        }
        if (hits.Count == 0)
            AddReference(MerLang.T("(no GML reference found inside the scanned code range; that is not proof the sprite is unused)"), null);
        else if (hits.Count > shown)
            AddReference(MerLang.T("(only the first {0} of {1} GML references are listed)", shown, hits.Count), null);
        if (low > 0)
            AddReference(MerLang.T("({0} name-only match(es) with unclear context are not listed)", low), null);
    }

    /// <summary>Scan-scope numbers for the detail pane: assets read, failures, references and elapsed time.</summary>
    private string GmlSummaryText()
    {
        var index = _gd.GmlReferences;
        if (!index.Scanned) return MerLang.T("GML: not scanned yet.");
        var report = index.Report!;
        return MerLang.T("GML scan: {0} code asset(s) scanned, {1} failed to decompile, {2} high-confidence reference(s) in {3} ms.",
            report.AssetsScanned, report.AssetsFailed, report.References.Count, report.ElapsedMs);
    }

    /// <summary>
    /// Task 58 (T58-D): the scan decompiles every code asset, so it runs on a worker thread and only once per
    /// loaded data (<see cref="GameData.GmlReferences"/> caches the report). The button carries progress;
    /// nothing here touches disk and nothing is cached across sessions.
    /// </summary>
    private void StartGmlScan()
    {
        if (_gmlScanning) return;
        var index = _gd.GmlReferences;
        if (index.Scanned)
        {
            ShowDetailForSelection();
            return;
        }
        _gmlScanning = true;
        _scanGmlButton.Enabled = false;
        _scanGmlButton.Text = MerLang.T("Scanning GML…");
        _ = Task.Run(() =>
        {
            Exception? failure = null;
            try { index.Scan(int.MaxValue, (done, total) => ReportGmlProgress(done, total)); }
            catch (Exception ex) { failure = ex; }
            PostToUi(() =>
            {
                _gmlScanning = false;
                // Task 62: GameData drops its cached reference graph when the scan reports completion, so the
                // detail below is rebuilt with the code edges without this dialog invalidating anything itself.
                _scanGmlButton.Enabled = true;
                _scanGmlButton.Text = MerLang.T("Scan GML references");
                if (failure != null)
                {
                    _refsTitle.Text = MerLang.T("GML scan failed: {0}", failure.Message);
                    return;
                }
                ShowDetailForSelection();
            });
        });
    }

    private void ReportGmlProgress(int done, int total)
    {
        if (total <= 0) return;
        if (done != total && done % 25 != 0) return;
        PostToUi(() =>
        {
            if (_gmlScanning) _scanGmlButton.Text = MerLang.T("Scanning GML… {0}/{1}", done, total);
        });
    }

    private void ShowDetailForSelection()
    {
        if (_list.SelectedIndices.Count == 0) return;
        ShowDetail();
    }

    private void PostToUi(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        // ObjectDisposedException derives from InvalidOperationException, so one catch covers both.
        try { BeginInvoke(action); }
        catch (InvalidOperationException) { }
    }
    /// <summary>Double-click on a reference: jump to the room through the host callback, then close.</summary>
    private void ActivateReference()
    {
        int i = _refs.SelectedIndex;
        if (i < 0 || i >= _refTags.Count) return;
        var room = _refTags[i];
        if (room == null || _openRoom == null) return;
        _openRoom(room);
        DialogResult = DialogResult.OK;
        Close();
    }

    /// <summary>Category caption for the tree and the summary line. The bare labels ("Rooms") are
    /// mapped to prose forms elsewhere, so the workbench asks for a dedicated key first.</summary>
    internal static string CategoryLabel(string label)
    {
        string scoped = MerLang.T("Resources/" + label);
        return scoped == "Resources/" + label ? MerLang.T(label) : scoped;
    }

    private void PopulateTree()
    {
        foreach (var cat in ResourceCatalog.Categories)
        {
            var node = new TreeNode(CategoryLabel(cat.Label)) { Tag = cat.Key };
            _tree.Nodes.Add(node);
        }
        if (_tree.Nodes.Count > 0) _tree.SelectedNode = _tree.Nodes[0];
    }

    private void LoadCategory()
    {
        if (_tree.SelectedNode?.Tag is not string key) return;
        UseWaitCursor = true;
        try
        {
            if (!_cache.TryGetValue(key, out var rows))
            {
                rows = ResourceCatalog.Enumerate(_gd.Data, key).ToList();
                _cache[key] = rows;
            }
            _rows = rows;
            _currentKey = key;
            _list.VirtualListSize = rows.Count;
            _list.Invalidate();
            // A selection left over from the previous category keeps row 0 "selected", so the first
            // click on the new list would not raise SelectedIndexChanged and the detail pane stayed blank.
            // Virtual mode rejects SelectedItems; SelectedIndices is the supported collection there.
            try { _list.SelectedIndices.Clear(); } catch (ArgumentOutOfRangeException) { }
            _detail.Text = MerLang.T("(select a row to see all fields)");
            ResetSidePanel();
            var cat = ResourceCatalog.Categories.FirstOrDefault(c => c.Key == key);
            var extra = key switch
            {
                "objects" when Usage().InstancesWithMissingObject.Count > 0 =>
                    MerLang.T(" · ⚠ {0} room instances reference a missing object", Usage().InstancesWithMissingObject.Count),
                "sprites" when Usage().ObjectsWithMissingSprite.Count > 0 =>
                    MerLang.T(" · ⚠ {0} objects reference a missing sprite", Usage().ObjectsWithMissingSprite.Count),
                _ => "",
            };
            _summary.Text = MerLang.T("{0}: {1} items (read-only, from {2})",
                CategoryLabel(cat?.Label ?? key), rows.Count, Path.GetFileName(_gd.SourcePath)) + extra;
        }
        catch (Exception ex)
        {
            _rows = new List<ResourceCatalog.Entry>();
            _list.VirtualListSize = 0;
            _detail.Text = MerLang.T("[error] failed to read resources for this category: ") + ex.Message;
            _summary.Text = MerLang.T("Read failed");
        }
        finally { UseWaitCursor = false; }
    }

    private void RetrieveItem(object? sender, RetrieveVirtualItemEventArgs e)
    {
        if (e.ItemIndex < 0 || e.ItemIndex >= _rows.Count)
        {
            e.Item = new ListViewItem(string.Empty);
            return;
        }
        var row = _rows[e.ItemIndex];
        e.Item = new ListViewItem(new[] { row.Name, row.Detail });
    }

    private void ShowDetail()
    {
        if (_list.SelectedIndices.Count == 0) return;
        int i = _list.SelectedIndices[0];
        if (i < 0 || i >= _rows.Count) return;
        var row = _rows[i];
        ResetSidePanel();
        string detail = row.Full + ResourceUsage.Describe(_gd.Data, Usage(), _currentKey, row.Name);
        switch (_currentKey)
        {
            case "sprites": ShowSpriteDetail(row.Name, ref detail); break;
            case "objects": ShowObjectDetail(row.Name, ref detail); break;
            case "rooms": ShowRoomDetail(row.Name, ref detail); break;
            case "backgrounds": ShowBackgroundDetail(row.Name, ref detail); break;
            case "sequences": ShowSequenceDetail(row.Name, ref detail); break;
        }
        _detail.Text = detail;
        UpdateTraceButton(row.Name);
    }

    /// <summary>
    /// Task 66: the trace button appears only for a category with a stable identity mapping. Code is the one
    /// exception: the browser mixes Scripts and Code under "code", and guessing which family a row belongs to
    /// would be exactly the kind of false merge this task forbids, so it stays unsupported until the browser
    /// splits the two families.
    /// </summary>
    private void UpdateTraceButton(string name)
    {
        bool supported = TryRootIdentity(_currentKey, name, out _);
        _traceButton.Visible = supported;
        _traceButton.Enabled = supported;
        _traceButton.Text = MerLang.T("Trace dependencies (2 hops)");
    }

    internal static bool TryRootIdentity(string categoryKey, string name, out ResourceIdentity identity)
    {
        identity = null!;
        if (string.IsNullOrEmpty(name)) return false;
        ResourceFamily family;
        switch (categoryKey)
        {
            case "rooms": family = ResourceFamily.Room; break;
            case "objects": family = ResourceFamily.Object; break;
            case "sprites": family = ResourceFamily.Sprite; break;
            case "backgrounds": family = ResourceFamily.Background; break;
            case "fonts": family = ResourceFamily.Font; break;
            case "sounds": family = ResourceFamily.Sound; break;
            case "shaders": family = ResourceFamily.Shader; break;
            case "sequences": family = ResourceFamily.Sequence; break;
            case "timelines": family = ResourceFamily.Timeline; break;
            case "textures": family = ResourceFamily.Texture; break;
            case "paths": family = ResourceFamily.Path; break;
            default: return false;
        }
        identity = new ResourceIdentity(family, ResourceIdentity.GameSource, name);
        return true;
    }

    private string? SelectedName()
    {
        if (_list.SelectedIndices.Count == 0) return null;
        int i = _list.SelectedIndices[0];
        return i >= 0 && i < _rows.Count ? _rows[i].Name : null;
    }

    /// <summary>
    /// Runs the bounded two-direction walk on a worker thread and writes the readable report into the detail
    /// pane. The cache lives in GameData, so a second click is instant and a GML scan invalidates it.
    /// The run id makes a late answer from a previous row harmless.
    /// </summary>
    private void StartDependencyTrace()
    {
        string? name = SelectedName();
        if (name == null || !TryRootIdentity(_currentKey, name, out var root)) return;
        int run = ++_traceRun;
        _traceButton.Enabled = false;
        _traceButton.Text = MerLang.T("Tracing dependencies…");
        _ = Task.Run(() =>
        {
            string text;
            try
            {
                var report = _gd.TraceDependencies(root);
                text = report.ToText(s => MerLang.T(s));
            }
            catch (Exception ex)
            {
                text = MerLang.T("Dependency trace failed: {0}", ex.Message);
            }
            PostToUi(() =>
            {
                if (run != _traceRun || IsDisposed) return;
                _traceButton.Enabled = true;
                _traceButton.Text = MerLang.T("Trace dependencies (2 hops)");
                _detail.Text = text;
            });
        });
    }

    /// <summary>Sprite page: frame strip plus every object/room the reference index can prove.</summary>
    private void ShowSpriteDetail(string name, ref string detail)
    {
        var spr = _index.FindSprite(name);
        var info = ResourceWorkbenchIndex.DescribeSprite(spr);
        ShowSpritePreview(spr);
        detail += Environment.NewLine + Environment.NewLine +
            MerLang.T("Frame strip: ") + ResourceWorkbenchIndex.Summary(info);
        detail += Environment.NewLine +
            MerLang.T("Frames are resource frames shown at a fixed interval; image_speed is runtime data and is not simulated.");
        var objects = _index.ObjectsUsingSprite(name);
        var rooms = _index.RoomsUsingSprite(name);
        var direct = _index.DirectAssetLayerUses(name);
        var tiles = _index.DirectTileUses(name);
        var backgrounds = _index.DirectBackgroundLayerUses(name);
        var sequences = _index.SequencesUsingSprite(name);
        string title = MerLang.T("{0} object(s) use it · {1} room(s) place them · {2} asset-layer placement(s) · {3} tile placement(s) · {4} background-layer placement(s) · {5} sequence reference(s)",
            objects.Count, rooms.Count, direct.Count, tiles.Count, backgrounds.Count, sequences.Count);
        foreach (var obj in objects) AddReference(MerLang.T("[object] {0}", obj), null);
        foreach (var room in rooms) AddReference(MerLang.T("[room] {0}  ({1} instance(s))", room.RoomName, room.Count), room.RoomName);
        int shownDirect = 0;
        foreach (var place in direct)
        {
            if (shownDirect >= MaxAssetLayerRows) break;
            string layer = place.LayerName.Length > 0 ? place.LayerName : MerLang.T("layer {0}", place.LayerIndex);
            AddReference(MerLang.T("[asset layer] {0} · {1} · at {2},{3}", place.RoomName, layer, place.X, place.Y), place.RoomName);
            shownDirect++;
        }
        if (direct.Count > shownDirect)
            AddReference(MerLang.T("(only the first {0} of {1} asset-layer placements are listed)", shownDirect, direct.Count), null);
        int shownTiles = 0;
        foreach (var use in tiles)
        {
            if (shownTiles >= MaxTileRows) break;
            string layer = use.LayerName.Length > 0 ? use.LayerName : MerLang.T("layer {0}", use.LayerIndex);
            AddReference(MerLang.T("[tile] {0} · {1} · at {2},{3}", use.RoomName, layer, use.X, use.Y), use.RoomName);
            shownTiles++;
        }
        if (tiles.Count > shownTiles)
            AddReference(MerLang.T("(only the first {0} of {1} tile placements are listed)", shownTiles, tiles.Count), null);
        int shownBackgrounds = 0;
        foreach (var use in backgrounds)
        {
            if (shownBackgrounds >= MaxBackgroundRows) break;
            string layer = use.LayerName.Length > 0 ? use.LayerName : MerLang.T("layer {0}", use.LayerIndex);
            AddReference(MerLang.T("[background layer] {0} · {1} · offset {2},{3}", use.RoomName, layer, use.OffsetX, use.OffsetY), use.RoomName);
            shownBackgrounds++;
        }
        if (backgrounds.Count > shownBackgrounds)
            AddReference(MerLang.T("(only the first {0} of {1} background-layer placements are listed)", shownBackgrounds, backgrounds.Count), null);
        int shownSequences = 0;
        foreach (var reference in sequences)
        {
            if (shownSequences >= MaxSequenceRows) break;
            AddReference(MerLang.T("[sequence] {0} · {1} · keyframe {2}", reference.SequenceName, reference.TrackPath, reference.KeyframeIndex), null);
            shownSequences++;
        }
        if (sequences.Count > shownSequences)
            AddReference(MerLang.T("(only the first {0} of {1} sequence references are listed)", shownSequences, sequences.Count), null);
        if (objects.Count == 0 && rooms.Count == 0 && direct.Count == 0 && tiles.Count == 0 &&
            backgrounds.Count == 0 && sequences.Count == 0)
            AddReference(MerLang.T("(no object, room, tile, background-layer or sequence reference in the scanned model families)"), null);
        AppendGmlReferences(name, title);
        detail += Environment.NewLine + GmlSummaryText();
        detail += Environment.NewLine + MerLang.T("References: ") + MerLang.T(ResourceWorkbenchIndex.CoverageNote);
    }

    /// <summary>Object page: first sprite frame plus the rooms that place it (double-click opens one).</summary>
    private void ShowObjectDetail(string name, ref string detail)
    {
        var obj = _index.FindObject(name);
        var spr = obj?.Sprite == null ? null : _index.FindSprite(GameData.Name(obj.Sprite.Name));
        if (spr != null)
        {
            ShowSpritePreview(spr);
            var info = ResourceWorkbenchIndex.DescribeSprite(spr);
            detail += Environment.NewLine + MerLang.T("Sprite: ") + ResourceWorkbenchIndex.Summary(info);
            detail += Environment.NewLine +
                MerLang.T("Frames are resource frames shown at a fixed interval; image_speed is runtime data and is not simulated.");
        }
        var rooms = _index.RoomsUsingObject(name);
        var sequences = _index.SequencesUsingObject(name);
        string title = rooms.Count == 0 && sequences.Count == 0
            ? MerLang.T("Placed in no room")
            : MerLang.T("Placed in {0} room(s) · named by {1} sequence(s)", rooms.Count, sequences.Count);
        foreach (var room in rooms) AddReference(MerLang.T("[room] {0}  ({1} instance(s))", room.RoomName, room.Count), room.RoomName);
        int shownSequences = 0;
        foreach (var reference in sequences)
        {
            if (shownSequences >= MaxSequenceRows) break;
            AddReference(MerLang.T("[sequence] {0} · {1} · keyframe {2}", reference.SequenceName, reference.TrackPath, reference.KeyframeIndex), null);
            shownSequences++;
        }
        if (sequences.Count > shownSequences)
            AddReference(MerLang.T("(only the first {0} of {1} sequence references are listed)", shownSequences, sequences.Count), null);
        if (rooms.Count == 0 && sequences.Count == 0)
            AddReference(MerLang.T("(no room instance or sequence names this object)"), null);
        if (_findDialogue != null)
        {
            _selectedObjectName = name;
            _findDialogueButton.Visible = true;
            _findDialogueButton.Text = MerLang.T("Find dialogue for {0}", name);
        }
        if (spr != null)
        {
            AppendGmlReferences(GameData.Name(spr.Name), title);
            detail += Environment.NewLine + GmlSummaryText();
        }
        else _refsTitle.Text = title;
        detail += Environment.NewLine + MerLang.T("References: ") + MerLang.T(ResourceWorkbenchIndex.CoverageNote);
    }

    /// <summary>Room page: counts plus a one-click jump back into the editor.</summary>
    private void ShowRoomDetail(string name, ref string detail)
    {
        var room = _index.FindRoom(name);
        if (room == null) return;
        var info = ResourceWorkbenchIndex.DescribeRoom(room);
        bool rendered = ShowRoomPreview(room);
        detail += Environment.NewLine +
            MerLang.T("Layers: {0} · instances: {1} · {2}x{3}", info.Layers, info.Instances, room.Width, room.Height);
        detail += Environment.NewLine + (info.TileDataReadable
            ? MerLang.T("tiles: {0} filled cell(s) in {1} native layer(s) · legacy tiles: {2}",
                info.TileCells, info.TileLayers, info.LegacyTiles)
            : MerLang.T("tiles: unavailable (a tile or asset layer has no data object)"));
        detail += Environment.NewLine + MerLang.T("asset-layer sprites: {0} · nine-slice: {1}",
            info.AssetSprites, info.NineSlices);
        detail += Environment.NewLine + MerLang.T("background layers: {0} · sequences: {1}",
            info.BackgroundLayers, info.Sequences);
        var tilesets = ResourceWorkbenchIndex.TilesetsOf(room);
        detail += Environment.NewLine + MerLang.T("tilesets: {0}",
            tilesets.Count == 0 ? MerLang.T("(none)") : string.Join(", ", tilesets));
        if (!rendered) detail += Environment.NewLine + MerLang.T("Room preview unavailable (render failed).");
        if (_openRoom != null)
        {
            _refsTitle.Text = MerLang.T("Double-click to open this room in the editor");
            AddReference(MerLang.T("room: {0}", name), name);
        }
    }

    /// <summary>Background page: legacy background entries plus every room that uses it as a tileset.</summary>
    private void ShowBackgroundDetail(string name, ref string detail)
    {
        var entries = _index.RoomBackgroundUses(name);
        var uses = _index.RoomsUsingTileset(name);
        string title = MerLang.T("Named by {0} room background(s) · used as a tileset by {1} room(s)",
            entries.Count, uses.Count);
        _refsTitle.Text = title;
        int shownEntries = 0;
        foreach (var entry in entries)
        {
            if (shownEntries >= MaxBackgroundRows) break;
            AddReference(MerLang.T("[background] {0} · background {1}", entry.RoomName, entry.Index), entry.RoomName);
            shownEntries++;
        }
        if (entries.Count > shownEntries)
            AddReference(MerLang.T("(only the first {0} of {1} room background entries are listed)", shownEntries, entries.Count), null);
        int shown = 0;
        foreach (var use in uses)
        {
            if (shown >= MaxTileRows) break;
            string layer = use.LayerName.Length > 0 ? use.LayerName : MerLang.T("layer {0} tileset", use.LayerIndex);
            AddReference(MerLang.T("[tileset] {0} · {1}", use.RoomName, layer), use.RoomName);
            shown++;
        }
        if (uses.Count > shown)
            AddReference(MerLang.T("(only the first {0} of {1} tile placements are listed)", shown, uses.Count), null);
        if (entries.Count == 0 && uses.Count == 0)
            AddReference(MerLang.T("(no scanned room names this background or its tileset)"), null);
        detail += Environment.NewLine + Environment.NewLine + MerLang.T("References: ") +
            MerLang.T(ResourceWorkbenchIndex.CoverageNote);
    }

    /// <summary>Sequence page: every resource its tracks name plus the rooms that place it.</summary>
    private void ShowSequenceDetail(string name, ref string detail)
    {
        var sequence = _index.FindSequence(name);
        if (sequence == null) return;
        var outgoing = _index.SequenceOutgoing(name);
        var placements = _index.SequencePlacementsOf(name);
        string title = MerLang.T("References {0} resource(s) · placed in {1} room(s)",
            outgoing.Count, placements.Count);
        _refsTitle.Text = title;
        detail += Environment.NewLine + MerLang.T("size {0}x{1} · length {2} · {3} track(s)",
            sequence.Width, sequence.Height, sequence.Length, _index.SequenceScan.Tracks);
        bool cycle = _index.SequenceScan.Cycles.Any(c => c.Contains(name, StringComparison.OrdinalIgnoreCase));
        if (cycle)
            detail += Environment.NewLine + MerLang.T("This sequence takes part in a cycle; nesting is followed once and reported, never recursed forever.");
        int shownRefs = 0;
        foreach (var reference in outgoing)
        {
            if (shownRefs >= MaxSequenceRows) break;
            string kind = reference.Kind switch
            {
                SequenceReferenceKind.Sprite => MerLang.T("sprite"),
                SequenceReferenceKind.Object => MerLang.T("object"),
                SequenceReferenceKind.Sound => MerLang.T("sound"),
                _ => MerLang.T("sequence"),
            };
            AddReference(MerLang.T("[{0}] {1} · {2} · keyframe {3}", kind, reference.TargetName,
                reference.TrackPath, reference.KeyframeIndex), null);
            shownRefs++;
        }
        if (outgoing.Count > shownRefs)
            AddReference(MerLang.T("(only the first {0} of {1} sequence references are listed)", shownRefs, outgoing.Count), null);
        int shownPlaces = 0;
        foreach (var placement in placements)
        {
            if (shownPlaces >= MaxSequenceRows) break;
            string where = placement.AssetLayer
                ? MerLang.T("layer {0} · at {1},{2}", placement.LayerIndex, placement.X ?? 0, placement.Y ?? 0)
                : MerLang.T("room-level sequence");
            AddReference(MerLang.T("[room] {0} · {1}", placement.RoomName, where), placement.RoomName);
            shownPlaces++;
        }
        if (placements.Count > shownPlaces)
            AddReference(MerLang.T("(only the first {0} of {1} sequence placements are listed)", shownPlaces, placements.Count), null);
        if (outgoing.Count == 0 && placements.Count == 0)
            AddReference(MerLang.T("(no resource reference or placement in the scanned sequence range)"), null);
        detail += Environment.NewLine + Environment.NewLine + MerLang.T("References: ") +
            MerLang.T(ResourceWorkbenchIndex.CoverageNote);
    }

    /// <summary>
    /// The reference index is built once per dialog on first use (never in the row-paint path):
    /// building it walks the model but loads no textures, so switching categories stays cheap.
    /// </summary>
    private ResourceUsage.Report Usage() => _usage.Value;

    protected override void Dispose(bool disposing)
    {
        // The thumbnail cache owns every bitmap it created; dropping it here is the only place they are
        // released, and it never touches the editor's own render cache.
        if (disposing) _thumbs.Dispose();
        base.Dispose(disposing);
    }
}
