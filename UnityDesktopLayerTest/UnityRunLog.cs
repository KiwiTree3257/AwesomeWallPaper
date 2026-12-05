using System.IO;
using System.Text.Json;

namespace UnityDesktopLayerTest;

internal static class UnityRunLog
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };
    internal static string DirectoryPath { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UnityDesktopLayerTest", "Logs");
    internal static string SessionId { get; } = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss");
    internal static string PathName { get; } = Path.Combine(DirectoryPath, $"UnityDesktopLayerTest-{SessionId}.jsonl");

    internal static void Write(string name, object? detail)
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            var line = JsonSerializer.Serialize(new { timestamp = DateTimeOffset.Now, eventName = name, detail }, Options);
            lock (Gate) File.AppendAllText(PathName, line + Environment.NewLine);
        }
        catch { /* Diagnostics must never prevent recovery or shutdown. */ }
    }
}
