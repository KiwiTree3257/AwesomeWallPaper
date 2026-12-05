using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace DesktopShell;

public sealed class DesktopIconRecoveryWatchdog
{
    private static readonly string RecoveryDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AwesomeWallPaper",
        "HostRecovery");
    private readonly string _markerPath;
    private bool _restored;

    private DesktopIconRecoveryWatchdog(string markerPath) => _markerPath = markerPath;

    public static DesktopIconRecoveryWatchdog Start(bool restoreVisible = true)
    {
        var executable = Environment.ProcessPath
            ?? throw new InvalidOperationException("The current executable path could not be determined.");
        Directory.CreateDirectory(RecoveryDirectory);
        var markerPath = Path.Combine(RecoveryDirectory, $"{Guid.NewGuid():N}.json");
        File.WriteAllText(markerPath, JsonSerializer.Serialize(new RecoveryMarker(Environment.ProcessId, DateTimeOffset.UtcNow, restoreVisible)));

        try
        {
            var startInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            {
                var entryAssembly = System.Reflection.Assembly.GetEntryAssembly()?.Location;
                if (string.IsNullOrWhiteSpace(entryAssembly))
                    throw new InvalidOperationException("The DesktopHub assembly path could not be determined for recovery startup.");
                startInfo.ArgumentList.Add(entryAssembly);
            }
            startInfo.ArgumentList.Add("--recover-desktop-icons-after");
            startInfo.ArgumentList.Add(Environment.ProcessId.ToString());
            startInfo.ArgumentList.Add(markerPath);
            using var worker = Process.Start(startInfo)
                ?? throw new InvalidOperationException("The desktop icon recovery process could not be started.");
            return new DesktopIconRecoveryWatchdog(markerPath);
        }
        catch
        {
            File.Delete(markerPath);
            throw;
        }
    }

    public void MarkRestored()
    {
        if (_restored) return;
        if (File.Exists(_markerPath)) File.Delete(_markerPath);
        _restored = true;
    }

    public static bool TryRunWorker(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length == 0 || !string.Equals(args[0], "--recover-desktop-icons-after", StringComparison.Ordinal))
            return false;

        exitCode = RunWorker(args);
        return true;
    }

    public static void RecoverAbandonedSessions()
    {
        if (!Directory.Exists(RecoveryDirectory)) return;
        foreach (var markerPath in Directory.EnumerateFiles(RecoveryDirectory, "*.json"))
        {
            try
            {
                var marker = JsonSerializer.Deserialize<RecoveryMarker>(File.ReadAllText(markerPath));
                if (marker is null || marker.ProcessId <= 0) continue;
                if (IsMarkerOwnerAlive(marker)) continue;
                var restoreVisible = marker.RestoreVisible ?? true;
                DesktopIconVisibilityProbe.SetVisible(restoreVisible);
                File.Delete(markerPath);
                WriteRecoveryLog($"Recovered abandoned desktop icon session for process {marker.ProcessId} (visible={restoreVisible}).");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException)
            {
                WriteRecoveryLog($"Could not recover abandoned session from {Path.GetFileName(markerPath)}: {ex}");
            }
        }
    }

    private static bool IsMarkerOwnerAlive(RecoveryMarker marker)
    {
        try
        {
            using var owner = Process.GetProcessById(marker.ProcessId);
            if (owner.HasExited) return false;
            return marker.CreatedAt is null || owner.StartTime.ToUniversalTime() <= marker.CreatedAt.Value.UtcDateTime;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static int RunWorker(string[] args)
    {
        if (args.Length != 3 || !int.TryParse(args[1], out var processId) || processId <= 0)
            return 2;

        var markerPath = Path.GetFullPath(args[2]);
        var expectedDirectory = Path.GetFullPath(RecoveryDirectory) + Path.DirectorySeparatorChar;
        if (!markerPath.StartsWith(expectedDirectory, StringComparison.OrdinalIgnoreCase))
            return 2;

        try
        {
            try
            {
                using var owner = Process.GetProcessById(processId);
                owner.WaitForExit();
            }
            catch (ArgumentException)
            {
            }

            if (!File.Exists(markerPath)) return 0;
            var marker = JsonSerializer.Deserialize<RecoveryMarker>(File.ReadAllText(markerPath));
            if (marker is null || marker.ProcessId != processId)
                throw new InvalidDataException("The recovery marker does not match the exited owner process.");

            DesktopIconVisibilityProbe.SetVisible(marker.RestoreVisible ?? true);
            File.Delete(markerPath);
            WriteRecoveryLog($"Recovered desktop icon visibility after process {processId} exited.");
            return 0;
        }
        catch (Exception ex)
        {
            WriteRecoveryLog($"Recovery failed for process {processId}: {ex}");
            return 1;
        }
    }

    private static void WriteRecoveryLog(string message)
    {
        try
        {
            Directory.CreateDirectory(RecoveryDirectory);
            File.AppendAllText(
                Path.Combine(RecoveryDirectory, "recovery.log"),
                $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}",
                Encoding.UTF8);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed record RecoveryMarker(int ProcessId, DateTimeOffset? CreatedAt, bool? RestoreVisible = null);
}
