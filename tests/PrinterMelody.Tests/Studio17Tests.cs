using System.Drawing;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using PrinterMelody.App;
using PrinterMelody.Core;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace PrinterMelody.Tests;

/// <summary>Version 1.7: operation log, updates, sign-in key, buzzer calibration and the extracted controllers.</summary>
public class Studio17Tests : IDisposable
{
    private const string Script = "#!/bin/sh\nmode1_sequence()\n{\n    echo one\n}\n" +
        "mode2_sequence()\n{\n    echo two\n}\nmode3_sequence()\n{\n    echo three\n}\n";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "printmelody-tests", Guid.NewGuid().ToString("N"));

    public Studio17Tests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); }
        catch (IOException) { }
    }

    private sealed class Shell : IPrinterShell
    {
        public List<string> Commands { get; } = new();
        public Func<string, CommandResult>? Reply { get; init; }

        public CommandResult Execute(string command)
        {
            Commands.Add(command);
            return Reply?.Invoke(command) ?? new CommandResult(0, command == $"cat {PrinterClient.ScriptPath}" ? Script : "", "");
        }

        public void Dispose() { }
    }

    // --- Operation log ---

    [Fact]
    public void OperationLog_WritesOneTabSeparatedLinePerOperation_WithoutThePassword()
    {
        var now = new DateTimeOffset(2026, 12, 22, 10, 30, 5, TimeSpan.FromHours(1));
        var log = new OperationLog(_folder, () => now);
        log.Write("Install", "sparkx (192.168.1.50)", "ok", TimeSpan.FromSeconds(2.5),
            "Installed\tmode 1\nwith s3cret-pass inside", ["s3cret-pass"]);
        var lines = File.ReadAllLines(log.PathFor(now));
        Assert.Equal(OperationLog.Header, lines[0]);
        var fields = lines[1].Split('\t');
        Assert.Equal(["2026-12-22T10:30:05.000+01:00", "Install", "sparkx (192.168.1.50)", "ok", "2.500"], fields[..5]);
        Assert.Equal("Installed mode 1 with *** inside", fields[5]);
        Assert.DoesNotContain("s3cret", File.ReadAllText(log.PathFor(now)));
        Assert.Null(log.LastError);
        Assert.EndsWith("printer-20261222.log", log.PathFor(now));
    }

    [Fact]
    public void OperationLog_RotatesLargeFiles_DropsOldOnes_AndNeverThrows()
    {
        var now = DateTimeOffset.Now;
        string old = Path.Combine(_folder, "printer-20000101.log");
        File.WriteAllText(old, "old");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-30));
        var log = new OperationLog(_folder, () => now, maxBytes: 4096);
        for (int i = 0; i < 80; i++) log.Write("Test", "printer", "ok", null, new string('x', 100));
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(Path.Combine(_folder, $"printer-{now:yyyyMMdd}.1.log")));
        Assert.All(Directory.GetFiles(_folder), file => Assert.True(new FileInfo(file).Length < 4096 + 400));

        string blocker = Path.Combine(_folder, "not-a-folder");
        File.WriteAllText(blocker, "");
        var broken = new OperationLog(Path.Combine(blocker, "logs"));
        broken.Write("Test", "printer", "ok");
        Assert.NotNull(broken.LastError);
        OperationLog.None.Write("Test", "printer", "ok");
        Assert.Equal("", OperationLog.None.Folder);
    }

    [Fact]
    public void OperationLog_RemovesKeyMaterial_AndShortSecretsAreLeftAlone()
    {
        Assert.Equal("[key material removed]", OperationLog.Redact("-----BEGIN RSA PRIVATE KEY-----\nabc", null));
        Assert.Equal("exit 1", OperationLog.Redact("exit 1", ["1"]));
        Assert.Equal("user *** refused", OperationLog.Redact("user hunter2 refused", ["hunter2", null, ""]));
    }

    // --- Updates ---

    private sealed class FakeGitHub(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static string Release(string tag, bool prerelease = false, string url = "https://github.com/tiadiff/Creality-PrintMelody/releases/tag/v9") =>
        JsonSerializer.Serialize(new { tag_name = tag, name = "Release " + tag, html_url = url, draft = false, prerelease, published_at = "2026-12-20T10:00:00Z" });

    [Fact]
    public async Task UpdateChecker_ReportsOnlyANewerPublishedRelease()
    {
        var handler = new FakeGitHub(HttpStatusCode.OK, Release("v1.8.0"));
        var update = await new UpdateChecker(handler).FindUpdateAsync(new Version(1, 7, 0), CancellationToken.None);
        Assert.NotNull(update);
        Assert.Equal(new Version(1, 8, 0), update!.Version);
        Assert.Equal("https://github.com/tiadiff/Creality-PrintMelody/releases/tag/v9", update.Url);
        Assert.Equal(UpdateChecker.LatestReleaseApi, handler.Request!.RequestUri!.ToString());
        Assert.Contains("SparkXMelodyStudio", handler.Request.Headers.UserAgent.ToString());

        Assert.Null(await new UpdateChecker(new FakeGitHub(HttpStatusCode.OK, Release("v1.7.0"))).FindUpdateAsync(new Version(1, 7, 0, 0), default));
        Assert.Null(await new UpdateChecker(new FakeGitHub(HttpStatusCode.OK, Release("v1.6.2"))).FindUpdateAsync(new Version(1, 7, 0), default));
        Assert.Null(await new UpdateChecker(new FakeGitHub(HttpStatusCode.OK, Release("v2.0.0", prerelease: true))).FindUpdateAsync(new Version(1, 7, 0), default));
        Assert.Null(await new UpdateChecker(new FakeGitHub(HttpStatusCode.NotFound, "{}")).FindUpdateAsync(new Version(1, 7, 0), default));
        Assert.Null(await new UpdateChecker(new FakeGitHub(HttpStatusCode.OK, "not json")).FindUpdateAsync(new Version(1, 7, 0), default));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            new UpdateChecker(new FakeGitHub(HttpStatusCode.Forbidden, "rate limited")).FindUpdateAsync(new Version(1, 7, 0), default));
    }

    [Fact]
    public void UpdateChecker_OnlyOpensThisProjectsReleasePages_AndChecksOnceADay()
    {
        var spoofed = UpdateChecker.Parse(Release("v3.0.0", url: "https://evil.example/download.exe"))!;
        Assert.Equal(UpdateChecker.ReleasesPage, spoofed.Url);
        Assert.False(UpdateChecker.IsReleasePage("http://github.com/tiadiff/Creality-PrintMelody/releases"));
        Assert.False(UpdateChecker.IsReleasePage("https://github.com/someone/else/releases"));
        Assert.True(UpdateChecker.IsReleasePage("https://github.com/tiadiff/Creality-PrintMelody/releases/tag/v1.7.0"));

        Assert.True(UpdateChecker.TryParseTag("v1.7", out var shortTag));
        Assert.Equal(new Version(1, 7, 0), shortTag);
        Assert.False(UpdateChecker.TryParseTag("v1.8.0-beta.1", out _));
        Assert.False(UpdateChecker.TryParseTag("latest", out _));

        var now = DateTimeOffset.Now;
        Assert.True(UpdateChecker.IsDue(null, now));
        Assert.False(UpdateChecker.IsDue(now.AddHours(-3), now));
        Assert.True(UpdateChecker.IsDue(now.AddDays(-1.1), now));
        Assert.True(UpdateChecker.IsDue(now.AddDays(3), now));
        Assert.Equal(new Version(1, 7, 0), UpdateChecker.CurrentVersion);
    }

    // --- Sign-in key ---

    [Fact]
    public void SshKey_IsAnOpenSshRsaKey_ThatSshNetReadsAsTheSameKey()
    {
        var pair = SshKeys.Generate("printmelody@TEST PC");
        Assert.True(SshKeys.IsSafePublicLine(pair.PublicLine));
        Assert.StartsWith("ssh-rsa AAAAB3NzaC1yc2E", pair.PublicLine);
        Assert.EndsWith(" printmelody@TEST-PC", pair.PublicLine);
        Assert.StartsWith("-----BEGIN RSA PRIVATE KEY-----", pair.PrivatePem);
        Assert.Matches("^SHA256:[A-Za-z0-9+/]{43}$", pair.Fingerprint);
        Assert.DoesNotContain("PRIVATE", pair.ToString());

        using var file = new PrivateKeyFile(new MemoryStream(Encoding.ASCII.GetBytes(pair.PrivatePem)));
        byte[] blob = SshKeys.PublicBlob(pair.PublicLine);
        Assert.Contains(file.HostKeyAlgorithms, algorithm => algorithm.Data.AsSpan().SequenceEqual(blob));

        Assert.False(SshKeys.IsSafePublicLine("ssh-rsa AAAA x'; rm -rf / #"));
        Assert.False(SshKeys.IsSafePublicLine("ssh-rsa AAAA"));
        Assert.Equal("a-b-c", SshKeys.SafeComment("a b'c"));
    }

    [Fact]
    public void SshKeyStore_KeepsThePrivateHalfEncrypted_AndRejectsAMismatchedFile()
    {
        var store = new SshKeyStore(_folder);
        Assert.Null(store.Load());
        Assert.Null(store.PublicFingerprint());
        var pair = store.LoadOrCreate("printmelody@test");
        Assert.Equal(pair, store.Load());
        Assert.Equal(pair.Fingerprint, store.PublicFingerprint());
        byte[] saved = File.ReadAllBytes(Path.Combine(_folder, "printer-key.dpapi"));
        Assert.DoesNotContain("PRIVATE KEY", Encoding.ASCII.GetString(saved));

        var other = SshKeys.Generate("other");
        File.WriteAllText(Path.Combine(_folder, "printer-key.pub"), other.PublicLine);
        Assert.Throws<InvalidDataException>(() => store.Load());
        store.Delete();
        Assert.False(store.Exists);

        var foreign = new SshKeyStore(_folder, data => data, _ => throw new System.Security.Cryptography.CryptographicException("other account"));
        foreign.Save(pair);
        Assert.Throws<InvalidDataException>(() => foreign.Load());
    }

    [Fact]
    public void Credentials_TryTheKeyBeforeThePassword_AndNeverPrintSecrets()
    {
        var pair = SshKeys.Generate("printmelody");
        var owned = new List<IDisposable>();
        var both = PrinterClient.SignInMethods(new SshCredentials("root", "pw", pair.PrivatePem), owned);
        Assert.IsType<PrivateKeyAuthenticationMethod>(both[0]);
        Assert.IsType<PasswordAuthenticationMethod>(both[1]);
        Assert.IsType<PrivateKeyAuthenticationMethod>(Assert.Single(PrinterClient.SignInMethods(new SshCredentials("root", "", pair.PrivatePem), owned)));
        Assert.IsType<PasswordAuthenticationMethod>(Assert.Single(PrinterClient.SignInMethods(new SshCredentials("root", ""), owned)));
        foreach (var item in owned) item.Dispose();
        string shown = new SshCredentials("root", "hunter2", pair.PrivatePem).ToString();
        Assert.Equal("root (key)", shown);
    }

    [Fact]
    public void AuthorizeKey_AppendsOnce_ThenProvesAKeyOnlySignIn()
    {
        var pair = SshKeys.Generate("printmelody");
        var shell = new Shell();
        var keyShell = new Shell();
        SshCredentials? checkedWith = null;
        var client = new PrinterClient(() => shell, connectAs: login =>
        {
            checkedWith = login;
            return keyShell;
        });
        string result = PrinterJob.AuthorizeKey(pair).Execute(client);

        string command = Assert.Single(shell.Commands);
        Assert.Contains($"grep -qxF '{pair.PublicLine}' \"$HOME/.ssh/authorized_keys\"", command);
        Assert.Contains($"printf '%s\\n' '{pair.PublicLine}' >> \"$HOME/.ssh/authorized_keys\"", command);
        Assert.Contains("chmod 700 \"$HOME/.ssh\" && chmod 600 \"$HOME/.ssh/authorized_keys\"", command);
        Assert.Equal(["true"], keyShell.Commands);
        Assert.Equal("", checkedWith!.Password);
        Assert.Equal(pair.PrivatePem, checkedWith.PrivateKeyPem);
        Assert.Contains(pair.Fingerprint, result);
        Assert.Equal((pair.Fingerprint, true), PrinterJob.AuthorizeKey(pair).KeyChange);
        Assert.Equal(((string?)null, true), PrinterJob.RevokeKey(pair).KeyChange);
    }

    [Fact]
    public void AuthorizeKey_WhenTheKeyIsRefused_RemovesItAgainAndKeepsThePassword()
    {
        var pair = SshKeys.Generate("printmelody");
        var shell = new Shell();
        var client = new PrinterClient(() => shell, connectAs: _ => throw new SshAuthenticationException("Permission denied (publickey)."));
        var error = Assert.Throws<PrinterJobProblemException>(() => PrinterJob.AuthorizeKey(pair).Execute(client));
        Assert.Contains("password sign-in stays in use", error.Message);
        Assert.Equal(2, shell.Commands.Count);
        Assert.Equal(PrinterClient.RevokeCommand(pair.PublicLine), shell.Commands[1]);
        Assert.Contains("if [ $s -le 1 ]; then chmod 600 \"$t\" && mv -f \"$t\" \"$f\"; else rm -f \"$t\"; exit $s; fi", shell.Commands[1]);
        Assert.Throws<ArgumentException>(() => PrinterClient.AuthorizeCommand("ssh-rsa AAAA' ; reboot #"));
    }

    // --- Long scores and the command limit of the printer's SSH server ---

    private static Melody LongTune(int count)
    {
        var melody = new Melody { Bpm = 240 };
        for (int i = 0; i < count; i++)
        {
            int midi = 60 + i * 7 % 37;
            melody.Notes.Add(i % 11 == 10
                ? new Note("R", 0, 0.5)
                : new Note(Melody.NoteNames[midi % 12], midi / 12 - 1, (i % 3 + 1) * 0.25));
        }
        return melody;
    }

    [Fact]
    public void ALongScore_IsSpreadOverShortCommentLines_AndReadsBackExactly()
    {
        var song = LongTune(1500);
        var lines = ScriptGenerator.ScoreLines(song);
        Assert.True(lines.Count > 1);
        Assert.StartsWith(ScriptGenerator.MetadataPrefix + "2 240 ", lines[0]);
        Assert.All(lines.Skip(1), line => Assert.StartsWith(ScriptGenerator.ContinuationPrefix, line));
        Assert.All(lines, line => Assert.InRange(line.Length, 1, ScriptGenerator.ScoreLineLength));

        string script = ScriptGenerator.Patch(Script, song, [3]);
        var sound = ScriptGenerator.ReadInstalled(script)[2];
        Assert.Equal(InstalledKind.Exact, sound.Kind);
        Assert.True(song.SameMusic(sound.Melody!));

        // Every upload command stays far below what the printer's SSH server accepts.
        Assert.All(PrinterClient.StageCommands($"{PrinterClient.ScriptPath}.x.tmp", script.TrimEnd('\n')),
            command => Assert.InRange(Encoding.UTF8.GetByteCount(command), 1, 3200));

        // A short score keeps the one-line format that older versions read.
        var tune = LongTune(40);
        Assert.Equal([ScriptGenerator.MetadataPrefix + ScriptGenerator.EncodeScore(tune)], ScriptGenerator.ScoreLines(tune));
    }

    [Fact]
    public void ACommandTooLongForThePrinter_FailsAtOnce_AndLeavesNothingBehind()
    {
        // One huge line in the printer's own script would make an upload block that Dropbear refuses.
        string huge = Script.Replace("#!/bin/sh\n", "#!/bin/sh\n# " + new string('x', 9000) + "\n");
        var shell = new Shell { Reply = command => new CommandResult(0, command == $"cat {PrinterClient.ScriptPath}" ? huge : "", "") };

        var error = Assert.Throws<IOException>(() =>
            new PrinterClient(() => shell).InstallPack(new Dictionary<int, Melody> { [1] = LongTune(10) }));

        Assert.Contains("too long", error.Message);
        Assert.All(shell.Commands, command => Assert.InRange(Encoding.UTF8.GetByteCount(command), 1, PrinterClient.MaxCommandBytes));
        Assert.StartsWith("rm -f ", shell.Commands[^1]);
        Assert.DoesNotContain(shell.Commands, command => command.StartsWith("mv -f", StringComparison.Ordinal));
    }

    /// <summary>Records the time limit given to each command.</summary>
    private sealed class TimedShell(string script) : IPrinterShell
    {
        public List<(string Command, TimeSpan? Timeout)> Calls { get; } = new();

        public CommandResult Execute(string command) => Record(command, null);

        public CommandResult Execute(string command, TimeSpan timeout) => Record(command, timeout);

        private CommandResult Record(string command, TimeSpan? timeout)
        {
            Calls.Add((command, timeout));
            return new CommandResult(0, command == $"cat {PrinterClient.ScriptPath}" ? script : "", "");
        }

        public void Dispose() { }
    }

    [Fact]
    public void PlayingALongSound_WaitsForItsWholeLength()
    {
        // 150 one-second notes: longer than the usual two-minute command limit.
        var song = new Melody { Bpm = 60, Notes = Enumerable.Range(0, 150).Select(_ => new Note("C", 5, 1)).ToList() };
        var limit = PrinterClient.DefaultCommandTimeout + TimeSpan.FromSeconds(song.TotalSeconds);

        var installed = new TimedShell(ScriptGenerator.Patch(Script, song, [2]));
        new PrinterClient(() => installed).Play(2);
        Assert.Equal($"cat {PrinterClient.ScriptPath}", installed.Calls[0].Command);
        Assert.Equal(limit, installed.Calls.Single(c => c.Command == $"{ScriptGenerator.TestVariable}=1 {PrinterClient.ScriptPath} 2").Timeout);

        // A stock sound keeps the usual limit; a temporary copy waits for its own melody.
        var stock = new TimedShell(Script);
        new PrinterClient(() => stock).Play(1);
        Assert.Equal(PrinterClient.DefaultCommandTimeout, stock.Calls.Single(c => c.Command == $"{ScriptGenerator.TestVariable}=1 {PrinterClient.ScriptPath} 1").Timeout);
        var temporary = new TimedShell(Script);
        new PrinterClient(() => temporary).PlayTemporary(song);
        Assert.Equal(limit, temporary.Calls.Single(c => c.Command.StartsWith("sh ", StringComparison.Ordinal)).Timeout);
        Assert.All(temporary.Calls.Where(c => !c.Command.StartsWith("sh ", StringComparison.Ordinal)), c => Assert.Null(c.Timeout));
    }

    // --- Calibration and the Buzzer preview ---

    [Fact]
    public void PlayTemporary_RunsAPatchedCopyFromTmp_AndNeverTouchesTheInstalledScript()
    {
        var shell = new Shell();
        bool started = false;
        new PrinterClient(() => shell).PlayTemporary(CalibrationPlan.Default.ToMelody(), () => started = shell.Commands.Count > 0);
        Assert.True(started);
        string copy = shell.Commands[1].Split(' ')[3];
        Assert.StartsWith(PrinterClient.TestScriptPrefix, copy);
        Assert.Equal($"cp -p {PrinterClient.ScriptPath} {copy} && : > {copy}", shell.Commands[1]);
        Assert.Contains($"sh {copy} 3", shell.Commands);
        Assert.Equal($"rm -f {copy}", shell.Commands[^1]);
        Assert.DoesNotContain(shell.Commands, c => c.Contains($"mv -f") || c.Contains($"> {PrinterClient.ScriptPath}") || c.StartsWith($"{PrinterClient.ScriptPath} "));
        string staged = string.Concat(shell.Commands.Where(c => c.StartsWith($"cat >> {copy}")));
        Assert.Contains("echo one", staged);
        Assert.DoesNotContain("echo three", staged);
    }

    [Fact]
    public void CalibrationPlan_IsAThirteenToneSweepFromC4ToC7()
    {
        var plan = CalibrationPlan.Default;
        var melody = plan.ToMelody();
        Assert.Equal(new[] { 60, 63, 66, 69, 72, 75, 78, 81, 84, 87, 90, 93, 96 }, plan.Midi);
        Assert.Equal(13, melody.Notes.Count(n => !n.IsRest));
        Assert.Equal(plan.TotalSeconds, melody.TotalSeconds, 6);
        Assert.InRange(plan.TotalSeconds, 9, 10);
        Assert.Equal("C7", melody.Notes.Where(n => !n.IsRest).Last().Name + melody.Notes.Where(n => !n.IsRest).Last().Octave);
    }

    private static float[] Recording(CalibrationPlan plan, Func<double, double> gainDb, double delay, double drift, double noise,
        double level = 0.3, int seed = 7)
    {
        const int rate = 44100;
        int length = (int)((delay + plan.TotalSeconds + drift * plan.Midi.Length + 1.2) * rate);
        var samples = new float[length];
        var random = new Random(seed);
        for (int i = 0; i < length; i++)
            samples[i] = (float)(noise * (random.NextDouble() * 2 - 1) + 0.004 * Math.Sin(2 * Math.PI * 50 * i / rate));
        double loudest = plan.Midi.Max(m => gainDb(CalibrationPlan.Frequency(m)));
        for (int k = 0; k < plan.Midi.Length; k++)
        {
            double hz = CalibrationPlan.Frequency(plan.Midi[k]);
            double amplitude = level * Math.Pow(10, (gainDb(hz) - loudest) / 20);
            int start = (int)((delay + plan.Onset(k) + drift * k) * rate);
            int count = (int)(plan.SoundingSeconds * rate);
            for (int i = 0; i < count && start + i < length; i++)
                samples[start + i] += (float)(Math.Sin(2 * Math.PI * hz * i / rate) >= 0 ? amplitude : -amplitude);
        }
        return samples;
    }

    private static double Resonance(double hz) => -10 * Math.Log10(1 + 4 * Math.Pow(hz / 1800 - 1800 / hz, 2));

    [Theory]
    [InlineData(0.15, 0.0)]
    [InlineData(0.83, 0.012)]
    [InlineData(1.6, -0.008)]
    public void Calibration_FindsEveryToneDespiteDelayAndDrift_AndMeasuresTheCurve(double delay, double drift)
    {
        var plan = CalibrationPlan.Default;
        var result = BuzzerCalibration.Analyze(Recording(plan, Resonance, delay, drift, 0.003), 44100, plan);
        Assert.Null(result.Problem);
        var profile = result.Profile!;
        Assert.True(profile.Measured);
        Assert.Equal(13, profile.Hz.Length);
        double loudest = plan.Midi.Max(m => Resonance(CalibrationPlan.Frequency(m)));
        for (int k = 0; k < plan.Midi.Length; k++)
        {
            double expected = Resonance(CalibrationPlan.Frequency(plan.Midi[k])) - loudest;
            Assert.InRange(profile.Db[k], expected - 1.5, expected + 1.5);
            Assert.InRange(result.Points[k].OnsetSeconds, delay + plan.Onset(k) + drift * k - 0.03, delay + plan.Onset(k) + drift * k + 0.03);
        }
        Assert.InRange(profile.LoudestHz, 1400, 2200);
    }

    /// <summary>A room: the direct sound plus sparse reflections that die away exponentially (random signs).</summary>
    private static (double Delay, double Gain)[] Room(int seed, int count, double longest, double rt60, double reverbDb)
    {
        var random = new Random(seed);
        var taps = Enumerable.Range(0, count)
            .Select(_ => 0.005 + random.NextDouble() * (longest - 0.005))
            .Select(delay => (Delay: delay, Gain: (random.Next(2) * 2 - 1) * Math.Exp(-6.9 * delay / rt60)))
            .ToArray();
        double scale = Math.Sqrt(Math.Pow(10, reverbDb / 10) / taps.Sum(t => t.Gain * t.Gain));
        return taps.Select(t => (t.Delay, t.Gain * scale)).ToArray();
    }

    private static float[] Reverberate(float[] dry, int rate, (double Delay, double Gain)[] taps)
    {
        var wet = (float[])dry.Clone();
        foreach (var (delay, gain) in taps)
        {
            int shift = (int)Math.Round(delay * rate);
            for (int i = shift; i < dry.Length; i++)
                wet[i] += (float)(gain * dry[i - shift]);
        }
        return wet;
    }

    /// <summary>Steady level of a tone through the room, in dB.</summary>
    private static double RoomDb(double hz, (double Delay, double Gain)[] taps)
    {
        double re = 1, im = 0;
        foreach (var (delay, gain) in taps)
        {
            re += gain * Math.Cos(2 * Math.PI * hz * delay);
            im -= gain * Math.Sin(2 * Math.PI * hz * delay);
        }
        return 10 * Math.Log10(re * re + im * im);
    }

    [Fact]
    public void Calibration_MeasuresBuzzerAndEarlyReflectionsTogether()
    {
        var plan = CalibrationPlan.Default;
        var taps = Room(seed: 3, count: 40, longest: 0.08, rt60: 0.3, reverbDb: -3);
        var result = BuzzerCalibration.Analyze(Reverberate(Recording(plan, Resonance, 0.6, 0.004, 0.002), 44100, taps), 44100, plan);

        Assert.Null(result.Problem);
        double Expected(int k) => Resonance(CalibrationPlan.Frequency(plan.Midi[k])) + RoomDb(CalibrationPlan.Frequency(plan.Midi[k]), taps);
        double loudest = Enumerable.Range(0, plan.Midi.Length).Max(Expected);
        for (int k = 0; k < plan.Midi.Length; k++)
        {
            Assert.InRange(result.Profile!.Db[k], Expected(k) - loudest - 1.5, Expected(k) - loudest + 1.5);
            Assert.InRange(result.Points[k].OnsetSeconds, 0.6 + plan.Onset(k) + 0.004 * k - 0.03, 0.6 + plan.Onset(k) + 0.004 * k + 0.03);
        }
    }

    [Theory]
    [InlineData(0.5, -12)]
    [InlineData(1.2, -12)]
    [InlineData(1.2, -6)]
    public void Calibration_KeepsEveryToneInPlace_InAReverberantRoom(double rt60, double reverbDb)
    {
        var plan = CalibrationPlan.Default;
        var taps = Room(seed: 9, count: 160, longest: rt60, rt60: rt60, reverbDb: reverbDb);
        var result = BuzzerCalibration.Analyze(Reverberate(Recording(plan, Resonance, 0.4, 0, 0.002), 44100, taps), 44100, plan);

        // The tail of each tone must not drag its measured position (or level) late.
        Assert.Null(result.Problem);
        double Expected(int k) => Resonance(CalibrationPlan.Frequency(plan.Midi[k])) + RoomDb(CalibrationPlan.Frequency(plan.Midi[k]), taps);
        double loudest = Enumerable.Range(0, plan.Midi.Length).Max(Expected);
        for (int k = 0; k < plan.Midi.Length; k++)
        {
            Assert.InRange(result.Profile!.Db[k], Expected(k) - loudest - 2, Expected(k) - loudest + 2);
            Assert.InRange(result.Points[k].OnsetSeconds, 0.4 + plan.Onset(k) - 0.03, 0.4 + plan.Onset(k) + 0.03);
        }
    }

    [Fact]
    public void Calibration_ExplainsARecordingItCannotUse()
    {
        var plan = CalibrationPlan.Default;
        var silent = BuzzerCalibration.Analyze(Recording(plan, _ => 0, 0.4, 0, 0.01, level: 0), 44100, plan);
        Assert.Null(silent.Profile);
        Assert.Contains("too quiet", silent.Problem);

        var clipped = Recording(plan, _ => 0, 0.4, 0, 0.001, level: 2);
        Assert.Contains("overloaded", BuzzerCalibration.Analyze(clipped, 44100, plan).Problem);
        Assert.Contains("shorter", BuzzerCalibration.Analyze(new float[44100], 44100, plan).Problem);
    }

    [Fact]
    public void BuzzerProfile_InterpolatesOverLogFrequency_AndRollsOffOutsideTheMeasurement()
    {
        var profile = new BuzzerProfile([500, 1000, 2000], [-6, 0, -12]);
        Assert.Equal(-3, profile.GainDb(Math.Sqrt(500 * 1000)), 6);
        Assert.Equal(0, profile.GainDb(1000), 6);
        Assert.Equal(-12 - 6, profile.GainDb(4000), 6);
        Assert.Equal(-6 - 6, profile.GainDb(250), 6);
        Assert.Equal(1000, profile.LoudestHz);
        Assert.InRange(BuzzerProfile.Estimated.LoudestHz, 523, 1047);
        Assert.Throws<InvalidDataException>(() => new BuzzerProfile([1000, 500], [0, 0]).Validate());
        Assert.Throws<InvalidDataException>(() => new BuzzerProfile([500], [0]).Validate());
        Assert.Throws<InvalidDataException>(() => new BuzzerProfile([500, 1000], [0, double.NaN]).Validate());
    }

    private static double Rms(byte[] pcm, int from, int count)
    {
        double sum = 0;
        for (int i = from; i < from + count; i++)
        {
            double s = BitConverter.ToInt16(pcm, 2 * i);
            sum += s * s;
        }
        return Math.Sqrt(sum / count);
    }

    [Fact]
    public void BuzzerPreview_FollowsTheProfile_LoudestInTheSweetSpot()
    {
        var melody = new Melody { Bpm = 120, Notes = { new Note("C", 4, 1), new Note("A", 5, 1) } };
        byte[] buzzer = Previewer.Render(melody, PreviewToneMode.Buzzer, 1, BuzzerProfile.Estimated);
        byte[] piezo = Previewer.Render(melody, PreviewToneMode.Piezo, 1);
        Assert.Equal(piezo.Length, buzzer.Length);
        double low = Rms(buzzer, 2000, 15000), sweet = Rms(buzzer, 22050 + 2000, 15000);
        Assert.True(low < sweet * 0.6, $"C4 {low:0} should be much quieter than A5 {sweet:0}");

        var flat = new ToneSynth(PreviewToneMode.Buzzer, new BuzzerProfile([20, 24000], [0, 0])).Table(440);
        Assert.InRange(flat.Max(), 1.0, 1.25);
        Assert.InRange(flat.Average(), -0.01, 0.01);
    }

    // --- Printer controller ---

    private sealed class FakeHost : IPrinterHost
    {
        public PrinterPair? Pair { get; set; }
        public bool ManualAddress { get; set; }
        public PrinterEndpoint Printer { get; set; } = new("192.168.1.50", "sparkx", "AA-BB-CC-DD-EE-FF");
        public PrinterEndpoint? Used { get; private set; }
        public bool Approve { get; set; } = true;
        public bool FailSave { get; set; }
        public List<string> States { get; } = new();
        public List<string> Statuses { get; } = new();
        public List<string> Questions { get; } = new();
        public List<PrinterPair> Saved { get; } = new();

        public Task<PrinterEndpoint> ResolveAsync(CancellationToken ct) => Task.FromResult(Printer);
        public void UsePrinter(PrinterEndpoint printer) => Used = printer;

        public void SavePair(PrinterPair pair)
        {
            Pair = pair;
            if (FailSave) throw new IOException("disk full");
            Saved.Add(pair);
        }

        public void ShowState(string state, string detail, ConnectionTone tone) => States.Add($"{state}|{detail}|{tone}");
        public void ShowStatus(string text) => Statuses.Add(text);

        public bool Confirm(string title, string question)
        {
            Questions.Add(question);
            return Approve;
        }

        public bool TrustNewHostKey(PrinterEndpoint printer, string fingerprint) => true;
    }

    private (PrinterController Controller, OperationLog Log) Controller(FakeHost host, Func<PrinterClient> client, bool printing = false)
    {
        var log = new OperationLog(_folder);
        return (new PrinterController(host, log, (_, _, _, _, _) => client(), (_, _) => Task.FromResult(printing)), log);
    }

    private string LogText(OperationLog log) => File.ReadAllText(log.PathFor(DateTimeOffset.Now));

    [Fact]
    public async Task Controller_RunsAJob_RemembersTheVerifiedPrinter_AndLogsIt()
    {
        var host = new FakeHost { Pair = new PrinterPair(new PrinterEndpoint("192.168.1.50"), "SHA256:host") { ClientKey = "SHA256:key" } };
        var shell = new Shell();
        var (controller, log) = Controller(host, () => new PrinterClient(() => shell, hostKey: "SHA256:host"));
        Assert.True(await controller.RunAsync(PrinterJob.Test(2), new SshCredentials("root", "s3cret-pass"), default));

        Assert.Equal([$"cat {PrinterClient.ScriptPath}", $"{ScriptGenerator.TestVariable}=1 {PrinterClient.ScriptPath} 2"], shell.Commands);
        Assert.Contains("Ready|Moonraker · sparkx (192.168.1.50)|Ready", host.States);
        Assert.Equal("Played mode 2 on printer.", host.Statuses[^1]);
        var saved = Assert.Single(host.Saved);
        Assert.Equal("AA-BB-CC-DD-EE-FF", saved.Printer.Mac);
        Assert.Equal("SHA256:key", saved.ClientKey);
        Assert.Equal(saved.Printer, host.Used);
        string line = LogText(log).Split('\n')[1];
        Assert.StartsWith(DateTimeOffset.Now.ToString("yyyy-MM-dd"), line);
        Assert.Contains("\tTest\tsparkx (192.168.1.50)\tok\t", line);
        Assert.DoesNotContain("s3cret", LogText(log));
        Assert.False(controller.IsBusy);
    }

    [Fact]
    public async Task Controller_RefusesDuringAPrint_AndWhenTheReviewIsDeclined()
    {
        var host = new FakeHost();
        var shell = new Shell();
        var (printing, log) = Controller(host, () => new PrinterClient(() => shell), printing: true);
        Assert.False(await printing.RunAsync(PrinterJob.Test(1), new SshCredentials("root", "pw"), default));
        Assert.Contains("Printing / paused|Moonraker · sparkx (192.168.1.50)|Printing", host.States);
        Assert.Equal("Blocked: a print is running or paused.", host.Statuses[^1]);

        host.Approve = false;
        var (idle, _) = Controller(host, () => new PrinterClient(() => shell));
        var slots = new[] { new Melody { Notes = { new Note("C", 5, 1) } }, new Melody(), new Melody() };
        Assert.False(await idle.RunAsync(PrinterJob.Install(slots), new SshCredentials("root", "pw"), default));
        Assert.StartsWith("Destination: sparkx (192.168.1.50)", Assert.Single(host.Questions));
        Assert.Equal("No changes sent to the printer.", host.Statuses[^1]);
        Assert.Empty(shell.Commands);
        Assert.Contains("\tblocked\t", LogText(log));
        Assert.Contains("\tdeclined\t", LogText(log));
    }

    [Fact]
    public async Task Controller_ExplainsARefusedSignIn_AndAProblemThatIsNotTheConnection()
    {
        var host = new FakeHost();
        var (refused, log) = Controller(host, () => new PrinterClient(() => throw new SshAuthenticationException("denied")));
        Assert.False(await refused.RunAsync(PrinterJob.Test(1), new SshCredentials("root", "pw"), default));
        Assert.Equal("Authentication|Verify SSH user and password|Warning", host.States[^1]);
        Assert.Equal("SSH login refused. No changes sent.", host.Statuses[^1]);
        Assert.False(await refused.RunAsync(PrinterJob.Test(1), new SshCredentials("root", "", "-----BEGIN RSA PRIVATE KEY-----"), default));
        Assert.Equal("Authentication|The printer refused this PC's key. Enter the SSH password.|Warning", host.States[^1]);

        var problem = new PrinterJob("Working", _ => throw new PrinterJobProblemException("Too quiet.")) { Kind = PrinterOperation.Calibrate };
        var (calm, _) = Controller(host, () => new PrinterClient(() => new Shell()));
        int states = host.States.Count;
        Assert.False(await calm.RunAsync(problem, new SshCredentials("root", "pw"), default));
        Assert.Equal("Too quiet.", host.Statuses[^1]);
        Assert.DoesNotContain(host.States.Skip(states), s => s.StartsWith("Check failed"));
        Assert.Contains("\tCalibrate\tsparkx (192.168.1.50)\tfailed\t", LogText(log));
        Assert.Contains("\trefused\t", LogText(log));
    }

    [Fact]
    public async Task Controller_ReadsWithoutAPrintCheck_AndRecordsAnAcceptedKey()
    {
        var host = new FakeHost();
        var log = new OperationLog(_folder);
        var shell = new Shell();
        var controller = new PrinterController(host, log, (_, _, _, _, _) => new PrinterClient(() => shell, connectAs: _ => new Shell(), hostKey: "SHA256:host"),
            (_, _) => throw new InvalidOperationException("The print state must not be read."));
        string? script = null;
        Assert.True(await controller.RunAsync(PrinterJob.Read(s => script = s), new SshCredentials("root", "pw"), default));
        Assert.Equal(Script, script);
        Assert.Equal("Connected|SSH · sparkx (192.168.1.50)|Ready", host.States[^1]);

        var key = SshKeys.Generate("printmelody");
        var keyed = new PrinterController(host, log, (_, _, _, _, _) => new PrinterClient(() => shell, connectAs: _ => new Shell(), hostKey: "SHA256:host"),
            (_, _) => Task.FromResult(false));
        Assert.True(await keyed.RunAsync(PrinterJob.AuthorizeKey(key), new SshCredentials("root", "pw"), default));
        Assert.Equal(key.Fingerprint, host.Pair!.ClientKey);
        Assert.True(await keyed.RunAsync(PrinterJob.RevokeKey(key), new SshCredentials("root", "pw"), default));
        Assert.Null(host.Pair!.ClientKey);

        host.FailSave = true;
        host.Pair = null;
        Assert.True(await keyed.RunAsync(PrinterJob.Test(3), new SshCredentials("root", "pw"), default));
        Assert.EndsWith(" Printer pairing could not be saved.", host.Statuses[^1]);
    }

    [Fact]
    public async Task Controller_RunsOneOperationAtATime()
    {
        var host = new FakeHost();
        using var gate = new ManualResetEventSlim();
        var shell = new Shell { Reply = _ => { gate.Wait(TimeSpan.FromSeconds(10)); return new CommandResult(0, "", ""); } };
        var (controller, _) = Controller(host, () => new PrinterClient(() => shell));
        var first = controller.RunAsync(PrinterJob.Test(1), new SshCredentials("root", "pw"), default);
        Assert.True(controller.IsBusy);
        Assert.False(await controller.RunAsync(PrinterJob.Test(2), new SshCredentials("root", "pw"), default));
        gate.Set();
        Assert.True(await first);
        Assert.Equal([$"cat {PrinterClient.ScriptPath}", $"{ScriptGenerator.TestVariable}=1 {PrinterClient.ScriptPath} 1"], shell.Commands);
    }

    [Fact]
    public async Task Controller_TellsASilentPrinter_FromAConnectionLostMidway()
    {
        // A real SSH client against a port that accepts and then never answers.
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var held = new System.Collections.Concurrent.ConcurrentBag<System.Net.Sockets.TcpClient>();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true) held.Add(await listener.AcceptTcpClientAsync());
            }
            catch (Exception) { }
        });
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var host = new FakeHost();
            var (silent, log) = Controller(host, () => new PrinterClient("127.0.0.1", new SshCredentials("root", "pw"), null, _ => true,
                default, port, () => false, connectTimeout: TimeSpan.FromSeconds(1)));
            Assert.False(await silent.RunAsync(PrinterJob.Read(_ => { }), new SshCredentials("root", "pw"), default));
            Assert.Equal("Offline|The printer's SSH did not answer|Error", host.States[^1]);
            Assert.StartsWith("The printer did not answer over SSH.", host.Statuses[^1]);
            Assert.Contains("\tRead\tsparkx (192.168.1.50)\toffline\t", LogText(log));
        }
        finally
        {
            listener.Stop();
            foreach (var client in held) client.Dispose();
        }

        // The link fails in the middle of an upload.
        var lostHost = new FakeHost();
        var shell = new Shell
        {
            Reply = command => command.StartsWith("cat >> ", StringComparison.Ordinal)
                ? throw new SshConnectionException("An established connection was aborted by the server.")
                : new CommandResult(0, command == $"cat {PrinterClient.ScriptPath}" ? Script : "", ""),
        };
        var (lost, lostLog) = Controller(lostHost, () => new PrinterClient(() => shell));
        var tune = new Melody { Bpm = 120, Notes = [new Note("C", 5, 1)] };
        Assert.False(await lost.RunAsync(PrinterJob.Install([tune]), new SshCredentials("root", "pw"), default));
        Assert.Equal("Offline|Connection lost during the operation|Error", lostHost.States[^1]);
        Assert.Contains("read the installed sounds", lostHost.Statuses[^1]);
        Assert.Contains("\tinterrupted\t", LogText(lostLog));
        Assert.DoesNotContain(shell.Commands, command => command.StartsWith("mv -f ", StringComparison.Ordinal));
    }

    [Fact]
    public void ASuccessfulReplacement_RemovesCopiesThatALostConnectionLeftBehind()
    {
        var shell = new Shell();
        new PrinterClient(() => shell).InstallPack(new Dictionary<int, Melody> { [1] = new() { Bpm = 120, Notes = [new Note("C", 5, 1)] } });
        Assert.Equal("sync", shell.Commands[^2]);
        Assert.Equal($"rm -f {PrinterClient.StaleCopies}", shell.Commands[^1]);
        string id = new('?', 32);
        Assert.Equal($"{PrinterClient.ScriptPath}.{id}.tmp {PrinterClient.BackupPath}.{id}.tmp {PrinterClient.TestScriptPrefix}{id}.sh",
            PrinterClient.StaleCopies);
    }

    // --- Transport controller ---

    private sealed class FakePlayer : IPreviewPlayer
    {
        public bool IsPlaying { get; set; }
        public bool IsPaused { get; set; }
        public double CurrentBeat { get; set; }
        public bool Fail { get; set; }
        public List<(Melody Melody, double Start, BeatRange? Range, bool Repeat, bool Click)> Plays { get; } = new();
        public List<Action?> Finished { get; } = new();

        public void PlayPhrase(Melody melody, double startBeat, BeatRange? range, bool repeat, bool click, Action? onFinished)
        {
            if (Fail) throw new InvalidOperationException("no sound device");
            Plays.Add((melody, startBeat, range, repeat, click));
            Finished.Add(onFinished);
            IsPlaying = true;
            IsPaused = false;
        }

        public void Pause() => (IsPlaying, IsPaused) = (false, true);
        public void Resume() => (IsPlaying, IsPaused) = (true, false);
        public void Stop() => (IsPlaying, IsPaused) = (false, false);
    }

    private static Melody Draft() => new() { Bpm = 120, Notes = { new Note("C", 5, 2), new Note("E", 5, 2) } };

    [Fact]
    public void Transport_LoopsTheDraft_ButNeverAnAudition()
    {
        var player = new FakePlayer();
        var transport = new TransportController(player, run => run()) { Loop = true };
        var loop = new BeatRange(1, 3);
        Assert.True(transport.Start(Draft(), audition: false, 1.5, loop, click: true));
        Assert.Equal((1.5, (BeatRange?)loop, true, true), (player.Plays[0].Start, player.Plays[0].Range, player.Plays[0].Repeat, player.Plays[0].Click));
        Assert.True(transport.DraftPlaying);

        transport.Start(Draft(), audition: true, 0, loop, click: true);
        Assert.Equal(((BeatRange?)null, false, false), (player.Plays[1].Range, player.Plays[1].Repeat, player.Plays[1].Click));
        Assert.True(transport.Audition);

        var once = new BeatRange(0, 1);
        transport.Start(Draft(), audition: false, 9, loop, click: false, once);
        Assert.Equal((0.0, (BeatRange?)once, false), (player.Plays[2].Start, player.Plays[2].Range, player.Plays[2].Repeat));
    }

    [Fact]
    public void Transport_IgnoresTheEndOfAnEarlierPlayback_AndTogglesLikeTheSpaceBar()
    {
        var player = new FakePlayer();
        int changes = 0;
        var transport = new TransportController(player, run => run());
        transport.Changed += () => changes++;
        transport.Start(Draft(), audition: true, 0, null, false);
        transport.TogglePlay(Draft, null, false);
        Assert.False(transport.Audition);
        Assert.Equal(0, player.Plays[^1].Start);
        player.Finished[0]!();
        Assert.True(player.IsPlaying);

        transport.TogglePlay(Draft, null, false);
        Assert.Equal(TransportState.Paused, transport.State);
        transport.TogglePlay(Draft, null, false);
        Assert.Equal(TransportState.Playing, transport.State);
        player.Finished[^1]!();
        Assert.Equal(TransportState.Stopped, transport.State);

        transport.SeekBeat = 2;
        transport.TogglePlay(Draft, null, false);
        Assert.Equal(2, player.Plays[^1].Start);
        player.Pause();
        transport.Seek(3, Draft, null, false);
        Assert.Equal(TransportState.Stopped, transport.State);
        Assert.Equal(3, transport.SeekBeat);
        Assert.True(changes >= 6);
    }

    [Fact]
    public void Transport_ReportsEmptyDraftsAndAudioErrors()
    {
        var player = new FakePlayer();
        var messages = new List<string>();
        var transport = new TransportController(player, run => run());
        transport.Failed += messages.Add;
        Assert.False(transport.Start(new Melody(), false, 0, null, false));
        Assert.Equal("Add notes on the piano roll first.", messages[^1]);
        player.Fail = true;
        Assert.False(transport.Start(Draft(), false, 0, null, false));
        Assert.Equal("Audio preview failed: no sound device", messages[^1]);
        Assert.Equal(TransportState.Stopped, transport.State);
        Assert.Empty(player.Plays);
    }

    // --- Sound pack document ---

    [Fact]
    public void Document_TracksUnsavedSlots_AndOnlyClearsThemAfterAWrite()
    {
        var original = new Melody { Notes = { new Note("C", 5, 1) } };
        var document = new SoundPackDocument([original, new Melody(), new Melody()]);
        original.Notes.Add(new Note("D", 5, 1));
        Assert.Single(document[0].Notes);
        Assert.False(document.AnyDirty);

        document.Update(1, new Melody { Notes = { new Note("E", 5, 1) } });
        document.Select(1);
        Assert.True(document.IsDirty(1));
        Assert.Equal(document[1], document.Current);
        document.MarkSaved(1);
        Assert.False(document.AnyDirty);

        document.Update(2, new Melody { Notes = { new Note("G", 5, 1) } });
        Assert.Throws<IOException>(() => document.SaveTo(Path.Combine(_folder, "missing", "..", "..", "no:such:file.sparkpack")));
        Assert.True(document.IsDirty(2));
        string path = Path.Combine(_folder, "pack.sparkpack");
        document.SaveTo(path);
        Assert.False(document.AnyDirty);
        Assert.Equal(1, SoundPack.Read(path).Active);
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Select(3));
    }

    [Fact]
    public void Document_OpensAndRecoversPacks()
    {
        var a = new Melody { Notes = { new Note("A", 4, 1) } };
        var b = new Melody { Notes = { new Note("B", 4, 1) } };
        var document = new SoundPackDocument([new Melody(), new Melody(), new Melody()]);
        document.Open(SoundPack.Capture(2, [a, b, a]));
        Assert.Equal(2, document.Active);
        Assert.False(document.AnyDirty);

        document.Recover(SoundPack.Capture(0, [b, b, b]), SoundPack.Capture(0, [b, a, b]));
        Assert.Equal(new[] { false, true, false }, Enumerable.Range(0, 3).Select(document.IsDirty));
        document.Recover(SoundPack.Capture(1, [a, a, a]), null);
        Assert.False(document.AnyDirty);
        Assert.Equal(1, document.Active);
        Assert.Throws<ArgumentException>(() => new SoundPackDocument([a, b]));
    }

    // --- Session ---

    [Fact]
    public void Session_ReadsTheLanguageEarly_AndUpgradesTheToneSetting()
    {
        string path = Path.Combine(_folder, "session.json");
        Assert.Null(StudioSession.ReadLanguage(path));
        File.WriteAllText(path, "{\"Language\":\"it\",\"Volume\":0.5}");
        Assert.Equal("it", StudioSession.ReadLanguage(path));
        File.WriteAllText(path, "{broken");
        Assert.Null(StudioSession.ReadLanguage(path));

        Assert.Equal(PreviewToneMode.Piezo, JsonSerializer.Deserialize<StudioSession>("{\"PiezoTone\":true}")!.PreferredTone);
        Assert.Equal(PreviewToneMode.Buzzer, JsonSerializer.Deserialize<StudioSession>("{\"ToneMode\":\"Buzzer\"}")!.PreferredTone);
        Assert.Equal(PreviewToneMode.Soft, JsonSerializer.Deserialize<StudioSession>("{\"ToneMode\":\"Loud\"}")!.PreferredTone);
        Assert.True(new StudioSession().CheckUpdates);

        var session = new StudioSession { Buzzer = new BuzzerProfile([500, 1000], [0, -3], true) };
        StudioSession.WriteAtomic(path, JsonSerializer.Serialize(session));
        Assert.Equal([0, -3], StudioSession.Read(path).Buzzer!.Db);
        File.WriteAllText(path, "{\"Buzzer\":{\"Hz\":[1000,500],\"Db\":[0,0]},\"Favorites\":[],\"Recent\":[]}");
        Assert.Null(StudioSession.Read(path).Buzzer);
    }

    // --- Studio window ---

    private static T Field<T>(MainForm form, string name) =>
        (T)typeof(MainForm).GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;

    private static void Call(MainForm form, string name, params object[] args) =>
        typeof(MainForm).GetMethod(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(form, args);

    private static string[] Captions(ContextMenuStrip menu) =>
        menu.Items.OfType<ToolStripMenuItem>().Select(i => i.Text ?? "").ToArray();

    [Fact]
    public void Studio_CyclesThreePreviewTones_AndOffersTheNewTools() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        var tone = Field<DarkButton>(form, "_btnToneMode");
        Assert.Equal("Soft", tone.Text);
        Call(form, "ToggleToneMode");
        Assert.Equal("Piezo", tone.Text);
        Call(form, "ToggleToneMode");
        Assert.Equal("Buzzer", tone.Text);
        Assert.True(tone.Toggled);
        Call(form, "ToggleToneMode");
        Assert.Equal("Soft", tone.Text);

        var device = Captions(form.BuildDeviceMenu());
        Assert.Contains("Calibrate the Buzzer preview with a microphone…", device);
        Assert.Contains("Sign in with a key instead of the password…", device);
        Assert.Contains("Open the operation log", device);

        var help = Captions(form.BuildHelpMenu());
        Assert.Contains("Check for updates", help);
        Assert.Contains("✓  Language · Windows language", help);
        Assert.Contains("Language · Italiano", help);
        Assert.DoesNotContain(help, c => c.StartsWith("Download"));
        form.ShowUpdate(new ReleaseInfo(new Version(1, 8, 0), "v1.8.0", "1.8", UpdateChecker.ReleasesPage, null));
        Assert.Equal("Download PrintMelody 1.8.0…", Captions(form.BuildHelpMenu())[0]);
    });

    [Fact]
    public void Studio_ShowsACalibrationChart_ForGoodAndFailedMeasurements() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        var plan = CalibrationPlan.Default;
        var good = BuzzerCalibration.Analyze(Recording(plan, Resonance, 0.5, 0.005, 0.003), 44100, plan);
        var bad = BuzzerCalibration.Analyze(Recording(plan, _ => 0, 0.5, 0, 0.01, level: 0), 44100, plan);
        foreach (var result in new[] { good, bad })
        {
            using var dialog = form.BuildCalibrationDialog(result);
            using var bitmap = new Bitmap(dialog.Width, dialog.Height);
            dialog.CreateControl();
            dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dialog.Size));
            string note = dialog.Controls.OfType<Label>().Single().Text;
            Assert.Contains(result.Profile != null ? "Loudest near" : "too quiet", note);
        }
    });

    // --- Presets ---

    [Theory]
    [InlineData("✓ We Wish You a Merry Christmas", 168, 24.0)]
    [InlineData("✓ Silent Night", 84, 12.0)]
    public void Carols_EndOnTheBar_AndStayInTheSweetSpot(string name, int bpm, double beats)
    {
        var preset = MelodyPresets.All.Single(p => p.Name == name);
        Assert.Equal(bpm, preset.Bpm);
        Assert.Equal(beats, preset.Notes.Sum(n => n.Beats), 6);
        MelodyPresets.ToMelody(preset).Validate(allowEmpty: false);
        double lowest = Melody.Frequency("C", 5);
        double highest = Melody.Frequency("C", 6);
        Assert.All(preset.Notes, note => Assert.InRange(Melody.Frequency(note.Name, note.Octave), lowest, highest));
    }

    [Fact]
    public void PresetNames_AreUnique_SoTheirLibraryKeysAre() =>
        Assert.Equal(MelodyPresets.All.Length, MelodyPresets.All.Select(p => p.Key).Distinct().Count());
}
