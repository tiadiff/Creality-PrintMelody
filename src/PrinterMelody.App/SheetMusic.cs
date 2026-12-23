using System.Drawing.Imaging;
using System.Drawing.Printing;
using PrinterMelody.Core;

namespace PrinterMelody.App;

/// <summary>A written note or rest of the sheet: its bar, its line of music and where its head starts.</summary>
internal sealed record SheetNote(ScoreNote Note, int Bar, int System, float X, int Step);

/// <summary>One line of music: its bars with their edges, and the range of its notes in the layout.</summary>
internal sealed record SheetSystem(int FirstBar, int BarCount, int FirstNote, int NoteCount, float MusicLeft, float[] BarStarts, float[] BarEnds)
{
    public float Right => BarEnds[^1];
}

/// <summary>The score cut into lines of music for one width; every size follows the staff space.</summary>
internal sealed record SheetLayout(List<List<ScoreNote>> Bars, List<SheetSystem> Systems, List<SheetNote> Notes, float Space, float Width, int Bpm,
    ScoreTime Time, int Key)
{
    public float HeaderHeight => 6.5f * Space;
    public float SystemHeight => SheetMusic.SystemSpaces * Space;
    public float Height => HeaderHeight + Systems.Count * SystemHeight + Space;
}

/// <summary>
/// The slot as sheet music on a treble staff in its time signature, with its pickup bar, drawn from the same bars as
/// the MusicXML export: beams by beat (by dotted beat in 6/8),
/// flags, rests, dots, accidentals, ledger lines, ties (also across lines), tuplet numbers and brackets, and the
/// note names under the staff. Sizes follow the staff space, so screen, image and printer share one drawing.
/// </summary>
internal static partial class SheetMusic
{
    public const float AboveStaff = 7.5f, StaffSpaces = 4f, BelowStaff = 5.5f;
    public const float SystemSpaces = AboveStaff + StaffSpaces + BelowStaff;

    /// <summary>Staff spaces across a printed line: about 1.8 mm on A4, the size of a printed part.</summary>
    public const float SpacesPerLine = 92f;

    private const float Margin = 2f, ClefSpaces = 3.6f, TimeSpaces = 2.6f, BarLead = 1.4f, BarTail = 0.6f, AccidentalSpaces = 1.2f,
        FlagSpaces = 1f, KeySpacing = 1f;

    // Where the sharps (F C G D A E B) and the flats (B E A D G C F) of a key signature sit on the treble staff, in half
    // spaces above the middle line.
    private static readonly int[] SharpSteps = [4, 1, 5, 2, -1, 3, 0], FlatSteps = [0, 3, -1, 2, -2, 1, -3];
    private const string Clef = "\U0001D11E", QuarterRest = "\U0001D13D", EighthRest = "\U0001D13E", SixteenthRest = "\U0001D13F",
        ThirtySecondRest = "\U0001D140", SharpSign = "\u266F", FlatSign = "\u266D", NaturalSign = "\u266E",
        QuarterNote = "\u2669";

    /// <summary>Cuts the melody into lines of whole bars; full lines are stretched to the width, the last one only when nearly full.</summary>
    public static SheetLayout Arrange(Melody melody, float width, float space)
    {
        var bars = ScoreLayout.Bars(melody);
        var time = ScoreTime.Of(melody);
        int key = ScoreLayout.Key(melody);
        int group = time.Signature.GroupTicks;
        var systems = new List<SheetSystem>();
        var notes = new List<SheetNote>();
        float left = Margin * space, right = width - Margin * space;
        int bar = 0;
        while (bar < bars.Count)
        {
            bool first = systems.Count == 0;
            float musicLeft = left + (ClefSpaces + KeyWidth(key) + (first ? TimeWidth(time.Signature) : 0)) * space;
            float available = Math.Max(right - musicLeft, 10 * space);
            int count = 0;
            float total = 0;
            while (bar + count < bars.Count && (count == 0 || total + Natural(bars[bar + count], group) * space <= available))
            {
                total += Natural(bars[bar + count], group) * space;
                count++;
            }
            bool last = bar + count >= bars.Count;
            float stretch = !last || total > 0.75f * available || total > available ? available / total : 1f;

            var starts = new float[count];
            var ends = new float[count];
            int firstNote = notes.Count;
            float x = musicLeft;
            for (int i = 0; i < count; i++)
            {
                var written = bars[bar + i];
                float barWidth = Natural(written, group) * space * stretch;
                starts[i] = x;
                ends[i] = x + barWidth;
                if (written.Count == 1 && written[0].WholeBar)
                {
                    notes.Add(new SheetNote(written[0], bar + i, systems.Count, x + barWidth / 2 - 0.66f * space, 0));
                }
                else
                {
                    var widths = Widths(written, group);
                    float position = x + BarLead * space * stretch;
                    for (int n = 0; n < written.Count; n++)
                    {
                        var note = written[n];
                        float accidental = note.Accidental != null ? AccidentalSpaces * space : 0;
                        int step = note.Pitch is int pitch ? ScoreLayout.Step(pitch, note.Alter) : 0;
                        notes.Add(new SheetNote(note, bar + i, systems.Count, position + accidental, step));
                        // An accidental keeps its room; the rest of the note's room stretches with the line.
                        position += accidental + (widths[n] * space - accidental) * stretch;
                    }
                }
                x = ends[i];
            }
            systems.Add(new SheetSystem(bar, count, firstNote, notes.Count - firstNote, musicLeft, starts, ends));
            bar += count;
        }
        return new SheetLayout(bars, systems, notes, space, width, melody.Bpm, time, key);
    }

