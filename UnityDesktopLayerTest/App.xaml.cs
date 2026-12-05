using System.Windows;

namespace UnityDesktopLayerTest;

public partial class App : Application
{
    public App()
    {
        UnityRunLog.Write("Application constructor", new { time = DateTimeOffset.Now });
        DispatcherUnhandledException += (_, e) =>
        {
            UnityRunLog.Write("Unhandled UI exception", new { error = e.Exception.ToString() });
            MessageBox.Show($"UnityDesktopLayerTest failed during UI startup or handling.\n\n{e.Exception.Message}\n\nLog: {UnityRunLog.PathName}", "Unity Desktop Layer Test", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => UnityRunLog.Write("Unhandled process exception", new { error = e.ExceptionObject?.ToString(), terminating = e.IsTerminating });
        Startup += (_, _) => UnityRunLog.Write("WPF Startup event", new { time = DateTimeOffset.Now });
        Exit += (_, _) => UnityRunLog.Write("Application exit event", new { time = DateTimeOffset.Now });
    }
}
