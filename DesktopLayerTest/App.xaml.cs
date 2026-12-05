using System.IO;
using System.Text;
using System.Windows;

namespace DesktopLayerTest;

public partial class App : Application
{
    private static readonly string DiagnosticPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DesktopLayerTest", "startup-errors.log");

    public App()
    {
        StartDiagnosticSession();
        DispatcherUnhandledException += (_, e) =>
        {
            WriteDiagnostic("DispatcherUnhandledException", e.Exception);
            MessageBox.Show(
                $"DesktopLayerTest encountered an error during startup or UI handling.\n\n{e.Exception.Message}\n\nDetails: {DiagnosticPath}",
                "DesktopLayerTest error", MessageBoxButton.OK, MessageBoxImage.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            WriteDiagnostic("UnhandledException", e.ExceptionObject);
        Startup += (_, _) => WriteDiagnostic("Startup", "Application startup completed.");
        Exit += (_, _) => WriteDiagnostic("Exit", "Application exited.");
    }

    private static void StartDiagnosticSession()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DiagnosticPath)!);
            File.WriteAllText(DiagnosticPath, $"[{DateTimeOffset.Now:O}] New application session{Environment.NewLine}", Encoding.UTF8);
        }
        catch { /* Diagnostics must never prevent application startup. */ }
    }

    private static void WriteDiagnostic(string eventName, object? value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DiagnosticPath)!);
            File.AppendAllText(DiagnosticPath,
                $"[{DateTimeOffset.Now:O}] {eventName}{Environment.NewLine}{value}{Environment.NewLine}{Environment.NewLine}",
                Encoding.UTF8);
        }
        catch { /* Diagnostics must never prevent application shutdown. */ }
    }
}
