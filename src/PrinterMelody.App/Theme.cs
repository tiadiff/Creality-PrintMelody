using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace PrinterMelody.App;

/// <summary>Strict pure-neutral monochrome dark theme (R == G == B) with a single emerald accent (#10B981).</summary>
internal static class Theme
{
    public static readonly Color BgWindow     = Color.FromArgb(12, 12, 12);    // #0C0C0C
    public static readonly Color BgSurface    = Color.FromArgb(18, 18, 18);    // #121212
    public static readonly Color BgSubBar     = Color.FromArgb(15, 15, 15);    // #0F0F0F
    public static readonly Color BgCanvas     = Color.FromArgb(22, 22, 22);    // #161616
    public static readonly Color BgCanvasAlt  = Color.FromArgb(16, 16, 16);    // #101010
    public static readonly Color BgControl    = Color.FromArgb(28, 28, 28);    // #1C1C1C
    public static readonly Color BgHover      = Color.FromArgb(38, 38, 38);    // #262626
    public static readonly Color BgPressed    = Color.FromArgb(48, 48, 48);    // #303030

    public static readonly Color Border       = Color.FromArgb(38, 38, 38);    // #262626
    public static readonly Color BorderStrong = Color.FromArgb(60, 60, 60);    // #3C3C3C
    public static readonly Color GridSub      = Color.FromArgb(30, 30, 30);    // #1E1E1E
    public static readonly Color GridBeat     = Color.FromArgb(44, 44, 44);    // #2C2C2C
    public static readonly Color GridBar      = Color.FromArgb(72, 72, 72);    // #484848

    public static readonly Color TextPrimary   = Color.FromArgb(255, 255, 255); // #FFFFFF
    public static readonly Color TextSecondary = Color.FromArgb(212, 212, 212); // #D4D4D4
    public static readonly Color TextMuted     = Color.FromArgb(148, 148, 148); // #949494
    public static readonly Color TextHint      = Color.FromArgb(100, 100, 100); // #646464

    // Single accent color
    public static readonly Color Accent      = Color.FromArgb(16, 185, 129);  // #10B981
    public static readonly Color AccentHover = Color.FromArgb(52, 211, 153);  // #34D399
    public static readonly Color AccentDark  = Color.FromArgb(5, 150, 105);   // #059669
    public static readonly Color AccentSoft  = Color.FromArgb(34, 16, 185, 129);
    public static readonly Color AccentText  = Color.FromArgb(6, 20, 15);     // #06140F

    public static readonly Font UiFont       = new("Segoe UI", 8.75f, FontStyle.Regular);
    public static readonly Font UiFontBold   = new("Segoe UI", 8.75f, FontStyle.Bold);
    public static readonly Font UiSmall      = new("Segoe UI", 7.75f, FontStyle.Regular);
    public static readonly Font UiSmallBold  = new("Segoe UI", 7.25f, FontStyle.Bold);
    public static readonly Font MonoSmall    = new("Consolas", 8.0f, FontStyle.Regular);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void ApplyDarkTitleBar(Form form)
    {
        try
        {
            int useDark = 1;
            if (DwmSetWindowAttribute(form.Handle, 20, ref useDark, sizeof(int)) != 0)
                DwmSetWindowAttribute(form.Handle, 19, ref useDark, sizeof(int));

            int captionColor = ColorTranslator.ToWin32(BgWindow);
            DwmSetWindowAttribute(form.Handle, 35, ref captionColor, sizeof(int));
        }
        catch { }
    }

    public static DarkButton CreateButton(string text, EventHandler onClick, int width = 0, int height = 28, string? tooltip = null, ToolTip? tips = null, bool primary = false)
    {
        var btn = new DarkButton(primary)
        {
            Text = text,
            Height = height,
            Font = primary ? UiFontBold : UiFont,
            Cursor = Cursors.Hand,
            TabStop = false,
            Margin = new Padding(0, 0, 4, 0),
        };
        if (width > 0) btn.Width = width;
        else btn.Width = Math.Max(46, TextRenderer.MeasureText(text, btn.Font).Width + 18);
        btn.Click += onClick;
        if (!string.IsNullOrEmpty(tooltip) && tips != null)
            tips.SetToolTip(btn, tooltip);
        return btn;
    }

    public static Label CreateFieldLabel(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        ForeColor = TextMuted,
        Font = UiSmallBold,
        AutoSize = true,
        Margin = new Padding(0, 0, 4, 2),
    };

    public static TextBox CreateTextBox(string text, int width, bool password = false) => new()
    {
        Text = text,
        Width = width,
        BackColor = BgControl,
        ForeColor = TextPrimary,
        BorderStyle = BorderStyle.FixedSingle,
        Font = UiFont,
        UseSystemPasswordChar = password,
        Margin = new Padding(0, 0, 6, 0),
    };

    public static ComboBox CreateComboBox(int width, int height = 26)
    {
        var cb = new DarkComboBox
        {
            Width = width,
            Height = height,
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = BgControl,
            ForeColor = TextPrimary,
            Font = UiFont,
            Margin = new Padding(0, 0, 6, 0),
        };
        return cb;
    }

