using PrinterMelody.Core;

namespace PrinterMelody.App;

public sealed class MainForm : Form
{
    private readonly Previewer _previewer = new();
    private readonly PianoRollControl _pianoRoll = new() { Dock = DockStyle.Fill };
    private readonly System.Windows.Forms.Timer _playTimer = new() { Interval = 18 };
    private readonly ToolTip _tips = new() { AutoPopDelay = 8000, InitialDelay = 350, ReshowDelay = 120 };

    private readonly NumericUpDown _bpm = Theme.CreateNumeric(30, 300, 150, 56);
    private readonly ComboBox _snap = Theme.CreateComboBox(62);
    private readonly ComboBox _scale = Theme.CreateComboBox(86);
    private readonly ComboBox _scaleRoot = Theme.CreateComboBox(48);
    private readonly ComboBox _presets = Theme.CreateComboBox(224);

    private readonly DarkButton _btnPlay;
    private readonly DarkButton _btnLoop;
    private readonly DarkButton _btnStep;
    private readonly DarkButton _btnUndo;
    private readonly DarkButton _btnRedo;
    private readonly DarkButton _btnToneMode;
    private readonly DarkButton _btnFindIp;
    private readonly DarkSlider _volumeSlider = new();

    private readonly TextBox _host = Theme.CreateTextBox("192.168.78.56", 118);
    private readonly TextBox _user = Theme.CreateTextBox("root", 58);
    private readonly TextBox _password = Theme.CreateTextBox("", 108, password: true);
    private readonly DarkButton[] _modeButtons;

    private readonly Label _statusLeft = new() { AutoSize = true, ForeColor = Theme.TextSecondary, Font = Theme.UiSmall };
    private readonly Label _statusHover = new() { AutoSize = true, ForeColor = Theme.Accent, Font = Theme.MonoSmall };
    private readonly Label _statusRight = new() { AutoSize = true, ForeColor = Theme.TextMuted, Font = Theme.MonoSmall };

    private bool _loopEnabled;
    private bool _isBusy;
    private double _seekBeat;
    private Melody _activePlaybackMelody = new();

    private static readonly (string Label, double Beats)[] SnapOptions =
    {
        ("1/4", 0.25),
        ("1/2", 0.5),
        ("1", 1.0),
        ("2", 2.0),
    };

    private static readonly (string Label, ScaleType Type)[] ScaleOptions =
    {
        ("Off", ScaleType.Off),
        ("Major", ScaleType.Major),
        ("Minor", ScaleType.Minor),
        ("Pent Maj", ScaleType.PentatonicMajor),
        ("Pent Min", ScaleType.PentatonicMinor),
    };

