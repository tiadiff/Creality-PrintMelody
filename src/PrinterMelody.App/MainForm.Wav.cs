using NAudio;
using NAudio.Wave;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

public sealed partial class MainForm
{
    private void OpenWavFile()
    {
        using var browse = new OpenFileDialog { Filter = T("WAV audio (*.wav)|*.wav") };
        if (browse.ShowDialog(this) == DialogResult.OK) ImportFileByPath(browse.FileName);
    }

    internal WavImportDialog BuildWavImportDialog(string path) =>
        new(this, Path.GetFileName(path), token => WavAudio.Open(path, token));

    /// <summary>
    /// Only Import hands a melody to the normal library/slot workflow. The input is read once and never
    /// played automatically. Tempo and grid only change the placement of the detected pitches.
    /// </summary>
    internal sealed class WavImportDialog : Form
    {
        private const int MarginX = 20, Inner = 624;
        private readonly MainForm _studio;
        private readonly Func<CancellationToken, WavAudio> _read;
        private readonly CancellationTokenSource _loading = new();
        private CancellationTokenSource? _analysis;
        private bool _started, _closed, _settingFields;
        private WavAudio? _audio;
        private WavExcerpt? _excerpt;
        private WaveOutEvent? _player;
        private RawSourceWaveStream? _stream;

        private readonly WaveStrip _strip = new();
        private readonly Label _instruction = Caption(MarginX, 42, Inner, 35);
        private readonly Label _scoreHint = Caption(224, 41, 420, 36);
        private readonly CheckBox _useScore = new()
        {
            Text = T("Use saved score"), AutoSize = true, Visible = false, Location = new Point(MarginX, 50),
            ForeColor = Theme.Accent, Font = Theme.UiFontBold,
        };
        private readonly Label _noteLabel = Theme.CreateFieldLabel("Detected melody");
        private readonly Panel _scoreFacts = new()
        {
            Location = new Point(MarginX, 197), Size = new Size(Inner, 49), BackColor = Theme.BgControl, Visible = false,
        };
        private readonly List<Control> _adjustments = [];
        private readonly Label[] _values = new Label[4];
        private WavSelection _passage;
        private readonly Label _info = Caption(365, 14, 279, 22);
        private readonly Label _range = Caption(235, 288, 409, 19);
        private readonly Label _report = Caption(MarginX, 385, Inner, 60);
        private readonly Label _tempoHint = Caption(MarginX, 252, Inner, 24);
        private readonly DarkButton _useTempo;
        private TempoGuess? _guess;

        /// <summary>True while a pulse that differs from the current BPM and grid is on offer.</summary>
        internal bool OffersTempo { get; private set; }
        private readonly NumericUpDown _start = Theme.CreateNumeric(0, WavAudio.MaxSeconds, 0, 100);
        private readonly NumericUpDown _length = Theme.CreateNumeric(0.5m, (decimal)HumTranscriber.MaxSeconds, 1, 100);
        private readonly ComboBox _channel = Theme.CreateComboBox(172);
        private readonly NumericUpDown _tempo = Theme.CreateNumeric(30, 300, 120, 86);
        private readonly ComboBox _grid = Theme.CreateComboBox(86);
        private readonly Panel _notes = new() { Location = new Point(MarginX, 311), Size = new Size(Inner, 66), BackColor = Theme.BgCanvas };
        private readonly DarkButton _playAudio, _playNotes, _stop, _import;

        internal QuantizedMelody? Result { get; private set; }
        internal string ImportReport => _useScore.Checked && Result?.Melody is { } score
            ? F("Restored the saved score at {0} BPM.", score.Bpm) : Result?.Report ?? "";
        internal Task Pending { get; private set; } = Task.CompletedTask;

