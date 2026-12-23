using System.Globalization;
using System.Text;
using PrinterMelody.App;
using PrinterMelody.Core;

namespace PrinterMelody.Tests;

public class Studio15Tests
{
    private const string StockScript = "#!/bin/sh\nmode1_sequence()\n{\n    echo one\n}\n" +
        "mode2_sequence()\n{\n    echo two\n}\nmode3_sequence()\n{\n    echo three\n}\n";

    private static string Score(Melody m) => string.Join(" ", m.Notes.Select(n =>
        (n.IsRest ? "R" : $"{n.Name}{n.Octave}:") + n.Beats.ToString("0.###", CultureInfo.InvariantCulture)));

    [Fact]
    public void InstalledSounds_ReadBackExactly_FromTheScriptThisAppWrites()
    {
        var start = MelodyPresets.ToMelody(MelodyPresets.All[0]);
        var alert = new Melody { Bpm = 137, Notes = { new Note("A", 5, 1.0 / 3), new Note("R", 0, 0.5), new Note("C#", 6, 0.75) } };
        string script = ScriptGenerator.Patch(ScriptGenerator.Patch(StockScript, start, [1]), alert, [3]);
        var installed = ScriptGenerator.ReadInstalled(script);
        Assert.Equal(InstalledKind.Exact, installed[0].Kind);
        Assert.True(start.SameMusic(installed[0].Melody!));
        Assert.Equal(InstalledKind.Stock, installed[1].Kind);
        Assert.Null(installed[1].Melody);
        Assert.True(alert.SameMusic(installed[2].Melody!));
        Assert.Single(ScriptGenerator.BuildBody(alert).Split('\n'), line => line.TrimStart().StartsWith(ScriptGenerator.MetadataPrefix));
    }

    [Fact]
    public void OlderInstalls_AreRebuiltFromTimings_AndBrokenMetadataFallsBack()
    {
        var melody = new Melody { Bpm = 150, Notes = { new Note("E", 5, 0.5), new Note("R", 0, 1), new Note("G", 5, 1.5) } };
        string body = ScriptGenerator.BuildBody(melody).Replace("\r\n", "\n");
        string legacy = string.Join("\n", body.Split('\n').Where(l => !l.Contains(ScriptGenerator.MetadataPrefix)));
        string broken = body.Replace(ScriptGenerator.MetadataPrefix + "1 150 ", ScriptGenerator.MetadataPrefix + "1 1500 ");
        Assert.NotEqual(body, broken);
        foreach (string variant in new[] { legacy, broken })
        {
            var sound = ScriptGenerator.ReadInstalled($"mode1_sequence()\n{{\n{variant}}}\n")[0];
            Assert.Equal(InstalledKind.Reconstructed, sound.Kind);
            Assert.Equal(120, sound.Melody!.Bpm);
            Assert.Equal(new[] { "E", "R", "G" }, sound.Melody.Notes.Select(n => n.Name));
            Assert.Equal(melody.TotalSeconds, sound.Melody.TotalSeconds, 2);
        }
        Assert.Equal(InstalledKind.Missing, ScriptGenerator.ReadInstalled("#!/bin/sh\n")[2].Kind);
    }

    private static byte[] Smf(params byte[][] tracks)
    {
        var data = new List<byte>();
        data.AddRange("MThd"u8.ToArray());
        data.AddRange(new byte[] { 0, 0, 0, 6, 0, 1, 0, (byte)tracks.Length, 1, 224 });
        foreach (var track in tracks)
        {
            byte[] body = [.. track, 0, 0xFF, 0x2F, 0];
            data.AddRange("MTrk"u8.ToArray());
            data.AddRange(new[] { (byte)(body.Length >> 24), (byte)(body.Length >> 16), (byte)(body.Length >> 8), (byte)body.Length });
            data.AddRange(body);
        }
        return data.ToArray();
    }

    private static byte[] Named(string name, params byte[] events) => [0, 0xFF, 0x03, (byte)name.Length, .. Encoding.ASCII.GetBytes(name), .. events];
    private static readonly byte[] Beat = [0x83, 0x60];

    private static byte[] Sequence(int channel, params int[] pitches) => pitches.SelectMany(p =>
        new byte[] { 0, (byte)(0x90 | channel), (byte)p, 100, Beat[0], Beat[1], (byte)(0x80 | channel), (byte)p, 0 }).ToArray();

