using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using PrinterMelody.Core;
using Renci.SshNet.Common;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

internal enum ConnectionTone { Muted, Busy, Ready, Printing, Warning, Error }

/// <summary>What the printer workflow needs from the window. Members run on the UI thread unless noted.</summary>
internal interface IPrinterHost
{
    PrinterPair? Pair { get; }
    bool ManualAddress { get; }
    Task<PrinterEndpoint> ResolveAsync(CancellationToken ct);
    void UsePrinter(PrinterEndpoint printer);

    /// <summary>Keeps the verified printer in memory, then on disk; throws when it cannot be written.</summary>
    void SavePair(PrinterPair pair);

    void ShowState(string state, string detail, ConnectionTone tone);
    void ShowStatus(string text);
    bool Confirm(string title, string question);

    /// <summary>Runs on a worker thread while SSH waits for an answer.</summary>
    bool TrustNewHostKey(PrinterEndpoint printer, string fingerprint);
}

internal delegate PrinterClient PrinterConnector(PrinterEndpoint printer, SshCredentials login, string? hostKey,
    Func<string, bool> trustNewKey, CancellationToken ct);

/// <summary>
/// One printer operation from start to end: find the printer, refuse during a print, ask for a review,
/// run on a worker, remember a verified identity, explain any error and write the outcome to the log.
/// </summary>
internal sealed class PrinterController
{
    private readonly IPrinterHost _host;
    private readonly PrinterConnector _connect;
    private readonly Func<PrinterEndpoint, CancellationToken, Task<bool>> _readPrinting;

    public PrinterController(IPrinterHost host, OperationLog log, PrinterConnector? connect = null,
        Func<PrinterEndpoint, CancellationToken, Task<bool>>? readPrinting = null)
    {
        _host = host;
        Log = log;
        _connect = connect ?? ((printer, login, key, trust, ct) => new PrinterClient(printer.Address, login, key, trust, ct));
        _readPrinting = readPrinting ?? ((printer, ct) => PrinterClient.ReadPrintingAsync(printer.Address, ct));
    }

    public OperationLog Log { get; }

    public bool IsBusy { get; private set; }

    public static (string State, string Detail, ConnectionTone Tone) PrintState(PrinterEndpoint printer, bool printing) =>
        (printing ? T("Printing / paused") : T("Ready"), F("Moonraker · {0}", printer), printing ? ConnectionTone.Printing : ConnectionTone.Ready);

    /// <returns>True when the job ran to the end.</returns>
    public async Task<bool> RunAsync(PrinterJob job, SshCredentials login, CancellationToken closing)
    {
        if (IsBusy) return false;
        IsBusy = true;
        var clock = Stopwatch.StartNew();
        string target = "", outcome = "failed", detail = "";
        _host.ShowState(T("Checking"), T("Verifying destination…"), ConnectionTone.Busy);
        _host.ShowStatus(T("Checking printer address and print state..."));
        try
        {
            using var preflight = CancellationTokenSource.CreateLinkedTokenSource(closing);
            preflight.CancelAfter(TimeSpan.FromSeconds(40));
            var printer = await _host.ResolveAsync(preflight.Token);
            preflight.Token.ThrowIfCancellationRequested();
            target = printer.ToString();
            _host.UsePrinter(printer);
            var client = _connect(printer, login, _host.Pair?.HostKey, key => _host.TrustNewHostKey(printer, key), closing);
            // Reading the script is harmless during a print; skip the Moonraker state check for it.
            bool printing = !job.ReadOnly && await _readPrinting(printer, preflight.Token);
            if (!job.ReadOnly)
            {
                var (state, stateDetail, tone) = PrintState(printer, printing);
                _host.ShowState(state, stateDetail, tone);
            }
            if (printing)
            {
                (outcome, detail) = ("blocked", T("Blocked: a print is running or paused."));
                _host.ShowStatus(detail);
                return false;
            }
            if (job.Review != null && !_host.Confirm(T("Review printer changes"), F("Destination: {0}\n\n{1}\n\nContinue?", printer, job.Review)))
            {
                (outcome, detail) = ("declined", T("No changes sent to the printer."));
                _host.ShowStatus(detail);
                return false;
            }
            _host.ShowStatus(job.Status);
            // Only discovery and read-only preflight may retry. Never replay an SSH operation.
            string result = await Task.Run(() => job.Execute(client), closing);
            if (client.ConnectedHostKey is { } hostKey) result += Remember(printer, hostKey, job);
            if (job.ReadOnly) _host.ShowState(T("Connected"), F("SSH · {0}", printer), ConnectionTone.Ready);
            _host.ShowStatus(result);
            (outcome, detail) = ("ok", result);
            return true;
        }
        catch (Exception ex)
        {
            (outcome, detail) = Explain(ex, login, closing);
            return false;
        }
        finally
        {
            IsBusy = false;
            Log.Write(job.Kind.ToString(), target, outcome, clock.Elapsed, detail, [login.Password]);
        }
    }

