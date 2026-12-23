using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using PrinterMelody.App;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Tests;

/// <summary>Print alerts on this PC: Moonraker's print state becomes one alert per pause or end, with the END or ALERT slot.</summary>
public class PrintWatchTests
{
    private static string Reply(string state, string file = "cube.gcode", double progress = 0.42, double seconds = 1530,
        bool reading = true, string message = "") => JsonSerializer.Serialize(new
        {
            result = new
            {
                eventtime = 578243.5,
                status = new
                {
                    print_stats = new { filename = file, total_duration = seconds + 60, print_duration = seconds, state, message },
                    virtual_sdcard = new { file_path = "/usr/data/printer_data/gcodes/" + file, progress, is_active = reading, file_position = 1234 },
                },
            },
        });

    [Fact]
    public void Parse_ReadsStateFileProgressAndTime()
    {
        var printing = PrintStatus.Parse(Reply("printing"));
        Assert.Equal(new PrintStatus("printing", "cube.gcode", 0.42, 1530, null), printing);
        Assert.True(printing.Active);

        Assert.True(PrintStatus.Parse(Reply("paused", reading: false)).Active);
        Assert.False(PrintStatus.Parse(Reply("complete", progress: 1, reading: false)).Active);
        Assert.Equal("Thermal runaway", PrintStatus.Parse(Reply("error", reading: false, message: "Thermal runaway")).Message);

        // A file still being read is a print, as the install guard counts it.
        Assert.Equal("printing", PrintStatus.Parse(Reply("standby", reading: true)).State);

        // Missing objects and fields count as empty; an impossible progress is clamped.
        Assert.Equal(new PrintStatus("standby"), PrintStatus.Parse("""{"result":{"status":{}}}"""));
        Assert.Equal(1, PrintStatus.Parse("""{"result":{"status":{"virtual_sdcard":{"progress":7}}}}""").Progress);
        Assert.Null(PrintStatus.Parse("""{"result":{"status":{"print_stats":{"state":"standby","filename":""}}}}""").File);
        Assert.Throws<KeyNotFoundException>(() => PrintStatus.Parse("""{"error":{"code":401}}"""));
        Assert.ThrowsAny<JsonException>(() => PrintStatus.Parse("<html>"));
    }

    [Fact]
    public void Watch_ReportsEveryPauseAndEachEnd_Once()
    {
        var watch = new PrintWatch();
        Assert.Null(watch.Observe(new PrintStatus("standby")));
        Assert.Null(watch.Observe(new PrintStatus("printing", "cube.gcode", 0.1, 300)));
        Assert.Null(watch.Observe(new PrintStatus("printing", "cube.gcode", 0.2, 600)));

        var paused = watch.Observe(new PrintStatus("paused", "cube.gcode", 0.25, 700));
        Assert.Equal(PrintEventKind.Paused, paused!.Kind);
        Assert.Null(watch.Observe(new PrintStatus("paused", "cube.gcode", 0.25, 700)));
        Assert.Null(watch.Observe(new PrintStatus("printing", "cube.gcode", 0.3, 800)));
        Assert.Equal(PrintEventKind.Paused, watch.Observe(new PrintStatus("paused", "cube.gcode", 0.5, 900))!.Kind);

        // The end keeps the file and time of the print even if Moonraker cleared them.
        var finished = watch.Observe(new PrintStatus("complete", null, 0, 0));
        Assert.Equal(new PrintEvent(PrintEventKind.Finished, new PrintStatus("complete", "cube.gcode", 1, 900)), finished);
        Assert.Null(watch.Observe(new PrintStatus("complete", "cube.gcode", 1, 900)));
        Assert.Null(watch.Observe(new PrintStatus("standby")));
    }

    [Theory]
    [InlineData("cancelled", "Cancelled")]
    [InlineData("error", "Failed")]
    [InlineData("standby", "Ended")]
    public void Watch_TellsHowAPrintEnded(string state, string expected)
    {
        var watch = new PrintWatch();
        watch.Observe(new PrintStatus("printing", "vase.gcode", 0.6, 4000));
        var ended = watch.Observe(new PrintStatus(state));
        Assert.Equal(Enum.Parse<PrintEventKind>(expected), ended!.Kind);
        Assert.Equal("vase.gcode", ended.Print.File);
        Assert.Equal(0.6, ended.Print.Progress);
    }

    [Fact]
    public void Watch_SaysNothingAboutAPrintItDidNotSeeRunning()
    {
        // Opened after the end, or the first answer after a long silence: no stale alert.
        var watch = new PrintWatch();
        Assert.Null(watch.Observe(new PrintStatus("complete", "old.gcode", 1, 100)));
        Assert.Null(watch.Observe(new PrintStatus("cancelled", "old.gcode", 0.5, 50)));
        Assert.Null(new PrintWatch().Observe(new PrintStatus("paused", "cube.gcode", 0.3, 10)));
    }

    private static readonly Melody[] Slots =
    [
        new() { Bpm = 120, Notes = [new Note("C", 5, 1)] },
        new() { Bpm = 120, Notes = [new Note("E", 5, 1), new Note("G", 5, 1)] },
        new() { Bpm = 120, Notes = [new Note("A", 5, 1)] },
    ];

    private static PrintEvent Event(PrintEventKind kind, string? message = null) =>
        new(kind, new PrintStatus("x", "parts/cube.gcode", 0.42, 3900, message));