        internal WavImportDialog(MainForm studio, string name, Func<CancellationToken, WavAudio> read)
        {
            _studio = studio;
            _read = read;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = T("Extract melody from WAV");
            ClientSize = new Size(Inner + 2 * MarginX, 499);
            Font = Theme.UiFont;
            BackColor = Theme.BgSurface;
            ForeColor = Theme.TextPrimary;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;

            var filename = Caption(MarginX, 14, 335, 22);
            filename.Text = name;
            filename.AutoEllipsis = true;
            filename.Font = Theme.UiFontBold;
            filename.ForeColor = Theme.TextPrimary;
            _info.TextAlign = _range.TextAlign = ContentAlignment.MiddleRight;
            _range.Font = Theme.MonoSmall;
            _range.ForeColor = Theme.Accent;
            _instruction.Text = F("Drag across the waveform to select {0:0.0}–{1:0} s. A single voice or instrument works best. Click to move the selection.",
                WavSelection.Minimum / 100.0, WavSelection.Maximum / 100.0);
            _strip.Location = new Point(MarginX, 81);
            _strip.Size = new Size(Inner, 107);
            _strip.SelectionRequested += selection => SelectPart(selection);
            _strip.AccessibleName = T("Audio selection");
            _scoreHint.Visible = false;
            _scoreHint.TextAlign = ContentAlignment.MiddleLeft;
            _useScore.CheckedChanged += (_, _) =>
            {
                if (!_settingFields && !_closed && _audio?.Score != null) Pending = DisplaySourceAsync();
            };
            Controls.AddRange([filename, _info, _instruction, _useScore, _scoreHint, _strip]);

            string[] titles = ["Tempo", "Notes", "Rests", "Duration"];
            for (int index = 0; index < titles.Length; index++)
            {
                int x = 14 + index * (Inner / titles.Length);
                var title = Theme.CreateFieldLabel(titles[index]);
                title.Location = new Point(x, 5);
                var value = Caption(x, 23, Inner / titles.Length - 22, 22);
                value.Font = Theme.UiFontBold;
                value.ForeColor = Theme.TextPrimary;
                _values[index] = value;
                _scoreFacts.Controls.AddRange([title, value]);
            }
            Controls.Add(_scoreFacts);

            _start.DecimalPlaces = _length.DecimalPlaces = 2;
            _start.Increment = _length.Increment = 0.05m;
            _tempo.Value = studio._bpm.Value;
            foreach (var (label, _) in SnapOptions) _grid.Items.Add(label);
            int snap = Array.FindIndex(SnapOptions, option => Math.Abs(option.Beats - studio._pianoRoll.SnapBeats) < 1e-9);
            _grid.SelectedIndex = snap >= 0 ? snap : 1;
            AddField("Start · s", _start, MarginX);
            AddField("Duration · s", _length, 140);
            AddField("Channel", _channel, 260);
            AddField("BPM", _tempo, 452);
            AddField("GRID", _grid, 558);
            _start.Enabled = _length.Enabled = _channel.Enabled = false;
            _start.ValueChanged += (_, _) => ReadSelection();
            _length.ValueChanged += (_, _) => ReadSelection();
            _channel.SelectedIndexChanged += (_, _) =>
            {
                if (_settingFields || _useScore.Checked || _audio == null) return;
                _strip.SetAudio(_audio, Channel);
                Pending = AnalyzeAsync(debounce: true);
            };
            _grid.SelectedIndexChanged += (_, _) => Place();
            _tempo.ValueChanged += (_, _) => Place();
            _tempoHint.TextAlign = ContentAlignment.MiddleRight;
            _useTempo = Theme.CreateButton("Apply", (_, _) => ApplyTempo(), 72, 28);
            _useTempo.Location = new Point(ClientSize.Width - MarginX - _useTempo.Width, 250);
            _useTempo.Visible = false;
            _adjustments.AddRange([_tempoHint, _useTempo]);
            Controls.AddRange([_tempoHint, _useTempo]);

            _noteLabel.Location = new Point(MarginX, 290);
            _notes.Paint += (_, e) => DrawTake(e.Graphics, _notes.ClientSize, null, Result?.Melody, _useScore.Checked);
            _report.Text = T("Reading the WAV file…");
            Controls.AddRange([_noteLabel, _range, _notes, _report]);

            _playAudio = Theme.CreateButton("Play audio", (_, _) => Audition(original: true), 112, 30);
            _playNotes = Theme.CreateButton("Play notes", (_, _) => Audition(original: false), 112, 30);
            _stop = Theme.CreateButton("■ Stop", (_, _) => StopAudio(), 76, 30);
            var cancel = Theme.CreateButton("Cancel", (_, _) => DialogResult = DialogResult.Cancel, 82, 30);
            _import = Theme.CreateButton("Import", (_, _) =>
            {
                if (Result?.Melody != null) DialogResult = DialogResult.OK;
            }, 94, 30, primary: true);
            _playAudio.Enabled = _playNotes.Enabled = _stop.Enabled = _import.Enabled = false;
            _playAudio.Location = new Point(MarginX, 451);
            _playNotes.Location = new Point(_playAudio.Right + 8, 451);
            _stop.Location = new Point(_playNotes.Right + 8, 451);
            _import.Location = new Point(ClientSize.Width - MarginX - _import.Width, 451);
            cancel.Location = new Point(_import.Left - 8 - cancel.Width, 451);
            Controls.AddRange([_playAudio, _playNotes, _stop, cancel, _import]);
            CancelButton = cancel;
            Shown += (_, _) => BeginReading();
            FormClosed += (_, _) => ReleaseAudio();
            Disposed += (_, _) => ReleaseAudio();
            Theme.ApplyDarkTitleBar(this);
        }

