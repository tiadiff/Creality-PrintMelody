using PrinterMelody.App;
using PrinterMelody.Core;

namespace PrinterMelody.Tests;

public class DeploymentTests
{
    private const string Original = "#!/bin/sh\nmode1_sequence()\n{\n    echo one\n}\n" +
        "mode2_sequence()\n{\n    echo two\n}\nmode3_sequence()\n{\n    echo three\n}\n";

    private sealed class RecordingShell : IPrinterShell
    {
        public List<string> Commands { get; } = new();
        public string Source { get; init; } = Original;
        public string? FailAt { get; init; }
        public int? ExitCode { get; init; } = 1;

        public CommandResult Execute(string command)
        {
            Commands.Add(command);
            if (FailAt != null && command.StartsWith(FailAt, StringComparison.Ordinal))
                return new CommandResult(ExitCode, "", "printer refused operation");
            return new CommandResult(0, command == $"cat {PrinterClient.ScriptPath}" ? Source : "", "");
        }

        public void Dispose() { }
    }

    private static Melody Tone(string name) => new() { Notes = { new Note(name, 4, 1) } };

    [Fact]
    public void Pack_TakesASnapshot_AndMakesOneValidatedReplacement()
    {
        var shell = new RecordingShell();
        int connections = 0;
        var client = new PrinterClient(() => { connections++; return shell; });
        var slots = new[] { Tone("C"), Tone("E"), Tone("G") };
        var job = PrinterJob.Install(slots);
        slots[0].Notes.Clear();
        slots[1] = Tone("A");
        job.Execute(client);

        Assert.Equal(1, connections);
        Assert.Single(shell.Commands, c => c == $"cat {PrinterClient.ScriptPath}");
        Assert.Single(shell.Commands, c => c.StartsWith("mkdir -p "));
        Assert.Single(shell.Commands, c => c.StartsWith("cp -p "));
        string stage = string.Concat(shell.Commands.Where(c => c.StartsWith("cat >> ")));
        foreach (string name in new[] { "C", "E", "G" })
            Assert.Contains(ScriptGenerator.BuildBody(Tone(name)).Replace("\r\n", "\n"), stage);
        Assert.DoesNotContain("echo one", stage);
        Assert.DoesNotContain("echo two", stage);
        Assert.DoesNotContain("echo three", stage);
        string commit = Assert.Single(shell.Commands, c => c.StartsWith("mv -f "));
        string stagedPath = commit.Split(' ')[2];
        Assert.StartsWith(PrinterClient.ScriptPath + ".", stagedPath);
        Assert.EndsWith(" " + PrinterClient.ScriptPath, commit);
        Assert.Contains($"cat >> {stagedPath} ", stage);
        Assert.Contains(shell.Commands.TakeWhile(c => c != commit), c => c.EndsWith($"sh -n {stagedPath}"));
    }

    [Fact]
    public void MissingLastMode_AbortsBeforeAnyRemoteWrite()
    {
        var shell = new RecordingShell { Source = Original.Replace("mode3_sequence", "missing") };
        var job = PrinterJob.Install(new[] { Tone("C"), Tone("D"), Tone("E") });
        Assert.Throws<InvalidOperationException>(() => job.Execute(new PrinterClient(() => shell)));
        Assert.Equal($"cat {PrinterClient.ScriptPath}", Assert.Single(shell.Commands));
    }

