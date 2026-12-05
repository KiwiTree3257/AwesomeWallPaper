using System.Windows;
using DesktopShell;

namespace IconGroupingTest;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (DesktopIconRecoveryWatchdog.TryRunWorker(e.Args, out var recoveryExitCode))
            Shutdown(recoveryExitCode);
    }
}
