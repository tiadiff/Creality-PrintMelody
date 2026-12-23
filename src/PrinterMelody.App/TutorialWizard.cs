using System.Drawing.Drawing2D;
using System.Globalization;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

/// <summary>One stop of the studio tour.</summary>
internal sealed record TourStep(
    string Chapter,
    string Title,
    string Body,
    string[] Tips,
    Func<Rectangle?>? Spot = null,
    string? Task = null,
    Func<bool>? Done = null,
    Action? Enter = null,
    Action? Leave = null);

/// <summary>
/// Guided tour: dims the studio except the area being explained (which stays usable), shows a callout
/// next to it, and can wait for the user to try the action. ← → Enter Esc navigate.
/// </summary>
internal sealed class StudioTour : IDisposable
{
    private readonly Form _owner;
    private readonly bool _quiet;
    private readonly Action<bool> _startupChanged;
    private readonly System.Windows.Forms.Timer _poll = new() { Interval = 200 };
    private SpotlightOverlay? _overlay;
    private TourCallout? _callout;
    private Rectangle? _spot;
    private bool _done;

    public IReadOnlyList<TourStep> Steps { get; }
    public int Index { get; private set; }
    public bool IsActive => _callout != null;
    public bool CurrentDone => _done;
    public Rectangle? CurrentSpot => _spot;
    internal Form? Callout => _callout;
    internal Form? Overlay => _overlay;
    public event Action<bool>? Ended;

    public StudioTour(Form owner, IReadOnlyList<TourStep> steps, bool showAtStartup, Action<bool> startupChanged, bool quiet = false)
    {
        _owner = owner;
        Steps = steps;
        _quiet = quiet;
        _startupChanged = startupChanged;
        ShowAtStartup = showAtStartup;
        _poll.Tick += (_, _) => Poll();
    }

    public bool ShowAtStartup { get; private set; }

    public void Start(int index = 0)
    {
        if (Steps.Count == 0 || _owner.IsDisposed) return;
        if (_callout == null)
        {
            _overlay = new SpotlightOverlay(_quiet) { Owner = _owner };
            _overlay.Clicked += () => _callout?.Pulse();
            _callout = new TourCallout(this, Steps.Select(s => s.Chapter).Distinct().ToArray(), _quiet) { Owner = _owner };
            _owner.LocationChanged += OwnerMoved;
            _owner.SizeChanged += OwnerMoved;
            _overlay.Show(_owner);
            _callout.Show(_owner);
            _poll.Start();
        }
        GoTo(index);
    }

    public void GoTo(int index)
    {
        if (_callout == null) return;
        if (Index >= 0 && Index < Steps.Count && Index != index) Steps[Index].Leave?.Invoke();
        Index = Math.Clamp(index, 0, Steps.Count - 1);
        var step = Steps[Index];
        step.Enter?.Invoke();
        _done = false;
        _callout.Show(step, Index, Steps.Count, ShowAtStartup);
        Place(force: true);
        // A practical step hands the keyboard back to the studio (for example Space to play).
        if (!_quiet)
        {
            if (step.Task != null) _owner.Activate();
            else _callout.Activate();
        }
    }

    public void Next()
    {
        if (Index >= Steps.Count - 1) Stop(completed: true);
        else GoTo(Index + 1);
    }

    public void Back()
    {
        if (Index > 0) GoTo(Index - 1);
    }

    public void JumpToChapter(string chapter)
    {
        int first = Steps.ToList().FindIndex(s => s.Chapter == chapter);
        if (first >= 0) GoTo(first);
    }

    internal void SetShowAtStartup(bool value)
    {
        ShowAtStartup = value;
        _startupChanged(value);
    }

    public void Stop(bool completed)
    {
        if (_callout == null) return;
        if (Index >= 0 && Index < Steps.Count) Steps[Index].Leave?.Invoke();
        _poll.Stop();
        _owner.LocationChanged -= OwnerMoved;
        _owner.SizeChanged -= OwnerMoved;
        var callout = _callout;
        var overlay = _overlay;
        _callout = null;
        _overlay = null;
        callout.CloseNow();
        overlay?.Close();
        callout.Dispose();
        overlay?.Dispose();
        _spot = null;
        Ended?.Invoke(completed);
    }

