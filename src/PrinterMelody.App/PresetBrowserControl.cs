using System.Drawing.Drawing2D;
using PrinterMelody.Core;

namespace PrinterMelody.App;

/// <summary>
/// Searchable, filterable dark-theme DAW preset & user-library browser with mini pitch-contour sparklines.
/// Automatically displays both built-in presets and melody files stored in the executable directory.
/// </summary>
internal sealed class PresetBrowserControl : Control
{
    private readonly TextBox _search;
    private readonly DarkButton[] _filters;
    private readonly PresetListBox _list;

    private List<MelodyPresets.Preset> _userPresets = new();
    private string _filterMode = "all"; // all | ok | att | user

    public event Action<MelodyPresets.Preset, bool>? PresetChosen; // (preset, autoPlay)
    public event Action<MelodyPresets.Preset>? UserPresetDeleteRequested;

    public PresetBrowserControl()
    {
        BackColor = Theme.BgSubBar;
        Width = 240;

        _search = new TextBox
        {
            PlaceholderText = "Search presets and saved...",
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
            Padding = new Padding(8, 2, 6, 2),
            WrapContents = false,
            BackColor = Theme.BgSubBar,
        };

        _filters = new[]
        {
            MakeFilter("All", "all", true, 42),
            MakeFilter("✓ OK", "ok", false, 52),
            MakeFilter("ATT", "att", false, 44),
            MakeFilter("USER", "user", false, 50),
        };
        foreach (var f in _filters) filterPanel.Controls.Add(f);

        var header = new Label
        {
            Dock = DockStyle.Top,
            Height = 24,
            Text = "MELODY LIBRARY",
            ForeColor = Theme.TextHint,
            Font = Theme.UiSmallBold,
            Padding = new Padding(10, 6, 0, 0),
            BackColor = Theme.BgSubBar,
        };

        _list = new PresetListBox { Dock = DockStyle.Fill };
        _list.PresetClicked += (preset, autoPlay) => PresetChosen?.Invoke(preset, autoPlay);
        _list.DeleteRequested += preset => UserPresetDeleteRequested?.Invoke(preset);

        Controls.Add(_list);
        Controls.Add(filterPanel);
        Controls.Add(searchHost);
        Controls.Add(header);

        RebuildList();
    }

    public void SetUserPresets(IEnumerable<MelodyPresets.Preset> userPresets)
    {
        _userPresets = userPresets.ToList();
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
        b.Font = new Font("Segoe UI", 6.75f, FontStyle.Bold);
        return b;
    }

    private void RebuildList()
    {
        string q = _search.Text.Trim();
        var combined = _userPresets.Concat(MelodyPresets.All);
        var items = combined.Where(p =>
        {
            bool isAtt = !p.IsUser && p.Name.Contains("(ATT)", StringComparison.OrdinalIgnoreCase);
            if (_filterMode == "ok" && (isAtt || p.IsUser)) return false;
            if (_filterMode == "att" && !isAtt) return false;
            if (_filterMode == "user" && !p.IsUser) return false;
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
        private int _activeIdx = -1;
        private int _scrollY;
        private readonly ContextMenuStrip _userMenu = new();
        private MelodyPresets.Preset? _contextTarget;

        public event Action<MelodyPresets.Preset, bool>? PresetClicked;
        public event Action<MelodyPresets.Preset>? DeleteRequested;

        public PresetListBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.BgSubBar;
            Cursor = Cursors.Hand;

            var delItem = new ToolStripMenuItem("Delete saved file");
            delItem.Click += (_, _) =>
            {
                if (_contextTarget != null)
                    DeleteRequested?.Invoke(_contextTarget);
            };
            _userMenu.BackColor = Theme.BgSurface;
            _userMenu.ForeColor = Theme.TextPrimary;
            _userMenu.Items.Add(delItem);
        }

        public void SetItems(List<MelodyPresets.Preset> items)
        {
            _items = items;
            int max = Math.Max(0, _items.Count * RowHeight - Height);
            _scrollY = Math.Clamp(_scrollY, 0, max);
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
            if (idx < 0) return;

            if (e.Button == MouseButtons.Right && _items[idx].IsUser)
            {
                _contextTarget = _items[idx];
                _userMenu.Show(this, e.Location);
                return;
            }

            if (e.Button != MouseButtons.Left) return;
            _activeIdx = idx;
            bool clickedPlayBtn = e.X >= Width - 34;
            PresetClicked?.Invoke(_items[idx], clickedPlayBtn || e.Clicks >= 2);
            Invalidate();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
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
                bool isAtt = !p.IsUser && p.Name.Contains("(ATT)");

                var rowRect = new Rectangle(6, y + 2, Width - 13, RowHeight - 4);
                using (var path = Theme.RoundedRect(rowRect, 5))
                using (var bg = new SolidBrush(active ? Theme.BgControl : (hover ? Color.FromArgb(24, 24, 24) : Theme.BgSubBar)))
                using (var bd = new Pen(active ? Theme.Accent : (hover ? Theme.Border : Color.Transparent), 1f))
                {
                    g.FillPath(bg, path);
                    g.DrawPath(bd, path);
                }

                string display = p.Name.Replace("✓ ", "").Replace(" (ATT)", "");
                var titleColor = active ? Theme.TextPrimary : (isAtt ? Theme.TextMuted : Theme.TextSecondary);
                TextRenderer.DrawText(g, display, Theme.UiSmallBold,
                    new Rectangle(rowRect.Left + 8, rowRect.Top + 4, rowRect.Width - 38, 16),
                    titleColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                double sec = p.Notes.Sum(n => n.Beats) * (60.0 / Math.Max(1, p.Bpm));
                string tag = p.IsUser ? "USER" : (isAtt ? "ATT" : "OK");
                var metaColor = p.IsUser ? Theme.Accent : (isAtt ? Theme.TextHint : (active ? Theme.Accent : Theme.TextMuted));
                TextRenderer.DrawText(g, $"{p.Bpm} BPM · {sec:0.0}s · {tag}", new Font("Consolas", 6.5f),
                    new Rectangle(rowRect.Left + 8, rowRect.Top + 19, 126, 14),
                    metaColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

                DrawSparkline(g, p.Notes, new Rectangle(rowRect.Left + 134, rowRect.Top + 21, Math.Max(18, rowRect.Width - 164), 14),
                    (active || p.IsUser) ? Theme.Accent : Theme.BorderStrong);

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
                TextRenderer.DrawText(g, "No saved or matching melodies", Theme.UiSmall, ClientRectangle, Theme.TextHint,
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
