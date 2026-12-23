using System.Xml.Linq;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

public sealed partial class MainForm
{
    private const string MusicXmlFilter = "MusicXML score (*.musicxml;*.mxl;*.xml)|*.musicxml;*.mxl;*.xml";
    private const string MusicXmlSaveFilter = "MusicXML score (*.musicxml)|*.musicxml|Compressed MusicXML (*.mxl)|*.mxl";
    private bool _musicXmlRepeats;

    /// <summary>Create → Import MusicXML…: a score from MuseScore, Finale, Sibelius or Dorico, then its part.</summary>
    private void OpenMusicXmlFile()
    {
        using var browse = new OpenFileDialog { Filter = T(MusicXmlFilter) };
        if (browse.ShowDialog(this) != DialogResult.OK) return;
        ImportMusicXml(browse.FileName, ask: true);
    }

    /// <summary>
    /// A dropped or opened score with one part imports at once; several parts, or the Create menu, ask for the part
    /// and the repeats first. Only Import changes the slot, in one step that Ctrl+Z takes back.
    /// </summary>
    private void ImportMusicXml(string path, bool ask)
    {
        try
        {
            var score = MusicXml.Load(path);
            var parts = MusicXml.Parts(score);
            int part = Math.Max(0, parts.ToList().FindIndex(candidate => candidate.Notes > 0));
            bool repeats = _musicXmlRepeats;
            if (ask || parts.Count(candidate => candidate.Notes > 0) > 1)
            {
                StopPlayback();
                var (dialog, choice, repeat) = BuildMusicXmlImportDialog(Path.GetFileName(path), score, parts);
                using (dialog)
                {
                    bool accepted = dialog.ShowDialog(this) == DialogResult.OK;
                    StopPlayback();
                    if (!accepted || choice.SelectedItem is not MusicXmlPart chosen) return;
                    part = chosen.Index;
                    repeats = _musicXmlRepeats = repeat.Checked;
                }
            }
            var result = MusicXml.Import(score, part, repeats);
            string name = result.Title ?? Path.GetFileNameWithoutExtension(path);
            if (result.Parts > 1) name = $"{name} - {result.Part}";
            string savedPath = SaveMelodyToLibrary(name.Length > 40 ? name[..40] : name, result.Melody);
            ReplaceComposition(result.Melody);
            SetStatus(F("Imported {0}. Ctrl+Z restores the previous melody.", Path.GetFileName(savedPath)) + " " + result.Report);
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            SetStatus(F("MusicXML error: {0}", ex.Message));
        }
    }

    /// <summary>The parts of a score, the repeats choice and what the chosen part becomes, with Listen to hear it.</summary>
    internal (Form Dialog, ComboBox Parts, CheckBox Repeats) BuildMusicXmlImportDialog(string file, XDocument score, IReadOnlyList<MusicXmlPart> parts)
    {
        var dialog = StudioDialog("Import MusicXML", 540, 252);
        var name = new Label
        {
            Text = file, Location = new Point(14, 14), Size = new Size(512, 20), AutoEllipsis = true,
            Font = Theme.UiFontBold, ForeColor = Theme.TextPrimary, UseMnemonic = false,
        };
        var hint = new Label
        {
            Text = T("The first voice of the chosen part becomes the melody; chords keep their top note."),
            Location = new Point(14, 40), Size = new Size(512, 34), ForeColor = Theme.TextSecondary,
        };
        var partLabel = new Label { Text = T("Part"), Location = new Point(14, 88), AutoSize = true, ForeColor = Theme.TextSecondary };
        var choice = Theme.CreateComboBox(442);
        choice.Location = new Point(84, 84);
        choice.AccessibleName = T("Part");
        foreach (var part in parts) choice.Items.Add(part);
        var repeats = new CheckBox { Text = T("Play repeats"), Checked = _musicXmlRepeats, AutoSize = true, Location = new Point(84, 120) };
        var report = new Label { Location = new Point(14, 150), Size = new Size(512, 52), ForeColor = Theme.TextMuted, UseMnemonic = false };

        MusicXmlImport? preview = null;
        var ok = Theme.CreateButton("Import", (_, _) => dialog.DialogResult = DialogResult.OK, width: 84, height: 30, primary: true);
        ok.Location = new Point(dialog.ClientSize.Width - 14 - ok.Width, 208);
        var cancel = Theme.CreateButton("Cancel", (_, _) => dialog.DialogResult = DialogResult.Cancel, width: 76, height: 30);
        cancel.Location = new Point(ok.Left - 8 - cancel.Width, 208);
        var listen = Theme.CreateButton("Listen", (_, _) =>
        {
            if (preview != null) StartPlayback(0, preview.Melody);
        }, width: 84, height: 30);
        listen.Location = new Point(14, 208);

        void Describe()
        {
            StopPlayback();
            preview = null;
            if (choice.SelectedItem is MusicXmlPart part)
            {
                try
                {
                    preview = MusicXml.Import(score, part.Index, repeats.Checked);
                    report.Text = preview.Report;
                }
                catch (Exception ex) when (ex is FormatException or InvalidDataException)
                {
                    report.Text = ex.Message;
                }
            }
            ok.Enabled = listen.Enabled = preview != null;
        }

        choice.SelectedIndexChanged += (_, _) => Describe();
        repeats.CheckedChanged += (_, _) => Describe();
        if (choice.Items.Count > 0) choice.SelectedIndex = Math.Max(0, parts.ToList().FindIndex(part => part.Notes > 0));
        else Describe();
        dialog.Controls.AddRange([name, hint, partLabel, choice, repeats, report, listen, cancel, ok]);
        dialog.CancelButton = cancel;
        Theme.ApplyDarkTitleBar(dialog);
        return (dialog, choice, repeats);
    }

    /// <summary>Export → MusicXML score…: the slot for MuseScore and other notation editors, plain or compressed.</summary>
    private void ExportMusicXml()
    {
        var melody = CurrentMelody();
        if (!melody.Notes.Any(note => !note.IsRest))
        {
            SetStatus("Add notes before exporting MusicXML.");
            return;
        }
        using var dialog = new SaveFileDialog
        {
            Filter = T(MusicXmlSaveFilter),
            FileName = $"printmelody_m{ActiveSlot + 1}.musicxml",
            DefaultExt = "musicxml",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        TryFileOperation(() =>
        {
            MusicXml.Save(dialog.FileName, melody, $"{SlotName(ActiveSlot)} M{ActiveSlot + 1}");
            SetStatus(F("MusicXML saved: {0}", Path.GetFileName(dialog.FileName)));
        });
    }
}
