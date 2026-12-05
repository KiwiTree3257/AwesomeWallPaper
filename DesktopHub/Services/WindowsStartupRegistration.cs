using Microsoft.Win32;
using System.IO;
using System.Reflection;

namespace DesktopHub.Services;

public static class WindowsStartupRegistration
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "AwesomeWallpaperDesktopHub";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(ValueName) is string command && !string.IsNullOrWhiteSpace(command);
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
            ?? throw new InvalidOperationException("Could not open the current-user startup registry key.");
        if (!enabled)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        var command = BuildStartupCommand();
        key.SetValue(ValueName, command, RegistryValueKind.String);
    }

    private static string BuildStartupCommand()
    {
        var processPath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Could not determine the Hub executable path.");
        processPath = Path.GetFullPath(processPath);

        // Prefer the generated WinExe apphost. This avoids a console window and
        // does not depend on the working directory used by `dotnet run` or a shell.
        var assemblyPath = Assembly.GetEntryAssembly()?.Location;
        if (!string.IsNullOrWhiteSpace(assemblyPath))
        {
            assemblyPath = Path.GetFullPath(assemblyPath);
            var appHostPath = Path.ChangeExtension(assemblyPath, ".exe");
            if (File.Exists(appHostPath))
                return $"\"{appHostPath}\" --background";

            // Framework-dependent fallback for deployments without an apphost.
            if (Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                return $"\"{processPath}\" \"{assemblyPath}\" --background";
        }

        return $"\"{processPath}\" --background";
    }
}