    /// <summary>The room of the key signature after the clef, in staff spaces: none in C major or A minor.</summary>
    public static float KeyWidth(int key) => key == 0 ? 0 : Math.Abs(key) * KeySpacing + 0.5f;

    /// <summary>The room of the time signature after the clef, in staff spaces: more for numbers of two digits, as 12/8.</summary>
    private static float TimeWidth(TimeSignature signature) => Math.Max(signature.Beats, signature.BeatType) >= 10 ? 3.6f : TimeSpaces;

    /// <summary>The unstretched width of a bar, in staff spaces.</summary>
    private static float Natural(List<ScoreNote> bar, int group) =>
        bar.Count == 1 && bar[0].WholeBar ? 7f : BarLead + Widths(bar, group).Sum() + BarTail;

    /// <summary>
    /// The room of each note in staff spaces: longer values take more, but not in proportion, as in printed music;
    /// an accidental, dots and the flag of a note outside a beam add theirs.
    /// </summary>
    private static float[] Widths(List<ScoreNote> bar, int groupTicks)
    {
        var beamed = BeamGroups(bar, groupTicks).SelectMany(group => group).ToHashSet();
        var widths = new float[bar.Count];
        for (int i = 0; i < bar.Count; i++)
        {
            var note = bar[i];
            widths[i] = 1.6f + 1.9f * MathF.Sqrt(note.Length / (float)ScoreLayout.Ticks)
                + (note.Accidental != null ? AccidentalSpaces : 0) + note.Dots * 0.6f
                + (!note.IsRest && note.Beams > 0 && !beamed.Contains(i) ? FlagSpaces : 0);
        }
        return widths;
    }

    /// <summary>Ledger lines a note needs, as staff steps: above the top line from A5, below the bottom one from C4.</summary>
    public static IEnumerable<int> Ledgers(int step)
    {
        for (int line = 6; line <= step; line += 2) yield return line;
        for (int line = -6; line >= step; line -= 2) yield return line;
    }

    /// <summary>Stems point away from the note farthest from the middle line; a note on the line takes a stem down.</summary>
    public static bool StemUp(IEnumerable<int> steps)
    {
        var list = steps.ToList();
        return list.Min() + list.Max() < 0;
    }

    /// <summary>
    /// Notes under a tuplet number: triplets, quintuplets and the free divisions of a beat (such as seven in it),
    /// as the score marks them, with how many notes share the time.
    /// </summary>
    public static IEnumerable<(int From, int To, int Count)> TupletRuns(IReadOnlyList<ScoreNote> bar)
    {
        for (int i = 0; i < bar.Count; i++)
        {
            if (!bar[i].TupletStart) continue;
            int end = i;
            while (end < bar.Count - 1 && !bar[end].TupletStop) end++;
            yield return (i, end, bar[i].Tuplet);
            i = end;
        }
    }