    private static MidiScore Song() => MelodyStudioTools.ReadMidi(Smf(
        Named("Lead", 0, 0x90, 72, 100, 0, 0x90, 76, 100, 0, 0x90, 79, 100,
            Beat[0], Beat[1], 0x80, 72, 0, 0, 0x80, 76, 0, 0, 0x80, 79, 0,
            0, 0x90, 74, 100, Beat[0], Beat[1], 0x80, 74, 0),
        Named("Bass", Sequence(1, 48, 50, 52, 53, 55)),
        Named("Drums", Sequence(9, 36, 38))));

    [Fact]
    public void MidiTracks_AreListedByName_WithTheRichestSuggestedAndDrumsSeparated()
    {
        var song = Song();
        Assert.Equal(new[] { "Lead", "Bass", "Drums" }, song.Tracks.Select(t => t.Name));
        Assert.Equal(1, song.DefaultTrack);
        Assert.Contains("2 drum hits", song.Tracks[2].ToString());
        Assert.Contains("C3–G3", song.Tracks[1].ToString());
    }

    [Fact]
    public void ChordHandling_KeepsTheTopOrBottomNote_OrBreaksTheChordIntoAnArpeggio()
    {
        var song = Song();
        Assert.Equal("G5:1 D5:1", Score(MelodyStudioTools.ConvertMidi(song, 0, ChordMode.Highest, null, out _)));
        Assert.Equal("C5:1 D5:1", Score(MelodyStudioTools.ConvertMidi(song, 0, ChordMode.Lowest, null, out _)));
        var arpeggio = MelodyStudioTools.ConvertMidi(song, 0, ChordMode.Arpeggio, null, out string report);
        Assert.Equal("C5:0.333 E5:0.333 G5:0.333 D5:1", Score(arpeggio));
        Assert.Equal(2, arpeggio.TotalSeconds * arpeggio.Bpm / 60, 6);
        Assert.Contains("7 omitted", report);
    }

    [Fact]
    public void OctavePlacement_MovesTheWholeLineOnce_OrFollowsTheChoice()
    {
        var song = Song();
        var auto = MelodyStudioTools.ConvertMidi(song, 1, ChordMode.Highest, null, out string report);
        Assert.Equal("C4:1 D4:1 E4:1 F4:1 G4:1", Score(auto));
        Assert.Contains("moved +1 octave", report);
        Assert.Equal("C5:1 D5:1 E5:1 F5:1 G5:1", Score(MelodyStudioTools.ConvertMidi(song, 1, ChordMode.Highest, 2, out _)));
        Assert.Throws<FormatException>(() => MelodyStudioTools.ConvertMidi(song, 2, ChordMode.Highest, null, out _));
    }

    [Fact]
    public void Rtttl_RoundTripsRepresentableDurations_AndCountsRoundedOnes()
    {
        var melody = new Melody
        {
            Bpm = 140,
            Notes = { new("C", 5, 0.5), new("E", 5, 0.75), new("R", 0, 0.25), new("G", 5, 1), new("C", 6, 3), new("A", 4, 0.125) },
        };
        string ringtone = MelodyStudioTools.ToRtttl(melody, "My: tune, 1", out int rounded);
        Assert.Equal(0, rounded);
        Assert.StartsWith("My tune 1:d=", ringtone);
        Assert.Equal(Score(melody), Score(MelodyStudioTools.ParseRtttl(ringtone)));
        MelodyStudioTools.ToRtttl(new Melody { Notes = { new("C", 5, 1.25) } }, "x", out rounded);
        Assert.Equal(1, rounded);
    }

    [Fact]
    public void Variation_KeepsRhythmEndpointsAndPitchSet_AndIsRepeatableWithASeed()
    {
        var source = MelodyPresets.ToMelody(MelodyPresets.All[6]);
        var variation = MelodyStudioTools.Vary(source, seed: 7);
        Assert.Equal(source.Notes.Select(n => (n.IsRest, n.Beats)), variation.Notes.Select(n => (n.IsRest, n.Beats)));
        Assert.False(source.SameMusic(variation));
        var tones = source.Notes.Where(n => !n.IsRest).ToArray();
        var varied = variation.Notes.Where(n => !n.IsRest).ToArray();
        Assert.Equal(tones[0], varied[0]);
        Assert.Equal(tones[^1], varied[^1]);
        var classes = tones.Select(n => n.Name).ToHashSet();
        Assert.All(varied, n => Assert.Contains(n.Name, classes));
        Assert.True(variation.SameMusic(MelodyStudioTools.Vary(source, seed: 7)));
        Assert.Throws<InvalidDataException>(() => MelodyStudioTools.Vary(new Melody { Notes = { new("C", 5, 1), new("D", 5, 1) } }));
    }