    private string Remember(PrinterEndpoint printer, string hostKey, PrinterJob job)
    {
        var previous = _host.Pair;
        // Optional Moonraker metadata can disappear while Klipper reconnects.
        // Carry it forward only after the SSH identity has been verified.
        var remembered = printer with
        {
            Name = printer.Name ?? previous?.Printer.Name,
            Mac = printer.Mac ?? previous?.Printer.Mac,
        };
        // The MAC address lets discovery find the printer again after a DHCP change.
        _host.UsePrinter(remembered);
        // A sign-in key belongs to one printer identity; a different host key starts without one.
        string? clientKey = previous?.HostKey == hostKey ? previous.ClientKey : null;
        if (job.KeyChange.Changed) clientKey = job.KeyChange.Fingerprint;
        var updated = new PrinterPair(remembered, hostKey, _host.ManualAddress) { ClientKey = clientKey };
        if (updated == previous) return "";
        try
        {
            _host.SavePair(updated);
            return "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return " " + T("Printer pairing could not be saved.");
        }
    }

    private (string Outcome, string Detail) Explain(Exception ex, SshCredentials login, CancellationToken closing)
    {
        switch (ex)
        {
            case OperationCanceledException when closing.IsCancellationRequested:
                return ("cancelled", T("Stopped because the studio is closing."));
            case OperationCanceledException:
                _host.ShowState(T("Offline"), T("Printer check timed out"), ConnectionTone.Error);
                _host.ShowStatus(T("Printer check timed out. No changes sent."));
                return ("timeout", T("Printer check timed out"));
            case SshAuthenticationException:
                string help = login.UsesKey && login.Password.Length == 0
                    ? T("The printer refused this PC's key. Enter the SSH password.")
                    : T("Verify SSH user and password");
                _host.ShowState(T("Authentication"), help, ConnectionTone.Warning);
                _host.ShowStatus(T("SSH login refused. No changes sent."));
                return ("refused", help);
            case PrinterUnreachableException:
                string silent = T("The printer did not answer over SSH. Check that it is on and connected to the network, and that root access is enabled.");
                _host.ShowState(T("Offline"), T("The printer's SSH did not answer"), ConnectionTone.Error);
                _host.ShowStatus(silent);
                return ("offline", silent + " " + ex.Message);
            case SshConnectionException or SshOperationTimeoutException:
                string lost = T("The printer stopped answering during the operation. Check the printer and read the installed sounds before trying again.");
                _host.ShowState(T("Offline"), T("Connection lost during the operation"), ConnectionTone.Error);
                _host.ShowStatus(lost);
                return ("interrupted", lost + " " + ex.Message);
            case PrinterJobProblemException problem:
                _host.ShowStatus(problem.Message);
                return ("failed", problem.Message);
            case UnauthorizedAccessException:
                _host.ShowState(T("Authentication"), ex.Message, ConnectionTone.Warning);
                return ("refused", ex.Message);
            case HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }:
                string denied = T("Moonraker denied access. Check trusted clients and API access.");
                _host.ShowState(T("Authentication"), denied, ConnectionTone.Warning);
                return ("refused", denied);
            case HttpRequestException:
                string state = T("Cannot verify print state. See Diagnostics.");
                _host.ShowState(T("Offline"), state, ConnectionTone.Error);
                return ("offline", state + " " + ex.Message);
            case SocketException:
                string unreachable = T("SSH is unreachable. Check root access and port 22.");
                _host.ShowState(T("Offline"), unreachable, ConnectionTone.Error);
                return ("offline", unreachable + " " + ex.Message);
            default:
                _host.ShowState(T("Check failed"), ex.Message, ConnectionTone.Error);
                _host.ShowStatus(F("Error: {0}", ex.Message));
                return ("failed", ex.Message);
        }
    }
}
