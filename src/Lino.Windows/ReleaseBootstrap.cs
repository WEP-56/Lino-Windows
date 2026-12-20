using Velopack;

namespace Lino.Windows;

internal static class ReleaseBootstrap
{
    [STAThread]
    public static void Main()
    {
        // Handle installer fast-exit hooks before opening the browser or profile.
        // No release feed is configured, and a staged file must never auto-apply.
        VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
