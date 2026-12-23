using System.Diagnostics;
using System.Drawing.Drawing2D;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

// Updates, language and the buzzer calibration: everything that talks to the world outside the editor.
public sealed partial class MainForm
{
    private readonly Lazy<UpdateChecker> _updates = new(() => new UpdateChecker());
    private ReleaseInfo? _newRelease;
    private bool _checkingUpdates;

    // --- Updates ---

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (_offline || _checkingUpdates || _closing.IsCancellationRequested) return;
        _checkingUpdates = true;
        if (manual) SetStatus(T("Checking for updates…"));
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var release = await _updates.Value.FindUpdateAsync(UpdateChecker.CurrentVersion, timeout.Token);
            if (IsDisposed || _closing.IsCancellationRequested) return;
            _session.LastUpdateCheck = DateTimeOffset.Now;
            ScheduleRecovery();
            ShowUpdate(release);
            if (release != null)
                SetStatus(F("PrintMelody {0} is available. Open ? to download it.", UpdateChecker.Format(release.Version)));
            else if (manual)
                SetStatus(F("PrintMelody {0} is up to date.", UpdateChecker.Format(UpdateChecker.CurrentVersion)));
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            if (manual && !_closing.IsCancellationRequested) SetStatus(F("Could not check for updates: {0}", ex.Message));
        }
        finally
        {
            _checkingUpdates = false;
        }
    }

    internal void ShowUpdate(ReleaseInfo? release)
    {
        _newRelease = release;
        _helpButton.IsToggle = _helpButton.Toggled = release != null;
        Tip(_helpButton, release != null
            ? F("PrintMelody {0} is available · click to download", UpdateChecker.Format(release.Version))
            : T("Help · F1 shortcuts · tour"));
    }

    private void OpenRelease(string url)
    {
        if (!UpdateChecker.IsReleasePage(url)) url = UpdateChecker.ReleasesPage;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            SetStatus(F("Cannot open the browser: {0}", ex.Message));
        }
    }

    private void ToggleUpdateChecks()
    {
        _session.CheckUpdates = !_session.CheckUpdates;
        ScheduleRecovery();
        SetStatus(_session.CheckUpdates
            ? T("PrintMelody looks for a new version once a day. Only the version number is sent to GitHub.")
            : T("Automatic update checks are off. ? → Check for updates still works."));
    }

    // --- Language ---

    private static string LanguageName(string? code) => code switch
    {
        Localizer.English => "English",
        Localizer.Italian => "Italiano",
        _ => T("Windows language"),
    };

    private void ChooseLanguage(string? code)
    {
        if (_session.Language == code) return;
        _session.Language = code;
        ScheduleRecovery();
        string next = Localizer.Resolve(code, System.Globalization.CultureInfo.CurrentUICulture);
        if (next == Localizer.Language)
        {
            SetStatus(F("Language: {0}.", LanguageName(code)));
            return;
        }
        bool restart = !IsBusy && MessageBox.Show(this,
            T("The new language is used after a restart. Restart PrintMelody now? Your work is kept."),
            LanguageName(code), MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        if (restart)
        {
            SaveRecovery();
            Application.Restart();
        }
        else SetStatus(T("The new language is used the next time PrintMelody starts."));
    }

    private static string NoteNameSample(NoteNameStyle style) => style == NoteNameStyle.Solfege ? "Do Re Mi" : "C D E";

    private void NoteNameItems(ContextMenuStrip menu)
    {
        foreach (var style in new[] { NoteNameStyle.Letters, NoteNameStyle.Solfege })
        {
            string tick = NoteNaming.Solfege == (style == NoteNameStyle.Solfege) ? "✓  " : "";
            AddItem(menu, tick + F("Note names · {0}", NoteNameSample(style)), () => ChooseNoteNames(style));
        }
    }

    /// <summary>
    /// Only what people read changes: the keyboard, the notes, menus and reports. Choosing what the language
    /// picks anyway stores no preference, so switching the language later still brings its own names.
    /// </summary>
    internal void ChooseNoteNames(NoteNameStyle style)
    {
        bool languageDefault = (style == NoteNameStyle.Solfege) == (Localizer.Language == Localizer.Italian);
        var chosen = languageDefault ? NoteNameStyle.Auto : style;
        _session.NoteNames = NoteNaming.Store(chosen);
        NoteNaming.Use(chosen);
        ScheduleRecovery();
        RefreshNoteNames();
        SetStatus(F("Note names: {0}.", NoteNameSample(style)));
    }

    private void RefreshNoteNames()
    {
        int root = _scaleRoot.SelectedIndex;
        _scaleRoot.BeginUpdate();
        for (int pitch = 0; pitch < 12; pitch++) _scaleRoot.Items[pitch] = NoteNaming.Pitch(pitch);
        _scaleRoot.EndUpdate();
        _scaleRoot.SelectedIndex = root;
        _pianoRoll.Invalidate();
    }

    private void LanguageItems(ContextMenuStrip menu)
    {
        foreach (string? code in new string?[] { null, Localizer.English, Localizer.Italian })
        {
            string tick = _session.Language == code ? "✓  " : "";
            AddItem(menu, tick + F("Language · {0}", LanguageName(code)), () => ChooseLanguage(code));
        }
    }

    // --- Buzzer calibration ---

    private async Task CalibrateAsync()
    {
        if (!MicrophoneRecorder.Available)
        {
            SetStatus(T("No microphone found. Connect one, or allow desktop apps to use it in Windows settings."));
            return;
        }
        CalibrationResult? measured = null;
        var job = PrinterJob.Calibrate(CalibrationPlan.Default, () => new MicrophoneRecorder(), result => measured = result);
        bool done = await RunAsync(job);
        if (measured == null || IsDisposed) return;
        if (done && measured.Profile is { } profile)
        {
            _session.Buzzer = profile;
            UseBuzzerProfile(profile);
            SetToneMode(PreviewToneMode.Buzzer, announce: false);
            ScheduleRecovery();
        }
        using var dialog = BuildCalibrationDialog(measured);
        dialog.ShowDialog(this);
    }

    private void ForgetCalibration()
    {
        _session.Buzzer = null;
        UseBuzzerProfile(null);
        ScheduleRecovery();
        SetStatus(T("Calibration removed. The Buzzer preview and the sweet spot use the estimate again."));
    }

    /// <summary>
    /// The Buzzer preview, the keyboard's sweet-spot stripe and Centre in sweet spot follow the measured buzzer,
    /// or the estimate without a calibration.
    /// </summary>
    private void UseBuzzerProfile(BuzzerProfile? profile)
    {
        _previewer.Profile = profile ?? BuzzerProfile.Estimated;
        var (low, high) = _previewer.Profile.LoudestOctave();
        _pianoRoll.SetSweetSpot(low, high);
    }

    internal Form BuildCalibrationDialog(CalibrationResult result)
    {
        var dialog = StudioDialog("Buzzer calibration", 560, 384);
        var chart = new Panel { Location = new Point(16, 16), Size = new Size(528, 236), BackColor = Theme.BgCanvas };
        chart.Paint += (_, e) => DrawResponse(e.Graphics, chart.ClientRectangle, result);
        var usable = result.Points.Where(p => p.SignalToNoise >= BuzzerCalibration.MinimumSignalToNoise).ToArray();
        string summary = result.Profile is { } profile
            ? F("Loudest near {0:0} Hz. {1} of {2} test tones were clear (signal {3:0}–{4:0} dB above the room). The Buzzer preview now follows this curve.",
                profile.LoudestHz, usable.Length, result.Points.Count, usable.Min(p => p.SignalToNoise), usable.Max(p => p.SignalToNoise))
              + " " + F("Its loudest octave, {0}–{1}, is now marked on the keyboard and used by Centre in sweet spot and the melody check.",
                NoteNaming.Of(profile.LoudestOctave().Low), NoteNaming.Of(profile.LoudestOctave().High))
            : result.Problem ?? T("The calibration did not finish.");
        var note = new Label
        {
            Text = summary, Location = new Point(16, 262), Size = new Size(528, 72), UseMnemonic = false,
            ForeColor = result.Profile != null ? Theme.TextSecondary : Color.Goldenrod,
        };
        var close = Theme.CreateButton("Close", (_, _) => dialog.DialogResult = DialogResult.Cancel, 80, 30, primary: true);
        close.Location = new Point(464, 342);
        dialog.Controls.AddRange([chart, note, close]);
        dialog.CancelButton = close;
        dialog.AcceptButton = close;
        Theme.ApplyDarkTitleBar(dialog);
        return dialog;
    }

    /// <summary>Level against frequency on a log scale: measured points, the resulting curve and the estimate.</summary>
    private static void DrawResponse(Graphics g, Rectangle area, CalibrationResult result)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        const double low = 220, high = 2400, top = 3, bottom = -36;
        var plot = Rectangle.FromLTRB(area.Left + 44, area.Top + 12, area.Right - 12, area.Bottom - 26);
        float X(double hz) => plot.Left + (float)(Math.Log(hz / low) / Math.Log(high / low) * plot.Width);
        float Y(double db) => plot.Top + (float)((top - Math.Clamp(db, bottom, top)) / (top - bottom) * plot.Height);

        // The loudest octave of the measured curve, or of the estimate when the measurement failed.
        var (sweetLow, sweetHigh) = (result.Profile ?? BuzzerProfile.Estimated).LoudestOctave();
        double sweetFrom = CalibrationPlan.Frequency(sweetLow), sweetTo = CalibrationPlan.Frequency(sweetHigh);
        using (var sweet = new SolidBrush(Theme.AccentSoft))
            g.FillRectangle(sweet, X(sweetFrom), plot.Top, X(sweetTo) - X(sweetFrom), plot.Height);
        using var grid = new Pen(Theme.GridBeat);
        foreach (var (name, hz) in new[] { ("C4", 261.63), ("C5", 523.25), ("C6", 1046.5), ("C7", 2093.0) })
        {
            g.DrawLine(grid, X(hz), plot.Top, X(hz), plot.Bottom);
            TextRenderer.DrawText(g, name, Theme.UiSmallBold, new Point((int)X(hz) - 8, plot.Bottom + 6), Theme.TextMuted);
        }
        for (int db = 0; db >= bottom; db -= 12)
        {
            g.DrawLine(grid, plot.Left, Y(db), plot.Right, Y(db));
            TextRenderer.DrawText(g, $"{db} dB", Theme.MonoCaption, new Point(area.Left + 4, (int)Y(db) - 6), Theme.TextMuted);
        }

        void Curve(BuzzerProfile profile, Pen pen)
        {
            var points = Enumerable.Range(0, 120).Select(i => low * Math.Pow(high / low, i / 119.0))
                .Select(hz => new PointF(X(hz), Y(profile.GainDb(hz)))).ToArray();
            g.DrawLines(pen, points);
        }
        using (var estimate = new Pen(Theme.TextHint, 1.2f) { DashStyle = DashStyle.Dash })
            Curve(BuzzerProfile.Estimated, estimate);
        if (result.Profile is { } measured)
        {
            using var line = new Pen(Theme.Accent, 2f);
            Curve(measured, line);
        }

        double loudest = result.Points.Where(p => p.SignalToNoise >= BuzzerCalibration.MinimumSignalToNoise)
            .Select(p => p.LevelDb).DefaultIfEmpty(result.Points.Count > 0 ? result.Points.Max(p => p.LevelDb) : 0).Max();
        foreach (var point in result.Points)
        {
            bool clear = point.SignalToNoise >= BuzzerCalibration.MinimumSignalToNoise;
            using var dot = new SolidBrush(clear ? Theme.Accent : Color.Salmon);
            float x = X(point.Hz), y = Y(point.LevelDb - loudest);
            g.FillEllipse(dot, x - 4, y - 4, 8, 8);
        }
        TextRenderer.DrawText(g, T("— measured     - - estimate     ● test tone"), Theme.UiSmall,
            new Point(plot.Left + 6, plot.Top + 4), Theme.TextMuted);
    }
}