        private static Label Caption(int left, int top, int width, int height) => new()
        {
            Location = new Point(left, top), Size = new Size(width, height),
            ForeColor = Theme.TextSecondary, UseMnemonic = false,
        };

        private void AddField(string title, Control field, int x)
        {
            var label = Theme.CreateFieldLabel(title);
            label.Location = new Point(x, 199);
            field.Location = new Point(x, 218);
            field.AccessibleName = T(title);
            _adjustments.AddRange([label, field]);
            Controls.AddRange([label, field]);
        }

        private WavChannel Channel => (WavChannel)Math.Max(0, _channel.SelectedIndex);

        internal void BeginReading()
        {
            if (_started || _closed) return;
            _started = true;
            Pending = ReadAsync();
        }

        private async Task ReadAsync()
        {
            var token = _loading.Token;
            try
            {
                var audio = await Task.Run(() => _read(token), token);
                if (_closed) return;
                _audio = audio;
                _info.Text = F("{0:0.00} s   ·   {1} Hz   ·   {2}", audio.Duration / 100.0, audio.OriginalRate,
                    audio.Channels == 1 ? T("Mono") : T("Stereo"));
                _settingFields = true;
                if (audio.Channels == 1) _channel.Items.Add(T("Mono"));
                else _channel.Items.AddRange([T("Auto · louder channel"), T("Left channel"), T("Right channel")]);
                _channel.SelectedIndex = 0;
                _channel.Enabled = audio.Channels > 1;
                _strip.SetAudio(audio, Channel);
                if (audio.CanTranscribe)
                {
                    _start.Maximum = (audio.Duration - WavSelection.Minimum) / 100m;
                    _passage = WavSelection.At(audio.Duration, 0, WavSelection.Maximum);
                }
                if (audio.Score is { } score)
                {
                    _instruction.Visible = false;
                    _useScore.Visible = _scoreHint.Visible = true;
                    _useScore.Enabled = audio.CanTranscribe;
                    _useScore.Checked = true;
                    _tempo.Value = score.Bpm;
                }
                else if (audio.IgnoredScore)
                {
                    _instruction.ForeColor = Color.Goldenrod;
                    _instruction.Text = T("The saved score is unreadable or no longer matches the audio. Select a passage to transcribe instead.");
                }
                _settingFields = false;
                await DisplaySourceAsync();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                if (!_closed) ShowProblem(F("Import error: {0}", ex.Message));
            }
        }