    [Theory]
    [InlineData("cat ", 1)]
    [InlineData("mkdir -p ", 1)]
    [InlineData("cp -p ", 1)]
    [InlineData("cat >> ", 1)]
    [InlineData("[ -s ", 2)]
    [InlineData("mv -f ", 1)]
    [InlineData("mv -f ", null)]
    [InlineData("sync", 1)]
    public void RemoteFailure_IsNotReportedAsSuccess(string failAt, int? code)
    {
        var shell = new RecordingShell { FailAt = failAt, ExitCode = code };
        var client = new PrinterClient(() => shell);
        var error = Assert.Throws<IOException>(() => client.Install(Tone("C"), new[] { 1, 3 }));
        Assert.Contains("printer refused operation", error.Message);
        if (failAt is not ("mv -f " or "sync"))
            Assert.DoesNotContain(shell.Commands, c => c.StartsWith("mv -f "));
        if (failAt is "cp -p " or "cat >> " or "[ -s " or "mv -f ")
            Assert.StartsWith($"rm -f {PrinterClient.ScriptPath}.", shell.Commands.Last());
    }

    [Fact]
    public void PrintStartedDuringUpload_PreventsTheFinalReplacement()
    {
        var shell = new RecordingShell();
        var client = new PrinterClient(() => shell, () => true);
        Assert.Throws<InvalidOperationException>(() => client.Install(Tone("A"), new[] { 1 }));
        Assert.Contains(shell.Commands, c => c.StartsWith("[ -s "));
        Assert.DoesNotContain(shell.Commands, c => c.StartsWith("mv -f "));
        Assert.StartsWith("rm -f ", shell.Commands.Last());
    }

    [Fact]
    public void UnavailablePrintState_BlocksPlaybackAfterLogin()
    {
        var shell = new RecordingShell();
        var client = new PrinterClient(() => shell, () => throw new HttpRequestException());
        Assert.Throws<HttpRequestException>(() => client.Play(1));
        Assert.Empty(shell.Commands);
    }

    [Fact]
    public void Restore_DoesNotReplaceLiveScriptIfValidationFails()
    {
        var shell = new RecordingShell { FailAt = "[ -s " };
        Assert.Throws<IOException>(() => new PrinterClient(() => shell).Restore());
        Assert.DoesNotContain(shell.Commands, c => c.StartsWith("mv -f "));
    }

    [Fact]
    public async Task TestButton_KeepsTheClickedModeAcrossAwait()
    {
        var shell = new RecordingShell();
        int selectedSlot = 1;
        var job = PrinterJob.Test(selectedSlot + 1);
        await Task.Yield();
        selectedSlot = 2;
        string result = job.Execute(new PrinterClient(() => shell));
        // The installed script is read first, for the length of the sound.
        Assert.Equal([$"cat {PrinterClient.ScriptPath}", $"{ScriptGenerator.TestVariable}=1 {PrinterClient.ScriptPath} 2"], shell.Commands);
        Assert.Contains("mode 2", result);
        Assert.DoesNotContain($"mode {selectedSlot + 1}", result);
    }

    [Theory]
    [InlineData("printing", false, true)]
    [InlineData("paused", false, true)]
    [InlineData("standby", true, true)]
    [InlineData("standby", false, false)]
    public void Preflight_ProtectsActiveJobs(string state, bool sdActive, bool blocked)
    {
        string response = System.Text.Json.JsonSerializer.Serialize(new
        {
            result = new { status = new { print_stats = new { state }, virtual_sdcard = new { is_active = sdActive } } }
        });
        Assert.Equal(blocked, PrinterClient.IsPrinting(response));
    }
}

