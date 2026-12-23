using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using PrinterMelody.Core;

namespace PrinterMelody.App;

internal static partial class SheetMusic
{
    /// <summary>Draws in the coordinates of one line of music: x from the left of the layout, y from the top of the line.</summary>
    private sealed class Painter : IDisposable
    {
        private readonly SheetCanvas _g;
        private readonly SheetLayout _layout;
        private readonly bool _names;
        private readonly float _s;
        private readonly FontFamily _symbols;
        private readonly FontFamily _text;
        private readonly Font _title, _tempo, _small, _noteNames, _tuplet;
        private readonly Pen _line, _thin, _stem, _ledger, _tie, _thick;
        private readonly Dictionary<string, GraphicsPath> _glyphs = new();
        private readonly int _highlight;
        private float _namesTop;

        public Painter(SheetCanvas canvas, SheetLayout layout, bool names, int highlight)
        {
            _g = canvas;
            _layout = layout;
            _names = names;
            _highlight = highlight;
            _s = layout.Space;
            _symbols = Family("Segoe UI Symbol");
            _text = Family("Segoe UI");
            _title = new Font(_text, 1.9f * _s, FontStyle.Bold, GraphicsUnit.World);
            _tempo = new Font(_text, 1.45f * _s, FontStyle.Bold, GraphicsUnit.World);
            _small = new Font(_text, 1.05f * _s, FontStyle.Italic, GraphicsUnit.World);
            _noteNames = new Font(_text, 1.15f * _s, FontStyle.Regular, GraphicsUnit.World);
            _tuplet = new Font(_text, 1.25f * _s, FontStyle.Bold | FontStyle.Italic, GraphicsUnit.World);
            _line = new Pen(Color.Black, 0.1f * _s);
            _thin = new Pen(Color.Black, 0.12f * _s);
            _stem = new Pen(Color.Black, 0.12f * _s);
            _ledger = new Pen(Color.Black, 0.16f * _s);
            _tie = new Pen(Color.Black, 0.16f * _s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            _thick = new Pen(Color.Black, 0.5f * _s);
        }

        private static FontFamily Family(string name)
        {
            try
            {
                return new FontFamily(name);
            }
            catch (ArgumentException)
            {
                return new FontFamily(GenericFontFamilies.SansSerif);
            }
        }

        public void Dispose()
        {
            foreach (var path in _glyphs.Values) path.Dispose();
            foreach (IDisposable item in new IDisposable[] { _title, _tempo, _small, _noteNames, _tuplet, _line, _thin, _stem, _ledger, _tie, _thick, _symbols, _text })
                item.Dispose();
        }

        private float StaffTop => AboveStaff * _s;

        private float Y(float step) => StaffTop + 2 * _s - step * _s / 2;

        public void Header(string heading, float left, float top)
        {
            using var centre = new StringFormat { Alignment = StringAlignment.Center };
            _g.DrawString(heading, _title, Brushes.Black, new RectangleF(left, top + 1.2f * _s, _layout.Width, 3 * _s), centre);
        }

        public void DrawSystem(int index, float left, float top)
        {
            var state = _g.Save();
            _g.TranslateTransform(left, top);
            try
            {
                var system = _layout.Systems[index];
                float staffLeft = Margin * _s;
                if (_names) _namesTop = NamesTop(system);
                if (_highlight >= system.FirstNote && _highlight < system.FirstNote + system.NoteCount) Mark(_layout.Notes[_highlight]);
                for (int line = 0; line < 5; line++) _g.DrawLine(_line, staffLeft, StaffTop + line * _s, system.Right, StaffTop + line * _s);
                Glyph(Clef, staffLeft + 1.55f * _s, StaffTop + 2.15f * _s, 7.05f * _s);
                KeySignature(staffLeft + ClefSpaces * _s);
                if (index == 0)
                {
                    var signature = _layout.Time.Signature;
                    float digits = staffLeft + (ClefSpaces + KeyWidth(_layout.Key) + 1.1f + (TimeWidth(signature) - TimeSpaces) / 2) * _s;
                    Digit(signature.Beats.ToString(CultureInfo.InvariantCulture), digits, Y(2), 2.05f * _s);
                    Digit(signature.BeatType.ToString(CultureInfo.InvariantCulture), digits, Y(-2), 2.05f * _s);
                    Tempo(staffLeft + 0.6f * _s, StaffTop - 4.2f * _s);
                }
                else
                {
                    _g.DrawString(_layout.Time.Number(system.FirstBar).ToString(CultureInfo.InvariantCulture), _small, Brushes.Black,
                        staffLeft - 0.2f * _s, StaffTop - 2.3f * _s);
                }

                for (int i = 0; i < system.BarCount; i++)
                {
                    bool final = system.FirstBar + i == _layout.Bars.Count - 1;
                    float end = system.BarEnds[i];
                    if (final)
                    {
                        _g.DrawLine(_thin, end - 0.75f * _s, StaffTop, end - 0.75f * _s, StaffTop + 4 * _s);
                        _g.FillRectangle(Brushes.Black, end - 0.5f * _s, StaffTop, 0.5f * _s, 4 * _s);
                    }
                    else _g.DrawLine(_thin, end, StaffTop, end, StaffTop + 4 * _s);
                }

                var up = new Dictionary<int, bool>();
                for (int bar = system.FirstBar; bar < system.FirstBar + system.BarCount; bar++) DrawBar(system, bar, up);
                Ties(index, system, up);
            }
            finally
            {
                _g.Restore(state);
            }
        }

        /// <summary>A soft band behind the note being heard, from above the staff down to its name.</summary>
        private void Mark(SheetNote placed)
        {
            var note = placed.Note;
            float left = placed.X - (note.Accidental != null ? AccidentalSpaces + 0.3f : 0.6f) * _s;
            float right = placed.X + (1.9f + note.Dots * 0.5f) * _s;
            float top = StaffTop - 2.5f * _s, bottom = _names ? _namesTop + 1.9f * _s : StaffTop + 6.5f * _s;
            using var band = new SolidBrush(Color.FromArgb(64, Theme.Accent));
            _g.FillRectangle(band, left, top, right - left, bottom - top);
        }

        private void Tempo(float x, float y)
        {
            Glyph(QuarterNote, x + 0.45f * _s, y, 2.3f * _s);
            string text = "= " + _layout.Bpm.ToString(CultureInfo.InvariantCulture);
            _g.DrawString(text, _tempo, Brushes.Black, x + 1.1f * _s, y - 1.05f * _s);
        }

        private void DrawBar(SheetSystem system, int bar, Dictionary<int, bool> up)
        {
            int first = FirstNoteOf(system, bar);
            if (first < 0) return;
            var written = _layout.Bars[bar];
            int count = Math.Min(written.Count, system.FirstNote + system.NoteCount - first);
            var beamed = Beams(first, written);

            for (int i = 0; i < count; i++)
            {
                var placed = _layout.Notes[first + i];
                var note = placed.Note;
                if (note.IsRest)
                {
                    Rest(placed);
                    continue;
                }
                bool stemsUp = beamed.TryGetValue(i, out var beam) ? beam.Up : StemUp([placed.Step]);
                up[first + i] = stemsUp;
                Note(placed, stemsUp, beamed.ContainsKey(i) ? beam.BeamY : null);
            }
            foreach (var group in beamed.Values.Select(beam => beam.Group).Distinct())
                Beam(first, group, beamed[group[0]].Up, beamed[group[0]].BeamY);
            Tuplets(first, written, beamed);
        }

        private int FirstNoteOf(SheetSystem system, int bar)
        {
            for (int k = system.FirstNote; k < system.FirstNote + system.NoteCount; k++)
                if (_layout.Notes[k].Bar == bar) return k;
            return -1;
        }

        /// <summary>For each beamed note of a bar: its group, the direction of the stems and the height of the outer beam.</summary>
        private Dictionary<int, (List<int> Group, bool Up, float BeamY)> Beams(int first, List<ScoreNote> written)
        {
            var beamed = new Dictionary<int, (List<int> Group, bool Up, float BeamY)>();
            foreach (var group in BeamGroups(written, _layout.Time.Signature.GroupTicks))
            {
                bool stemsUp = StemUp(group.Select(i => _layout.Notes[first + i].Step));
                // Stems grow with the number of beams, so the innermost one keeps clear of the heads.
                float length = (3.25f + Math.Max(0, group.Max(i => written[i].Beams) - 2) * 0.75f) * _s;
                float beam;
                if (stemsUp) beam = Math.Min(group.Min(i => Y(_layout.Notes[first + i].Step)) - length, Y(0));
                else
                {
                    // A group reaching under the staff keeps its beam close to the lowest head, so the names stay clear.
                    float lowest = group.Max(i => Y(_layout.Notes[first + i].Step));
                    float closest = lowest + (1.75f + group.Max(i => written[i].Beams) * 0.5f) * _s;
                    beam = Math.Min(Math.Max(lowest + length, Y(0)), Math.Max(closest, StaffTop + 6.75f * _s));
                }
                foreach (int i in group) beamed[i] = (group, stemsUp, beam);
            }
            return beamed;
        }

        /// <summary>The end of the stem of a note outside a beam: three and a half spaces, more for each extra flag, at least to the middle line.</summary>
        private float StemTip(float y, bool stemsUp, int flags)
        {
            float length = (3.5f + Math.Max(0, flags - 1) * 0.6f) * _s;
            return stemsUp ? Math.Min(y - length, Y(0)) : Math.Max(y + length, Y(0));
        }

        /// <summary>Where the names of a line go: under the staff, lower when stems, beams or ties reach below it.</summary>
        private float NamesTop(SheetSystem system)
        {
            float lowest = StaffTop + 4 * _s;
            for (int bar = system.FirstBar; bar < system.FirstBar + system.BarCount; bar++)
            {
                int first = FirstNoteOf(system, bar);
                if (first < 0) continue;
                var written = _layout.Bars[bar];
                var beamed = Beams(first, written);
                for (int i = 0; i < Math.Min(written.Count, system.FirstNote + system.NoteCount - first); i++)
                {
                    var placed = _layout.Notes[first + i];
                    if (placed.Note.IsRest) continue;
                    float y = Y(placed.Step);
                    lowest = Math.Max(lowest, y + 0.5f * _s);
                    bool inBeam = beamed.TryGetValue(i, out var beam);
                    bool stemsUp = inBeam ? beam.Up : StemUp([placed.Step]);
                    if (!stemsUp && placed.Note.Type != "whole")
                        lowest = Math.Max(lowest, inBeam ? beam.BeamY + 0.3f * _s : StemTip(y, false, placed.Note.Beams));
                    if (stemsUp && (placed.Note.TieStart || placed.Note.TieStop)) lowest = Math.Max(lowest, y + 1.5f * _s);
                }
            }
            return Math.Min(Math.Max(StaffTop + 6.2f * _s, lowest + 0.7f * _s), StaffTop + 8f * _s);
        }

        /// <summary>The sharps or flats of the key, after the clef of every line, in their order and places on the staff.</summary>
        private void KeySignature(float left)
        {
            for (int i = 0; i < Math.Abs(_layout.Key); i++)
            {
                float x = left + (0.45f + i * KeySpacing) * _s;
                if (_layout.Key > 0) Glyph(SharpSign, x, Y(SharpSteps[i]), 2.65f * _s);
                else Glyph(FlatSign, x, Y(FlatSteps[i]) - 0.62f * _s, 2.35f * _s);
            }
        }

        private void Note(SheetNote placed, bool stemsUp, float? beamY)
        {
            var note = placed.Note;
            float x = placed.X, y = Y(placed.Step), centre = x + 0.66f * _s;
            foreach (int line in Ledgers(placed.Step)) _g.DrawLine(_ledger, x - 0.42f * _s, Y(line), x + 1.74f * _s, Y(line));
            switch (note.Accidental)
            {
                case "sharp":
                    Glyph(SharpSign, x - 0.78f * _s, y, 2.65f * _s);
                    break;
                case "flat":
                    // The bowl of a flat sits on the note's line or space; its stem rises above.
                    Glyph(FlatSign, x - 0.78f * _s, y - 0.62f * _s, 2.35f * _s);
                    break;
                case "natural":
                    Glyph(NaturalSign, x - 0.78f * _s, y, 2.75f * _s);
                    break;
            }
            Head(centre, y, note.Type);
            for (int dot = 0; dot < note.Dots; dot++)
            {
                float dotY = placed.Step % 2 == 0 ? y - 0.5f * _s : y;
                float dotX = x + 1.75f * _s + dot * 0.5f * _s;
                _g.FillEllipse(Brushes.Black, dotX - 0.18f * _s, dotY - 0.18f * _s, 0.36f * _s, 0.36f * _s);
            }
            if (_names && !note.TieStop && note.Pitch is int pitch)
            {
                using var centreText = new StringFormat { Alignment = StringAlignment.Center };
                _g.DrawString(NoteNaming.Written(pitch, note.Alter), _noteNames, Brushes.Black, new RectangleF(centre - 3 * _s, _namesTop, 6 * _s, 2 * _s), centreText);
            }
            if (note.Type == "whole") return;

            float stemX = stemsUp ? centre + 0.6f * _s : centre - 0.6f * _s;
            float tip = beamY ?? StemTip(y, stemsUp, note.Beams);
            _g.DrawLine(_stem, stemX, y + (stemsUp ? -0.2f : 0.2f) * _s, stemX, tip);
            if (beamY == null) Flags(stemX, tip, stemsUp, note.Beams);
        }

        private void Head(float x, float y, string type)
        {
            var state = _g.Save();
            _g.TranslateTransform(x, y);
            try
            {
                if (type == "whole")
                {
                    _g.FillEllipse(Brushes.Black, -0.82f * _s, -0.52f * _s, 1.64f * _s, 1.04f * _s);
                    _g.RotateTransform(55);
                    _g.FillEllipse(Brushes.White, -0.42f * _s, -0.26f * _s, 0.84f * _s, 0.52f * _s);
                    return;
                }
                _g.RotateTransform(-20);
                _g.FillEllipse(Brushes.Black, -0.66f * _s, -0.47f * _s, 1.32f * _s, 0.94f * _s);
                if (type == "half")
                {
                    _g.RotateTransform(-12);
                    _g.FillEllipse(Brushes.White, -0.52f * _s, -0.2f * _s, 1.04f * _s, 0.4f * _s);
                }
            }
            finally
            {
                _g.Restore(state);
            }
        }

        private void Flags(float x, float tip, bool stemsUp, int count)
        {
            float direction = stemsUp ? 1 : -1;
            for (int flag = 0; flag < count; flag++)
            {
                float y = tip + direction * flag * 0.8f * _s;
                using var path = new GraphicsPath();
                path.AddBezier(x, y, x + 0.1f * _s, y + direction * 0.95f * _s, x + 1.35f * _s, y + direction * 1.25f * _s, x + 0.95f * _s, y + direction * 2.7f * _s);
                path.AddBezier(x + 0.95f * _s, y + direction * 2.7f * _s, x + 1.1f * _s, y + direction * 1.6f * _s, x + 0.25f * _s, y + direction * 1.3f * _s, x, y + direction * 0.95f * _s);
                path.CloseFigure();
                _g.FillPath(Brushes.Black, path);
            }
        }

        private void Beam(int first, List<int> group, bool stemsUp, float beamY)
        {
            float thickness = 0.48f * _s, gap = 0.78f * _s * (stemsUp ? 1 : -1);
            float StemX(int i) => _layout.Notes[first + i].X + 0.66f * _s + (stemsUp ? 0.6f : -0.6f) * _s;
            int levels = group.Max(i => _layout.Notes[first + i].Note.Beams);
            for (int level = 1; level <= levels; level++)
            {
                float y = beamY + (level - 1) * gap;
                for (int k = 0; k < group.Count; k++)
                {
                    int i = group[k];
                    if (_layout.Notes[first + i].Note.Beams < level) continue;
                    bool next = k + 1 < group.Count && _layout.Notes[first + group[k + 1]].Note.Beams >= level;
                    bool previous = k > 0 && _layout.Notes[first + group[k - 1]].Note.Beams >= level;
                    if (next) BeamSegment(StemX(i), StemX(group[k + 1]), y, thickness);
                    else if (!previous)
                    {
                        // A shorter note alone at its level gets a stub towards its neighbour.
                        float x = StemX(i), stub = 1.1f * _s;
                        if (k > 0) BeamSegment(x - stub, x, y, thickness);
                        else BeamSegment(x, x + stub, y, thickness);
                    }
                }
            }
        }

        private void BeamSegment(float x1, float x2, float y, float thickness) =>
            _g.FillRectangle(Brushes.Black, x1 - 0.06f * _s, y - thickness / 2, x2 - x1 + 0.12f * _s, thickness);

        private void Rest(SheetNote placed)
        {
            var note = placed.Note;
            float x = placed.X, centre = x + 0.66f * _s;
            switch (note.Type)
            {
                case "whole":
                    _g.FillRectangle(Brushes.Black, centre - 0.62f * _s, Y(2), 1.24f * _s, 0.52f * _s);
                    break;
                case "half":
                    _g.FillRectangle(Brushes.Black, centre - 0.62f * _s, Y(0) - 0.52f * _s, 1.24f * _s, 0.52f * _s);
                    break;
                case "quarter":
                    Glyph(QuarterRest, centre, Y(0), 2.9f * _s);
                    break;
                case "eighth":
                    Glyph(EighthRest, centre, Y(0.4f), 1.9f * _s);
                    break;
                case "16th":
                    Glyph(SixteenthRest, centre, Y(-0.4f), 2.9f * _s);
                    break;
                default:
                    Glyph(ThirtySecondRest, centre, Y(0.1f), 3.9f * _s);
                    break;
            }
            for (int dot = 0; dot < note.Dots; dot++)
            {
                float dotX = x + 1.75f * _s + dot * 0.5f * _s;
                _g.FillEllipse(Brushes.Black, dotX - 0.18f * _s, Y(1) - 0.18f * _s, 0.36f * _s, 0.36f * _s);
            }
        }

/// <summary>A number over each tuplet; a bracket too when the notes are not under one beam.</summary>
        private void Tuplets(int first, List<ScoreNote> written, Dictionary<int, (List<int> Group, bool Up, float BeamY)> beamed)
        {
            foreach (var (from, to, count) in TupletRuns(written))
            {
                var run = Enumerable.Range(from, to - from + 1).ToList();
                bool oneBeam = beamed.TryGetValue(from, out var firstBeam)
                    && run.All(k => beamed.TryGetValue(k, out var b) && ReferenceEquals(b.Group, firstBeam.Group));
                float top = StaffTop - 1.2f * _s;
                foreach (int k in run)
                {
                    var placed = _layout.Notes[first + k];
                    if (placed.Note.IsRest) continue;
                    float head = Y(placed.Step) - 1.4f * _s;
                    if (beamed.TryGetValue(k, out var b) && b.Up) head = Math.Min(head, b.BeamY - 0.9f * _s);
                    else if (!beamed.ContainsKey(k) && StemUp([placed.Step])) head = Math.Min(head, Y(placed.Step) - 4.3f * _s);
                    top = Math.Min(top, head);
                }
                float left = _layout.Notes[first + from].X, right = _layout.Notes[first + to].X + 1.32f * _s;
                float middle = (left + right) / 2;
                string number = count.ToString(CultureInfo.InvariantCulture);
                using var centreText = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                _g.DrawString(number, _tuplet, Brushes.Black, middle, top, centreText);
                if (!oneBeam)
                {
                    float half = 0.7f * _s;
                    _g.DrawLines(_thin, [new PointF(left, top + 0.6f * _s), new PointF(left, top), new PointF(middle - half, top)]);
                    _g.DrawLines(_thin, [new PointF(middle + half, top), new PointF(right, top), new PointF(right, top + 0.6f * _s)]);
                }
            }
        }

        /// <summary>Ties curve away from the stems; one that crosses to the next line ends at the edge and starts again there.</summary>
        private void Ties(int index, SheetSystem system, Dictionary<int, bool> up)
        {
            for (int k = system.FirstNote; k < system.FirstNote + system.NoteCount; k++)
            {
                var placed = _layout.Notes[k];
                if (placed.Note.IsRest) continue;
                bool below = up.TryGetValue(k, out bool stemsUp) ? stemsUp : StemUp([placed.Step]);
                float y = Y(placed.Step) + (below ? 0.62f : -0.62f) * _s;
                if (placed.Note.TieStart)
                {
                    var next = k + 1 < _layout.Notes.Count ? _layout.Notes[k + 1] : null;
                    float to = next != null && next.System == index ? next.X + 0.1f * _s : system.Right + 0.4f * _s;
                    Arc(placed.X + 1.3f * _s, to, y, below);
                }
                if (placed.Note.TieStop && k > 0 && _layout.Notes[k - 1].System != index)
                    Arc(system.MusicLeft - 0.6f * _s, placed.X + 0.1f * _s, y, below);
            }
        }

        private void Arc(float from, float to, float y, bool below)
        {
            float length = to - from;
            if (length <= 0.2f * _s) return;
            float rise = Math.Min(1.1f * _s, 0.28f * length) * (below ? 1 : -1);
            _g.DrawBezier(_tie, from, y, from + length / 3, y + rise, to - length / 3, y + rise, to, y);
        }

        private void Digit(string digit, float x, float y, float height)
        {
            if (!_glyphs.TryGetValue("digit" + digit, out var path))
            {
                path = Normalised(digit, _text, FontStyle.Bold);
                _glyphs["digit" + digit] = path;
            }
            Fill(path, x, y, height);
        }

        private void Glyph(string glyph, float x, float y, float height)
        {
            if (!_glyphs.TryGetValue(glyph, out var path))
            {
                path = Normalised(glyph, _symbols, FontStyle.Regular);
                _glyphs[glyph] = path;
            }
            Fill(path, x, y, height);
        }

        private void Fill(GraphicsPath path, float x, float y, float height)
        {
            using var copy = (GraphicsPath)path.Clone();
            using var matrix = new Matrix();
            matrix.Translate(x, y);
            matrix.Scale(height, height);
            copy.Transform(matrix);
            _g.FillPath(Brushes.Black, copy);
        }

        /// <summary>A glyph outline one unit high, centred on the origin, so it can be placed by its middle and height.</summary>
        private static GraphicsPath Normalised(string text, FontFamily family, FontStyle style)
        {
            var path = new GraphicsPath();
            path.AddString(text, family, (int)style, 100, PointF.Empty, StringFormat.GenericTypographic);
            var bounds = path.GetBounds();
            if (bounds.Height <= 0) return path;
            using var matrix = new Matrix();
            matrix.Scale(1 / bounds.Height, 1 / bounds.Height);
            matrix.Translate(-(bounds.X + bounds.Width / 2), -(bounds.Y + bounds.Height / 2));
            path.Transform(matrix);
            return path;
        }
    }
}
