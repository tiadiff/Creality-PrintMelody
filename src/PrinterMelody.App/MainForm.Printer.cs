using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text.Json;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

// Per Windows user, outside the executable folder and the melody library. No user/password.
internal sealed record PrinterPair(PrinterEndpoint Printer, string HostKey,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool Manual = false)
{
    /// <summary>Fingerprint of this PC's sign-in key once the printer with <see cref="HostKey"/> accepted it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ClientKey { get; init; }

    internal static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SparkXMelodyStudio", "printer.json");

    internal static PrinterPair? Load(string path)
    {
        if (!File.Exists(path)) return null;
        var saved = JsonSerializer.Deserialize<PrinterPair>(File.ReadAllText(path));
        if (saved?.Printer == null || string.IsNullOrWhiteSpace(saved.HostKey) ||
            !IPAddress.TryParse(saved.Printer.Address, out var ip) || !LocalLan.IsPrivate(ip))
            throw new InvalidDataException(T("Invalid printer profile."));
        return saved;
    }

    internal void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}

public sealed partial class MainForm
{
    private static string LanHelp => T("No Moonraker reply. Check power, port 7125 and LAN access. 2.4 and 5 GHz can share a LAN; check guest Wi-Fi, AP isolation or separate VLANs.");
    private readonly DiscoveryHelper _discovery = new();
    private readonly CancellationTokenSource _closing = new();
    private readonly System.Windows.Forms.Timer _networkTimer = new();
    private readonly SshKeyStore _keys = new(SshKeyStore.DefaultFolder);
    private OperationLog _log = OperationLog.None;
    private PrinterController _printer = null!;
    private CancellationTokenSource? _search;
    private PrinterPair? _pair;
    private PrinterEndpoint? _selectedPrinter;
    private bool _updatingAddress;
    private bool _manualAddress;
    private bool _invalidProfile;
    private string _loggedState = "";

    private readonly Label _printerStatus = new() { UseMnemonic = false };
    private DarkButton _reconnect = null!;
    private Control _printerActions = null!;

    private bool IsBusy => _printer.IsBusy;

    private static Color ToneColor(ConnectionTone tone) => tone switch
    {
        ConnectionTone.Busy => Color.DeepSkyBlue,
        ConnectionTone.Ready => Theme.Accent,
        ConnectionTone.Printing => Color.Goldenrod,
        ConnectionTone.Warning => Color.Orange,
        ConnectionTone.Error => Color.Salmon,
        _ => Theme.TextMuted,
    };

    private void SetConnectionState(string state, string detail, ConnectionTone tone)
    {
        if (_closing.IsCancellationRequested) return;
        string mode = _manualAddress ? T("MANUAL") : T("AUTO");
        _printerStatus.Text = $"●  {state.ToUpper(CultureInfo.CurrentCulture)}   /   {mode}    {detail}";
        _printerStatus.ForeColor = ToneColor(tone);
        Tip(_printerStatus, detail);
        // Transient states (checking, searching) would only add noise to the log.
        if (tone != ConnectionTone.Busy && state != _loggedState)
        {
            _loggedState = state;
            _log.Write("State", _selectedPrinter?.ToString() ?? "", state, detail: detail);
        }
    }

