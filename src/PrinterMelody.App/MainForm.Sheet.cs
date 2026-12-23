using System.Drawing.Printing;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

public sealed partial class MainForm
{
    private const string SheetFilter = "PDF document (*.pdf)|*.pdf|PNG image (*.png)|*.png";

    /// <summary>The melody of the slot being edited, as the sheet and the exports read it.</summary>
    internal Melody ActiveSlotMelody => CurrentMelody();
    private bool _sheetNames = true;

    /// <summary>Export → Sheet music…: the slot on a treble staff, to read along, save as pictures or print.</summary>
    private void ShowSheetMusic()
    {
        var melody = CurrentMelody();
        if (!melody.Notes.Any(note => !note.IsRest))
        {
            SetStatus("Add notes to see the sheet music.");
            return;
        }
        using var dialog = BuildSheetMusicDialog(melody, $"{SlotName(ActiveSlot)} M{ActiveSlot + 1}", editsSlot: true);
        dialog.ShowDialog(this);
    }

    /// <summary>
    /// The score on white paper as wide as the window, which can be enlarged; the note names follow ? → Note names
    /// and can be hidden. Listen plays the slot and marks each note as it sounds, and a click on a note listens
    /// from there. Images and prints are laid out on their pages, whatever the size of the window. Time and Pickup
    /// set the bars of the slot when the sheet shows the slot being edited: one step that can be undone.
    /// </summary>
    internal Form BuildSheetMusicDialog(Melody melody, string heading, bool editsSlot = false)
    {
        var dialog = StudioDialog("Sheet music", 1040, 640);
        dialog.FormBorderStyle = FormBorderStyle.Sizable;
        dialog.MaximizeBox = true;
        dialog.MinimumSize = new Size(960, 360);
        dialog.KeyPreview = true;

        var view = new SheetMusicView { Dock = DockStyle.Top, ShowNames = _sheetNames };
        var paper = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.White };
        paper.Controls.Add(view);
        view.Display(melody, heading);

        // Sized like the window before the buttons are anchored, so they keep their place on the right.
        var bar = new Panel { Size = new Size(dialog.ClientSize.Width, 52), Dock = DockStyle.Top, BackColor = Theme.BgSurface };
        var listen = Theme.CreateButton("▶  Listen", (_, _) => { }, 112, 30);
        listen.Location = new Point(16, 11);
        var names = new CheckBox
        {
            Text = T("Note names"), Checked = _sheetNames, AutoSize = true, Location = new Point(listen.Right + 20, 16),
            ForeColor = Theme.TextPrimary,
        };
        names.CheckedChanged += (_, _) => view.ShowNames = _sheetNames = names.Checked;

        // The time signature and the pickup belong to the slot: the sheet, the editor grid and the exports follow them.
        var timeLabel = Theme.CreateFieldLabel("Time");
        var time = Theme.CreateComboBox(66);
        foreach (var choice in TimeSignature.Choices.Append(melody.TimeSignature).Distinct()) time.Items.Add(choice.ToString());
        time.SelectedItem = melody.TimeSignature.ToString();
        var pickupLabel = Theme.CreateFieldLabel("Pickup");
        var pickup = Theme.CreateNumeric(0, 15.75m, 0, 62);
        pickup.DecimalPlaces = 2;
        pickup.Increment = 0.5m;
        bool showing = false;
        void ShowPickup()
        {
            showing = true;
            pickup.Maximum = (decimal)Math.Max(0, melody.TimeSignature.BarBeats - 0.25);
            pickup.Value = Math.Min(pickup.Maximum, (decimal)Math.Round(melody.Pickup, 2));
            showing = false;
        }
        ShowPickup();
        void Retime(TimeSignature signature, double beats)
        {
            if (beats >= signature.BarBeats - 1e-9) beats = 0;
            beats = Math.Round(beats * 960) / 960;
            if (signature == melody.TimeSignature && Math.Abs(beats - melody.Pickup) < 1e-9) return;
            if (editsSlot) _pianoRoll.SetTime(signature, beats);
            melody = melody.Copy();
            melody.TimeSignature = signature;
            melody.Pickup = beats;
            ShowPickup();
            view.Display(melody, heading);
        }
        time.SelectedIndexChanged += (_, _) =>
        {
            if (TimeSignature.TryParse(time.SelectedItem as string, out var signature)) Retime(signature, melody.Pickup);
        };
        pickup.ValueChanged += (_, _) =>
        {
            if (!showing) Retime(melody.TimeSignature, (double)pickup.Value);
        };

