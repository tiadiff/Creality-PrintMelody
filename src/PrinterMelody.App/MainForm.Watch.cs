using System.Net;
using System.Text.Json;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

// ⋯ → Alert me on this PC when a print ends: while the studio is open it reads Moonraker every few seconds,
// read-only, and plays the END or ALERT slot on this PC with a Windows notification.
public sealed partial class MainForm
{
    private const int WatchPrintingMs = 10000;
    private const int WatchIdleMs = 30000;

    private readonly PrintWatch _printWatch = new();
    private readonly System.Windows.Forms.Timer _watchTimer = new();
    private NotifyIcon? _tray;
    private bool _watchReading;
    private bool _watchWired;

    /// <summary>Reads the print from Moonraker; replaced by tests.</summary>
    internal Func<string, CancellationToken, Task<PrintStatus>> ReadPrintStatus { get; set; } =
        (host, ct) => PrinterClient.ReadStatusAsync(host, ct);

    /// <summary>Shows the notification and plays the alert's slot; replaced by tests.</summary>
    internal Action<PrintAlert>? PrintAlertShown { get; set; }

    internal bool Watching => _session.WatchPrints;

    private void ToggleWatch()
    {
        _session.WatchPrints = !_session.WatchPrints;
        ScheduleRecovery();
        if (_session.WatchPrints)
        {
            StartWatching();
            SetStatus(T("Print alerts on: while the studio is open, this PC plays END when a print finishes and ALERT when it pauses or stops."));
        }
        else
        {
            StopWatching();
            SetStatus(T("Print alerts off."));
        }
    }

    private void StartWatching()
    {
        // The offline view (layout checks and tests) never reaches the network.
        if (_offline) return;
        if (!_watchWired)
        {
            _watchWired = true;
            _watchTimer.Tick += async (_, _) => await WatchTickAsync();
        }
        _watchTimer.Interval = 1000;
        _watchTimer.Start();
    }

    private void StopWatching()
    {
        _watchTimer.Stop();
        if (_tray != null) _tray.Visible = false;
    }

    private void DisposeWatching()
    {
        _watchTimer.Dispose();
        _tray?.Dispose();
        _tray = null;
    }

    /// <summary>The address Moonraker answers on: the typed one in manual mode, else the printer found.</summary>
    private string? WatchedAddress()
    {
        if (!_manualAddress) return _selectedPrinter?.Address;
        return IPAddress.TryParse(_host.Text.Trim(), out var ip) && LocalLan.IsPrivate(ip) ? ip.ToString() : null;
    }

    private async Task WatchTickAsync()
    {
        _watchTimer.Stop();
        if (_watchReading || _closing.IsCancellationRequested || !_session.WatchPrints) return;
        _watchReading = true;
        try
        {
            if (WatchedAddress() is { } address)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                var status = await ReadPrintStatus(address, timeout.Token);
                if (!_closing.IsCancellationRequested) ObservePrint(status);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException
            or InvalidOperationException or KeyNotFoundException or InvalidDataException)
        {
            // Not reachable now (switched off, asleep, another network): try again later. The connection
            // strip and Diagnostics explain the network; a print that ended meanwhile is reported once it answers.
        }
        finally
        {
            _watchReading = false;
            if (!_closing.IsCancellationRequested && _session.WatchPrints)
            {
                _watchTimer.Interval = _printWatch.Last?.Active == true ? WatchPrintingMs : WatchIdleMs;
                _watchTimer.Start();
            }
        }
    }

    /// <summary>Follows the print on the connection strip and raises an alert when it pauses or ends.</summary>
    internal void ObservePrint(PrintStatus status)
    {
        bool wasActive = _printWatch.Last?.Active == true;
        var printEvent = _printWatch.Observe(status);
        if (_selectedPrinter is { } printer && !IsBusy && _search == null)
        {
            if (status.Active)
            {
                string detail = F("Moonraker · {0} · {1:0} %", printer, status.Progress * 100);
                if (status.File != null) detail += " · " + Path.GetFileName(status.File);
                SetConnectionState(status.State == "paused" ? T("Paused") : T("Printing"), detail, ConnectionTone.Printing);
            }
            else if (wasActive) SetPrintState(printer, printing: false);
        }
        if (printEvent == null) return;

        var alert = PrintAlert.For(printEvent, _document.Slots, _session.Quiet, DateTime.Now);
        _log.Write("Print", _selectedPrinter?.ToString() ?? "", printEvent.Kind.ToString().ToLowerInvariant(), detail: alert.Text);
        SetStatus(alert.Text.Length > 0 ? $"{alert.Title} · {alert.Text}" : alert.Title);
        (PrintAlertShown ?? NotifyAndPlay)(alert);
    }

    private void NotifyAndPlay(PrintAlert alert)
    {
        if (_tray == null)
        {
            _tray = new NotifyIcon { Icon = Icon ?? SystemIcons.Application, Text = T("SparkX Melody Studio · print alerts") };
            _tray.MouseClick += (_, _) => BringStudioForward();
            _tray.BalloonTipClicked += (_, _) => BringStudioForward();
        }
        _tray.Visible = true;
        _tray.ShowBalloonTip(15000, alert.Title, alert.Text.Length > 0 ? alert.Text : alert.Title,
            alert.Warning ? ToolTipIcon.Warning : ToolTipIcon.Info);
        if (alert.Slot is int slot)
        {
            StopPlayback();
            StartPlayback(0, _document[slot].Copy());
        }
    }

    private void BringStudioForward()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }
}
