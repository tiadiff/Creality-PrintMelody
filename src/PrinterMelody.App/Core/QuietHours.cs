using System.Globalization;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Core;

/// <summary>
/// Hours of the day when the sounds PrintMelody installs stay silent, from <see cref="Start"/> up to
/// <see cref="End"/>; a start after the end spans midnight, as 22 to 7 does.
/// </summary>
public sealed record QuietHours(int Start, int End)
{
    public bool Contains(int hour) => Start <= End ? hour >= Start && hour < End : hour >= Start || hour < End;

    public bool IsValid => Start is >= 0 and <= 23 && End is >= 0 and <= 23 && Start != End;

    public void Validate()
    {
        if (!IsValid) throw new InvalidDataException(T("Quiet hours need a start and an end between 0 and 23 that differ."));
    }

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Start:00}:00–{End:00}:00");

    /// <summary>
    /// Whole hours to add to the printer's clock to reach the PC's local time: a printer often runs on UTC.
    /// <paramref name="printerClock"/> is what <c>date +%H:%M</c> printed on the printer.
    /// </summary>
    public static int ClockOffset(string printerClock, DateTime local)
    {
        string[] parts = printerClock.Trim().Split(':');
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int hour) || hour > 23
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minute) || minute > 59)
            throw new InvalidDataException(T("The printer's clock could not be read, so the quiet hours were not installed."));
        int difference = local.Hour * 60 + local.Minute - (hour * 60 + minute);
        if (difference > 720) difference -= 1440;
        if (difference <= -720) difference += 1440;
        int offset = (int)Math.Round(difference / 60.0, MidpointRounding.AwayFromZero);
        return offset == -12 ? 12 : offset;
    }
}
