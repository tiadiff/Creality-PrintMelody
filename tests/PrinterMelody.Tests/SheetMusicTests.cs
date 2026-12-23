using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using PrinterMelody.App;
using PrinterMelody.Core;

namespace PrinterMelody.Tests;

/// <summary>Sheet music: the slot on a treble staff, cut into lines, drawn on A4 pages and shown in a window.</summary>
public class SheetMusicTests
{
    private static Melody Tune(int bpm, params (string Name, int Octave, double Beats)[] notes) =>
        new() { Bpm = bpm, Notes = notes.Select(note => new Note(note.Name, note.Octave, note.Beats)).ToList() };

    /// <summary>Bars of eight eighth notes going up the C major scale.</summary>
    private static Melody Scale(int bars)
    {
        string[] names = ["C", "D", "E", "F", "G", "A", "B", "C"];
        var notes = new List<Note>();
        for (int bar = 0; bar < bars; bar++)
            notes.AddRange(names.Select((name, i) => new Note(name, i == 7 ? 6 : 5, 0.5)));
        return new Melody { Bpm = 120, Notes = notes };
    }

    /// <summary>Pixels darker than mid grey inside an area of the page.</summary>
    private static int Ink(Bitmap page, Rectangle area)
    {
        var data = page.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[area.Width * 4];
            int dark = 0;
            for (int y = 0; y < area.Height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                for (int x = 0; x < area.Width; x++)
                {
                    if (row[4 * x] + row[4 * x + 1] + row[4 * x + 2] < 3 * 128) dark++;
                }
            }
            return dark;
        }
        finally
        {
            page.UnlockBits(data);
        }
    }

    private static void DisposeAll(IEnumerable<Bitmap> pages)
    {
        foreach (var page in pages) page.Dispose();
    }

    [Theory]
    [InlineData(71, 0)]
    [InlineData(72, 1)]
    [InlineData(77, 4)]
    [InlineData(64, -4)]
    [InlineData(60, -6)]
    [InlineData(61, -6)]
    [InlineData(81, 6)]
    [InlineData(96, 15)]
    public void Step_CountsHalfSpacesFromTheMiddleLine(int pitch, int step) => Assert.Equal(step, ScoreLayout.Step(pitch));

    [Theory]
    [InlineData(70, 1, -1)]
    [InlineData(70, -1, 0)]
    [InlineData(75, 1, 2)]
    [InlineData(75, -1, 3)]
    [InlineData(61, -1, -5)]
    public void Step_PutsASharpOnTheLetterBelow_AndAFlatOnTheLetterAbove(int pitch, int alter, int step) =>
        Assert.Equal(step, ScoreLayout.Step(pitch, alter));

    [Theory]
    [InlineData("✓ Happy Birthday", -1)]
    [InlineData("✓ Silent Night", -1)]
    [InlineData("✓ Greensleeves", -2)]
    [InlineData("✓ Brahms' Lullaby", -3)]
    [InlineData("✓ Funiculi Funicula", -3)]
    [InlineData("✓ Zelda Main Theme", -1)]
    [InlineData("✓ Fur Elise", 0)]
    [InlineData("✓ Ode to Joy", 0)]
    [InlineData("✓ Minuet in G", 1)]
    [InlineData("✓ O Sole Mio", 1)]
    [InlineData("✓ Nokia Classic", 3)]
    [InlineData("✓ Libiamo (La Traviata)", -1)] // F major and G major cost the same; it ends on F
    public void Key_IsTheSignatureThatLeavesTheFewestSignsToRead(string name, int fifths) =>
        Assert.Equal(fifths, ScoreLayout.Key(MelodyPresets.ToMelody(MelodyPresets.All.Single(preset => preset.Name == name))));

    [Theory]
    [InlineData("D", -1)]
    [InlineData("E", 1)]
    [InlineData("G", 1)]
    public void AKeyTie_GoesToTheKeyWhoseTonicTheTuneEndsOn(string last, int fifths)
    {
        // One F sharp and one B-flat cost the same in G major and in F major: ending on D (D minor) settles it for F,
        // ending on E (E minor) or G for G.
        var melody = Tune(120, ("F#", 5, 1), ("G", 5, 1), ("A", 5, 1), ("A#", 5, 1), ("A", 5, 1), ("G", 5, 1), (last, 5, 2));
        Assert.Equal(fifths, ScoreLayout.Key(melody));
    }

    [Theory]
    [InlineData("✓ O Sole Mio", 3, -1)] // E-flat falling to D in G major, and its tied twin before it
    [InlineData("✓ O Sole Mio", 6, 1)] // F sharp of the key
    [InlineData("✓ Pink Panther", 10, -1)] // B-flat falling to A
    [InlineData("✓ Pink Panther", 3, 1)] // D sharp rising to E
    [InlineData("✓ Fur Elise", 3, 1)] // D sharp rising to E
    [InlineData("✓ Megalovania", 8, -1)] // A-flat falling to G
    [InlineData("✓ Mii Channel Theme", 3, -1)] // E, E-flat, D
    [InlineData("Mission Impossible (ATT)", 6, 1)] // F sharp rising from F
    public void BlackKeysOutsideTheKey_AreSpelledByTheStepTheyMake(string name, int pitchClass, int alter)
    {
        var notes = ScoreLayout.Bars(MelodyPresets.ToMelody(MelodyPresets.All.Single(preset => preset.Name == name)))
            .SelectMany(bar => bar).Where(note => note.Pitch % 12 == pitchClass).ToList();
        Assert.NotEmpty(notes);
        Assert.All(notes, note => Assert.Equal(alter, note.Alter));
    }

    [Fact]
    public void AFlatKey_IsWrittenWithItsSignatureAndFlats_NamedBbOrSib()
    {
        // G minor: B-flat and E-flat belong to its key, the leading tone F sharp does not; the B natural of the second
        // bar cancels its B-flat.
        var melody = Tune(100, ("G", 5, 1), ("A#", 5, 1), ("D#", 5, 0.5), ("D", 5, 0.5), ("A#", 5, 1),
            ("A#", 5, 1), ("B", 5, 1), ("F#", 5, 1), ("G", 5, 1));
        Assert.Equal(-2, ScoreLayout.Key(melody));
        var notes = ScoreLayout.Bars(melody).SelectMany(bar => bar).ToList();
        Assert.Equal([0, -1, -1, 0, -1, -1, 0, 1, 0], notes.Select(note => note.Alter));
        // The key signature of two flats gives B-flat and E-flat: only the B natural and the F sharp show a sign.
        Assert.Equal([null, null, null, null, null, null, "natural", "sharp", null], notes.Select(note => note.Accidental));
        // B-flat sits on the line of B, E-flat on the space of E.
        Assert.Equal(ScoreLayout.Step(71), ScoreLayout.Step(70, notes[1].Alter));
        Assert.Equal(ScoreLayout.Step(76), ScoreLayout.Step(75, notes[2].Alter));

        using (NoteNaming.Scope(NoteNameStyle.Letters))
            Assert.Equal(["Bb", "Eb", "F#", "G"], new[] { NoteNaming.Written(70, -1), NoteNaming.Written(75, -1), NoteNaming.Written(78, 1), NoteNaming.Written(79, 0) });
        using (NoteNaming.Scope(NoteNameStyle.Solfege))
            Assert.Equal(["Sib", "Mib", "Fa#", "Sol"], new[] { NoteNaming.Written(70, -1), NoteNaming.Written(75, -1), NoteNaming.Written(78, 1), NoteNaming.Written(79, 0) });

        // Without a flat key the black keys keep the sharps the editor names them with.
        var elise = ScoreLayout.Bars(Tune(65, ("E", 6, 0.25), ("D#", 6, 0.25), ("E", 6, 0.25), ("D#", 6, 0.25), ("E", 6, 0.25), ("B", 5, 0.25)));
        Assert.All(elise.SelectMany(bar => bar).Where(note => note.Pitch == 87), note => Assert.Equal(("sharp", 1), (note.Accidental ?? "sharp", note.Alter)));
    }

    [Fact]
    public void LedgerLines_StartOutsideTheStaff_AndStemsPointAwayFromTheFarthestNote()
    {
        Assert.Empty(SheetMusic.Ledgers(4));
        Assert.Empty(SheetMusic.Ledgers(-4));
        Assert.Empty(SheetMusic.Ledgers(-5));
        Assert.Equal([6], SheetMusic.Ledgers(6));
        Assert.Equal([6], SheetMusic.Ledgers(7));
        Assert.Equal([6, 8, 10, 12, 14], SheetMusic.Ledgers(15));
        Assert.Equal([-6], SheetMusic.Ledgers(-6));

        Assert.True(SheetMusic.StemUp([-4]));
        Assert.False(SheetMusic.StemUp([0]));
        Assert.False(SheetMusic.StemUp([3]));
        Assert.True(SheetMusic.StemUp([-6, 3]));
        Assert.False(SheetMusic.StemUp([-2, 2]));
    }

    [Fact]
    public void Beams_JoinEighthsAndShorterWithinOneBeat()
    {
        var bars = ScoreLayout.Bars(Tune(120,
            ("C", 5, 0.5), ("D", 5, 0.5), ("E", 5, 1), ("R", 4, 0.5), ("F", 5, 0.5),
            ("G", 5, 0.25), ("A", 5, 0.25), ("B", 5, 0.25), ("C", 6, 0.25),
            ("C", 5, 1 / 3.0), ("D", 5, 1 / 3.0), ("E", 5, 1 / 3.0), ("F", 5, 3)));
        string Groups(int bar) => string.Join(" | ", SheetMusic.BeamGroups(bars[bar]).Select(group => string.Join(",", group)));

        // An eighth alone with a rest keeps its flag; a triplet is one beam.
        Assert.Equal("0,1 | 5,6,7,8", Groups(0));
        Assert.Equal("0,1,2", Groups(1));
        Assert.Equal(3, bars[1][0].Tuplet);
    }

    [Fact]
    public void Lines_HoldWholeBars_AndOnlyTheLastOneKeepsItsNaturalWidth()
    {
        const float width = 900, space = 9;
        var layout = SheetMusic.Arrange(Scale(16), width, space);
        Assert.True(layout.Systems.Count >= 3, $"{layout.Systems.Count} lines");
        int next = 0;
        foreach (var system in layout.Systems)
        {
            Assert.Equal(next, system.FirstBar);
            next += system.BarCount;
        }
        Assert.Equal(16, next);
        Assert.Equal(16 * 8, layout.Notes.Count);

        // Full lines reach the right margin; every head stays inside its bar, in time order.
        foreach (var system in layout.Systems.SkipLast(1)) Assert.Equal(width - 2 * space, system.Right, 0.5f);
        foreach (var group in layout.Notes.GroupBy(note => note.Bar))
        {
            var system = layout.Systems[group.First().System];
            int bar = group.Key - system.FirstBar;
            Assert.All(group, note => Assert.InRange(note.X, system.BarStarts[bar], system.BarEnds[bar]));
            Assert.Equal(group.Select(note => note.X).Order(), group.Select(note => note.X));
        }

        // A short tune stays on one line at its own width, and the height grows with the lines.
        var single = SheetMusic.Arrange(Tune(90, ("C", 5, 1), ("E", 5, 1)), width, space);
        Assert.Single(single.Systems);
        Assert.True(single.Systems[0].Right < width / 2);
        Assert.True(layout.Height > single.Height + 2 * single.SystemHeight);
    }

    [Fact]
    public void Pages_AreA4_WithHeadsOnTheirLinesAndSpaces_AndTheNamesUnderThem()
    {
        var melody = Tune(100, ("E", 4, 1), ("B", 4, 1), ("F", 5, 1), ("A", 5, 1));
        var named = SheetMusic.RenderPages(melody, "Steps", names: true);
        var plain = SheetMusic.RenderPages(melody, "Steps", names: false);
        try
        {
            var page = Assert.Single(named);
            Assert.Equal((1240, 1754), (page.Width, page.Height));
            Assert.Equal(150, page.HorizontalResolution, 0.5);

            // The same layout the page used: a 110-pixel margin and 92 staff spaces across.
            const int margin = 110;
            float space = (1240 - 2 * margin) / SheetMusic.SpacesPerLine;
            var layout = SheetMusic.Arrange(melody, 1240 - 2 * margin, space);
            foreach (var note in layout.Notes)
            {
                float x = margin + note.X + 0.66f * space;
                float y = margin + layout.HeaderHeight + (SheetMusic.AboveStaff + 2) * space - note.Step * space / 2;
                Assert.True(Ink(page, new Rectangle((int)x - 1, (int)y - 1, 3, 3)) >= 8, $"no head at step {note.Step}");
            }

            // Margins stay white; names add ink only under the staff.
            Assert.Equal(0, Ink(page, new Rectangle(0, 0, 1240, margin - 4)));
            Assert.Equal(0, Ink(page, new Rectangle(0, 1754 - margin, 1240, margin)));
            int staffBottom = (int)(margin + layout.HeaderHeight + (SheetMusic.AboveStaff + 4) * space);
            // Two spaces under the staff the clef, the stems and the ledger lines have ended.
            var below = new Rectangle(margin, staffBottom + (int)(2 * space), 1240 - 2 * margin, (int)(3 * space));
            Assert.Equal(0, Ink(plain[0], below));
            Assert.True(Ink(page, below) > 40);
        }
        finally
        {
            DisposeAll(named);
            DisposeAll(plain);
        }
    }

    [Fact]
    public void LongScores_TakeMorePages_SavedAsNumberedPngFiles()
    {
        string folder = Path.Combine(Path.GetTempPath(), "sheet-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "tune.png");
            int pages = SheetMusic.SavePages(Scale(160), "Long tune", names: true, path);
            Assert.True(pages >= 2, $"{pages} page(s)");
            var expected = Enumerable.Range(1, pages).Select(page => page == 1 ? "tune.png" : $"tune-{page}.png");
            Assert.Equal(expected.Order(), Directory.GetFiles(folder).Select(file => Path.GetFileName(file)).Order());
            byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
            Assert.Equal(signature, File.ReadAllBytes(Path.Combine(folder, $"tune-{pages}.png")).Take(8));

            // A page holds only whole lines, and the title only on the first one.
            using var image = new Bitmap(path);
            Assert.Equal((1240, 1754), (image.Width, image.Height));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void SavedAsPdf_IsVectorA4_LaidOutAsThePictures_WithTextThatCanBeSearched()
    {
        string folder = Path.Combine(Path.GetTempPath(), "sheet-pdf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var melody = Scale(160);
            const string heading = "Città (M2)";
            string path = Path.Combine(folder, "tune.pdf");
            File.WriteAllText(path, "old");
            int pages = SheetMusic.SavePdf(melody, heading, names: true, path);
            // The lines break as on the 150 dpi pictures, and only the PDF is left in the folder.
            var pictures = SheetMusic.RenderPages(melody, heading, names: true);
            int expected = pictures.Count;
            DisposeAll(pictures);
            Assert.True(pages >= 2, $"{pages} page(s)");
            Assert.Equal(expected, pages);
            Assert.Equal(["tune.pdf"], Directory.GetFiles(folder).Select(file => Path.GetFileName(file)));

            byte[] pdf = File.ReadAllBytes(path);
            string text = Encoding.Latin1.GetString(pdf);
            Assert.StartsWith("%PDF-1.4\n", text);
            Assert.EndsWith("%%EOF\n", text);
            // Every object starts where the cross-reference table says.
            int table = int.Parse(Regex.Match(text, @"startxref\n(\d+)\n%%EOF\n$").Groups[1].Value);
            Assert.StartsWith("xref\n0 ", text[table..]);
            var offsets = Regex.Matches(text[table..], @"(\d{10}) 00000 n\r\n").Select(entry => int.Parse(entry.Groups[1].Value)).ToList();
            for (int i = 0; i < offsets.Count; i++) Assert.StartsWith($"{i + 1} 0 obj\n", text[offsets[i]..]);
            Assert.Contains($"/Count {pages} >>", text);
            Assert.Equal(pages, Regex.Matches(text, @"/Type /Page /Parent 2 0 R /MediaBox \[0 0 595\.28 841\.89\]").Count);
            Assert.Contains("/Title <FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(heading)) + ">", text);
            Assert.Contains("/BaseFont /Helvetica /Encoding /WinAnsiEncoding", text);
            Assert.DoesNotContain("/Subtype /Image", text);
            // Letters and signs that repeat are written once, as forms, so a page of music stays small.
            Assert.InRange(Regex.Matches(text, "/Subtype /Form").Count, 5, 200);
            Assert.True(pdf.Length < pages * 20_000, $"{pdf.Length} bytes for {pages} pages");

            // The first page is drawn in vector form, y down as on screen, and its words are there as text.
            string first = Inflate(pdf, Regex.Match(text, @"<< /Length (\d+) /Filter /FlateDecode >>\nstream\n"));
            Assert.StartsWith("q 0.48 0 0 -0.48 0 841.89 cm\n", first);
            Assert.Matches(@"/S\d+ Do", first);
            Assert.Contains(@"(Citt\340 \(M2\)) Tj", first);
            Assert.True(first.Contains("(C) Tj") || first.Contains("(Do) Tj"), "note names as text");
            // Every saved state is given back.
            string[] tokens = first.Split((char[])[' ', '\n'], StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(tokens.Count(token => token == "q"), tokens.Count(token => token == "Q"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static string Inflate(byte[] pdf, Match stream)
    {
        int length = int.Parse(stream.Groups[1].Value), start = stream.Index + stream.Length;
        using var zlib = new ZLibStream(new MemoryStream(pdf, start, length), CompressionMode.Decompress);
        using var reader = new StreamReader(zlib, Encoding.ASCII);
        return reader.ReadToEnd();
    }

    [Fact]
    public void PdfCanvas_DrawsVectorShapes_AndInvisibleTextOverTheLetters()
    {
        using var canvas = new PdfCanvas(0.5f, 800);
        using var pen = new Pen(Color.Black, 2) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        var state = canvas.Save();
        canvas.TranslateTransform(10, 20);
        canvas.RotateTransform(90);
        canvas.DrawLine(pen, 0, 0, 30, 40);
        canvas.FillRectangle(Brushes.White, 1, 2, 3, 4);
        canvas.FillEllipse(Brushes.Black, 0, 0, 10, 6);
        canvas.Restore(state);
        using var font = new Font(FontFamily.GenericSansSerif, 12, FontStyle.Regular, GraphicsUnit.World);
        canvas.DrawString("Do (re) \u20AC", font, Brushes.Black, 100, 200);
        string[] lines = Encoding.ASCII.GetString(canvas.Content()).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal("q 0.5 0 0 -0.5 0 800 cm", lines[0]);
        Assert.Contains("1 0 0 1 10 20 cm", lines);
        Assert.Contains("0 1 -1 0 0 0 cm", lines);
        Assert.Contains("2 w 1 J 0 j 0 G", lines);
        Assert.Contains("0 0 m 30 40 l S", lines);
        Assert.Contains("1 g", lines);
        Assert.Contains("1 2 3 4 re f", lines);
        Assert.Contains(lines, line => line.EndsWith(" c h f"));
        Assert.Contains("f*", lines);
        Assert.Contains(lines, line => line.StartsWith("BT 3 Tr /F1 12 Tf ") && line.EndsWith(@"(Do \(re\) \200) Tj ET"));
        string[] tokens = string.Join(" ", lines).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(tokens.Count(token => token == "q"), tokens.Count(token => token == "Q"));

        // Accented letters keep their byte; signs outside Windows-1252, and emoji, read as question marks.
        Assert.Equal(@"(\340???)", PdfCanvas.Literal(PdfCanvas.WinAnsi("\u00E0\u266F\U0001F600").Bytes));
        Assert.Equal(556 * 4, PdfCanvas.WinAnsi("\u00E0\u266F\U0001F600").Units);
    }

    [Fact]
    public void SaveAs_FollowsTheExtension_OrTheChosenType()
    {
        Assert.True(MainForm.SavesAsPng("tune.png", 1));
        Assert.True(MainForm.SavesAsPng("tune.PNG", 1));
        Assert.False(MainForm.SavesAsPng("tune.pdf", 2));
        Assert.True(MainForm.SavesAsPng("tune.v2", 2));
        Assert.False(MainForm.SavesAsPng("tune", 1));

        // The writer refuses a PDF without pages and pages after its end; a page names the forms it places.
        using var output = new MemoryStream();
        var pdf = new PdfPages(output);
        Assert.Throws<InvalidOperationException>(() => pdf.Finish("Empty", DateTime.Now));
        int form = pdf.AddForm("0 0 m 1 1 l h f\n"u8.ToArray(), 0, 0, 1, 1);
        pdf.AddPage("q /S1 Do Q\n"u8.ToArray(), new Dictionary<string, int> { ["S1"] = form });
        pdf.Finish("One page", DateTime.Now);
        Assert.Equal(1, pdf.PageCount);
        Assert.Throws<InvalidOperationException>(() => pdf.AddPage([]));
        string written = Encoding.Latin1.GetString(output.ToArray());
        Assert.Contains($"/XObject << /S1 {form} 0 R >>", written);
        Assert.Contains("/Subtype /Form /BBox [0 0 1 1]", written);
    }

    [Fact]
    public void Listening_FindsTheNoteSoundingAtEachBeat_AndAClickFindsItsNote()
    {
        var melody = Tune(120, ("C", 5, 1), ("R", 4, 0.5), ("D", 5, 2.5), ("E", 5, 3), ("G", 5, 1));
        var layout = SheetMusic.Arrange(melody, 900, 9);
        int Pitch(double beat) => layout.Notes[SheetMusic.NoteAt(layout, beat)].Note.Pitch ?? -1;

        Assert.Equal(72, Pitch(0.5));
        Assert.Equal(-1, Pitch(1.2));
        Assert.Equal(74, Pitch(1.5));
        Assert.True(layout.Notes[SheetMusic.NoteAt(layout, 3.9)].Note.TieStop || Pitch(3.9) == 74);
        Assert.Equal(76, Pitch(4));
        Assert.Equal(79, Pitch(7.99));
        Assert.Equal(-1, SheetMusic.NoteAt(layout, 8));
        Assert.Equal(-1, SheetMusic.NoteAt(layout, -0.1));

        for (int i = 0; i < layout.Notes.Count; i++)
        {
            var placed = layout.Notes[i];
            double start = SheetMusic.BeatOf(layout, i);
            Assert.Equal(i, SheetMusic.NoteAt(layout, start));
            Assert.Equal(i, SheetMusic.NoteAt(layout, start + placed.Note.Length / 2.0 / ScoreLayout.Ticks));
            float y = layout.HeaderHeight + placed.System * layout.SystemHeight + (SheetMusic.AboveStaff + 2) * layout.Space;
            Assert.Equal(i, SheetMusic.NoteAtPoint(layout, new PointF(placed.X + 0.66f * layout.Space, y)));
        }
        // The clef, the title and the space under the last line hold no note.
        Assert.Equal(-1, SheetMusic.NoteAtPoint(layout, new PointF(3 * layout.Space, layout.HeaderHeight + 9 * layout.Space)));
        Assert.Equal(-1, SheetMusic.NoteAtPoint(layout, new PointF(400, 2)));
        Assert.Equal(-1, SheetMusic.NoteAtPoint(layout, new PointF(400, layout.Height + 50)));
    }

    [Fact]
    public void TheNoteBeingHeard_IsMarkedOnScreenOnly()
    {
        var melody = Tune(100, ("E", 4, 1), ("B", 4, 1), ("F", 5, 1), ("A", 5, 1));
        var layout = SheetMusic.Arrange(melody, 600, 9);
        int Green(int highlight, out int left, out int right)
        {
            using var bitmap = new Bitmap(600, (int)Math.Ceiling(layout.Height));
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.White);
                SheetMusic.Draw(graphics, layout, "Mark", true, PointF.Empty, 0, layout.Systems.Count, true, highlight);
            }
            int count = 0;
            left = int.MaxValue;
            right = -1;
            for (int y = 0; y < bitmap.Height; y++)
            {
                for (int x = 0; x < bitmap.Width; x++)
                {
                    var pixel = bitmap.GetPixel(x, y);
                    if (pixel.G - pixel.R <= 25) continue;
                    count++;
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                }
            }
            return count;
        }

        Assert.Equal(0, Green(-1, out _, out _));
        Assert.True(Green(2, out int from, out int to) > 500);
        float head = layout.Notes[2].X;
        Assert.InRange(head, from, to);
        Assert.True(to - from < 4 * layout.Space, $"{to - from} px wide");

        // Pictures and prints never carry the mark.
        var pages = SheetMusic.RenderPages(melody, "Mark", names: true);
        try
        {
            var page = pages[0];
            for (int y = 0; y < page.Height; y += 3)
                for (int x = 0; x < page.Width; x += 3)
                    Assert.True(page.GetPixel(x, y).G - page.GetPixel(x, y).R <= 25);
        }
        finally
        {
            DisposeAll(pages);
        }
    }

    [Fact]
    public void FreeDivisionsOfABeat_ShowHowManyNotesShareIt()
    {
        string Runs(Melody melody) => string.Join(" | ", ScoreLayout.Bars(melody).Select(bar =>
            string.Join(" ", SheetMusic.TupletRuns(bar).Select(run => $"{run.From}-{run.To}:{run.Count}"))));
        double seventh = 1 / 7.0, third = 1 / 3.0;

        Assert.Equal("0-6:7", Runs(Tune(90, [.. Enumerable.Repeat(("C", 5, seventh), 7), ("D", 5, 3)])));
        // Written as notation does: seven 16ths in the time of four, as in the MusicXML export.
        var septuplet = ScoreLayout.Bars(Tune(90, [.. Enumerable.Repeat(("C", 5, seventh), 7), ("D", 5, 3)]))[0];
        Assert.All(septuplet.Take(7), piece => Assert.Equal(("16th", 7, 4), (piece.Type, piece.Tuplet, piece.Normal)));
        Assert.Equal("0-2:3", Runs(Tune(90, ("C", 5, third), ("D", 5, third), ("E", 5, third), ("F", 5, 3))));
        Assert.Equal("", Runs(Tune(90, ("C", 5, 0.5), ("D", 5, 0.5), ("E", 5, 0.25), ("F", 5, 0.75), ("G", 5, 2))));
        // A single note of a free length gets no number.
        Assert.Equal("", Runs(Tune(90, ("C", 5, 0.3), ("D", 5, 3.7))));
    }

    [Fact]
    public void Printing_FillsEachPageInsideTheMargins_AndStartsOverForEachPrint()
    {
        // Only laid out against the PDF writer and never sent: the preview keeps the pages in memory.
        const string writer = "Microsoft Print to PDF";
        if (!PrinterSettings.InstalledPrinters.Cast<string>().Contains(writer)) return;
        var melody = Scale(60);
        using var document = new PrintDocument();
        document.PrinterSettings.PrinterName = writer;
        SheetMusic.Prepare(document, melody, "Long tune", names: true);
        var areas = new List<Rectangle>();
        document.PrintPage += (_, e) => areas.Add(e.MarginBounds);

        int Print()
        {
            var preview = new PreviewPrintController();
            document.PrintController = preview;
            document.Print();
            var pages = preview.GetPreviewPageInfo();
            foreach (var page in pages) page.Image.Dispose();
            return pages.Length;
        }

        int first = Print();
        var area = areas[0];
        var layout = SheetMusic.Arrange(melody, area.Width, area.Width / SheetMusic.SpacesPerLine);
        int onFirst = (int)((area.Height - layout.HeaderHeight) / layout.SystemHeight), perPage = (int)(area.Height / layout.SystemHeight);
        int expected = 1 + (int)Math.Ceiling(Math.Max(0, layout.Systems.Count - onFirst) / (double)perPage);
        Assert.True(first >= 2, $"{first} page(s)");
        Assert.Equal(expected, first);
        Assert.Equal(first, Print());
    }

    [Fact]
    public void TheWindowOffersListening_AndScrollsToTheLineBeingHeard() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        using var dialog = form.BuildSheetMusicDialog(Scale(40), "Long tune");
        dialog.StartPosition = FormStartPosition.Manual;
        dialog.Location = new Point(-32000, -32000);
        dialog.ShowInTaskbar = false;
        dialog.ClientSize = new Size(700, 420);
        dialog.Show();
        Application.DoEvents();

        var paper = dialog.Controls.OfType<Panel>().Single(panel => panel.Controls.OfType<SheetMusicView>().Any());
        var view = paper.Controls.OfType<SheetMusicView>().Single();
        var listen = dialog.Controls.OfType<Panel>().SelectMany(panel => panel.Controls.OfType<DarkButton>()).First();
        Assert.Equal("▶  Listen", listen.Text);

        // Without a sound card in the tests Listen does not start, and nothing is marked.
        listen.PerformClick();
        Assert.Equal(("▶  Listen", -1), (listen.Text, view.Highlight));

        int last = view.Arrangement!.Notes.Count - 1;
        Assert.Equal(last, view.Follow(view.BeatOf(last)));
        Assert.Equal(0, paper.AutoScrollPosition.Y);
        MainForm.KeepInView(paper, view, last);
        var line = view.LineBounds(last);
        int top = -paper.AutoScrollPosition.Y;
        Assert.True(top > 0);
        Assert.InRange(line.Top, top, top + paper.ClientSize.Height - line.Height);

        // Back at the start, the first line comes into view again; past the end the mark goes.
        Assert.Equal(0, view.Follow(0));
        MainForm.KeepInView(paper, view, 0);
        Assert.True(-paper.AutoScrollPosition.Y <= view.LineBounds(0).Top);
        Assert.Equal(-1, view.Follow(1000));
        dialog.Close();
    });

    /// <summary>The sheet music window for a short tune, as the translation test walks it.</summary>
    internal static Form Example(MainForm form) =>
        form.BuildSheetMusicDialog(Tune(96, ("C", 5, 0.5), ("D", 5, 0.5), ("E", 5, 1), ("G", 5, 2), ("C", 6, 4)), "Prova M1");

    [Fact]
    public void Studio_OffersSheetMusic_AndTheWindowFollowsItsWidth() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        Assert.Contains("Sheet music…", form.BuildExportMenu().Items.OfType<ToolStripMenuItem>().Select(item => item.Text));

        using (var dialog = Example(form))
        {
            var view = dialog.Controls.OfType<Panel>().SelectMany(panel => panel.Controls.OfType<SheetMusicView>()).Single();
            var names = dialog.Controls.OfType<Panel>().SelectMany(panel => panel.Controls.OfType<CheckBox>()).Single();
            Assert.Equal(FormBorderStyle.Sizable, dialog.FormBorderStyle);
            Assert.True(names.Checked && view.ShowNames);
            var bar = names.Parent!;
            var buttons = bar.Controls.OfType<DarkButton>().ToList();
            Assert.Equal(new[] { "▶  Listen", "Close", "Print…", "Save as…" }.Order(), buttons.Select(button => button.Text).Order());
            var listen = buttons.Single(button => button.Text == "▶  Listen");
            Assert.True(listen.Right < names.Left);
            buttons.Remove(listen);
            Assert.All(buttons, button => Assert.True(button.Left > names.Right && button.Right <= bar.ClientSize.Width - 8, button.Text));
            Assert.Equal("Prova M1", view.Heading);
            var wide = view.Arrangement!;
            Assert.Equal(view.Width, wide.Width, 0.5f);
            Assert.Equal((int)Math.Ceiling(wide.Height), view.Height);

            dialog.ClientSize = new Size(600, 400);
            Assert.All(buttons, button => Assert.True(button.Right <= bar.ClientSize.Width - 8, button.Text));
            var narrow = view.Arrangement!;
            Assert.Equal(view.Width, narrow.Width, 0.5f);
            Assert.True(narrow.Width < wide.Width);
            Assert.True(narrow.Systems.Count >= wide.Systems.Count);

            names.Checked = false;
            Assert.False(view.ShowNames);
        }

        // The choice holds for the next window of this session.
        using var again = Example(form);
        Assert.False(again.Controls.OfType<Panel>().SelectMany(panel => panel.Controls.OfType<CheckBox>()).Single().Checked);
    });
}