    /// <summary>
    /// Notes of a bar beamed together: eighths and shorter that follow each other within one beat, or within one
    /// dotted beat of compound time such as 6/8, whose span the group gives.
    /// </summary>
    public static List<List<int>> BeamGroups(IReadOnlyList<ScoreNote> bar, int groupTicks = ScoreLayout.Ticks)
    {
        var groups = new List<List<int>>();
        List<int>? current = null;
        int beat = -1;
        void Close()
        {
            if (current is { Count: >= 2 }) groups.Add(current);
            current = null;
        }
        for (int i = 0; i < bar.Count; i++)
        {
            var note = bar[i];
            if (note.IsRest || note.Beams == 0)
            {
                Close();
                continue;
            }
            int noteBeat = note.Start / groupTicks;
            if (current != null && noteBeat == beat) current.Add(i);
            else
            {
                Close();
                current = [i];
                beat = noteBeat;
            }
        }
        Close();
        return groups;
    }

    /// <summary>Draws the title (when asked) and the given lines of music, from the top left of the area.</summary>
    /// <param name="highlight">A note or rest to mark as the one being heard, or -1.</param>
    public static void Draw(Graphics graphics, SheetLayout layout, string heading, bool names, PointF origin, int firstSystem, int count, bool header,
        int highlight = -1)
    {
        using var canvas = new GdiCanvas(graphics);
        Draw(canvas, layout, heading, names, origin, firstSystem, count, header, highlight);
    }

    private static void Draw(SheetCanvas canvas, SheetLayout layout, string heading, bool names, PointF origin, int firstSystem, int count,
        bool header, int highlight)
    {
        using var painter = new Painter(canvas, layout, names, highlight);
        float top = origin.Y;
        if (header)
        {
            painter.Header(heading, origin.X, top);
            top += layout.HeaderHeight;
        }
        for (int i = firstSystem; i < Math.Min(layout.Systems.Count, firstSystem + count); i++)
            painter.DrawSystem(i, origin.X, top + (i - firstSystem) * layout.SystemHeight);
    }

    /// <summary>Draws one page from the given line on and returns the first line left for the next page.</summary>
    public static int DrawPage(Graphics graphics, SheetLayout layout, string heading, bool names, RectangleF area, int first)
    {
        using var canvas = new GdiCanvas(graphics);
        return DrawPage(canvas, layout, heading, names, area, first);
    }

    private static int DrawPage(SheetCanvas canvas, SheetLayout layout, string heading, bool names, RectangleF area, int first)
    {
        bool header = first == 0;
        float top = area.Top + (header ? layout.HeaderHeight : 0);
        int fit = Math.Max(1, (int)((area.Bottom - top) / layout.SystemHeight));
        int count = Math.Min(fit, layout.Systems.Count - first);
        Draw(canvas, layout, heading, names, area.Location, first, count, header, highlight: -1);
        return first + Math.Max(count, 0);
    }

    /// <summary>A4 paper at a resolution, with its margins, in pixels: 1240 × 1754 and 110 at 150 dpi.</summary>
    public static (int Width, int Height, int Margin) A4(int dpi) =>
        ((int)Math.Round(210 / 25.4 * dpi), (int)Math.Round(297 / 25.4 * dpi), (int)Math.Round(110 / 150.0 * dpi));

    /// <summary>The score as A4 pages at 150 dpi, white with margins, as many as it needs.</summary>
    public static List<Bitmap> RenderPages(Melody melody, string heading, bool names, int width = 1240, int height = 1754, int margin = 110) =>
        Pages(melody, heading, names, width, height, margin, 150).ToList();

    /// <summary>
    /// The pages drawn one at a time, each the caller's to dispose, so a long score at print resolution never holds
    /// more than one. Every size follows the paper, so the lines break alike at any resolution.
    /// </summary>
    private static IEnumerable<Bitmap> Pages(Melody melody, string heading, bool names, int width, int height, int margin, int dpi)
    {
        var area = new RectangleF(margin, margin, width - 2 * margin, height - 2 * margin);
        var layout = Arrange(melody, area.Width, area.Width / SpacesPerLine);
        int next = 0;
        do
        {
            // Premultiplied pixels are what GDI+ draws on, so reading them back costs no conversion.
            var page = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            page.SetResolution(dpi, dpi);
            using (var graphics = Graphics.FromImage(page))
            {
                graphics.Clear(Color.White);
                next = DrawPage(graphics, layout, heading, names, area, next);
            }
            yield return page;
        }
        while (next < layout.Systems.Count);
    }

