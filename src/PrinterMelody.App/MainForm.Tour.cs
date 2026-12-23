using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

public sealed partial class MainForm
{
    internal const int TourVersion = 2;
    private StudioTour? _tour;
    private bool _tourPlayed, _tourPreviewed, _tourMenu, _tourBrowserShown, _drawerBeforeTour;
    private int _tourSlot, _tourNotes;
    private DarkButton _createButton = null!, _tapButton = null!, _helpButton = null!, _exportButton = null!;

    internal StudioTour? Tour => _tour;
    internal bool PrinterPanelOpen => _drawerOpen;
    internal bool ShowQuietly { get; init; }
    protected override bool ShowWithoutActivation => ShowQuietly;

    /// <summary>Shown on start until it has been finished once, unless the user opted out.</summary>
    internal static bool ShouldStartTour(StudioSession session) => session.TourAtStartup && session.TourDone < TourVersion;

    internal enum StartupAction { Nothing, Tour, WhatsNew, CheckUpdates }

    /// <summary>
    /// At most one thing on start: the tour for someone new to it, else the news of a version not seen yet
    /// (only for someone who used an earlier one), else the daily update check.
    /// </summary>
    internal static StartupAction ChooseStartup(StudioSession session, bool returning, string version, DateTimeOffset now)
    {
        if (ShouldStartTour(session)) return StartupAction.Tour;
        if (returning && session.SeenVersion != version) return StartupAction.WhatsNew;
        if (session.CheckUpdates && UpdateChecker.IsDue(session.LastUpdateCheck, now)) return StartupAction.CheckUpdates;
        return StartupAction.Nothing;
    }

    /// <summary>The highlights of this version, as title and one line, for people who used an earlier one.</summary>
    internal static readonly (string Title, string Text)[] WhatsNew =
    [
        ("Italian interface", "Menus, messages, dialogs and the tour in Italian (? → Language), with notes named Do Re Mi (? → Note names)."),
        ("Hear the real buzzer", "The Buzzer preview tone, measured with a microphone, and Shift+click on Test to play a draft on the printer without installing it."),
        ("More ways to write a melody", "Hum or record live, extract notes from WAV, share a WAV with editable notes, or import and export ABC, MusicXML and M300 tunes."),
        ("Sheet music", "Export → Sheet music… shows the slot on a staff in its time signature, with a pickup if it starts on an upbeat and the note names under it, follows the notes while it plays, and saves it as PDF or prints it."),
        ("Quiet nights", "⋯ → Quiet hours keeps the installed sounds silent at night; Test still plays them."),
        ("Print alerts on this PC", "⋯ → Alert me on this PC when a print ends: END or ALERT plays here, with a notification."),
        ("Install history", "⋯ → Install history brings back the sounds of an earlier install."),
        ("Sign in with a key", "⋯ → Sign in with a key, and the printer's password is typed only once."),
    ];

    private void ShowWhatsNew()
    {
        using var dialog = BuildWhatsNewDialog();
        dialog.ShowDialog(this);
    }