public class EditorRegressionTests
{
    [Fact]
    public void NameCollision_CreatesANumberedCopy_AndIdenticalImportsAreReused()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"));
        try
        {
            var first = new Melody { Notes = { new Note("A", 4, 1) } };
            var second = new Melody { Notes = { new Note("B", 4, 1) } };
            string firstFile = MelodyLibrary.Import(folder, "chime", first);
            string nextFile = MelodyLibrary.Import(folder, "chime", second);
            Assert.Equal("chime (2).json", Path.GetFileName(nextFile));
            Assert.Equal(first.ToJson(), File.ReadAllText(firstFile));
            Assert.Equal(second.ToJson(), File.ReadAllText(nextFile));
            Assert.Equal(nextFile, MelodyLibrary.Import(folder, "chime", second));
            Assert.Equal(2, Directory.GetFiles(folder).Length);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void TrailingRest_SurvivesEditorSlotRoundTripAndAudioExport()
    {
        using var roll = new PianoRollControl();
        var melody = MelodyStudioTools.ParseRtttl("Test:d=4,o=5,b=120:c,p");
        roll.LoadFromMelody(melody);
        roll.LoadFromMelody(roll.ExportToMelody(120));
        var output = roll.ExportToMelody(120);
        Assert.Equal(melody.Notes, output.Notes);
        Assert.Equal(2, roll.TotalBeats);
        Assert.Equal(1, output.TotalSeconds);
        Assert.Equal(44100 * sizeof(short), Previewer.Render(output).Length);
        Assert.EndsWith("sleep 0.500", ScriptGenerator.BuildBody(output).TrimEnd());
    }

    [Fact]
    public void StepRest_NotifiesTheSlot_IsUndoable_AndBecomesOneInteriorGap()
    {
        using var roll = new PianoRollControl { StepRecordEnabled = true, SnapBeats = 0.5 };
        roll.InsertStepNote(60);
        int changes = 0;
        roll.NotesChanged += () => changes++;
        roll.InsertStepRest();
        Assert.Equal(1, changes);
        Assert.True(roll.ExportToMelody(120).Notes.Last().IsRest);
        roll.Undo();
        Assert.Equal(0.5, roll.TotalBeats);
        roll.Redo();
        roll.InsertStepNote(64);
        Assert.Equal(new[] { "C", "R", "E" }, roll.ExportToMelody(120).Notes.Select(n => n.Name));
        Assert.Equal(1.5, roll.TotalBeats);
    }

    [Fact]
    public void Tail_IsReversedStretchedAndClearedWithTheMusic()
    {
        using var roll = new PianoRollControl();
        roll.LoadFromMelody(MelodyStudioTools.ParseRtttl("Test:d=4,o=5,b=120:8p,c,p"));
        roll.ReverseMelody();
        Assert.Equal(new[] { 1.0, 1.0, 0.5 }, roll.ExportToMelody(120).Notes.Select(n => n.Beats));
        roll.StretchMelody(2);
        Assert.Equal(5, roll.TotalBeats);
        roll.ClearAll();
        Assert.Empty(roll.ExportToMelody(120).Notes);
        roll.Undo();
        Assert.Equal(5, roll.TotalBeats);
    }

    [Fact]
    public void Tutorial_UsesTheActualLibrarySize() =>
        Assert.Contains($"{MelodyPresets.All.Length} built-in presets", new MainForm(offline: true).BuildTour().Single(s => s.Title == "Melody library").Body);
}

public class Studio13Tests
{
    [Fact]
    public void EveryPreset_HalvesAndDoublesWithoutLosingANote()
    {
        // To a millionth of a beat: the roll writes a triplet's third out rounded, before and after the stretch.
        static Note Rounded(Note note) => note with { Beats = Math.Round(note.Beats, 6) };
        using var roll = new PianoRollControl();
        foreach (var preset in MelodyPresets.All)
        {
            var melody = MelodyPresets.ToMelody(preset);
            roll.LoadFromMelody(melody);
            var before = roll.ExportToMelody(preset.Bpm);
            roll.StretchMelody(0.5);
            var faster = roll.ExportToMelody(preset.Bpm);
            Assert.Equal(before.Notes.Select(n => Rounded(n with { Beats = n.Beats * 0.5 })), faster.Notes.Select(Rounded));
            Assert.Equal(before.TotalSeconds * 0.5, faster.TotalSeconds, 6);
            roll.StretchMelody(2);
            Assert.Equal(before.Notes.Select(Rounded), roll.ExportToMelody(preset.Bpm).Notes.Select(Rounded));
        }
    }

