using System.Drawing.Drawing2D;
using PrinterMelody.Core;

namespace PrinterMelody.App;

/// <summary>
/// Searchable, filterable dark-theme DAW preset browser with mini pitch-contour sparklines for every melody.
/// </summary>
internal sealed class PresetBrowserControl : Control
{
    private readonly TextBox _search;
    private readonly DarkButton[] _filters;
    private readonly PresetListBox _list;

    private string _filterMode = "all"; // all | ok | att

    public event Action<MelodyPresets.Preset, bool>? PresetChosen; // (preset, autoPlay)

    public PresetBrowserControl()
    {
        BackColor = Theme.BgSubBar;
        Width = 232;

        _search = new TextBox
        {
            PlaceholderText = "Search presets...",
            Dock = DockStyle.Fill,
            BackColor = Theme.BgControl,
            ForeColor = Theme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            Font = Theme.UiSmall,
        };
        _search.TextChanged += (_, _) => RebuildList();

        var searchHost = new Panel
        {
            Dock = DockStyle.Top,
            Height = 32,
            Padding = new Padding(8, 6, 8, 2),
            BackColor = Theme.BgSubBar,
        };
        searchHost.Controls.Add(_search);

        var filterPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 28,
            Padding = new Padding(8, 2, 8, 2),
            WrapContents = false,
            BackColor = Theme.BgSubBar,
        };

        _filters = new[]
        {
            MakeFilter("All", "all", true, 50),
            MakeFilter("✓ OK", "ok", false, 60),
            MakeFilter("(ATT)", "att", false, 60),
        };
        foreach (var f in _filters) filterPanel.Controls.Add(f);

        var header = new Label
        {
            Dock = DockStyle.Top,
            Height = 24,
            Text = "PRESET LIBRARY",
            ForeColor = Theme.TextHint,
            Font = Theme.UiSmallBold,
            Padding = new Padding(10, 6, 0, 0),
            BackColor = Theme.BgSubBar,
        };

        _list = new PresetListBox { Dock = DockStyle.Fill };
        _list.PresetClicked += (preset, autoPlay) => PresetChosen?.Invoke(preset, autoPlay);

        Controls.Add(_list);
        Controls.Add(filterPanel);
        Controls.Add(searchHost);
        Controls.Add(header);