    // Computer keyboard piano map (when not typing in a TextBox)
    private static readonly Dictionary<Keys, int> KeyboardMidiMap = new()
    {
        // C4 – B4
        [Keys.Z] = 60, [Keys.S] = 61, [Keys.X] = 62, [Keys.D] = 63, [Keys.C] = 64,
        [Keys.V] = 65, [Keys.G] = 66, [Keys.B] = 67, [Keys.H] = 68, [Keys.N] = 69,
        [Keys.J] = 70, [Keys.M] = 71,
        // C5 – C6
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

        Width = 1220;
        Height = 720;
        MinimumSize = new Size(1020, 560);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.BgWindow;
        ForeColor = Theme.TextPrimary;
        Font = Theme.UiFont;
        KeyPreview = true;

        _btnPlay = Theme.CreateButton("Play", (_, _) => TogglePlay(), width: 64, height: 28, "Play / Pause (Space)", _tips, primary: true);
        _btnLoop = Theme.CreateButton("Loop", (_, _) => ToggleLoop(), width: 52, height: 28, "Loop playback continuously", _tips);
        _btnLoop.IsToggle = true;

        _btnStep = Theme.CreateButton("STEP", (_, _) => ToggleStepRecord(), width: 52, height: 28, "Step-record notes using piano keys or PC keyboard (Z-M, Q-I)", _tips);
        _btnStep.IsToggle = true;

        _btnUndo = Theme.CreateButton("Undo", (_, _) => _pianoRoll.Undo(), width: 50, height: 26, "Undo (Ctrl+Z)", _tips);
        _btnRedo = Theme.CreateButton("Redo", (_, _) => _pianoRoll.Redo(), width: 50, height: 26, "Redo (Ctrl+Y)", _tips);

        _btnToneMode = Theme.CreateButton("Soft", (_, _) => ToggleToneMode(), width: 52, height: 26, "Toggle preview timbre: Soft (filtered) vs Piezo (raw buzzer)", _tips);
        _btnToneMode.IsToggle = true;
        _btnToneMode.Toggled = false;

        _btnFindIp = Theme.CreateButton("Find", async (_, _) => await FindPrinterAsync(), width: 48, height: 26, "Auto-discover Moonraker printer IP (read-only)", _tips);

        _volumeSlider.Value = _previewer.Volume;
        _volumeSlider.ValueChanged += v => _previewer.Volume = v;
        _tips.SetToolTip(_volumeSlider, "Preview volume");

        _modeButtons = new[]
        {
            CreateModeToggle("Start print", true),
            CreateModeToggle("End print", true),
            CreateModeToggle("Alert", false),
        };

        foreach (var opt in SnapOptions) _snap.Items.Add(opt.Label);
        _snap.SelectedIndex = 1;
        _snap.SelectedIndexChanged += (_, _) =>
        {
            if (_snap.SelectedIndex >= 0)
                _pianoRoll.SnapBeats = SnapOptions[_snap.SelectedIndex].Beats;
        };

        foreach (var s in ScaleOptions) _scale.Items.Add(s.Label);
        _scale.SelectedIndex = 0;
        _scale.SelectedIndexChanged += (_, _) =>
        {
            if (_scale.SelectedIndex >= 0)
                _pianoRoll.ScaleType = ScaleOptions[_scale.SelectedIndex].Type;
        };

        foreach (var note in Melody.NoteNames) _scaleRoot.Items.Add(note);
        _scaleRoot.SelectedIndex = 0;
        _scaleRoot.SelectedIndexChanged += (_, _) =>
        {
            if (_scaleRoot.SelectedIndex >= 0)
                _pianoRoll.ScaleRoot = _scaleRoot.SelectedIndex;
        };

        _presets.Items.Add("Presets (22)...");
        foreach (var p in MelodyPresets.All) _presets.Items.Add(p.Name);
        _presets.SelectedIndex = 0;
        _presets.SelectedIndexChanged += (_, _) =>
        {
            int idx = _presets.SelectedIndex - 1;
            if (idx >= 0 && idx < MelodyPresets.All.Length)
            {
                LoadPreset(MelodyPresets.All[idx], autoPlay: false);
                _presets.SelectedIndex = 0;
            }
        };

        _bpm.ValueChanged += (_, _) =>
        {
            _pianoRoll.Bpm = (int)_bpm.Value;
            UpdateMetrics();
        };

        _pianoRoll.NotesChanged += () =>
        {
            _btnUndo.Enabled = _pianoRoll.CanUndo;
            _btnRedo.Enabled = _pianoRoll.CanRedo;
            UpdateMetrics();
        };
        _pianoRoll.NoteAudition += (name, octave) => _previewer.PlayTone(name, octave, 0.14);
        _pianoRoll.HoverInfoChanged += info => _statusHover.Text = info;
        _pianoRoll.PlayheadSeek += beat =>
        {
            _seekBeat = beat;
            if (_previewer.IsPlaying)
                StartPlayback(beat);
            else
                _pianoRoll.PlayheadBeat = beat;
        };

        _playTimer.Tick += (_, _) => OnPlayTimerTick();

        var editorHost = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(10, 8, 10, 8),
            BackColor = Theme.BgWindow,
        };
        editorHost.Controls.Add(_pianoRoll);

        // Dock order: Fill first, then Bottom, then Top (innermost first)
        Controls.Add(editorHost);
        Controls.Add(BuildDeployBar());
        Controls.Add(BuildStatusBar());
        Controls.Add(BuildEditStrip());
        Controls.Add(BuildTransportBar());

        Load += (_, _) =>
        {
            Theme.ApplyDarkTitleBar(this);
            LoadPreset(MelodyPresets.All[0], autoPlay: false);
            _pianoRoll.Bpm = (int)_bpm.Value;
            SetStatus("Ready · Click grid to draw · Shift+drag to multi-select · Z-M / Q-I play notes live.");
        };