        /// <summary>Keep the last passage and its grid independent from the complete, unquantized score.</summary>
        private Task DisplaySourceAsync()
        {
            if (_closed || _audio is not { } audio) return Task.CompletedTask;
            _analysis?.Cancel();
            StopAudio();
            var score = audio.Score;
            bool exact = _useScore.Checked && score != null;
            foreach (var control in _adjustments) control.Visible = !exact;
            _scoreFacts.Visible = exact;
            _strip.Enabled = !exact;
            _start.Enabled = _length.Enabled = !exact && audio.Duration > WavSelection.Minimum;
            _tempo.Enabled = _grid.Enabled = !exact;
            _noteLabel.Text = (exact ? T("Saved score") : T("Detected melody")).ToUpper(System.Globalization.CultureInfo.CurrentCulture);
            if (!exact)
            {
                _scoreHint.Text = T("Drag over the waveform to choose a passage, or return to the saved score.");
                SetFields(_passage);
                return AnalyzeAsync(debounce: false);
            }

            _scoreHint.Text = audio.CanTranscribe
                ? T("Clear this option to transcribe a passage from the audio instead.")
                : T("This recording falls outside the limits for audio selection. Its full score is available.");
            int notes = score!.Notes.Count(n => !n.IsRest);
            _values[0].Text = $"{score.Bpm} BPM";
            _values[1].Text = notes.ToString();
            _values[2].Text = (score.Notes.Count - notes).ToString();
            _values[3].Text = F("{0:0.00} s", score.TotalSeconds);
            _range.Text = T("Full recording · original timing");
            _strip.Selection = new WavSelection(0, audio.Duration);
            _strip.Invalidate();
            _excerpt = audio.WholeRecording();
            Result = new QuantizedMelody(score.Copy(), notes, 0, 0, 0, null);
            _report.ForeColor = Theme.TextSecondary;
            _report.Text = T("Import restores the entire melody, including leading and trailing rests. Ctrl+Z brings back the previous melody.");
            _notes.Invalidate();
            _import.Enabled = _playAudio.Enabled = _playNotes.Enabled = true;
            return Task.CompletedTask;
        }

        private void ShowProblem(string message)
        {
            _report.ForeColor = Color.Goldenrod;
            _report.Text = message;
        }

        private void ReadSelection()
        {
            if (_audio == null || _settingFields || _closed || _useScore.Checked) return;
            int start = (int)Math.Round(_start.Value * 100);
            int length = (int)Math.Round(_length.Value * 100);
            SelectPart(WavSelection.At(_audio.Duration, start, length));
        }

        private void SelectPart(WavSelection selection)
        {
            if (_closed || _useScore.Checked || _audio == null || selection == _strip.Selection) return;
            SetFields(selection);
            Pending = AnalyzeAsync(debounce: true);
        }

        private void SetFields(WavSelection selection)
        {
            _settingFields = true;
            _start.Value = selection.Start / 100m;
            _length.Maximum = Math.Min(WavSelection.Maximum, _audio!.Duration - selection.Start) / 100m;
            _length.Value = selection.Length / 100m;
            _settingFields = false;
            _passage = _strip.Selection = selection;
            _strip.Invalidate();
        }

        private void ShowInterval()
        {
            var selection = _strip.Selection;
            string span = F("{0:0.00} – {1:0.00} s", selection.Start / 100.0, selection.End / 100.0);
            if (_audio?.Channels == 2 && _excerpt != null)
                span += "   ·   " + (_excerpt.Channel == WavChannel.Left ? T("Left channel") : T("Right channel"));
            _range.Text = span;
        }