    [Fact]
    public void MelodyCheck_FlagsWhatTheBuzzerCannotPlayOrPlaysPoorly()
    {
        var fast = new Melody { Bpm = 300, Notes = { new("C", 4, 0.02), new("D", 4, 0.15), new("E", 4, 1) } };
        var findings = MelodyCheck.Analyze(fast);
        Assert.Contains(findings, f => f.Level == FindingLevel.Blocking && f.Text.Contains("under 10 ms"));
        Assert.Contains(findings, f => f.Level == FindingLevel.Warning && f.Text.Contains("clicks"));
        Assert.Contains(findings, f => f.Level == FindingLevel.Warning && f.Text.Contains("C5–C6"));
        var longer = new Melody { Bpm = 60, Notes = Enumerable.Repeat(new Note("C", 5, 1), 20).ToList() };
        Assert.Contains(MelodyCheck.Analyze(longer), f => f.Text.StartsWith("Long sound"));
        Assert.Equal(FindingLevel.Info, Assert.Single(MelodyCheck.Analyze(new Melody())).Level);
        var job = PrinterJob.Install([fast, new Melody(), longer]);
        Assert.Contains("▲", job.Review);
    }

    [Fact]
    public void UndoHistory_NamesEachAction_AndCanJumpBackSeveralSteps()
    {
        using var roll = new PianoRollControl();
        roll.LoadFromMelody(MelodyStudioTools.ParseRtttl("t:d=8,o=5,b=120:c,d,e,f"));
        roll.Transpose(1, selectedOnly: false);
        Assert.True(roll.ApplyPhraseEdit(PhraseEdit.Swing));
        roll.Bpm = 100;
        Assert.Equal(new[] { "Tempo", "Swing", "Transpose" }, roll.UndoHistory);
        int changes = 0;
        roll.NotesChanged += () => changes++;
        roll.UndoSteps(2);
        Assert.Equal(1, changes);
        Assert.Equal(120, roll.Bpm);
        Assert.Equal("Transpose", roll.NextUndo);
        Assert.Equal("Swing", roll.NextRedo);
        roll.Redo();
        Assert.Equal("Swing", roll.NextUndo);
        Assert.Equal("Tempo", roll.NextRedo);
    }

    [Fact]
    public void CentreInSweetSpot_MovesWholeOctavesOnly_AndSaysWhenNothingCanImprove()
    {
        using var roll = new PianoRollControl();
        roll.LoadFromMelody(MelodyStudioTools.ParseRtttl("t:d=4,o=4,b=120:c,d,e"));
        Assert.True(roll.ApplyPhraseEdit(PhraseEdit.SweetSpot));
        Assert.Equal("C5:1 D5:1 E5:1", Score(roll.ExportToMelody(120)));
        string? hint = null;
        roll.Hint += h => hint = h;
        Assert.False(roll.ApplyPhraseEdit(PhraseEdit.SweetSpot));
        Assert.Contains("C5–C6", hint);
        Assert.Equal("Centre in sweet spot", roll.NextUndo);
    }

    [Fact]
    public void PitchColours_AreOnByDefault_IncludingForSessionsFrom15()
    {
        using var roll = new PianoRollControl();
        Assert.True(roll.ColorByPitch);
        Assert.True(new StudioSession().PitchColours);
        var old = System.Text.Json.JsonSerializer.Deserialize<StudioSession>("{\"ColorByPitch\":false}")!;
        Assert.True(old.PitchColours);
    }

    [Fact]
    public void PitchColours_GiveEveryPitchClassItsOwnHue()
    {
        var colours = Enumerable.Range(60, 12).Select(m => PianoRollControl.PitchColor(m, false).ToArgb()).ToHashSet();
        Assert.Equal(12, colours.Count);
        Assert.Equal(PianoRollControl.PitchColor(60, false), PianoRollControl.PitchColor(72, false));
    }

    [Fact]
    public void ScoreMetadata_IsCompact_AndExactForTicksAndOddLengths()
    {
        var melody = new Melody
        {
            Bpm = 133,
            Notes = { new("C#", 5, 1.0 / 3), new("R", 0, 0.5), new("A", 4, 0.33333333), new("G", 6, 2.75) },
        };
        string encoded = ScriptGenerator.EncodeScore(melody);
        Assert.Equal("1 133 C#5/320 R/480 A4~0.33333333 G6/2640", encoded);
        Assert.True(melody.SameMusic(ScriptGenerator.DecodeScore(encoded)));
        Assert.Throws<InvalidDataException>(() => ScriptGenerator.DecodeScore("1 133 R5/480"));
        Assert.Throws<InvalidDataException>(() => ScriptGenerator.DecodeScore("2 133 C5/480"));
    }