    internal Form BuildWhatsNewDialog()
    {
        const int width = 560, margin = 18, textWidth = width - 2 * margin;
        var dialog = StudioDialog(F("What's new in PrintMelody {0}", UpdateChecker.Format(UpdateChecker.CurrentVersion)), width, 400);
        int y = 16;
        foreach (var (title, text) in WhatsNew)
        {
            var heading = new Label { Text = T(title), Font = Theme.UiFontBold, ForeColor = Theme.Accent, Location = new Point(margin, y), AutoSize = true, UseMnemonic = false };
            // The label's own height, padding included, so the text below never touches the heading.
            y += heading.PreferredHeight + 2;
            string line = T(text);
            int height = TextRenderer.MeasureText(line, Theme.UiFont, new Size(textWidth, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            var body = new Label { Text = line, Font = Theme.UiFont, ForeColor = Theme.TextSecondary, Location = new Point(margin, y), Size = new Size(textWidth, height + 2), UseMnemonic = false };
            y += height + 12;
            dialog.Controls.AddRange([heading, body]);
        }
        var tourButton = Theme.CreateButton("Take the tour", (_, _) =>
        {
            dialog.DialogResult = DialogResult.OK;
            BeginInvoke(StartTour);
        }, 120, 30);
        var close = Theme.CreateButton("Close", (_, _) => dialog.DialogResult = DialogResult.Cancel, 90, 30, primary: true);
        tourButton.Location = new Point(margin, y + 4);
        close.Location = new Point(width - margin - close.Width, y + 4);
        dialog.Controls.AddRange([tourButton, close]);
        dialog.ClientSize = new Size(width, y + 4 + close.Height + 16);
        dialog.AcceptButton = close;
        dialog.CancelButton = close;
        Theme.ApplyDarkTitleBar(dialog);
        return dialog;
    }

    private Rectangle? Spot(params Control?[] controls)
    {
        Rectangle? area = null;
        foreach (var control in controls)
        {
            if (control == null || !control.Visible || !control.IsHandleCreated || control.Width <= 0 || control.Height <= 0) continue;
            var bounds = control.RectangleToScreen(control.ClientRectangle);
            area = area is { } a ? Rectangle.Union(a, bounds) : bounds;
        }
        return area;
    }

    internal void StartTour()
    {
        if (_focusedEditor) ToggleFocus();
        if (_tour?.IsActive == true)
        {
            _tour.GoTo(0);
            return;
        }
        _tour?.Dispose();
        _drawerBeforeTour = _drawerOpen;
        _tour = new StudioTour(this, BuildTour(), _session.TourAtStartup, value =>
        {
            _session.TourAtStartup = value;
            ScheduleRecovery();
        }, quiet: ShowQuietly);
        _tour.Ended += completed =>
        {
            if (completed)
            {
                _session.TourDone = TourVersion;
                ScheduleRecovery();
                SetStatus("Tour complete. Restart it from ? whenever you like.");
            }
            if (!IsDisposed && !_closing.IsCancellationRequested) ShowDrawer(_drawerBeforeTour);
        };
        _tour.Start();
    }

    internal IReadOnlyList<TourStep> BuildTour() =>
    [
        new("Start", "Welcome to PrintMelody",
            "Compose the three sounds of your SPARKX i7 (print start, print end and alert), listen to them here, then install them on the printer over your network.",
            ["About two minutes. → or Enter: next · ←: back · Esc: close.",
             "Every change can be undone, and your work is saved automatically.",
             "Restart this tour at any time from ? in the top-right corner."]),
        new("Start", "Three slots, three printer sounds",
            "START plays when a print begins, END when it finishes and ALERT when the printer needs you. Each tab shows the length and a miniature of its melody.",
            ["Ctrl+1, Ctrl+2 and Ctrl+3 switch slots.",
             "An asterisk (*) marks changes that are not yet saved to a file.",
             "Each slot keeps its own undo history."],
            () => Spot(_slotTabs[0].Parent), "Click another slot tab.", () => ActiveSlot != _tourSlot,
            Enter: () => _tourSlot = ActiveSlot),
        new("Start", "Melody library",
            F("{0} built-in presets plus your own files. Selecting a melody never changes your work, and its play button only previews it.", MelodyPresets.All.Length),
            ["Double-click or Load slot copies it into the current slot; Ctrl+Z gives yours back.",
             "☆ marks favourites; the filters list favourites, recent melodies and your files.",
             "Drop .mid, .wav, .abc, .musicxml, .json, .gcode or .sparkpack files anywhere on the window."],
            () => Spot(_browser), "Press the round play button beside any melody.", () => _tourPreviewed,
            Enter: () =>
            {
                _tourPreviewed = false;
                if (!_browser.Visible)
                {
                    ToggleBrowser();
                    _tourBrowserShown = true;
                }
            },
            Leave: () =>
            {
                if (_tourBrowserShown && _browser.Visible) ToggleBrowser();
                _tourBrowserShown = false;
            }),
        new("Listen", "Play your draft",
            "Space plays and pauses the current slot. Stop rewinds, Rew jumps back to the start and the clock shows bar.beat and elapsed time.",
            ["Loop repeats the whole slot, or only the loop range.", "Ctrl+Space plays just the selected notes."],
            () => Spot(_btnPlay, _btnLoop), "Press Space, or ▶ Play, and listen.", () => _tourPlayed,
            Enter: () => _tourPlayed = false),
        new("Listen", "Loop a phrase",
            "Hold Shift and drag across the ruler to mark a range. Playback then repeats only that phrase, ideal for polishing a passage.",
            ["Edits are heard immediately while the loop plays.",
             "Right-click the ruler to clear the loop; L loops the selected notes.",
             "A simple click on the ruler moves the playhead."],
            () => _pianoRoll.Visible ? _pianoRoll.RulerScreenBounds : null, "Shift-drag across the ruler.", () => _pianoRoll.LoopRegion.HasValue),
        new("Listen", "Tempo and metronome",
            "BPM sets the speed of the whole slot. Tap the pulse on Tap to set it by ear; Click adds a metronome heard only here, never on the printer.",
            ["Ctrl+M switches the metronome on and off.", "A tempo change can be undone like any edit."],
            () => Spot(_click, _clockReadout, _bpm.Parent, _tapButton)),
        new("Listen", "How it sounds",
            "Soft is easy on the ears; Piezo is the raw buzzer signal and Buzzer models how the buzzer sounds. The volume only affects this computer, and the scope shows the waveform.",
            ["The printer always plays at its own fixed volume.",
             F("The green stripe on the keyboard marks the buzzer's loudest octave: {0} by estimate, or your own after a microphone calibration.", NoteNaming.Range(72, 84)),
             "Buzzer can be measured on your printer: ⋯ → Calibrate the Buzzer preview with a microphone."],
            () => Spot(_btnToneMode, _volumeSlider, _visualizer)),
        new("Write", "Draw notes",
            "With Draw (F2), click the grid to add a note, drag it to move it and drag its right edge to change its length. The keyboard on the left plays any pitch.",
            ["Double-click a note for its exact pitch, start and length.",
             "Ctrl + right-click deletes a note; Delete removes the selection.",
             "STEP records from the computer keyboard (Z…M and Q…I)."],
            () => Spot(_tools.FirstOrDefault(), _pianoRoll), "Click an empty spot in the grid to add a note.", () => _pianoRoll.NoteCount > _tourNotes,
            Enter: () =>
            {
                SetTool(RollTool.Draw);
                _tourNotes = _pianoRoll.NoteCount;
            }),
        new("Write", "Grid, scale and lock",
            "The grid sets the length you draw and where notes snap (T means triplets). Pick a root and a scale to highlight fitting notes; Lock keeps new notes in key.",
            ["Ctrl + wheel zooms at the pointer, Shift + wheel scrolls sideways.", "Fit, or Shift+F, shows the whole slot."],
            () => Spot(_snap, _scaleRoot, _scale, _keyLock)),
        new("Write", "Select and transform",
            "Shift-drag over notes, or use Select (F3). The buttons below act on the selection, or on the whole slot when nothing is selected. Hover to preview.",
            ["−1/+1 transpose, ÷2/×2 change the speed, Rev reverses, Quantize snaps to the grid.",
             "A change that would overlap other notes is refused; notes are never deleted to make room."],
            () => Spot(_pianoRoll, _scope.Parent), "Select a few notes: Shift-drag, or Ctrl+A.", () => _pianoRoll.SelectionCount > 0,
            Enter: _pianoRoll.SelectNone),
        new("Write", "Precise and creative edits",
            "Right-click a note for the Edit menu: swing, legato, staccato, invert, tie, fit to scale and Centre in sweet spot, plus copy, paste and duplicate.",
            ["Slice (F4) splits a note; Ctrl+J ties notes of the same pitch.",
             "Ctrl+Shift+V inserts copied notes at the cursor and moves the rest right."],
            () => Spot(_pianoRoll), "Right-click a note to open its menu.", () => _tourMenu,
            Enter: () => _tourMenu = false),
        new("Write", "Find your way",
            "The map shows the whole slot: the frame is the visible part and the green band is the loop. Click to jump, drag to scroll, double-click to fit.",
            ["F zooms to the selection.", "The END marker shows where the sound stops, final rests included.",
             "Every pitch has its own colour; Colour in the toolbar switches to a single colour."],
            () => Spot(_map)),
        new("Write", "Compare versions (A/B)",
            "Capture the draft as reference A, keep editing, then compare: Alt+A plays A and Alt+B your draft. A appears as dashed outlines in the grid.",
            ["Restoring A can be undone.", "A variation keeps the original as A automatically.", "References belong to each slot and are saved with your session."],
            () => Spot(_compare)),
        new("Write", "Undo and history",
            "Ctrl+Z and Ctrl+Y undo and redo in the current slot. Right-click Undo to see the named history and go back several steps at once.",
            ["Loading, importing and generating melodies can be undone too."],
            () => Spot(_btnUndo, _btnRedo)),
        new("Create", "Create and import",
            "Create imports MIDI, RTTTL, ABC and M300 G-code, generates phrases and varies your slot. Choose Extract melody from WAV to mark a passage on its waveform and compare the audio with the detected notes.",
            ["RTTTL text copied from a website is picked up automatically.", "Imported melodies are also saved in your library.",
             "Hum or whistle a melody into the microphone, or record live with the metronome using the PC or MIDI keyboard."],
            () => Spot(_createButton)),
        new("Create", "Check, save and export",
            "Amber notes are too short for the buzzer: Ctrl+K → Check all slots explains what to fix. File saves a melody or the three-slot pack; Export makes MIDI, WAV, RTTTL, ABC, M300 G-code or shell code.",
            ["If the app closes, your session is recovered on the next start.",
             "The status bar shows notes, bars, length and tempo of the slot.",
             "WAV with editable notes keeps the whole score. WAV audio only leaves the notes out."],
            () => Spot(_btnBrowser.Parent)),
        new("Printer", "Connect the printer",
            "Leave IP empty: the printer is found automatically on your network, even after its address changes. The strip shows its state and Diagnostics helps with network problems.",
            ["A PC on 5 GHz and a printer on 2.4 GHz work together on the same network.",
             "Your password is never saved; the printer's identity is confirmed on first use.",
             "Printer ▴ / ▾ shows or hides this panel."],
            () => Spot(_printerStatus.Parent, _btnFindIp.Parent), Enter: () => ShowDrawer(true)),
        new("Printer", "Install your sounds",
            "Read shows what is installed now and Test plays it; Shift+click on Test plays your draft without installing it. Install Slot or Install Pack sends your drafts after a review and a check, and never during a print.",
            ["Empty slots keep the printer's sound; ⋯ restores the original Creality sounds.",
             "⋯ → Sign in with a key instead of the password: then the password is typed only once.",
             "⋯ → Quiet hours keeps the installed sounds silent at night; Test still plays them."],
            () => Spot(_printerActions), Enter: () => ShowDrawer(true)),
        new("Done", "You're ready",
            "Focus (F11) hides everything but the music, Ctrl+K finds any command and F1 lists every shortcut. Start from a library melody, loop a phrase and experiment.",
            ["Restart this tour from ? whenever you like.", "Ctrl+Z is always there.",
             "? also switches the language, checks for updates and opens the operation log."],
            () => Spot(_focus, _helpButton)),
    ];
}
