using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text;
using PrinterMelody.Core;

namespace PrinterMelody.App;

/// <summary>
/// A sheet page as a PDF content stream. Lines, curves and filled outlines stay vector graphics, and text is drawn as
/// the outlines of its letters, exactly as on screen, with the same words underneath in invisible Helvetica so a
/// reader can select, copy and search them. Coordinates are those of the drawing, y down, scaled to PDF points.
/// </summary>
internal sealed class PdfCanvas : SheetCanvas
{
    // Control points of a quarter of an ellipse drawn with one Bézier curve.
    private const float Kappa = 0.5522848f;

    // Helvetica advance widths in 1/1000 of the font size, for the printable ASCII characters from the space on.
    private static readonly short[] HelveticaWidths =
    [
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556,
        556, 556, 278, 278, 584, 584, 584, 556, 1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778,
        667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556, 333, 556, 556, 500, 556, 556, 278, 556,
        556, 222, 222, 500, 222, 833, 556, 556, 556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584,
    ];

    // The characters of Windows-1252 between 0x80 and 0x9F, which the PDF WinAnsi encoding shares.
    private static readonly Dictionary<char, byte> WinAnsiExtras = new()
    {
        ['\u20AC'] = 0x80, ['\u201A'] = 0x82, ['\u0192'] = 0x83, ['\u201E'] = 0x84, ['\u2026'] = 0x85, ['\u2020'] = 0x86,
        ['\u2021'] = 0x87, ['\u02C6'] = 0x88, ['\u2030'] = 0x89, ['\u0160'] = 0x8A, ['\u2039'] = 0x8B, ['\u0152'] = 0x8C,
        ['\u017D'] = 0x8E, ['\u2018'] = 0x91, ['\u2019'] = 0x92, ['\u201C'] = 0x93, ['\u201D'] = 0x94, ['\u2022'] = 0x95,
        ['\u2013'] = 0x96, ['\u2014'] = 0x97, ['\u02DC'] = 0x98, ['\u2122'] = 0x99, ['\u0161'] = 0x9A, ['\u203A'] = 0x9B,
        ['\u0153'] = 0x9C, ['\u017E'] = 0x9E, ['\u0178'] = 0x9F,
    };

    private readonly StringBuilder _content = new();
    private readonly PdfShapes? _shapes;
    private readonly Dictionary<string, int> _forms = new(StringComparer.Ordinal);
    private int _depth;

    /// <param name="scale">PDF points per unit of the drawing.</param>
    /// <param name="pageHeight">Height of the page in points, so y can grow downwards as on screen.</param>
    /// <param name="shapes">The shapes the document shares between its pages, or null to draw every outline in place.</param>
    public PdfCanvas(float scale, float pageHeight, PdfShapes? shapes = null)
    {
        _shapes = shapes;
        Write("q " + R(scale) + " 0 0 " + R(-scale) + " 0 " + R(pageHeight) + " cm");
    }

    /// <summary>The forms this page places, by name, with their object numbers.</summary>
    public IReadOnlyDictionary<string, int> Forms => _forms;

    /// <summary>The content stream so far, with every saved state given back.</summary>
    public byte[] Content()
    {
        var closing = new StringBuilder();
        for (int level = 0; level <= _depth; level++) closing.Append("Q\n");
        return Encoding.ASCII.GetBytes(_content.ToString() + closing);
    }

    public override object Save()
    {
        int state = _depth;
        Write("q");
        _depth++;
        return state;
    }

    public override void Restore(object state)
    {
        for (int target = (int)state; _depth > target; _depth--) Write("Q");
    }

    public override void TranslateTransform(float dx, float dy) => Write("1 0 0 1 " + N(dx) + " " + N(dy) + " cm");

    public override void RotateTransform(float degrees)
    {
        double angle = degrees * Math.PI / 180;
        float cos = (float)Math.Cos(angle), sin = (float)Math.Sin(angle);
        Write(R(cos) + " " + R(sin) + " " + R(-sin) + " " + R(cos) + " 0 0 cm");
    }

    public override void DrawLine(Pen pen, float x1, float y1, float x2, float y2)
    {
        Stroke(pen);
        Write(P(x1, y1) + " m " + P(x2, y2) + " l S");
    }

    public override void DrawLines(Pen pen, PointF[] points)
    {
        if (points.Length < 2) return;
        Stroke(pen);
        var line = new StringBuilder(P(points[0].X, points[0].Y)).Append(" m");
        for (int i = 1; i < points.Length; i++) line.Append(' ').Append(P(points[i].X, points[i].Y)).Append(" l");
        Write(line.Append(" S").ToString());
    }

    public override void DrawBezier(Pen pen, float x1, float y1, float x2, float y2, float x3, float y3, float x4, float y4)
    {
        Stroke(pen);
        Write(P(x1, y1) + " m " + P(x2, y2) + " " + P(x3, y3) + " " + P(x4, y4) + " c S");
    }

