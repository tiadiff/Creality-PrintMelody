using System.Text;
using System.Text.Json;
using Renci.SshNet;
using Renci.SshNet.Common;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Core;

internal readonly record struct CommandResult(int? ExitCode, string Output, string Error);

internal interface IPrinterShell : IDisposable
{
    CommandResult Execute(string command);

    /// <summary>Runs a command that may last longer than usual, such as one that plays a sound.</summary>
    CommandResult Execute(string command, TimeSpan timeout) => Execute(command);
}

/// <summary>Records sound from the PC's microphone while the printer plays a test sweep.</summary>
internal interface IAudioRecorder : IDisposable
{
    int SampleRate { get; }

    /// <summary>The loudest sample of the latest buffer, 0–1, for a level meter.</summary>
    float Level => 0;

    void Start();
    float[] Stop();
}

internal enum PrinterOperation { Test, Install, Read, Restore, AuthorizeKey, RevokeKey, Calibrate, Preview }

/// <summary>A job that reached the printer but could not do what was asked; the connection itself is fine.</summary>
internal sealed class PrinterJobProblemException(string message) : Exception(message);

/// <summary>The printer's SSH server did not answer, or closed the connection before sign-in finished.</summary>
internal sealed class PrinterUnreachableException(string message, Exception inner) : Exception(message, inner);

/// <summary>Freeze the target and composition on the UI thread, before any network awaits.</summary>
internal sealed record PrinterJob(string Status, Func<PrinterClient, string> Execute, string? Review = null, bool ReadOnly = false)
{
    public PrinterOperation Kind { get; init; }

    /// <summary>After success, the sign-in key fingerprint the printer now accepts (null: none).</summary>
    public (string? Fingerprint, bool Changed) KeyChange { get; init; }

    public static PrinterJob Test(int mode) => new(F("Playing slot {0} on printer...", mode), client =>
    {
        client.Play(mode);
        return F("Played mode {0} on printer.", mode);
    }) { Kind = PrinterOperation.Test };

    /// <summary>
    /// Plays a draft on the printer's buzzer from a temporary copy of the script in /tmp, deleted afterwards:
    /// nothing is installed, and the quiet hours do not apply, as for Test.
    /// </summary>
    public static PrinterJob Preview(Melody draft, int mode)
    {
        var copy = draft.Copy();
        return new PrinterJob(F("Playing the draft of slot {0} on the printer...", mode), client =>
        {
            client.PlayTemporary(copy);
            return F("Played the draft of slot {0} on the printer. Nothing was installed.", mode);
        }) { Kind = PrinterOperation.Preview };
    }

    /// <param name="installed">After success, on the worker: the modes written and every mode as now on the printer.</param>
    public static PrinterJob Install(IReadOnlyList<Melody> slots, int? mode = null, BuzzerProfile? buzzer = null, QuietHours? quiet = null,
        Action<int[], InstalledSound[]>? installed = null)
    {
        var snapshot = new Dictionary<int, Melody>();
        for (int i = 0; i < slots.Count; i++)
        {
            if (mode.HasValue && mode != i + 1) continue;
            var slot = slots[i];
            if (slot.Notes.Count == 0) continue;
            snapshot.Add(i + 1, slot.Copy());
        }

        string status = F("Installing mode(s) {0} on printer...", string.Join(", ", snapshot.Keys));
        string[] labels = [T("START"), T("END"), T("ALERT")];
        string review = string.Join(Environment.NewLine, Enumerable.Range(1, 3).Select(i =>
            snapshot.TryGetValue(i, out var m)
                ? F("M{0}  {1}  →  {2} notes, {3} BPM, {4:0.##} s", i, labels[i - 1], m.Notes.Count(n => !n.IsRest), m.Bpm, m.TotalSeconds)
                    + string.Concat(MelodyCheck.Analyze(m, buzzer).Where(f => f.Level != FindingLevel.Info)
                        .Select(f => Environment.NewLine + "        " + f))
                : F("M{0}  {1}  ·  unchanged", i, labels[i - 1])));
        if (quiet != null)
            review += Environment.NewLine + Environment.NewLine
                + F("Quiet hours {0}: the PrintMelody sounds on the printer stay silent then. Test still plays them.", quiet);
        return new PrinterJob(status, client =>
        {
            string done = client.InstallPack(snapshot, quiet);
            if (installed != null && client.LastInstalled is { } after) installed([.. snapshot.Keys], after);
            return done;
        }, review) { Kind = PrinterOperation.Install };
    }

