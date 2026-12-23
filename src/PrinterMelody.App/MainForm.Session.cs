using System.Text.Json;
using Microsoft.VisualBasic.FileIO;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

internal sealed record SoundPack(int Format, int Active, Melody[] Slots)
{
    internal static SoundPack Capture(int active, IEnumerable<Melody> slots) => new(1, active, slots.Select(m => m.Copy()).ToArray());

    internal void Validate()
    {
        if (Format != 1 || Active is < 0 or > 2 || Slots is not { Length: 3 } || Slots.Any(m => m == null))
            throw new InvalidDataException(T("Expected a three-slot SparkX sound pack."));
        foreach (var slot in Slots) slot.Validate();
    }

    internal static SoundPack Read(string path)
    {
        var pack = JsonSerializer.Deserialize<SoundPack>(File.ReadAllText(path))
            ?? throw new InvalidDataException(T("Not a sound pack."));
        pack.Validate();
        return pack;
    }

    internal void Save(string path)
    {
        Validate();
        StudioSession.WriteAtomic(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

internal sealed record WindowPlacement(int X, int Y, int Width, int Height, bool Maximized)
{
    public Rectangle Bounds => new(X, Y, Width, Height);

    /// <summary>Only restore a window that can still be grabbed on one of the current screens.</summary>
    public static bool IsReachable(Rectangle bounds, IEnumerable<Rectangle> workAreas) =>
        bounds.Width >= 400 && bounds.Height >= 300 && workAreas.Any(area =>
        {
            var visible = Rectangle.Intersect(area, new Rectangle(bounds.X, bounds.Y, bounds.Width, 40));
            return visible.Width >= 160 && visible.Height >= 20;
        });
}

// No connection fields in either a project or its recovery file.
internal sealed class StudioSession
{
    public WindowPlacement? Window { get; set; }
    public bool LibraryOpen { get; set; } = true;
    public bool PrinterOpen { get; set; }
    public double Volume { get; set; } = 0.72;
    // Still written for 1.6, which only knows Soft and Piezo; 1.7 reads ToneMode first.
    public bool PiezoTone { get; set; }
    public string? ToneMode { get; set; }
    public BuzzerProfile? Buzzer { get; set; }
    /// <summary>Hours when the installed sounds stay silent; null when they always play.</summary>
    public QuietHours? Quiet { get; set; }
    /// <summary>Alerts on this PC when a print pauses or ends, while the studio is open.</summary>
    public bool WatchPrints { get; set; }
    /// <summary>The version whose news were shown, so they are shown once after an update.</summary>
    public string? SeenVersion { get; set; }
    public string? Language { get; set; }
    /// <summary>"letters" or "solfege"; null follows the language (Do Re Mi in Italian).</summary>
    public string? NoteNames { get; set; }
    public bool CheckUpdates { get; set; } = true;
    public DateTimeOffset? LastUpdateCheck { get; set; }
    public int Grid { get; set; } = 2;
    public SoundPack? Draft { get; set; }
    public SoundPack? LastSaved { get; set; }
    public int TourDone { get; set; }
    public bool TourAtStartup { get; set; } = true;
    public Melody?[] References { get; set; } = new Melody?[3];
    public bool ShowReference { get; set; } = true;
    // Replaces the 1.5 "ColorByPitch" flag, which was off by default and is no longer read.
    public bool PitchColours { get; set; } = true;
    public HashSet<string> Favorites { get; set; } = new();
    public List<string> Recent { get; set; } = new();

    internal static string Storage => Path.Combine(Path.GetDirectoryName(PrinterPair.SettingsPath)!, "studio-session.json");

    internal static void WriteAtomic(string path, string data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string pending = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(pending, data);
            File.Move(pending, path, overwrite: true);
        }
        finally { File.Delete(pending); }
    }

    internal static StudioSession Read(string path)
    {
        var data = JsonSerializer.Deserialize<StudioSession>(File.ReadAllText(path))
            ?? throw new InvalidDataException(T("No session data found."));
        data.Draft?.Validate();
        data.LastSaved?.Validate();
        if (data.References is not { Length: 3 }) data.References = new Melody?[3];
        foreach (var reference in data.References) reference?.Validate();
        if (data.Favorites == null || data.Recent == null) throw new InvalidDataException(T("Invalid library index."));
        try { data.Buzzer?.Validate(); }
        catch (InvalidDataException) { data.Buzzer = null; } // A damaged calibration only costs the calibration.
        if (data.Quiet is { IsValid: false }) data.Quiet = null;
        return data;
    }

    /// <summary>The language must be known before the first control is built, long before the session opens.</summary>
    internal static string? ReadLanguage(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.TryGetProperty(nameof(Language), out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal PreviewToneMode PreferredTone => Enum.TryParse<PreviewToneMode>(ToneMode, out var mode) && Enum.IsDefined(mode)
        ? mode : PiezoTone ? PreviewToneMode.Piezo : PreviewToneMode.Soft;

    internal void Remember(string key)
    {
        Recent.Remove(key);
        Recent.Insert(0, key);
        if (Recent.Count > 20) Recent.RemoveRange(20, Recent.Count - 20);
    }
}

public sealed partial class MainForm
{
    private static readonly string[] SlotNames = ["START", "END", "ALERT"];
    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 750 };
    private StudioSession _session = new();
    private bool _sessionOpen;

    private static string SlotName(int slot) => T(SlotNames[slot]);
    private bool _recoveryDisabled;
    private const string PackFilter = "SparkX Sound Pack (*.sparkpack)|*.sparkpack";

    private void StartSession()
    {
        bool returning = File.Exists(StudioSession.Storage);
        if (returning)
        {
            try { _session = StudioSession.Read(StudioSession.Storage); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or JsonException or UnauthorizedAccessException)
            {
                // Do not overwrite an unreadable recovery file on exit.
                _recoveryDisabled = true;
            }
        }
        if (_session.Draft is { } draft) _document.Recover(draft, _session.LastSaved);
        _browser.SetSession(_session);
        _pianoRoll.ColorByPitch = _colourButton.Toggled = _session.PitchColours;
        NoteNaming.Use(NoteNaming.Parse(_session.NoteNames));
        RefreshNoteNames();
        RestorePreferences();
        RefreshUserLibrary();
        SwitchSlot(_session.Draft?.Active ?? 0, savePrevious: false);
        _sessionOpen = true;
        _saveTimer.Tick += (_, _) => SaveRecovery();
        SetStatus(_recoveryDisabled ? T("Cannot read recovery data. Use Save Pack to keep your changes.")
            : _session.Draft != null ? T("Session restored. * marks an unsaved slot.") : T("Select a melody to preview, or draw notes on the grid."));
        string version = UpdateChecker.Format(UpdateChecker.CurrentVersion);
        var startup = ChooseStartup(_session, returning, version, DateTimeOffset.Now);
        // Someone new gets the tour instead of the news; someone updating sees them once the tour is out of the way.
        if (startup == StartupAction.WhatsNew || !returning) _session.SeenVersion = version;
        switch (startup)
        {
            case StartupAction.Tour:
                BeginInvoke(StartTour);
                break;
            case StartupAction.WhatsNew:
                ScheduleRecovery();
                BeginInvoke(ShowWhatsNew);
                break;
            case StartupAction.CheckUpdates:
                BeginInvoke(async () => await CheckForUpdatesAsync(manual: false));
                break;
        }
    }

    private void RestorePreferences()
    {
        if (_session.Window is { } placement &&
            WindowPlacement.IsReachable(placement.Bounds, Screen.AllScreens.Select(s => s.WorkingArea)))
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = placement.Bounds;
            if (placement.Maximized) WindowState = FormWindowState.Maximized;
        }
        if (_session.Grid >= 0 && _session.Grid < _snap.Items.Count) _snap.SelectedIndex = _session.Grid;
        _volumeSlider.Value = Math.Clamp(_session.Volume, 0, 1);
        UseBuzzerProfile(_session.Buzzer);
        SetToneMode(_session.PreferredTone, announce: false);
        _libraryOpen = _session.LibraryOpen;
        if (!_overlayLibrary) _browser.Visible = _btnBrowser.Toggled = _libraryOpen;
        ShowDrawer(_session.PrinterOpen);
        if (_session.WatchPrints) StartWatching();
    }

    private void CapturePreferences()
    {
        var normal = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        _session.Window = new WindowPlacement(normal.X, normal.Y, normal.Width, normal.Height, WindowState == FormWindowState.Maximized);
        _session.LibraryOpen = _libraryOpen;
        _session.PrinterOpen = _drawerOpen;
        _session.Volume = _previewer.Volume;
        _session.PiezoTone = _previewer.ToneMode == PreviewToneMode.Piezo;
        _session.ToneMode = _previewer.ToneMode.ToString();
        _session.Grid = _snap.SelectedIndex;
    }

    private bool IsDirty(int i) => _document.IsDirty(i);

    private void UpdateDirtyIndicators()
    {
        for (int i = 0; i < _slotTabs.Length; i++)
        {
            string tab = $"{SlotName(i)} · M{i + 1}" + (IsDirty(i) ? " *" : "");
            if (_slotTabs[i].Text != tab) _slotTabs[i].Text = tab;
            _slotTabs[i].SlotMusic = _document[i];
            _slotTabs[i].Invalidate();
        }
    }

    private void ScheduleRecovery()
    {
        if (!_sessionOpen || _recoveryDisabled) return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private bool SaveRecovery()
    {
        _saveTimer.Stop();
        if (!_sessionOpen || _recoveryDisabled) return !_recoveryDisabled;
        try
        {
            CapturePreferences();
            _session.Draft = _document.Capture();
            _session.LastSaved = _document.CaptureSaved();
            _session.Draft.Validate();
            StudioSession.WriteAtomic(StudioSession.Storage, JsonSerializer.Serialize(_session));
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            SetStatus(F("Autosave failed. Save a pack manually. {0}", ex.Message));
            return false;
        }
    }

    private void ClosingStudio(object? sender, FormClosingEventArgs e)
    {
        // End the tour first so panels it opened are not saved as preferences.
        if (_tour?.IsActive == true && !(IsBusy && e.CloseReason == CloseReason.UserClosing)) _tour.Stop(completed: false);
        if (IsBusy && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            SetStatus(T("Wait until the printer operation finishes before closing."));
            return;
        }
        if (!SaveRecovery() && _document.AnyDirty && e.CloseReason == CloseReason.UserClosing)
            e.Cancel = MessageBox.Show(this, T("Recovery failed. Close without saving your changes?"), T("Unsaved melodies"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes;
    }

    private void SavePack()
    {
        using var dialog = new SaveFileDialog { Filter = T(PackFilter), FileName = "SparkX.sparkpack", DefaultExt = "sparkpack" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        TryFileOperation(() =>
        {
            _document.SaveTo(dialog.FileName);
            UpdateDirtyIndicators();
            ScheduleRecovery();
            SetStatus(F("Saved three slots to {0}.", Path.GetFileName(dialog.FileName)));
        });
    }

    private void OpenPack()
    {
        using var dialog = new OpenFileDialog { Filter = T(PackFilter) };
        if (dialog.ShowDialog(this) == DialogResult.OK) OpenPack(dialog.FileName);
    }

    private void OpenPack(string path)
    {
        TryFileOperation(() =>
        {
            var pack = SoundPack.Read(path);
            if (_document.AnyDirty && MessageBox.Show(this,
                T("Replace all three slots and their undo histories? Choose No to save your current work first."),
                T("Unsaved melodies"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            _document.Open(pack);
            _session.References = new Melody?[3];
            _pianoRoll.ResetHistory();
            SwitchSlot(pack.Active, savePrevious: false);
            SetStatus(F("Opened {0}.", Path.GetFileName(path)));
        });
    }

    private void TryFileOperation(Action action)
    {
        try { action(); }
        catch (OperationCanceledException) { SetStatus("Cancelled."); }
        catch (Exception ex) { SetStatus(F("File operation failed: {0}", ex.Message)); }
    }

    internal static bool ManagedFile(string? path, string library) => !string.IsNullOrWhiteSpace(path)
        && string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(library)), StringComparison.OrdinalIgnoreCase)
        && Path.GetExtension(path).ToLowerInvariant() is ".json" or ".mid" or ".midi";

    private void ManagePreset(MelodyPresets.Preset preset, string action)
    {
        string key = preset.Key;
        if (action == "favorite")
        {
            if (!_session.Favorites.Add(key)) _session.Favorites.Remove(key);
            _browser.SetSession(_session);
            ScheduleRecovery();
            return;
        }
        TryFileOperation(() =>
        {
            if (action == "duplicate")
            {
                var path = MelodyLibrary.Import(UserMelodiesDir, F("{0} copy", preset.Title),
                    MelodyPresets.ToMelody(preset), reuse: false);
                SetStatus(F("Created {0}.", Path.GetFileName(path)));
            }
            else
            {
                if (!ManagedFile(preset.FilePath, UserMelodiesDir)) return;
                var original = preset.FilePath!;
                if (action == "rename")
                {
                    using var dialog = StudioDialog("Rename library melody", 360, 102);
                    var input = Theme.CreateTextBox(preset.Name, 332);
                    input.Location = new Point(14, 15);
                    var ok = Theme.CreateButton("Rename", (_, _) => dialog.DialogResult = DialogResult.OK, 95, primary: true);
                    ok.Location = new Point(251, 56);
                    var cancel = Theme.CreateButton("Cancel", (_, _) => dialog.DialogResult = DialogResult.Cancel, 79);
                    cancel.Location = new Point(166, 56);
                    dialog.Controls.AddRange([input, ok, cancel]);
                    dialog.AcceptButton = ok;
                    dialog.CancelButton = cancel;
                    Theme.ApplyDarkTitleBar(dialog);
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    var name = input.Text.Trim().TrimEnd('.');
                    if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                        throw new InvalidDataException(T("Enter a valid file name."));
                    string next = Path.Combine(UserMelodiesDir, name + Path.GetExtension(original));
                    if (next == original) return;
                    File.Move(original, next, overwrite: false);
                    string nextKey = (preset with { FilePath = next }).Key;
                    if (_session.Favorites.Remove(key)) _session.Favorites.Add(nextKey);
                    int index = _session.Recent.IndexOf(key);
                    if (index >= 0) _session.Recent[index] = nextKey;
                    SetStatus(F("Renamed to {0}.", name));
                }
                else if (action == "delete")
                {
                    if (MessageBox.Show(this, F("Move this file to the Recycle Bin?\n\n{0}", original), T("Delete library melody"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                    FileSystem.DeleteFile(original, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
                    _session.Favorites.Remove(key);
                    _session.Recent.Remove(key);
                    SetStatus("Moved melody to the Recycle Bin.");
                }
            }
            RefreshUserLibrary();
            ScheduleRecovery();
        });
    }
}