    private void ShowDiagnostics()
    {
        MessageBox.Show(this, $"{_printerStatus.Text}\n\n" +
            T("1. Make sure the printer is on and connected to the same LAN. 2.4 GHz and 5 GHz can work together.") + "\n\n" +
            T("2. Check guest Wi-Fi, client isolation and VLAN rules. Moonraker needs port 7125. Type a private IP for manual mode or clear it for Auto.") + "\n\n" +
            T("3. Reconnect verifies Moonraker without sending a password. SSH requires root access on port 22. Verify the SSH fingerprint on first use.") + "\n\n" +
            T("4. After a change of device use Find. Only pair a new key after verifying its identity.") + "\n\n" +
            F("Every printer operation is recorded, without passwords, in {0}", _log.Folder),
            T("Printer diagnostics"), MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(OperationLog.DefaultFolder);
            Process.Start(new ProcessStartInfo(OperationLog.DefaultFolder) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            SetStatus(F("Cannot open the log folder: {0}", ex.Message));
        }
    }

    private async Task ReconnectAsync()
    {
        if (IsBusy || _search != null) return;
        await DiscoverAsync(manual: false);
    }

    private void SetPrintState(PrinterEndpoint printer, bool printing)
    {
        // While the print alerts follow a print, the strip already shows its progress.
        if (printing && _session.WatchPrints && _printWatch.Last?.Active == true) return;
        var (state, detail, tone) = PrinterController.PrintState(printer, printing);
        SetConnectionState(state, detail, tone);
    }

    private void StartPrinterDiscovery()
    {
        _host.PlaceholderText = T("Auto");
        Tip(_host, T("Auto-discover on local Wi-Fi or Ethernet. Type a private IPv4 address to override, clear to reset.") + " " + LanHelp);
        try
        {
            _pair = PrinterPair.Load(PrinterPair.SettingsPath);
            if (_pair != null)
            {
                _manualAddress = _pair.Manual;
                SetPrinter(_pair.Printer, keepMode: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            _invalidProfile = true;
        }
        UpdateSignInHint();

        _host.TextChanged += (_, _) =>
        {
            if (_updatingAddress) return;
            _search?.Cancel();
            _manualAddress = _host.Text.Trim().Length > 0;
            RememberAddressMode();
            SetConnectionState(T("Not checked"), _manualAddress ? T("Reconnect to verify this address") : T("Automatic discovery enabled"), ConnectionTone.Muted);
            if (!_manualAddress) ScheduleDiscovery(1200);
        };
        _networkTimer.Tick += async (_, _) =>
        {
            _networkTimer.Stop();
            if (!IsBusy && _search == null && (!_manualAddress || _pair?.Printer.Address == _host.Text.Trim()))
                await DiscoverAsync(manual: false);
            else ScheduleDiscovery(60000);
        };
        NetworkChange.NetworkAddressChanged += NetworkAddressChanged;
        ScheduleDiscovery(1000);
    }

    private void StopPrinterDiscovery()
    {
        NetworkChange.NetworkAddressChanged -= NetworkAddressChanged;
        _networkTimer.Dispose();
        _search?.Cancel();
        _closing.Cancel();
        _closing.Dispose();
    }

    private void NetworkAddressChanged(object? sender, EventArgs e)
    {
        if (!IsHandleCreated || IsDisposed) return;
        try
        {
            BeginInvoke(() =>
            {
                if (_closing.IsCancellationRequested || _manualAddress) return;
                _search?.Cancel();
                ScheduleDiscovery(2500); // Let Windows finish assigning the new DHCP lease.
            });
        }
        catch (InvalidOperationException) { /* Window closed during the callback. */ }
    }

    private void ScheduleDiscovery(int delayMs)
    {
        if (_closing.IsCancellationRequested) return;
        _networkTimer.Stop();
        _networkTimer.Interval = delayMs;
        _networkTimer.Start();
    }

    private void RememberAddressMode()
    {
        if (_pair == null || _pair.Manual == _manualAddress) return;
        if (_manualAddress && _pair.Printer.Address != _host.Text.Trim()) return;
        var changed = _pair with { Manual = _manualAddress };
        try
        {
            changed.Save(PrinterPair.SettingsPath);
            _pair = changed;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            SetStatus(T("Address preference could not be saved."));
        }
    }

    private void SetPrinter(PrinterEndpoint printer, bool keepMode = false)
    {
        _selectedPrinter = printer;
        if (!keepMode) _manualAddress = false;
        _updatingAddress = true;
        try { _host.Text = printer.Address; }
        finally { _updatingAddress = false; }
    }

    private Task FindOrCancelAsync()
    {
        if (_search == null) return DiscoverAsync(manual: true);
        _search.Cancel();
        SetConnectionState(T("Stopped"), T("Discovery cancelled."), ConnectionTone.Muted);
        return Task.CompletedTask;
    }

    private async Task DiscoverAsync(bool manual)
    {
        if (IsBusy || _search != null) return;
        _networkTimer.Stop();
        using var search = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        _search = search;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(search.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(35));
        var previous = _selectedPrinter;
        int nextCheck = 300000; // Back off if the printer is sleeping or the LAN is isolated.
        _btnFindIp.Text = T("Stop");
        _reconnect.Enabled = false;
        SetConnectionState(T("Searching"), T("Checking local Moonraker devices…"), ConnectionTone.Busy);
        try
        {
            var found = !manual && _manualAddress
                ? new[] { await ResolvePrinterAsync(deadline.Token) }
                : await Task.Run(() => _discovery.FindAsync(previous, manual, deadline.Token));
            search.Token.ThrowIfCancellationRequested();
            var match = !manual && _manualAddress ? found[0] : DiscoveryHelper.Match(previous, found);
            if (manual && found.Count > 0 && (found.Count > 1 || _pair != null || _invalidProfile))
            {
                match = PickPrinter(found, match);
                if (match == null)
                {
                    SetConnectionState(T("Stopped"), T("Selection cancelled."), ConnectionTone.Muted);
                    return;
                }
            }
            else if (manual && found.Count == 1) match = found[0];

            if (match == null)
            {
                SetConnectionState(found.Count == 0 ? T("Offline") : T("Choose device"),
                    found.Count == 0 ? T("No reply · see Diagnostics") : T("Click Find to select a printer"), ConnectionTone.Error);
                return;
            }
            SetPrinter(match, keepMode: !manual);
            if (manual) RememberAddressMode();
            bool printing = await PrinterClient.ReadPrintingAsync(match.Address, deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            SetPrintState(match, printing);
            nextCheck = 60000;
            if (manual || previous?.Address != match.Address) SetStatus(F("Moonraker: {0}.", match));
        }
        catch (OperationCanceledException) when (search.IsCancellationRequested) { }
        catch (OperationCanceledException) { SetConnectionState(T("Offline"), T("Timed out · see Diagnostics"), ConnectionTone.Error); }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            SetConnectionState(T("Authentication"), T("Moonraker denied access"), ConnectionTone.Warning);
        }
        catch (UnauthorizedAccessException ex) { SetConnectionState(T("Authentication"), ex.Message, ConnectionTone.Warning); }
        catch (Exception ex)
        {
            if (!search.IsCancellationRequested) SetConnectionState(T("Offline"), ex.Message, ConnectionTone.Error);
        }
        finally
        {
            _search = null;
            if (!_closing.IsCancellationRequested)
            {
                _btnFindIp.Text = T("Find");
                _reconnect.Enabled = !IsBusy;
                if (!_networkTimer.Enabled) ScheduleDiscovery(nextCheck);
            }
        }
    }

    private PrinterEndpoint? PickPrinter(IReadOnlyList<PrinterEndpoint> options, PrinterEndpoint? match)
    {
        using var dialog = StudioDialog("Choose a Moonraker printer", 415, 135);
        var devices = Theme.CreateComboBox(384);
        devices.Location = new Point(14, 14);
        foreach (var device in options) devices.Items.Add(device);
        devices.SelectedItem = match ?? (options.Count == 1 ? options[0] : null);
        var pairAgain = new CheckBox
        {
            Location = new Point(14, 52), AutoSize = true,
            Text = T("Pair a different printer or verify a new SSH host key"),
            Visible = _pair != null || _invalidProfile,
        };
        var use = Theme.CreateButton("Use", (_, _) =>
        {
            if (devices.SelectedItem != null) dialog.DialogResult = DialogResult.OK;
        }, width: 80, height: 30, primary: true);
        use.Location = new Point(318, 90);
        use.Enabled = devices.SelectedItem != null;
        devices.SelectedIndexChanged += (_, _) => use.Enabled = devices.SelectedItem != null;
        var cancel = Theme.CreateButton("Cancel", (_, _) => dialog.DialogResult = DialogResult.Cancel, width: 80, height: 30);
        cancel.Location = new Point(230, 90);
        dialog.Controls.AddRange([devices, pairAgain, use, cancel]);
        Theme.ApplyDarkTitleBar(dialog);
        if (dialog.ShowDialog(this) != DialogResult.OK) return null;
        if (pairAgain.Checked)
        {
            // Keep the old on-disk pin until the new host key was approved and authenticated.
            _pair = null;
            _invalidProfile = false;
            UpdateSignInHint();
        }
        return devices.SelectedItem as PrinterEndpoint;
    }

    private async Task<PrinterEndpoint> ResolvePrinterAsync(CancellationToken ct)
    {
        if (_invalidProfile)
            throw new InvalidOperationException(T("Unreadable printer profile. Use Find to verify the SSH identity again."));
        if (_manualAddress)
        {
            if (!IPAddress.TryParse(_host.Text.Trim(), out var ip) || !LocalLan.IsPrivate(ip))
                throw new InvalidOperationException(T("Enter a private IPv4 address, or clear the field for Auto."));
            // Never substitute another device for an explicitly entered IP.
            return await _discovery.ProbeAsync(ip, ct, reportAuth: true) ?? throw new InvalidOperationException(LanHelp);
        }

        var previous = _selectedPrinter;
        var found = await Task.Run(() => _discovery.FindAsync(previous, listAll: false, ct), ct);
        return DiscoveryHelper.Match(previous, found) ?? throw new InvalidOperationException(found.Count == 0
            ? LanHelp : T("No unique printer match. Click Find to choose your printer."));
    }

    private bool TrustFirstKey(PrinterEndpoint printer, string key)
    {
        if (_closing.IsCancellationRequested || !IsHandleCreated) return false;
        return (bool)Invoke(() => MessageBox.Show(this,
            F("Confirm this is your SPARKX printer before sending the SSH password.\n\n{0}\nSSH SHA256:{1}\n\nVerify this fingerprint with a trusted source. Remember this printer?", printer, key),
            T("Verify printer identity"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
    }

    private async Task ReadDeviceAsync()
    {
        string? script = null;
        await RunAsync(PrinterJob.Read(received => script = received));
        if (script == null || IsDisposed) return;
        var installed = ScriptGenerator.ReadInstalled(script);
        SetStatus(F("On the printer: {0}", string.Join("   ·   ", installed.Select(s => $"{SlotName(s.Mode - 1)} " + s.Kind switch
        {
            InstalledKind.Exact or InstalledKind.Reconstructed => F("{0:0.0} s", s.Melody!.TotalSeconds),
            InstalledKind.Stock => T("stock"),
            _ => T("missing"),
        }))));
        ShowInstalled(installed);
    }

    private void DeviceMenu(Control owner) => ShowMenu(BuildDeviceMenu(), owner);

    internal ContextMenuStrip BuildDeviceMenu()
    {
        var menu = MenuForStudio();
        bool idle = !IsBusy;
        AddItem(menu, "Read installed sounds", async () => await ReadDeviceAsync(), idle);
        AddItem(menu, "Install history…", OpenHistory);
        AddItem(menu, "Test this slot on the printer", async () => await TestAsync(), idle);
        AddItem(menu, "Play this draft on the printer (nothing is installed)", async () => await PreviewOnPrinterAsync(), idle);
        menu.Items.Add(new ToolStripSeparator());
        AddItem(menu, "Calibrate the Buzzer preview with a microphone…", async () => await CalibrateAsync(), idle);
        if (_session.Buzzer != null) AddItem(menu, "Forget the calibration (use the estimate)", ForgetCalibration);
        AddItem(menu, _session.Quiet is { } quiet ? F("Quiet hours  ·  {0}…", quiet) : T("Quiet hours…"), OpenQuietHours);
        ((ToolStripMenuItem)AddItem(menu, "Alert me on this PC when a print ends", ToggleWatch)).Checked = _session.WatchPrints;
        menu.Items.Add(new ToolStripSeparator());
        if (KeySignInActive) AddItem(menu, "Stop signing in with this PC's key…", async () => await RevokeKeyAsync(), idle);
        else AddItem(menu, "Sign in with a key instead of the password…", async () => await AuthorizeKeyAsync(), idle);
        menu.Items.Add(new ToolStripSeparator());
        AddItem(menu, "Restore the original Creality sounds…", async () => await RestoreAsync(), idle);
        AddItem(menu, "Connection diagnostics", ShowDiagnostics);
        AddItem(menu, "Open the operation log", OpenLogFolder);
        return menu;
    }

    // --- Quiet hours ---

    private void OpenQuietHours()
    {
        using var dialog = BuildQuietHoursDialog();
        dialog.ShowDialog(this);
    }

    /// <summary>
    /// Chooses the hours when the installed sounds stay silent. Only the setting changes here: the printer
    /// follows it from the next install, which is the operation that writes its script.
    /// </summary>
    internal Form BuildQuietHoursDialog()
    {
        var current = _session.Quiet;
        var dialog = StudioDialog("Quiet hours", 470, 218);
        var enabled = new CheckBox
        {
            Text = T("Keep the printer's sounds silent at night"), Checked = current != null,
            Location = new Point(16, 16), AutoSize = true,
        };
        var fromLabel = Theme.CreateFieldLabel("From");
        var from = Theme.CreateNumeric(0, 23, current?.Start ?? 22, 56);
        var toLabel = Theme.CreateFieldLabel("Until");
        var to = Theme.CreateNumeric(0, 23, current?.End ?? 7, 56);
        from.AccessibleName = T("From");
        to.AccessibleName = T("Until");
        fromLabel.Location = new Point(16, 52);
        from.Location = new Point(16, 72);
        toLabel.Location = new Point(96, 52);
        to.Location = new Point(96, 72);
        var unit = new Label { Text = T("hours, by this PC's clock"), Location = new Point(176, 76), AutoSize = true, ForeColor = Theme.TextMuted };
        var note = new Label
        {
            Text = T("The installed sounds read the printer's clock and stay silent during these hours: a print that ends at night does not wake anyone. Test still plays them. The printer follows a change from the next install."),
            Location = new Point(16, 108), Size = new Size(438, 56), ForeColor = Theme.TextSecondary,
        };
        void Follow() => from.Enabled = to.Enabled = enabled.Checked;
        enabled.CheckedChanged += (_, _) => Follow();
        Follow();
        var save = Theme.CreateButton("Save", (_, _) =>
        {
            var chosen = new QuietHours((int)from.Value, (int)to.Value);
            if (enabled.Checked && !chosen.IsValid)
            {
                note.Text = T("Quiet hours need a start and an end between 0 and 23 that differ.");
                note.ForeColor = Color.Goldenrod;
                return;
            }
            _session.Quiet = enabled.Checked ? chosen : null;
            ScheduleRecovery();
            SetStatus(enabled.Checked
                ? F("Quiet hours {0} saved. Install the sounds again to apply them on the printer.", chosen)
                : T("Quiet hours off. Install the sounds again to remove them from the printer."));
            dialog.DialogResult = DialogResult.OK;
        }, 84, 30, primary: true);
        var cancel = Theme.CreateButton("Cancel", (_, _) => dialog.DialogResult = DialogResult.Cancel, 80, 30);
        save.Location = new Point(dialog.ClientSize.Width - 16 - save.Width, 172);
        cancel.Location = new Point(save.Left - 8 - cancel.Width, 172);
        dialog.Controls.AddRange([enabled, fromLabel, from, toLabel, to, unit, note, save, cancel]);
        dialog.AcceptButton = save;
        dialog.CancelButton = cancel;
        Theme.ApplyDarkTitleBar(dialog);
        return dialog;
    }

    // --- Sign-in key ---

    private string? StoredKeyFingerprint()
    {
        try { return _keys.PublicFingerprint(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { return null; }
    }

    /// <summary>The paired printer accepted the key that is stored on this PC.</summary>
    private bool KeySignInActive => !_offline && _pair?.ClientKey is { } accepted && accepted == StoredKeyFingerprint();

    private void UpdateSignInHint()
    {
        bool key = KeySignInActive;
        _password.PlaceholderText = key ? T("key ✓") : "";
        Tip(_password, key
            ? T("This PC signs in with its own key: the password can stay empty. A password typed here is only tried if the key is refused.")
            : T("SSH password of the printer. It is never saved. ⋯ can set up a key so it is no longer needed."));
    }

    private SshCredentials Login()
    {
        string? pem = null;
        if (KeySignInActive)
        {
            try { pem = _keys.Load()?.PrivatePem; }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                SetStatus(F("The sign-in key could not be opened, so the password is used: {0}", ex.Message));
            }
        }
        return new SshCredentials(_user.Text.Trim(), _password.Text, pem);
    }

    private async Task AuthorizeKeyAsync()
    {
        if (_password.Text.Length == 0)
        {
            SetStatus(T("Type the SSH password once: it is needed to add the key."));
            ShowDrawer(true);
            _password.Focus();
            return;
        }
        SshKeyPair key;
        try
        {
            key = await Task.Run(() =>
            {
                try { return _keys.LoadOrCreate(SshKeys.DefaultComment); }
                catch (InvalidDataException)
                {
                    // A key this Windows account cannot open is useless: make a new one.
                    _keys.Delete();
                    return _keys.LoadOrCreate(SshKeys.DefaultComment);
                }
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException)
        {
            SetStatus(F("The sign-in key could not be prepared: {0}", ex.Message));
            return;
        }
        if (await RunAsync(PrinterJob.AuthorizeKey(key)) && KeySignInActive) _password.Clear();
        UpdateSignInHint();
    }

    private async Task RevokeKeyAsync()
    {
        SshKeyPair? key = null;
        try { key = _keys.Load(); }
        catch (InvalidDataException) { }
        if (key != null && !await RunAsync(PrinterJob.RevokeKey(key))) return;
        try
        {
            _keys.Delete();
            if (_pair is { ClientKey: not null } pair)
            {
                _pair = pair with { ClientKey = null };
                _pair.Save(PrinterPair.SettingsPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus(F("The key was removed from the printer, but not from this PC: {0}", ex.Message));
        }
        UpdateSignInHint();
    }

    // --- Printer operations ---

    private Task<bool> RunAsync(PrinterJob job) => RunAsync(job, Login());

    private async Task<bool> RunAsync(PrinterJob job, SshCredentials login)
    {
        // The offline view (layout checks and tests) never reaches the printer.
        if (IsBusy || _offline) return false;
        _search?.Cancel();
        _btnFindIp.Enabled = _reconnect.Enabled = _printerActions.Enabled = false;
        _host.ReadOnly = true;
        try
        {
            return await _printer.RunAsync(job, login, _closing.Token);
        }
        finally
        {
            if (!_closing.IsCancellationRequested)
            {
                _btnFindIp.Enabled = _reconnect.Enabled = _printerActions.Enabled = true;
                _host.ReadOnly = false;
            }
        }
    }

    /// <summary>Connects the printer workflow to this window.</summary>
    private sealed class PrinterHost(MainForm form) : IPrinterHost
    {
        public PrinterPair? Pair => form._pair;

        public bool ManualAddress => form._manualAddress;

        public Task<PrinterEndpoint> ResolveAsync(CancellationToken ct) => form.ResolvePrinterAsync(ct);

        public void UsePrinter(PrinterEndpoint printer) => form.SetPrinter(printer, keepMode: true);

        public void SavePair(PrinterPair pair)
        {
            form._pair = pair;
            form.UpdateSignInHint();
            pair.Save(PrinterPair.SettingsPath);
        }

        public void ShowState(string state, string detail, ConnectionTone tone) => form.SetConnectionState(state, detail, tone);

        public void ShowStatus(string text) => form.SetStatus(text);

        public bool Confirm(string title, string question) => MessageBox.Show(form, question, title,
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

        public bool TrustNewHostKey(PrinterEndpoint printer, string fingerprint) => form.TrustFirstKey(printer, fingerprint);
    }
}
