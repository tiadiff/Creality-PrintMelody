using System.Drawing.Drawing2D;
using NAudio;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

// Create → Record live with the metronome: keys are timed against the clicks and placed on a grid at Stop.
public sealed partial class MainForm
{
    private volatile LiveSession? _live;
    private Func<ILiveSound>? _createLiveSound;

    /// <summary>The sound of the Record live window: silent in the offline view, replaced by tests.</summary>
    internal Func<ILiveSound> CreateLiveSound
    {
        get => _createLiveSound ?? DefaultLiveSound;
        set => _createLiveSound = value;
    }

    private ILiveSound DefaultLiveSound() =>
        _offline ? new SilentLiveSound() : new LiveSound(_previewer.ToneMode, _previewer.Profile, _previewer.Volume);

    private void OpenLiveDialog()
    {
        StopPlayback();
        ILiveSound sound;
        try
        {
            sound = CreateLiveSound();
        }
        catch (Exception ex) when (ex is MmException or InvalidOperationException)
        {
            SetStatus(T("No sound output was found for the clicks. Connect speakers or headphones, then try again."));
            return;
        }
        using var dialog = BuildLiveDialog(sound);
        dialog.ShowDialog(this);
    }

    /// <summary>
    /// Keys sound at once and, between Record and Stop, are timed against the clicks at the slot's tempo. Stop
    /// places the take on the chosen grid (choosing another grid places it again); Use puts it in the slot.
    /// </summary>
    internal Form BuildLiveDialog(ILiveSound sound)
    {
        int bpm = (int)_bpm.Value;
        var session = new LiveSession(sound, bpm, _pianoRoll.TimeSignature);
        _live = session;
        const int width = 560, margin = 16, inner = width - 2 * margin;
        var dialog = StudioDialog("Record live with the metronome", width, 320);
        var intro = new Label
        {
            Text = F("Use Z–M and Q–I on the PC or turn on a MIDI keyboard in Create. After a count-in of {2} clicks in {3}, play one note at a time at {0} BPM for up to {1:0} s.",
                bpm, LiveTake.MaxSeconds, session.CountInBeats, session.Signature),
            Location = new Point(margin, 12), Size = new Size(inner, 64), ForeColor = Theme.TextSecondary, UseMnemonic = false,
        };
        var beat = new Label
        {
            Text = T("Ready to record"), Location = new Point(margin, 84), AutoSize = true,
            Font = Theme.UiFontBold, ForeColor = Theme.TextPrimary, UseMnemonic = false,
        };
        var grid = Theme.CreateComboBox(76);
        grid.AccessibleName = T("Grid (note value)");
        foreach (var (label, _) in SnapOptions) grid.Items.Add(label);
        int current = Array.FindIndex(SnapOptions, option => Math.Abs(option.Beats - _pianoRoll.SnapBeats) < 1e-9);
        grid.SelectedIndex = current >= 0 ? current : 1;
        grid.Location = new Point(width - margin - grid.Width, 80);
        var gridLabel = Theme.CreateFieldLabel("GRID");
        gridLabel.Location = new Point(grid.Left - 8 - gridLabel.PreferredWidth, 86);
        var strip = new Panel { Location = new Point(margin, 112), Size = new Size(inner, 84), BackColor = Theme.BgCanvas };
        var result = new Label
        {
            Text = T("Only notes are recorded, not audio. After Stop, change the grid to adjust the rhythm without playing again."),
            Location = new Point(margin, 204), Size = new Size(inner, 60), ForeColor = Theme.TextSecondary, UseMnemonic = false,
        };

        DarkButton record = null!, listen = null!, use = null!;
        Melody? found = null;
        string report = "";
        var timer = new System.Windows.Forms.Timer { Interval = 40 };
        var held = new HashSet<Keys>();

        double GridBeats() => SnapOptions[Math.Max(0, grid.SelectedIndex)].Beats;

        void Place()
        {
            if (session.Take == null || session.Recording || dialog.Disposing || dialog.IsDisposed) return;
            // An audition of the old grid must not continue while a different score is shown.
            if (_transport.Audition) StopPlayback();
            var live = session.Take.Place(GridBeats());
            found = live.Melody;
            report = live.Report;
            result.Text = report;
            result.ForeColor = found != null ? Theme.TextSecondary : Color.Goldenrod;
            beat.Text = found != null ? F("Take of {0:0.0} s", found.TotalSeconds) : T("Ready to record");
            beat.ForeColor = Theme.TextPrimary;
            if (session.OutputLost)
            {
                record.Enabled = false;
                beat.Text = T("Audio lost · reopen to record");
                beat.ForeColor = Color.Goldenrod;
                if (found == null) result.Text = T("Reconnect the audio output and open this window again.");
            }
            listen.Enabled = use.Enabled = found != null;
            strip.Invalidate();
        }

        void Finish(bool expired)
        {
            session.Stop();
            timer.Stop();
            record.Text = T("● Record again");
            Place();
            if (expired && !session.OutputLost)
                result.Text = F("The take stopped by itself after {0:0} s.", LiveTake.MaxSeconds) + " " + result.Text;
        }

        timer.Tick += (_, _) =>
        {
            if (!session.Recording) return;
            if (session.Expired)
            {
                Finish(expired: true);
                return;
            }
            double seconds = session.Seconds;
            double now = session.Take!.BeatAt(seconds);
            int countIn = session.CountInBeats;
            var (bar, beatInBar) = session.Take.BarAndBeat(now);
            beat.Text = now < 0
                ? F("Count-in  {0} / {1}", Math.Clamp((int)Math.Floor(now) + countIn + 1, 1, countIn), countIn)
                : F("● REC   bar {0} · beat {1}    /    {2:0} s left", bar, beatInBar, Math.Ceiling(session.Take.EndSeconds - seconds));
            beat.ForeColor = now < 0 ? Theme.TextPrimary : Color.Salmon;
            strip.Invalidate();
        };

        strip.Paint += (_, e) => DrawTake(e.Graphics, strip.ClientSize, session, found);

        record = Theme.CreateButton("● Record", (_, _) =>
        {
            if (session.Recording)
            {
                Finish(expired: false);
                return;
            }
            StopPlayback();
            found = null;
            listen.Enabled = use.Enabled = false;
            session.Record();
            beat.Text = F("Count-in  {0} / {1}", 1, session.CountInBeats);
            beat.ForeColor = Theme.TextPrimary;
            timer.Start();
            record.Text = T("■ Stop");
            result.Text = T("Recording… play along with the clicks, then press Stop.");
            result.ForeColor = Theme.TextSecondary;
            strip.Invalidate();
        }, 150, 30, primary: true);
        Theme.WidenFor(record, "■ Stop", "● Record again");
        listen = Theme.CreateButton("Listen", (_, _) =>
        {
            if (found != null) StartPlayback(0, found);
        }, 84, 30);
        use = Theme.CreateButton("Use", (_, _) =>
        {
            if (found == null) return;
            StopPlayback();
            ReplaceComposition(found);
            SetStatus(F("Live take placed in {0}. Ctrl+Z restores the previous melody.", SlotName(ActiveSlot)) + " " + report);
            dialog.DialogResult = DialogResult.OK;
        }, 84, 30, primary: true);
        var cancel = Theme.CreateButton("Cancel", (_, _) => dialog.DialogResult = DialogResult.Cancel, 76, 30);
        listen.Enabled = use.Enabled = false;
        const int buttons = 272;
        record.Location = new Point(margin, buttons);
        listen.Location = new Point(record.Right + 8, buttons);
        use.Location = new Point(width - margin - use.Width, buttons);
        cancel.Location = new Point(use.Left - 8 - cancel.Width, buttons);
        grid.SelectedIndexChanged += (_, _) => Place();

        // The PC keyboard plays like the editor's: a key held down repeats, but only its first press counts.
        dialog.KeyPreview = true;
        dialog.KeyDown += (_, e) =>
        {
            if (e.Control || e.Alt || !KeyboardMidiMap.TryGetValue(e.KeyCode, out int pitch)) return;
            e.Handled = e.SuppressKeyPress = true;
            if (held.Add(e.KeyCode)) session.Press(pitch);
        };
        dialog.KeyUp += (_, e) =>
        {
            if (!held.Remove(e.KeyCode) || !KeyboardMidiMap.TryGetValue(e.KeyCode, out int pitch)) return;
            e.Handled = true;
            session.Release(pitch);
        };
        // A key let go in another window never reports it: its note ends when this window loses the keyboard.
        dialog.Deactivate += (_, _) =>
        {
            session.ReleaseHeld();
            held.Clear();
        };

        dialog.Controls.AddRange([intro, beat, gridLabel, grid, strip, result, record, listen, cancel, use]);
        dialog.CancelButton = cancel;
        dialog.ActiveControl = record;
        void CloseSession()
        {
            timer.Dispose();
            if (ReferenceEquals(_live, session)) _live = null;
            session.Dispose();
        }
        dialog.FormClosed += (_, _) =>
        {
            CloseSession();
            StopPlayback();
        };
        dialog.Disposed += (_, _) => CloseSession();
        Theme.ApplyDarkTitleBar(dialog);
        return dialog;
    }

