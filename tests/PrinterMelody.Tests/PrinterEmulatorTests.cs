using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrinterMelody.App;
using PrinterMelody.Core;
using Renci.SshNet.Common;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Tests;

/// <summary>A test that needs the local printer emulator. Skipped unless PRINTMELODY_EMULATOR is set.</summary>
public sealed class EmulatorFactAttribute : FactAttribute
{
    public const string Variable = "PRINTMELODY_EMULATOR";

    public EmulatorFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
            Skip = "Needs the printer emulator: run tests/printer-emulator/run-tests.ps1.";
    }
}

/// <summary>
/// End to end over real SSH, without a printer: PrinterClient (SSH.NET) against tests/printer-emulator, a local
/// SSH server that runs every command in a POSIX shell on a stand-in buzzer script. Covers what the in-memory
/// shells of the other tests cannot: shell quoting, here-documents, exit codes, the host key and key sign-in.
/// </summary>
public class PrinterEmulatorTests
{
    private sealed record Emulator(int Port, string User, string Password, string HostKey, string Script,
        string BackupDir, string Tmp, string Home, string Control, string Stock)
    {
        public string Backup => Path.Combine(BackupDir, "beep_sound.sh.orig");
        public string Played => Path.Combine(Home, "played.log");
        public string AuthorizedKeys => Path.Combine(Home, ".ssh", "authorized_keys");
        public string StockText => File.ReadAllText(Stock);
        public long PlayedLength => File.Exists(Played) ? new FileInfo(Played).Length : 0;

        public static Emulator Load()
        {
            string path = Environment.GetEnvironmentVariable(EmulatorFactAttribute.Variable)!;
            Assert.True(File.Exists(path), $"{path} not found: is the printer emulator running?");
            return JsonSerializer.Deserialize<Emulator>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        }

        /// <summary>A client paired with the emulator, as after Find: the host key is already known.</summary>
        public PrinterClient Client(SshCredentials? login = null, Func<bool>? printing = null, TimeSpan? commandTimeout = null) =>
            new("127.0.0.1", login ?? new SshCredentials(User, Password), HostKey, null, default, Port, printing ?? (() => false),
                commandTimeout);

        /// <summary>A client meeting the emulator for the first time, or expecting another identity.</summary>
        public PrinterClient Meeting(string? expectedKey, Func<string, bool> trust) =>
            new("127.0.0.1", new SshCredentials(User, Password), expectedKey, trust, default, Port, () => false);

        /// <summary>What the stand-in buzzer wrote to played.log after <paramref name="mark"/>.</summary>
        public string[] PlayedSince(long mark)
        {
            if (!File.Exists(Played)) return [];
            using var stream = new FileStream(Played, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            stream.Position = mark;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>Staged copies that an operation should have published or removed.</summary>
        public string[] Leftovers() =>
            Directory.GetFiles(Path.GetDirectoryName(Script)!, "*.tmp")
                .Concat(Directory.Exists(BackupDir) ? Directory.GetFiles(BackupDir, "*.tmp") : [])
                .Concat(Directory.GetFiles(Tmp))
                .ToArray();

        /// <summary>The whole printer workflow of the window, connected to the emulator.</summary>
        public PrinterController Controller(IPrinterHost host) => new(host, OperationLog.None,
            (_, login, key, trust, ct) => new PrinterClient("127.0.0.1", login, key, trust, ct, Port, () => false),
            (_, _) => Task.FromResult(false));

        public void RestoreOriginal()
        {
            if (File.ReadAllText(Script) != StockText) Client().Restore();
        }
    }

    /// <summary>A deterministic walk over C4–C7 with mixed lengths and a rest now and then.</summary>
    private static Melody Tune(int bpm, int count, int seed)
    {
        var random = new Random(seed);
        double[] lengths = [0.25, 0.5, 0.5, 1, 1.5];
        var melody = new Melody { Bpm = bpm };
        int midi = 72;
        for (int i = 0; i < count; i++)
        {
            double beats = lengths[random.Next(lengths.Length)];
            if (i % 9 == 8)
            {
                melody.Notes.Add(new Note("R", 0, beats));
                continue;
            }
            midi = Math.Clamp(midi + random.Next(-4, 5), 60, 96);
            melody.Notes.Add(new Note(Melody.NoteNames[midi % 12], midi / 12 - 1, beats));
        }
        return melody;
    }

    private static long[] Periods(Melody melody) => melody.Notes.Where(n => !n.IsRest)
        .Select(n => (long)Math.Round(1e9 / Melody.Frequency(n.Name, n.Octave))).ToArray();

    private static long[] PlayedPeriods(IEnumerable<string> lines) => lines.Where(l => l.StartsWith("tone ", StringComparison.Ordinal))
        .Select(l => long.Parse(l.Split(' ')[1], CultureInfo.InvariantCulture)).ToArray();

    private static double PlayedSeconds(IEnumerable<string> lines) => lines
        .Select(l => l.Split(' '))
        .Sum(p => p[0] switch
        {
            "tone" => double.Parse(p[3], CultureInfo.InvariantCulture),
            "sleep" => double.Parse(p[1], CultureInfo.InvariantCulture),
            _ => 0,
        });

    [EmulatorFact]
    public void InstallPlayAndRestore_RoundTripOverRealSsh()
    {
        var emulator = Emulator.Load();
        try
        {
            // First contact: the identity offered for approval is the emulator's own host key.
            string? offered = null;
            var meeting = emulator.Meeting(null, key =>
            {
                offered = key;
                return true;
            });
            string stock = meeting.ReadScript();
            Assert.Equal(emulator.HostKey, offered);
            Assert.Equal(emulator.HostKey, meeting.ConnectedHostKey);
            Assert.Equal(emulator.StockText, stock);
            Assert.All(ScriptGenerator.ReadInstalled(stock), sound => Assert.Equal(InstalledKind.Stock, sound.Kind));

            // A pack large enough for several upload blocks per command sequence.
            var pack = new Dictionary<int, Melody>
            {
                [1] = Tune(bpm: 150, count: 220, seed: 1),
                [2] = Tune(bpm: 96, count: 12, seed: 2),
                [3] = Tune(bpm: 200, count: 90, seed: 3),
            };
            var client = emulator.Client();
            client.InstallPack(pack);
            string installed = client.ReadScript();
            Assert.True(installed.Length > 4 * 3000, $"Only {installed.Length} characters: not several blocks.");
            var sounds = ScriptGenerator.ReadInstalled(installed);
            for (int mode = 1; mode <= 3; mode++)
            {
                Assert.Equal(InstalledKind.Exact, sounds[mode - 1].Kind);
                Assert.True(pack[mode].SameMusic(sounds[mode - 1].Melody!), $"Mode {mode} came back different.");
                // What the install history keeps is what the printer's file holds.
                Assert.Equal(InstalledKind.Exact, client.LastInstalled![mode - 1].Kind);
                Assert.True(pack[mode].SameMusic(client.LastInstalled[mode - 1].Melody!));
            }
            Assert.Equal(stock, File.ReadAllText(emulator.Backup));
            Assert.Empty(emulator.Leftovers());

            // A second install changes one mode and keeps the first backup: the original.
            client.InstallPack(new Dictionary<int, Melody> { [2] = pack[3] });
            sounds = ScriptGenerator.ReadInstalled(client.ReadScript());
            Assert.True(pack[1].SameMusic(sounds[0].Melody!));
            Assert.True(pack[3].SameMusic(sounds[1].Melody!));
            Assert.Equal(stock, File.ReadAllText(emulator.Backup));

            // The installed script plays exactly the notes and timing of the melody.
            long mark = emulator.PlayedLength;
            client.Play(2);
            string[] played = emulator.PlayedSince(mark);
            Assert.Equal("mode 2", played[0]);
            Assert.Equal(Periods(pack[3]), PlayedPeriods(played));
            Assert.InRange(PlayedSeconds(played), pack[3].TotalSeconds - 0.001 * pack[3].Notes.Count,
                pack[3].TotalSeconds + 0.001 * pack[3].Notes.Count);

            PrinterJob.Restore().Execute(client);
            Assert.Equal(stock, client.ReadScript());
            Assert.Empty(emulator.Leftovers());
        }
        finally
        {
            emulator.RestoreOriginal();
        }
    }

    /// <summary>What the printer's firmware does when a print starts or ends: runs the script without Test's flag.</summary>
    private static void Fire(Emulator emulator, int mode)
    {
        using var ssh = new Renci.SshNet.SshClient("127.0.0.1", emulator.Port, emulator.User, emulator.Password);
        ssh.Connect();
        using var command = ssh.RunCommand($"{PrinterClient.ScriptPath} {mode}");
        Assert.True(command.ExitStatus == 0, $"The buzzer script failed: {command.Error}");
    }

    [EmulatorFact]
    public void QuietHours_SilenceTheFirmwaresCalls_ByThePrintersOwnClock()
    {
        var emulator = Emulator.Load();
        string clock = Path.Combine(emulator.Control, "clock");
        // The printer runs nine hours behind this PC, as a printer on UTC seen from UTC+9.
        var now = DateTime.Now;
        File.WriteAllText(clock, now.AddHours(-9).ToString("HH:mm", CultureInfo.InvariantCulture));
        var song = Tune(bpm: 150, count: 12, seed: 9);
        var pack = new Dictionary<int, Melody> { [1] = song };
        // This hour is inside; it stays inside if the hour turns during the test.
        var tonight = new QuietHours((now.Hour + 23) % 24, (now.Hour + 2) % 24);
        try
        {
            var client = emulator.Client();
            string done = client.InstallPack(pack, tonight);
            Assert.Contains(File.ReadAllText(clock), done);
            var sound = ScriptGenerator.ReadInstalled(client.ReadScript())[0];
            Assert.Equal(tonight, sound.Quiet);
            Assert.True(song.SameMusic(sound.Melody!));
            Assert.Contains(ScriptGenerator.QuietPrefix + $"{tonight.Start} {tonight.End} 9", File.ReadAllText(emulator.Script));

            // The firmware's call stays silent, Test plays the sound anyway.
            long mark = emulator.PlayedLength;
            Fire(emulator, 1);
            Assert.Equal(["mode 1"], emulator.PlayedSince(mark));
            mark = emulator.PlayedLength;
            client.Play(1);
            Assert.Equal(Periods(song), PlayedPeriods(emulator.PlayedSince(mark)));

            // A clock that cannot be read lets the sound play: better a sound at night than none at all.
            File.WriteAllText(clock, "garbage");
            mark = emulator.PlayedLength;
            Fire(emulator, 1);
            Assert.Equal(Periods(song), PlayedPeriods(emulator.PlayedSince(mark)));
            // ...and no quiet hours are installed with it.
            string before = File.ReadAllText(emulator.Script);
            Assert.Throws<InvalidDataException>(() => client.InstallPack(pack, tonight));
            Assert.Equal(before, File.ReadAllText(emulator.Script));

            // Hours that are not now: the firmware's call plays.
            File.WriteAllText(clock, now.AddHours(-9).ToString("HH:mm", CultureInfo.InvariantCulture));
            client.InstallPack(pack, new QuietHours((now.Hour + 3) % 24, (now.Hour + 5) % 24));
            mark = emulator.PlayedLength;
            Fire(emulator, 1);
            Assert.Equal(Periods(song), PlayedPeriods(emulator.PlayedSince(mark)));

            // Without quiet hours the guard goes away, and Restore brings back the stock script.
            client.InstallPack(pack);
            Assert.Null(ScriptGenerator.ReadInstalled(client.ReadScript())[0].Quiet);
            Assert.DoesNotContain("printmelody_hour", File.ReadAllText(emulator.Script));
        }
        finally
        {
            File.Delete(clock);
            emulator.RestoreOriginal();
        }
    }

    [EmulatorFact]
    public void ADraft_PlaysOnThePrinter_WithoutBeingInstalled()
    {
        var emulator = Emulator.Load();
        string before = File.ReadAllText(emulator.Script);
        var draft = Tune(bpm: 160, count: 20, seed: 10);
        long mark = emulator.PlayedLength;

        string result = PrinterJob.Preview(draft, 2).Execute(emulator.Client());

        string[] played = emulator.PlayedSince(mark);
        Assert.Equal("mode 3", played[0]);
        Assert.Equal(Periods(draft), PlayedPeriods(played));
        Assert.Equal(before, File.ReadAllText(emulator.Script));
        Assert.Empty(emulator.Leftovers());
        Assert.Equal(F("Played the draft of slot {0} on the printer. Nothing was installed.", 2), result);
    }

    [EmulatorFact]
    public void AVeryLongMelody_StaysWithinTheCommandLengthOfDropbear()
    {
        var emulator = Emulator.Load();
        try
        {
            var client = emulator.Client();
            var song = Tune(bpm: 240, count: 1500, seed: 4);
            client.InstallPack(new Dictionary<int, Melody> { [3] = song });
            var sound = ScriptGenerator.ReadInstalled(client.ReadScript())[2];
            Assert.Equal(InstalledKind.Exact, sound.Kind);
            Assert.True(song.SameMusic(sound.Melody!));
            Assert.Empty(emulator.Leftovers());
        }
        finally
        {
            emulator.RestoreOriginal();
        }
    }

    /// <summary>The window's side of the printer workflow, answering like a careful user.</summary>
    private sealed class EmulatorHost(Emulator emulator) : IPrinterHost
    {
        public PrinterPair? Pair { get; private set; }
        public bool ManualAddress => true;
        public List<string> States { get; } = new();
        public List<string> Statuses { get; } = new();

        public Task<PrinterEndpoint> ResolveAsync(CancellationToken ct) => Task.FromResult(new PrinterEndpoint("127.0.0.1"));
        public void UsePrinter(PrinterEndpoint printer) { }
        public void SavePair(PrinterPair pair) => Pair = pair;
        public void ShowState(string state, string detail, ConnectionTone tone) => States.Add($"{state}|{detail}|{tone}");
        public void ShowStatus(string text) => Statuses.Add(text);
        public bool Confirm(string title, string question) => true;
        public bool TrustNewHostKey(PrinterEndpoint printer, string fingerprint) => fingerprint == emulator.HostKey;
    }

    [EmulatorFact]
    public async Task ALostConnection_IsExplained_AndItsLeftoversGoWithTheNextInstall()
    {
        var emulator = Emulator.Load();
        var host = new EmulatorHost(emulator);
        var controller = emulator.Controller(host);
        var login = new SshCredentials(emulator.User, emulator.Password);
        string before = File.ReadAllText(emulator.Script);
        string drop = Path.Combine(emulator.Control, "drop-at");
        try
        {
            // The link fails at the first upload block, after reading, the backup and the empty copy.
            File.WriteAllText(drop, "3");
            Assert.False(await controller.RunAsync(PrinterJob.Install([Tune(150, 120, 7), new Melody(), new Melody()]), login, default));
            Assert.Equal($"{T("Offline")}|{T("Connection lost during the operation")}|{ConnectionTone.Error}", host.States[^1]);
            Assert.Equal(T("The printer stopped answering during the operation. Check the printer and read the installed sounds before trying again."), host.Statuses[^1]);
            Assert.Null(host.Pair);
            Assert.Equal(before, File.ReadAllText(emulator.Script));
            Assert.NotEmpty(emulator.Leftovers());

            // The next installation completes, remembers the printer and removes what the lost one left behind.
            var tune = Tune(150, 40, 8);
            Assert.True(await controller.RunAsync(PrinterJob.Install([tune, new Melody(), new Melody()]), login, default));
            Assert.Equal(emulator.HostKey, host.Pair!.HostKey);
            Assert.Empty(emulator.Leftovers());
            Assert.True(tune.SameMusic(ScriptGenerator.ReadInstalled(File.ReadAllText(emulator.Script))[0].Melody!));
        }
        finally
        {
            File.Delete(drop);
            emulator.RestoreOriginal();
        }
    }

    [EmulatorFact]
    public void ALongSound_IsWaitedFor_BeyondTheUsualCommandLimit()
    {
        var emulator = Emulator.Load();
        string realTime = Path.Combine(emulator.Control, "real-sleep");
        // Eight one-second notes played in real time, against a command limit of four seconds.
        var song = new Melody { Bpm = 60, Notes = Enumerable.Range(0, 8).Select(i => new Note(i % 2 == 0 ? "C" : "E", 5, 1)).ToList() };
        try
        {
            emulator.Client().InstallPack(new Dictionary<int, Melody> { [1] = song });
            File.WriteAllText(realTime, "");
            var impatient = emulator.Client(commandTimeout: TimeSpan.FromSeconds(4));
            var clock = Stopwatch.StartNew();
            impatient.Play(1);
            Assert.InRange(clock.Elapsed.TotalSeconds, song.TotalSeconds - 0.5, song.TotalSeconds + 4);
        }
        finally
        {
            File.Delete(realTime);
            emulator.RestoreOriginal();
        }
    }

    /// <summary>
    /// Stands in for the microphone: on Stop it renders what the stand-in buzzer wrote to played.log after Start,
    /// in real time from Start and 0.3 s late, through a resonance that peaks at C6.
    /// </summary>
    private sealed class LoggedSoundRecorder(Emulator emulator) : IAudioRecorder
    {
        public const double LatencySeconds = 0.3;
        public static readonly double PeakHz = CalibrationPlan.Frequency(84);
        private readonly Stopwatch _clock = new();
        private long _mark;

        public int SampleRate => 44100;
        public double RecordedSeconds { get; private set; }
        public int Tones { get; private set; }

        public static double GainDb(double hz) => -10 * Math.Log10(1 + Math.Pow(4 * (hz / PeakHz - PeakHz / hz), 2));

        public void Start()
        {
            _mark = emulator.PlayedLength;
            _clock.Restart();
        }

        public float[] Stop()
        {
            _clock.Stop();
            RecordedSeconds = _clock.Elapsed.TotalSeconds;
            var samples = new float[(int)(RecordedSeconds * SampleRate)];
            var random = new Random(5);
            for (int i = 0; i < samples.Length; i++)
                samples[i] = (float)(0.002 * (random.NextDouble() * 2 - 1));
            double time = LatencySeconds;
            foreach (string[] parts in emulator.PlayedSince(_mark).Select(l => l.Split(' ')))
            {
                if (parts[0] == "sleep")
                {
                    time += double.Parse(parts[1], CultureInfo.InvariantCulture);
                }
                else if (parts[0] == "tone")
                {
                    double hz = 1e9 / long.Parse(parts[1], CultureInfo.InvariantCulture);
                    double seconds = double.Parse(parts[3], CultureInfo.InvariantCulture);
                    double amplitude = 0.3 * Math.Pow(10, GainDb(hz) / 20);
                    int start = (int)(time * SampleRate);
                    int count = (int)(seconds * SampleRate);
                    for (int i = 0; i < count && start + i < samples.Length; i++)
                        samples[start + i] += (float)(amplitude * Math.Sin(2 * Math.PI * hz * i / SampleRate));
                    time += seconds;
                    Tones++;
                }
            }
            return samples;
        }

        public void Dispose()
        {
        }
    }

    [EmulatorFact]
    public void Calibration_PlaysTheSweepFromATemporaryCopy_AndMeasuresWhatItPlayed()
    {
        var emulator = Emulator.Load();
        var client = emulator.Client();
        string before = client.ReadScript();
        var plan = CalibrationPlan.Default;
        var recorder = new LoggedSoundRecorder(emulator);
        CalibrationResult? measured = null;

        string message = PrinterJob.Calibrate(plan, () => recorder, result => measured = result).Execute(client);

        Assert.Equal(plan.Midi.Length, recorder.Tones);
        Assert.True(recorder.RecordedSeconds >= plan.TotalSeconds, $"Listened {recorder.RecordedSeconds:0.00} s only.");
        Assert.NotNull(measured);
        Assert.Null(measured!.Problem);
        var profile = measured.Profile!;
        Assert.True(profile.Measured);
        Assert.InRange(profile.LoudestHz, LoggedSoundRecorder.PeakHz - 1, LoggedSoundRecorder.PeakHz + 1);
        for (int k = 0; k < plan.Midi.Length; k++)
        {
            double expected = LoggedSoundRecorder.GainDb(CalibrationPlan.Frequency(plan.Midi[k]));
            Assert.InRange(profile.Db[k], expected - 1.5, expected + 1.5);
            Assert.InRange(measured.Points[k].OnsetSeconds, LoggedSoundRecorder.LatencySeconds + plan.Onset(k) - 0.03,
                LoggedSoundRecorder.LatencySeconds + plan.Onset(k) + 0.03);
        }
        Assert.Contains("1047 Hz", message);
        Assert.Equal(before, client.ReadScript());
        Assert.Empty(emulator.Leftovers());
    }

    [EmulatorFact]
    public void KeySignIn_IsAddedProvedAndRemoved_KeepingOtherKeys()
    {
        var emulator = Emulator.Load();
        string? original = File.Exists(emulator.AuthorizedKeys) ? File.ReadAllText(emulator.AuthorizedKeys) : null;
        try
        {
            var other = SshKeys.Generate("someone-else");
            Directory.CreateDirectory(Path.GetDirectoryName(emulator.AuthorizedKeys)!);
            File.WriteAllText(emulator.AuthorizedKeys, other.PublicLine + "\n");
            var key = SshKeys.Generate(SshKeys.SafeComment("printmelody@emulator"));

            var add = PrinterJob.AuthorizeKey(key);
            Assert.Equal((key.Fingerprint, true), add.KeyChange);
            Assert.Contains(key.Fingerprint, add.Execute(emulator.Client()));
            add.Execute(emulator.Client());
            Assert.Equal([other.PublicLine, key.PublicLine], File.ReadAllLines(emulator.AuthorizedKeys));

            // The key alone now signs in, and works for every operation.
            var keyOnly = emulator.Client(new SshCredentials(emulator.User, "", key.PrivatePem));
            Assert.Equal(emulator.StockText, keyOnly.ReadScript());

            PrinterJob.RevokeKey(key).Execute(keyOnly);
            Assert.Equal([other.PublicLine], File.ReadAllLines(emulator.AuthorizedKeys));
            Assert.Throws<SshAuthenticationException>(() => keyOnly.ReadScript());
            Assert.Throws<SshAuthenticationException>(() => emulator.Client(new SshCredentials(emulator.User, "wrong")).ReadScript());
        }
        finally
        {
            if (original == null) File.Delete(emulator.AuthorizedKeys);
            else File.WriteAllText(emulator.AuthorizedKeys, original);
        }
    }

    [EmulatorFact]
    public void AKeyThePrinterIgnores_IsTakenBackOut_AndThePasswordStays()
    {
        var emulator = Emulator.Load();
        string refuse = Path.Combine(emulator.Control, "refuse-keys");
        string? original = File.Exists(emulator.AuthorizedKeys) ? File.ReadAllText(emulator.AuthorizedKeys) : null;
        File.WriteAllText(refuse, "");
        try
        {
            var key = SshKeys.Generate(SshKeys.SafeComment("printmelody@emulator"));
            var problem = Assert.Throws<PrinterJobProblemException>(() => PrinterJob.AuthorizeKey(key).Execute(emulator.Client()));
            Assert.Contains("did not accept the key", problem.Message);
            Assert.DoesNotContain(key.PublicLine, File.ReadAllLines(emulator.AuthorizedKeys));
            Assert.Equal(emulator.StockText, emulator.Client().ReadScript());
        }
        finally
        {
            File.Delete(refuse);
            if (original == null) File.Delete(emulator.AuthorizedKeys);
            else File.WriteAllText(emulator.AuthorizedKeys, original);
        }
    }

    [EmulatorFact]
    public void AnotherIdentity_IsRefused_BeforeAnyCommandRuns()
    {
        var emulator = Emulator.Load();
        string impostor = Convert.ToBase64String(SHA256.HashData("another printer"u8.ToArray())).TrimEnd('=');
        long mark = emulator.PlayedLength;

        var pinned = emulator.Meeting(impostor, _ => true);
        var error = Assert.Throws<InvalidOperationException>(() => pinned.Play(1));
        Assert.Contains("SSH identity not trusted", error.Message);

        var declined = emulator.Meeting(null, _ => false);
        Assert.Throws<InvalidOperationException>(() => declined.Play(1));
        Assert.Equal(mark, emulator.PlayedLength);
    }

    [EmulatorFact]
    public void APrintThatStarts_StopsTheChange_AndLeavesNothingBehind()
    {
        var emulator = Emulator.Load();
        string before = File.ReadAllText(emulator.Script);
        long mark = emulator.PlayedLength;
        var busy = emulator.Client(printing: () => true);

        Assert.Throws<InvalidOperationException>(() => busy.InstallPack(new Dictionary<int, Melody> { [1] = Tune(120, 40, 5) }));
        Assert.Throws<InvalidOperationException>(() => busy.Restore());
        Assert.Throws<InvalidOperationException>(() => busy.Play(1));
        Assert.Throws<InvalidOperationException>(() => busy.PlayTemporary(CalibrationPlan.Default.ToMelody()));

        Assert.Equal(before, File.ReadAllText(emulator.Script));
        Assert.Equal(mark, emulator.PlayedLength);
        Assert.Empty(emulator.Leftovers());
    }
}