        private async Task AnalyzeAsync(bool debounce)
        {
            if (_closed || _audio is not { } recording) return;
            _analysis?.Cancel();
            using var operation = new CancellationTokenSource();
            _analysis = operation;
            var token = operation.Token;
            var selection = _strip.Selection;
            var channel = Channel;
            StopAudio();
            _excerpt = null;
            Result = null;
            _guess = null;
            ShowTempo();
            _import.Enabled = _playAudio.Enabled = _playNotes.Enabled = false;
            _notes.Invalidate();
            ShowInterval();
            _report.Text = T("Finding notes in the selection…");
            _report.ForeColor = Theme.TextSecondary;
            try
            {
                // Wait for a drag or repeated spinner edits to settle. A superseded result cannot be imported.
                if (debounce) await Task.Delay(130, token);
                var excerpt = await Task.Run(() => recording.Analyze(selection, channel, token), token);
                if (_closed || token.IsCancellationRequested) return;
                _excerpt = excerpt;
                _guess = excerpt.Tempo;
                _playAudio.Enabled = true;
                ShowInterval();
                Place();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
            {
                if (!_closed && !token.IsCancellationRequested) ShowProblem(F("Import error: {0}", ex.Message));
            }
            finally
            {
                if (_analysis == operation) _analysis = null;
            }
        }

        private void Place()
        {
            if (_closed || _settingFields || _useScore.Checked || _excerpt == null || _grid.SelectedIndex < 0) return;
            StopAudio();
            Result = _excerpt.Place((int)_tempo.Value, SnapOptions[_grid.SelectedIndex].Beats);
            // A passage is written in the slot's time signature, from a bar on its first note; a saved score keeps its own.
            if (Result.Melody is { } melody) melody.TimeSignature = _studio._pianoRoll.TimeSignature;
            _import.Enabled = _playNotes.Enabled = Result.Melody != null;
            _report.ForeColor = Result.Melody == null || Result.LeftOut > 0 ? Color.Goldenrod : Theme.TextSecondary;
            _report.Text = Result.Report;
            _notes.Invalidate();
            ShowTempo();
        }

        private static string GridLabel(double beats) =>
            SnapOptions.FirstOrDefault(option => Math.Abs(option.Beats - beats) < 1e-9).Label ?? "";

        /// <summary>Offers the pulse found in the selection; the BPM and grid change only when asked.</summary>
        private void ShowTempo()
        {
            if (_closed) return;
            bool settled = _excerpt != null && Result != null;
            OffersTempo = false;
            if (!settled) _tempoHint.Text = "";
            else if (_guess is not { } guess)
                _tempoHint.Text = T("No steady pulse found in the selection. Set BPM and grid by ear.");
            else if ((int)_tempo.Value == guess.Bpm && _grid.SelectedIndex >= 0 &&
                Math.Abs(SnapOptions[_grid.SelectedIndex].Beats - guess.GridBeats) < 1e-9)
                _tempoHint.Text = F("BPM and grid match the pulse found ({0} BPM · {1}).", guess.Bpm, GridLabel(guess.GridBeats));
            else
            {
                _tempoHint.Text = F("Pulse found in the selection: {0} BPM · grid {1}", guess.Bpm, GridLabel(guess.GridBeats));
                OffersTempo = !_useScore.Checked;
            }
            // Read the intended state, not Visible: a control reports hidden while its window is.
            _useTempo.Visible = OffersTempo;
            int right = OffersTempo ? _useTempo.Left - 8 : ClientSize.Width - MarginX;
            _tempoHint.Width = right - MarginX;
        }

        internal void ApplyTempo()
        {
            if (_closed || _guess is not { } guess || _useScore.Checked) return;
            int grid = Array.FindIndex(SnapOptions, option => Math.Abs(option.Beats - guess.GridBeats) < 1e-9);
            if (grid < 0) return;
            _settingFields = true;
            _tempo.Value = guess.Bpm;
            _grid.SelectedIndex = grid;
            _settingFields = false;
            Place();
        }

        private void Audition(bool original)
        {
            StopAudio();
            if (_studio._offline || _closed || _excerpt == null || Result == null) return;
            if (!original && Result.Melody == null) return;
            var preview = _studio._previewer;
            try
            {
                byte[] pcm = original ? _excerpt.Pcm(preview.Volume) :
                    Previewer.Render(Result.Melody!, preview.ToneMode, preview.Volume, preview.Profile);
                var format = new WaveFormat(original ? WavAudio.Rate : WavScore.SampleRate, 16, 1);
                _stream = new RawSourceWaveStream(new MemoryStream(pcm, writable: false), format);
                var output = new WaveOutEvent { DesiredLatency = 100 };
                _player = output;
                output.Init(_stream);
                output.PlaybackStopped += (_, _) => _studio.PostToUi(() =>
                {
                    if (_player == output) StopAudio();
                });
                output.Play();
                _stop.Enabled = true;
            }
            catch (Exception ex) when (ex is MmException or InvalidOperationException or InvalidDataException or NotSupportedException)
            {
                StopAudio();
                ShowProblem(F("Audio preview failed: {0}", ex.Message));
            }
        }

        private void StopAudio()
        {
            var output = _player;
            _player = null;
            if (!_closed) _stop.Enabled = false;
            try { output?.Stop(); }
            catch (MmException) { /* An unplugged output can only be closed. */ }
            output?.Dispose();
            _stream?.Dispose();
            _stream = null;
        }

        private void ReleaseAudio()
        {
            if (_closed) return;
            _closed = true;
            _loading.Cancel();
            _loading.Dispose();
            _analysis?.Cancel();
            StopAudio();
            _excerpt = null;
            _audio = null;
            _strip.SetAudio(null, WavChannel.Auto);
        }
    }

