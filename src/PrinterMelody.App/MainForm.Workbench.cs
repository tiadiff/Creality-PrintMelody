using System.Drawing.Drawing2D;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

public sealed partial class MainForm
{
    private readonly Label _clockReadout = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleCenter };
    private readonly Label _scope = new() { AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Panel _map = new TimelinePanel();
    private readonly List<long> _taps = new();
    private DarkButton[] _tools = [];
    private DarkButton _focus = null!;
    private DarkButton _colourButton = null!;
    private DarkButton _click = null!;
    private DarkButton? _meterButton;
    private DarkButton _keyLock = null!;
    private DarkButton _deviceToggle = null!;
    private DarkButton _compare = null!;
    private DarkButton _rangeButton = null!;
    private Control _deviceDeck = null!;
    private bool _focusedEditor;
    private bool _drawerOpen;
    private bool _overlayBeforeFocus;
    private bool _mapDragged;
    private double _mapAnchor;
    private double _contextBeat;

    private sealed class TimelinePanel : Panel
    {
        public TimelinePanel()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
        }
    }

    private void WireWorkbench()
    {
        _pianoRoll.SelectionChanged += ShowSelection;
        _pianoRoll.Hint += SetStatus;
        _pianoRoll.MenuRequested += p =>
        {
            _contextBeat = _pianoRoll.BeatUnderPointer(p.X);
            ShowEditMenu(_pianoRoll, p);
        };
        _pianoRoll.EditNoteRequested += NoteProperties;
        _pianoRoll.LoopChanged += region =>
        {
            _transport.Loop = region.HasValue;
            _btnLoop.Toggled = _transport.Loop;
            _transport.SeekBeat = region?.Start ?? 0;
            if (_transport.DraftPlaying) StartPlayback(_transport.SeekBeat);
            else
            {
                if (_previewer.IsPaused || _transport.Audition) StopPlayback();
                _transport.SeekBeat = region?.Start ?? 0;
                _pianoRoll.PlayheadBeat = _transport.SeekBeat;
            }
            ShowSelection();
            UpdateClock();
            SetStatus(region is { } r ? F("Loop · {0:0.###} beats. Right-click the ruler to clear.", r.Length) : "Loop cleared.");
        };
        _pianoRoll.Invalidated += (_, _) => _map.Invalidate();
        _snap.AccessibleName = T("Grid (note value)");
        _scale.AccessibleName = T("Scale");
        _scaleRoot.AccessibleName = T("Root");
        Tip(_snap, "Note grid: T denotes a triplet. Q quantizes the selection.");
        Tip(_clockReadout, "Bar · beat / elapsed time");
        Tip(_scope, "Double-click a note to type exact values. Transforms apply to the selection, or the whole slot if nothing is selected.");
        _scope.DoubleClick += (_, _) => NoteProperties();
        _btnUndo.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right) HistoryMenu(_btnUndo);
        };
        _pianoRoll.NotesChanged += UpdateUndoTips;
        UpdateUndoTips();
        _printerStatus.Cursor = Cursors.Hand;
        _printerStatus.Click += (_, _) => ShowDrawer(!_drawerOpen);
        SetTool(RollTool.Draw);
        ShowDrawer(false);
        ShowSelection();
        UpdateClock();
    }

    private void SetTool(RollTool tool)
    {
        _pianoRoll.Tool = tool;
        for (int i = 0; i < _tools.Length; i++) _tools[i].Toggled = i == (int)tool;
        _pianoRoll.Invalidate();
        if (Visible) _pianoRoll.Focus();
        SetStatus(tool switch
        {
            RollTool.Select => "Select · drag a box. Shift-click adds or removes a note.",
            RollTool.Slice => "Slice · click inside a note. Ctrl-click for a cut between grid lines.",
            _ => "Draw · click to add, drag to move, double-click to edit. Shift-drag the ruler for a loop.",
        });
    }

    internal void ShowDrawer(bool open)
    {
        _drawerOpen = open;
        _deviceToggle.Toggled = open;
        _deviceToggle.Text = open ? T("Printer  ▾") : T("Printer  ▴");
        _deviceDeck.Visible = open;
        // Derived from children that AutoScale has already scaled, so it is never applied twice.
        int strip = _printerStatus.Parent?.Height ?? 34;
        _deployBar.Height = strip + (open ? _deviceDeck.Height : 0) + Math.Max(2, strip / 12);
    }

    private void ToggleFocus()
    {
        if (_tour?.IsActive == true) _tour.Stop(completed: false);
        _focusedEditor = !_focusedEditor;
        _focus.Toggled = _focusedEditor;
        _focus.Text = _focusedEditor ? T("Exit focus") : T("Focus");
        if (_focusedEditor) _overlayBeforeFocus = _browser.Visible;
        bool showLibrary = !_focusedEditor && (_overlayLibrary ? _overlayBeforeFocus : _libraryOpen);
        _btnBrowser.Toggled = _browser.Visible = showLibrary;
        _deployBar.Visible = !_focusedEditor;
        _pianoRoll.Focus();
        SetStatus(_focusedEditor ? "Focus · F11 returns to the studio. Ctrl+K for commands." : "Studio view.");
    }

    private void ShowSelection()
    {
        if (_rangeButton == null) return;
        var note = _pianoRoll.SingleNote;
        var span = _pianoRoll.Selection;
        _scope.ForeColor = span != null ? Theme.Accent : Theme.TextSecondary;
        _scope.Text = note != null
            ? F("{0}   ·   beat {1:0.###}   /   {2:0.###} beats", note.Label, note.StartBeat + 1, note.DurationBeats)
            : span is { } s ? F("{0} selected   /   {1:0.###} beats", _pianoRoll.SelectionCount, s.Length)
            : F("Entire slot   /   {0} notes", _pianoRoll.NoteCount);
        _rangeButton.Toggled = _pianoRoll.LoopRegion.HasValue;
        _rangeButton.Text = _pianoRoll.LoopRegion.HasValue ? T("Clear A–B") : T("Loop sel.");
        _rangeButton.Enabled = _pianoRoll.LoopRegion.HasValue || span.HasValue;
        _map.Invalidate();
    }

    private void UpdateClock()
    {
        double beat = Math.Max(0, _pianoRoll.IsScrubbing ? _pianoRoll.PlayheadBeat :
            _previewer.IsPlaying || _previewer.IsPaused ? _previewer.CurrentBeat : _transport.SeekBeat);
        double seconds = beat * 60.0 / (_transport.Audition ? _previewer.ActiveBpm : (int)_bpm.Value);
        // Bar and beat of the time signature; a pickup counts as bar 0.
        var (bar, beatInBar) = _pianoRoll.PositionOf(beat);
        string position = _transport.Audition ? T("AUD") : $"{bar:00}.{beatInBar}";
        string text = $"{position}  {TimeSpan.FromSeconds(seconds):mm\\:ss\\.f}";
        if (_clockReadout.Text != text) _clockReadout.Text = text;
    }

    private void ToggleClick()
    {
        _click.Toggled = _previewer.Metronome = !_previewer.Metronome;
        SetStatus(_click.Toggled ? "Metronome on · preview only. It won't be exported." : "Metronome off.");
    }

    private void TapTempo()
    {
        long now = Environment.TickCount64;
        if (_taps.Count > 0 && now - _taps[^1] > 2100) _taps.Clear();
        if (_taps.Count > 0 && now - _taps[^1] < 180) return;
        _taps.Add(now);
        if (_taps.Count > 7) _taps.RemoveAt(0);
        if (_taps.Count < 2) { SetStatus("Tap again on each beat…"); return; }
        _bpm.Value = Math.Clamp((int)Math.Round(60000.0 * (_taps.Count - 1) / (now - _taps[0])), 30, 300);
        SetStatus(F("Tap tempo · {0} BPM ({1} taps).", _bpm.Value, _taps.Count));
    }

    private void ListenSelection()
    {
        if (_pianoRoll.Selection is not { } span) { StartPlayback(0); return; }
        StartPlayback(span.Start, once: span);
        SetStatus(F("Playing selection once · {0:0.###} beats.", span.Length));
    }

    private void RangeFromSelection()
    {
        if (_pianoRoll.Selection is { } span) _pianoRoll.SetLoop(span);
        else SetStatus("Select a phrase, or Shift-drag over the ruler.");
    }

    private void ToggleKeyLock()
    {
        if (_scale.SelectedIndex == 0) _scale.SelectedIndex = 1;
        _keyLock.Toggled = _pianoRoll.LockScale = !_pianoRoll.LockScale;
        SetStatus(_keyLock.Toggled ? "Scale lock · new notes snap to the selected key." : "Chromatic input.");
    }

    private void UpdateReference()
    {
        var reference = _session.References[ActiveSlot];
        _pianoRoll.SetReference(reference);
        _pianoRoll.ShowReference = reference != null && _session.ShowReference;
        _compare.Toggled = reference != null;
        _pianoRoll.Invalidate();
    }

    private void PinReference()
    {
        var music = CurrentMelody();
        if (music.Notes.Count == 0) { SetStatus("Add notes before capturing a reference."); return; }
        _session.References[ActiveSlot] = music.Copy();
        _session.ShowReference = true;
        UpdateReference();
        ScheduleRecovery();
        SetStatus("Reference A captured for this slot. Edit B or preview A without replacing it.");
    }

    private void PreviewReference()
    {
        if (_session.References[ActiveSlot] is not { } a) { SetStatus("Capture reference A first."); return; }
        StartPlayback(0, a);
        SetStatus("Playing reference A · your draft is unchanged.");
    }

    private void RestoreReference()
    {
        if (_session.References[ActiveSlot] is not { } a) return;
        ReplaceComposition(a.Copy());
        UpdateReference();
        SetStatus("Reference restored. Ctrl+Z returns to the previous draft.");
    }

    private void CompareMenu(Control owner)
    {
        bool saved = _session.References[ActiveSlot] != null;
        var menu = MenuForStudio();
        AddItem(menu, saved ? "Replace reference A with draft B" : "Capture reference A", PinReference);
        AddItem(menu, "Listen to A     Alt+A", PreviewReference, saved);
        AddItem(menu, "Listen to B     Alt+B", () => StartPlayback(0));
        AddItem(menu, _pianoRoll.ShowReference ? "Hide A on grid" : "Show A on grid", () =>
        {
            _session.ShowReference = !_session.ShowReference;
            UpdateReference();
            ScheduleRecovery();
        }, saved);
        AddItem(menu, "Restore A to editor (undoable)", RestoreReference, saved);
        AddItem(menu, "Forget reference", () =>
        {
            _session.References[ActiveSlot] = null;
            UpdateReference();
            ScheduleRecovery();
        }, saved);
        ShowMenu(menu, owner);
    }

    private void NoteProperties()
    {
        if (_pianoRoll.SingleNote is not { } note) { SetStatus("Select exactly one note first."); return; }
        using var window = StudioDialog("Note properties", 402, 168);
        var pitch = Theme.CreateComboBox(82);
        for (int i = PitchRange.Lowest; i <= PitchRange.Highest; i++) pitch.Items.Add(NoteNaming.Of(i));
        pitch.SelectedIndex = note.Midi - 60;
        NumericUpDown TimeField(double value, decimal min)
        {
            var input = Theme.CreateNumeric(min, 16385, (decimal)value, 115);
            input.DecimalPlaces = 5;
            input.Increment = (decimal)_pianoRoll.SnapBeats;
            return input;
        }
        var start = TimeField(note.StartBeat + 1, 1);
        var duration = TimeField(note.DurationBeats, 0.0001m);
        void Field(string label, Control control, int x)
        {
            var title = Theme.CreateFieldLabel(label);
            title.Location = new Point(x, 17);
            control.Location = new Point(x, 39);
            window.Controls.AddRange([title, control]);
        }
        Field("Pitch", pitch, 18);
        Field("Start · beat", start, 116);
        Field("Length · beats", duration, 250);
        var error = new Label { Text = T("Use the grid step to adjust values, or type them."), ForeColor = Theme.TextMuted,
            Location = new Point(18, 76), Size = new Size(360, 36) };
        var apply = Theme.CreateButton("Apply", (_, _) =>
        {
            if (_pianoRoll.EditSingle(pitch.SelectedIndex + 60, (double)start.Value - 1, (double)duration.Value))
                window.DialogResult = DialogResult.OK;
            else { error.ForeColor = Color.Goldenrod; error.Text = T("Another note occupies this time, or the value is out of bounds."); }
        }, 85, primary: true);
        var cancel = Theme.CreateButton("Cancel", (_, _) => window.DialogResult = DialogResult.Cancel, 77);
        apply.Location = new Point(296, 118);
        cancel.Location = new Point(210, 118);
        window.Controls.AddRange([error, apply, cancel]);
        window.AcceptButton = apply;
        window.CancelButton = cancel;
        Theme.ApplyDarkTitleBar(window);
        window.ShowDialog(this);
    }

    private static Form StudioDialog(string title, int width, int height) => new()
    {
        AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
        Text = T(title), ClientSize = new Size(width, height), Font = Theme.UiFont,
        BackColor = Theme.BgSurface, ForeColor = Theme.TextPrimary,
        FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
        MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
    };

    private readonly MenuHost _menus = new();

    private ContextMenuStrip MenuForStudio() => _menus.Create();

    private static ToolStripItem AddItem(ContextMenuStrip menu, string caption, Action action, bool enabled = true)
    {
        var item = menu.Items.Add(T(caption), null, (_, _) => action());
        item.Enabled = enabled;
        item.Padding = new Padding(7, 5, 14, 5);
        return item;
    }

    private void ShowMenu(ContextMenuStrip menu, Control owner, Point? point = null)
    {
        menu.Closed += (_, _) => _pianoRoll.EndTransformPreview();
        menu.Show(owner, point ?? new Point(0, owner.Height));
    }

    private string MeterCaption() => _pianoRoll.TimeSignature + " ▾";

    private void MeterMenu(Control owner) => ShowMenu(BuildMeterMenu(), owner);

    /// <summary>
    /// The slot's time signature and pickup from the transport, each choice one step to undo. A pickup that no
    /// longer fits the new bar is dropped; pickups go in half beats here, finer ones in the sheet music window.
    /// </summary>
    internal ContextMenuStrip BuildMeterMenu()
    {
        var menu = MenuForStudio();
        var current = _pianoRoll.TimeSignature;
        double pickup = _pianoRoll.Pickup;
        foreach (var choice in TimeSignature.Choices.Append(current).Distinct())
        {
            var signature = choice;
            var item = (ToolStripMenuItem)AddItem(menu, signature.ToString(),
                () => _pianoRoll.SetTime(signature, pickup < signature.BarBeats - 1e-9 ? pickup : 0));
            item.Checked = signature == current;
        }
        menu.Items.Add(new ToolStripSeparator());
        for (int halves = 0; halves * 0.5 < current.BarBeats - 1e-9; halves++)
        {
            double beats = halves * 0.5;
            string caption = halves switch
            {
                0 => T("Pickup · none"),
                2 => T("Pickup · 1 beat"),
                _ => F("Pickup · {0:0.#} beats", beats),
            };
            var item = (ToolStripMenuItem)AddItem(menu, caption, () => _pianoRoll.SetTime(current, beats));
            item.Checked = Math.Abs(beats - pickup) < 1e-9;
        }
        menu.Items.Add(new ToolStripSeparator());
        AddItem(menu, "Sheet music…", ShowSheetMusic);
        return menu;
    }

    private void FileMenu(Control owner)
    {
        var menu = MenuForStudio();
        AddItem(menu, "Open melody…    Ctrl+O", OpenJson);
        AddItem(menu, "Save melody…    Ctrl+S", SaveJson);
        menu.Items.Add(new ToolStripSeparator());
        AddItem(menu, "Open sound pack…    Ctrl+Shift+O", OpenPack);
        AddItem(menu, "Save sound pack…    Ctrl+Shift+S", SavePack);
        ShowMenu(menu, owner);
    }

    private void ExportMenu(Control owner) => ShowMenu(BuildExportMenu(), owner);

    internal ContextMenuStrip BuildExportMenu()
    {
        var menu = MenuForStudio();
        AddItem(menu, "MIDI sequence…", ExportMidi);
        AddItem(menu, "WAV with editable notes…", () => ExportWav(includeScore: true));
        AddItem(menu, "WAV audio only…", () => ExportWav(includeScore: false));
        AddItem(menu, "Buzzer shell snippet…", ExportShell);
        AddItem(menu, "RTTTL ringtone text…", ShowRtttl);
        AddItem(menu, "ABC notation…", ShowAbc);
        AddItem(menu, "MusicXML score…", ExportMusicXml);
        AddItem(menu, "Sheet music…", ShowSheetMusic);
        AddItem(menu, "G-code M300 for Marlin or Klipper…", ShowGcode);
        return menu;
    }

    private void UpdateUndoTips()
    {
        Tip(_btnUndo, _pianoRoll.NextUndo is { } undo ? F("Undo {0}  ·  Ctrl+Z  ·  right-click for history", undo) : "Nothing to undo");
        Tip(_btnRedo, _pianoRoll.NextRedo is { } redo ? F("Redo {0}  ·  Ctrl+Y", redo) : "Nothing to redo");
    }

    private void HistoryMenu(Control owner)
    {
        var menu = MenuForStudio();
        var history = _pianoRoll.UndoHistory;
        AddItem(menu, history.Count == 0 ? "Nothing to undo in this slot" : F("UNDO HISTORY   /   {0}", SlotName(ActiveSlot)), () => { }, false);
        for (int i = 0; i < Math.Min(history.Count, 12); i++)
        {
            int steps = i + 1;
            AddItem(menu, $"↶   {history[i]}      " + (steps == 1 ? "Ctrl+Z" : F("{0} steps", steps)), () => _pianoRoll.UndoSteps(steps));
        }
        if (_pianoRoll.NextRedo is { } redo)
        {
            menu.Items.Add(new ToolStripSeparator());
            AddItem(menu, "↷   " + F("Redo {0}", redo) + "      Ctrl+Y", _pianoRoll.Redo);
        }
        ShowMenu(menu, owner);
    }

    private void ShowInstalled(InstalledSound[] installed)
    {
        using var dialog = BuildInstalledDialog(installed);
        dialog.ShowDialog(this);
    }

    internal Form BuildInstalledDialog(InstalledSound[] installed)
    {
        var dialog = StudioDialog("Sounds on the printer", 540, 244);
        int y = 18;
        foreach (var sound in installed)
        {
            dialog.Controls.Add(new Label { Text = $"{SlotName(sound.Mode - 1)}  ·  M{sound.Mode}", Font = Theme.UiFontBold, ForeColor = Theme.TextPrimary, Location = new Point(18, y), AutoSize = true });
            dialog.Controls.Add(new Label
            {
                Text = sound.Describe(), Location = new Point(132, y), Size = new Size(392, 20), AutoEllipsis = true, UseMnemonic = false,
                ForeColor = sound.Melody != null ? Theme.Accent : Theme.TextMuted,
            });
            y += 32;
        }
        dialog.Controls.Add(new Label
        {
            Text = T("Compare them with your drafts as A/B references, or load the active slot's sound. Both can be undone."),
            ForeColor = Theme.TextMuted, Location = new Point(18, y + 4), Size = new Size(504, 36),
        });
        bool any = installed.Any(s => s.Melody != null);
        var compare = Theme.CreateButton("Use as A references", (_, _) =>
        {
            UseAsReferences(installed);
            SetStatus("Installed sounds are now reference A. Alt+A plays the printer's version, Alt+B your draft.");
            dialog.DialogResult = DialogResult.OK;
        }, 150, 30, primary: true);
        compare.Enabled = any;
        compare.Location = new Point(18, 196);
        var current = installed[ActiveSlot].Melody;
        var load = Theme.CreateButton(F("Load into {0}", SlotName(ActiveSlot)), (_, _) =>
        {
            ReplaceComposition(current!.Copy());
            SetStatus("Loaded the printer's sound. Ctrl+Z restores your draft.");
            dialog.DialogResult = DialogResult.OK;
        }, 136, 30);
        load.Enabled = current != null;
        load.Location = new Point(176, 196);
        var close = Theme.CreateButton("Close", (_, _) => dialog.DialogResult = DialogResult.Cancel, 80, 30);
        close.Location = new Point(442, 196);
        dialog.Controls.AddRange([compare, load, close]);
        dialog.CancelButton = close;
        Theme.ApplyDarkTitleBar(dialog);
        return dialog;
    }

    private GcodeFirmware _gcodeFirmware = GcodeFirmware.Marlin;

    private void ShowGcode()
    {
        var melody = CurrentMelody();
        if (!melody.Notes.Any(n => !n.IsRest)) { SetStatus("Add notes before exporting G-code."); return; }
        using var dialog = BuildGcodeDialog(melody);
        dialog.ShowDialog(this);
    }

    /// <summary>The slot as M300 commands for another printer's start or end G-code.</summary>
    internal Form BuildGcodeDialog(Melody melody)
    {
        var dialog = StudioDialog("G-code M300 tune", 560, 330);
        string title = $"{SlotName(ActiveSlot)} M{ActiveSlot + 1}";
        var firmware = Theme.CreateComboBox(260);
        firmware.Items.AddRange([T("Marlin · pauses are M300 S0"), T("Klipper · pauses are G4")]);
        firmware.Location = new Point(16, 16);
        firmware.AccessibleName = T("Firmware");
        var box = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, AccessibleName = T("G-code M300 tune"),
            Location = new Point(16, 52), Size = new Size(528, 186), Font = Theme.MonoSmall,
            BackColor = Theme.BgControl, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle,
        };
        var info = new Label
        {
            Text = T("Marlin plays M300 tones in the background, so its pauses are silent tones. Klipper needs an M300 macro and pauses with G4."),
            ForeColor = Theme.TextMuted, Location = new Point(16, 246), Size = new Size(528, 36),
        };
        string gcode = "";
        firmware.SelectedIndexChanged += (_, _) =>
        {
            _gcodeFirmware = firmware.SelectedIndex == 1 ? GcodeFirmware.Klipper : GcodeFirmware.Marlin;
            gcode = GcodeTones.Export(melody, _gcodeFirmware, title);
            box.Text = gcode.Replace("\n", "\r\n");
        };
        firmware.SelectedIndex = (int)_gcodeFirmware;

        var copy = Theme.CreateButton("Copy", (_, _) =>
        {
            try
            {
                Clipboard.SetText(gcode.Replace("\n", "\r\n"));
                SetStatus("G-code copied to the clipboard.");
                dialog.DialogResult = DialogResult.OK;
            }
            catch (System.Runtime.InteropServices.ExternalException) { info.Text = T("The clipboard is busy. Try again."); }
        }, 84, 30, primary: true);
        var save = Theme.CreateButton("Save as…", (_, _) => TryFileOperation(() =>
        {
            using var target = new SaveFileDialog { Filter = T(GcodeFilter), FileName = $"printmelody_m{ActiveSlot + 1}.gcode", DefaultExt = "gcode" };
            if (target.ShowDialog(dialog) != DialogResult.OK) return;
            File.WriteAllText(target.FileName, gcode);
            SetStatus(F("G-code saved: {0}", Path.GetFileName(target.FileName)));
            dialog.DialogResult = DialogResult.OK;
        }), 96, 30);
        var close = Theme.CreateButton("Close", (_, _) => dialog.DialogResult = DialogResult.Cancel, 76, 30);
        copy.Location = new Point(dialog.ClientSize.Width - 16 - copy.Width, 288);
        save.Location = new Point(copy.Left - 8 - save.Width, 288);
        close.Location = new Point(save.Left - 8 - close.Width, 288);
        dialog.Controls.AddRange([firmware, box, info, close, save, copy]);
        dialog.CancelButton = close;
        Theme.ApplyDarkTitleBar(dialog);
        return dialog;
    }

    private void ShowAbc()
    {
        var melody = CurrentMelody();
        if (!melody.Notes.Any(n => !n.IsRest)) { SetStatus("Add notes before exporting ABC."); return; }
        using var dialog = BuildAbcDialog(melody);
        dialog.ShowDialog(this);
    }

    /// <summary>The slot as an ABC tune, for notation editors, players and forums.</summary>
    internal Form BuildAbcDialog(Melody melody)
    {
        var dialog = StudioDialog("ABC notation", 560, 330);
        string abc = AbcNotation.Export(melody, $"{SlotName(ActiveSlot)} M{ActiveSlot + 1}");
        var box = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Text = abc.Replace("\n", "\r\n"),
            AccessibleName = T("ABC notation"),
            Location = new Point(16, 16), Size = new Size(528, 222), Font = Theme.MonoSmall,
            BackColor = Theme.BgControl, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle,
        };
        var info = new Label
        {
            Text = T("Standard ABC 2.1 text: notation editors and players open it, and it can be pasted in forums."),
            ForeColor = Theme.TextMuted, Location = new Point(16, 246), Size = new Size(528, 36),
        };
        var copy = Theme.CreateButton("Copy", (_, _) =>
        {
            try
            {
                Clipboard.SetText(abc.Replace("\n", "\r\n"));
                SetStatus("ABC copied to the clipboard.");
                dialog.DialogResult = DialogResult.OK;
            }
            catch (System.Runtime.InteropServices.ExternalException) { info.Text = T("The clipboard is busy. Try again."); }
        }, 84, 30, primary: true);
        var save = Theme.CreateButton("Save as…", (_, _) => TryFileOperation(() =>
        {
            using var target = new SaveFileDialog { Filter = T(AbcFilter), FileName = $"printmelody_m{ActiveSlot + 1}.abc", DefaultExt = "abc" };
            if (target.ShowDialog(dialog) != DialogResult.OK) return;
            File.WriteAllText(target.FileName, abc);
            SetStatus(F("ABC saved: {0}", Path.GetFileName(target.FileName)));
            dialog.DialogResult = DialogResult.OK;
        }), 96, 30);
        var close = Theme.CreateButton("Close", (_, _) => dialog.DialogResult = DialogResult.Cancel, 76, 30);
        copy.Location = new Point(dialog.ClientSize.Width - 16 - copy.Width, 288);
        save.Location = new Point(copy.Left - 8 - save.Width, 288);
        close.Location = new Point(save.Left - 8 - close.Width, 288);
        dialog.Controls.AddRange([box, info, close, save, copy]);
        dialog.CancelButton = close;
        dialog.ActiveControl = copy;
        Theme.ApplyDarkTitleBar(dialog);
        return dialog;
    }

    private void ShowRtttl()
    {
        var melody = CurrentMelody();
        if (!melody.Notes.Any(n => !n.IsRest)) { SetStatus("Add notes before exporting RTTTL."); return; }
        string ringtone = MelodyStudioTools.ToRtttl(melody, $"SparkX {SlotName(ActiveSlot)}", out int rounded);
        using var dialog = StudioDialog("RTTTL ringtone text", 520, 170);
        var box = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Text = ringtone,
            Location = new Point(16, 16), Size = new Size(488, 84), Font = Theme.MonoSmall,
            BackColor = Theme.BgControl, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle,
        };
        var info = new Label
        {
            Text = rounded == 0 ? T("Exact · every duration has an RTTTL value.") : F("{0} note(s) rounded to the nearest RTTTL duration.", rounded),
            ForeColor = rounded == 0 ? Theme.Accent : Color.Goldenrod, Location = new Point(16, 112), Size = new Size(300, 40),
        };
        var copy = Theme.CreateButton("Copy", (_, _) =>
        {
            try
            {
                Clipboard.SetText(ringtone);
                SetStatus("RTTTL copied to the clipboard.");
                dialog.DialogResult = DialogResult.OK;
            }
            catch (System.Runtime.InteropServices.ExternalException) { info.Text = T("The clipboard is busy. Try again."); }
        }, 84, 30, primary: true);
        copy.Location = new Point(420, 120);
        var close = Theme.CreateButton("Close", (_, _) => dialog.DialogResult = DialogResult.Cancel, 76, 30);
        close.Location = new Point(336, 120);
        dialog.Controls.AddRange([box, info, close, copy]);
        dialog.CancelButton = close;
        Theme.ApplyDarkTitleBar(dialog);
        dialog.ShowDialog(this);
    }

    private void GenerateVariation()
    {
        try
        {
            var draft = CurrentMelody();
            var variation = MelodyStudioTools.Vary(draft);
            bool pinned = _session.References[ActiveSlot] == null;
            if (pinned)
            {
                // The first variation keeps the original as reference A for an instant comparison.
                _session.References[ActiveSlot] = draft.Copy();
                _session.ShowReference = true;
            }
            ReplaceComposition(variation);
            UpdateReference();
            ScheduleRecovery();
            SetStatus(pinned ? "Variation · same rhythm, new pitches. The original is reference A (Alt+A)." : "Variation · Ctrl+Z restores the previous version.");
            StartPlayback(0);
        }
        catch (InvalidDataException ex) { SetStatus(ex.Message); }
    }

    private void CheckMelodies()
    {
        SaveActiveSlotFromRoll();
        var report = Enumerable.Range(0, 3).Select(i =>
            $"{SlotName(i)}  ·  M{i + 1}\n" + string.Join("\n", MelodyCheck.Analyze(_document[i], _session.Buzzer).Select(f => "    " + f)));
        MessageBox.Show(this, string.Join("\n\n", report), T("Melody check"), MessageBoxButtons.OK,
            _document.Slots.Any(s => MelodyCheck.Analyze(s, _session.Buzzer).Any(f => f.Level == FindingLevel.Blocking)) ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
    }

    private void ToggleColorByPitch()
    {
        _session.PitchColours = _pianoRoll.ColorByPitch = _colourButton.Toggled = !_pianoRoll.ColorByPitch;
        _map.Invalidate();
        ScheduleRecovery();
        SetStatus(_pianoRoll.ColorByPitch ? "Notes coloured by pitch class: equal notes share a colour." : "Notes in a single colour.");
    }

    private void ExportMidi()
    {
        TryFileOperation(() =>
        {
            var data = MelodyStudioTools.ExportMidi(CurrentMelody());
            using var dialog = new SaveFileDialog { Filter = T("Standard MIDI (*.mid)|*.mid"), FileName = $"sparkx_slot{ActiveSlot + 1}.mid" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            File.WriteAllBytes(dialog.FileName, data);
            SetStatus("MIDI exported. Monitor click and reference excluded.");
        });
    }

    private void ComposeMenu(Control owner) => ShowMenu(BuildComposeMenu(), owner);

    internal ContextMenuStrip BuildComposeMenu()
    {
        var menu = MenuForStudio();
        AddItem(menu, "Import MIDI…", OpenMidiFile);
        AddItem(menu, "Extract melody from WAV…", OpenWavFile);
        AddItem(menu, "Import RTTTL…", OpenRtttlDialog);
        AddItem(menu, "Import ABC notation…", OpenAbcDialog);
        AddItem(menu, "Import MusicXML…", OpenMusicXmlFile);
        AddItem(menu, "Import G-code M300…", OpenGcodeDialog);
        menu.Items.Add(new ToolStripSeparator());
        AddItem(menu, "Hum or whistle a melody…", OpenHumDialog);
        AddItem(menu, "Record live with the metronome…", OpenLiveDialog);
        AddMidiItems(menu);
        AddItem(menu, "Variation of this slot · same rhythm", GenerateVariation, _pianoRoll.NoteCount >= 3);
        foreach (var (label, mood) in MoodOptions)
            AddItem(menu, T("Generate") + "  /  " + T(label), () => GenerateMelody(mood));
        return menu;
    }

    private static readonly (string Title, PhraseEdit Action)[] EditActions =
    [
        ("Snap to grid     Ctrl+Q", PhraseEdit.Quantize), ("Fit to scale", PhraseEdit.Conform),
        ("Swing · 2:1", PhraseEdit.Swing), ("Legato", PhraseEdit.Legato), ("Staccato", PhraseEdit.Shorten),
        ("Invert pitches", PhraseEdit.Invert), ("Reverse", PhraseEdit.Reverse), ("Centre in sweet spot", PhraseEdit.SweetSpot),
        ("Octave up", PhraseEdit.OctaveUp), ("Octave down", PhraseEdit.OctaveDown),
        ("Double speed", PhraseEdit.Faster), ("Half speed", PhraseEdit.Slower),
    ];

    private void ShowEditMenu(Control owner, Point? point = null)
    {
        _tourMenu = true;
        var menu = MenuForStudio();
        bool selected = _pianoRoll.HasSelection;
        AddItem(menu, selected ? F("SELECTION   /   {0} notes", _pianoRoll.SelectionCount) : "ENTIRE SLOT", () => { }, false);
        AddItem(menu, "Note properties…", NoteProperties, _pianoRoll.SingleNote != null);
        if (_pianoRoll.SingleNote is { } single)
            AddItem(menu, F("Select every {0}", single.Label), () => _pianoRoll.SelectPitch(single.Midi));
        AddItem(menu, "Copy     Ctrl+C", _pianoRoll.CopySelected, selected);
        AddItem(menu, "Paste at cursor     Ctrl+Shift+V", () => _pianoRoll.InsertClipboard(point.HasValue ? _contextBeat : _transport.SeekBeat), _pianoRoll.HasClipboard);
        AddItem(menu, "Duplicate     Ctrl+D", _pianoRoll.DuplicateSelected, selected);
        AddItem(menu, "Tie same pitch     Ctrl+J", () => _pianoRoll.JoinSelected(), _pianoRoll.SelectionCount >= 2);
        AddItem(menu, "Delete     Del", _pianoRoll.DeleteSelected, selected);
        AddItem(menu, "Clear this slot…   (undoable)", _pianoRoll.ClearAll, _pianoRoll.NoteCount > 0);
        AddItem(menu, (_pianoRoll.ColorByPitch ? "✓  " : "") + T("Colour notes by pitch"), ToggleColorByPitch);
        menu.Items.Add(new ToolStripSeparator());
        foreach (var (title, edit) in EditActions)
        {
            var item = AddItem(menu, title, () => _pianoRoll.ApplyPhraseEdit(edit));
            item.MouseEnter += (_, _) => _pianoRoll.ApplyPhraseEdit(edit, true);
            item.MouseLeave += (_, _) => _pianoRoll.EndTransformPreview();
        }
        ShowMenu(menu, owner, point);
    }

    private sealed record StudioCommand(string Title, string Tags, Action Run)
    {
        public override string ToString() => T(Title);

        /// <summary>Found by the shown title, the English title and the search tags.</summary>
        public bool Matches(string query) => (T(Title) + " " + Title + " " + Tags).Contains(query, StringComparison.CurrentCultureIgnoreCase);
    }

    private IEnumerable<StudioCommand> Commands()
    {
        yield return new("View   ·   Focus mode     F11", "full screen focus schermo", ToggleFocus);
        yield return new("View   ·   Show or hide library", "browser libreria", ToggleBrowser);
        yield return new("View   ·   Zoom to selection     F", "fit zoom adatta", _pianoRoll.ZoomToSelection);
        yield return new("View   ·   Follow playhead on / off", "segui scroll", () => _pianoRoll.Follow = !_pianoRoll.Follow);
        yield return new("Transport   ·   Listen to phrase     Ctrl+Space", "play ascolta", ListenSelection);
        yield return new("Transport   ·   Loop selection     L", "ripeti ciclo", RangeFromSelection);
        yield return new("Transport   ·   Clear loop", "fine ciclo", () => _pianoRoll.SetLoop(null));
        yield return new("Transport   ·   Metronome     Ctrl+M", "click metronomo", ToggleClick);
        yield return new("Compare   ·   Capture reference A", "salva copia confronto", PinReference);
        yield return new("Compare   ·   Listen to A     Alt+A", "ascolta", PreviewReference);
        yield return new("Compare   ·   Restore reference A", "ripristina", RestoreReference);
        yield return new("Note   ·   Exact properties", "pitch durata posizione", NoteProperties);
        yield return new("Edit   ·   Undo history", "annulla cronologia history", () => HistoryMenu(_btnUndo));
        yield return new("View   ·   Colour notes by pitch", "colore colori pitch", ToggleColorByPitch);
        yield return new("Edit   ·   Clear this slot (undoable)", "svuota cancella clear", _pianoRoll.ClearAll);
        yield return new("Melody   ·   Check all slots", "controlla verifica lint check", CheckMelodies);
        yield return new("Create   ·   Variation of this slot", "variazione variation random", GenerateVariation);
        yield return new("Create   ·   Hum or whistle a melody", "microfono canta fischia voce canticchia hum whistle mic", OpenHumDialog);
        yield return new("Create   ·   Play from a MIDI keyboard (on / off)", "tastiera midi usb piano suona registra keyboard controller", ToggleMidiKeyboard);
        yield return new("Create   ·   Record live with the metronome", "dal vivo registra metronomo tempo reale suona live record realtime click", OpenLiveDialog);
        yield return new("Export   ·   RTTTL ringtone text", "rtttl nokia suoneria copia", ShowRtttl);
        yield return new("Export   ·   ABC notation", "abc spartito notazione folk esporta", ShowAbc);
        yield return new("Export   ·   MusicXML score", "musicxml musescore finale sibelius dorico mxl xml spartito partitura stampa esporta", ExportMusicXml);
        yield return new("View   ·   Sheet music", "spartito pentagramma notazione partitura note stampa pdf png immagine score staff print", ShowSheetMusic);
        yield return new("Export   ·   G-code M300", "gcode marlin klipper m300 esporta", ShowGcode);
        yield return new("Printer   ·   Read installed sounds", "stampante leggi installato read device", async () => await ReadDeviceAsync());
        yield return new("Printer   ·   Install history", "cronologia storico installazioni precedenti history rollback", OpenHistory);
        yield return new("Printer   ·   Play this draft on the printer", "stampante prova bozza ascolta buzzer anteprima preview draft", async () => await PreviewOnPrinterAsync());
        yield return new("Note   ·   Tie notes of the same pitch", "unisci lega", () => _pianoRoll.JoinSelected());
        yield return new("Notes   ·   Lock to scale", "scala magnete", ToggleKeyLock);
        foreach (var (title, action) in EditActions)
            yield return new(T("Transform") + "   ·   " + T(title), action.ToString(), () => _pianoRoll.ApplyPhraseEdit(action));
        foreach (var (name, mood) in MoodOptions)
            yield return new(T("Generate") + "   ·   " + T(name), "genera", () => GenerateMelody(mood));
        yield return new("Project   ·   Open pack", "apri progetto", OpenPack);
        yield return new("Project   ·   Save pack", "salva progetto", SavePack);
        yield return new("Import   ·   MIDI", "apri importa", OpenMidiFile);
        yield return new("Import   ·   Extract melody from WAV", "wav audio importa estrai trascrivi registrazione wave transcribe", OpenWavFile);
        yield return new("Import   ·   RTTTL", "suoneria importa", OpenRtttlDialog);
        yield return new("Import   ·   ABC notation", "abc spartito notazione folk thesession importa", OpenAbcDialog);
        yield return new("Import   ·   MusicXML", "musicxml musescore finale sibelius dorico mxl xml spartito partitura importa", OpenMusicXmlFile);
        yield return new("Import   ·   G-code M300", "gcode marlin klipper m300 importa", OpenGcodeDialog);
        yield return new("Export   ·   MIDI", "esporta", ExportMidi);
        yield return new("Export   ·   WAV with editable notes", "esporta audio spartito partitura modificabile score notes", () => ExportWav(includeScore: true));
        yield return new("Export   ·   WAV audio only", "esporta solo audio wav senza note", () => ExportWav(includeScore: false));
        yield return new("Export   ·   Shell", "esporta sh", ExportShell);
        yield return new("Printer   ·   Open controls", "stampante", () => { if (_focusedEditor) ToggleFocus(); ShowDrawer(true); });
        yield return new("Help   ·   Studio tour", "tutorial guida", StartTour);
        yield return new("Help   ·   What's new", "novità versione aggiornamento news changelog", ShowWhatsNew);
        yield return new("Help   ·   Keyboard and mouse     F1", "scorciatoie tasti shortcuts", ShowShortcuts);
        yield return new("Help   ·   Check for updates", "aggiornamenti versione update", async () => await CheckForUpdatesAsync(manual: true));
        yield return new("Help   ·   Open the operation log", "log registro diagnostica support", OpenLogFolder);
        yield return new("Help   ·   Language: English", "lingua inglese language", () => ChooseLanguage(Localizer.English));
        yield return new("Help   ·   Language: Italiano", "lingua italiano language", () => ChooseLanguage(Localizer.Italian));
        yield return new("Help   ·   Language: Windows", "lingua sistema language system", () => ChooseLanguage(null));
        yield return new("Help   ·   Note names: C D E", "nomi note lettere notazione inglese letters names", () => ChooseNoteNames(NoteNameStyle.Letters));
        yield return new("Help   ·   Note names: Do Re Mi", "nomi note solfeggio notazione italiana solfege names", () => ChooseNoteNames(NoteNameStyle.Solfege));
        yield return new("View   ·   Preview tone: Soft, Piezo or Buzzer", "timbro suono tone buzzer piezo", ToggleToneMode);
        yield return new("Printer   ·   Calibrate the Buzzer preview", "microfono calibra calibration mic", async () => await CalibrateAsync());
        yield return new("Printer   ·   Quiet hours", "silenzio notte ore orario quiet night hours", OpenQuietHours);
        yield return new("Printer   ·   Print alerts on this PC (on / off)", "avviso notifica fine stampa finita pausa pc alert notification watch", ToggleWatch);
        yield return new("Printer   ·   Sign in with a key", "chiave ssh key password", async () => await AuthorizeKeyAsync());
    }

    private void CommandPalette()
    {
        using var dialog = StudioDialog("Quick actions  ·  Ctrl+K", 474, 382);
        var search = Theme.CreateTextBox("", 440);
        search.Location = new Point(16, 17);
        search.PlaceholderText = T("Search tools, transformations, export…");
        var list = new ListBox
        {
            Location = new Point(16, 53), Size = new Size(440, 283), IntegralHeight = false,
            BackColor = Theme.BgCanvas, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.None,
            DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 28,
        };
        list.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            bool hot = e.State.HasFlag(DrawItemState.Selected);
            using var fill = new SolidBrush(hot ? Theme.BgPressed : Theme.BgCanvas);
            e.Graphics.FillRectangle(fill, e.Bounds);
            TextRenderer.DrawText(e.Graphics, list.Items[e.Index].ToString(), Theme.UiFont,
                Rectangle.Inflate(e.Bounds, -9, 0), hot ? Theme.Accent : Theme.TextPrimary,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        };
        var help = Theme.CreateFieldLabel("↑ ↓   Browse       Enter   Run       Esc   Cancel");
        help.Location = new Point(16, 350);
        var commands = Commands().ToArray();
        void Filter()
        {
            string query = search.Text.Trim();
            list.Items.Clear();
            foreach (var command in commands)
                if (command.Matches(query)) list.Items.Add(command);
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }
        search.TextChanged += (_, _) => Filter();
        dialog.KeyPreview = true;
        dialog.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) dialog.DialogResult = DialogResult.Cancel;
            else if (e.KeyCode == Keys.Enter && list.SelectedItem != null) dialog.DialogResult = DialogResult.OK;
            else if (e.KeyCode is Keys.Up or Keys.Down && list.Items.Count > 0)
                list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.KeyCode == Keys.Up ? -1 : 1), 0, list.Items.Count - 1);
            else return;
            e.SuppressKeyPress = true;
        };
        list.DoubleClick += (_, _) => dialog.DialogResult = DialogResult.OK;
        dialog.Controls.AddRange([search, list, help]);
        Theme.ApplyDarkTitleBar(dialog);
        Filter();
        if (dialog.ShowDialog(this) == DialogResult.OK && list.SelectedItem is StudioCommand selected) selected.Run();
    }

    private static readonly (string Keys, string Action)[] Shortcuts =
    [
        ("Space", "Play or pause the draft"), ("Ctrl + Space", "Play the selection once"),
        ("L  /  Shift + L", "Loop the selection / clear the loop"), ("Shift + drag ruler", "Draw a loop"),
        ("Ctrl + M", "Metronome (preview only)"), ("F2  /  F3  /  F4", "Draw, Select, Slice"),
        ("Enter  ·  double-click", "Exact note properties"), ("Delete  ·  Ctrl + right-click", "Delete notes"),
        ("↑ ↓   (Shift: octave)", "Transpose the selection"), ("← →", "Move by one grid step"),
        ("Ctrl + Q  /  Ctrl + J", "Snap to grid / tie same pitch"), ("Ctrl + C, V, D", "Copy, paste after, duplicate"),
        ("Ctrl + Shift + V", "Insert at the cursor and move later notes"), ("Ctrl + Z  /  Ctrl + Y", "Undo / redo · right-click Undo for history"),
        ("F  /  Shift + F", "Zoom to selection / fit the slot"), ("Ctrl + wheel  /  Shift + wheel", "Zoom / scroll sideways"),
        ("Ctrl + 1, 2, 3", "Switch slot"), ("Alt + A  /  Alt + B", "Listen to reference A / your draft"),
        ("Ctrl + Shift + A", "Capture the draft as reference A"), ("Ctrl + K", "Quick actions"),
        ("F11", "Focus mode"), ("Ctrl + S  /  Ctrl + O", "Save / open one melody"),
        ("Ctrl + Shift + S  /  O", "Save / open the three-slot pack"), ("Z … M,  Q … I", "Play notes · STEP or Record live"),
    ];

    private void ShowShortcuts()
    {
        using var dialog = StudioDialog("Keyboard and mouse", 560, 520);
        var table = new TableLayoutPanel
        {
            Location = new Point(18, 16), Size = new Size(524, 446), ColumnCount = 2, AutoScroll = true,
            BackColor = Theme.BgSurface,
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var (keys, action) in Shortcuts)
        {
            table.Controls.Add(new Label { Text = T(keys), ForeColor = Theme.Accent, Font = Theme.UiSmallBold, AutoSize = true, Margin = new Padding(0, 4, 8, 4), UseMnemonic = false });
            table.Controls.Add(new Label { Text = T(action), ForeColor = Theme.TextSecondary, AutoSize = true, Margin = new Padding(0, 4, 0, 4), UseMnemonic = false });
        }
        var close = Theme.CreateButton("Close", (_, _) => dialog.DialogResult = DialogResult.Cancel, 80, 30);
        close.Location = new Point(462, 474);
        dialog.Controls.AddRange([table, close]);
        dialog.CancelButton = close;
        Theme.ApplyDarkTitleBar(dialog);
        dialog.ShowDialog(this);
    }

    private void HelpMenu(Control owner) => ShowMenu(BuildHelpMenu(), owner);

    internal ContextMenuStrip BuildHelpMenu()
    {
        var menu = MenuForStudio();
        if (_newRelease is { } release)
        {
            AddItem(menu, F("Download PrintMelody {0}…", UpdateChecker.Format(release.Version)), () => OpenRelease(release.Url));
            menu.Items.Add(new ToolStripSeparator());
        }
        AddItem(menu, "Keyboard and mouse      F1", ShowShortcuts);
        AddItem(menu, "Studio tour", StartTour);
        AddItem(menu, "What's new in this version", ShowWhatsNew);
        AddItem(menu, "Quick actions      Ctrl+K", CommandPalette);
        menu.Items.Add(new ToolStripSeparator());
        AddItem(menu, "Check for updates", async () => await CheckForUpdatesAsync(manual: true), !_offline && !_checkingUpdates);
        AddItem(menu, (_session.CheckUpdates ? "✓  " : "") + T("Check for updates every day"), ToggleUpdateChecks);
        menu.Items.Add(new ToolStripSeparator());
        LanguageItems(menu);
        NoteNameItems(menu);
        menu.Items.Add(new ToolStripSeparator());
        AddItem(menu, "Open the operation log", OpenLogFolder);
        return menu;
    }

}