    [Fact]
    public void Alert_PlaysEndForAnEnd_AndAlertForEverythingElse()
    {
        var noon = new DateTime(2026, 12, 22, 12, 0, 0);
        var finished = PrintAlert.For(Event(PrintEventKind.Finished), Slots, null, noon);
        Assert.Equal(new PrintAlert(PrintEventKind.Finished, "Print finished", "cube.gcode · 1 h 05 min", PrintAlert.EndSlot), finished);
        Assert.False(finished.Warning);
        Assert.Equal(PrintAlert.EndSlot, PrintAlert.For(Event(PrintEventKind.Ended), Slots, null, noon).Slot);

        var paused = PrintAlert.For(Event(PrintEventKind.Paused), Slots, null, noon);
        Assert.Equal(("Print paused", "cube.gcode · 42 % · 1 h 05 min", PrintAlert.AlertSlot), (paused.Title, paused.Text, paused.Slot));
        Assert.True(paused.Warning);
        Assert.Equal("Print cancelled", PrintAlert.For(Event(PrintEventKind.Cancelled), Slots, null, noon).Title);

        var failed = PrintAlert.For(Event(PrintEventKind.Failed, "Heater extruder not heating at expected rate"), Slots, null, noon);
        Assert.Equal(("Print stopped by an error", PrintAlert.AlertSlot), (failed.Title, failed.Slot));
        Assert.EndsWith(" · Heater extruder not heating at expected rate", failed.Text);
    }

    [Fact]
    public void Alert_StaysSilent_DuringQuietHours_OrWithAnEmptySlot()
    {
        var night = new QuietHours(22, 7);
        var late = PrintAlert.For(Event(PrintEventKind.Finished), Slots, night, new DateTime(2026, 12, 22, 23, 30, 0));
        Assert.Null(late.Slot);
        Assert.EndsWith(" · quiet hours: no sound", late.Text);
        Assert.Equal(PrintAlert.EndSlot, PrintAlert.For(Event(PrintEventKind.Finished), Slots, night, new DateTime(2026, 12, 22, 7, 0, 0)).Slot);

        Melody[] restOnly = [Slots[0], new() { Bpm = 120, Notes = [new Note("R", 0, 1)] }, new()];
        Assert.Null(PrintAlert.For(Event(PrintEventKind.Finished), restOnly, null, DateTime.Now).Slot);
        Assert.Null(PrintAlert.For(Event(PrintEventKind.Failed), restOnly, null, DateTime.Now).Slot);
        Assert.Equal("", PrintAlert.For(new PrintEvent(PrintEventKind.Ended, new PrintStatus("standby")), Slots, null, DateTime.Now).Text);
    }

    [Theory]
    [InlineData(45.9, "45 s")]
    [InlineData(60, "1 min")]
    [InlineData(725, "12 min")]
    [InlineData(3900, "1 h 05 min")]
    [InlineData(36000, "10 h 00 min")]
    public void Duration_IsShort(double seconds, string expected) => Assert.Equal(expected, PrintAlert.Duration(seconds));

    [Fact]
    public async Task ReadStatus_AsksMoonrakerOverHttp_ForTheStateFileAndProgress()
    {
        // A one-request stand-in for Moonraker on a free local port.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string? requestLine = null;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            var reader = new StreamReader(stream, Encoding.ASCII);
            requestLine = await reader.ReadLineAsync();
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync())) { }
            byte[] body = Encoding.UTF8.GetBytes(Reply("printing", file: "benchy.gcode", progress: 0.5));
            byte[] head = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(head);
            await stream.WriteAsync(body);
        });
        try
        {
            var status = await PrinterClient.ReadStatusAsync("127.0.0.1", CancellationToken.None, port);
            await server;
            Assert.Equal("GET /printer/objects/query?print_stats&virtual_sdcard HTTP/1.1", requestLine);
            Assert.Equal(new PrintStatus("printing", "benchy.gcode", 0.5, 1530, null), status);
        }
        finally
        {
            listener.Stop();
        }
    }

    private static T Field<T>(MainForm form, string name) =>
        (T)typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;

    [Fact]
    public void Studio_FollowsThePrint_AndRaisesOneAlertWhenItEnds() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        typeof(MainForm).GetField("_selectedPrinter", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(form, new PrinterEndpoint("192.168.1.50", "sparkx-i7"));
        var alerts = new List<PrintAlert>();
        form.PrintAlertShown = alerts.Add;

        form.ObservePrint(new PrintStatus("printing", "gcodes/cube.gcode", 0.42, 600));
        var strip = Field<Label>(form, "_printerStatus");
        Assert.Contains(T("Printing").ToUpperInvariant(), strip.Text);
        Assert.Contains("42 %", strip.Text);
        Assert.Contains("cube.gcode", strip.Text);
        Assert.Empty(alerts);

        form.ObservePrint(new PrintStatus("complete", "gcodes/cube.gcode", 1, 1800));
        var alert = Assert.Single(alerts);
        Assert.Equal(PrintEventKind.Finished, alert.Kind);
        Assert.Equal("Print finished · cube.gcode · 30 min", Field<Label>(form, "_statusLeft").Text);
        Assert.Contains(T("Ready").ToUpperInvariant(), strip.Text);

        form.ObservePrint(new PrintStatus("complete", "gcodes/cube.gcode", 1, 1800));
        Assert.Single(alerts);
    });

    [Fact]
    public void Studio_TurnsTheAlertsOnAndOff_FromThePrinterMenu() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        ToolStripMenuItem Item() => form.BuildDeviceMenu().Items.OfType<ToolStripMenuItem>()
            .Single(item => item.Text == "Alert me on this PC when a print ends");
        Assert.False(form.Watching);
        Assert.False(Item().Checked);

        Item().PerformClick();
        Assert.True(form.Watching);
        Assert.True(Item().Checked);
        Assert.StartsWith("Print alerts on:", Field<Label>(form, "_statusLeft").Text);

        Item().PerformClick();
        Assert.False(form.Watching);
        Assert.Equal("Print alerts off.", Field<Label>(form, "_statusLeft").Text);
    });
}
