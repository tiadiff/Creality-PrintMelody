using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace PrinterMelody.Core;

/// <summary>
/// A PDF written page by page, so only one page is ever held: each page is a compressed content stream of vector
/// drawing, which can place shapes written once as forms, and its text may use Helvetica, which every PDF reader
/// has, so no font is embedded.
/// </summary>
internal sealed class PdfPages
{
    /// <summary>A4 in PDF points of 1/72 inch: 210 × 297 mm.</summary>
    public const double A4Width = 595.28, A4Height = 841.89;

    /// <summary>The name the pages give Helvetica, in the WinAnsi encoding, for their text.</summary>
    public const string TextFont = "F1";

    // The catalogue, the page tree, the information and the font are numbered first and written last.
    private const int Catalog = 1, PageTree = 2, Information = 3, Font = 4;

    private readonly Stream _output;
    private readonly List<long> _offsets = [0, 0, 0, 0];
    private readonly List<int> _pages = [];
    private long _position;
    private bool _finished;

    public PdfPages(Stream output, double width = A4Width, double height = A4Height)
    {
        _output = output;
        Width = width;
        Height = height;
        // A comment of bytes above 127 tells file tools the PDF is binary.
        Write(Encoding.Latin1.GetBytes("%PDF-1.4\n%\u00E2\u00E3\u00CF\u00D3\n"));
    }

    public double Width { get; }

    public double Height { get; }

    public int PageCount => _pages.Count;

    /// <summary>
    /// Writes a shape drawn once and placed by its pages as often as needed: a form of PDF operators within the
    /// given box. Returns its object number.
    /// </summary>
    public int AddForm(byte[] content, double left, double top, double right, double bottom)
    {
        if (_finished) throw new InvalidOperationException("The PDF is already finished.");
        byte[] packed = Deflate(content);
        int form = Begin();
        Write(Invariant($"<< /Type /XObject /Subtype /Form /BBox [{Number(left)} {Number(top)} {Number(right)} {Number(bottom)}] /Length {packed.Length} /Filter /FlateDecode >>\nstream\n"));
        Write(packed);
        Write("\nendstream\nendobj\n");
        return form;
    }

    /// <summary>Adds a page drawn by a content stream in PDF operators, with the forms it places by name.</summary>
    public void AddPage(byte[] content, IReadOnlyDictionary<string, int>? forms = null)
    {
        if (_finished) throw new InvalidOperationException("The PDF is already finished.");
        byte[] packed = Deflate(content);
        int stream = Begin();
        Write(Invariant($"<< /Length {packed.Length} /Filter /FlateDecode >>\nstream\n"));
        Write(packed);
        Write("\nendstream\nendobj\n");

        string shapes = forms is { Count: > 0 }
            ? " /XObject << " + string.Join(" ", forms.OrderBy(form => form.Value).Select(form => Invariant($"/{form.Key} {form.Value} 0 R"))) + " >>"
            : "";
        int page = Begin();
        Write(Invariant($"<< /Type /Page /Parent {PageTree} 0 R /MediaBox [0 0 {Number(Width)} {Number(Height)}] /Resources << /Font << /{TextFont} {Font} 0 R >>{shapes} /ProcSet [/PDF /Text] >> /Contents {stream} 0 R >>\nendobj\n"));
        _pages.Add(page);
    }

    /// <summary>Writes the page tree, the font, the title and the cross-reference table; the PDF is complete afterwards.</summary>
    public void Finish(string title, DateTime created)
    {
        if (_finished) throw new InvalidOperationException("The PDF is already finished.");
        if (_pages.Count == 0) throw new InvalidOperationException("A PDF needs at least one page.");
        string kids = string.Join(" ", _pages.Select(page => Invariant($"{page} 0 R")));
        Reserved(PageTree, Invariant($"<< /Type /Pages /Kids [{kids}] /Count {_pages.Count} >>"));
        Reserved(Catalog, Invariant($"<< /Type /Catalog /Pages {PageTree} 0 R >>"));
        string producer = "PrintMelody " + UpdateChecker.Format(UpdateChecker.CurrentVersion);
        Reserved(Information, Invariant($"<< /Title {Text(title)} /Producer {Text(producer)} /CreationDate (D:{created:yyyyMMddHHmmss}) >>"));
        Reserved(Font, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");

        long table = _position;
        var xref = new StringBuilder(Invariant($"xref\n0 {_offsets.Count + 1}\n0000000000 65535 f\r\n"));
        foreach (long offset in _offsets) xref.Append(offset.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n\r\n");
        xref.Append(Invariant($"trailer\n<< /Size {_offsets.Count + 1} /Root {Catalog} 0 R /Info {Information} 0 R >>\nstartxref\n{table}\n%%EOF\n"));
        Write(xref.ToString());
        _output.Flush();
        _finished = true;
    }

    /// <summary>Starts the next object and returns its number.</summary>
    private int Begin()
    {
        _offsets.Add(_position);
        int number = _offsets.Count;
        Write(Invariant($"{number} 0 obj\n"));
        return number;
    }

    private void Reserved(int number, string dictionary)
    {
        _offsets[number - 1] = _position;
        Write(Invariant($"{number} 0 obj\n{dictionary}\nendobj\n"));
    }

    private void Write(string text) => Write(Encoding.ASCII.GetBytes(text));

    private void Write(byte[] data)
    {
        _output.Write(data);
        _position += data.Length;
    }

    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);

    private static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>A text string in UTF-16 with its byte order mark, written in hex so any title fits.</summary>
    private static string Text(string value) => "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(value)) + ">";

    private static byte[] Deflate(byte[] data)
    {
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(data);
        return packed.ToArray();
    }
}
