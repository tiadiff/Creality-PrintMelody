using System.Drawing.Drawing2D;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

/// <summary>
/// Searchable, filterable dark-theme DAW preset & user-library browser with mini pitch-contour sparklines.
/// Automatically displays both built-in presets and melody files stored in the executable directory.
/// </summary>
internal sealed class PresetBrowserControl : Control
{
    private readonly TextBox _search;
    private readonly ComboBox _category = Theme.CreateComboBox(111);
    private readonly ComboBox _sort = Theme.CreateComboBox(97);
    private readonly DarkButton _load;
    private readonly DarkButton _preview;
    private readonly DarkButton _star;
    private readonly PresetListBox _list;
    private List<MelodyPresets.Preset> _userPresets = new();
    private StudioSession _session = new();
    private readonly MenuHost _menus = new();

    public event Action<MelodyPresets.Preset, bool>? PresetChosen; // true = preview only
    public event Action<MelodyPresets.Preset, string>? ManageRequested;

    public PresetBrowserControl()
    {
        BackColor = Theme.BgSubBar;
        Width = 240;
        _search = Theme.CreateTextBox("", 212);
        _search.PlaceholderText = T("Search melodies…");
        _search.AccessibleName = T("Search library");
        _search.Dock = DockStyle.Fill;
        var searchHost = new Panel { Dock = DockStyle.Top, Height = 33, Padding = new Padding(10, 5, 10, 3) };
        searchHost.Controls.Add(_search);
        var filters = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, Padding = new Padding(10, 2, 0, 0), WrapContents = false };
        _category.Items.AddRange([T("All melodies"), T("Favorites"), T("Recent"), T("Verified"), T("Adapted"), T("My files")]);
        _category.AccessibleName = T("Filter melodies");
        _sort.Items.AddRange([T("Default"), T("Name"), T("Duration"), "BPM"]);
        _sort.AccessibleName = T("Sort melodies");
        _category.SelectedIndex = _sort.SelectedIndex = 0;
        filters.Controls.AddRange([_category, _sort]);
        var header = new Label
        {
            Dock = DockStyle.Top, Height = 26, Text = T("MELODY LIBRARY"), ForeColor = Theme.TextSecondary,
            Font = Theme.UiSmallBold, Padding = new Padding(10, 7, 0, 0),
        };
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 41, Padding = new Padding(9, 6, 0, 0), WrapContents = false };
        _list = new PresetListBox { Dock = DockStyle.Fill, TabStop = true, AccessibleName = T("Melodies. Enter loads, P previews, F favorites.") };
        _preview = Theme.CreateButton("Preview", (_, _) => Choose(true), 65);
        _load = Theme.CreateButton("Load slot", (_, _) => Choose(false), 76, primary: true);
        _star = Theme.CreateButton("☆", (_, _) => Manage("favorite"), 30);
        _star.AccessibleName = T("Toggle favorite");
        var more = Theme.CreateButton("…", (sender, _) => ShowActions((Control)sender!), 29);
        more.AccessibleName = T("Manage selected melody");
        actions.Controls.AddRange([_preview, _load, _star, more]);
        _list.Selected += UpdateActions;
        _list.Activated += Choose;
        _list.Favorite += () => Manage("favorite");
        _list.Menu += () => ShowActions(_list);
        _search.TextChanged += (_, _) => RebuildList();
        _category.SelectedIndexChanged += (_, _) => RebuildList();
        _sort.SelectedIndexChanged += (_, _) => RebuildList();
        Controls.AddRange([_list, actions, filters, searchHost, header]);
        RebuildList();
    }

    private void Choose(bool preview)
    {
        if (_list.Current is { } preset) PresetChosen?.Invoke(preset, preview);
    }

    private void Manage(string command)
    {
        if (_list.Current is { } preset) ManageRequested?.Invoke(preset, command);
    }

    private void ShowActions(Control owner)
    {
        if (_list.Current is not { } preset) return;
        var menu = _menus.Create();
        menu.Items.Add(T("Duplicate to library"), null, (_, _) => ManageRequested?.Invoke(preset, "duplicate"));
        if (MainForm.ManagedFile(preset.FilePath, Path.Combine(AppContext.BaseDirectory, "Melodies")))
        {
            menu.Items.Add(T("Rename…"), null, (_, _) => ManageRequested?.Invoke(preset, "rename"));
            menu.Items.Add(T("Move to Recycle Bin…"), null, (_, _) => ManageRequested?.Invoke(preset, "delete"));
        }
        menu.Show(owner, owner == _list ? owner.PointToClient(MousePosition) : new Point(0, owner.Height));
    }

    private void UpdateActions()
    {
        var selected = _list.Current;
        _preview.Enabled = _load.Enabled = _star.Enabled = selected != null;
        _star.Text = selected != null && _session.Favorites.Contains(selected.Key) ? "★" : "☆";
    }

    public void SetSession(StudioSession session)
    {
        _session = session;
        RebuildList();
    }

    public void SetUserPresets(IEnumerable<MelodyPresets.Preset> presets)
    {
        _userPresets = presets.ToList();
        RebuildList();
    }

    private void RebuildList()
    {
        string query = _search.Text.Trim();
        // A time signature such as 6/8 finds the tunes written in it.
        var all = _userPresets.Concat(MelodyPresets.All).Where(p => p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || query == p.TimeSignature.ToString());
        IEnumerable<MelodyPresets.Preset> matches = _category.SelectedIndex switch
        {
            1 => all.Where(p => _session.Favorites.Contains(p.Key)),
            2 => all.Where(p => _session.Recent.Contains(p.Key)).OrderBy(p => _session.Recent.IndexOf(p.Key)),
            3 => all.Where(p => !p.IsUser && !p.Name.Contains("(ATT)")),
            4 => all.Where(p => !p.IsUser && p.Name.Contains("(ATT)")),
            5 => all.Where(p => p.IsUser),
            _ => all,
        };
        matches = _sort.SelectedIndex switch
        {
            1 => matches.OrderBy(p => p.Name.TrimStart('✓', ' '), StringComparer.CurrentCultureIgnoreCase),
            2 => matches.OrderBy(p => p.Duration),
            3 => matches.OrderBy(p => p.Bpm),
            _ => matches,
        };
        _list.SetItems(matches.ToList(), _session.Favorites);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _menus.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.Border, 1f);
        e.Graphics.DrawLine(pen, Width - 1, 0, Width - 1, Height);
    }

    /// <summary>
    /// What a row of the library holds beyond its title, as its tip and for screen readers: time signature and pickup,
    /// tempo and length, how many notes over what range, and whether it is checked, adapted or a file of yours.
    /// </summary>
    internal static string Details(MelodyPresets.Preset preset)
    {
        string meter = preset.TimeSignature.ToString();
        if (preset.Pickup > 0)
            meter += " · " + (preset.Pickup == 1 ? T("pickup of 1 beat") : F("pickup of {0:0.#} beats", preset.Pickup));
        var lines = new List<string> { preset.Title, F("{0} · {1} BPM · {2:0.0} s", meter, preset.Bpm, preset.Duration) };
        var pitches = preset.Notes.Where(note => !note.IsRest).Select(MelodyCheck.Midi).ToList();
        if (pitches.Count > 0) lines.Add(F("{0} notes · {1}", pitches.Count, NoteNaming.Range(pitches.Min(), pitches.Max())));
        lines.Add(preset.IsUser ? F("Your melody file: {0}", Path.GetFileName(preset.FilePath ?? preset.Name))
            : preset.Name.StartsWith('✓') ? T("Checked note for note against a published transcription.")
            : T("Adapted: the sources disagree, or the tune was changed to suit the buzzer."));
        return string.Join("\n", lines);
    }

    private sealed class PresetListBox : Control
    {
        private int RowHeight => LogicalToDeviceUnits(46);
        private readonly ToolTip _tip = new() { AutoPopDelay = 12000, InitialDelay = 450, ReshowDelay = 120 };
        private List<MelodyPresets.Preset> _items = new();
        private HashSet<string> _favorites = new();
        private int _hoverIdx = -1;
        private int _activeIdx = -1;
        private int _scrollY;
        public MelodyPresets.Preset? Current => _activeIdx >= 0 && _activeIdx < _items.Count ? _items[_activeIdx] : null;
        public event Action? Selected;
        public event Action<bool>? Activated;
        public event Action? Favorite;
        public event Action? Menu;

        public PresetListBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.BgSubBar;
            Cursor = Cursors.Hand;
        }

        public void SetItems(List<MelodyPresets.Preset> items, HashSet<string> favorites)
        {
            string? key = Current?.Key;
            _items = items;
            _favorites = favorites;
            _activeIdx = _items.FindIndex(p => p.Key == key);
            _scrollY = _activeIdx < 0 ? 0 : Math.Clamp(_scrollY, 0, Math.Max(0, items.Count * RowHeight - Height));
            Selected?.Invoke();
            Invalidate();
            // Screen readers read the rows again: the search, filter or sort changed them.
            if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.Reorder, -1);
        }

        private Rectangle RowBounds(int index) => new(0, index * RowHeight - _scrollY, Width, RowHeight);

        /// <summary>Makes a row the current one and scrolls it into view, as the arrow keys do.</summary>
        private void SelectRow(int index)
        {
            if (index < 0 || index >= _items.Count) return;
            _activeIdx = index;
            _scrollY = Math.Max(0, Math.Clamp(_scrollY, Math.Max(0, (_activeIdx + 1) * RowHeight - Math.Max(Height, RowHeight)), _activeIdx * RowHeight));
            Selected?.Invoke();
            Invalidate();
            NotifySelection();
        }

        private void ActivateRow(int index, bool preview)
        {
            SelectRow(index);
            if (_activeIdx == index) Activated?.Invoke(preview);
        }

        private void NotifySelection()
        {
            if (!IsHandleCreated || _activeIdx < 0) return;
            AccessibilityNotifyClients(AccessibleEvents.Selection, _activeIdx);
            if (Focused) AccessibilityNotifyClients(AccessibleEvents.Focus, _activeIdx);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            NotifySelection();
        }

        protected override AccessibleObject CreateAccessibilityInstance() => new ListAccessible(this);

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tip.Dispose();
            base.Dispose(disposing);
        }

        protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (_items.Count == 0) return;
            if (e.KeyCode is Keys.Up or Keys.Down) SelectRow(Math.Clamp(_activeIdx + (e.KeyCode == Keys.Down ? 1 : -1), 0, _items.Count - 1));
            else if (e.KeyCode is Keys.Enter or Keys.P) Activated?.Invoke(e.KeyCode == Keys.P);
            else if (e.KeyCode == Keys.F) Favorite?.Invoke();
            else { base.OnKeyDown(e); return; }
            e.SuppressKeyPress = true;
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
            if (idx == _hoverIdx) return;
            _hoverIdx = idx;
            // The tip follows the row under the pointer: time, tempo, length, range and whether the tune is checked.
            _tip.SetToolTip(this, idx >= 0 ? Details(_items[idx]) : null);
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hoverIdx = -1;
            _tip.SetToolTip(this, null);
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            int idx = IndexAtY(e.Y);
            if (idx < 0) return;
            Focus();
            _activeIdx = idx;
            Selected?.Invoke();
            NotifySelection();
            if (e.Button == MouseButtons.Right) Menu?.Invoke();
            else if (e.Button == MouseButtons.Left)
            {
                if (e.X >= Width - LogicalToDeviceUnits(34)) Activated?.Invoke(true);
                else if (e.Clicks == 2) Activated?.Invoke(false);
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int U(int px) => LogicalToDeviceUnits(px);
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

                string display = p.Title;
                if (_favorites.Contains(p.Key)) display = "★ " + display;
                var titleColor = active ? Theme.TextPrimary : (isAtt ? Theme.TextMuted : Theme.TextSecondary);
                // A time signature other than 4/4 sits in a small tag beside the title, as on the sheet.
                string? meter = p.TimeSignature == TimeSignature.Common ? null : p.TimeSignature.ToString();
                int tagWidth = meter == null ? 0 : TextRenderer.MeasureText(g, meter, Theme.MonoCaption, Size.Empty, TextFormatFlags.NoPadding).Width + U(8);
                TextRenderer.DrawText(g, display, Theme.UiSmallBold,
                    new Rectangle(rowRect.Left + U(8), rowRect.Top + U(4), rowRect.Width - U(38) - (tagWidth > 0 ? tagWidth + U(4) : 0), U(16)),
                    titleColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                if (meter != null)
                {
                    var meterTag = new Rectangle(rowRect.Right - U(30) - tagWidth, rowRect.Top + U(5), tagWidth, U(14));
                    using (var outline = Theme.RoundedRect(meterTag, 3))
                    using (var edge = new Pen(active ? Theme.Accent : Theme.BorderStrong))
                        g.DrawPath(edge, outline);
                    TextRenderer.DrawText(g, meter, Theme.MonoCaption, meterTag, active ? Theme.Accent : Theme.TextMuted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }

                double sec = p.Notes.Sum(n => n.Beats) * (60.0 / Math.Max(1, p.Bpm));
                string tag = p.IsUser ? T("MINE") : (isAtt ? T("ATT") : "OK");
                var metaColor = p.IsUser ? Theme.Accent : (isAtt ? Theme.TextHint : (active ? Theme.Accent : Theme.TextMuted));
                TextRenderer.DrawText(g, $"{p.Bpm} BPM · {sec:0.0}s · {tag}", Theme.MonoCaption,
                    new Rectangle(rowRect.Left + U(8), rowRect.Top + U(21), U(126), U(16)),
                    metaColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

                DrawSparkline(g, p.Notes, new Rectangle(rowRect.Left + U(134), rowRect.Top + U(21), Math.Max(18, rowRect.Width - U(164)), U(14)),
                    (active || p.IsUser) ? Theme.Accent : Theme.BorderStrong);

                var playRect = new Rectangle(rowRect.Right - U(24), rowRect.Top + U(11), U(18), U(18));
                using (var pb = new SolidBrush(hover || active ? Theme.AccentSoft : Theme.BgControl))
                    g.FillEllipse(pb, playRect);
                Point[] tri =
                {
                    new(playRect.Left + U(7), playRect.Top + U(5)),
                    new(playRect.Left + U(7), playRect.Top + U(13)),
                    new(playRect.Left + U(13), playRect.Top + U(9)),
                };
                using (var tb = new SolidBrush(hover || active ? Theme.Accent : Theme.TextMuted))
                    g.FillPolygon(tb, tri);
            }

            if (_items.Count == 0)
            {
                TextRenderer.DrawText(g, T("No saved or matching melodies"), Theme.UiSmall, ClientRectangle, Theme.TextHint,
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

        /// <summary>The library for screen readers: a list whose rows are named items that Load as their default action.</summary>
        private sealed class ListAccessible(PresetListBox list) : ControlAccessibleObject(list)
        {
            public override AccessibleRole Role => AccessibleRole.List;

            public override int GetChildCount() => list._items.Count;

            public override AccessibleObject? GetChild(int index) =>
                index >= 0 && index < list._items.Count ? new RowAccessible(list, this, index) : null;

            public override AccessibleObject? GetSelected() => GetChild(list._activeIdx);

            public override AccessibleObject? GetFocused() => list.Focused ? GetChild(list._activeIdx) ?? this : base.GetFocused();

            public override AccessibleObject? HitTest(int x, int y)
            {
                var point = list.PointToClient(new Point(x, y));
                return list.ClientRectangle.Contains(point) ? GetChild(list.IndexAtY(point.Y)) ?? this : null;
            }
        }

        private sealed class RowAccessible(PresetListBox list, AccessibleObject parent, int index) : AccessibleObject
        {
            private MelodyPresets.Preset? Preset => index < list._items.Count ? list._items[index] : null;

            public override AccessibleObject Parent => parent;
            public override AccessibleRole Role => AccessibleRole.ListItem;
            public override string? Name => Preset?.Title;

            /// <summary>The tip without the title, read after the name.</summary>
            public override string? Description => Preset is { } preset ? string.Join(". ", Details(preset).Split('\n').Skip(1)) : null;

            public override Rectangle Bounds => list.RectangleToScreen(list.RowBounds(index));
            public override string DefaultAction => T("Load slot");

            public override AccessibleStates State
            {
                get
                {
                    var state = AccessibleStates.Selectable | AccessibleStates.Focusable;
                    if (index == list._activeIdx)
                    {
                        state |= AccessibleStates.Selected;
                        if (list.Focused) state |= AccessibleStates.Focused;
                    }
                    if (!list.ClientRectangle.IntersectsWith(list.RowBounds(index))) state |= AccessibleStates.Offscreen;
                    return state;
                }
            }

            public override void DoDefaultAction() => list.ActivateRow(index, preview: false);

            public override void Select(AccessibleSelection flags)
            {
                if ((flags & (AccessibleSelection.TakeSelection | AccessibleSelection.AddSelection | AccessibleSelection.TakeFocus)) != 0)
                    list.SelectRow(index);
            }

            public override AccessibleObject? Navigate(AccessibleNavigation direction) => direction switch
            {
                AccessibleNavigation.Next or AccessibleNavigation.Down => parent.GetChild(index + 1),
                AccessibleNavigation.Previous or AccessibleNavigation.Up => parent.GetChild(index - 1),
                _ => base.Navigate(direction),
            };
        }
    }
}