    private void OwnerMoved(object? sender, EventArgs e) => Place(force: true);

    internal void Poll()
    {
        if (_callout == null || _owner.IsDisposed) return;
        var step = Steps[Index];
        if (!_done && step.Done != null && step.Done())
        {
            _done = true;
            _callout.MarkDone();
        }
        Place(force: false);
    }

    private void Place(bool force)
    {
        if (_callout == null || _overlay == null || _owner.WindowState == FormWindowState.Minimized) return;
        var spot = Steps[Index].Spot?.Invoke();
        if (!force && spot == _spot) return;
        _spot = spot;
        var client = _owner.RectangleToScreen(_owner.ClientRectangle);
        _overlay.Cover(client, spot);
        _callout.Location = Position(_callout.Size, client, spot);
    }

    /// <summary>Beside the highlighted area when there is room, otherwise in the emptiest corner.</summary>
    internal static Point Position(Size size, Rectangle client, Rectangle? spot)
    {
        var screen = Screen.FromRectangle(client).WorkingArea;
        int gap = 14;
        Point Clamp(Point p) => new(
            Math.Clamp(p.X, screen.Left + 8, Math.Max(screen.Left + 8, screen.Right - size.Width - 8)),
            Math.Clamp(p.Y, screen.Top + 8, Math.Max(screen.Top + 8, screen.Bottom - size.Height - 8)));
        if (spot is not { } s)
            return Clamp(new Point(client.Left + (client.Width - size.Width) / 2, client.Top + (client.Height - size.Height) / 2));

        var around = Rectangle.Inflate(s, gap, gap);
        int midY = s.Top + Math.Min(s.Height / 2, 120) - size.Height / 2;
        int midX = s.Left + (s.Width - size.Width) / 2;
        Point[] options = s.Width > s.Height * 2
            ? [new(midX, s.Bottom + gap), new(midX, s.Top - size.Height - gap), new(s.Right + gap, midY), new(s.Left - size.Width - gap, midY)]
            : [new(s.Right + gap, midY), new(s.Left - size.Width - gap, midY), new(midX, s.Bottom + gap), new(midX, s.Top - size.Height - gap)];
        foreach (var option in options)
        {
            var placed = Clamp(option);
            var rect = new Rectangle(placed, size);
            if (!rect.IntersectsWith(around) && client.Contains(new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2)))
                return placed;
        }
        // No free side: use the window corner farthest from the highlighted area.
        var corners = new[]
        {
            new Point(client.Left + 16, client.Top + 16), new Point(client.Right - size.Width - 16, client.Top + 16),
            new Point(client.Left + 16, client.Bottom - size.Height - 16), new Point(client.Right - size.Width - 16, client.Bottom - size.Height - 16),
        };
        var center = new Point(s.Left + s.Width / 2, s.Top + s.Height / 2);
        return Clamp(corners.OrderBy(c => Rectangle.Intersect(new Rectangle(c, size), s).Width * Rectangle.Intersect(new Rectangle(c, size), s).Height)
            .ThenByDescending(c => Math.Pow(c.X + size.Width / 2 - center.X, 2) + Math.Pow(c.Y + size.Height / 2 - center.Y, 2)).First());
    }

    public void Dispose()
    {
        Stop(completed: false);
        _poll.Dispose();
    }
}

/// <summary>Dims the owner window except a rounded hole; clicks in the hole reach the studio.</summary>
internal sealed class SpotlightOverlay : Form
{
    private Rectangle _hole;
    private readonly bool _quiet;
    public event Action? Clicked;