    /// <summary>Read-only: allowed while printing, and never changes the printer.</summary>
    public static PrinterJob Read(Action<string> received) => new(T("Reading the sounds installed on the printer..."), client =>
    {
        received(client.ReadScript());
        return T("Read the installed sounds.");
    }, ReadOnly: true) { Kind = PrinterOperation.Read };

    public static PrinterJob Restore() => new(T("Restoring original script..."), client =>
    {
        client.Restore();
        return T("Original buzzer script restored.");
    }, T("Restore the original backup? This replaces all three installed sounds.")) { Kind = PrinterOperation.Restore };

    /// <summary>Adds this PC's public key to the printer with the password, then proves that the key alone signs in.</summary>
    public static PrinterJob AuthorizeKey(SshKeyPair key) => new(T("Adding this PC's sign-in key to the printer..."), client =>
    {
        client.AuthorizeKey(key);
        return F("Key sign-in ready ({0}). The password is no longer needed on this PC.", key.Fingerprint);
    }, F("Add this PC's sign-in key to the printer?\n\n{0}\n\nThe password is used once to add the public half of the key to the root account's authorized_keys. The private half stays on this PC, encrypted for your Windows account. You can remove it again from ⋯.", key.Fingerprint))
    {
        Kind = PrinterOperation.AuthorizeKey,
        KeyChange = (key.Fingerprint, true),
    };

    public static PrinterJob RevokeKey(SshKeyPair key) => new(T("Removing this PC's sign-in key from the printer..."), client =>
    {
        client.RevokeKey(key);
        return T("Key sign-in removed from the printer. Enter the password for the next operation.");
    }, F("Remove this PC's sign-in key from the printer?\n\n{0}\n\nOther keys on the printer are kept.", key.Fingerprint))
    {
        Kind = PrinterOperation.RevokeKey,
        KeyChange = (null, true),
    };

    /// <summary>
    /// Plays the test sweep from a temporary copy of the script while the microphone records. The installed
    /// sounds are not touched. The analysis runs on the worker; <paramref name="measured"/> receives the result.
    /// </summary>
    public static PrinterJob Calibrate(CalibrationPlan plan, Func<IAudioRecorder> openRecorder, Action<CalibrationResult> measured) =>
        new(T("Calibrating: the printer plays a test sweep. Keep the room quiet..."), client =>
        {
            using var recorder = openRecorder();
            var clock = new System.Diagnostics.Stopwatch();
            float[] audio;
            try
            {
                client.PlayTemporary(plan.ToMelody(), () =>
                {
                    recorder.Start();
                    clock.Start();
                });
                // Keep listening for the whole sweep even if the script returns before it has finished playing.
                var remaining = TimeSpan.FromSeconds(plan.TotalSeconds + 1.2) - clock.Elapsed;
                Thread.Sleep(remaining > TimeSpan.FromMilliseconds(700) ? remaining : TimeSpan.FromMilliseconds(700));
            }
            finally
            {
                audio = recorder.Stop();
            }
            var result = BuzzerCalibration.Analyze(audio, recorder.SampleRate, plan);
            measured(result);
            if (result.Problem != null) throw new PrinterJobProblemException(result.Problem);
            return F("Buzzer preview calibrated · loudest near {0:0} Hz.", result.Profile!.LoudestHz);
        }, F("Calibrate the Buzzer preview with this PC's microphone?\n\nThe printer plays {0} test tones (about {1:0} s) from a temporary copy of its script. Installed sounds do not change.\n\nPlace the PC or its microphone close to the printer and keep the room quiet.", plan.Midi.Length, plan.TotalSeconds))
        {
            Kind = PrinterOperation.Calibrate,
        };
}

