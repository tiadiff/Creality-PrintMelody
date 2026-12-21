using System.Runtime.InteropServices;

namespace PrinterMelody.App;

/// <summary>Strict pure-neutral monochrome dark theme (R == G == B) with a single emerald accent (#10B981).</summary>
internal static class Theme
{
    public static readonly Color BgWindow     = Color.FromArgb(12, 12, 12);    // #0C0C0C
    public static readonly Color BgSurface    = Color.FromArgb(18, 18, 18);    // #121212
    public static readonly Color BgCanvas     = Color.FromArgb(22, 22, 22);    // #161616
    public static readonly Color BgCanvasAlt  = Color.FromArgb(16, 16, 16);    // #101010 (black key row)
    public static readonly Color BgControl    = Color.FromArgb(28, 28, 28);    // #1C1C1C
    public static readonly Color BgHover      = Color.FromArgb(38, 38, 38);    // #262626
    public static readonly Color BgPressed    = Color.FromArgb(48, 48, 48);    // #303030

    public static readonly Color Border       = Color.FromArgb(40, 40, 40);    // #282828
    public static readonly Color BorderStrong = Color.FromArgb(60, 60, 60);    // #3C3C3C
    public static readonly Color GridSub      = Color.FromArgb(30, 30, 30);    // #1E1E1E
    public static readonly Color GridBeat     = Color.FromArgb(44, 44, 44);    // #2C2C2C
    public static readonly Color GridBar      = Color.FromArgb(68, 68, 68);    // #444444

    public static readonly Color TextPrimary   = Color.FromArgb(255, 255, 255); // #FFFFFF
    public static readonly Color TextSecondary = Color.FromArgb(212, 212, 212); // #D4D4D4
    public static readonly Color TextMuted     = Color.FromArgb(148, 148, 148); // #949494
    public static readonly Color TextHint      = Color.FromArgb(100, 100, 100); // #646464

    // Single accent color
    public static readonly Color Accent      = Color.FromArgb(16, 185, 129);  // #10B981
    public static readonly Color AccentHover = Color.FromArgb(52, 211, 153);  // #34D399
    public static readonly Color AccentDark  = Color.FromArgb(5, 150, 105);   // #059669
    public static readonly Color AccentSoft  = Color.FromArgb(32, 16, 185, 129);
    public static readonly Color AccentText  = Color.FromArgb(6, 20, 15);     // #06140F

    public static readonly Font UiFont       = new("Segoe UI", 9f, FontStyle.Regular);
    public static readonly Font UiFontBold   = new("Segoe UI", 9f, FontStyle.Bold);
    public static readonly Font UiSmall      = new("Segoe UI", 8f, FontStyle.Regular);
    public static readonly Font UiSmallBold  = new("Segoe UI", 7.5f, FontStyle.Bold);
    public static readonly Font TitleFont    = new("Segoe UI", 10.5f, FontStyle.Bold);
    public static readonly Font MonoSmall    = new("Consolas", 8.25f, FontStyle.Regular);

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

    public static Button CreateButton(string text, EventHandler onClick, bool primary = false, int width = 0, int height = 30)
    {
        var btn = new DarkButton(primary)
        {
            Text = text,
            Height = height,
            Font = primary ? UiFontBold : UiFont,
            Cursor = Cursors.Hand,
            TabStop = false,
            Margin = new Padding(0, 0, 6, 0),
        };
        if (width > 0) btn.Width = width;
        else btn.Width = Math.Max(62, TextRenderer.MeasureText(text, btn.Font).Width + 24);
        btn.Click += onClick;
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
        Margin = new Padding(0, 0, 8, 0),
    };

    public static ComboBox CreateComboBox(int width) => new()
    {
        Width = width,
        DropDownStyle = ComboBoxStyle.DropDownList,
        BackColor = BgControl,
        ForeColor = TextPrimary,
        FlatStyle = FlatStyle.Flat,
        Font = UiFont,
        Margin = new Padding(0, 0, 8, 0),
    };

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
        Margin = new Padding(0, 0, 8, 0),
    };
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
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.BgSurface);

        Color fill, border, text;
        if (!Enabled)
        {
            fill = Theme.BgSurface;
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
            fill = _hovered ? Color.FromArgb(46, 16, 185, 129) : Theme.AccentSoft;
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
        using var path = RoundedRect(rect, 6);
        using var brush = new SolidBrush(fill);
        using var pen = new Pen(border, 1f);
        g.FillPath(brush, path);
        g.DrawPath(pen, path);

        TextRenderer.DrawText(g, Text, Font, rect, text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }

    public static System.Drawing.Drawing2D.GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new System.Drawing.Drawing2D.GraphicsPath();
        if (d <= 0) { path.AddRectangle(bounds); return path; }
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