    public override void FillRectangle(Brush brush, float x, float y, float width, float height)
    {
        Fill(brush);
        Write(N(x) + " " + N(y) + " " + N(width) + " " + N(height) + " re f");
    }

    public override void FillEllipse(Brush brush, float x, float y, float width, float height)
    {
        float rx = width / 2, ry = height / 2, cx = x + rx, cy = y + ry, kx = Kappa * rx, ky = Kappa * ry;
        Fill(brush);
        Write(P(cx + rx, cy) + " m");
        Write(P(cx + rx, cy + ky) + " " + P(cx + kx, cy + ry) + " " + P(cx, cy + ry) + " c");
        Write(P(cx - kx, cy + ry) + " " + P(cx - rx, cy + ky) + " " + P(cx - rx, cy) + " c");
        Write(P(cx - rx, cy - ky) + " " + P(cx - kx, cy - ry) + " " + P(cx, cy - ry) + " c");
        Write(P(cx + kx, cy - ry) + " " + P(cx + rx, cy - ky) + " " + P(cx + rx, cy) + " c h f");
    }

    /// <summary>
    /// A GDI+ path as PDF moves, lines and curves, filled by the same rule. A shape of some size, such as a letter or a
    /// clef, is written once for the document and placed wherever it is drawn again, as notes repeat their names.
    /// </summary>
    public override void FillPath(Brush brush, GraphicsPath path)
    {
        if (path.PointCount == 0) return;
        var points = path.PathPoints;
        var types = path.PathTypes;
        string rule = path.FillMode == FillMode.Alternate ? "f*" : "f";
        Fill(brush);
        if (_shapes == null || points.Length < 6)
        {
            _content.Append(Outline(points, types, PointF.Empty));
            Write(rule);
            return;
        }
        var origin = points[0];
        string outline = Outline(points, types, origin) + rule + "\n";
        float left = points.Min(point => point.X) - origin.X, right = points.Max(point => point.X) - origin.X;
        float top = points.Min(point => point.Y) - origin.Y, bottom = points.Max(point => point.Y) - origin.Y;
        var (name, number) = _shapes.Of(outline, left - 1, top - 1, right + 1, bottom + 1);
        _forms[name] = number;
        Write("q 1 0 0 1 " + P(origin.X, origin.Y) + " cm /" + name + " Do Q");
    }

    /// <summary>The moves, lines and curves of a path, relative to an origin.</summary>
    private static string Outline(PointF[] points, byte[] types, PointF origin)
    {
        var shape = new StringBuilder();
        string At(int i) => P(points[i].X - origin.X, points[i].Y - origin.Y);
        for (int i = 0; i < points.Length; i++)
        {
            int kind = types[i] & (byte)PathPointType.PathTypeMask;
            if (kind == (byte)PathPointType.Start) shape.Append(At(i)).Append(" m\n");
            else if (kind == (byte)PathPointType.Line) shape.Append(At(i)).Append(" l\n");
            else if (kind == (byte)PathPointType.Bezier && i + 2 < points.Length)
            {
                shape.Append(At(i)).Append(' ').Append(At(i + 1)).Append(' ').Append(At(i + 2)).Append(" c\n");
                i += 2;
            }
            if ((types[i] & (byte)PathPointType.CloseSubpath) != 0) shape.Append("h\n");
        }
        return shape.ToString();
    }

    public override void DrawString(string text, Font font, Brush brush, RectangleF layout, StringFormat? format)
    {
        using var fallback = format == null ? new StringFormat() : null;
        var used = format ?? fallback!;
        using var path = new GraphicsPath();
        path.AddString(text, font.FontFamily, (int)font.Style, font.Size, layout, used);
        FillPath(brush, path);
        float lineHeight = LineHeight(font);
        float top = layout.Top + used.LineAlignment switch
        {
            StringAlignment.Center => (layout.Height - lineHeight) / 2,
            StringAlignment.Far => layout.Height - lineHeight,
            _ => 0,
        };
        Searchable(text, font, path.GetBounds(), top + Ascent(font));
    }

    public override void DrawString(string text, Font font, Brush brush, PointF origin, StringFormat? format)
    {
        using var fallback = format == null ? new StringFormat() : null;
        var used = format ?? fallback!;
        using var path = new GraphicsPath();
        path.AddString(text, font.FontFamily, (int)font.Style, font.Size, origin, used);
        FillPath(brush, path);
        float lineHeight = LineHeight(font);
        float top = origin.Y - used.LineAlignment switch
        {
            StringAlignment.Center => lineHeight / 2,
            StringAlignment.Far => lineHeight,
            _ => 0,
        };
        Searchable(text, font, path.GetBounds(), top + Ascent(font));
    }