    public SpotlightOverlay(bool quiet)
    {
        _quiet = quiet;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Black;
        Opacity = quiet ? 0 : 0.58;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | 0x00000080; // no activation, no Alt+Tab entry
            return cp;
        }
    }

    public void Cover(Rectangle screenArea, Rectangle? screenHole)
    {
        Bounds = screenArea;
        _hole = Rectangle.Empty;
        var region = new Region(new Rectangle(Point.Empty, screenArea.Size));
        if (screenHole is { } hole)
        {
            _hole = Rectangle.Intersect(Rectangle.Inflate(new Rectangle(hole.X - screenArea.X, hole.Y - screenArea.Y, hole.Width, hole.Height), 6, 6),
                new Rectangle(Point.Empty, screenArea.Size));
            if (!_hole.IsEmpty)
            {
                using var path = Theme.RoundedRect(_hole, 8);
                region.Exclude(path);
            }
        }
        var old = Region;
        Region = region;
        old?.Dispose();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Color.Black);
        if (_hole.IsEmpty) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var ring = new Pen(Theme.AccentHover, 4f);
        using var path = Theme.RoundedRect(Rectangle.Inflate(_hole, 2, 2), 10);
        e.Graphics.DrawPath(ring, path);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!_quiet) Clicked?.Invoke();
    }
}

/// <summary>The tour card: chapters, progress, text, an optional exercise and navigation.</summary>
internal sealed class TourCallout : Form
{
    private const int CardWidth = 430;
    private readonly StudioTour _tour;
    private readonly string[] _chapters;
    private readonly Label[] _chapterLinks;
    private readonly Label _counter = new() { AutoSize = true, ForeColor = Theme.Accent, Font = Theme.UiSmallBold };
    private readonly Label _title = new() { UseMnemonic = false, ForeColor = Theme.TextPrimary, Font = new Font("Segoe UI", 11.5f, FontStyle.Bold) };
    private readonly Label _body = new() { UseMnemonic = false, ForeColor = Theme.TextSecondary, Font = Theme.UiFont };
    private readonly Label _tips = new() { UseMnemonic = false, ForeColor = Theme.TextMuted, Font = Theme.UiFont };
    private readonly Panel _task = new() { BackColor = Theme.BgControl };
    private readonly Label _taskLabel = new() { UseMnemonic = false, AutoSize = false, Font = Theme.UiFont, ForeColor = Theme.TextPrimary, BackColor = Theme.BgControl };
    private readonly CheckBox _startup = new() { AutoSize = true, Text = T("Don't show at startup"), ForeColor = Theme.TextMuted, Font = Theme.UiSmall };
    private readonly DarkButton _back, _next, _skip, _close;
    private readonly System.Windows.Forms.Timer _flash = new() { Interval = 160 };
    private double _progress;
    private int _flashes;
    private bool _closing;
    private string _taskText = "";

    public TourCallout(StudioTour tour, string[] chapters, bool quiet)
    {
        _tour = tour;
        _chapters = chapters;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = Theme.BgSurface;
        ForeColor = Theme.TextPrimary;
        Font = Theme.UiFont;
        if (quiet) Opacity = 0;
        _chapterLinks = chapters.Select(name =>
        {
            // The English chapter name stays the key; only the label is translated.
            var link = new Label { Text = T(name).ToUpper(CultureInfo.CurrentCulture), AutoSize = true, Font = Theme.UiSmallBold, Cursor = Cursors.Hand, ForeColor = Theme.TextHint };
            link.Click += (_, _) => _tour.JumpToChapter(name);
            return link;
        }).ToArray();
        _back = Theme.CreateButton("‹  Back", (_, _) => _tour.Back(), 78, 30);
        _next = Theme.CreateButton("Next  ›", (_, _) => _tour.Next(), 96, 30, primary: true);
        _skip = Theme.CreateButton("Skip tour", (_, _) => _tour.Stop(false), 82, 30);
        _close = Theme.CreateButton("✕", (_, _) => _tour.Stop(false), 28, 26);
        foreach (var button in new[] { _back, _next, _skip, _close }) button.TabStop = false;
        _startup.CheckedChanged += (_, _) => _tour.SetShowAtStartup(!_startup.Checked);
        _task.Controls.Add(_taskLabel);
        Controls.AddRange([.. _chapterLinks, _counter, _close, _title, _body, _tips, _task, _startup, _skip, _back, _next]);
        _flash.Tick += (_, _) =>
        {
            if (++_flashes >= 6) _flash.Stop();
            Invalidate();
        };
        DpiChanged += (_, _) => Relayout();
    }

    protected override bool ShowWithoutActivation => Opacity == 0;

