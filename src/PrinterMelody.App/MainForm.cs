using PrinterMelody.Core;

namespace PrinterMelody.App;

public sealed class MainForm : Form
{
    private readonly Previewer _previewer = new();
    private readonly PianoRollControl _pianoRoll = new() { Dock = DockStyle.Fill };
    private readonly System.Windows.Forms.Timer _playTimer = new() { Interval = 20 };

    private readonly NumericUpDown _bpm = Theme.CreateNumeric(30, 300, 150, 58);
    private readonly ComboBox _snap = Theme.CreateComboBox(74);
    private readonly ComboBox _presets = Theme.CreateComboBox(228);
    private readonly DarkButton _btnPlay;
    private readonly DarkButton _btnLoop;
    private readonly DarkButton _btnUndo;

    private readonly TextBox _host = Theme.CreateTextBox("192.168.78.56", 122);
    private readonly TextBox _user = Theme.CreateTextBox("root", 64);
    private readonly TextBox _password = Theme.CreateTextBox("", 118, password: true);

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

    public MainForm()
    {
        Text = "Creality SparkX Melody Studio";
        try
        {
            string icoPath = Path.Combine(AppContext.BaseDirectory, "Resources", "app.ico");
            Icon = File.Exists(icoPath) ? new Icon(icoPath) : Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch { }
        Width = 1140;
        Height = 680;
        MinimumSize = new Size(920, 540);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.BgWindow;
        ForeColor = Theme.TextPrimary;
        Font = Theme.UiFont;
        KeyPreview = true;

        _btnPlay = (DarkButton)Theme.CreateButton("Play", (_, _) => TogglePlay(), primary: true, width: 72, height: 30);
        _btnLoop = (DarkButton)Theme.CreateButton("Loop", (_, _) => ToggleLoop(), width: 58, height: 30);
        _btnLoop.IsToggle = true;
        _btnUndo = (DarkButton)Theme.CreateButton("Undo", (_, _) => _pianoRoll.Undo(), width: 56, height: 30);

        _modeButtons = new[]
        {
            CreateModeToggle("Start print", true),
            CreateModeToggle("End print", true),
            CreateModeToggle("Alert", false),
        };

        foreach (var opt in SnapOptions) _snap.Items.Add(opt.Label);
        _snap.SelectedIndex = 1; // 1/2 beat default
        _snap.SelectedIndexChanged += (_, _) =>
        {
            if (_snap.SelectedIndex >= 0)
                _pianoRoll.SnapBeats = SnapOptions[_snap.SelectedIndex].Beats;
        };

        _presets.Items.Add("Presets...");
        foreach (var p in MelodyPresets.All) _presets.Items.Add(p.Name);
        _presets.SelectedIndex = 0;
        _presets.SelectedIndexChanged += (_, _) =>
        {
            int idx = _presets.SelectedIndex - 1;
            if (idx >= 0 && idx < MelodyPresets.All.Length)
            {
                LoadPreset(MelodyPresets.All[idx]);
                _presets.SelectedIndex = 0;
            }
        };

        _bpm.ValueChanged += (_, _) => UpdateMetrics();

        // Wire Piano Roll events
        _pianoRoll.NotesChanged += () =>
        {
            _btnUndo.Enabled = _pianoRoll.CanUndo;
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

        // Compose layout (Dock order: Fill first, then Bottom/Top)
        var editorHost = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12, 10, 12, 10),
            BackColor = Theme.BgWindow,
        };
        editorHost.Controls.Add(_pianoRoll);

        Controls.Add(editorHost);
        Controls.Add(BuildDeployBar());
        Controls.Add(BuildStatusBar());
        Controls.Add(BuildTransportBar());

        Load += (_, _) =>
        {
            Theme.ApplyDarkTitleBar(this);
            LoadPreset(MelodyPresets.All[0]);
            SetStatus("Click the grid to place notes, drag right edge to resize, right-click to delete.");
        };

        FormClosed += (_, _) =>
        {
            _playTimer.Stop();
            _previewer.Dispose();
        };
    }

