using PrinterMelody.App;
using PrinterMelody.Core;
using Xunit;

namespace PrinterMelody.Tests;

public class MelodyTests
{
    [Fact]
    public void A4_Is_440Hz() => Assert.Equal(440.0, Melody.Frequency("A", 4), 3);

    [Fact]
    public void C6_Is_About_1046Hz() => Assert.Equal(1046.50, Melody.Frequency("C", 6), 1);

    [Fact]
    public void Json_RoundTrip_Preserves_Notes()
    {
        var m = new Melody { Bpm = 100, Notes = { new Note("C", 5, 1), new Note("R", 0, 0.5) } };
        var back = Melody.FromJson(m.ToJson());
        Assert.Equal(100, back.Bpm);
        Assert.Equal(m.Notes, back.Notes);
    }
}

public class ScriptGeneratorTests
{
    private const string Original =
        "#!/bin/sh\nmode1_sequence()\n{\n    echo one\n}\n\nmode2_sequence()\n{\n    echo two\n}\n\nmode3_sequence()\n{\n    echo three\n}\n";

    [Fact]
    public void Body_Uses_Period_And_Half_Duty()
    {
        var m = new Melody { Bpm = 120, Notes = { new Note("A", 4, 1) } };
        string body = ScriptGenerator.BuildBody(m);
        Assert.Contains("play 2272727 1136363 0.470", body); // 440 Hz, 0.5 s minus 30 ms gap
    }

    [Fact]
    public void Rest_Becomes_Sleep()
    {
        var m = new Melody { Bpm = 60, Notes = { new Note("R", 0, 2) } };
        Assert.Contains("sleep 2.000", ScriptGenerator.BuildBody(m));
    }

    [Fact]
    public void Patch_Only_Replaces_Selected_Modes()
    {
        var m = new Melody { Notes = { new Note("C", 5, 1) } };
        string patched = ScriptGenerator.Patch(Original, m, new[] { 1 });
        Assert.DoesNotContain("echo one", patched);
        Assert.Contains("echo two", patched);
        Assert.Contains("echo three", patched);
    }

    [Fact]
    public void Patch_Throws_When_Function_Missing() =>
        Assert.Throws<InvalidOperationException>(() =>
            ScriptGenerator.Patch("#!/bin/sh\n", new Melody(), new[] { 1 }));
}

public class StudioToolsTests
{
    [Fact]
    public void ParseRtttl_Extracts_Bpm_Notes_Dotted_And_Rests()
    {
        var m = MelodyStudioTools.ParseRtttl("Test:d=4,o=5,b=150:8c,8e,p,c6.");
        Assert.Equal(150, m.Bpm);
        Assert.Equal(4, m.Notes.Count);
        Assert.Equal(new Note("C", 5, 0.5), m.Notes[0]);
        Assert.Equal(new Note("E", 5, 0.5), m.Notes[1]);
        Assert.True(m.Notes[2].IsRest);
        Assert.Equal(new Note("C", 6, 1.5), m.Notes[3]);
    }

    [Fact]
    public void ImportMidiBytes_Reads_Single_Note_Track()
    {
        // Minimal Format-0 SMF: 120 BPM (default), PPQ=480, one quarter note A4 (MIDI 69)
        byte[] midi =
        {
            0x4D, 0x54, 0x68, 0x64, 0x00, 0x00, 0x00, 0x06, 0x00, 0x00, 0x00, 0x01, 0x01, 0xE0,
            0x4D, 0x54, 0x72, 0x6B, 0x00, 0x00, 0x00, 0x0D,
            0x00, 0x90, 69, 100,
            0x83, 0x60, 0x80, 69, 0,
            0x00, 0xFF, 0x2F, 0x00
        };
        var m = MelodyStudioTools.ImportMidiBytes(midi);
        Assert.Single(m.Notes);
        Assert.Equal("A", m.Notes[0].Name);
        Assert.Equal(4, m.Notes[0].Octave);
        Assert.Equal(1.0, m.Notes[0].Beats);
    }

    [Fact]
    public void Generate_Produces_Playable_Notes_For_Every_Mood()
    {
        foreach (MelodyMood mood in Enum.GetValues<MelodyMood>())
        {
            var m = MelodyStudioTools.Generate(mood, seed: 42);
            Assert.NotEmpty(m.Notes);
            Assert.InRange(m.Bpm, 30, 300);
            Assert.All(m.Notes.Where(n => !n.IsRest), n => Assert.InRange(n.Octave, 4, 7));
        }
    }
}