    [Fact]
    public void LargePacks_AreUploadedInBlocksUnderTheSshCommandLimit()
    {
        var pack = Enumerable.Range(0, 3).Select(i => new Melody
        {
            Bpm = 120,
            Notes = Enumerable.Range(0, 90).Select(k => new Note(Melody.NoteNames[(k + i) % 12], 5, 0.25)).ToList(),
        }).ToArray();
        string content = ScriptGenerator.Patch(ScriptGenerator.Patch(ScriptGenerator.Patch(StockScript, pack[0], [1]), pack[1], [2]), pack[2], [3]).TrimEnd('\n');
        var commands = PrinterClient.StageCommands("/usr/bin/stage", content).ToArray();
        Assert.True(content.Length > 15000);
        Assert.StartsWith("cp -p ", commands[0]);
        Assert.All(commands, c => Assert.True(c.Length < 3200, $"{c.Length} bytes"));
        string header = $"cat >> /usr/bin/stage <<'{PrinterClient.Marker}'\n", footer = $"\n{PrinterClient.Marker}\n";
        string rebuilt = string.Concat(commands.Skip(1).Select(c =>
        {
            Assert.StartsWith(header, c);
            Assert.EndsWith(footer, c);
            return c[header.Length..^footer.Length] + "\n";
        }));
        Assert.Equal(content + "\n", rebuilt);
    }

    [Fact]
    public void DraggingANoteToTheEdge_ScrollsTheGrid()
    {
        using var roll = new PianoRollControl { Width = 600, Height = 320 };
        roll.LoadFromMelody(MelodyStudioTools.ParseRtttl("t:d=4,o=5,b=120:c,d,e,f,g,a,b,c6,d6,e6,f6,g6,a6,b6"));
        roll.ZoomToSelection();
        var raise = typeof(System.Windows.Forms.Control).GetMethod("OnMouseMove",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var press = typeof(System.Windows.Forms.Control).GetMethod("OnMouseDown",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        roll.PanTo(0);
        double before = roll.ViewportBeats.Start;
        press.Invoke(roll, [new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left, 1, 300, 160, 0)]);
        for (int i = 0; i < 5; i++)
            raise.Invoke(roll, [new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left, 0, 595, 160, 0)]);
        Assert.True(roll.ViewportBeats.Start > before, $"{roll.ViewportBeats.Start} <= {before}");
    }

    [Fact]
    public void SelectEveryPitch_SelectsMatchingNotesOnly()
    {
        using var roll = new PianoRollControl();
        roll.LoadFromMelody(MelodyStudioTools.ParseRtttl("t:d=4,o=5,b=120:c,e,c,g,c"));
        roll.SelectPitch(72);
        Assert.Equal(3, roll.SelectionCount);
    }

    [Fact]
    public void SavedWindowPosition_IsOnlyRestoredWhenStillOnAScreen()
    {
        var screens = new[] { new System.Drawing.Rectangle(0, 0, 1920, 1040) };
        Assert.True(WindowPlacement.IsReachable(new System.Drawing.Rectangle(100, 80, 1360, 790), screens));
        Assert.False(WindowPlacement.IsReachable(new System.Drawing.Rectangle(2500, 80, 1360, 790), screens));
        Assert.False(WindowPlacement.IsReachable(new System.Drawing.Rectangle(100, -500, 1360, 790), screens));
        Assert.False(WindowPlacement.IsReachable(new System.Drawing.Rectangle(100, 80, 200, 100), screens));
        var session = new StudioSession { Window = new WindowPlacement(10, 20, 1300, 760, true), LibraryOpen = false, Volume = 0.3, Grid = 5 };
        var read = System.Text.Json.JsonSerializer.Deserialize<StudioSession>(System.Text.Json.JsonSerializer.Serialize(session))!;
        Assert.Equal(session.Window, read.Window);
        Assert.False(read.LibraryOpen);
        Assert.Equal(5, read.Grid);
    }

    [Fact]
    public void ReadingTheDevice_IsAReadOnlyCatOfTheScript()
    {
        var commands = new List<string>();
        string? received = null;
        var job = PrinterJob.Read(s => received = s);
        Assert.True(job.ReadOnly);
        Assert.Null(job.Review);
        string status = job.Execute(new PrinterClient(() => new ScriptShell(commands)));
        Assert.Equal(StockScript, received);
        Assert.Equal($"cat {PrinterClient.ScriptPath}", Assert.Single(commands));
        Assert.Contains("installed", status);
    }

    private sealed class ScriptShell(List<string> commands) : IPrinterShell
    {
        public CommandResult Execute(string command)
        {
            commands.Add(command);
            return new CommandResult(0, StockScript, "");
        }

        public void Dispose() { }
    }
}