    public static NumericUpDown CreateNumeric(decimal min, decimal max, decimal value, int width) => new()
    {
        Minimum = min,
        Maximum = max,
        Value = value,
        Width = width,
        BackColor = BgControl,
        ForeColor = TextPrimary,
        BorderStyle = BorderStyle.FixedSingle,
        Font = UiFont,
        Margin = new Padding(0, 0, 6, 0),
    };

    public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        if (d <= 0 || bounds.Width < d || bounds.Height < d)
        {
            path.AddRectangle(bounds);
            return path;
        }
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal sealed class DarkButton : Button
{
    private readonly bool _primary;
    private bool _isToggle;
    private bool _toggled;
    private bool _hovered;
    private bool _pressed;

    public bool IsToggle
    {
        get => _isToggle;
        set { _isToggle = value; Invalidate(); }
    }

    public bool Toggled
    {
        get => _toggled;
        set { _toggled = value; Invalidate(); }
    }

    public DarkButton(bool primary = false)
    {
        _primary = primary;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
    }

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.BgSurface);

        Color fill, border, text;
        if (!Enabled)
        {
            fill = Theme.BgSubBar;
            border = Theme.Border;
            text = Theme.TextHint;
        }
        else if (_primary)
        {
            fill = _pressed ? Theme.AccentDark : (_hovered ? Theme.AccentHover : Theme.Accent);
            border = fill;
            text = _pressed ? Theme.TextPrimary : Theme.AccentText;
        }
        else if (_isToggle && _toggled)
        {
            fill = _hovered ? Color.FromArgb(48, 16, 185, 129) : Theme.AccentSoft;
            border = Theme.Accent;
            text = Theme.Accent;
        }
        else
        {
            fill = _pressed ? Theme.BgPressed : (_hovered ? Theme.BgHover : Theme.BgControl);
            border = _hovered ? Theme.BorderStrong : Theme.Border;
            text = _hovered ? Theme.TextPrimary : Theme.TextSecondary;
        }

        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Theme.RoundedRect(rect, 5);
        using var brush = new SolidBrush(fill);
        using var pen = new Pen(border, 1f);
        g.FillPath(brush, path);
        g.DrawPath(pen, path);

        TextRenderer.DrawText(g, Text, Font, rect, text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}

/// <summary>Owner-drawn ComboBox keeping dropdown menus strictly neutral dark monochrome.</summary>
internal sealed class DarkComboBox : ComboBox
{
    public DarkComboBox()
    {
        DrawMode = DrawMode.OwnerDrawFixed;
        FlatStyle = FlatStyle.Flat;
        ItemHeight = 20;
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0) return;

        bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
        bool inEdit = (e.State & DrawItemState.ComboBoxEdit) == DrawItemState.ComboBoxEdit;

        var bg = inEdit ? Theme.BgControl : (selected ? Theme.BgHover : Theme.BgSurface);
        using var brush = new SolidBrush(bg);
        e.Graphics.FillRectangle(brush, e.Bounds);

        string text = Items[e.Index]?.ToString() ?? string.Empty;
        var fg = selected && !inEdit ? Theme.Accent : Theme.TextPrimary;
        if (!inEdit && text.Contains("(ATT)"))
            fg = selected ? Theme.TextPrimary : Theme.TextMuted;

        var textRect = new Rectangle(e.Bounds.X + 6, e.Bounds.Y, Math.Max(1, e.Bounds.Width - 10), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, text, Theme.UiFont, textRect, fg,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}

/// <summary>Sleek compact dark volume slider with single emerald accent fill.</summary>
internal sealed class DarkSlider : Control
{
    private double _value = 0.7;
    private bool _dragging;

    public event Action<double>? ValueChanged;

    public double Value
    {
        get => _value;
        set
        {
            double clamped = Math.Clamp(value, 0.0, 1.0);
            if (Math.Abs(_value - clamped) < 0.001) return;
            _value = clamped;
            Invalidate();
            ValueChanged?.Invoke(_value);
        }
    }

    public DarkSlider()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Size = new Size(76, 26);
        Cursor = Cursors.Hand;
    }

    private void UpdateFromX(int x)
    {
        int pad = 6;
        int trackW = Math.Max(1, Width - pad * 2);
        Value = (x - pad) / (double)trackW;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            _dragging = true;
            UpdateFromX(e.X);
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging) UpdateFromX(e.X);
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _dragging = false;
        base.OnMouseUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.BgSubBar);

        int pad = 6;
        int cy = Height / 2;
        int trackW = Math.Max(1, Width - pad * 2);
        int fillW = (int)Math.Round(trackW * _value);

        using (var trackPath = Theme.RoundedRect(new Rectangle(pad, cy - 2, trackW, 4), 2))
        using (var tb = new SolidBrush(Theme.BorderStrong))
            g.FillPath(tb, trackPath);

        if (fillW > 2)
        {
            using var fillPath = Theme.RoundedRect(new Rectangle(pad, cy - 2, fillW, 4), 2);
            using var fb = new SolidBrush(Theme.Accent);
            g.FillPath(fb, fillPath);
        }

        int tx = pad + fillW;
        using var thumbBrush = new SolidBrush(Theme.TextPrimary);
        using var thumbPen = new Pen(Theme.BgWindow, 1.5f);
        g.FillEllipse(thumbBrush, tx - 5, cy - 5, 10, 10);
        g.DrawEllipse(thumbPen, tx - 5, cy - 5, 10, 10);
    }
}