/// <summary>Talks to the printer over SSH (script install) and Moonraker HTTP (print state).</summary>
public sealed class PrinterClient
{
    public const string ScriptPath = "/usr/bin/beep_sound.sh";
    public const string BackupDir = "/mnt/UDISK/audio_backup";
    public const string BackupPath = BackupDir + "/beep_sound.sh.orig";

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        UseProxy = false,
        UseCookies = false,
        AllowAutoRedirect = false,
    }) { Timeout = TimeSpan.FromSeconds(5) };

    private readonly string _host;
    private readonly int _port = 22;
    private readonly string _user;
    private readonly Func<IPrinterShell> _connect;
    private readonly Func<SshCredentials, IPrinterShell> _connectAs;
    private readonly Func<bool> _isPrinting;
    private readonly TimeSpan _commandTimeout = DefaultCommandTimeout;
    private readonly TimeSpan? _connectTimeout;
    internal string? ConnectedHostKey { get; private set; }

    /// <summary>The PC's local time, compared with the printer's clock for the quiet hours; replaced by tests.</summary>
    internal Func<DateTime> LocalNow { get; init; } = () => DateTime.Now;

    /// <summary>Every mode as in the script the last successful install published.</summary>
    internal InstalledSound[]? LastInstalled { get; private set; }

    /// <summary>How long a command may run. A command that plays a sound also gets the sound's length.</summary>
    internal static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromMinutes(2);

    /// <param name="port">SSH port; only the printer emulator of the integration test uses another one.</param>
    /// <param name="isPrinting">Replaces the Moonraker print-state check, for the emulator.</param>
    /// <param name="commandTimeout">Replaces <see cref="DefaultCommandTimeout"/>, for the emulator.</param>
    /// <param name="connectTimeout">Replaces the 30 s that SSH.NET waits for a server, for tests.</param>
    internal PrinterClient(string host, SshCredentials credentials, string? expectedKey = null,
        Func<string, bool>? trustNewKey = null, CancellationToken ct = default, int port = 22, Func<bool>? isPrinting = null,
        TimeSpan? commandTimeout = null, TimeSpan? connectTimeout = null)
    {
        _host = host;
        _port = port;
        _commandTimeout = commandTimeout ?? DefaultCommandTimeout;
        _connectTimeout = connectTimeout;
        _user = credentials.User;
        string? acceptedKey = expectedKey;
        // Later sessions of the same operation (the key check) must meet the identity accepted by the first.
        _connectAs = login =>
        {
            var shell = Connect(login, acceptedKey, trustNewKey);
            acceptedKey = ConnectedHostKey;
            return shell;
        };
        _connect = () => _connectAs(credentials);
        // Commands run on a worker. A key confirmation or a slow upload may have taken
        // long enough for the state checked by the UI to have changed.
        _isPrinting = isPrinting ?? (() => IsPrintingAsync(ct).GetAwaiter().GetResult());
    }

    internal PrinterClient(Func<IPrinterShell> connect, Func<bool>? isPrinting = null,
        Func<SshCredentials, IPrinterShell>? connectAs = null, string? hostKey = null)
    {
        _host = string.Empty;
        _user = "root";
        _connect = () =>
        {
            var shell = connect();
            ConnectedHostKey = hostKey ?? ConnectedHostKey;
            return shell;
        };
        _connectAs = connectAs ?? (_ => connect());
        _isPrinting = isPrinting ?? (() => false);
    }

    public Task<bool> IsPrintingAsync(CancellationToken ct = default) => ReadPrintingAsync(_host, ct);

    internal static async Task<bool> ReadPrintingAsync(string host, CancellationToken ct)
    {
        string json = await Http.GetStringAsync(StatusUrl(host), ct).ConfigureAwait(false);
        return IsPrinting(json);
    }

    /// <summary>Moonraker's query for the print state, file and progress. Read-only, as every call to port 7125.</summary>
    internal static string StatusUrl(string host, int port = 7125) =>
        $"http://{host}:{port}/printer/objects/query?print_stats&virtual_sdcard";

    /// <summary>The print as Moonraker reports it now, for the print alerts.</summary>
    internal static async Task<PrintStatus> ReadStatusAsync(string host, CancellationToken ct, int port = 7125)
    {
        string json = await Http.GetStringAsync(StatusUrl(host, port), ct).ConfigureAwait(false);
        return PrintStatus.Parse(json);
    }

    internal static bool IsPrinting(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var status = doc.RootElement.GetProperty("result").GetProperty("status");
        string? state = status.GetProperty("print_stats").GetProperty("state").GetString();
        bool active = status.GetProperty("virtual_sdcard").GetProperty("is_active").GetBoolean();
        if (active || state is "printing" or "paused") return true;
        if (state is "standby" or "complete" or "cancelled" or "error") return false;
        throw new InvalidDataException("Cannot confirm that the printer is idle.");
    }

    private sealed class SshShell(SshClient ssh, IDisposable[] owned, TimeSpan timeout) : IPrinterShell
    {
        public CommandResult Execute(string command) => Execute(command, timeout);

        public CommandResult Execute(string command, TimeSpan limit)
        {
            using var cmd = ssh.CreateCommand(command);
            cmd.CommandTimeout = limit;
            cmd.Execute();
            return new CommandResult(cmd.ExitStatus, cmd.Result, cmd.Error);
        }

        public void Dispose()
        {
            ssh.Dispose();
            foreach (var item in owned) item.Dispose();
        }
    }

    internal static bool TrustsHostKey(string? expected, string presented, Func<string, bool>? approve)
    {
        if (string.IsNullOrWhiteSpace(presented)) return false;
        // Never offer automatic re-pairing on a mismatch, even if the old IP was reused.
        return expected != null ? expected == presented : approve?.Invoke(presented) == true;
    }

    /// <summary>The key (when there is one) is offered before the password, so a working key never sends it.</summary>
    internal static AuthenticationMethod[] SignInMethods(SshCredentials login, List<IDisposable> owned)
    {
        var methods = new List<AuthenticationMethod>();
        if (login.PrivateKeyPem is { } pem)
        {
            var key = new PrivateKeyFile(new MemoryStream(Encoding.ASCII.GetBytes(pem)));
            var method = new PrivateKeyAuthenticationMethod(login.User, key);
            owned.Add(method);
            owned.Add(key);
            methods.Add(method);
        }
        if (login.Password.Length > 0 || methods.Count == 0)
        {
            var method = new PasswordAuthenticationMethod(login.User, login.Password);
            owned.Add(method);
            methods.Add(method);
        }
        return methods.ToArray();
    }

    private IPrinterShell Connect(SshCredentials login, string? expectedKey, Func<string, bool>? trustNewKey)
    {
        var owned = new List<IDisposable>();
        var info = new ConnectionInfo(_host, _port, login.User, SignInMethods(login, owned));
        if (_connectTimeout is { } limit) info.Timeout = limit;
        var ssh = new SshClient(info);
        string? acceptedKey = expectedKey;
        bool rejected = false;
        ssh.HostKeyReceived += (_, e) =>
        {
            string key = e.FingerPrintSHA256;
            e.CanTrust = TrustsHostKey(acceptedKey, key, trustNewKey);
            if (e.CanTrust) acceptedKey = key;
            else rejected = true;
        };
        try
        {
            ssh.Connect();
            ConnectedHostKey = acceptedKey;
            return new SshShell(ssh, owned.ToArray(), _commandTimeout);
        }
        catch (Exception ex)
        {
            ssh.Dispose();
            foreach (var item in owned) item.Dispose();
            if (rejected) throw new InvalidOperationException(T("SSH identity not trusted. Verify the printer using Find."), ex);
            // Nothing has run yet: a server that is off, hung or closing the door is not a lost operation.
            if (ex is SshOperationTimeoutException or SshConnectionException) throw new PrinterUnreachableException(ex.Message, ex);
            throw;
        }
    }

    /// <summary>
    /// Dropbear refuses a command over about 9 KB, and SSH.NET then waits out its whole command timeout.
    /// Nothing this app sends comes near; the check turns a surprise into a clear error at once.
    /// </summary>
    internal const int MaxCommandBytes = 8000;

    private static string Run(IPrinterShell shell, string step, string command, TimeSpan? timeout = null)
    {
        if (Encoding.UTF8.GetByteCount(command) > MaxCommandBytes)
            throw new IOException(F("{0} failed: the command is too long for the printer's SSH server.", T(step)));
        var result = timeout is { } limit ? shell.Execute(command, limit) : shell.Execute(command);
        if (result.ExitCode != 0)
        {
            string code = result.ExitCode?.ToString() ?? "?";
            throw new IOException(F("{0} failed (exit {1}). {2}", T(step), code, result.Error.Trim()).TrimEnd());
        }
        return result.Output;
    }

    public string Install(Melody melody, IEnumerable<int> modes) =>
        InstallPack(modes.Distinct().ToDictionary(mode => mode, _ => melody));

    /// <summary>
    /// Patch every requested mode in memory; publish once, only after backup and validation.
    /// The quiet hours belong to the printer, not to one sound: the other sounds PrintMelody installed
    /// earlier take them too (or lose them), with the same notes.
    /// </summary>
    public string InstallPack(IReadOnlyDictionary<int, Melody> modes, QuietHours? quiet = null)
    {
        if (modes.Count == 0 || modes.Any(m => m.Key is < 1 or > 3 || m.Value.Notes.Count == 0))
            throw new ArgumentException(T("Choose a non-empty melody for each requested mode."), nameof(modes));
        quiet?.Validate();

        using var shell = _connect();
        string patched = Run(shell, "Read printer script", $"cat {ScriptPath}");
        string? clock = null;
        int offset = 0;
        if (quiet != null)
        {
            clock = Run(shell, "Read printer clock", "date +%H:%M").Trim();
            offset = QuietHours.ClockOffset(clock, LocalNow());
        }

        var installed = ScriptGenerator.ReadInstalled(patched);
        bool removesQuiet = quiet == null && installed.Any(s => s.Quiet != null);
        var pack = new SortedDictionary<int, Melody>(modes.ToDictionary(m => m.Key, m => m.Value));
        foreach (var sound in installed)
        {
            if (!pack.ContainsKey(sound.Mode) && sound.Melody != null && (quiet != null || sound.Quiet != null))
                pack.Add(sound.Mode, sound.Melody);
        }
        foreach (var (mode, melody) in pack)
            patched = ScriptGenerator.Patch(patched, melody, [mode], quiet, offset);

        // This firmware lacks SFTP. Keep a quoted here-document, with LF endings for sh.
        if (patched.Contains(Marker)) throw new InvalidDataException(T("Unexpected marker in printer script."));
        string content = patched.Replace("\r\n", "\n").TrimEnd('\n');
        string backupTemp = $"{BackupPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            Run(shell, "Backup", $"mkdir -p {BackupDir} && " +
                $"( [ -e {BackupPath} ] || ( cp -p {ScriptPath} {backupTemp} && " +
                $"[ -s {backupTemp} ] && sh -n {backupTemp} && mv -f {backupTemp} {BackupPath} ) ) && " +
                $"[ -f {BackupPath} ] && [ -s {BackupPath} ] && sh -n {BackupPath}");
        }
        catch
        {
            CleanUp(shell, backupTemp);
            throw;
        }

        ReplaceScript(shell, stage => StageCommands(stage, content));
        // The here-documents end the published file with a newline, as content (trimmed) does not.
        LastInstalled = ScriptGenerator.ReadInstalled(content + "\n");
        string done = F("Installed mode(s) {0}. Backup: {1}", string.Join(", ", modes.Keys.Order()), BackupPath);
        if (quiet != null)
            return done + " " + F("Quiet hours {0}, printer clock {1}.", quiet, clock!);
        return removesQuiet ? done + " " + T("Quiet hours removed.") : done;
    }

    public void Restore()
    {
        using var shell = _connect();
        Run(shell, "Check original backup", $"[ -f {BackupPath} ] && [ -s {BackupPath} ]");
        ReplaceScript(shell, stage => [$"cp -p {BackupPath} {stage}"]);
    }

    private void EnsureStillIdle()
    {
        if (_isPrinting()) throw new InvalidOperationException(T("Blocked: a print started or was paused during the operation."));
    }

    internal const string Marker = "PRINTER_MELODY_EOF";

    /// <summary>
    /// Copies the live script's mode and owner, then appends the new text in blocks. Small blocks keep
    /// every SSH command well below the length limits of embedded SSH servers (Dropbear: about 9 KB).
    /// </summary>
    internal static IEnumerable<string> StageCommands(string stage, string content, int limit = 3000)
    {
        yield return $"cp -p {ScriptPath} {stage} && : > {stage}";
        var block = new StringBuilder();
        foreach (string line in content.Split('\n'))
        {
            if (block.Length > 0 && block.Length + line.Length + 1 > limit)
            {
                yield return $"cat >> {stage} <<'{Marker}'\n{block}\n{Marker}\n";
                block.Clear();
            }
            if (block.Length > 0) block.Append('\n');
            block.Append(line);
        }
        if (block.Length > 0) yield return $"cat >> {stage} <<'{Marker}'\n{block}\n{Marker}\n";
    }

    private void ReplaceScript(IPrinterShell shell, Func<string, IEnumerable<string>> prepare)
    {
        // Same directory as the destination: mv uses rename, never a cross-filesystem copy.
        string stage = $"{ScriptPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            foreach (string command in prepare(stage)) Run(shell, "Stage script", command);
            Run(shell, "Validate script", $"[ -s {stage} ] && [ -x {stage} ] && sh -n {stage}");
            EnsureStillIdle();
            Run(shell, "Replace script", $"mv -f {stage} {ScriptPath}");
        }
        catch
        {
            CleanUp(shell, stage);
            throw;
        }
        Run(shell, "Script replaced, but disk sync", "sync");
        CleanUp(shell, StaleCopies);
    }

    /// <summary>
    /// Copies an earlier operation left behind when its connection was lost: only names this app
    /// creates (a 32-character id), removed after the next successful replacement.
    /// </summary>
    internal static string StaleCopies
    {
        get
        {
            string id = new('?', 32);
            return $"{ScriptPath}.{id}.tmp {BackupPath}.{id}.tmp {TestScriptPrefix}{id}.sh";
        }
    }

    private static void CleanUp(IPrinterShell shell, string path)
    {
        try { shell.Execute($"rm -f {path}"); }
        catch { /* Preserve the original operation error if the connection was lost. */ }
    }

    public string ReadScript()
    {
        using var shell = _connect();
        return Run(shell, "Read printer script", $"cat {ScriptPath}");
    }

    public void Play(int mode)
    {
        if (mode is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(mode));
        using var shell = _connect();
        EnsureStillIdle();
        // The command returns when the sound has ended, so allow for its length as installed on the printer.
        string script = Run(shell, "Read printer script", $"cat {ScriptPath}");
        double seconds = ScriptGenerator.ReadInstalled(script)[mode - 1].Melody?.TotalSeconds ?? 0;
        // Test plays the sound even during the quiet hours.
        Run(shell, F("Play mode {0}", mode), $"{ScriptGenerator.TestVariable}=1 {ScriptPath} {mode}", _commandTimeout + TimeSpan.FromSeconds(seconds));
    }

    /// <summary>
    /// Plays a melody once without installing it: a patched copy of the live script runs from /tmp and is
    /// deleted afterwards. <paramref name="starting"/> runs just before the sound starts.
    /// </summary>
    public void PlayTemporary(Melody melody, Action? starting = null)
    {
        using var shell = _connect();
        string live = Run(shell, "Read printer script", $"cat {ScriptPath}");
        string content = ScriptGenerator.Patch(live, melody, [3]).Replace("\r\n", "\n").TrimEnd('\n');
        if (content.Contains(Marker)) throw new InvalidDataException(T("Unexpected marker in printer script."));
        string temp = $"{TestScriptPrefix}{Guid.NewGuid():N}.sh";
        try
        {
            foreach (string command in StageCommands(temp, content)) Run(shell, "Stage test sound", command);
            Run(shell, "Validate test sound", $"[ -s {temp} ] && sh -n {temp}");
            EnsureStillIdle();
            starting?.Invoke();
            Run(shell, "Play test sound", $"sh {temp} 3", _commandTimeout + TimeSpan.FromSeconds(melody.TotalSeconds));
        }
        finally
        {
            CleanUp(shell, temp);
        }
    }

    internal const string TestScriptPrefix = "/tmp/printmelody-test-";
    private const string AuthorizedKeys = "\"$HOME/.ssh/authorized_keys\"";

    internal static string AuthorizeCommand(string publicLine)
    {
        if (!SshKeys.IsSafePublicLine(publicLine)) throw new ArgumentException(T("Unexpected public key format."), nameof(publicLine));
        return "umask 077 && mkdir -p \"$HOME/.ssh\" && touch " + AuthorizedKeys + " && " +
            $"( grep -qxF '{publicLine}' {AuthorizedKeys} || printf '%s\\n' '{publicLine}' >> {AuthorizedKeys} ) && " +
            "chmod 700 \"$HOME/.ssh\" && chmod 600 " + AuthorizedKeys;
    }

    internal static string RevokeCommand(string publicLine)
    {
        if (!SshKeys.IsSafePublicLine(publicLine)) throw new ArgumentException(T("Unexpected public key format."), nameof(publicLine));
        // grep exits 1 when no line is left: that is fine. Any other failure keeps the file as it was.
        return "f=" + AuthorizedKeys + "; t=\"$f.printmelody.tmp\"; [ -f \"$f\" ] || exit 0; " +
            $"grep -vxF '{publicLine}' \"$f\" > \"$t\"; s=$?; " +
            "if [ $s -le 1 ]; then chmod 600 \"$t\" && mv -f \"$t\" \"$f\"; else rm -f \"$t\"; exit $s; fi";
    }

    /// <summary>Adds the public key with the current sign-in, then proves a key-only sign-in works.</summary>
    internal void AuthorizeKey(SshKeyPair key)
    {
        string command = AuthorizeCommand(key.PublicLine);
        using (var shell = _connect()) Run(shell, "Add sign-in key", command);
        try
        {
            using var check = _connectAs(new SshCredentials(_user, "", key.PrivatePem));
            Run(check, "Sign in with the key", "true");
        }
        catch (SshAuthenticationException ex)
        {
            // Leave nothing behind that does not work.
            try
            {
                using var shell = _connect();
                shell.Execute(RevokeCommand(key.PublicLine));
            }
            catch (Exception) { }
            throw new PrinterJobProblemException(T("The printer did not accept the key, so password sign-in stays in use. Its SSH server may read keys from another place.") + " " + ex.Message);
        }
    }

    internal void RevokeKey(SshKeyPair key)
    {
        string command = RevokeCommand(key.PublicLine);
        using var shell = _connect();
        Run(shell, "Remove sign-in key", command);
    }
}
