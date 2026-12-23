using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace PrinterMelody.App;

/// <summary>
/// What the sheet is drawn on: the few operations it needs, so the same drawing goes to the screen, a printer or a
/// picture through GDI+, and to a PDF page as vector graphics.
/// </summary>
internal abstract class SheetCanvas : IDisposable
{
    /// <summary>Remembers the transform; <see cref="Restore"/> goes back to it.</summary>
    public abstract object Save();

    public abstract void Restore(object state);

    public abstract void TranslateTransform(float dx, float dy);

    /// <summary>Turns what follows by an angle in degrees, clockwise as y grows downwards.</summary>
    public abstract void RotateTransform(float degrees);

    public abstract void DrawLine(Pen pen, float x1, float y1, float x2, float y2);

    public abstract void DrawLines(Pen pen, PointF[] points);

    public abstract void DrawBezier(Pen pen, float x1, float y1, float x2, float y2, float x3, float y3, float x4, float y4);

    public abstract void FillRectangle(Brush brush, float x, float y, float width, float height);

    public abstract void FillEllipse(Brush brush, float x, float y, float width, float height);

    public abstract void FillPath(Brush brush, GraphicsPath path);

    public abstract void DrawString(string text, Font font, Brush brush, RectangleF layout, StringFormat? format);

    public abstract void DrawString(string text, Font font, Brush brush, PointF origin, StringFormat? format);

    public void DrawString(string text, Font font, Brush brush, float x, float y) => DrawString(text, font, brush, new PointF(x, y), null);

    public void DrawString(string text, Font font, Brush brush, float x, float y, StringFormat format) =>
        DrawString(text, font, brush, new PointF(x, y), format);

    public virtual void Dispose()
    {
    }
}

/// <summary>Draws with GDI+, smoothed, and gives the graphics back as they were.</summary>
internal sealed class GdiCanvas : SheetCanvas
{
    private readonly Graphics _g;
    private readonly SmoothingMode _smoothing;
    private readonly TextRenderingHint _hint;

    public GdiCanvas(Graphics graphics)
    {
        _g = graphics;
        _smoothing = graphics.SmoothingMode;
        _hint = graphics.TextRenderingHint;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TextRenderingHint = TextRenderingHint.AntiAlias;
    }

    public override object Save() => _g.Save();

    public override void Restore(object state) => _g.Restore((GraphicsState)state);

    public override void TranslateTransform(float dx, float dy) => _g.TranslateTransform(dx, dy);

    public override void RotateTransform(float degrees) => _g.RotateTransform(degrees);

    public override void DrawLine(Pen pen, float x1, float y1, float x2, float y2) => _g.DrawLine(pen, x1, y1, x2, y2);

    public override void DrawLines(Pen pen, PointF[] points) => _g.DrawLines(pen, points);

    public override void DrawBezier(Pen pen, float x1, float y1, float x2, float y2, float x3, float y3, float x4, float y4) =>
        _g.DrawBezier(pen, x1, y1, x2, y2, x3, y3, x4, y4);

    public override void FillRectangle(Brush brush, float x, float y, float width, float height) => _g.FillRectangle(brush, x, y, width, height);

    public override void FillEllipse(Brush brush, float x, float y, float width, float height) => _g.FillEllipse(brush, x, y, width, height);

    public override void FillPath(Brush brush, GraphicsPath path) => _g.FillPath(brush, path);

    public override void DrawString(string text, Font font, Brush brush, RectangleF layout, StringFormat? format) =>
        _g.DrawString(text, font, brush, layout, format);

    public override void DrawString(string text, Font font, Brush brush, PointF origin, StringFormat? format) =>
        _g.DrawString(text, font, brush, origin, format);

    public override void Dispose()
    {
        _g.SmoothingMode = _smoothing;
        _g.TextRenderingHint = _hint;
    }
}