    private static DarkButton CreateModeToggle(string label, bool initial)
    {
        var btn = (DarkButton)Theme.CreateButton(label, (_, _) => { }, width: 88, height: 28);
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
            Height = 58,
            BackColor = Theme.BgSurface,
            Padding = new Padding(14, 0, 14, 0),
        };
        bar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border, 1f);
            e.Graphics.DrawLine(pen, 0, bar.Height - 1, bar.Width, bar.Height - 1);
        };

        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 14, 0, 0),
        };

        // Brand mark
        var brandPanel = new Panel { Width = 148, Height = 30, Margin = new Padding(0, 0, 14, 0) };
        var brandTitle = new Label
        {
            Text = "SPARKX MELODY",
            Font = Theme.UiFontBold,
            ForeColor = Theme.TextPrimary,
            AutoSize = true,
            Location = new Point(0, 0),
        };
        var brandSub = new Label
        {
            Text = "PIANO ROLL STUDIO",
            Font = new Font("Segoe UI", 6.75f, FontStyle.Bold),
            ForeColor = Theme.Accent,
            AutoSize = true,
            Location = new Point(1, 16),
        };
        brandPanel.Controls.Add(brandTitle);
        brandPanel.Controls.Add(brandSub);
        flow.Controls.Add(brandPanel);

        // Transport
        flow.Controls.Add(_btnPlay);
        flow.Controls.Add(Theme.CreateButton("Stop", (_, _) => StopPlayback(), width: 58, height: 30));
        flow.Controls.Add(_btnLoop);

        flow.Controls.Add(Separator());

        // BPM & Snap
        flow.Controls.Add(WrapLabeled("BPM", _bpm));
        flow.Controls.Add(WrapLabeled("SNAP", _snap));
        flow.Controls.Add(WrapLabeled("PRESET", _presets));

        flow.Controls.Add(Separator());

        // Edit helpers
        flow.Controls.Add(_btnUndo);
        flow.Controls.Add(Theme.CreateButton("-1 st", (_, _) => _pianoRoll.Transpose(-1, selectedOnly: false), width: 52, height: 30));
        flow.Controls.Add(Theme.CreateButton("+1 st", (_, _) => _pianoRoll.Transpose(1, selectedOnly: false), width: 52, height: 30));
        flow.Controls.Add(Theme.CreateButton("Clear", (_, _) => _pianoRoll.ClearAll(), width: 54, height: 30));

        // Right-aligned file actions
        var right = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            Width = 138,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Padding = new Padding(0, 14, 0, 0),
            BackColor = Color.Transparent,
        };
        right.Controls.Add(Theme.CreateButton("Save", (_, _) => SaveJson(), width: 58, height: 30));
        right.Controls.Add(Theme.CreateButton("Open", (_, _) => OpenJson(), width: 58, height: 30));

        bar.Controls.Add(flow);
        bar.Controls.Add(right);
        return bar;
    }

    private Control BuildDeployBar()
    {
        var bar = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 68,
            BackColor = Theme.BgSurface,
            Padding = new Padding(14, 0, 14, 0),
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
            Padding = new Padding(0, 14, 0, 0),
        };

        left.Controls.Add(WrapLabeled("PRINTER IP", _host, topAligned: true));
        left.Controls.Add(WrapLabeled("USER", _user, topAligned: true));
        left.Controls.Add(WrapLabeled("PASSWORD", _password, topAligned: true));

        left.Controls.Add(Separator(height: 36));

        var modesWrap = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0, 10, 0, 0),
            BackColor = Color.Transparent,
        };
        foreach (var m in _modeButtons) modesWrap.Controls.Add(m);
        left.Controls.Add(WrapLabeled("APPLY TO", modesWrap, topAligned: true, compactSpacing: true));

        var right = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            Width = 300,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 20, 0, 0),
        };
        right.Controls.Add(Theme.CreateButton("Install to Printer", async (_, _) => await SendAsync(), primary: true, width: 132, height: 32));
        right.Controls.Add(Theme.CreateButton("Restore", async (_, _) => await RestoreAsync(), width: 70, height: 32));
        right.Controls.Add(Theme.CreateButton("Test", async (_, _) => await TestAsync(), width: 62, height: 32));

        bar.Controls.Add(left);
        bar.Controls.Add(right);
        return bar;
    }

    private Control BuildStatusBar()
    {
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 26,
            ColumnCount = 3,
            BackColor = Theme.BgWindow,
            Padding = new Padding(14, 4, 14, 4),
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));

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

    private static Control WrapLabeled(string label, Control control, bool topAligned = false, bool compactSpacing = false)
    {
        if (!topAligned)
        {
            var inline = new FlowLayoutPanel
            {
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 0, 6, 0),
                BackColor = Color.Transparent,
            };
            var lbl = new Label
            {
                Text = label,
                ForeColor = Theme.TextMuted,
                Font = Theme.UiSmallBold,
                AutoSize = true,
                Margin = new Padding(0, 8, 5, 0),
            };
            control.Margin = new Padding(0, 3, 2, 0);
            inline.Controls.Add(lbl);
            inline.Controls.Add(control);
            return inline;
        }

        var stack = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Margin = new Padding(0, 0, 8, 0),
            BackColor = Color.Transparent,
        };
        var topLbl = Theme.CreateFieldLabel(label);
        if (compactSpacing) control.Margin = new Padding(0, 1, 0, 0);
        stack.Controls.Add(topLbl);
        stack.Controls.Add(control);
        return stack;
    }

    private static Control Separator(int height = 24) => new Panel
    {
        Width = 1,
        Height = height,
        BackColor = Theme.Border,
        Margin = new Padding(6, 4, 12, 0),
    };

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (ActiveControl is TextBox)
        {
            base.OnKeyDown(e);
            return;
        }

        if (e.KeyCode == Keys.Space)
        {
            TogglePlay();
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
        else if (e.Control && e.KeyCode == Keys.Z)
        {
            _pianoRoll.Undo();
            e.Handled = true;
        }
        else if (e.Control && e.KeyCode == Keys.S)
        {
            SaveJson();
            e.Handled = true;
        }
        else if (e.Control && e.KeyCode == Keys.O)
        {
            OpenJson();
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    private Melody CurrentMelody() => _pianoRoll.ExportToMelody((int)_bpm.Value);

    private void LoadPreset(MelodyPresets.Preset preset)
    {
        StopPlayback();
        _bpm.Value = Math.Clamp(preset.Bpm, (int)_bpm.Minimum, (int)_bpm.Maximum);
        _pianoRoll.LoadFromMelody(MelodyPresets.ToMelody(preset));
        SetStatus($"Loaded preset: {preset.Name}");
    }

    private void ToggleLoop()
    {
        _loopEnabled = !_loopEnabled;
        _btnLoop.Toggled = _loopEnabled;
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

        _btnPlay.Text = "Pause";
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
        _statusRight.Text = $"{_pianoRoll.NoteCount} notes · {melody.TotalSeconds:0.0} s · {melody.Bpm} BPM";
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
