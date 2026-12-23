using System.Text.Json;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Core;

/// <summary>What Moonraker reports about the print: Klipper's print_stats and virtual_sdcard.</summary>
/// <param name="State">standby, printing, paused, complete, cancelled or error.</param>
/// <param name="Progress">Share of the file read, 0 to 1.</param>
/// <param name="PrintSeconds">Time spent printing, without pauses.</param>
internal sealed record PrintStatus(string State, string? File = null, double Progress = 0, double PrintSeconds = 0, string? Message = null)
{
    public bool Active => State is "printing" or "paused";

    /// <summary>Reads a reply of /printer/objects/query?print_stats&amp;virtual_sdcard; missing fields count as empty.</summary>
    public static PrintStatus Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var status = document.RootElement.GetProperty("result").GetProperty("status");
        string state = "standby";
        string? file = null, message = null;
        double seconds = 0, progress = 0;
        bool reading = false;
        if (status.TryGetProperty("print_stats", out var stats) && stats.ValueKind == JsonValueKind.Object)
        {
            state = Text(stats, "state") ?? state;
            file = Text(stats, "filename");
            message = Text(stats, "message");
            seconds = Number(stats, "print_duration");
        }
        if (status.TryGetProperty("virtual_sdcard", out var card) && card.ValueKind == JsonValueKind.Object)
        {
            progress = Math.Clamp(Number(card, "progress"), 0, 1);
            reading = card.TryGetProperty("is_active", out var active) && active.ValueKind == JsonValueKind.True;
        }
        // A file that is still being read is a print, as the install guard counts it.
        if (reading && state is not ("printing" or "paused")) state = "printing";
        return new PrintStatus(state, file, progress, Math.Max(0, seconds), message);
    }

    private static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text : null;

    private static double Number(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number)
            && double.IsFinite(number) ? number : 0;
}

internal enum PrintEventKind { Paused, Finished, Cancelled, Failed, Ended }

/// <param name="Print">The print the event is about, with the file and time it had before it ended.</param>
internal sealed record PrintEvent(PrintEventKind Kind, PrintStatus Print);

/// <summary>Turns successive statuses into events: every pause and the end of every print, each once.</summary>
internal sealed class PrintWatch
{
    public PrintStatus? Last { get; private set; }

    /// <summary>The event that <paramref name="status"/> brings after the previous status, if any.</summary>
    public PrintEvent? Observe(PrintStatus status)
    {
        var previous = Last;
        Last = status;
        // Only a print seen running can pause or end: an app opened after the end has nothing to report.
        if (previous is not { Active: true }) return null;
        if (status.State == "paused")
            return previous.State == "paused" ? null : new PrintEvent(PrintEventKind.Paused, status);
        if (status.Active) return null;

        // Moonraker may already have cleared the file name and the time when the end is seen.
        var print = status with
        {
            File = status.File ?? previous.File,
            PrintSeconds = Math.Max(status.PrintSeconds, previous.PrintSeconds),
            Progress = status.State == "complete" ? 1 : Math.Max(status.Progress, previous.Progress),
        };
        var kind = status.State switch
        {
            "complete" => PrintEventKind.Finished,
            "cancelled" => PrintEventKind.Cancelled,
            "error" => PrintEventKind.Failed,
            // standby: the firmware reset the file at the end, so the outcome is unknown.
            _ => PrintEventKind.Ended,
        };
        return new PrintEvent(kind, print);
    }
}

/// <summary>What this PC shows and plays for a print event: the END slot for an end, the ALERT slot otherwise.</summary>
/// <param name="Slot">The slot to play (1 END, 2 ALERT), or null for no sound.</param>
internal sealed record PrintAlert(PrintEventKind Kind, string Title, string Text, int? Slot)
{
    public const int EndSlot = 1;
    public const int AlertSlot = 2;

    public bool Warning => Kind is not (PrintEventKind.Finished or PrintEventKind.Ended);

    /// <summary>During the quiet hours (by this PC's clock) the alert is shown without a sound.</summary>
    public static PrintAlert For(PrintEvent printEvent, IReadOnlyList<Melody> slots, QuietHours? quiet, DateTime now)
    {
        var print = printEvent.Print;
        string title = printEvent.Kind switch
        {
            PrintEventKind.Paused => T("Print paused"),
            PrintEventKind.Finished => T("Print finished"),
            PrintEventKind.Cancelled => T("Print cancelled"),
            PrintEventKind.Failed => T("Print stopped by an error"),
            _ => T("Print ended"),
        };
        var parts = new List<string>();
        if (print.File != null) parts.Add(Path.GetFileName(print.File));
        if (printEvent.Kind == PrintEventKind.Paused) parts.Add(F("{0:0} %", print.Progress * 100));
        if (print.PrintSeconds >= 1) parts.Add(Duration(print.PrintSeconds));
        if (printEvent.Kind == PrintEventKind.Failed && print.Message != null) parts.Add(print.Message);

        int slot = printEvent.Kind is PrintEventKind.Finished or PrintEventKind.Ended ? EndSlot : AlertSlot;
        bool silent = quiet?.Contains(now.Hour) == true;
        if (silent) parts.Add(T("quiet hours: no sound"));
        bool playable = slot < slots.Count && slots[slot].Notes.Any(n => !n.IsRest);
        return new PrintAlert(printEvent.Kind, title, string.Join(" · ", parts), !silent && playable ? slot : null);
    }

    /// <summary>"45 s", "12 min" or "1 h 05 min".</summary>
    internal static string Duration(double seconds)
    {
        if (seconds < 60) return F("{0:0} s", Math.Floor(seconds));
        int minutes = (int)(seconds / 60);
        return minutes < 60 ? F("{0} min", minutes) : F("{0} h {1:00} min", minutes / 60, minutes % 60);
    }
}