    [Fact]
    public void GroupAtZero_DoesNotCollapseOrLoseNotes()
    {
        using var roll = new PianoRollControl();
        var melody = MelodyStudioTools.ParseRtttl("Test:d=8,o=5,b=120:c,d,e,f");
        roll.LoadFromMelody(melody);
        roll.SelectAll();
        roll.NudgeSelected(-0.5);
        Assert.Equal(melody.Notes, roll.ExportToMelody(120).Notes);
        Assert.False(roll.CanUndo);
        roll.NudgeSelected(0.5);
        roll.NudgeSelected(-2);
        Assert.Equal(melody.Notes, roll.ExportToMelody(120).Notes);
    }

    [Fact]
    public void StepCursor_AfterDeletion_StartsBackAtZero()
    {
        using var roll = new PianoRollControl();
        roll.LoadFromMelody(MelodyStudioTools.ParseRtttl("Test:d=4,o=5,b=120:c,d,e"));
        roll.StepRecordEnabled = true;
        roll.SelectAll();
        roll.DeleteSelected();
        roll.InsertStepRest();
        Assert.Equal(0.5, roll.TotalBeats);
    }

    [Fact]
    public void SwitchingSlots_KeepsIndependentUndoRedoIncludingTempo()
    {
        using var roll = new PianoRollControl();
        var first = MelodyPresets.ToMelody(MelodyPresets.All[0]);
        var second = MelodyPresets.ToMelody(MelodyPresets.All[1]);
        var third = MelodyPresets.ToMelody(MelodyPresets.All[2]);
        roll.SwitchSlot(0, first);
        roll.ReplaceWith(third);
        roll.SwitchSlot(1, second);
        Assert.False(roll.CanUndo);
        roll.ClearAll();
        roll.SwitchSlot(0, third);
        roll.Undo();
        Assert.True(first.SameMusic(roll.ExportToMelody(roll.Bpm)));
        roll.SwitchSlot(1, new Melody { Bpm = second.Bpm });
        roll.Undo();
        Assert.True(second.SameMusic(roll.ExportToMelody(roll.Bpm)));
        roll.SwitchSlot(0, first);
        roll.Redo();
        Assert.True(third.SameMusic(roll.ExportToMelody(roll.Bpm)));
    }

    [Fact]
    public void PreviewAndRejectedInput_DoNotModifyExistingMusicOrHistory()
    {
        using var roll = new PianoRollControl();
        var m = MelodyPresets.ToMelody(MelodyPresets.All[1]);
        roll.LoadFromMelody(m);
        Assert.True(roll.ApplyPhraseEdit(PhraseEdit.Faster, preview: true));
        roll.EndTransformPreview();
        Assert.Throws<InvalidDataException>(() => roll.ReplaceWith(new Melody { Notes = { new Note("H", 5, 1) } }));
        Assert.True(m.SameMusic(roll.ExportToMelody(roll.Bpm)));
        Assert.False(roll.CanUndo);
    }

    [Theory]
    [InlineData("{\"Bpm\":120,\"Notes\":[{\"Name\":\"H\",\"Octave\":5,\"Beats\":1}]}")]
    [InlineData("{\"Notes\":null}")]
    [InlineData("{\"Notes\":[null]}")]
    [InlineData("{\"Notes\":[{\"Name\":\"R\",\"Beats\":-1}]}")]
    [InlineData("{\"Notes\":[{\"Name\":\"F\",\"Octave\":7,\"Beats\":1}]}")]
    public void InvalidMusic_IsRejectedRatherThanConvertedToSilence(string raw) =>
        Assert.Throws<InvalidDataException>(() => Melody.FromJson(raw));

    [Fact]
    public void ThirtySeconds_AreNotRoundedToSixteenths_AndTheBuzzerGapFits()
    {
        var m = MelodyStudioTools.ParseRtttl("Fast:d=32,o=5,b=300:c,32d.,p");
        Assert.Equal(new[] { 0.125, 0.1875, 0.125 }, m.Notes.Select(n => n.Beats));
        string script = ScriptGenerator.BuildBody(m);
        Assert.Contains("sleep 0.015", script);
        Assert.Contains("sleep 0.025", script);
        Assert.Throws<FormatException>(() => MelodyStudioTools.ParseRtttl("Bad:d=4,o=5,b=120:c,h,d"));
    }