    /// <summary>Waveform overview: drag either way to mark a passage, or click to centre the current selection.</summary>
    private sealed class WaveStrip : Control
    {
        private WavAudio? _audio;
        private WavChannel _channel;
        private float[] _peaks = [];
        private int? _anchor;
        private bool _dragging;

        public WavSelection Selection { get; set; }
        public event Action<WavSelection>? SelectionRequested;

        public WaveStrip()
        {
            DoubleBuffered = ResizeRedraw = true;
            BackColor = Theme.BgCanvas;
            Cursor = Cursors.Cross;
            TabStop = false;
        }

        public void SetAudio(WavAudio? audio, WavChannel channel)
        {
            _audio = audio;
            _channel = channel;
            _peaks = [];
            if (!IsDisposed) Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || _audio == null) return;
            _anchor = e.X;
            _dragging = false;
            Capture = true;
        }

        private int TimeAt(int x) => (int)Math.Round(Math.Clamp(x / (double)Math.Max(1, Width - 1), 0, 1) * _audio!.Duration);

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_anchor is not int anchor || _audio == null || e.Button != MouseButtons.Left) return;
            _dragging |= Math.Abs(anchor - e.X) > 2;
            if (_dragging) SelectionRequested?.Invoke(WavSelection.Drag(_audio.Duration, TimeAt(anchor), TimeAt(e.X)));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_anchor is not int anchor || _audio == null || e.Button != MouseButtons.Left) return;
            _anchor = null;
            Capture = false;
            var selection = _dragging || Math.Abs(anchor - e.X) > 2
                ? WavSelection.Drag(_audio.Duration, TimeAt(anchor), TimeAt(e.X))
                : WavSelection.At(_audio.Duration, Math.Clamp(TimeAt(e.X) - Selection.Length / 2, 0, _audio.Duration - Selection.Length), Selection.Length);
            SelectionRequested?.Invoke(selection);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) _anchor = null;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (_audio == null || Width < 2 || Height < 24) return;
            if (_peaks.Length != Width) _peaks = _audio.Envelope(Width, _channel);
            int left = (int)Math.Floor(Selection.Start * (double)Width / _audio.Duration);
            int right = Math.Min(Width - 1, (int)Math.Ceiling(Selection.End * (double)Width / _audio.Duration));
            int height = Height - Font.Height - 8;
            int middle = height / 2;
            var g = e.Graphics;
            using var selected = new SolidBrush(Color.FromArgb(38, Theme.Accent));
            g.FillRectangle(selected, left, 0, right - left + 1, height);
            using var beat = new Pen(Theme.GridBar);
            for (int i = 0; i <= 4; i++)
            {
                int x = (Width - 1) * i / 4;
                g.DrawLine(beat, x, 0, x, height + 3);
                string mark = F("{0:0.00} s", _audio.Duration * i / 400.0);
                int w = TextRenderer.MeasureText(mark, Theme.MonoSmall).Width;
                int at = Math.Clamp(x - w / 2, 0, Math.Max(0, Width - w));
                TextRenderer.DrawText(g, mark, Theme.MonoSmall, new Point(at, height + 4), Theme.TextMuted);
            }
            g.DrawLine(beat, 0, middle, Width, middle);
            using var muted = new Pen(Theme.TextMuted);
            using var accent = new Pen(Theme.Accent);
            float scale = (middle - 5) / Math.Max(0.0001f, _peaks.Max());
            for (int x = 0; x < Width; x++)
            {
                float extent = _peaks[x] * scale;
                if (extent > 0.05f) g.DrawLine(x >= left && x <= right ? accent : muted, x, middle - extent, x, middle + extent);
            }
            g.DrawLine(accent, left, 0, left, height);
            g.DrawLine(accent, right, 0, right, height);
        }
    }
}
