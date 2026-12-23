using PrinterMelody.Core;

namespace PrinterMelody.App;

/// <summary>The score on white paper at the width of the window; it grows in height for its scrolling panel.</summary>
internal sealed class SheetMusicView : Control
{
    private Melody _melody = new();
    private SheetLayout? _layout;
    private bool _names;
    private int _highlight = -1;

    /// <summary>Raised with the index of the note or rest clicked.</summary>
    public event Action<int>? NoteClicked;

    public SheetMusicView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
            | ControlStyles.Selectable, true);
        BackColor = Color.White;
        TabStop = true;
    }

    public string Heading { get; private set; } = "";

    internal SheetLayout? Arrangement => _layout;

    public bool ShowNames
    {
        get => _names;
        set
        {
            _names = value;
            Invalidate();
        }
    }

    public void Display(Melody melody, string heading)
    {
        _melody = melody;
        Heading = heading;
        _highlight = -1;
        Relayout();
    }

    /// <summary>The note or rest marked as the one being heard, or -1.</summary>
    public int Highlight
    {
        get => _highlight;
        set
        {
            if (_highlight == value) return;
            InvalidateLine(_highlight);
            _highlight = value;
            InvalidateLine(_highlight);
        }
    }

    /// <summary>Marks the note or rest sounding at a beat of the melody; a negative beat or one past the end clears the mark.</summary>
    public int Follow(double beat)
    {
        Highlight = _layout == null ? -1 : SheetMusic.NoteAt(_layout, beat);
        return _highlight;
    }

    /// <summary>Where a note or rest starts, in beats of the melody.</summary>
    public double BeatOf(int index) => _layout == null ? 0 : SheetMusic.BeatOf(_layout, index);

    /// <summary>The line of music that holds a note, in the view's coordinates.</summary>
    public Rectangle LineBounds(int index)
    {
        if (_layout == null || index < 0 || index >= _layout.Notes.Count) return Rectangle.Empty;
        int top = (int)(_layout.HeaderHeight + _layout.Notes[index].System * _layout.SystemHeight);
        return new Rectangle(0, top, Width, (int)Math.Ceiling(_layout.SystemHeight));
    }

    private void InvalidateLine(int index)
    {
        var bounds = LineBounds(index);
        if (!bounds.IsEmpty) Invalidate(bounds);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Cursor = _layout != null && SheetMusic.NoteAtPoint(_layout, e.Location) >= 0 ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left || _layout == null) return;
        int index = SheetMusic.NoteAtPoint(_layout, e.Location);
        if (index >= 0) NoteClicked?.Invoke(index);
    }

    private void Relayout()
    {
        if (Width <= 0) return;
        _layout = SheetMusic.Arrange(_melody, Width, 9f * DeviceDpi / 96f);
        int height = (int)Math.Ceiling(_layout.Height);
        if (Height != height) Height = height;
        Invalidate();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (_layout == null || Math.Abs(_layout.Width - Width) > 0.5f) Relayout();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Color.White);
        if (_layout == null) return;
        // Only the lines in the damaged area are drawn, so long scores scroll smoothly.
        float systems = Math.Max(0, e.ClipRectangle.Top - _layout.HeaderHeight);
        int first = Math.Max(0, (int)(systems / _layout.SystemHeight));
        int last = (int)Math.Ceiling((e.ClipRectangle.Bottom - _layout.HeaderHeight) / _layout.SystemHeight);
        if (e.ClipRectangle.Top < _layout.HeaderHeight || first == 0)
        {
            SheetMusic.Draw(e.Graphics, _layout, Heading, _names, PointF.Empty, 0, Math.Max(last, 0), header: true, _highlight);
            return;
        }
        SheetMusic.Draw(e.Graphics, _layout, Heading, _names, new PointF(0, _layout.HeaderHeight + first * _layout.SystemHeight),
            first, last - first, header: false, _highlight);
    }
}
