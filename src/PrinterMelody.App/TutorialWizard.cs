using System.Drawing.Drawing2D;

namespace PrinterMelody.App;

/// <summary>
/// Step-by-step dark-theme interactive wizard that disables non-focused sections,
/// keeps the active target container enabled for hands-on exploration, and can be closed anytime via X.
/// </summary>
internal sealed class TutorialWizard
{
    public sealed record Step(string Title, string Description, Control Target, string Placement);

    private readonly Form _owner;
    private readonly Control[] _allSections;
    private readonly List<Step> _steps;
    private int _index;
    private WizardDialog? _dialog;
    private bool _active;

    public bool IsActive => _active;

    public TutorialWizard(Form owner, Control[] allSections, List<Step> steps)
    {
        _owner = owner;
        _allSections = allSections;
        _steps = steps;
    }

    public void Start()
    {
        if (_steps.Count == 0 || _owner.IsDisposed) return;
        Stop();

        _active = true;
        _index = 0;

        _dialog = new WizardDialog(_steps.Count)
        {
            Owner = _owner,
        };
        _dialog.NextClicked += Next;
        _dialog.BackClicked += Back;
        _dialog.CloseRequested += Stop;

        _owner.Move += OwnerBoundsChanged;
        _owner.Resize += OwnerBoundsChanged;

        ShowCurrentStep();
        _dialog.Show(_owner);
    }

    public void Stop()
    {
        if (!_active && _dialog == null) return;
        _active = false;

        _owner.Move -= OwnerBoundsChanged;
        _owner.Resize -= OwnerBoundsChanged;

        // Always restore all sections AND their direct children cleanly
        foreach (var c in _allSections)
        {
            if (c.IsDisposed) continue;
            c.Enabled = true;
            foreach (Control child in c.Controls)
                if (!child.IsDisposed) child.Enabled = true;
        }

        if (_dialog != null)
        {
            var dlg = _dialog;
            _dialog = null;
            try
            {
                dlg.CloseSilent();
                dlg.Dispose();
            }
            catch { }
        }
    }

    private void Next()
    {
        if (_index >= _steps.Count - 1)
        {
            Stop();
            return;
        }
        _index++;
        ShowCurrentStep();
    }

    private void Back()
    {
        if (_index <= 0) return;
        _index--;
        ShowCurrentStep();
    }

    private void OwnerBoundsChanged(object? sender, EventArgs e)
    {
        if (_active && _dialog != null)
            PositionPopup(_steps[_index]);
    }

    private void ShowCurrentStep()
    {
        if (_dialog == null || _owner.IsDisposed) return;
        var step = _steps[_index];

        // Make sure target is visible (e.g. preset library sidebar if toggled off)
        if (!step.Target.Visible)
            step.Target.Visible = true;

        // Restore direct children first, then disable all sections except the active step target
        foreach (var c in _allSections)
        {
            foreach (Control child in c.Controls)
                child.Enabled = true;
            bool keepEnabled = ReferenceEquals(c, step.Target) || c.Contains(step.Target);
            c.Enabled = keepEnabled;
        }

        // If target is inside a container (like _scopeHost inside _deployBar), disable sibling controls inside that parent
        if (step.Target.Parent != null && _allSections.Contains(step.Target.Parent))
        {
            foreach (Control sibling in step.Target.Parent.Controls)
                sibling.Enabled = ReferenceEquals(sibling, step.Target);
        }

        _dialog.UpdateContent(_index, _steps.Count, step.Title, step.Description);
        PositionPopup(step);
    }

