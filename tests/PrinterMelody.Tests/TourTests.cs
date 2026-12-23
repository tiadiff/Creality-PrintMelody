using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using PrinterMelody.App;
using PrinterMelody.Core;

namespace PrinterMelody.Tests;

public class TourTests
{
    private static MainForm ShownStudio()
    {
        var form = new MainForm(offline: true)
        {
            ShowQuietly = true, ShowInTaskbar = false, Opacity = 0,
            StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), Size = new Size(1360, 790),
        };
        form.Show();
        Application.DoEvents();
        return form;
    }

    [Fact]
    public void Tour_IsExpandedIntoChapters_WithConciseCardsAndPracticalSteps()
    {
        using var form = new MainForm(offline: true);
        var steps = form.BuildTour();
        Assert.InRange(steps.Count, 18, 24);
        Assert.Equal(new[] { "Start", "Listen", "Write", "Create", "Printer", "Done" }, steps.Select(s => s.Chapter).Distinct());
        Assert.All(steps, s =>
        {
            Assert.InRange(s.Body.Length, 60, 280);
            Assert.InRange(s.Tips.Length, 1, 3);
        });
        Assert.True(steps.Count(s => s.Task != null && s.Done != null) >= 6);
        Assert.Null(steps[0].Spot);
        Assert.All(steps.Skip(1), s => Assert.NotNull(s.Spot));
    }

    [Theory]
    [InlineData(true, 0, true)]
    [InlineData(true, 1, true)]
    [InlineData(true, MainForm.TourVersion, false)]
    [InlineData(false, 0, false)]
    public void Tour_StartsAutomaticallyUntilFinishedOrOptedOut(bool atStartup, int done, bool expected) =>
        Assert.Equal(expected, MainForm.ShouldStartTour(new StudioSession { TourAtStartup = atStartup, TourDone = done }));

    [Fact]
    public void Callout_SitsBesideTheSpot_OrInAFreeCorner()
    {
        var client = new Rectangle(100, 100, 1300, 760);
        var size = new Size(430, 300);
        var small = new Rectangle(300, 300, 120, 40);
        var beside = new Rectangle(StudioTour.Position(size, client, small), size);
        Assert.False(beside.IntersectsWith(small));
        var centred = new Rectangle(StudioTour.Position(size, client, null), size);
        Assert.InRange(centred.Left + centred.Width / 2 - (client.Left + client.Width / 2), -2, 2);
        var huge = Rectangle.Inflate(client, -20, -20);
        var corner = StudioTour.Position(size, client, huge);
        Assert.True(client.Contains(new Rectangle(corner, size)));
    }

    [Fact]
    public void Tour_WalksEveryStep_WithAHighlightInsideTheStudio_AndRestoresThePrinterPanel() => Sta.Run(() =>
    {
        using var form = ShownStudio();
        bool? finished = null;
        form.StartTour();
        var tour = form.Tour!;
        tour.Ended += completed => finished = completed;
        var client = form.RectangleToScreen(form.ClientRectangle);
        for (int i = 0; i < tour.Steps.Count; i++)
        {
            Application.DoEvents();
            Assert.Equal(i, tour.Index);
            Assert.True(tour.Callout!.Visible);
            Assert.True(tour.Overlay!.Visible);
            Assert.Equal(client, tour.Overlay.Bounds);
            if (tour.Steps[i].Spot != null)
            {
                var spot = Assert.NotNull(tour.CurrentSpot);
                Assert.True(spot.Width > 8 && spot.Height > 8, $"{tour.Steps[i].Title}: {spot}");
                Assert.True(client.Contains(spot), $"{tour.Steps[i].Title}: {spot} outside {client}");
            }
            tour.Next();
        }
        Assert.True(finished);
        Assert.False(tour.IsActive);
        Assert.False(form.PrinterPanelOpen);
    });

    [Fact]
    public void Exercises_AreConfirmedOnlyAfterTheUserActs() => Sta.Run(() =>
    {
        using var form = ShownStudio();
        form.StartTour();
        var tour = form.Tour!;
        var roll = (PianoRollControl)typeof(MainForm).GetField("_pianoRoll", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
        void Expect(string title, Action act)
        {
            tour.GoTo(tour.Steps.ToList().FindIndex(s => s.Title == title));
            tour.Poll();
            Assert.False(tour.CurrentDone, title);
            act();
            tour.Poll();
            Assert.True(tour.CurrentDone, title);
        }
        Expect("Three slots, three printer sounds", () =>
            typeof(MainForm).GetMethod("SwitchSlot", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, [1, true]));
        Expect("Loop a phrase", () => roll.SetLoop(new BeatRange(0, 1)));
        Expect("Draw notes", () =>
        {
            roll.StepRecordEnabled = true;
            roll.InsertStepNote(72);
            roll.StepRecordEnabled = false;
        });
        Expect("Select and transform", roll.SelectAll);
        tour.Stop(completed: false);
        Assert.False(tour.IsActive);
    });
}