    /// <summary>
    /// The words in invisible Helvetica on the baseline of the drawn letters, stretched to their width, so selecting
    /// and searching find them where they are seen. Characters outside Windows-1252 read as a question mark.
    /// </summary>
    private void Searchable(string text, Font font, RectangleF bounds, float baseline)
    {
        string line = text.ReplaceLineEndings(" ").Trim();
        if (line.Length == 0 || bounds.Width <= 0) return;
        var (bytes, units) = WinAnsi(line);
        float natural = units * font.Size / 1000;
        if (natural <= 0) return;
        Write("BT 3 Tr /" + PdfPages.TextFont + " " + N(font.Size) + " Tf " + R(100 * bounds.Width / natural) + " Tz 1 0 0 -1 "
            + N(bounds.Left) + " " + N(baseline) + " Tm " + Literal(bytes) + " Tj ET");
    }

    /// <summary>The text in WinAnsi encoding, with its width in Helvetica in 1/1000 of the font size.</summary>
    internal static (byte[] Bytes, int Units) WinAnsi(string text)
    {
        var bytes = new byte[text.Length];
        int units = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            bytes[i] = c is >= ' ' and <= '~' or >= '\u00A0' and <= '\u00FF' ? (byte)c
                : WinAnsiExtras.TryGetValue(c, out byte extra) ? extra : (byte)'?';
            // Accented letters are as wide as their letter; other signs, and halves of emoji, take an average width.
            char letter = char.IsSurrogate(c) ? '\uFFFD' : c.ToString().Normalize(NormalizationForm.FormD)[0];
            units += letter is >= ' ' and <= '~' ? HelveticaWidths[letter - ' '] : 556;
        }
        return (bytes, units);
    }

    /// <summary>A PDF string: brackets and backslashes escaped, other bytes outside ASCII in octal.</summary>
    internal static string Literal(byte[] bytes)
    {
        var literal = new StringBuilder("(");
        foreach (byte b in bytes)
        {
            if (b is (byte)'(' or (byte)')' or (byte)'\\') literal.Append('\\').Append((char)b);
            else if (b is < 0x20 or > 0x7E) literal.Append('\\').Append(Convert.ToString(b, 8).PadLeft(3, '0'));
            else literal.Append((char)b);
        }
        return literal.Append(')').ToString();
    }

    private static float LineHeight(Font font) =>
        font.Size * font.FontFamily.GetLineSpacing(font.Style) / font.FontFamily.GetEmHeight(font.Style);

    private static float Ascent(Font font) =>
        font.Size * font.FontFamily.GetCellAscent(font.Style) / font.FontFamily.GetEmHeight(font.Style);

    private void Stroke(Pen pen)
    {
        int cap = pen.StartCap switch { LineCap.Round => 1, LineCap.Square => 2, _ => 0 };
        int join = pen.LineJoin switch { LineJoin.Round => 1, LineJoin.Bevel => 2, _ => 0 };
        Write(N(pen.Width) + " w " + cap.ToString(CultureInfo.InvariantCulture) + " J " + join.ToString(CultureInfo.InvariantCulture)
            + " j " + Colour(pen.Color, stroke: true));
    }

    /// <summary>The colour of a solid brush; the pages are opaque, so the listening mark never reaches a PDF.</summary>
    private void Fill(Brush brush) => Write(Colour(brush is SolidBrush solid ? solid.Color : Color.Black, stroke: false));

    private static string Colour(Color colour, bool stroke)
    {
        if (colour.R == colour.G && colour.G == colour.B) return R(colour.R / 255f) + (stroke ? " G" : " g");
        return R(colour.R / 255f) + " " + R(colour.G / 255f) + " " + R(colour.B / 255f) + (stroke ? " RG" : " rg");
    }

    private void Write(string line) => _content.Append(line).Append('\n');

    private static string P(float x, float y) => N(x) + " " + N(y);

    /// <summary>A coordinate, to a hundredth of a unit of the drawing.</summary>
    private static string N(float value) => Math.Abs(value) < 0.005f ? "0" : value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>A ratio or a matrix entry, to five decimals.</summary>
    private static string R(float value) => Math.Abs(value) < 0.000005f ? "0" : value.ToString("0.#####", CultureInfo.InvariantCulture);
}

/// <summary>The outlines a PDF shares between its pages: each distinct shape is written once, as a form.</summary>
internal sealed class PdfShapes(PdfPages document)
{
    private readonly Dictionary<string, (string Name, int Number)> _known = new(StringComparer.Ordinal);

    public int Count => _known.Count;

    /// <summary>The name and object number of the form of an outline, written the first time it is seen.</summary>
    public (string Name, int Number) Of(string outline, float left, float top, float right, float bottom)
    {
        if (_known.TryGetValue(outline, out var shape)) return shape;
        int number = document.AddForm(Encoding.ASCII.GetBytes(outline), left, top, right, bottom);
        shape = ("S" + (_known.Count + 1).ToString(CultureInfo.InvariantCulture), number);
        _known[outline] = shape;
        return shape;
    }
}