    [Fact]
    public void IncompatibleTone_IsFlaggedBeforeDeployment()
    {
        var melody = new Melody { Bpm = 300, Notes = { new Note("D", 5, 0.02) } };
        using var roll = new PianoRollControl();
        roll.LoadFromMelody(melody);
        Assert.Equal(1, roll.ShortNoteCount);
        Assert.Throws<InvalidDataException>(() => ScriptGenerator.BuildBody(melody));
    }

    private static byte[] Midi(params byte[] events) =>
        [77, 84, 104, 100, 0, 0, 0, 6, 0, 0, 0, 1, 1, 224, 77, 84, 114, 107, 0, 0, 0, (byte)(events.Length + 4),
            .. events, 0, 255, 47, 0];

    [Fact]
    public void MidiTempoChange_PreservesElapsedTime()
    {
        var data = Midi(0, 144, 69, 100, 131, 96, 128, 69, 0,
            0, 255, 81, 3, 15, 66, 64, 0, 144, 71, 100, 131, 96, 128, 71, 0);
        var melody = MelodyStudioTools.ImportMidiBytes(data, out string notice);
        Assert.Equal(120, melody.Bpm);
        Assert.Equal(1.5, melody.TotalSeconds, 6);
        Assert.Contains("tempo", notice);
    }

    [Fact]
    public void MidiChordAndSustain_ReportLossAndKeepTheNextAttack()
    {
        var data = Midi(0, 144, 60, 90, 0, 144, 67, 90, 131, 96, 144, 64, 90,
            131, 96, 128, 60, 0, 0, 128, 67, 0, 0, 128, 64, 0);
        var melody = MelodyStudioTools.ImportMidiBytes(data, out string report);
        Assert.Equal(new[] { "G", "E" }, melody.Notes.Select(n => n.Name));
        Assert.Contains("1 omitted", report);
        Assert.Contains("1 overlaps shortened", report);
        Assert.Throws<FormatException>(() => MelodyStudioTools.ImportMidiBytes(data[..^1]));
    }