    /// <summary>
    /// Lays the score out for a print: the lines take the printable width inside the margins of the chosen paper,
    /// with as many pages as they need and the title on the first one. Each print starts again from the first line.
    /// </summary>
    public static void Prepare(PrintDocument document, Melody melody, string heading, bool names)
    {
        SheetLayout? layout = null;
        int next = 0;
        document.BeginPrint += (_, _) =>
        {
            layout = null;
            next = 0;
        };
        document.PrintPage += (_, e) =>
        {
            var area = (RectangleF)e.MarginBounds;
            layout ??= Arrange(melody, area.Width, area.Width / SpacesPerLine);
            next = DrawPage(e.Graphics!, layout, heading, names, area, next);
            e.HasMorePages = next < layout.Systems.Count;
        };
    }

    /// <summary>Where a written note or rest starts, in beats of the melody.</summary>
    public static double BeatOf(SheetLayout layout, int index) => Start(layout, index) / (double)ScoreLayout.Ticks;

    private static long Start(SheetLayout layout, int index)
    {
        int bar = layout.Notes[index].Bar;
        return layout.Time.BarStart(bar) + layout.Notes[index].Note.Start - layout.Time.Lead(bar);
    }

    /// <summary>The written note or rest sounding at a beat of the melody, or -1 before the start and after the end.</summary>
    public static int NoteAt(SheetLayout layout, double beat)
    {
        if (beat < 0 || layout.Notes.Count == 0) return -1;
        long tick = (long)Math.Floor(beat * ScoreLayout.Ticks + 1e-6);
        int low = 0, high = layout.Notes.Count - 1, found = -1;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            if (Start(layout, middle) <= tick)
            {
                found = middle;
                low = middle + 1;
            }
            else high = middle - 1;
        }
        return found >= 0 && tick < Start(layout, found) + layout.Notes[found].Note.Length ? found : -1;
    }

    /// <summary>The note or rest under a point: the nearest head on the line pointed at, or -1 outside the music.</summary>
    public static int NoteAtPoint(SheetLayout layout, PointF point)
    {
        if (point.Y < layout.HeaderHeight) return -1;
        int index = (int)((point.Y - layout.HeaderHeight) / layout.SystemHeight);
        if (index >= layout.Systems.Count) return -1;
        var system = layout.Systems[index];
        if (point.X < system.MusicLeft || point.X > system.Right + layout.Space) return -1;
        int best = -1;
        float distance = float.MaxValue;
        for (int k = system.FirstNote; k < system.FirstNote + system.NoteCount; k++)
        {
            float gap = Math.Abs(layout.Notes[k].X + 0.66f * layout.Space - point.X);
            if (gap < distance)
            {
                distance = gap;
                best = k;
            }
        }
        return best;
    }

    /// <summary>Saves the pages as PNG at 150 dpi: the chosen name, then name-2, name-3… Returns how many were written.</summary>
    public static int SavePages(Melody melody, string heading, bool names, string path)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!, stem = Path.GetFileNameWithoutExtension(path);
        var (width, height, margin) = A4(150);
        int count = 0;
        foreach (var page in Pages(melody, heading, names, width, height, margin, 150))
        {
            using (page)
            {
                string target = count == 0 ? path : Path.Combine(folder, $"{stem}-{count + 1}.png");
                using var stream = File.Create(target);
                page.Save(stream, ImageFormat.Png);
            }
            count++;
        }
        return count;
    }

    /// <summary>
    /// Saves the score as one PDF of A4 pages in vector form, titled with the heading: laid out as the 150 dpi
    /// pictures, sharp at any zoom, with text that can be selected and searched. A file is replaced only once the
    /// whole PDF is written. Returns how many pages it has.
    /// </summary>
    public static int SavePdf(Melody melody, string heading, bool names, string path)
    {
        var (width, height, margin) = A4(150);
        var area = new RectangleF(margin, margin, width - 2 * margin, height - 2 * margin);
        var layout = Arrange(melody, area.Width, area.Width / SpacesPerLine);
        string target = Path.GetFullPath(path);
        string temp = Path.Combine(Path.GetDirectoryName(target)!, Path.GetRandomFileName());
        try
        {
            int pages;
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var pdf = new PdfPages(file);
                var shapes = new PdfShapes(pdf);
                int next = 0;
                do
                {
                    // A pixel of the 150 dpi page is 72/150 of a point.
                    using var canvas = new PdfCanvas(72f / 150, (float)pdf.Height, shapes);
                    next = DrawPage(canvas, layout, heading, names, area, next);
                    pdf.AddPage(canvas.Content(), canvas.Forms);
                }
                while (next < layout.Systems.Count);
                pdf.Finish(heading, DateTime.Now);
                pages = pdf.PageCount;
            }
            File.Move(temp, target, overwrite: true);
            return pages;
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