        FormClosed += (_, _) =>
        {
            _playTimer.Stop();
            _previewer.Dispose();
            _tips.Dispose();
        };
    }

    private static DarkButton CreateModeToggle(string label, bool initial)
    {
        var btn = Theme.CreateButton(label, (_, _) => { }, width: 84, height: 26);
        btn.IsToggle = true;
        btn.Toggled = initial;
        btn.Click += (_, _) => btn.Toggled = !btn.Toggled;
        return btn;
    }

    private Control BuildTransportBar()
    {
        var bar = new Panel
        {
            Dock = DockStyle.Top,
            Height = 52,
            BackColor = Theme.BgSurface,
            Padding = new Padding(12, 0, 12, 0),
        };
        bar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border, 1f);
            e.Graphics.DrawLine(pen, 0, bar.Height - 1, bar.Width, bar.Height - 1);
        };

        var left = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 11, 0, 0),
        };

        // Brand mark
        var brand = new Panel { Width = 136, Height = 28, Margin = new Padding(0, 0, 12, 0) };
        brand.Controls.Add(new Label
        {
            Text = "SPARKX MELODY",
            Font = Theme.UiFontBold,
            ForeColor = Theme.TextPrimary,
            AutoSize = true,
            Location = new Point(0, 0),
        });
        brand.Controls.Add(new Label
        {
            Text = "PIANO ROLL STUDIO",
            Font = new Font("Segoe UI", 6.5f, FontStyle.Bold),
            ForeColor = Theme.Accent,
            AutoSize = true,
            Location = new Point(1, 15),
        });
        left.Controls.Add(brand);

        left.Controls.Add(_btnPlay);
        left.Controls.Add(Theme.CreateButton("Stop", (_, _) => StopPlayback(), width: 52, height: 28, "Stop and rewind", _tips));
        left.Controls.Add(_btnLoop);

        left.Controls.Add(Separator(22));
        left.Controls.Add(WrapInline("BPM", _bpm));
        left.Controls.Add(WrapInline("PRESET", _presets));

        var right = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            Width = 248,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 12, 0, 0),
        };
        right.Controls.Add(Theme.CreateButton("SH", (_, _) => ExportShell(), width: 44, height: 26, "Export PWM shell sequence (.sh)", _tips));
        right.Controls.Add(Theme.CreateButton("WAV", (_, _) => ExportWav(), width: 48, height: 26, "Export audio preview (.wav)", _tips));
        right.Controls.Add(Theme.CreateButton("Save", (_, _) => SaveJson(), width: 52, height: 26, "Save melody JSON (Ctrl+S)", _tips));
        right.Controls.Add(Theme.CreateButton("Open", (_, _) => OpenJson(), width: 52, height: 26, "Open melody JSON (Ctrl+O)", _tips));

        bar.Controls.Add(left);
        bar.Controls.Add(right);
        return bar;
    }

    private Control BuildEditStrip()
    {
        var bar = new Panel
        {
            Dock = DockStyle.Top,
            Height = 38,
            BackColor = Theme.BgSubBar,
            Padding = new Padding(12, 0, 12, 0),
        };
        bar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border, 1f);
            e.Graphics.DrawLine(pen, 0, bar.Height - 1, bar.Width, bar.Height - 1);
        };

        var left = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 6, 0, 0),
        };

        left.Controls.Add(WrapInline("SNAP", _snap));
        left.Controls.Add(WrapInline("SCALE", _scale));
        left.Controls.Add(_scaleRoot);
        left.Controls.Add(Separator(20));

        left.Controls.Add(_btnStep);
        left.Controls.Add(Theme.CreateButton("Rest", (_, _) => _pianoRoll.InsertStepRest(), width: 46, height: 26, "Advance step cursor by a rest", _tips));
        left.Controls.Add(Separator(20));

        left.Controls.Add(_btnUndo);
        left.Controls.Add(_btnRedo);
        left.Controls.Add(Theme.CreateButton("Oct-", (_, _) => _pianoRoll.Transpose(-12, selectedOnly: false), width: 46, height: 26, "Shift whole melody down 1 octave", _tips));
        left.Controls.Add(Theme.CreateButton("Oct+", (_, _) => _pianoRoll.Transpose(12, selectedOnly: false), width: 46, height: 26, "Shift whole melody up 1 octave", _tips));
        left.Controls.Add(Theme.CreateButton("-1st", (_, _) => _pianoRoll.Transpose(-1, selectedOnly: false), width: 44, height: 26, "Transpose down 1 semitone", _tips));
        left.Controls.Add(Theme.CreateButton("+1st", (_, _) => _pianoRoll.Transpose(1, selectedOnly: false), width: 44, height: 26, "Transpose up 1 semitone", _tips));
        left.Controls.Add(Theme.CreateButton("÷2", (_, _) => _pianoRoll.StretchMelody(0.5), width: 38, height: 26, "Halve note lengths (2x faster)", _tips));
        left.Controls.Add(Theme.CreateButton("×2", (_, _) => _pianoRoll.StretchMelody(2.0), width: 38, height: 26, "Double note lengths (2x slower)", _tips));
        left.Controls.Add(Theme.CreateButton("Rev", (_, _) => _pianoRoll.ReverseMelody(), width: 42, height: 26, "Reverse melody order", _tips));
        left.Controls.Add(Theme.CreateButton("Fit", (_, _) => _pianoRoll.FitToMelody(), width: 38, height: 26, "Zoom & frame full melody", _tips));
        left.Controls.Add(Theme.CreateButton("Clear", (_, _) => _pianoRoll.ClearAll(), width: 48, height: 26, "Clear all notes (undoable)", _tips));

        var right = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            Width = 178,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 6, 0, 0),
        };
        right.Controls.Add(_volumeSlider);
        right.Controls.Add(_btnToneMode);
        var volLbl = new Label
        {
            Text = "TONE",
            ForeColor = Theme.TextHint,
            Font = Theme.UiSmallBold,
            AutoSize = true,
            Margin = new Padding(0, 7, 4, 0),
        };
        right.Controls.Add(volLbl);

        bar.Controls.Add(left);
        bar.Controls.Add(right);
        return bar;
    }

    private Control BuildDeployBar()
    {
        var bar = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 66,
            BackColor = Theme.BgSurface,
            Padding = new Padding(12, 0, 12, 0),
        };
        bar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border, 1f);
            e.Graphics.DrawLine(pen, 0, 0, bar.Width, 0);
        };

        var left = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 12, 0, 0),
        };

        var ipRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0) };
        ipRow.Controls.Add(_host);
        ipRow.Controls.Add(_btnFindIp);
        left.Controls.Add(WrapTop("PRINTER IP", ipRow));
        left.Controls.Add(WrapTop("USER", _user));
        left.Controls.Add(WrapTop("PASSWORD", _password));

        left.Controls.Add(Separator(34));

        var modesWrap = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0) };
        foreach (var m in _modeButtons) modesWrap.Controls.Add(m);
        left.Controls.Add(WrapTop("APPLY TO", modesWrap));

        var right = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            Width = 286,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 18, 0, 0),
        };
        right.Controls.Add(Theme.CreateButton("Install to Printer", async (_, _) => await SendAsync(), width: 132, height: 32, "Safely back up and install selected mode(s) over SSH", _tips, primary: true));
        right.Controls.Add(Theme.CreateButton("Restore", async (_, _) => await RestoreAsync(), width: 68, height: 32, "Restore original buzzer script from backup", _tips));
        right.Controls.Add(Theme.CreateButton("Test", async (_, _) => await TestAsync(), width: 58, height: 32, "Play first selected mode on the printer buzzer", _tips));

        bar.Controls.Add(left);
        bar.Controls.Add(right);
        return bar;
    }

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
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 24));

        _statusLeft.Dock = DockStyle.Fill;
        _statusLeft.TextAlign = ContentAlignment.MiddleLeft;
        _statusHover.Dock = DockStyle.Fill;
        _statusHover.TextAlign = ContentAlignment.MiddleCenter;
        _statusRight.Dock = DockStyle.Fill;
        _statusRight.TextAlign = ContentAlignment.MiddleRight;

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

    private static Control WrapInline(string label, Control control)
    {
        var inline = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0, 0, 6, 0),
            BackColor = Color.Transparent,
        };
        inline.Controls.Add(new Label
        {
            Text = label,
            ForeColor = Theme.TextMuted,
            Font = Theme.UiSmallBold,
            AutoSize = true,
            Margin = new Padding(0, 7, 5, 0),
        });
        control.Margin = new Padding(0, 1, 2, 0);
        inline.Controls.Add(control);
        return inline;
    }

    private static Control WrapTop(string label, Control control)
    {
        var stack = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Margin = new Padding(0, 0, 8, 0),
            BackColor = Color.Transparent,
        };
        stack.Controls.Add(Theme.CreateFieldLabel(label));
        control.Margin = new Padding(0, 1, 0, 0);
        stack.Controls.Add(control);
        return stack;
    }

    private static Control Separator(int height = 22) => new Panel
    {
        Width = 1,
        Height = height,
        BackColor = Theme.Border,
        Margin = new Padding(6, 4, 10, 0),
    };

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (ActiveControl is TextBox or NumericUpDown)
        {
            base.OnKeyDown(e);
            return;
        }

        if (e.KeyCode == Keys.Space)
        {
            TogglePlay();
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }
        if (e.Control && e.Shift && e.KeyCode == Keys.Z)
        {
            _pianoRoll.Redo();
            e.Handled = true;
            return;
        }
        if (e.Control && e.KeyCode == Keys.Z)
        {
            _pianoRoll.Undo();
            e.Handled = true;
            return;
        }
        if (e.Control && e.KeyCode == Keys.Y)
        {
            _pianoRoll.Redo();
            e.Handled = true;
            return;
        }
        if (e.Control && e.KeyCode == Keys.S)
        {
            SaveJson();
            e.Handled = true;
            return;
        }
        if (e.Control && e.KeyCode == Keys.O)
        {
            OpenJson();
            e.Handled = true;
            return;
        }

        // Live computer-keyboard piano (no Ctrl/Alt modifiers)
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

    private void LoadPreset(MelodyPresets.Preset preset, bool autoPlay)
    {
        StopPlayback();
        _bpm.Value = Math.Clamp(preset.Bpm, (int)_bpm.Minimum, (int)_bpm.Maximum);
        _pianoRoll.LoadFromMelody(MelodyPresets.ToMelody(preset));
        SetStatus($"Loaded preset: {preset.Name}");
        if (autoPlay) StartPlayback(0);
    }

    private void ToggleLoop()
    {
        _loopEnabled = !_loopEnabled;
        _btnLoop.Toggled = _loopEnabled;
    }

    private void ToggleStepRecord()
    {
        bool next = !_pianoRoll.StepRecordEnabled;
        _pianoRoll.StepRecordEnabled = next;
        _btnStep.Toggled = next;
        SetStatus(next
            ? "STEP REC ON · Click piano keys or press Z-M / Q-I to record notes."
            : "STEP REC OFF");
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
        if (_previewer.IsPlaying)
            StopPlayback();
        else
            StartPlayback(_seekBeat);
    }

    private void StartPlayback(double startBeat = 0)
    {
        var melody = CurrentMelody();
        if (melody.Notes.Count == 0)
        {
            SetStatus("Add notes on the piano roll first.");
            return;
        }

        double totalBeats = melody.Notes.Sum(n => n.Beats);
        if (startBeat >= totalBeats) startBeat = 0;

        _activePlaybackMelody = melody;
        _previewer.Play(melody, startBeat, () =>
        {
            if (IsDisposed) return;
            BeginInvoke(() =>
            {
                if (_loopEnabled && _activePlaybackMelody.Notes.Count > 0)
                {
                    StartPlayback(0);
                }
                else
                {
                    _playTimer.Stop();
                    _btnPlay.Text = "Play";
                    _pianoRoll.PlayheadBeat = -1;
                    _seekBeat = 0;
                }
            });
        });

        _btnPlay.Text = "Stop";
        _playTimer.Start();
    }

    private void StopPlayback()
    {
        _playTimer.Stop();
        _previewer.Stop();
        _btnPlay.Text = "Play";
        _pianoRoll.PlayheadBeat = -1;
        _seekBeat = 0;
    }

    private void OnPlayTimerTick()
    {
        if (!_previewer.IsPlaying)
        {
            _playTimer.Stop();
            _btnPlay.Text = "Play";
            return;
        }
        _pianoRoll.PlayheadBeat = _previewer.CurrentBeat;
    }

    private void UpdateMetrics()
    {
        var melody = CurrentMelody();
        double bars = _pianoRoll.TotalBeats / 4.0;
        _statusRight.Text = $"{_pianoRoll.NoteCount} notes · {bars:0.0} bars · {melody.TotalSeconds:0.0} s · {melody.Bpm} BPM";
    }

    private void SetStatus(string text) => _statusLeft.Text = text;

    private void SaveJson()
    {
        using var dlg = new SaveFileDialog { Filter = "Melody (*.json)|*.json", FileName = "sparkx_melody.json" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        File.WriteAllText(dlg.FileName, CurrentMelody().ToJson());
        SetStatus($"Saved {Path.GetFileName(dlg.FileName)}");
    }

    private void OpenJson()
    {
        using var dlg = new OpenFileDialog { Filter = "Melody (*.json)|*.json" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        try
        {
            StopPlayback();
            var loaded = Melody.FromJson(File.ReadAllText(dlg.FileName));
            _bpm.Value = Math.Clamp(loaded.Bpm, (int)_bpm.Minimum, (int)_bpm.Maximum);
            _pianoRoll.LoadFromMelody(loaded);
            SetStatus($"Loaded {Path.GetFileName(dlg.FileName)}");
        }
        catch (Exception ex)
        {
            SetStatus("Load error: " + ex.Message);
        }
    }

    private void ExportWav()
    {
        var melody = CurrentMelody();
        if (melody.Notes.Count == 0) { SetStatus("Nothing to export."); return; }
        using var dlg = new SaveFileDialog { Filter = "WAV Audio (*.wav)|*.wav", FileName = "sparkx_melody.wav" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        try
        {
            Previewer.ExportWav(melody, dlg.FileName, _previewer.ToneMode, _previewer.Volume);
            SetStatus($"Exported audio: {Path.GetFileName(dlg.FileName)}");
        }
        catch (Exception ex)
        {
            SetStatus("Export error: " + ex.Message);
        }
    }

    private void ExportShell()
    {
        var melody = CurrentMelody();
        if (melody.Notes.Count == 0) { SetStatus("Nothing to export."); return; }
        using var dlg = new SaveFileDialog { Filter = "Shell Script (*.sh)|*.sh", FileName = "beep_sequence.sh" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        try
        {
            string body = "mode_sequence()\n{\n" + ScriptGenerator.BuildBody(melody) + "}\n";
            File.WriteAllText(dlg.FileName, body.Replace("\r\n", "\n"));
            SetStatus($"Exported shell snippet: {Path.GetFileName(dlg.FileName)}");
        }
        catch (Exception ex)
        {
            SetStatus("Export error: " + ex.Message);
        }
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
            if (!string.IsNullOrWhiteSpace(ip))
            {
                _host.Text = ip;
                SetStatus($"Found Moonraker printer at {ip}:7125");
            }
            else
            {
                SetStatus("No Moonraker printer found on known/local subnets.");
            }
        }
        catch (Exception ex)
        {
            SetStatus("Discovery error: " + ex.Message);
        }
        finally
        {
            _btnFindIp.Enabled = true;
            _isBusy = false;
        }
    }

    private PrinterClient Client() => new(_host.Text.Trim(), _user.Text.Trim(), _password.Text);

    private int[] SelectedModes() =>
        _modeButtons.Select((b, i) => (b, mode: i + 1)).Where(x => x.b.Toggled).Select(x => x.mode).ToArray();

    private async Task SendAsync()
    {
        var melody = CurrentMelody();
        if (melody.Notes.Count == 0) { SetStatus("Add some notes first."); return; }
        var modes = SelectedModes();
        if (modes.Length == 0) { SetStatus("Select at least one mode (Start / End / Alert)."); return; }

        await RunAsync("Installing melody on printer...", async client =>
        {
            if (await client.IsPrintingAsync())
                return "Blocked: printer is currently printing.";
            return await Task.Run(() => client.Install(melody, modes));
        });
    }

    private Task TestAsync() => RunAsync("Playing on printer...", async client =>
    {
        if (await client.IsPrintingAsync())
            return "Blocked: printer is currently printing.";
        await Task.Run(() => client.Play(SelectedModes().FirstOrDefault(1)));
        return "Played test melody on printer.";
    });

    private Task RestoreAsync() => RunAsync("Restoring original script...", async client =>
    {
        if (await client.IsPrintingAsync())
            return "Blocked: printer is currently printing.";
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