        void Save() => SaveSheet(melody, heading, view.ShowNames, dialog);
        void Print() => PrintSheet(melody, heading, view.ShowNames, dialog);
        var save = Theme.CreateButton("Save as…", (_, _) => Save(), 140, 30, primary: true);
        var print = Theme.CreateButton("Print…", (_, _) => Print(), 96, 30);
        var close = Theme.CreateButton("Close", (_, _) => dialog.DialogResult = DialogResult.Cancel, 84, 30);
        save.Location = new Point(dialog.ClientSize.Width - 16 - save.Width, 11);
        print.Location = new Point(save.Left - 8 - print.Width, 11);
        close.Location = new Point(print.Left - 8 - close.Width, 11);
        foreach (var button in new Control[] { save, print, close }) button.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        bar.Controls.AddRange([listen, names, timeLabel, time, pickupLabel, pickup, close, print, save]);
        // The labels size themselves to their translation, so the row is placed once they have.
        bar.Layout += (_, _) =>
        {
            timeLabel.Location = new Point(names.Right + 22, 20);
            time.Location = new Point(timeLabel.Right + 6, 13);
            pickupLabel.Location = new Point(time.Right + 18, 20);
            pickup.Location = new Point(pickupLabel.Right + 6, 14);
        };

        // Listening is an audition of the shown melody: played once, without the loop or the click. The sheet
        // marks the note being heard, turning to its line when it starts a new one, and follows the draft too
        // when it was already playing.
        bool listening = false;
        var follow = new System.Windows.Forms.Timer { Interval = 40 };
        void StopListening()
        {
            if (listening && _transport.Audition) StopPlayback();
            listening = false;
            view.Highlight = -1;
            listen.Text = T("▶  Listen");
        }
        void Listen(double fromBeat)
        {
            StopListening();
            StartPlayback(fromBeat, melody);
            if (!_transport.Audition || _transport.State != TransportState.Playing) return;
            listening = true;
            listen.Text = T("■ Stop");
        }
        follow.Tick += (_, _) =>
        {
            if (listening && (!_transport.Audition || _transport.State == TransportState.Stopped)) StopListening();
            bool heard = _transport.State != TransportState.Stopped && (_transport.Audition ? listening : true);
            if (!heard)
            {
                view.Highlight = -1;
                return;
            }
            int note = view.Follow(_previewer.CurrentBeat);
            if (note >= 0) KeepInView(paper, view, note);
        };
        listen.Click += (_, _) =>
        {
            if (listening) StopListening();
            else Listen(0);
            view.Focus();
        };
        view.NoteClicked += index => Listen(view.BeatOf(index));
        Tip(listen, "Plays the slot and marks each note on the sheet. Click a note to listen from there; Space starts and stops.");
        Tip(save, "A PDF of A4 pages ready to print, or one PNG picture a page.");
        Tip(time, "Time signature of the slot: the bars of the sheet, the editor grid and the MusicXML, ABC and MIDI exports follow it.");
        Tip(pickup, "Pickup: beats before the first full bar, for a tune that starts on an upbeat.");

