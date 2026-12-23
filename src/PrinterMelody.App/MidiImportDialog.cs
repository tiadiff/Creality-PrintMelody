using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

/// <summary>Choose the melody track, chord handling and octave before converting a MIDI file.</summary>
internal sealed class MidiImportDialog : Form
{
    private readonly MidiScore _score;
    private readonly Action<Melody> _preview;
    private readonly ListBox _tracks = new();
    private readonly ComboBox _chords = Theme.CreateComboBox(150);
    private readonly ComboBox _octave = Theme.CreateComboBox(96);
    private readonly Label _summary = new() { ForeColor = Theme.TextSecondary, UseMnemonic = false, Font = Theme.UiSmall };
    private readonly DarkButton _import;
    private readonly DarkButton _listen;

    public Melody? Result { get; private set; }
    public string Report { get; private set; } = "";

    public MidiImportDialog(MidiScore score, string fileName, Action<Melody> preview, Action stop)
    {
        _score = score;
        _preview = preview;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = F("Import MIDI  ·  {0}", fileName);
        ClientSize = new Size(560, 372);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        BackColor = Theme.BgSurface;
        ForeColor = Theme.TextPrimary;
        Font = Theme.UiFont;

        Label Field(string text, int x, int y)
        {
            var label = Theme.CreateFieldLabel(text);
            label.Location = new Point(x, y);
            return label;
        }

        _tracks.SetBounds(16, 34, 528, 188);
        _tracks.BorderStyle = BorderStyle.None;
        _tracks.BackColor = Theme.BgCanvas;
        _tracks.ForeColor = Theme.TextPrimary;
        _tracks.DrawMode = DrawMode.OwnerDrawFixed;
        _tracks.ItemHeight = 28;
        _tracks.IntegralHeight = false;
        _tracks.AccessibleName = T("Melody track");
        _tracks.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            var track = (MidiTrack)_tracks.Items[e.Index];
            bool hot = e.State.HasFlag(DrawItemState.Selected);
            using var fill = new SolidBrush(hot ? Theme.BgPressed : Theme.BgCanvas);
            e.Graphics.FillRectangle(fill, e.Bounds);
            var color = track.Notes.Count == 0 ? Theme.TextHint : hot ? Theme.Accent : Theme.TextPrimary;
            TextRenderer.DrawText(e.Graphics, track.ToString() + (track.Index == score.DefaultTrack ? "   ·   " + T("suggested") : ""),
                Theme.UiFont, Rectangle.Inflate(e.Bounds, -10, 0), color,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        };
        foreach (var track in score.Tracks) _tracks.Items.Add(track);
        _tracks.SelectedIndex = score.DefaultTrack;

        _chords.Items.AddRange([T("Highest note"), T("Lowest note"), T("Arpeggio")]);
        _chords.SelectedIndex = 0;
        _chords.Location = new Point(16, 256);
        _chords.AccessibleName = T("Chords");
        _octave.AccessibleName = T("Octave");
        _octave.Items.AddRange([T("Auto"), "−2", "−1", "0", "+1", "+2"]);
        _octave.SelectedIndex = 0;
        _octave.Location = new Point(182, 256);
        _summary.SetBounds(296, 238, 248, 76);

        _listen = Theme.CreateButton("▶  Listen", (_, _) =>
        {
            if (Convert() is { } melody) _preview(melody);
        }, 92, 30, primary: false);
        _listen.Location = new Point(16, 326);
        var cancel = Theme.CreateButton("Cancel", (_, _) => DialogResult = DialogResult.Cancel, 80, 30);
        cancel.Location = new Point(368, 326);
        _import = Theme.CreateButton("Import", (_, _) =>
        {
            Result = Convert();
            if (Result != null) DialogResult = DialogResult.OK;
        }, 88, 30, primary: true);
        _import.Location = new Point(456, 326);

        Controls.AddRange([Field("Melody track", 16, 14), _tracks, Field("Chords", 16, 236), _chords,
            Field("Octave", 182, 236), _octave, _summary, _listen, cancel, _import]);
        CancelButton = cancel;
        _tracks.SelectedIndexChanged += (_, _) => Convert();
        _chords.SelectedIndexChanged += (_, _) => Convert();
        _octave.SelectedIndexChanged += (_, _) => Convert();
        _tracks.DoubleClick += (_, _) => _import.PerformClick();
        FormClosed += (_, _) => stop();
        Convert();
    }

    private Melody? Convert()
    {
        try
        {
            if (_tracks.SelectedItem is not MidiTrack track || track.Notes.Count == 0)
                throw new FormatException(T("Choose a track with pitched notes."));
            int? octaves = _octave.SelectedIndex <= 0 ? null : _octave.SelectedIndex - 3;
            var melody = MelodyStudioTools.ConvertMidi(_score, track.Index, (ChordMode)_chords.SelectedIndex, octaves, out string report);
            Report = report;
            _summary.ForeColor = Theme.TextSecondary;
            _summary.Text = F("{0} notes   ·   {1:0.0} s   ·   {2} BPM", melody.Notes.Count(n => !n.IsRest), melody.TotalSeconds, melody.Bpm)
                + "\n" + (report.Length > 0 ? report.Replace("; ", "\n") : T("No notes lost."));
            _import.Enabled = _listen.Enabled = true;
            return melody;
        }
        catch (FormatException ex)
        {
            _summary.ForeColor = Color.Goldenrod;
            _summary.Text = ex.Message;
            _import.Enabled = _listen.Enabled = false;
            return null;
        }
    }
}