    private int U(int logical) => LogicalToDeviceUnits(logical);

    public void Show(TourStep step, int index, int count, bool showAtStartup)
    {
        foreach (var (link, name) in _chapterLinks.Zip(_chapters))
            link.ForeColor = name == step.Chapter ? Theme.Accent : Theme.TextHint;
        _counter.Text = F("STEP {0} OF {1}", index + 1, count);
        _title.Text = T(step.Title);
        _body.Text = T(step.Body);
        _tips.Text = string.Join("\n", step.Tips.Select(t => "•   " + T(t)));
        _taskText = step.Task == null ? "" : T(step.Task);
        _taskLabel.ForeColor = Theme.TextPrimary;
        _taskLabel.Text = step.Task == null ? "" : T("TRY IT   ·   ") + _taskText;
        _task.Visible = step.Task != null;
        _back.Enabled = index > 0;
        _next.Text = index == count - 1 ? T("Finish  ✓") : T("Next  ›");
        _startup.Checked = !showAtStartup;
        _progress = (index + 1) / (double)count;
        Relayout();
    }

    public void MarkDone()
    {
        _taskLabel.ForeColor = Theme.Accent;
        _taskLabel.Text = T("✓   Nicely done   ·   ") + _taskText;
        Pulse();
    }

    public void Pulse()
    {
        _flashes = 0;
        _flash.Start();
    }

    private void Relayout()
    {
        int width = U(CardWidth), pad = U(20), inner = width - 2 * pad;
        // Ask each label how tall it renders at this width, so no line is ever clipped.
        int Measure(Label label, int w) => label.Text.Length == 0 ? 0 : label.GetPreferredSize(new Size(w, 0)).Height + U(2);

        int x = pad, y = U(16);
        foreach (var link in _chapterLinks)
        {
            link.Location = new Point(x, y);
            x += link.PreferredWidth + U(12);
        }
        _close.Location = new Point(width - _close.Width - U(10), U(10));
        y += U(28);
        _counter.Location = new Point(pad, y);
        y += _counter.PreferredHeight + U(4);
        _title.SetBounds(pad, y, inner, Measure(_title, inner));
        y = _title.Bottom + U(8);
        _body.SetBounds(pad, y, inner, Measure(_body, inner));
        y = _body.Bottom + U(10);
        _tips.SetBounds(pad, y, inner, Measure(_tips, inner));
        y = _tips.Bottom + (_tips.Height > 0 ? U(12) : 0);
        if (_task.Visible)
        {
            int textWidth = inner - U(24);
            int h = Math.Max(Measure(_taskLabel, textWidth), U(18));
            _task.SetBounds(pad, y, inner, h + U(20));
            _taskLabel.SetBounds(U(14), U(10), textWidth, h);
            y = _task.Bottom + U(12);
        }
        _startup.Location = new Point(pad, y + U(4));
        y += U(30);
        _skip.Location = new Point(pad, y);
        _next.Location = new Point(width - pad - _next.Width, y);
        _back.Location = new Point(_next.Left - U(8) - _back.Width, y);
        ClientSize = new Size(width, y + _next.Height + U(18));
        Invalidate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Right:
            case Keys.Enter:
                _tour.Next();
                return true;
            case Keys.Left:
                _tour.Back();
                return true;
            case Keys.Escape:
                _tour.Stop(false);
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    public void CloseNow()
    {
        _closing = true;
        _flash.Stop();
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_closing && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            _tour.Stop(false);
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _flash.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        using (var track = new SolidBrush(Theme.Border))
            g.FillRectangle(track, 0, 0, Width, U(4));
        using (var fill = new SolidBrush(Theme.Accent))
            g.FillRectangle(fill, 0, 0, (int)(Width * _progress), U(4));
        if (_task.Visible)
        {
            using var bar = new SolidBrush(Theme.Accent);
            g.FillRectangle(bar, _task.Left, _task.Top, U(3), _task.Height);
        }
        bool bright = _flash.Enabled && _flashes % 2 == 0;
        using var border = new Pen(bright ? Theme.TextPrimary : Theme.Accent, bright ? 3f : 1.5f);
        g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
    }
}