    [Fact]
    public void PackAndRecovery_KeepEmptySlotsPreferencesAndDirtyBaseline()
    {
        string path = Path.Combine(AppContext.BaseDirectory, $"test-{Guid.NewGuid():N}.sparkpack");
        try
        {
            var slot = MelodyPresets.ToMelody(MelodyPresets.All[0]);
            var pack = SoundPack.Capture(1, [slot, new Melody(), slot]);
            pack.Save(path);
            slot.Notes.Clear();
            var read = SoundPack.Read(path);
            Assert.NotEmpty(read.Slots[0].Notes);
            Assert.Empty(read.Slots[1].Notes);
            Assert.Equal(1, read.Active);
            var session = new StudioSession { TourDone = MainForm.TourVersion, Draft = read, LastSaved = pack };
            session.Remember("intro");
            session.Remember("test");
            session.Remember("intro");
            session.Favorites.Add("intro");
            session.Draft.Slots[0].Bpm++;
            StudioSession.WriteAtomic(path, System.Text.Json.JsonSerializer.Serialize(session));
            var restored = StudioSession.Read(path);
            Assert.Equal(MainForm.TourVersion, restored.TourDone);
            Assert.Equal(new[] { "intro", "test" }, restored.Recent);
            Assert.Contains("intro", restored.Favorites);
            Assert.NotEqual(restored.Draft!.Slots[0].Bpm, restored.LastSaved!.Slots[0].Bpm);
            Assert.Throws<InvalidDataException>(() => new SoundPack(1, 0, [slot]).Save(path));
            Assert.NotNull(StudioSession.Read(path).Draft);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ExternalOriginal_IsNotAManagedMelody()
    {
        string library = Path.Combine(AppContext.BaseDirectory, "Melodies");
        Assert.False(MainForm.ManagedFile(Path.Combine(AppContext.BaseDirectory, "my-song.mid"), library));
        Assert.False(MainForm.ManagedFile(Path.Combine(library, "..", "original.json"), library));
        Assert.True(MainForm.ManagedFile(Path.Combine(library, "copy.json"), library));
        Assert.False(MainForm.ManagedFile(Path.Combine(library, "other.txt"), library));
    }

    [Fact]
    public void InstallationSummary_ShowsUnchangedModes()
    {
        var melody = MelodyPresets.ToMelody(MelodyPresets.All[0]);
        var job = PrinterJob.Install([melody, new Melody(), melody]);
        Assert.Contains("M2  END  ·  unchanged", job.Review);
        Assert.Contains("M1  START  →", job.Review);
        Assert.Contains("M3  ALERT  →", job.Review);
    }

    [Fact]
    public void Fit_ShowsTheEndOfALongSequence()
    {
        using var roll = new PianoRollControl { Width = 900, Height = 300 };
        var m = new Melody { Notes = Enumerable.Repeat(new Note("C", 5, 1), 60).ToList() };
        roll.LoadFromMelody(m);
        roll.FitToMelody();
        Assert.True(roll.EndMarkerInView);
    }

    [Fact]
    public void FirstResize_ShowsTheWholeTransformRow_WithoutASecondLayoutPass()
    {
        using var form = new MainForm(offline: true);
        foreach (int width in new[] { 1360, 1120, 1360, 1200, 930, 1280 })
        {
            form.Width = width;
            var reverse = FindButton(form, "Rev");
            Assert.NotNull(reverse);
            Assert.True(reverse!.Parent!.ClientRectangle.Contains(reverse.Bounds), $"Clipped at {width}: {reverse.Bounds}");
        }

        static System.Windows.Forms.Control? FindButton(System.Windows.Forms.Control root, string name)
        {
            foreach (System.Windows.Forms.Control child in root.Controls)
            {
                if (child is DarkButton && child.Text == name) return child;
                if (child.HasChildren && FindButton(child, name) is { } button) return button;
            }
            return null;
        }
    }
}

public class StudioLayoutTests
{
    // Shown off-screen on an STA thread so that each control reports its real visibility.
    private static void OnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(60))) throw new TimeoutException("The UI test did not finish within 60 s.");
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    [Theory]
    [StudioLayoutCase(930, 1f, true)]
    [StudioLayoutCase(930, 1f, false)]
    [StudioLayoutCase(1024, 1f, false)]
    [StudioLayoutCase(1110, 1f, true)]
    [StudioLayoutCase(1120, 1f, true)]
    [StudioLayoutCase(1200, 1f, true)]
    [StudioLayoutCase(1280, 1f, false)]
    [StudioLayoutCase(1360, 1f, true)]
    [StudioLayoutCase(1360, 1.25f, true)]
    [StudioLayoutCase(1360, 1.5f, true)]
    [StudioLayoutCase(1360, 2f, false)]
    // Italian captions are the longest: around the width where the library docks beside the editor, and scaled.
    [StudioLayoutCase(1110, 1f, true, Localizer.Italian)]
    [StudioLayoutCase(1140, 1f, true, Localizer.Italian)]
    [StudioLayoutCase(1190, 1f, true, Localizer.Italian)]
    [StudioLayoutCase(1230, 1f, false, Localizer.Italian)]
    [StudioLayoutCase(1360, 1.25f, true, Localizer.Italian)]
    public void ShownLayout_ControlsStayInsideAndDoNotOverlap(int width, float scale, bool printerOpen, string language) => OnSta(() =>
    {
        using var scope = Localizer.Scope(language);
        using var form = new MainForm(offline: true)
        {
            ShowQuietly = true,
            StartPosition = System.Windows.Forms.FormStartPosition.Manual,
            Location = new System.Drawing.Point(-32000, -32000),
            ShowInTaskbar = false,
            Opacity = 0,
            Width = width,
        };
        form.Show();
        form.ShowDrawer(printerOpen);
        if (scale != 1) form.Scale(new System.Drawing.SizeF(scale, scale));
        System.Windows.Forms.Application.DoEvents();
        Check(form);
        form.Close();
    });