        // The paper is docked first in z-order, so it fills what the bar leaves.
        dialog.Controls.Add(paper);
        dialog.Controls.Add(bar);
        dialog.CancelButton = close;
        dialog.KeyDown += (_, e) =>
        {
            // A focused button or box answers Space itself.
            if (e.KeyCode == Keys.Space && !e.Control && !e.Alt && dialog.ActiveControl is not ButtonBase) listen.PerformClick();
            else if (!e.Control || e.Alt) return;
            else if (e.KeyCode == Keys.P) Print();
            else if (e.KeyCode == Keys.S) Save();
            else return;
            e.SuppressKeyPress = true;
        };
        dialog.FormClosed += (_, _) =>
        {
            follow.Stop();
            StopListening();
            follow.Dispose();
        };
        // The wheel scrolls the paper: the view takes the focus and passes the wheel on to its panel.
        dialog.Shown += (_, _) =>
        {
            view.Focus();
            follow.Start();
        };
        view.MouseDown += (_, _) => view.Focus();
        Theme.ApplyDarkTitleBar(dialog);
        return dialog;
    }

    /// <summary>Scrolls the paper to the line of a note when it is not wholly in view, keeping a little of the line above.</summary>
    internal static void KeepInView(Panel paper, SheetMusicView view, int note)
    {
        var line = view.LineBounds(note);
        if (line.IsEmpty) return;
        int top = -paper.AutoScrollPosition.Y;
        if (line.Top >= top && line.Bottom <= top + paper.ClientSize.Height) return;
        paper.AutoScrollPosition = new Point(0, Math.Max(0, line.Top - line.Height / 4));
    }

    /// <summary>
    /// The sheet as one PDF of A4 pages at print resolution, or as PNG pages: the chosen name for the first one,
    /// then name-2, name-3… The extension decides, or the chosen type when the name has another one.
    /// </summary>
    private void SaveSheet(Melody melody, string heading, bool names, IWin32Window owner)
    {
        using var target = new SaveFileDialog
        {
            Filter = T(SheetFilter),
            FileName = $"printmelody_m{ActiveSlot + 1}.pdf",
            DefaultExt = "pdf",
        };
        if (target.ShowDialog(owner) != DialogResult.OK) return;
        bool png = SavesAsPng(target.FileName, target.FilterIndex);
        TryFileOperation(() =>
        {
            // A long score at 300 dpi takes a moment.
            Cursor.Current = Cursors.WaitCursor;
            string file = Path.GetFileName(target.FileName);
            if (png)
            {
                int pages = SheetMusic.SavePages(melody, heading, names, target.FileName);
                SetStatus(pages == 1 ? F("Sheet music saved: {0}", file) : F("Sheet music saved: {0} and {1} more page(s).", file, pages - 1));
            }
            else
            {
                int pages = SheetMusic.SavePdf(melody, heading, names, target.FileName);
                SetStatus(F("Sheet music saved as PDF: {0}, {1} page(s).", file, pages));
            }
        });
    }

    /// <summary>PNG for a .png name, PDF for a .pdf one, otherwise the type chosen in the list (1 PDF, 2 PNG).</summary>
    internal static bool SavesAsPng(string fileName, int filterIndex) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".png" => true,
        ".pdf" => false,
        _ => filterIndex == 2,
    };

    /// <summary>Prints on the chosen printer or PDF writer, inside its margins, as many pages as the score needs.</summary>
    private void PrintSheet(Melody melody, string heading, bool names, IWin32Window owner)
    {
        using var document = new PrintDocument { DocumentName = heading };
        using var choose = new PrintDialog { Document = document, UseEXDialog = true };
        if (choose.ShowDialog(owner) != DialogResult.OK) return;
        SheetMusic.Prepare(document, melody, heading, names);
        try
        {
            document.Print();
            SetStatus(F("Sheet music sent to {0}.", document.PrinterSettings.PrinterName));
        }
        catch (Exception ex) when (ex is InvalidPrinterException or System.ComponentModel.Win32Exception or IOException
            or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
        {
            SetStatus(F("Printing failed: {0}", ex.Message));
        }
    }
}
