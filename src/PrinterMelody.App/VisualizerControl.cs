using System.Drawing.Drawing2D;

namespace PrinterMelody.App;

/// <summary>Real-time monochrome oscilloscope waveform display with single emerald accent trace.</summary>
internal sealed class VisualizerControl : Control
{
    private float[] _samples = Array.Empty<float>();
    private string _label = PrinterMelody.Core.Localizer.T("IDLE");

    public VisualizerControl()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        BackColor = Theme.BgWindow;
        Size = new Size(190, 46);
    }

    public void UpdateWave(float[] samples, string label)
    {
        _samples = samples;
        _label = label;
        Invalidate();
    }

    public void Clear(string label = "IDLE")
    {
        label = PrinterMelody.Core.Localizer.T(label);
        if (_samples.Length == 0 && _label == label) return;
        _samples = Array.Empty<float>();
        _label = label;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.BgSurface);

        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = Theme.RoundedRect(rect, 6))
        using (var bg = new SolidBrush(Theme.BgWindow))
        using (var border = new Pen(Theme.Border, 1f))
        {
            g.FillPath(bg, path);
            g.DrawPath(border, path);
        }

        int midY = Height / 2;
        using (var centerPen = new Pen(Theme.GridSub, 1f))
            g.DrawLine(centerPen, 6, midY, Width - 6, midY);

        if (_samples.Length >= 2)
        {
            int drawW = Width - 12;
            float amp = (Height - 14) / 2f;
            var pts = new PointF[drawW];
            for (int x = 0; x < drawW; x++)
            {
                int idx = (int)((x / (double)(drawW - 1)) * (_samples.Length - 1));
                float v = Math.Clamp(_samples[idx], -1f, 1f);
                pts[x] = new PointF(6 + x, midY - v * amp);
            }

            using var glow = new Pen(Color.FromArgb(70, 16, 185, 129), 3f);
            using var trace = new Pen(Theme.Accent, 1.4f);
            g.DrawLines(glow, pts);
            g.DrawLines(trace, pts);
        }
        else
        {
            using var flat = new Pen(Theme.BorderStrong, 1f);
            g.DrawLine(flat, 8, midY, Width - 8, midY);
        }

        TextRenderer.DrawText(g, _label, new Font("Consolas", 6.5f, FontStyle.Bold),
            new Rectangle(6, 3, Width - 12, 11),
            _samples.Length >= 2 ? Theme.Accent : Theme.TextHint,
            TextFormatFlags.Right | TextFormatFlags.Top);
    }
}