        RebuildList();
    }

    private DarkButton MakeFilter(string text, string mode, bool active, int width)
    {
        var b = Theme.CreateButton(text, (_, _) =>
        {
            _filterMode = mode;
            foreach (var x in _filters) x.Toggled = false;
            ((DarkButton)_filters.First(x => x.Tag as string == mode)).Toggled = true;
            RebuildList();
        }, width: width, height: 22);
        b.Tag = mode;
        b.IsToggle = true;
        b.Toggled = active;
        b.Font = Theme.UiSmallBold;
        return b;
    }

    private void RebuildList()
    {
        string q = _search.Text.Trim();
        var items = MelodyPresets.All.Where(p =>
        {
            bool isAtt = p.Name.Contains("(ATT)", StringComparison.OrdinalIgnoreCase);
            if (_filterMode == "ok" && isAtt) return false;
            if (_filterMode == "att" && !isAtt) return false;
            if (!string.IsNullOrEmpty(q) && !p.Name.Contains(q, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }).ToList();
        _list.SetItems(items);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.Border, 1f);
        e.Graphics.DrawLine(pen, Width - 1, 0, Width - 1, Height);
    }

    private sealed class PresetListBox : Control
    {
        private const int RowHeight = 46;
        private List<MelodyPresets.Preset> _items = new();
        private int _hoverIdx = -1;
        private int _activeIdx = 0;
        private int _scrollY;

        public event Action<MelodyPresets.Preset, bool>? PresetClicked;

        public PresetListBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.BgSubBar;
            Cursor = Cursors.Hand;
        }

        public void SetItems(List<MelodyPresets.Preset> items)
        {
            _items = items;
            _scrollY = 0;
            _activeIdx = -1;
            Invalidate();
        }

        private int IndexAtY(int y)
        {
            int idx = (y + _scrollY) / RowHeight;
            return (idx >= 0 && idx < _items.Count) ? idx : -1;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int max = Math.Max(0, _items.Count * RowHeight - Height);
            _scrollY = Math.Clamp(_scrollY + (e.Delta > 0 ? -RowHeight : RowHeight), 0, max);
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int idx = IndexAtY(e.Y);
            if (idx != _hoverIdx) { _hoverIdx = idx; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hoverIdx = -1;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            int idx = IndexAtY(e.Y);
            if (idx >= 0)
            {
                _activeIdx = idx;
                bool clickedPlayBtn = e.X >= Width - 34;
                PresetClicked?.Invoke(_items[idx], clickedPlayBtn || e.Clicks >= 2);
                Invalidate();
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            int idx = IndexAtY(e.Y);
            if (idx >= 0)
            {
                _activeIdx = idx;
                PresetClicked?.Invoke(_items[idx], true);
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.BgSubBar);

            for (int i = 0; i < _items.Count; i++)
            {
                int y = i * RowHeight - _scrollY;
                if (y + RowHeight < 0 || y > Height) continue;

                var p = _items[i];
                bool hover = i == _hoverIdx;
                bool active = i == _activeIdx;
                bool isAtt = p.Name.Contains("(ATT)");

                var rowRect = new Rectangle(6, y + 2, Width - 13, RowHeight - 4);
                using (var path = Theme.RoundedRect(rowRect, 5))
                using (var bg = new SolidBrush(active ? Theme.BgControl : (hover ? Color.FromArgb(24, 24, 24) : Theme.BgSubBar)))
                using (var bd = new Pen(active ? Theme.Accent : (hover ? Theme.Border : Color.Transparent), 1f))
                {
                    g.FillPath(bg, path);
                    g.DrawPath(bd, path);
                }

                // Title
                string display = p.Name.Replace("✓ ", "").Replace(" (ATT)", "");
                var titleColor = active ? Theme.TextPrimary : (isAtt ? Theme.TextMuted : Theme.TextSecondary);
                TextRenderer.DrawText(g, display, Theme.UiSmallBold,
                    new Rectangle(rowRect.Left + 8, rowRect.Top + 4, rowRect.Width - 38, 16),
                    titleColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                // Meta line: BPM + duration + status badge
                double sec = p.Notes.Sum(n => n.Beats) * (60.0 / p.Bpm);
                string tag = isAtt ? "ATT" : "OK";
                TextRenderer.DrawText(g, $"{p.Bpm} BPM · {sec:0.0}s · {tag}", new Font("Consolas", 6.75f),
                    new Rectangle(rowRect.Left + 8, rowRect.Top + 19, 118, 14),
                    isAtt ? Theme.TextHint : (active ? Theme.Accent : Theme.TextMuted),
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

                // Mini pitch contour sparkline
                DrawSparkline(g, p.Notes, new Rectangle(rowRect.Left + 126, rowRect.Top + 21, Math.Max(20, rowRect.Width - 156), 14),
                    active ? Theme.Accent : Theme.BorderStrong);

                // Play button glyph
                var playRect = new Rectangle(rowRect.Right - 24, rowRect.Top + 11, 18, 18);
                using (var pb = new SolidBrush(hover || active ? Theme.AccentSoft : Theme.BgControl))
                    g.FillEllipse(pb, playRect);
                Point[] tri =
                {
                    new(playRect.Left + 7, playRect.Top + 5),
                    new(playRect.Left + 7, playRect.Top + 13),
                    new(playRect.Left + 13, playRect.Top + 9),
                };
                using (var tb = new SolidBrush(hover || active ? Theme.Accent : Theme.TextMuted))
                    g.FillPolygon(tb, tri);
            }

            if (_items.Count == 0)
            {
                TextRenderer.DrawText(g, "No matching presets", Theme.UiSmall, ClientRectangle, Theme.TextHint,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        private static void DrawSparkline(Graphics g, Note[] notes, Rectangle area, Color color)
        {
            var pitched = notes.Where(n => !n.IsRest).ToList();
            if (pitched.Count < 2 || area.Width < 12) return;

            var midis = pitched.Select(n => 12 * (n.Octave + 1) + Math.Max(0, Array.IndexOf(Melody.NoteNames, n.Name.ToUpperInvariant()))).ToList();
            int min = midis.Min();
            int max = Math.Max(min + 1, midis.Max());
            var pts = new PointF[midis.Count];
            for (int i = 0; i < midis.Count; i++)
            {
                float x = area.Left + (float)(i / (double)(midis.Count - 1) * area.Width);
                float y = area.Bottom - (float)((midis[i] - min) / (double)(max - min) * area.Height);
                pts[i] = new PointF(x, y);
            }
            using var pen = new Pen(color, 1.1f);
            g.DrawLines(pen, pts);
        }
    }
}
