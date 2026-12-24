using System.Drawing.Drawing2D;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

public sealed partial class MainForm : Form
{
    /// <summary>The narrowest window the studio lays out, in logical pixels.</summary>
    internal const int MinimumWidth = 930;

    /// <summary>
    /// The body width, in logical pixels, from which the library docks beside the editor; below it the library opens
    /// over the editor, so the toolbars keep the room their longest (Italian) captions need.
    /// </summary>
    internal const int DockedLibraryWidth = 1170;

    private readonly Previewer _previewer = new();
    private readonly PianoRollControl _pianoRoll = new() { Dock = DockStyle.Fill };
    private readonly PresetBrowserControl _browser = new() { Dock = DockStyle.Left };
    private readonly VisualizerControl _visualizer = new() { Width = 172, Height = 36 };
    private readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 20 };
    private readonly ToolTip _tips = new() { AutoPopDelay = 8000, InitialDelay = 350, ReshowDelay = 120 };

    private Control _headerBar = null!;
    private Control _transportDeck = null!;
    private Control _rollToolbar = null!;
    private Control _editorCard = null!;
    private Control _deployBar = null!;

    // 3-slot Sound Pack (mode1 = Start print, mode2 = End print, mode3 = Alert)
    private readonly SoundPackDocument _document = new(
    [
        MelodyPresets.ToMelody(MelodyPresets.All[0]),
        MelodyPresets.ToMelody(MelodyPresets.All[1]),
        MelodyPresets.ToMelody(MelodyPresets.All[2]),
    ]);
    private readonly TransportController _transport;
    private readonly bool _offline;
    private readonly DarkButton[] _slotTabs;

    private int ActiveSlot => _document.Active;

    private readonly NumericUpDown _bpm = Theme.CreateNumeric(30, 300, 150, 56);
    private readonly ComboBox _snap = Theme.CreateComboBox(68);
    private readonly ComboBox _scale = Theme.CreateComboBox(76);
    private readonly ComboBox _scaleRoot = Theme.CreateComboBox(44);

    private readonly DarkButton _btnPlay;
    private readonly DarkButton _btnLoop;
    private readonly DarkButton _btnStep;
    private DarkButton _btnRest = null!;
    private readonly DarkButton _btnBrowser;
    private readonly DarkButton _btnUndo;
    private readonly DarkButton _btnRedo;
    private readonly DarkButton _btnToneMode;
    private readonly DarkButton _btnFindIp;
    private readonly DarkSlider _volumeSlider = new() { Width = 72, Height = 26 };

    private readonly TextBox _host = Theme.CreateTextBox("", 108);
    private readonly TextBox _user = Theme.CreateTextBox("root", 56);
    private readonly TextBox _password = Theme.CreateTextBox("", 86, password: true);

    private readonly Label _statusLeft = new() { AutoSize = true, UseMnemonic = false, ForeColor = Theme.TextSecondary, Font = Theme.UiSmall };
    private readonly Label _statusHover = new() { AutoSize = true, ForeColor = Theme.Accent, Font = Theme.MonoSmall };
    private readonly Label _statusRight = new() { AutoSize = true, ForeColor = Theme.TextMuted, Font = Theme.MonoSmall };

    private bool _libraryOpen = true;
    private bool _overlayLibrary;
    private bool _suppressSlotSave;

    private static readonly (string Label, double Beats)[] SnapOptions =
    {
        ("1/32", 0.125), ("1/16", 0.25), ("1/8", 0.5), ("1/4", 1), ("1/2", 2),
        ("1/16T", 1.0 / 6), ("1/8T", 1.0 / 3), ("1/4T", 2.0 / 3),
    };

    private static readonly (string Label, ScaleType Type)[] ScaleOptions =
    {
        ("Off", ScaleType.Off),
        ("Major", ScaleType.Major),
        ("Minor", ScaleType.Minor),
        ("Pent Maj", ScaleType.PentatonicMajor),
        ("Pent Min", ScaleType.PentatonicMinor),
    };

    private static readonly (string Label, MelodyMood Mood)[] MoodOptions =
    {
        ("Triumph", MelodyMood.Triumph),
        ("Retro 8b", MelodyMood.Retro8Bit),
        ("Sci-Fi", MelodyMood.SciFi),
        ("Alert", MelodyMood.Alert),
        ("Calm", MelodyMood.Calm),
        ("Playful", MelodyMood.Playful),
    };

    private static readonly Dictionary<Keys, int> KeyboardMidiMap = new()
    {
        [Keys.Z] = 60, [Keys.S] = 61, [Keys.X] = 62, [Keys.D] = 63, [Keys.C] = 64,
        [Keys.V] = 65, [Keys.G] = 66, [Keys.B] = 67, [Keys.H] = 68, [Keys.N] = 69,
        [Keys.J] = 70, [Keys.M] = 71,
        [Keys.Q] = 72, [Keys.D2] = 73, [Keys.W] = 74, [Keys.D3] = 75, [Keys.E] = 76,
        [Keys.R] = 77, [Keys.D5] = 78, [Keys.T] = 79, [Keys.D6] = 80, [Keys.Y] = 81,
        [Keys.D7] = 82, [Keys.U] = 83, [Keys.I] = 84,
    };

    public MainForm() : this(offline: false) { }

    // The offline view is also used for layout checks without network, files or playback.
    internal MainForm(bool offline)
    {
        _offline = offline;
        if (!offline) _log = new OperationLog(OperationLog.DefaultFolder);
        if (!offline) History = new InstallHistory(InstallHistory.DefaultFolder);
        _printer = new PrinterController(new PrinterHost(this), _log);
        _transport = new TransportController(_previewer, PostToUi);
        _transport.Changed += TransportChanged;
        _transport.Failed += SetStatus;
        Text = "Creality SparkX Melody Studio  •  " + UpdateChecker.Format(UpdateChecker.CurrentVersion);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        try
        {
            string icoPath = Path.Combine(AppContext.BaseDirectory, "Resources", "app.ico");
            Icon = File.Exists(icoPath) ? new Icon(icoPath) : Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch { }

        Width = 1360;
        Height = 790;
        MinimumSize = new Size(MinimumWidth, 540);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.BgWindow;
        ForeColor = Theme.TextPrimary;
        Font = Theme.UiFont;
        KeyPreview = true;
        AllowDrop = true;

        _slotTabs = new[]
        {
            MakeSlotTab("START · M1", 0, "Mode 1: Start Print melody"),
            MakeSlotTab("END · M2", 1, "Mode 2: End Print melody"),
            MakeSlotTab("ALERT · M3", 2, "Mode 3: Alert melody"),
        };

        _btnPlay = Theme.CreateButton("Play", (_, _) => TogglePlay(), width: 62, height: 30, "Play or pause (Space)", _tips, primary: true);
        _btnLoop = Theme.CreateButton("Loop", (_, _) => ToggleLoop(), width: 50, height: 30, "Loop playback", _tips);
        _btnLoop.IsToggle = true;

        _btnBrowser = Theme.CreateButton("Library", (_, _) => ToggleBrowser(), width: 58, height: 26, "Show / hide melody library sidebar", _tips);
        _btnBrowser.IsToggle = true;
        _btnBrowser.Toggled = true;

        _btnStep = Theme.CreateButton("STEP", (_, _) => ToggleStepRecord(), width: 48, height: 26, "Step-record notes using piano keys or PC keyboard (Z-M, Q-I)", _tips);
        _btnStep.IsToggle = true;

        _btnUndo = Theme.CreateButton("Undo", (_, _) => _pianoRoll.Undo(), width: 46, height: 26, "Undo (Ctrl+Z)", _tips);
        _btnRedo = Theme.CreateButton("Redo", (_, _) => _pianoRoll.Redo(), width: 46, height: 26, "Redo (Ctrl+Y)", _tips);

        _btnToneMode = Theme.CreateButton("Soft", (_, _) => ToggleToneMode(), width: 48, height: 26, "Preview timbre: Soft (filtered), Piezo (raw buzzer) or Buzzer (buzzer model)", _tips);
        _btnToneMode.IsToggle = true;

        _btnFindIp = Theme.CreateButton("Find", async (_, _) => await FindOrCancelAsync(), width: 48, height: 26, "Find Moonraker printers on local networks. Click again to cancel.", _tips);

        _volumeSlider.Value = _previewer.Volume;
        _volumeSlider.AccessibleName = T("Preview volume");
        _bpm.AccessibleName = T("Tempo in BPM");
        _host.AccessibleName = T("Printer IP address");
        _user.AccessibleName = T("SSH user name");
        _password.AccessibleName = T("SSH password");
        _volumeSlider.ValueChanged += v =>
        {
            _previewer.Volume = v;
            Tip(_volumeSlider, F("Volume {0:P0}", v));
            _statusHover.Text = F("Volume {0:P0}", v);
        };
        Tip(_volumeSlider, "Preview volume");

        foreach (var opt in SnapOptions) _snap.Items.Add(opt.Label);
        _snap.SelectedIndex = 2;
        _snap.SelectedIndexChanged += (_, _) => { if (_snap.SelectedIndex >= 0) _pianoRoll.SnapBeats = SnapOptions[_snap.SelectedIndex].Beats; };

        foreach (var s in ScaleOptions) _scale.Items.Add(T(s.Label));
        _scale.SelectedIndex = 0;
        _scale.SelectedIndexChanged += (_, _) =>
        {
            if (_scale.SelectedIndex < 0) return;
            _pianoRoll.ScaleType = ScaleOptions[_scale.SelectedIndex].Type;
            if (_scale.SelectedIndex == 0) _keyLock.Toggled = _pianoRoll.LockScale = false;
        };

        for (int pitch = 0; pitch < 12; pitch++) _scaleRoot.Items.Add(NoteNaming.Pitch(pitch));
        _scaleRoot.SelectedIndex = 0;
        _scaleRoot.SelectedIndexChanged += (_, _) => { if (_scaleRoot.SelectedIndex >= 0) _pianoRoll.ScaleRoot = _scaleRoot.SelectedIndex; };


        _bpm.ValueChanged += (_, _) =>
        {
            if (!_suppressSlotSave) _pianoRoll.Bpm = (int)_bpm.Value;
        };
        _pianoRoll.NotesChanged += () =>
        {
            bool live = _transport.DraftPlaying;
            double resumeAt = live ? Math.Max(0, _previewer.CurrentBeat) : 0;
            if (!live && (_previewer.IsPaused || _transport.Audition)) StopPlayback();
            if (_bpm.Value != _pianoRoll.Bpm) _bpm.Value = _pianoRoll.Bpm;
            SaveActiveSlotFromRoll();
            // Hear an edit at once: re-render and continue from the same musical position.
            if (live) StartPlayback(resumeAt);
            _btnUndo.Enabled = _pianoRoll.CanUndo;
            _btnRedo.Enabled = _pianoRoll.CanRedo;
            UpdateMetrics();
            ShowSelection();
            UpdateClock();
        };
        // The offline view (layout checks and tests) stays silent.
        _pianoRoll.NoteAudition += (name, octave) =>
        {
            if (!_offline) _previewer.PlayTone(name, octave, 0.16);
        };
        _pianoRoll.HoverInfoChanged += info => _statusHover.Text = info;
        _pianoRoll.PlayheadSeek += beat =>
        {
            bool restart = _transport.DraftPlaying;
            _transport.Seek(beat, CurrentMelody, _pianoRoll.LoopRegion, _click.Toggled);
            if (!restart) _pianoRoll.PlayheadBeat = beat;
        };

        _browser.PresetChosen += LoadPresetIntoActiveSlot;
        _browser.ManageRequested += ManagePreset;
        FormClosing += ClosingStudio;

        DragEnter += OnFileDragEnter;
        DragDrop += OnFileDrop;
        _uiTimer.Tick += (_, _) => OnUiTimerTick();

        // Build clean 4-zone layout
        _headerBar = BuildHeaderBar();
        _transportDeck = BuildTransportDeck();
        _editorCard = BuildEditorCard();
        _deployBar = BuildDeployDeck();
        WireWorkbench();

        var mainWorkspace = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.BgWindow,
            Padding = new Padding(10, 8, 10, 8),
        };
        mainWorkspace.Controls.Add(_editorCard);
        mainWorkspace.Controls.Add(_deployBar);
        mainWorkspace.Controls.Add(_transportDeck);

        var bodySplit = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgWindow };
        bodySplit.Controls.Add(mainWorkspace);
        bodySplit.Controls.Add(_browser);

        Controls.Add(bodySplit);
        Controls.Add(BuildStatusBar());
        Controls.Add(_headerBar);
        bodySplit.Layout += (_, _) =>
        {
            bool compact = bodySplit.Width < LogicalToDeviceUnits(DockedLibraryWidth);
            if (compact != _overlayLibrary)
            {
                _overlayLibrary = compact;
                _browser.Dock = compact ? DockStyle.None : DockStyle.Left;
                if (compact) _browser.BringToFront();
                else mainWorkspace.BringToFront();
                _browser.Visible = _btnBrowser.Toggled = !compact && _libraryOpen && !_focusedEditor;
            }
            // Keep the width the AutoScaler gave the docked sidebar; only follow the height.
            if (compact && (_browser.Location != Point.Empty || _browser.Height != bodySplit.Height))
                _browser.SetBounds(0, 0, 0, bodySplit.Height, BoundsSpecified.Location | BoundsSpecified.Height);
        };

        Load += (_, _) =>
        {
            Theme.ApplyDarkTitleBar(this);
            if (offline)
            {
                SwitchSlot(0, savePrevious: false);
                SetStatus("Select a melody to preview, or draw notes on the grid.");
                return;
            }
            StartSession();
            _uiTimer.Start();
            StartPrinterDiscovery();
        };

        Disposed += (_, _) => _tour?.Dispose();
        FormClosed += (_, _) =>
        {
            _tour?.Dispose();
            _tour = null;
            _uiTimer.Dispose();
            _saveTimer.Dispose();
            DisposeWatching();
            StopMidiKeyboard(announce: false);
            StopPrinterDiscovery();
            _previewer.Dispose();
            _menus.Dispose();
            _tips.Dispose();
        };
    }

    private DarkButton MakeSlotTab(string label, int index, string tooltip)
    {
        var tab = Theme.CreateButton(label, (_, _) => SwitchSlot(index, true), 130, 49,
            T(tooltip) + $"  ·  Ctrl+{index + 1}", _tips);
        tab.IsToggle = true;
        tab.Toggled = index == 0;
        tab.SlotMusic = _document[index];
        return tab;
    }

    private static FlowLayoutPanel Row(int width, DockStyle dock, int top = 0) => new()
    {
        Dock = dock, Width = width, WrapContents = false,
        Padding = new Padding(0, top, 0, 0), Margin = Padding.Empty, BackColor = Color.Transparent,
    };

    /// <summary>Once its buttons exist, a row takes the width they need in the current language.</summary>
    private static T Fitted<T>(T row) where T : FlowLayoutPanel
    {
        row.Width = row.PreferredSize.Width;
        return row;
    }

    private DarkButton Button(string text, int width, string tip, Action action, int height = 29)
        => Theme.CreateButton(text, (_, _) => action(), width, height, tip, _tips);

    private DarkButton Popup(string text, int width, string tip, Action<Control> open)
        => Theme.CreateButton(text, (owner, _) => open((Control)owner!), width, 29, tip, _tips);

    private Control BuildHeaderBar()
    {
        var bar = new Panel { Dock = DockStyle.Top, Height = 68, Padding = new Padding(14, 0, 10, 0), BackColor = Theme.BgSurface };
        var brand = new Panel { Width = 163, Dock = DockStyle.Left };
        brand.Paint += (_, e) =>
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var stroke = new Pen(Theme.Accent, LogicalToDeviceUnits(3)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            int[] heights = [4, 9, 15, 6, 11];
            for (int i = 0; i < heights.Length; i++)
            {
                int x = LogicalToDeviceUnits(4 + i * 6);
                int h = LogicalToDeviceUnits(heights[i]);
                g.DrawLine(stroke, x, brand.Height / 2 - h, x, brand.Height / 2 + h);
            }
        };
        brand.Controls.Add(new Label { Text = "PrintMelody", Font = Theme.Brand, ForeColor = Theme.TextPrimary,
            Location = new Point(37, 9), AutoSize = true });
        brand.Controls.Add(new Label { Text = "SPARKX   /   STUDIO", Font = Theme.UiSmallBold,
            ForeColor = Theme.TextMuted, Location = new Point(39, 40), AutoSize = true });
        var center = new Panel { Dock = DockStyle.Fill };
        var tabs = new FlowLayoutPanel { Width = 402, Height = 50, WrapContents = false, BackColor = Color.Transparent };
        tabs.Controls.AddRange(_slotTabs);
        center.Controls.Add(tabs);
        // Layout runs after DPI rescaling of the children; Resize runs before it.
        center.Layout += (_, _) =>
        {
            var centered = new Point(Math.Max(0, (center.Width - tabs.Width) / 2), Math.Max(0, (center.Height - tabs.Height) / 2));
            if (tabs.Location != centered) tabs.Location = centered;
        };
        var right = Row(302, DockStyle.Right, 19);
        _focus = Button("Focus", 71, "Hide non-musical panels · F11", ToggleFocus);
        _focus.IsToggle = true;
        _btnBrowser.Height = 29;
        _btnBrowser.Width = 60;
        right.Controls.AddRange([_btnBrowser, Popup("File ▾", 52, "Melodies and packs", FileMenu),
            _exportButton = Popup("Export ▾", 68, "MIDI, WAV, RTTTL, ABC, G-code M300 and shell", ExportMenu), _focus, _helpButton = Popup("?", 28, "Help · F1 shortcuts · tour", HelpMenu)]);
        Theme.WidenFor(_focus, "Focus", "Exit focus");
        bar.Controls.AddRange([center, brand, Fitted(right)]);
        bar.Paint += (_, e) =>
        {
            using var rule = new Pen(Theme.Border);
            e.Graphics.DrawLine(rule, 0, bar.Height - 1, bar.Width, bar.Height - 1);
        };
        return bar;
    }

    private Control BuildTransportDeck()
    {
        var transport = new Panel { BackColor = Theme.BgSurface, Height = 56, Dock = DockStyle.Top, Padding = new Padding(10, 0, 8, 0) };
        var left = Row(572, DockStyle.Left, 12);
        _btnPlay.Width = 72;
        _btnPlay.Text = T("▶  Play");
        _btnLoop.Width = 49;
        _click = Button("Click", 49, "Metronome · Ctrl+M", ToggleClick, 30);
        _click.IsToggle = true;
        _clockReadout.Size = new Size(115, 30);
        _clockReadout.Font = Theme.Time;
        _clockReadout.ForeColor = Theme.Accent;
        _clockReadout.BackColor = Theme.BgWindow;
        _clockReadout.Margin = new Padding(4, 0, 8, 0);
        var bpm = WrapInline("BPM", _bpm, topPad: 8);
        // The time signature sits beside the tempo, as in a DAW: one click changes the bars of the slot.
        _meterButton = Theme.CreateButton(MeterCaption(), (owner, _) => MeterMenu((Control)owner!), 50, 30,
            "Time signature and pickup of this slot", _tips);
        _meterButton.AccessibleName = T("Time signature");
        Theme.WidenFor(_meterButton, "12/8 ▾");
        left.Controls.AddRange([_btnPlay, Button("Stop", 44, "Stop and rewind", StopPlayback, 30),
            Button("Rew", 42, "Rewind", Rewind, 30), _btnLoop, _click, _clockReadout, bpm,
            _tapButton = Button("Tap", 43, "Tap the pulse to set BPM", TapTempo, 30), _meterButton]);
        var right = Row(223, DockStyle.Right, 12);
        _btnToneMode.Height = 30;
        _volumeSlider.Margin = new Padding(1, 2, 8, 0);
        _volumeSlider.Width = 66;
        right.Controls.AddRange([_btnToneMode, _volumeSlider, _createButton = Popup("Create ▾", 84, "Generate · MIDI · RTTTL · ABC · G-code", ComposeMenu)]);
        var scope = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 9, 10, 10) };
        _visualizer.Dock = DockStyle.Fill;
        scope.Controls.Add(_visualizer);
        scope.Resize += (_, _) => _visualizer.Visible = scope.Width >= LogicalToDeviceUnits(86);
        Theme.WidenFor(_btnPlay, "▶  Play", "Pause");
        Theme.WidenFor(_btnToneMode, "Soft", "Piezo", "Buzzer");
        transport.Controls.AddRange([scope, Fitted(left), Fitted(right)]);
        return transport;
    }

    private Control BuildEditorCard()
    {
        var card = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgCanvas, Padding = new Padding(1) };
        _rollToolbar = new Panel { Dock = DockStyle.Top, Height = 49, BackColor = Theme.BgSubBar, Padding = new Padding(10, 0, 8, 0) };
        var left = Row(475, DockStyle.Left, 10);
        _tools = [Button("Draw", 52, "Place and resize notes · F2", () => SetTool(RollTool.Draw)),
            Button("Select", 56, "Drag a selection · F3", () => SetTool(RollTool.Select)),
            Button("Slice", 50, "Split notes · F4", () => SetTool(RollTool.Slice))];
        foreach (var tool in _tools) tool.IsToggle = true;
        left.Controls.AddRange(_tools);
        _snap.Width = 64;
        _scale.Width = 84;
        _scaleRoot.Width = 47;
        foreach (var box in new[] { _snap, _scaleRoot, _scale }) box.Margin = new Padding(0, 2, 4, 0);
        _keyLock = Button("Lock", 47, "Constrain new notes to this scale", ToggleKeyLock);
        _keyLock.IsToggle = true;
        left.Controls.AddRange([Separator(23), GroupTag("GRID"), _snap, _scaleRoot, _scale, _keyLock]);
        var right = Row(305, DockStyle.Right, 10);
        _colourButton = Button("Colour", 52, "One colour per pitch (C, C#, D…) · click for a single colour", ToggleColorByPitch);
        _colourButton.IsToggle = true;
        _colourButton.Toggled = _pianoRoll.ColorByPitch;
        _btnRest = Button("Rest", 44, "Step rest", _pianoRoll.InsertStepRest);
        _btnRest.Enabled = false;
        foreach (var b in new[] { _btnStep, _btnUndo, _btnRedo }) b.Height = 29;
        right.Controls.AddRange([_btnStep, _btnRest, _btnUndo, _btnRedo,
            Button("Fit", 40, "Fit entire score · Shift+F", _pianoRoll.FitToMelody), _colourButton]);
        _rollToolbar.Controls.AddRange([Fitted(left), Fitted(right)]);
        ConfigureOverview();
        card.Controls.AddRange([_pianoRoll, BuildInspector(), _map, _rollToolbar]);
        return card;
    }

    private Control BuildInspector()
    {
        var row = new Panel { Dock = DockStyle.Bottom, Height = 49, BackColor = Theme.BgSurface, Padding = new Padding(10, 0, 6, 0) };
        _scope.Dock = DockStyle.Fill;
        _scope.Font = Theme.UiSmallBold;
        _scope.TextAlign = ContentAlignment.MiddleLeft;
        var actions = Row(638, DockStyle.Right, 10);
        _rangeButton = Button("Loop sel.", 76, "Loop the selected phrase · L", () =>
        {
            if (_pianoRoll.LoopRegion.HasValue) _pianoRoll.SetLoop(null);
            else RangeFromSelection();
        });
        _rangeButton.IsToggle = true;
        _compare = Popup("A/B ▾", 58, "Capture and compare a reference", CompareMenu);
        _compare.IsToggle = true;
        DarkButton Transform(string label, int width, PhraseEdit edit)
        {
            var b = Button(label, width, F("{0} · hover to preview", T(PianoRollControl.Describe(edit))), () => _pianoRoll.ApplyPhraseEdit(edit));
            b.MouseEnter += (_, _) => _pianoRoll.ApplyPhraseEdit(edit, preview: true);
            b.MouseLeave += (_, _) => _pianoRoll.EndTransformPreview();
            return b;
        }
        actions.Controls.AddRange([Button("Listen", 56, "Play the selected phrase · Ctrl+Space", ListenSelection),
            _rangeButton, Transform("−1", 34, PhraseEdit.Down), Transform("+1", 34, PhraseEdit.Up),
            Transform("÷2", 34, PhraseEdit.Faster), Transform("×2", 34, PhraseEdit.Slower), Transform("Rev", 42, PhraseEdit.Reverse),
            Transform("Quantize", 70, PhraseEdit.Quantize), Popup("Edit ▾", 57, "All phrase tools", owner => ShowEditMenu(owner)),
            _compare, Button("Ctrl + K", 77, "Quick actions · Ctrl+K", CommandPalette)]);
        Theme.WidenFor(_rangeButton, "Loop sel.", "Clear A–B");
        row.Controls.AddRange([_scope, Fitted(actions)]);
        return row;
    }

    private void ConfigureOverview()
    {
        _map.Dock = DockStyle.Top;
        _map.Height = 38;
        _map.BackColor = Theme.BgWindow;
        _map.Cursor = Cursors.Hand;
        _map.AccessibleName = T("Timeline navigator");
        Tip(_map, "Click to seek, drag to scroll, double-click to fit. Shift-drag the ruler below to loop.");
        _map.Paint += DrawOverview;
        double Beat(int x) => Math.Clamp((x - LogicalToDeviceUnits(65)) / Math.Max(1.0, _map.Width - LogicalToDeviceUnits(78)), 0, 1) * _pianoRoll.TotalBeats;
        _map.MouseDown += (_, e) =>
        {
            _mapAnchor = e.X;
            _mapDragged = false;
            if (e.Clicks == 2) _pianoRoll.FitToMelody();
        };
        _map.MouseMove += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || Math.Abs(e.X - _mapAnchor) < 4) return;
            _mapDragged = true;
            _pianoRoll.PanTo(Beat(e.X));
        };
        _map.MouseUp += (_, e) =>
        {
            if (!_mapDragged && e.Button == MouseButtons.Left) _pianoRoll.Seek(Beat(e.X));
        };
    }

    private void DrawOverview(object? sender, PaintEventArgs e)
    {
        int x0 = LogicalToDeviceUnits(65);
        int w = _map.Width - LogicalToDeviceUnits(78);
        int h = _map.Height;
        if (w <= 0 || h < 10) return;
        var g = e.Graphics;
        TextRenderer.DrawText(g, T("MAP"), Theme.UiSmallBold, new Rectangle(0, 0, x0, h), Theme.TextMuted,
            TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        var notes = _pianoRoll.Timeline;
        double beats = _pianoRoll.TotalBeats;
        if (beats <= 0) return;
        int X(double beat) => x0 + (int)Math.Round(w * Math.Clamp(beat / beats, 0, 1));
        var view = _pianoRoll.ViewportBeats;
        var rect = new Rectangle(X(view.Start), 3, Math.Max(1, X(view.End) - X(view.Start)), h - 7);
        using var backdrop = new SolidBrush(Theme.BgControl);
        using var frame = new Pen(Theme.BorderStrong);
        g.FillRectangle(backdrop, rect);
        g.DrawRectangle(frame, rect);
        if (_pianoRoll.LoopRegion is { } loop)
        {
            using var range = new SolidBrush(Theme.AccentSoft);
            g.FillRectangle(range, X(loop.Start), 3, X(loop.End) - X(loop.Start), h - 7);
        }
        var selected = _pianoRoll.Selection;
        if (notes.Count > 0)
        {
            int low = notes.Min(n => n.Midi), high = notes.Max(n => n.Midi);
            using var fill = new SolidBrush(Theme.Accent);
            using var muted = new SolidBrush(Color.FromArgb(112, 149, 143));
            using var pitch = new SolidBrush(Theme.Accent);
            foreach (var n in notes)
            {
                int y = high == low ? h / 2 : 7 + (h - 17) * (high - n.Midi) / (high - low);
                bool hot = selected is not { } s || n.StartBeat >= s.Start && n.EndBeat <= s.End;
                var brush = hot ? fill : muted;
                if (_pianoRoll.ColorByPitch)
                {
                    // The map uses the same pitch colours as the grid; unselected notes are dimmed.
                    var colour = PianoRollControl.PitchColor(n.Midi, false);
                    pitch.Color = hot ? colour : Color.FromArgb(110, colour);
                    brush = pitch;
                }
                g.FillRectangle(brush, X(n.StartBeat), y, Math.Max(1, X(n.EndBeat) - X(n.StartBeat) - 2), 3);
            }
        }
        if (_pianoRoll.PlayheadBeat >= 0)
        {
            int x = X(_pianoRoll.PlayheadBeat);
            g.DrawLine(Pens.White, x, 0, x, h);
        }
    }

    private Control BuildDeployDeck()
    {
        var deck = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 72,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(0, 8, 0, 0),
            BackColor = Theme.BgWindow,
        };
        // One stretching row keeps both cards inside the deck instead of auto-sizing past it.
        deck.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        deck.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54.5f));
        deck.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 8));
        deck.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45.5f));

        // Left Card: Printer Connection
        var connBody = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(2, 3, 2, 0),
            BackColor = Color.Transparent,
        };
        connBody.Controls.Add(WrapInline("IP", _host, topPad: 5));
        _btnFindIp.Margin = new Padding(0, 0, 5, 0);
        connBody.Controls.Add(_btnFindIp);
        connBody.Controls.Add(WrapInline("USER", _user, topPad: 5));
        connBody.Controls.Add(WrapInline("PASS", _password, topPad: 5));

        var connCard = BuildStudioCard("PRINTER CONNECTION (SSH / MOONRAKER :7125)", connBody);

        // Right Card: Actions
        var actionBody = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Padding = new Padding(2, 1, 2, 0),
            BackColor = Color.Transparent,
        };
        actionBody.Controls.Add(Theme.CreateButton("Install Pack", async (_, _) => await SendPackAsync(), width: 101, height: 30, "Review and install non-empty slots in one operation", _tips, primary: true));
        actionBody.Controls.Add(Theme.CreateButton("Install Slot", async (_, _) => await SendActiveSlotAsync(), width: 88, height: 30, "Install only the active slot tab", _tips));
        actionBody.Controls.Add(Theme.CreateButton("Test", async (_, _) => await (ModifierKeys.HasFlag(Keys.Shift) ? PreviewOnPrinterAsync() : TestAsync()),
            width: 52, height: 30, "Play the installed sound of this slot on the printer. Shift+click plays the draft instead, without installing it.", _tips));
        actionBody.Controls.Add(Theme.CreateButton("Read", async (_, _) => await ReadDeviceAsync(), width: 54, height: 30, "Read the sounds installed on the printer (allowed while printing)", _tips));
        actionBody.Controls.Add(Theme.CreateButton("⋯", (sender, _) => DeviceMenu((Control)sender!), width: 32, height: 30, "More printer actions", _tips));

        _printerActions = actionBody;
        var actionCard = BuildStudioCard("DEVICE  /  INSTALLED SOUNDS", actionBody);

        deck.Controls.Add(connCard, 0, 0);
        deck.Controls.Add(actionCard, 2, 0);
        var panel = new Panel { Dock = DockStyle.Bottom, Height = 105, BackColor = Theme.BgWindow };
        var strip = new Panel { Dock = DockStyle.Top, Height = 34, Padding = new Padding(4, 6, 0, 0) };
        _printerStatus.Dock = DockStyle.Fill;
        _printerStatus.TextAlign = ContentAlignment.MiddleLeft;
        _printerStatus.Font = Theme.UiSmallBold;
        _printerStatus.AutoEllipsis = true;
        _reconnect = Theme.CreateButton("Reconnect", async (_, _) => await ReconnectAsync(), width: 86, height: 26);
        var guide = Theme.CreateButton("Diagnostics", (_, _) => ShowDiagnostics(), width: 92, height: 26);
        _deviceDeck = deck;
        _deviceToggle = Button("Printer  ▴", 94, "Show or hide connection and installation controls", () => ShowDrawer(!_drawerOpen), 26);
        Theme.WidenFor(_deviceToggle, "Printer  ▴", "Printer  ▾");
        Theme.WidenFor(_btnFindIp, "Find", "Stop");
        _deviceToggle.IsToggle = true;
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 290, WrapContents = false };
        buttons.Controls.AddRange([_reconnect, guide, _deviceToggle]);
        strip.Controls.Add(_printerStatus);
        strip.Controls.Add(buttons);
        panel.Controls.AddRange([strip, deck]);
        SetConnectionState(T("Not checked"), T("No device selected"), ConnectionTone.Muted);
        return panel;
    }

    private static Panel BuildStudioCard(string caption, Control body)
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.BgSurface,
            Padding = new Padding(10, 5, 10, 6),
            Margin = new Padding(0),
        };
        card.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = Theme.RoundedRect(new Rectangle(0, 0, card.Width - 1, card.Height - 1), 6);
            using var pen = new Pen(Theme.Border, 1f);
            e.Graphics.DrawPath(pen, path);
        };

        var header = new Label
        {
            Dock = DockStyle.Top,
            Height = 14,
            Text = T(caption),
            UseMnemonic = false,
            ForeColor = Theme.TextHint,
            Font = new Font("Segoe UI", 6.5f, FontStyle.Bold),
            BackColor = Color.Transparent,
        };

        var host = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 3, 0, 0), BackColor = Color.Transparent };
        host.Controls.Add(body);

        card.Controls.Add(host);
        card.Controls.Add(header);
        return card;
    }

    private static Label GroupTag(string text) => new()
    {
        Text = T(text),
        ForeColor = Theme.TextHint,
        Font = new Font("Segoe UI", 6.5f, FontStyle.Bold),
        AutoSize = true,
        Margin = new Padding(0, 8, 6, 0),
    };

    private Control BuildStatusBar()
    {
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 25,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Theme.BgWindow,
            Padding = new Padding(12, 3, 12, 3),
        };
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26));

        foreach (var status in new[] { _statusLeft, _statusHover, _statusRight })
        {
            status.AutoSize = false;
            status.AutoEllipsis = true;
        }
        _statusLeft.Dock = DockStyle.Fill; _statusLeft.TextAlign = ContentAlignment.MiddleLeft;
        _statusHover.Dock = DockStyle.Fill; _statusHover.TextAlign = ContentAlignment.MiddleCenter;
        _statusRight.Dock = DockStyle.Fill; _statusRight.TextAlign = ContentAlignment.MiddleRight;

        bar.Controls.Add(_statusLeft, 0, 0);
        bar.Controls.Add(_statusHover, 1, 0);
        bar.Controls.Add(_statusRight, 2, 0);
        bar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border, 1f);
            e.Graphics.DrawLine(pen, 0, 0, bar.Width, 0);
        };
        return bar;
    }

    private static Control WrapInline(string label, Control control, int topPad = 6)
    {
        var inline = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, 0, 3, 0), BackColor = Color.Transparent };
        inline.Controls.Add(new Label { Text = T(label), ForeColor = Theme.TextMuted, Font = Theme.UiSmallBold, AutoSize = true, Margin = new Padding(0, topPad, 4, 0) });
        // A screen reader names the field after its caption when nothing more precise is set.
        if (string.IsNullOrWhiteSpace(control.AccessibleName)) control.AccessibleName = T(label);
        control.Margin = new Padding(0, 2, 2, 0);
        inline.Controls.Add(control);
        return inline;
    }

    private static Control Separator(int height = 22) => new Panel { Width = 1, Height = height, BackColor = Theme.Border, Margin = new Padding(5, 3, 9, 0) };

    // --- Slot Management ---
    private void SaveActiveSlotFromRoll()
    {
        if (_suppressSlotSave) return;
        _document.Update(ActiveSlot, CurrentMelody());
        UpdateDirtyIndicators();
        ScheduleRecovery();
    }

    private void SwitchSlot(int index, bool savePrevious)
    {
        if (index < 0 || index >= SoundPackDocument.SlotCount || (savePrevious && index == ActiveSlot)) return;
        StopPlayback();
        if (savePrevious) SaveActiveSlotFromRoll();

        _document.Select(index);
        _transport.Loop = _btnLoop.Toggled = false;
        for (int i = 0; i < _slotTabs.Length; i++)
            _slotTabs[i].Toggled = i == index;

        _suppressSlotSave = true;
        try { _pianoRoll.SwitchSlot(index, _document[index]); }
        finally { _suppressSlotSave = false; }
        UpdateDirtyIndicators();
        UpdateReference();
        ScheduleRecovery();
        UpdateMetrics();
        SetStatus(F("Editing slot: {0} (mode {1})", SlotName(index), index + 1));
    }

    // --- Executable-Directory Melody Library ---
    private static string AppDir => AppContext.BaseDirectory;
    // The import tests use an isolated library; normal sessions use the folder next to the application.
    internal string UserMelodiesDir { get; init; } = Path.Combine(AppContext.BaseDirectory, "Melodies");

    private void RefreshUserLibrary()
    {
        var loaded = new List<MelodyPresets.Preset>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void ScanFolder(string folder)
        {
            if (!Directory.Exists(folder)) return;
            foreach (var file in Directory.EnumerateFiles(folder).OrderBy(f => f))
            {
                string name = Path.GetFileName(file);
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!seenPaths.Add(file)) continue;

                try
                {
                    Melody? m = ext switch
                    {
                        ".json" => Melody.FromJson(File.ReadAllText(file)),
                        ".mid" or ".midi" => MelodyStudioTools.ImportMidiFile(file),
                        _ => null,
                    };
                    if (m == null || m.Notes.Count == 0) continue;

                    // The bars travel with the notes, so loading or duplicating the file keeps them.
                    loaded.Add(new MelodyPresets.Preset(
                        Path.GetFileNameWithoutExtension(file),
                        Math.Clamp(m.Bpm, 30, 300),
                        m.Notes.ToArray(),
                        IsUser: true,
                        FilePath: file) { Meter = m.Meter, Pickup = m.Pickup });
                }
                catch { }
            }
        }

        ScanFolder(AppDir);
        ScanFolder(UserMelodiesDir);
        _browser.SetUserPresets(loaded);
    }

    private string SaveMelodyToLibrary(string rawName, Melody melody)
    {
        string targetPath = MelodyLibrary.Import(UserMelodiesDir, rawName, melody);
        RefreshUserLibrary();
        return targetPath;
    }

    // --- Drag & Drop / Open ---
    private void OnFileDragEnter(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
            e.Effect = DragDropEffects.Copy;
    }

    private void OnFileDrop(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            ImportFileByPath(files[0]);
    }

    private void ImportFileByPath(string path)
    {
        try
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".sparkpack") { OpenPack(path); return; }
            if (ext is ".musicxml" or ".mxl" or ".xml") { ImportMusicXml(path, ask: false); return; }
            string report = "";
            Melody loaded;
            if (ext is ".mid" or ".midi")
            {
                var score = MelodyStudioTools.ReadMidi(File.ReadAllBytes(path));
                using var dialog = new MidiImportDialog(score, Path.GetFileName(path), m => StartPlayback(0, m), StopPlayback);
                Theme.ApplyDarkTitleBar(dialog);
                if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result is not { } converted) return;
                loaded = converted;
                report = dialog.Report;
            }
            else if (ext == ".wav")
            {
                StopPlayback();
                using var dialog = BuildWavImportDialog(path);
                if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result?.Melody is not { } converted) return;
                loaded = converted;
                report = dialog.ImportReport;
            }
            else if (ext is ".gcode" or ".gco" or ".g")
            {
                var tune = GcodeTones.Import(File.ReadLines(path));
                loaded = tune.Melody;
                report = tune.Report;
            }
            else if (ext == ".abc")
            {
                // A collection opens the import dialog to choose the tune.
                string abc = File.ReadAllText(path);
                if (AbcNotation.Tunes(abc).Count > 1)
                {
                    OpenAbcDialog(abc);
                    return;
                }
                var tune = AbcNotation.Import(abc, _abcRepeats);
                loaded = tune.Melody;
                report = tune.Report;
            }
            else loaded = Melody.FromJson(File.ReadAllText(path));
            CommitFileImport(path, loaded, report);
        }
        catch (Exception ex)
        {
            SetStatus(F("Import error: {0}", ex.Message));
        }
    }

    /// <summary>Save only the accepted score. A failed library write must leave the editor untouched.</summary>
    internal void CommitFileImport(string path, Melody loaded, string report)
    {
        string savedPath = SaveMelodyToLibrary(Path.GetFileNameWithoutExtension(path), loaded);
        ReplaceComposition(loaded);
        SetStatus(F("Imported {0}. Ctrl+Z restores the previous melody.", Path.GetFileName(savedPath)) + " " + report);
    }

    // --- Keyboard Shortcuts ---
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.F11) { ToggleFocus(); e.SuppressKeyPress = true; return; }
        if (e.KeyCode == Keys.F1) { ShowShortcuts(); e.SuppressKeyPress = true; return; }
        if (e.Control && e.KeyCode == Keys.K) { CommandPalette(); e.SuppressKeyPress = true; return; }
        if (e.Control && e.KeyCode is Keys.D1 or Keys.D2 or Keys.D3)
        {
            SwitchSlot((int)e.KeyCode - (int)Keys.D1, true);
            e.SuppressKeyPress = true;
            return;
        }
        if (e.Control && e.Shift && e.KeyCode == Keys.S) { SavePack(); e.SuppressKeyPress = true; return; }
        if (e.Control && e.Shift && e.KeyCode == Keys.O) { OpenPack(); e.SuppressKeyPress = true; return; }
        if (e.Control && e.KeyCode == Keys.S) { SaveJson(); e.SuppressKeyPress = true; return; }
        if (e.Control && e.KeyCode == Keys.O) { OpenJson(); e.SuppressKeyPress = true; return; }
        if (ActiveControl is TextBox or NumericUpDown || _browser.ContainsFocus && e.KeyCode != Keys.Space)
        {
            base.OnKeyDown(e);
            return;
        }
        if (e.Control && e.KeyCode == Keys.Space) { ListenSelection(); e.SuppressKeyPress = true; return; }
        if (e.KeyCode == Keys.Space && ActiveControl is not ComboBox)
        {
            TogglePlay();
            e.SuppressKeyPress = true;
            return;
        }
        if (ActiveControl is ComboBox) { base.OnKeyDown(e); return; }
        Action? command = e.KeyData switch
        {
            Keys.F2 => () => SetTool(RollTool.Draw),
            Keys.F3 => () => SetTool(RollTool.Select),
            Keys.F4 => () => SetTool(RollTool.Slice),
            Keys.Escape => _pianoRoll.SelectNone,
            Keys.L => RangeFromSelection,
            Keys.Shift | Keys.L => () => _pianoRoll.SetLoop(null),
            Keys.F => _pianoRoll.ZoomToSelection,
            Keys.Shift | Keys.F => _pianoRoll.FitToMelody,
            Keys.Control | Keys.M => ToggleClick,
            Keys.Control | Keys.J => () => _pianoRoll.JoinSelected(),
            Keys.Control | Keys.Q => () => _pianoRoll.ApplyPhraseEdit(PhraseEdit.Quantize),
            Keys.Control | Keys.Shift | Keys.V => () => _pianoRoll.InsertClipboard(_transport.SeekBeat),
            Keys.Alt | Keys.A => PreviewReference,
            Keys.Alt | Keys.B => () => StartPlayback(0),
            Keys.Control | Keys.Shift | Keys.A => PinReference,
            Keys.Enter when _pianoRoll.Focused && _pianoRoll.SingleNote != null => NoteProperties,
            _ => null,
        };
        if (command != null)
        {
            e.SuppressKeyPress = true;
            command();
            return;
        }
        if (e.Control && e.Shift && e.KeyCode == Keys.Z) { _pianoRoll.Redo(); e.Handled = true; return; }
        if (e.Control && e.KeyCode == Keys.Z) { _pianoRoll.Undo(); e.Handled = true; return; }
        if (e.Control && e.KeyCode == Keys.Y) { _pianoRoll.Redo(); e.Handled = true; return; }

        if (!e.Control && !e.Alt && KeyboardMidiMap.TryGetValue(e.KeyCode, out int midi))
        {
            _pianoRoll.InsertStepNote(midi);
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        base.OnKeyDown(e);
    }

    private Melody CurrentMelody() => _pianoRoll.ExportToMelody((int)_bpm.Value);

    private void ReplaceComposition(Melody melody)
    {
        melody.Validate(allowEmpty: false);
        StopPlayback();
        _pianoRoll.ReplaceWith(melody);
        _transport.Loop = _btnLoop.Toggled = false;
    }

    private void LoadPresetIntoActiveSlot(MelodyPresets.Preset preset, bool previewOnly)
    {
        var melody = MelodyPresets.ToMelody(preset);
        if (previewOnly)
        {
            _tourPreviewed = true;
            SetStatus(F("Preview only · {0} · slot unchanged", preset.Title));
            StartPlayback(0, melody);
            return;
        }
        ReplaceComposition(melody);
        _session.Remember(preset.Key);
        _browser.SetSession(_session);
        if (_overlayLibrary && _browser.Visible) ToggleBrowser();
        _pianoRoll.Focus();
        SetStatus(F("Loaded {0}. Ctrl+Z restores the previous melody.", preset.Title));
    }

    private void GenerateMelody(MelodyMood mood)
    {
        ReplaceComposition(MelodyStudioTools.Generate(mood));
        SetStatus(F("Generated a {0} melody. Ctrl+Z restores the previous melody.", T(MoodOptions.First(m => m.Mood == mood).Label)));
        StartPlayback(0);
    }

    private void OpenRtttlDialog()
    {
        string sample = "Demo:d=4,o=5,b=150:8c,8e,8g,8b,c6.";
        try
        {
            // Ringtone text copied from a website is picked up automatically.
            string clip = Clipboard.ContainsText() ? Clipboard.GetText().Trim() : "";
            if (clip.Length < 4000 && System.Text.RegularExpressions.Regex.IsMatch(clip, @"^[^:\r\n]{0,40}:[^:]*\b[dob]\s*=\s*\d+[^:]*:\s*\S"))
                sample = clip;
        }
        catch (System.Runtime.InteropServices.ExternalException) { }

        using var dialog = StudioDialog("Import RTTTL ringtone", 504, 162);
        var label = new Label { Text = T("RTTTL text, for example  Name:d=4,o=5,b=120:c,e,g,c6"), Location = new Point(14, 14), AutoSize = true, ForeColor = Theme.TextSecondary };
        var input = new TextBox
        {
            Location = new Point(14, 38), Size = new Size(476, 66), Multiline = true, ScrollBars = ScrollBars.Vertical,
            BackColor = Theme.BgControl, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle,
            Font = Theme.MonoSmall, Text = sample,
        };
        var ok = Theme.CreateButton("Import", (_, _) => dialog.DialogResult = DialogResult.OK, width: 84, height: 30, primary: true);
        ok.Location = new Point(406, 118);
        var cancel = Theme.CreateButton("Cancel", (_, _) => dialog.DialogResult = DialogResult.Cancel, width: 76, height: 30);
        cancel.Location = new Point(322, 118);
        dialog.Controls.AddRange([label, input, cancel, ok]);
        dialog.CancelButton = cancel;
        Theme.ApplyDarkTitleBar(dialog);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            var melody = MelodyStudioTools.ParseRtttl(input.Text);
            string name = input.Text.Split(':').FirstOrDefault()?.Trim() ?? "rtttl_melody";
            string savedPath = SaveMelodyToLibrary(name, melody);
            ReplaceComposition(melody);
            SetStatus(F("Imported {0}. Ctrl+Z restores the previous melody.", Path.GetFileName(savedPath)));
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            SetStatus(F("RTTTL error: {0}", ex.Message));
        }
    }

    private const string GcodeFilter = "G-code (*.gcode;*.gco;*.g;*.txt)|*.gcode;*.gco;*.g;*.txt";

    /// <summary>M300 tunes of Marlin and Klipper printers, pasted (also from the clipboard) or read from a file.</summary>
    private void OpenGcodeDialog()
    {
        string sample = "; Arpeggio\nM300 S523 P150\nM300 S659 P150\nM300 S784 P150\nM300 S1047 P400";
        try
        {
            // A tune copied from a website is picked up automatically.
            string clip = Clipboard.ContainsText() ? Clipboard.GetText() : "";
            if (GcodeTones.LooksLikeTones(clip)) sample = clip.Trim();
        }
        catch (System.Runtime.InteropServices.ExternalException) { }

        string? file = null;
        using var dialog = BuildGcodeImportDialog(sample, chosen => file = chosen, out var input);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            var tune = file != null ? GcodeTones.Import(File.ReadLines(file)) : GcodeTones.Import(input.Text);
            string name = tune.Name ?? (file != null ? Path.GetFileNameWithoutExtension(file) : T("M300 tune"));
            string savedPath = SaveMelodyToLibrary(name.Length > 40 ? name[..40] : name, tune.Melody);
            ReplaceComposition(tune.Melody);
            SetStatus(F("Imported {0}. Ctrl+Z restores the previous melody.", Path.GetFileName(savedPath)) + " " + tune.Report);
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            SetStatus(F("G-code error: {0}", ex.Message));
        }
    }

    /// <summary>Pasted G-code, or a file picked with Open file…, which closes the dialog with OK.</summary>
    internal Form BuildGcodeImportDialog(string sample, Action<string> fileChosen, out TextBox input)
    {
        var dialog = StudioDialog("Import G-code M300", 520, 300);
        var label = new Label
        {
            Text = T("M300 tones from Marlin or Klipper G-code, for example  M300 S440 P200"),
            Location = new Point(14, 14), AutoSize = true, ForeColor = Theme.TextSecondary,
        };
        var box = new TextBox
        {
            Location = new Point(14, 38), Size = new Size(492, 200), Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false,
            BackColor = Theme.BgControl, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle,
            Font = Theme.MonoSmall, MaxLength = 0, Text = sample.Replace("\r\n", "\n").Replace("\n", "\r\n"),
            AccessibleName = T("G-code M300 tune"),
        };
        var open = Theme.CreateButton("Open file…", (_, _) =>
        {
            using var browse = new OpenFileDialog { Filter = T(GcodeFilter) };
            if (browse.ShowDialog(dialog) != DialogResult.OK) return;
            fileChosen(browse.FileName);
            dialog.DialogResult = DialogResult.OK;
        }, width: 104, height: 30);
        open.Location = new Point(14, 254);
        var ok = Theme.CreateButton("Import", (_, _) => dialog.DialogResult = DialogResult.OK, width: 84, height: 30, primary: true);
        ok.Location = new Point(dialog.ClientSize.Width - 14 - ok.Width, 254);
        var cancel = Theme.CreateButton("Cancel", (_, _) => dialog.DialogResult = DialogResult.Cancel, width: 76, height: 30);
        cancel.Location = new Point(ok.Left - 8 - cancel.Width, 254);
        dialog.Controls.AddRange([label, box, open, cancel, ok]);
        dialog.CancelButton = cancel;
        Theme.ApplyDarkTitleBar(dialog);
        input = box;
        return dialog;
    }

    private const string AbcFilter = "ABC notation (*.abc;*.txt)|*.abc;*.txt";
    private const string AbcSample = "X:1\nT:Ode to Joy\nM:4/4\nL:1/4\nQ:1/4=120\nK:D\nFFGA|AGFE|DDEF|F>EE2|]";
    private bool _abcRepeats;

    private void OpenAbcDialog() => OpenAbcDialog(null);

    /// <summary>ABC tunes pasted, copied from a website or read from a file; a collection lists its tunes.</summary>
    private void OpenAbcDialog(string? text)
    {
        string sample = text ?? AbcSample;
        if (text == null)
        {
            try
            {
                // A tune copied from a website is picked up automatically.
                string clip = Clipboard.ContainsText() ? Clipboard.GetText() : "";
                if (AbcNotation.LooksLikeAbc(clip)) sample = clip.Trim();
            }
            catch (System.Runtime.InteropServices.ExternalException) { }
        }
        var (dialog, _, tunes, repeats) = BuildAbcImportDialog(sample);
        using (dialog)
        {
            if (dialog.ShowDialog(this) != DialogResult.OK || tunes.SelectedItem is not AbcTune tune) return;
            _abcRepeats = repeats.Checked;
            try
            {
                var result = AbcNotation.Import(tune.Text, _abcRepeats);
                string name = result.Title ?? T("ABC tune");
                string savedPath = SaveMelodyToLibrary(name.Length > 40 ? name[..40] : name, result.Melody);
                ReplaceComposition(result.Melody);
                SetStatus(F("Imported {0}. Ctrl+Z restores the previous melody.", Path.GetFileName(savedPath)) + " " + result.Report);
            }
            catch (Exception ex) when (ex is FormatException or InvalidDataException or IOException or UnauthorizedAccessException)
            {
                SetStatus(F("ABC error: {0}", ex.Message));
            }
        }
    }

    /// <summary>ABC text with a choice among its tunes; Open file… loads a tune or a whole collection.</summary>
    internal (Form Dialog, TextBox Input, ComboBox Tunes, CheckBox Repeats) BuildAbcImportDialog(string sample)
    {
        var dialog = StudioDialog("Import ABC notation", 560, 352);
        var label = new Label
        {
            Text = T("ABC tune, for example from thesession.org:  X:1  T:Name  K:G  and the notes"),
            Location = new Point(14, 14), AutoSize = true, ForeColor = Theme.TextSecondary,
        };
        var box = new TextBox
        {
            Location = new Point(14, 38), Size = new Size(532, 200), Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false,
            BackColor = Theme.BgControl, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle,
            Font = Theme.MonoSmall, MaxLength = 0, AccessibleName = T("ABC notation"),
        };
        var tuneLabel = new Label { Text = T("Tune"), Location = new Point(14, 256), AutoSize = true, ForeColor = Theme.TextSecondary };
        var tunes = Theme.CreateComboBox(300);
        tunes.Location = new Point(70, 252);
        tunes.AccessibleName = T("Tune");
        var repeats = new CheckBox { Text = T("Play repeats"), Checked = _abcRepeats, AutoSize = true, Location = new Point(388, 255) };
        var ok = Theme.CreateButton("Import", (_, _) => dialog.DialogResult = DialogResult.OK, width: 84, height: 30, primary: true);
        ok.Location = new Point(dialog.ClientSize.Width - 14 - ok.Width, 306);
        var cancel = Theme.CreateButton("Cancel", (_, _) => dialog.DialogResult = DialogResult.Cancel, width: 76, height: 30);
        cancel.Location = new Point(ok.Left - 8 - cancel.Width, 306);
        box.TextChanged += (_, _) =>
        {
            tunes.BeginUpdate();
            tunes.Items.Clear();
            foreach (var tune in AbcNotation.Tunes(box.Text)) tunes.Items.Add(tune);
            tunes.EndUpdate();
            if (tunes.Items.Count > 0) tunes.SelectedIndex = 0;
            tunes.Enabled = tunes.Items.Count > 1;
            ok.Enabled = tunes.Items.Count > 0;
        };
        box.Text = sample.Replace("\r\n", "\n").Replace("\n", "\r\n");
        var open = Theme.CreateButton("Open file…", (_, _) =>
        {
            using var browse = new OpenFileDialog { Filter = T(AbcFilter) };
            if (browse.ShowDialog(dialog) != DialogResult.OK) return;
            try
            {
                box.Text = File.ReadAllText(browse.FileName).Replace("\r\n", "\n").Replace("\n", "\r\n");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SetStatus(F("ABC error: {0}", ex.Message));
            }
        }, width: 104, height: 30);
        open.Location = new Point(14, 306);
        dialog.Controls.AddRange([label, box, tuneLabel, tunes, repeats, open, cancel, ok]);
        dialog.CancelButton = cancel;
        Theme.ApplyDarkTitleBar(dialog);
        return (dialog, box, tunes, repeats);
    }

    private void OpenMidiFile()
    {
        using var dlg = new OpenFileDialog { Filter = T("MIDI files (*.mid;*.midi)|*.mid;*.midi") };
        if (dlg.ShowDialog() == DialogResult.OK)
            ImportFileByPath(dlg.FileName);
    }

    private void ToggleBrowser()
    {
        bool show = !_browser.Visible;
        if (!_overlayLibrary) _libraryOpen = show;
        _browser.Visible = _btnBrowser.Toggled = show;
    }

    private void ToggleLoop()
    {
        _btnLoop.Toggled = _transport.Loop = !_transport.Loop;
        if (_transport.DraftPlaying) StartPlayback(_previewer.CurrentBeat);
        else if (_previewer.IsPaused) StopPlayback();
        SetStatus(_transport.Loop ? T("Loop enabled · Shift-drag the ruler to restrict the range.") : T("Loop off."));
    }

    private void ToggleStepRecord()
    {
        bool next = !_pianoRoll.StepRecordEnabled;
        _pianoRoll.StepRecordEnabled = next;
        _btnStep.Toggled = next;
        _btnRest.Enabled = next;
        SetStatus(next ? "STEP REC ON · Click keys or press Z-M / Q-I to record." : "STEP REC OFF");
    }

    private void ToggleToneMode() => SetToneMode(_previewer.ToneMode switch
    {
        PreviewToneMode.Soft => PreviewToneMode.Piezo,
        PreviewToneMode.Piezo => PreviewToneMode.Buzzer,
        _ => PreviewToneMode.Soft,
    });

    private void SetToneMode(PreviewToneMode mode, bool announce = true)
    {
        _previewer.ToneMode = mode;
        _btnToneMode.Text = mode switch
        {
            PreviewToneMode.Piezo => T("Piezo"),
            PreviewToneMode.Buzzer => T("Buzzer"),
            _ => T("Soft"),
        };
        _btnToneMode.Toggled = mode != PreviewToneMode.Soft;
        if (!announce) return;
        SetStatus(mode switch
        {
            PreviewToneMode.Piezo => T("Preview tone: Piezo (raw buzzer square wave)."),
            PreviewToneMode.Buzzer when _previewer.Profile.Measured => T("Preview tone: Buzzer, shaped by your microphone calibration."),
            PreviewToneMode.Buzzer => T("Preview tone: Buzzer, an estimate of the printer's buzzer. Calibrate it from ⋯ for a closer match."),
            _ => T("Preview tone: Soft (filtered square wave)."),
        });
    }

    private void TogglePlay()
    {
        if (!_offline) _transport.TogglePlay(CurrentMelody, _pianoRoll.LoopRegion, _click.Toggled);
    }

    private void Rewind()
    {
        _transport.Rewind(CurrentMelody, _pianoRoll.LoopRegion, _click.Toggled);
        if (!_transport.DraftPlaying) _pianoRoll.PlayheadBeat = 0;
    }

    /// <summary>Plays the draft, or an audition (library melody, reference A) that leaves the draft untouched.</summary>
    private void StartPlayback(double startBeat = 0, Melody? audition = null, BeatRange? once = null)
    {
        // Listen in the import and recording windows also goes through this path.
        if (_offline) return;
        _transport.Start(audition ?? CurrentMelody(), audition != null, startBeat, _pianoRoll.LoopRegion, _click.Toggled, once);
    }

    private void TransportChanged()
    {
        var state = _transport.State;
        _btnPlay.Text = state == TransportState.Playing ? T("Pause") : T("▶  Play");
        if (state == TransportState.Stopped || _transport.Audition) _pianoRoll.PlayheadBeat = -1;
        if (_transport.DraftPlaying) _tourPlayed = true;
    }

    /// <summary>Audio callbacks arrive on NAudio's thread; the transport only changes on the UI thread.</summary>
    private void PostToUi(Action action)
    {
        if (!IsHandleCreated || IsDisposed) return;
        try { BeginInvoke(action); }
        catch (InvalidOperationException) { /* The window closed meanwhile. */ }
    }

    private void StopPlayback() => _transport.Stop();

    private void OnUiTimerTick()
    {
        if (_transport.DraftPlaying && !_pianoRoll.IsScrubbing)
            _pianoRoll.PlayheadBeat = _previewer.CurrentBeat;
        UpdateClock();

        var wave = _previewer.GetLiveWaveform(160);
        if (wave.Length >= 2)
            _visualizer.UpdateWave(wave, _previewer.ToneMode switch
            {
                PreviewToneMode.Piezo => T("PIEZO LIVE"),
                PreviewToneMode.Buzzer => T("BUZZER LIVE"),
                _ => T("SOFT LIVE"),
            });
        else
            _visualizer.Clear(T("IDLE"));
    }

    private void UpdateMetrics()
    {
        if (_meterButton != null) _meterButton.Text = MeterCaption();
        var melody = CurrentMelody();
        double bars = _pianoRoll.TotalBeats / _pianoRoll.TimeSignature.BarBeats;
        string slotName = SlotName(ActiveSlot);
        if (_pianoRoll.ShortNoteCount > 0)
        {
            _statusRight.ForeColor = Color.FromArgb(251, 191, 36);
            _statusRight.Text = F("{0} amber notes < 10 ms · slow down", _pianoRoll.ShortNoteCount);
            return;
        }
        _statusRight.ForeColor = Theme.TextMuted;
        _statusRight.Text = F("{0} · {1} notes · {2:0.0} bars · {3:0.0} s · {4} BPM", slotName, _pianoRoll.NoteCount, bars, melody.TotalSeconds, melody.Bpm);
    }

    /// <summary>English text is the key: constant messages are translated here, composed ones come from F().</summary>
    private void SetStatus(string text)
    {
        if (_closing.IsCancellationRequested) return;
        text = T(text);
        _statusLeft.Text = text;
        _tips.SetToolTip(_statusLeft, text);
    }

    private void Tip(Control control, string text)
    {
        string tip = T(text);
        _tips.SetToolTip(control, tip);
        Theme.Describe(control, tip);
    }

    private void SaveJson() => TryFileOperation(SaveSingle);

    private void SaveSingle()
    {
        if (CurrentMelody().Notes.Count == 0) { SetStatus("Empty slot. Use Save Pack to preserve empty slots."); return; }
        Directory.CreateDirectory(UserMelodiesDir);
        using var dlg = new SaveFileDialog
        {
            Filter = T("Melody (*.json)|*.json"),
            InitialDirectory = UserMelodiesDir,
            FileName = $"sparkx_slot{ActiveSlot + 1}.json",
        };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        StudioSession.WriteAtomic(dlg.FileName, CurrentMelody().ToJson());
        _document.MarkSaved(ActiveSlot);
        UpdateDirtyIndicators();
        ScheduleRecovery();
        RefreshUserLibrary();
        SetStatus(F("Saved {0}", Path.GetFileName(dlg.FileName)));
    }

    private void OpenJson()
    {
        using var dlg = new OpenFileDialog { Filter = T("Melody / MIDI / WAV / MusicXML (*.json;*.mid;*.midi;*.wav;*.musicxml;*.mxl;*.xml)|*.json;*.mid;*.midi;*.wav;*.musicxml;*.mxl;*.xml") };
        if (dlg.ShowDialog() == DialogResult.OK)
            ImportFileByPath(dlg.FileName);
    }

    private void ExportWav(bool includeScore)
    {
        var melody = CurrentMelody();
        if (melody.Notes.Count == 0) { SetStatus("Nothing to export."); return; }
        using var dlg = new SaveFileDialog
        {
            Title = includeScore ? T("WAV with editable notes…") : T("WAV audio only…"),
            Filter = T("WAV audio (*.wav)|*.wav"),
            FileName = includeScore ? $"sparkx_slot{ActiveSlot + 1}.wav" : $"sparkx_slot{ActiveSlot + 1}_audio.wav",
        };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        TryFileOperation(() =>
        {
            Previewer.ExportWav(melody, dlg.FileName, _previewer.ToneMode, _previewer.Volume, _previewer.Profile, includeScore);
            SetStatus(includeScore
                ? F("Exported {0} with editable notes, rests and tempo.", Path.GetFileName(dlg.FileName))
                : F("Exported {0} as audio only.", Path.GetFileName(dlg.FileName)));
        });
    }

    private void ExportShell() => TryFileOperation(WriteShell);

    private void WriteShell()
    {
        var melody = CurrentMelody();
        if (melody.Notes.Count == 0) { SetStatus("Nothing to export."); return; }
        using var dlg = new SaveFileDialog { Filter = T("Shell script (*.sh)|*.sh"), FileName = $"mode{ActiveSlot + 1}_sequence.sh" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        string body = $"mode{ActiveSlot + 1}_sequence()\n{{\n" + ScriptGenerator.BuildBody(melody) + "}\n";
        File.WriteAllText(dlg.FileName, body.Replace("\r\n", "\n"));
        SetStatus(F("Exported {0}", Path.GetFileName(dlg.FileName)));
    }

    private Task SendActiveSlotAsync()
    {
        SaveActiveSlotFromRoll();
        if (_document.Current.Notes.Count == 0)
        {
            SetStatus("Active slot is empty.");
            return Task.CompletedTask;
        }
        return SendReviewedSlots(ActiveSlot + 1);
    }

    private Task SendPackAsync()
    {
        SaveActiveSlotFromRoll();
        if (_document.AllEmpty)
        {
            SetStatus("All slots are empty.");
            return Task.CompletedTask;
        }
        return SendReviewedSlots(null);
    }

    private async Task SendReviewedSlots(int? mode)
    {
        for (int i = 0; i < SoundPackDocument.SlotCount; i++)
        {
            if (mode.HasValue && mode != i + 1) continue;
            if (TooShortForBuzzer(_document[i]))
            {
                SetStatus(F("{0} contains notes under 10 ms. Slow down or lengthen amber notes before installing.", SlotName(i)));
                return;
            }
        }
        // The worker reports what the printer holds once the new script is published.
        int[]? written = null;
        InstalledSound[]? after = null;
        var job = PrinterJob.Install(_document.Slots, mode, _session.Buzzer, _session.Quiet, (modes, sounds) => (written, after) = (modes, sounds));
        if (await RunAsync(job) && written != null && after != null) RecordInstall(written, after);
    }

    private static bool TooShortForBuzzer(Melody slot) =>
        slot.Notes.Any(n => !n.IsRest && n.Beats * slot.BeatSeconds < ScriptGenerator.MinimumToneSeconds - 1e-9);

    private Task TestAsync() => RunAsync(PrinterJob.Test(ActiveSlot + 1));

    /// <summary>Plays the active slot's draft on the printer's buzzer, without installing it.</summary>
    internal Task PreviewOnPrinterAsync()
    {
        SaveActiveSlotFromRoll();
        var draft = _document[ActiveSlot];
        if (!draft.Notes.Any(n => !n.IsRest))
        {
            SetStatus("Add notes before playing them on the printer.");
            return Task.CompletedTask;
        }
        if (TooShortForBuzzer(draft))
        {
            SetStatus(F("{0} contains notes under 10 ms. Slow down or lengthen amber notes before playing them on the printer.", SlotName(ActiveSlot)));
            return Task.CompletedTask;
        }
        StopPlayback();
        return RunAsync(PrinterJob.Preview(draft, ActiveSlot + 1));
    }
    private Task RestoreAsync() => RunAsync(PrinterJob.Restore());
}
