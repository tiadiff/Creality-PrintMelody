using System.Text.Json;
using System.Windows.Forms;
using PrinterMelody.App;
using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.Tests;

/// <summary>After an update, the news of the version are shown once; someone new gets the tour instead.</summary>
public class WhatsNewTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.FromHours(1));

    [Fact]
    public void Startup_ShowsTheTourToSomeoneNew_AndTheNewsOnceAfterAnUpdate()
    {
        // First start: the tour, never the news.
        Assert.Equal(MainForm.StartupAction.Tour, MainForm.ChooseStartup(new StudioSession(), returning: false, "1.7.0", Now));

        // Someone who finished the tour of an earlier version and has not seen these news.
        var updated = new StudioSession { TourDone = MainForm.TourVersion, LastUpdateCheck = Now };
        Assert.Equal(MainForm.StartupAction.WhatsNew, MainForm.ChooseStartup(updated, returning: true, "1.7.0", Now));

        // Once seen, the next starts only check for updates when one is due.
        updated.SeenVersion = "1.7.0";
        Assert.Equal(MainForm.StartupAction.Nothing, MainForm.ChooseStartup(updated, returning: true, "1.7.0", Now));
        updated.LastUpdateCheck = Now.AddDays(-2);
        Assert.Equal(MainForm.StartupAction.CheckUpdates, MainForm.ChooseStartup(updated, returning: true, "1.7.0", Now));

        // A tour still to do comes first, and the news are not stacked on top of it.
        var touring = new StudioSession { TourDone = MainForm.TourVersion - 1, SeenVersion = "1.6.0" };
        Assert.Equal(MainForm.StartupAction.Tour, MainForm.ChooseStartup(touring, returning: true, "1.7.0", Now));

        // A new version brings its news back.
        updated.SeenVersion = "1.7.0";
        Assert.Equal(MainForm.StartupAction.WhatsNew, MainForm.ChooseStartup(updated, returning: true, "1.8.0", Now));
    }

    [Fact]
    public void SeenVersion_IsKeptInTheSession()
    {
        string json = JsonSerializer.Serialize(new StudioSession { SeenVersion = "1.7.0" });
        Assert.Equal("1.7.0", JsonSerializer.Deserialize<StudioSession>(json)!.SeenVersion);
        Assert.Null(JsonSerializer.Deserialize<StudioSession>("{}")!.SeenVersion);
    }

    [Fact]
    public void News_ListEveryHighlight_AndOfferTheTour() => Sta.Run(() =>
    {
        using var form = new MainForm(offline: true);
        using var dialog = form.BuildWhatsNewDialog();
        Assert.Equal(F("What's new in PrintMelody {0}", UpdateChecker.Format(UpdateChecker.CurrentVersion)), dialog.Text);
        var texts = dialog.Controls.OfType<Label>().Select(label => label.Text).ToList();
        Assert.All(MainForm.WhatsNew, item =>
        {
            Assert.Contains(item.Title, texts);
            Assert.Contains(item.Text, texts);
        });
        Assert.Equal(["Take the tour", "Close"], dialog.Controls.OfType<DarkButton>().Select(button => button.Text));
        // Every line is visible: the window grows with its text and stays on a small screen.
        var lowest = dialog.Controls.OfType<Control>().Max(control => control.Bottom);
        Assert.True(lowest <= dialog.ClientSize.Height, $"{lowest} > {dialog.ClientSize.Height}");
        Assert.InRange(dialog.ClientSize.Height, 300, 700);
    });
}
