using System.Windows;

namespace GClient;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Keep the clicker/typer hotkeys alive while the window is hidden in the tray.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }
}
