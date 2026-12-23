using PrinterMelody.Core;

namespace PrinterMelody.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        // Every control takes its text when it is built, so the language comes first.
        Localizer.Use(StudioSession.ReadLanguage(StudioSession.Storage));
        Application.Run(new MainForm());
    }
}
