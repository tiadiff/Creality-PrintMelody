using System.Diagnostics;
using System.Globalization;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

// Create → Hum or whistle a melody: the microphone records only while Record is on.
public sealed partial class MainForm
{
    private void OpenHumDialog()
    {
        if (!MicrophoneRecorder.Available)
        {
            SetStatus(T("No microphone found. Connect one, or allow desktop apps to use it in Windows settings."));
            return;
        }
        StopPlayback();
        using var dialog = BuildHumDialog(() => new MicrophoneRecorder());
        dialog.ShowDialog(this);
    }

    /// <summary>
    /// Records while Record is on, at the slot's tempo and the editor's grid, and writes the notes in the slot's time
    /// signature. The sound stays in memory and is dropped with the dialog; Listen plays the notes found and Use puts
    /// them in the slot (Ctrl+Z restores it).
    /// </summary>
    internal Form BuildHumDialog(Func<IAudioRecorder> createRecorder)
    {
        int bpm = (int)_bpm.Value;
        double grid = _pianoRoll.SnapBeats;
        var signature = _pianoRoll.TimeSignature;
        var dialog = StudioDialog("Hum or whistle a melody", 540, 262);
        var intro = new Label
        {
            Text = F("Hum, sing or whistle up to {0:0} s, one note at a time, at {1} BPM. Notes snap to the editor's grid. The sound is only kept in memory until this window closes.",
                HumTranscriber.MaxSeconds, bpm),
            Location = new Point(16, 14), Size = new Size(508, 54), ForeColor = Theme.TextSecondary,
        };
        float level = 0;
        var meter = new Panel { Location = new Point(16, 78), Size = new Size(430, 12), BackColor = Theme.BgControl };
        meter.Paint += (_, e) =>
        {
            double db = 20 * Math.Log10(Math.Max(level, 1e-4f));
            int width = (int)(meter.Width * Math.Clamp((db + 60) / 60, 0, 1));
            using var fill = new SolidBrush(level >= 0.99f ? Color.Salmon : Theme.Accent);
            e.Graphics.FillRectangle(fill, 0, 0, width, meter.Height);
        };
        var clock = new Label
        {
            Text = 0.0.ToString("0.0 s", CultureInfo.CurrentCulture), Location = new Point(458, 75), AutoSize = true,
            ForeColor = Theme.TextMuted, Font = Theme.MonoSmall,
        };
        var result = new Label
        {
            Text = T("Press Record, then start when you are ready."),
            Location = new Point(16, 102), Size = new Size(508, 72), ForeColor = Theme.TextSecondary, UseMnemonic = false,
        };

        DarkButton record = null!, listen = null!, use = null!;
        IAudioRecorder? recorder = null;
        Melody? found = null;
        string report = "";
        var watch = new Stopwatch();
        var timer = new System.Windows.Forms.Timer { Interval = 50 };

        void Finish()
        {
            timer.Stop();
            watch.Stop();
            var active = recorder;
            recorder = null;
            level = 0;
            meter.Invalidate();
            record.Text = T("● Record again");
            if (active == null) return;
            try
            {
                var hum = HumTranscriber.Transcribe(active.Stop(), active.SampleRate, bpm, grid);
                found = hum.Melody;
                // The first note found starts a bar of the slot's time signature.
                if (found != null) found.TimeSignature = signature;
                report = hum.Report;
                result.Text = report;
                result.ForeColor = found != null ? Theme.TextSecondary : Color.Goldenrod;
            }
            catch (PrinterJobProblemException ex)
            {
                found = null;
                result.Text = ex.Message;
                result.ForeColor = Color.Goldenrod;
            }
            finally
            {
                active.Dispose();
            }
            listen.Enabled = use.Enabled = found != null;
        }

        timer.Tick += (_, _) =>
        {
            if (recorder == null) return;
            level = recorder.Level;
            meter.Invalidate();
            clock.Text = watch.Elapsed.TotalSeconds.ToString("0.0 s", CultureInfo.CurrentCulture);
            if (watch.Elapsed.TotalSeconds >= HumTranscriber.MaxSeconds) Finish();
        };

        record = Theme.CreateButton("● Record", (_, _) =>
        {
            if (recorder != null)
            {
                Finish();
                return;
            }
            StopPlayback();
            found = null;
            listen.Enabled = use.Enabled = false;
            var created = createRecorder();
            try
            {
                created.Start();
            }
            catch (PrinterJobProblemException ex)
            {
                created.Dispose();
                result.Text = ex.Message;
                result.ForeColor = Color.Goldenrod;
                return;
            }
            recorder = created;
            watch.Restart();
            timer.Start();
            record.Text = T("■ Stop");
            result.Text = T("Recording… press Stop when you are done.");
            result.ForeColor = Theme.TextSecondary;
        }, 150, 30, primary: true);
        listen = Theme.CreateButton("Listen", (_, _) =>
        {
            if (found != null) StartPlayback(0, found);
        }, 84, 30);
        use = Theme.CreateButton("Use", (_, _) =>
        {
            if (found == null) return;
            StopPlayback();
            ReplaceComposition(found);
            SetStatus(F("Hummed melody placed in {0}. Ctrl+Z restores the previous melody.", SlotName(ActiveSlot)) + " " + report);
            dialog.DialogResult = DialogResult.OK;
        }, 84, 30, primary: true);
        var cancel = Theme.CreateButton("Cancel", (_, _) => dialog.DialogResult = DialogResult.Cancel, 76, 30);
        listen.Enabled = use.Enabled = false;
        record.Location = new Point(16, 214);
        listen.Location = new Point(record.Right + 8, 214);
        use.Location = new Point(dialog.ClientSize.Width - 16 - use.Width, 214);
        cancel.Location = new Point(use.Left - 8 - cancel.Width, 214);
        dialog.Controls.AddRange([intro, meter, clock, result, record, listen, cancel, use]);
        dialog.CancelButton = cancel;
        dialog.FormClosed += (_, _) =>
        {
            timer.Dispose();
            if (recorder != null)
            {
                try
                {
                    recorder.Stop();
                }
                catch (PrinterJobProblemException)
                {
                    // Closing anyway: nothing was kept.
                }
                recorder.Dispose();
                recorder = null;
            }
            StopPlayback();
        };
        Theme.ApplyDarkTitleBar(dialog);
        return dialog;
    }
}