    /// <summary>
    /// The take as a strip of notes, C4 at the bottom and C7 at the top: while recording, the last bars with the
    /// count-in shaded and the playhead; once placed, the whole take on its grid. Bar lines follow the clicks while
    /// recording and the bars of the placed melody, with its pickup, afterwards.
    /// </summary>
    private static void DrawTake(Graphics graphics, Size size, LiveSession? session, Melody? placed, bool alignToAudio = false)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var notes = new List<(int Pitch, double Start, double End)>();
        double from, to, playhead = double.NaN;
        if (session is { Recording: true, Take: not null })
        {
            double seconds = Math.Min(session.Seconds, session.Take.EndSeconds);
            playhead = session.Take.BeatAt(seconds);
            from = Math.Max(-session.CountInBeats, playhead - 12);
            to = from + 16;
            notes.AddRange(session.Take.Played(seconds));
        }
        else if (placed != null)
        {
            double beat = 0;
            foreach (var note in placed.Notes)
            {
                if (!note.IsRest)
                {
                    int pitch = Array.IndexOf(Melody.NoteNames, note.Name) + 12 * (note.Octave + 1);
                    notes.Add((pitch, beat, beat + note.Beats));
                }
                beat += note.Beats;
            }
            from = 0;
            // Saved WAV scores include their original silence and cover the entire waveform.
            to = alignToAudio ? Math.Max(beat, 0.0001) : Math.Max(8, Math.Ceiling(beat));
        }
        else
        {
            from = session == null ? 0 : -session.CountInBeats;
            to = from + 16;
        }

