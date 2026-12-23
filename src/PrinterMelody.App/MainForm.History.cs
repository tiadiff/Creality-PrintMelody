using System.Globalization;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

// ⋯ → Install history: what the printer held after each successful install from this PC.
public sealed partial class MainForm
{
    /// <summary>Null in the offline view, which never writes the user's files; tests use a folder of their own.</summary>
    internal InstallHistory? History { get; set; }

    /// <summary>Keeps what the printer holds after a successful install. A failure here never undoes the install.</summary>
    internal void RecordInstall(int[] modes, InstalledSound[] sounds)
    {
        if (History == null) return;
        try
        {
            History.Add(new InstallRecord(DateTimeOffset.Now, _selectedPrinter?.ToString() ?? "", modes, sounds));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            SetStatus(F("Installed, but the install history could not be saved: {0}", ex.Message));
        }
    }

    private void OpenHistory()
    {
        using var dialog = BuildHistoryDialog(History?.Load() ?? []);
        dialog.ShowDialog(this);
    }

    private static string When(InstallRecord record) => record.When.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);

    /// <summary>Sounds as reference A for their slots: Alt+A plays them, Alt+B the draft.</summary>
    private void UseAsReferences(IEnumerable<InstalledSound> sounds)
    {
        foreach (var sound in sounds.Where(s => s.Melody != null))
            _session.References[sound.Mode - 1] = sound.Melody!.Copy();
        _session.ShowReference = true;
        UpdateReference();
        ScheduleRecovery();
    }

    internal Form BuildHistoryDialog(IReadOnlyList<InstallRecord> records)
    {
        var dialog = StudioDialog("Install history", 560, 332);
        var list = new ListBox
        {
            Location = new Point(16, 16), Size = new Size(528, 112), IntegralHeight = false,
            BackColor = Theme.BgCanvas, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.None, Font = Theme.UiFont,
        };
        foreach (var record in records)
            list.Items.Add(F("{0}  ·  {1}  ·  {2}", When(record), string.Join(", ", record.Modes.Select(m => SlotName(m - 1))), record.Printer));
        dialog.Controls.Add(list);

        var descriptions = new Label[3];
        for (int i = 0; i < 3; i++)
        {
            int y = 140 + i * 26;
            dialog.Controls.Add(new Label { Text = $"{SlotName(i)}  ·  M{i + 1}", Font = Theme.UiFontBold, ForeColor = Theme.TextPrimary, Location = new Point(16, y), AutoSize = true });
            descriptions[i] = new Label { Location = new Point(132, y), Size = new Size(412, 20), AutoEllipsis = true, UseMnemonic = false, ForeColor = Theme.TextMuted };
            dialog.Controls.Add(descriptions[i]);
        }
        dialog.Controls.Add(new Label
        {
            Text = records.Count == 0
                ? F("No installs yet. Each successful install from this PC is kept here, the last {0}.", InstallHistory.DefaultKeep)
                : T("What the printer held after each install from this PC, newest first. Compare a set with your drafts as A references, or load one sound into the active slot."),
            ForeColor = Theme.TextMuted, Location = new Point(16, 222), Size = new Size(528, 52),
        });

        InstallRecord? Selected() => list.SelectedIndex >= 0 ? records[list.SelectedIndex] : null;
        var compare = Theme.CreateButton("Use as A references", (_, _) =>
        {
            if (Selected() is not { } record) return;
            UseAsReferences(record.Sounds);
            SetStatus(F("The sounds installed on {0} are now reference A. Alt+A plays them, Alt+B your draft.", When(record)));
            dialog.DialogResult = DialogResult.OK;
        }, 150, 30, primary: true);
        var load = Theme.CreateButton(F("Load into {0}", SlotName(ActiveSlot)), (_, _) =>
        {
            if (Selected() is not { } record || record.Sounds[ActiveSlot].Melody is not { } melody) return;
            ReplaceComposition(melody.Copy());
            SetStatus(F("Loaded the sound installed on {0}. Ctrl+Z restores your draft.", When(record)));
            dialog.DialogResult = DialogResult.OK;
        }, 136, 30);
        var close = Theme.CreateButton("Close", (_, _) => dialog.DialogResult = DialogResult.Cancel, 80, 30);
        compare.Location = new Point(16, 286);
        load.Location = new Point(compare.Right + 8, 286);
        close.Location = new Point(dialog.ClientSize.Width - 16 - close.Width, 286);

        void Show()
        {
            var record = Selected();
            for (int i = 0; i < 3; i++)
            {
                var sound = record?.Sounds[i];
                descriptions[i].Text = sound?.Describe() ?? "";
                descriptions[i].ForeColor = sound?.Melody != null ? Theme.Accent : Theme.TextMuted;
            }
            compare.Enabled = record?.HasMelodies == true;
            load.Enabled = record?.Sounds[ActiveSlot].Melody != null;
        }
        list.SelectedIndexChanged += (_, _) => Show();
        if (records.Count > 0) list.SelectedIndex = 0;
        Show();

        dialog.Controls.AddRange([compare, load, close]);
        dialog.CancelButton = close;
        Theme.ApplyDarkTitleBar(dialog);
        return dialog;
    }
}