    private static void Check(System.Windows.Forms.Control parent)
    {
        parent.PerformLayout();
        var children = parent.Controls.Cast<System.Windows.Forms.Control>()
            .Where(c => c.Visible && c is not VisualizerControl && c.Width > 0 && c.Height > 0).ToArray();
        foreach (var c in children)
        {
            Assert.True(parent.ClientRectangle.Contains(c.Bounds),
                $"{Name(c)} {c.Bounds} outside {Name(parent)} {parent.ClientRectangle}");
            if (c.HasChildren) Check(c);
        }
        for (int i = 0; i < children.Length; i++)
            for (int j = i + 1; j < children.Length; j++)
                Assert.False(children[i].Bounds.IntersectsWith(children[j].Bounds),
                    $"{Name(children[i])} {children[i].Bounds} overlaps {Name(children[j])} {children[j].Bounds} in {Name(parent)}");
    }

    private static string Name(System.Windows.Forms.Control c) =>
        string.IsNullOrEmpty(c.Text) ? c.GetType().Name : $"{c.GetType().Name} '{c.Text}'";

    /// <summary>
    /// A layout case of the studio window, skipped where this machine's screen cannot show it at the narrowest width
    /// the studio supports. Windows keeps every window within the screen's maximum track size (1036 px wide on the
    /// 1024 x 768 display of a CI runner), so a window scaled to 200 % there would come out narrower than any layout
    /// the studio offers, and the case would test a window nobody can see. PRINTMELODY_TEST_SCREEN_WIDTH stands in for
    /// the screen's limit, to see on a large screen which cases a CI runner skips.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
    public sealed class StudioLayoutCaseAttribute : Xunit.Sdk.DataAttribute
    {
        private readonly object[] _row;

        public StudioLayoutCaseAttribute(int width, float scale, bool printerOpen, string language = Localizer.English)
        {
            _row = [width, scale, printerOpen, language];
            int room = int.TryParse(Environment.GetEnvironmentVariable("PRINTMELODY_TEST_SCREEN_WIDTH"), out int simulated)
                ? simulated
                : System.Windows.Forms.SystemInformation.MaxWindowTrackSize.Width;
            int shown = Math.Min((int)Math.Ceiling(width * scale), room);
            int narrowest = (int)Math.Ceiling(MainForm.MinimumWidth * scale);
            if (shown < narrowest)
                Skip = $"This screen holds windows up to {shown} px wide, less than the {narrowest} px the studio needs at {scale:P0}.";
        }

        public override IEnumerable<object[]> GetData(System.Reflection.MethodInfo testMethod) => [_row];
    }

    [Fact]
    public void Workbench_ReplacesLegacyDecksWithContextualTools()
    {
        using var form = new MainForm(offline: true);
        var labels = new List<string>();
        Collect(form);
        Assert.Contains("Ctrl + K", labels);
        Assert.Contains("Draw", labels);
        Assert.Contains("A/B ▾", labels);
        Assert.Contains("Colour", labels);
        Assert.DoesNotContain("Clear", labels);
        Assert.DoesNotContain("COMPOSE & IMPORT", labels);
        Assert.DoesNotContain("Gen", labels);

        void Collect(System.Windows.Forms.Control root)
        {
            foreach (System.Windows.Forms.Control child in root.Controls)
            {
                labels.Add(child.Text);
                Collect(child);
            }
        }
    }
}