        float X(double beat) => (float)((beat - from) / (to - from) * size.Width);
        float Y(int pitch) => (float)(size.Height - 8 - (PitchRange.Fold(pitch) - PitchRange.Lowest) / (double)(PitchRange.Highest - PitchRange.Lowest) * (size.Height - 16));

        if (from < 0)
        {
            using var countIn = new SolidBrush(Theme.BgCanvasAlt);
            graphics.FillRectangle(countIn, 0, 0, X(Math.Min(0, to)), size.Height);
        }
        using var beatPen = new Pen(Theme.GridBeat);
        using var barPen = new Pen(Theme.GridBar);
        for (int b = (int)Math.Ceiling(from); b <= to; b++)
        {
            float x = X(b);
            graphics.DrawLine(beatPen, x, 0, x, size.Height);
        }
        // A bar of 9/8 or 3/8 can start between two beats, so bar lines are drawn on their own.
        var (meter, firstBar) = session is { Recording: true } || placed == null
            ? (session?.Signature ?? TimeSignature.Common, 0.0)
            : (placed.TimeSignature, placed.Pickup);
        double barLength = meter.BarBeats;
        for (double line = firstBar + Math.Ceiling((from - firstBar) / barLength - 1e-9) * barLength; line <= to + 1e-9; line += barLength)
        {
            float x = X(line);
            graphics.DrawLine(barPen, x, 0, x, size.Height);
        }
        using var fill = new SolidBrush(Theme.Accent);
        foreach (var (pitch, start, end) in notes)
        {
            if (end < from || start > to) continue;
            float left = X(start), y = Y(pitch);
            float width = X(end) - left;
            if (alignToAudio && width > 3) width -= 1; // Distinguish adjacent attacks of the same pitch.
            graphics.FillRectangle(fill, left, y - 3, Math.Max(alignToAudio ? 1 : 3, width), 6);
        }
        if (!double.IsNaN(playhead))
        {
            using var head = new Pen(Color.Salmon, 2);
            float x = X(playhead);
            graphics.DrawLine(head, x, 0, x, size.Height);
        }
    }
}