    private void PositionPopup(Step step)
    {
        if (_dialog == null || step.Target.IsDisposed) return;

        Rectangle targetScreen;
        try
        {
            var topLeft = step.Target.PointToScreen(Point.Empty);
            targetScreen = new Rectangle(topLeft, step.Target.Size);
        }
        catch
        {
            return;
        }

        var screen = Screen.FromControl(_owner).WorkingArea;
        int gap = 14;
        int x, y;

        switch (step.Placement)
        {
            case "right":
                x = targetScreen.Right + gap;
                y = targetScreen.Top + 28;
                break;
            case "below":
                x = targetScreen.Left + Math.Max(0, (targetScreen.Width - _dialog.Width) / 2);
                y = targetScreen.Bottom + gap;
                break;
            case "above":
                x = targetScreen.Left + Math.Max(0, (targetScreen.Width - _dialog.Width) / 2);
                y = targetScreen.Top - _dialog.Height - gap;
                break;
            case "above-left":
                x = targetScreen.Left;
                y = targetScreen.Top - _dialog.Height - gap;
                break;
            default: // center-overlay fallback
                x = targetScreen.Left + (targetScreen.Width - _dialog.Width) / 2;
                y = targetScreen.Top + 24;
                break;
        }

        x = Math.Clamp(x, screen.Left + 8, Math.Max(screen.Left + 8, screen.Right - _dialog.Width - 8));
        y = Math.Clamp(y, screen.Top + 8, Math.Max(screen.Top + 8, screen.Bottom - _dialog.Height - 8));
        _dialog.Location = new Point(x, y);
    }

    private sealed class WizardDialog : Form
    {
        private readonly Label _stepLbl = new() { AutoSize = true, ForeColor = Theme.Accent, Font = Theme.UiSmallBold };
        private readonly Label _titleLbl = new() { AutoSize = true, UseMnemonic = false, ForeColor = Theme.TextPrimary, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold) };
        private readonly Label _descLbl = new() { UseMnemonic = false, ForeColor = Theme.TextSecondary, Font = Theme.UiFont };
        private readonly DarkButton _btnClose;
        private readonly DarkButton _btnBack;
        private readonly DarkButton _btnNext;
        private readonly Panel _progressFill = new() { BackColor = Theme.Accent, Height = 3 };
        private readonly Panel _progressTrack = new() { BackColor = Theme.Border, Height = 3 };
        private bool _closingSilently;

        public event Action? NextClicked;
        public event Action? BackClicked;
        public event Action? CloseRequested;

        public WizardDialog(int totalSteps)
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            Width = 376;
            Height = 204;
            BackColor = Theme.BgSurface;
            ForeColor = Theme.TextPrimary;
            KeyPreview = true;

            _btnClose = Theme.CreateButton("X", (_, _) => CloseRequested?.Invoke(), width: 26, height: 24);
            _btnClose.Location = new Point(Width - 38, 12);

            _btnBack = Theme.CreateButton("Back", (_, _) => BackClicked?.Invoke(), width: 68, height: 28);
            _btnBack.Location = new Point(Width - 168, Height - 42);

            _btnNext = Theme.CreateButton("Next", (_, _) => NextClicked?.Invoke(), width: 80, height: 28, primary: true);
            _btnNext.Location = new Point(Width - 94, Height - 42);

            var skipBtn = Theme.CreateButton("Skip", (_, _) => CloseRequested?.Invoke(), width: 58, height: 28);
            skipBtn.Location = new Point(14, Height - 42);

            _progressTrack.Location = new Point(0, 0);
            _progressTrack.Width = Width;
            _progressFill.Location = new Point(0, 0);
            _progressTrack.Controls.Add(_progressFill);

            _stepLbl.Location = new Point(16, 15);
            _titleLbl.Location = new Point(16, 33);
            _descLbl.Location = new Point(16, 62);
            _descLbl.Size = new Size(Width - 32, 86);

            Controls.Add(_progressTrack);
            Controls.Add(_stepLbl);
            Controls.Add(_btnClose);
            Controls.Add(_titleLbl);
            Controls.Add(_descLbl);
            Controls.Add(skipBtn);
            Controls.Add(_btnBack);
            Controls.Add(_btnNext);

            UpdateContent(0, totalSteps, "", "");
        }

        public void UpdateContent(int index, int total, string title, string description)
        {
            _stepLbl.Text = $"STEP {index + 1} / {total}";
            _titleLbl.Text = title;
            _descLbl.Text = description;
            _btnBack.Enabled = index > 0;
            _btnNext.Text = index >= total - 1 ? "Finish" : "Next";
            _progressFill.Width = (int)Math.Round(Width * ((index + 1) / (double)Math.Max(1, total)));
            Invalidate();
        }

        public void CloseSilent()
        {
            _closingSilently = true;
            Close();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                CloseRequested?.Invoke();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Enter)
            {
                NextClicked?.Invoke();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_closingSilently)
            {
                e.Cancel = true;
                CloseRequested?.Invoke();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var pen = new Pen(Theme.Accent, 1.5f);
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
    }
}
