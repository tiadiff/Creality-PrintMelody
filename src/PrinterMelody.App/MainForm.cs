using System.Drawing.Drawing2D;
using PrinterMelody.Core;

namespace PrinterMelody.App;

public sealed class MainForm : Form
{
    private readonly Previewer _previewer = new();
    private readonly PianoRollControl _pianoRoll = new() { Dock = DockStyle.Fill };
    private readonly PresetBrowserControl _browser = new() { Dock = DockStyle.Left };
    private readonly VisualizerControl _visualizer = new() { Width = 172, Height = 36 };
    private readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 20 };
    private readonly ToolTip _tips = new() { AutoPopDelay = 8000, InitialDelay = 350, ReshowDelay = 120 };

    private TutorialWizard? _wizard;
    private Control _headerBar = null!;
    private Control _transportDeck = null!;
    private Control _playbackCard = null!;
    private Control _composeCard = null!;
    private Control _rollToolbar = null!;
    private Control _editorCard = null!;
    private Control _deployBar = null!;

    // 3-slot Sound Pack (mode1 = Start print, mode2 = End print, mode3 = Alert)
    private readonly Melody[] _slots =
    {
        MelodyPresets.ToMelody(MelodyPresets.All[0]),
        MelodyPresets.ToMelody(MelodyPresets.All[1]),
        MelodyPresets.ToMelody(MelodyPresets.All[2]),
    };
    private int _activeSlot;
    private readonly DarkButton[] _slotTabs;

    private readonly NumericUpDown _bpm = Theme.CreateNumeric(30, 300, 150, 56);
    private readonly ComboBox _snap = Theme.CreateComboBox(68);
    private readonly ComboBox _scale = Theme.CreateComboBox(76);
    private readonly ComboBox _scaleRoot = Theme.CreateComboBox(44);
    private readonly ComboBox _mood = Theme.CreateComboBox(86);

    private readonly DarkButton _btnPlay;
    private readonly DarkButton _btnLoop;
    private readonly DarkButton _btnStep;
    private readonly DarkButton _btnBrowser;
    private readonly DarkButton _btnUndo;
    private readonly DarkButton _btnRedo;
    private readonly DarkButton _btnToneMode;
    private readonly DarkButton _btnFindIp;
    private readonly DarkSlider _volumeSlider = new() { Width = 72, Height = 26 };

    private readonly TextBox _host = Theme.CreateTextBox("192.168.78.56", 118);
    private readonly TextBox _user = Theme.CreateTextBox("root", 56);
    private readonly TextBox _password = Theme.CreateTextBox("", 104, password: true);

    private readonly Label _statusLeft = new() { AutoSize = true, UseMnemonic = false, ForeColor = Theme.TextSecondary, Font = Theme.UiSmall };
    private readonly Label _statusHover = new() { AutoSize = true, ForeColor = Theme.Accent, Font = Theme.MonoSmall };
    private readonly Label _statusRight = new() { AutoSize = true, ForeColor = Theme.TextMuted, Font = Theme.MonoSmall };

    private bool _loopEnabled;
    private bool _isBusy;
    private bool _suppressSlotSave;
    private double _seekBeat;
    private Melody _activePlaybackMelody = new();

    private static readonly (string Label, double Beats)[] SnapOptions =
    {
        ("1/4", 0.25), ("1/2", 0.5), ("1", 1.0), ("2", 2.0),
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

    public MainForm()
    {
        Text = "Creality SparkX Melody Studio";
        try
        {
            string icoPath = Path.Combine(AppContext.BaseDirectory, "Resources", "app.ico");
            Icon = File.Exists(icoPath) ? new Icon(icoPath) : Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch { }

        Width = 1360;
        Height = 790;
        MinimumSize = new Size(1120, 620);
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

        _btnPlay = Theme.CreateButton("Play", (_, _) => TogglePlay(), width: 62, height: 30, "Play / Stop (Space)", _tips, primary: true);
        _btnLoop = Theme.CreateButton("Loop", (_, _) => ToggleLoop(), width: 50, height: 30, "Loop playback", _tips);
        _btnLoop.IsToggle = true;

        _btnBrowser = Theme.CreateButton("Library", (_, _) => ToggleBrowser(), width: 58, height: 26, "Show / hide melody library sidebar", _tips);
        _btnBrowser.IsToggle = true;
        _btnBrowser.Toggled = true;

        _btnStep = Theme.CreateButton("STEP", (_, _) => ToggleStepRecord(), width: 48, height: 26, "Step-record notes using piano keys or PC keyboard (Z-M, Q-I)", _tips);
        _btnStep.IsToggle = true;

        _btnUndo = Theme.CreateButton("Undo", (_, _) => _pianoRoll.Undo(), width: 46, height: 26, "Undo (Ctrl+Z)", _tips);
        _btnRedo = Theme.CreateButton("Redo", (_, _) => _pianoRoll.Redo(), width: 46, height: 26, "Redo (Ctrl+Y)", _tips);

        _btnToneMode = Theme.CreateButton("Soft", (_, _) => ToggleToneMode(), width: 48, height: 26, "Preview timbre: Soft (filtered) vs Piezo (raw buzzer)", _tips);
        _btnToneMode.IsToggle = true;

        _btnFindIp = Theme.CreateButton("Find", async (_, _) => await FindPrinterAsync(), width: 48, height: 26, "Auto-discover Moonraker IP (:7125, read-only)", _tips);

        _volumeSlider.Value = _previewer.Volume;
        _volumeSlider.ValueChanged += v => _previewer.Volume = v;
        _tips.SetToolTip(_volumeSlider, "Preview volume");

        foreach (var opt in SnapOptions) _snap.Items.Add(opt.Label);
        _snap.SelectedIndex = 1;
        _snap.SelectedIndexChanged += (_, _) => { if (_snap.SelectedIndex >= 0) _pianoRoll.SnapBeats = SnapOptions[_snap.SelectedIndex].Beats; };

        foreach (var s in ScaleOptions) _scale.Items.Add(s.Label);
        _scale.SelectedIndex = 0;
        _scale.SelectedIndexChanged += (_, _) => { if (_scale.SelectedIndex >= 0) _pianoRoll.ScaleType = ScaleOptions[_scale.SelectedIndex].Type; };

        foreach (var note in Melody.NoteNames) _scaleRoot.Items.Add(note);
        _scaleRoot.SelectedIndex = 0;
        _scaleRoot.SelectedIndexChanged += (_, _) => { if (_scaleRoot.SelectedIndex >= 0) _pianoRoll.ScaleRoot = _scaleRoot.SelectedIndex; };

        foreach (var m in MoodOptions) _mood.Items.Add(m.Label);
        _mood.SelectedIndex = 0;

        _bpm.ValueChanged += (_, _) =>
        {
            _pianoRoll.Bpm = (int)_bpm.Value;
            SaveActiveSlotFromRoll();
            UpdateMetrics();
        };

        _pianoRoll.NotesChanged += () =>
        {
            SaveActiveSlotFromRoll();
            _btnUndo.Enabled = _pianoRoll.CanUndo;
            _btnRedo.Enabled = _pianoRoll.CanRedo;
            UpdateMetrics();
        };
        _pianoRoll.NoteAudition += (name, octave) => _previewer.PlayTone(name, octave, 0.16);
        _pianoRoll.HoverInfoChanged += info => _statusHover.Text = info;
        _pianoRoll.PlayheadSeek += beat =>
        {
            _seekBeat = beat;
            if (_previewer.IsPlaying) StartPlayback(beat);
            else _pianoRoll.PlayheadBeat = beat;
        };

        _browser.PresetChosen += (preset, autoPlay) => LoadPresetIntoActiveSlot(preset, autoPlay);
        _browser.UserPresetDeleteRequested += DeleteUserPreset;

        DragEnter += OnFileDragEnter;
        DragDrop += OnFileDrop;
        _uiTimer.Tick += (_, _) => OnUiTimerTick();

        // Build clean 4-zone layout
        _headerBar = BuildHeaderBar();
        _transportDeck = BuildTransportDeck();
        _editorCard = BuildEditorCard();
        _deployBar = BuildDeployDeck();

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

        _wizard = new TutorialWizard(
            this,
            new Control[] { _headerBar, _browser, _transportDeck, _editorCard, _deployBar },
            new List<TutorialWizard.Step>
            {
                new("Melody Library",
                    "Browse all 22 built-in presets (OK / ATT) and your saved USER melodies from the exe folder (Melodies\\). Search, filter, single-click to load, or double-click / press Play. Right-click USER entries to delete.",
                    _browser, "right"),
                new("Sound Pack Slots & Files",
                    "Switch between the printer's three tunes: START (mode 1), END (mode 2), and ALERT (mode 3). Toggle the Library sidebar, open/save JSON, export WAV or shell .sh snippets, or replay this tutorial with '?'.",
                    _headerBar, "below"),
                new("Playback, Audio & Compose",
                    "Left card holds everything audio: Play/Rew/Loop, BPM, live oscilloscope, Soft/Piezo tone, and volume. Right card groups melody creation: algorithmic Mood generator (Gen), RTTTL paste, and MIDI import.",
                    _transportDeck, "below"),
                new("Piano Roll & Editing Tools",
                    "Top strip groups Grid (Snap, Scale, Root), Input (STEP, Rest), Transform (Undo/Redo, Oct/Semitones, Speed, Reverse), and View (Fit, Clear). Below, click to place notes, drag edge to resize, right-click to delete, Shift+drag to multi-select.",
                    _editorCard, "center"),
                new("Printer Connection & Deploy",
                    "Left card handles connection (Find auto-discovers Moonraker IP in read-only mode). Right card plays a Test on the buzzer, restores the original backup, or installs the active slot / full 3-slot Sound Pack. Automatically blocked while printing.",
                    _deployBar, "above"),
            });

        Load += (_, _) =>
        {
            Theme.ApplyDarkTitleBar(this);
            RefreshUserLibrary();
            SwitchSlot(0, savePrevious: false);
            _uiTimer.Start();
            SetStatus("Studio ready · Drag & drop .mid / .json files, pick from Library, or click Gen.");
            BeginInvoke(() => _wizard?.Start());
        };

        FormClosed += (_, _) =>
        {
            _wizard?.Stop();
            _uiTimer.Stop();
            _previewer.Dispose();
            _tips.Dispose();
        };
    }

    private DarkButton MakeSlotTab(string label, int index, string tooltip)
    {
        var b = Theme.CreateButton(label, (_, _) => SwitchSlot(index, savePrevious: true), width: 88, height: 28, tooltip, _tips);
        b.IsToggle = true;
        b.Toggled = index == 0;
        b.Font = Theme.UiSmallBold;
        return b;
    }

    // ---------- ZONE 1: GLOBAL HEADER (Brand | 3-Slot Switcher | Files & Help) ----------
    private Control BuildHeaderBar()
    {
        var bar = new Panel
        {
            Dock = DockStyle.Top,
            Height = 50,
            BackColor = Theme.BgSurface,
            Padding = new Padding(14, 0, 12, 0),
        };
        bar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border, 1f);
            e.Graphics.DrawLine(pen, 0, bar.Height - 1, bar.Width, bar.Height - 1);
        };

        // Left: Brand
        var brand = new Panel { Dock = DockStyle.Left, Width = 148, Padding = new Padding(0, 10, 0, 0) };
        brand.Controls.Add(new Label { Text = "SPARKX MELODY", Font = Theme.UiFontBold, ForeColor = Theme.TextPrimary, AutoSize = true, Location = new Point(0, 9) });
        brand.Controls.Add(new Label { Text = "STUDIO DAW", Font = new Font("Segoe UI", 6.5f, FontStyle.Bold), ForeColor = Theme.Accent, AutoSize = true, Location = new Point(1, 25) });

        // Center: Sound-Pack Slot Switcher Pill Box
        var centerHost = new Panel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
        var slotBox = new Panel { Size = new Size(288, 36), BackColor = Theme.BgWindow };
        slotBox.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var p = Theme.RoundedRect(new Rectangle(0, 0, slotBox.Width - 1, slotBox.Height - 1), 7);
            using var bd = new Pen(Theme.Border, 1f);
            e.Graphics.DrawPath(bd, p);
        };
        var slotFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(4, 3, 2, 0),
            BackColor = Color.Transparent,
        };
        foreach (var tab in _slotTabs) slotFlow.Controls.Add(tab);
        slotBox.Controls.Add(slotFlow);
        centerHost.Controls.Add(slotBox);
        centerHost.Resize += (_, _) =>
        {
            slotBox.Location = new Point(
                Math.Max(8, (centerHost.Width - slotBox.Width) / 2),
                (centerHost.Height - slotBox.Height) / 2);
        };

        // Right: File, Export & Help cluster
        var right = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            Width = 316,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Padding = new Padding(0, 12, 0, 0),
            BackColor = Color.Transparent,
        };
        right.Controls.Add(Theme.CreateButton("?", (_, _) => _wizard?.Start(), width: 28, height: 26, "Restart interactive tutorial wizard", _tips));
        right.Controls.Add(Theme.CreateButton("SH", (_, _) => ExportShell(), width: 40, height: 26, "Export PWM shell sequence (.sh)", _tips));
        right.Controls.Add(Theme.CreateButton("WAV", (_, _) => ExportWav(), width: 46, height: 26, "Export audio preview (.wav)", _tips));
        right.Controls.Add(Theme.CreateButton("Save", (_, _) => SaveJson(), width: 48, height: 26, "Save melody JSON (Ctrl+S)", _tips));
        right.Controls.Add(Theme.CreateButton("Open", (_, _) => OpenJson(), width: 48, height: 26, "Open JSON or MIDI file (Ctrl+O)", _tips));
        right.Controls.Add(_btnBrowser);

        bar.Controls.Add(centerHost);
        bar.Controls.Add(brand);
        bar.Controls.Add(right);
        return bar;
    }

    // ---------- ZONE 3A/3B: TRANSPORT + AUDIO CARD & COMPOSE/IMPORT CARD ----------
    private Control BuildTransportDeck()
    {
        var deck = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 72,
            ColumnCount = 3,
            Margin = new Padding(0),
            Padding = new Padding(0, 0, 0, 8),
            BackColor = Theme.BgWindow,
        };
        deck.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        deck.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 8));
        deck.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));

        // Card A: Playback & Audio (with live Oscilloscope right where it belongs!)
        var playbackBody = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(2, 0, 2, 0),
            BackColor = Color.Transparent,
        };
        playbackBody.Controls.Add(_btnPlay);
        playbackBody.Controls.Add(Theme.CreateButton("Rew", (_, _) => StopPlayback(), width: 48, height: 30, "Stop & rewind to start", _tips));
        playbackBody.Controls.Add(_btnLoop);
        playbackBody.Controls.Add(Separator(26));
        playbackBody.Controls.Add(WrapInline("BPM", _bpm, topPad: 8));
        playbackBody.Controls.Add(Separator(26));
        _visualizer.Margin = new Padding(0, -3, 8, 0);
        playbackBody.Controls.Add(_visualizer);
        _btnToneMode.Margin = new Padding(0, 2, 6, 0);
        playbackBody.Controls.Add(_btnToneMode);
        _volumeSlider.Margin = new Padding(0, 2, 0, 0);
        playbackBody.Controls.Add(_volumeSlider);

        _playbackCard = BuildStudioCard("PLAYBACK & AUDIO", playbackBody);

        // Card B: Compose & Import
        var composeBody = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(2, 2, 2, 0),
            BackColor = Color.Transparent,
        };
        _mood.Margin = new Padding(0, 1, 5, 0);
        composeBody.Controls.Add(_mood);
        composeBody.Controls.Add(Theme.CreateButton("Gen", (_, _) => GenerateMelody(), width: 48, height: 28, "Generate a fresh phrase in the selected mood", _tips, primary: true));
        composeBody.Controls.Add(Separator(24));
        composeBody.Controls.Add(Theme.CreateButton("RTTTL", (_, _) => OpenRtttlDialog(), width: 56, height: 28, "Import Nokia RTTTL ringtone text", _tips));
        composeBody.Controls.Add(Theme.CreateButton("MIDI", (_, _) => OpenMidiFile(), width: 50, height: 28, "Import Standard MIDI File (.mid)", _tips));

        _composeCard = BuildStudioCard("COMPOSE & IMPORT", composeBody);

        deck.Controls.Add(_playbackCard, 0, 0);
        deck.Controls.Add(_composeCard, 2, 0);
        return deck;
    }

    // ---------- ZONE 3C: UNIFIED PIANO ROLL CARD (Grouped Toolbar + Canvas) ----------
    private Control BuildEditorCard()
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.BgCanvas,
            Padding = new Padding(1, 1, 1, 1),
        };
        card.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border, 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
        };

        _rollToolbar = new Panel
        {
            Dock = DockStyle.Top,
            Height = 40,
            BackColor = Theme.BgSurface,
            Padding = new Padding(10, 0, 10, 0),
        };
        _rollToolbar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border, 1f);
            e.Graphics.DrawLine(pen, 0, _rollToolbar.Height - 1, _rollToolbar.Width, _rollToolbar.Height - 1);
        };

        var left = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 7, 0, 0),
        };

        // Group 1: GRID
        left.Controls.Add(GroupTag("GRID"));
        left.Controls.Add(_snap);
        left.Controls.Add(_scale);
        left.Controls.Add(_scaleRoot);
        left.Controls.Add(Separator(20));

        // Group 2: INPUT
        left.Controls.Add(GroupTag("INPUT"));
        left.Controls.Add(_btnStep);
        left.Controls.Add(Theme.CreateButton("Rest", (_, _) => _pianoRoll.InsertStepRest(), width: 44, height: 26, "Insert rest step when STEP is on", _tips));
        left.Controls.Add(Separator(20));

        // Group 3: TRANSFORM
        left.Controls.Add(GroupTag("TRANSFORM"));
        left.Controls.Add(_btnUndo);
        left.Controls.Add(_btnRedo);
        left.Controls.Add(Theme.CreateButton("Oct-", (_, _) => _pianoRoll.Transpose(-12, selectedOnly: false), width: 44, height: 26, "Shift melody down 1 octave", _tips));
        left.Controls.Add(Theme.CreateButton("Oct+", (_, _) => _pianoRoll.Transpose(12, selectedOnly: false), width: 44, height: 26, "Shift melody up 1 octave", _tips));
        left.Controls.Add(Theme.CreateButton("-1", (_, _) => _pianoRoll.Transpose(-1, selectedOnly: false), width: 32, height: 26, "Down 1 semitone", _tips));
        left.Controls.Add(Theme.CreateButton("+1", (_, _) => _pianoRoll.Transpose(1, selectedOnly: false), width: 32, height: 26, "Up 1 semitone", _tips));
        left.Controls.Add(Theme.CreateButton("÷2", (_, _) => _pianoRoll.StretchMelody(0.5), width: 32, height: 26, "2x faster", _tips));
        left.Controls.Add(Theme.CreateButton("×2", (_, _) => _pianoRoll.StretchMelody(2.0), width: 32, height: 26, "2x slower", _tips));
        left.Controls.Add(Theme.CreateButton("Rev", (_, _) => _pianoRoll.ReverseMelody(), width: 40, height: 26, "Reverse note order", _tips));

        // Group 4: VIEW (right-aligned)
        var right = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            Width = 136,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 7, 0, 0),
        };
        right.Controls.Add(Theme.CreateButton("Clear", (_, _) => _pianoRoll.ClearAll(), width: 48, height: 26, "Clear active slot (undoable)", _tips));
        right.Controls.Add(Theme.CreateButton("Fit", (_, _) => _pianoRoll.FitToMelody(), width: 38, height: 26, "Zoom & fit full melody", _tips));
        var viewTag = GroupTag("VIEW");
        viewTag.Margin = new Padding(0, 7, 6, 0);
        right.Controls.Add(viewTag);

        _rollToolbar.Controls.Add(left);
        _rollToolbar.Controls.Add(right);

        card.Controls.Add(_pianoRoll);
        card.Controls.Add(_rollToolbar);
        return card;
    }

    // ---------- ZONE 3D: DEDICATED STRUCTURED PRINTER DEPLOY DECK ----------
    private Control BuildDeployDeck()
    {
        var deck = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 72,
            ColumnCount = 3,
            Margin = new Padding(0),
            Padding = new Padding(0, 8, 0, 0),
            BackColor = Theme.BgWindow,
        };
        deck.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        deck.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 8));
        deck.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));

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
        _btnFindIp.Margin = new Padding(0, 0, 12, 0);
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
        actionBody.Controls.Add(Theme.CreateButton("Install Pack (3)", async (_, _) => await SendPackAsync(), width: 118, height: 30, "Install START + END + ALERT over SSH", _tips, primary: true));
        actionBody.Controls.Add(Theme.CreateButton("Install Slot", async (_, _) => await SendActiveSlotAsync(), width: 88, height: 30, "Install only the active slot tab", _tips));
        actionBody.Controls.Add(Theme.CreateButton("Restore", async (_, _) => await RestoreAsync(), width: 66, height: 30, "Restore original script from backup", _tips));
        actionBody.Controls.Add(Theme.CreateButton("Test", async (_, _) => await TestAsync(), width: 54, height: 30, "Play active slot on printer buzzer", _tips));

        var actionCard = BuildStudioCard("DEPLOY & TEST (SAFE: BLOCKED WHILE PRINTING)", actionBody);

        deck.Controls.Add(connCard, 0, 0);
        deck.Controls.Add(actionCard, 2, 0);
        return deck;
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
            Text = caption,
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
        Text = text,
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
            BackColor = Theme.BgWindow,
            Padding = new Padding(12, 3, 12, 3),
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26));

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
        var inline = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, 0, 6, 0), BackColor = Color.Transparent };
        inline.Controls.Add(new Label { Text = label, ForeColor = Theme.TextMuted, Font = Theme.UiSmallBold, AutoSize = true, Margin = new Padding(0, topPad, 4, 0) });
        control.Margin = new Padding(0, 2, 2, 0);
        inline.Controls.Add(control);
        return inline;
    }

    private static Control Separator(int height = 22) => new Panel { Width = 1, Height = height, BackColor = Theme.Border, Margin = new Padding(5, 3, 9, 0) };

    // --- Slot Management ---
    private void SaveActiveSlotFromRoll()
    {
        if (_suppressSlotSave) return;
        _slots[_activeSlot] = _pianoRoll.ExportToMelody((int)_bpm.Value);
    }

    private void SwitchSlot(int index, bool savePrevious)
    {
        if (index < 0 || index >= _slots.Length) return;
        StopPlayback();
        if (savePrevious) SaveActiveSlotFromRoll();

        _activeSlot = index;
        for (int i = 0; i < _slotTabs.Length; i++)
            _slotTabs[i].Toggled = i == index;

        _suppressSlotSave = true;
        var m = _slots[index];
        _bpm.Value = Math.Clamp(m.Bpm, (int)_bpm.Minimum, (int)_bpm.Maximum);
        _pianoRoll.LoadFromMelody(m);
        _suppressSlotSave = false;

        UpdateMetrics();
        string slotName = index == 0 ? "START (Mode 1)" : (index == 1 ? "END (Mode 2)" : "ALERT (Mode 3)");
        SetStatus($"Editing slot: {slotName}");
    }

    // --- Executable-Directory Melody Library ---
    private static string AppDir => AppContext.BaseDirectory;
    private static string UserMelodiesDir => Path.Combine(AppContext.BaseDirectory, "Melodies");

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

                    loaded.Add(new MelodyPresets.Preset(
                        Path.GetFileNameWithoutExtension(file),
                        Math.Clamp(m.Bpm, 30, 300),
                        m.Notes.ToArray(),
                        IsUser: true,
                        FilePath: file));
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
        Directory.CreateDirectory(UserMelodiesDir);
        string safe = string.Concat(rawName.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).Trim();
        if (string.IsNullOrWhiteSpace(safe)) safe = $"melody_{DateTime.Now:yyyyMMdd_HHmmss}";

        string targetPath = Path.Combine(UserMelodiesDir, safe + ".json");
        File.WriteAllText(targetPath, melody.ToJson());
        RefreshUserLibrary();
        return targetPath;
    }

    private void DeleteUserPreset(MelodyPresets.Preset preset)
    {
        if (string.IsNullOrWhiteSpace(preset.FilePath) || !File.Exists(preset.FilePath)) return;
        try
        {
            File.Delete(preset.FilePath);
            RefreshUserLibrary();
            SetStatus($"Deleted {Path.GetFileName(preset.FilePath)}");
        }
        catch (Exception ex)
        {
            SetStatus("Delete error: " + ex.Message);
        }
    }

    // --- Drag & Drop (.mid / .json) ---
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
            StopPlayback();
            string ext = Path.GetExtension(path).ToLowerInvariant();
            Melody loaded = ext is ".mid" or ".midi"
                ? MelodyStudioTools.ImportMidiFile(path)
                : Melody.FromJson(File.ReadAllText(path));

            string savedPath = SaveMelodyToLibrary(Path.GetFileNameWithoutExtension(path), loaded);

            _suppressSlotSave = true;
            _bpm.Value = Math.Clamp(loaded.Bpm, (int)_bpm.Minimum, (int)_bpm.Maximum);
            _pianoRoll.LoadFromMelody(loaded);
            _suppressSlotSave = false;
            SaveActiveSlotFromRoll();
            UpdateMetrics();
            SetStatus($"Imported & saved to library: {Path.GetFileName(savedPath)}");
        }
        catch (Exception ex)
        {
            SetStatus("Import error: " + ex.Message);
        }
    }

    // --- Keyboard Shortcuts ---
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (ActiveControl is TextBox or NumericUpDown)
        {
            base.OnKeyDown(e);
            return;
        }

        if (e.KeyCode == Keys.Space) { TogglePlay(); e.Handled = true; e.SuppressKeyPress = true; return; }
        if (e.Control && e.Shift && e.KeyCode == Keys.Z) { _pianoRoll.Redo(); e.Handled = true; return; }
        if (e.Control && e.KeyCode == Keys.Z) { _pianoRoll.Undo(); e.Handled = true; return; }
        if (e.Control && e.KeyCode == Keys.Y) { _pianoRoll.Redo(); e.Handled = true; return; }
        if (e.Control && e.KeyCode == Keys.S) { SaveJson(); e.Handled = true; return; }
        if (e.Control && e.KeyCode == Keys.O) { OpenJson(); e.Handled = true; return; }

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

    private void LoadPresetIntoActiveSlot(MelodyPresets.Preset preset, bool autoPlay)
    {
        StopPlayback();
        _suppressSlotSave = true;
        _bpm.Value = Math.Clamp(preset.Bpm, (int)_bpm.Minimum, (int)_bpm.Maximum);
        _pianoRoll.LoadFromMelody(MelodyPresets.ToMelody(preset));
        _suppressSlotSave = false;
        SaveActiveSlotFromRoll();
        UpdateMetrics();
        SetStatus($"Loaded: {preset.Name}");
        if (autoPlay) StartPlayback(0);
    }

    private void GenerateMelody()
    {
        StopPlayback();
        var mood = _mood.SelectedIndex >= 0 ? MoodOptions[_mood.SelectedIndex].Mood : MelodyMood.Triumph;
        var generated = MelodyStudioTools.Generate(mood);

        _suppressSlotSave = true;
        _bpm.Value = Math.Clamp(generated.Bpm, (int)_bpm.Minimum, (int)_bpm.Maximum);
        _pianoRoll.LoadFromMelody(generated);
        _suppressSlotSave = false;
        SaveActiveSlotFromRoll();
        UpdateMetrics();
        SetStatus($"Generated {mood} melody · Playing preview...");
        StartPlayback(0);
    }

    private void OpenRtttlDialog()
    {
        using var dlg = new Form
        {
            Text = "Import RTTTL Ringtone",
            Width = 520,
            Height = 200,
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            BackColor = Theme.BgSurface,
            ForeColor = Theme.TextPrimary,
        };
        Theme.ApplyDarkTitleBar(dlg);

        var lbl = new Label { Text = "Paste RTTTL string (e.g. Name:d=4,o=5,b=120:c,e,g,c6):", Location = new Point(14, 14), AutoSize = true, ForeColor = Theme.TextSecondary };
        var tb = new TextBox
        {
            Location = new Point(14, 38),
            Width = 474,
            Height = 64,
            Multiline = true,
            BackColor = Theme.BgControl,
            ForeColor = Theme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            Font = Theme.MonoSmall,
            Text = "Demo:d=4,o=5,b=150:8c,8e,8g,8b,c6.",
        };
        var ok = Theme.CreateButton("Import", (_, _) => dlg.DialogResult = DialogResult.OK, width: 84, height: 30, primary: true);
        ok.Location = new Point(404, 114);
        var cancel = Theme.CreateButton("Cancel", (_, _) => dlg.DialogResult = DialogResult.Cancel, width: 76, height: 30);
        cancel.Location = new Point(320, 114);

        dlg.Controls.AddRange(new Control[] { lbl, tb, cancel, ok });
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            var m = MelodyStudioTools.ParseRtttl(tb.Text);
            string rtttlName = tb.Text.Split(':').FirstOrDefault()?.Trim() ?? "rtttl_melody";
            string savedPath = SaveMelodyToLibrary(rtttlName, m);
            StopPlayback();
            _suppressSlotSave = true;
            _bpm.Value = Math.Clamp(m.Bpm, (int)_bpm.Minimum, (int)_bpm.Maximum);
            _pianoRoll.LoadFromMelody(m);
            _suppressSlotSave = false;
            SaveActiveSlotFromRoll();
            UpdateMetrics();
            SetStatus($"Imported & saved to library: {Path.GetFileName(savedPath)}");
        }
        catch (Exception ex)
        {
            SetStatus("RTTTL error: " + ex.Message);
        }
    }

    private void OpenMidiFile()
    {
        using var dlg = new OpenFileDialog { Filter = "MIDI Files (*.mid;*.midi)|*.mid;*.midi" };
        if (dlg.ShowDialog() == DialogResult.OK)
            ImportFileByPath(dlg.FileName);
    }

    private void ToggleBrowser()
    {
        _browser.Visible = !_browser.Visible;
        _btnBrowser.Toggled = _browser.Visible;
    }

    private void ToggleLoop() { _loopEnabled = !_loopEnabled; _btnLoop.Toggled = _loopEnabled; }

    private void ToggleStepRecord()
    {
        bool next = !_pianoRoll.StepRecordEnabled;
        _pianoRoll.StepRecordEnabled = next;
        _btnStep.Toggled = next;
        SetStatus(next ? "STEP REC ON · Click keys or press Z-M / Q-I to record." : "STEP REC OFF");
    }

    private void ToggleToneMode()
    {
        if (_previewer.ToneMode == PreviewToneMode.Soft)
        {
            _previewer.ToneMode = PreviewToneMode.Piezo;
            _btnToneMode.Text = "Piezo";
            _btnToneMode.Toggled = true;
            SetStatus("Preview tone: Piezo (raw buzzer square wave).");
        }
        else
        {
            _previewer.ToneMode = PreviewToneMode.Soft;
            _btnToneMode.Text = "Soft";
            _btnToneMode.Toggled = false;
            SetStatus("Preview tone: Soft (filtered square wave).");
        }
    }

    private void TogglePlay()
    {
        if (_previewer.IsPlaying) StopPlayback();
        else StartPlayback(_seekBeat);
    }

    private void StartPlayback(double startBeat = 0)
    {
        var melody = CurrentMelody();
        if (melody.Notes.Count == 0) { SetStatus("Add notes on the piano roll first."); return; }
        double totalBeats = melody.Notes.Sum(n => n.Beats);
        if (startBeat >= totalBeats) startBeat = 0;

        _activePlaybackMelody = melody;
        _previewer.Play(melody, startBeat, () =>
        {
            if (IsDisposed) return;
            BeginInvoke(() =>
            {
                if (_loopEnabled && _activePlaybackMelody.Notes.Count > 0)
                    StartPlayback(0);
                else
                {
                    _btnPlay.Text = "Play";
                    _pianoRoll.PlayheadBeat = -1;
                    _seekBeat = 0;
                }
            });
        });

        _btnPlay.Text = "Stop";
    }

    private void StopPlayback()
    {
        _previewer.Stop();
        _btnPlay.Text = "Play";
        _pianoRoll.PlayheadBeat = -1;
        _seekBeat = 0;
    }

    private void OnUiTimerTick()
    {
        if (_previewer.IsPlaying)
            _pianoRoll.PlayheadBeat = _previewer.CurrentBeat;
        else if (_btnPlay.Text == "Stop")
            _btnPlay.Text = "Play";

        var wave = _previewer.GetLiveWaveform(160);
        if (wave.Length >= 2)
            _visualizer.UpdateWave(wave, _previewer.ToneMode == PreviewToneMode.Piezo ? "PIEZO LIVE" : "SOFT LIVE");
        else
            _visualizer.Clear("IDLE");
    }

    private void UpdateMetrics()
    {
        var melody = CurrentMelody();
        double bars = _pianoRoll.TotalBeats / 4.0;
        string slotName = _activeSlot == 0 ? "START" : (_activeSlot == 1 ? "END" : "ALERT");
        _statusRight.Text = $"{slotName} · {_pianoRoll.NoteCount} notes · {bars:0.0} bars · {melody.TotalSeconds:0.0} s · {melody.Bpm} BPM";
    }

    private void SetStatus(string text) => _statusLeft.Text = text;

    private void SaveJson()
    {
        Directory.CreateDirectory(UserMelodiesDir);
        using var dlg = new SaveFileDialog
        {
            Filter = "Melody (*.json)|*.json",
            InitialDirectory = UserMelodiesDir,
            FileName = $"sparkx_slot{_activeSlot + 1}.json",
        };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        File.WriteAllText(dlg.FileName, CurrentMelody().ToJson());
        RefreshUserLibrary();
        SetStatus($"Saved {Path.GetFileName(dlg.FileName)}");
    }

    private void OpenJson()
    {
        using var dlg = new OpenFileDialog { Filter = "Melody / MIDI (*.json;*.mid;*.midi)|*.json;*.mid;*.midi" };
        if (dlg.ShowDialog() == DialogResult.OK)
            ImportFileByPath(dlg.FileName);
    }

    private void ExportWav()
    {
        var melody = CurrentMelody();
        if (melody.Notes.Count == 0) { SetStatus("Nothing to export."); return; }
        using var dlg = new SaveFileDialog { Filter = "WAV Audio (*.wav)|*.wav", FileName = $"sparkx_slot{_activeSlot + 1}.wav" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        Previewer.ExportWav(melody, dlg.FileName, _previewer.ToneMode, _previewer.Volume);
        SetStatus($"Exported {Path.GetFileName(dlg.FileName)}");
    }

    private void ExportShell()
    {
        var melody = CurrentMelody();
        if (melody.Notes.Count == 0) { SetStatus("Nothing to export."); return; }
        using var dlg = new SaveFileDialog { Filter = "Shell Script (*.sh)|*.sh", FileName = $"mode{_activeSlot + 1}_sequence.sh" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        string body = $"mode{_activeSlot + 1}_sequence()\n{{\n" + ScriptGenerator.BuildBody(melody) + "}\n";
        File.WriteAllText(dlg.FileName, body.Replace("\r\n", "\n"));
        SetStatus($"Exported {Path.GetFileName(dlg.FileName)}");
    }

    private async Task FindPrinterAsync()
    {
        if (_isBusy) return;
        _isBusy = true;
        _btnFindIp.Enabled = false;
        SetStatus("Scanning subnets for Moonraker (:7125, read-only)...");
        try
        {
            string? ip = await DiscoveryHelper.FindPrinterIpAsync(_host.Text.Trim());
            if (!string.IsNullOrWhiteSpace(ip)) { _host.Text = ip; SetStatus($"Found Moonraker at {ip}:7125"); }
            else SetStatus("No Moonraker printer found.");
        }
        catch (Exception ex) { SetStatus("Discovery error: " + ex.Message); }
        finally { _btnFindIp.Enabled = true; _isBusy = false; }
    }

    private PrinterClient Client() => new(_host.Text.Trim(), _user.Text.Trim(), _password.Text);

    private Task SendActiveSlotAsync()
    {
        SaveActiveSlotFromRoll();
        var melody = _slots[_activeSlot];
        if (melody.Notes.Count == 0) { SetStatus("Active slot is empty."); return Task.CompletedTask; }
        int mode = _activeSlot + 1;

        return RunAsync($"Installing mode {mode} on printer...", async client =>
        {
            if (await client.IsPrintingAsync())
                return "Blocked: printer is currently printing.";
            return await Task.Run(() => client.Install(melody, new[] { mode }));
        });
    }

    private Task SendPackAsync()
    {
        SaveActiveSlotFromRoll();
        return RunAsync("Installing 3-slot sound pack on printer...", async client =>
        {
            if (await client.IsPrintingAsync())
                return "Blocked: printer is currently printing.";
            return await Task.Run(() =>
            {
                string last = "Nothing to install.";
                for (int i = 0; i < _slots.Length; i++)
                {
                    if (_slots[i].Notes.Count > 0)
                        last = client.Install(_slots[i], new[] { i + 1 });
                }
                return "Sound pack installed. " + last;
            });
        });
    }

    private Task TestAsync() => RunAsync($"Playing slot {_activeSlot + 1} on printer...", async client =>
    {
        if (await client.IsPrintingAsync()) return "Blocked: printer is currently printing.";
        await Task.Run(() => client.Play(_activeSlot + 1));
        return $"Played mode {_activeSlot + 1} on printer.";
    });

    private Task RestoreAsync() => RunAsync("Restoring original script...", async client =>
    {
        if (await client.IsPrintingAsync()) return "Blocked: printer is currently printing.";
        await Task.Run(client.Restore);
        return "Original buzzer script restored.";
    });

    private async Task RunAsync(string busy, Func<PrinterClient, Task<string>> action)
    {
        if (_isBusy) return;
        _isBusy = true;
        SetStatus(busy);
        try { SetStatus(await action(Client())); }
        catch (Exception ex) { SetStatus("Error: " + ex.Message); }
        finally { _isBusy = false; }
    }
}
