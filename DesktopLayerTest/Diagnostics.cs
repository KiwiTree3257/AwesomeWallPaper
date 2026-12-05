using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;
using System.IO;

namespace DesktopLayerTest;

internal static class DiagnosticSnapshot
{
    private static readonly IntPtr PerMonitorAwareV2Context = new(-4);

    public static string EnvironmentSummary()
    {
        var v = Environment.OSVersion.Version;
        var dpi = CaptureDpiAwareness();
        return $"Windows {v} (build {v.Build}) | .NET {Environment.Version} | Process {Environment.ProcessId} | Process DPI={AwarenessName(dpi.ProcessAwareness)} | UI thread DPI={dpi.ThreadContext.Name} | Per-Monitor-V2={(dpi.PerMonitorV2Verified ? "VERIFIED" : "NOT VERIFIED")} | Monitors={MonitorInfo.All().Count}";
    }

    public static object Capture()
    {
        var v = Environment.OSVersion.Version;
        var dpi = CaptureDpiAwareness();
        return new { capturedAt = DateTimeOffset.Now, osVersion = v.ToString(), build = v.Build, framework = RuntimeInformation.FrameworkDescription, processId = Environment.ProcessId, processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(), dpi.ProcessDpiAwarenessHResult, dpi.ProcessAwareness, dpi.ThreadContext, dpi.PerMonitorV2Verified, monitors = MonitorInfo.All() };
    }

    public static object CaptureWindowDpi(IntPtr hwnd)
    {
        var context = NativeMethods.GetWindowDpiAwarenessContext(hwnd);
        return new { Dpi = NativeMethods.GetDpiForWindow(hwnd), Context = DescribeDpiContext(context), PerMonitorV2 = IsPerMonitorV2(context) };
    }

    private static DpiAwarenessSnapshot CaptureDpiAwareness()
    {
        var hr = NativeMethods.GetProcessDpiAwareness(NativeMethods.GetCurrentProcess(), out var processAwareness);
        var context = NativeMethods.GetThreadDpiAwarenessContext();
        return new(hr, processAwareness, DescribeDpiContext(context), IsPerMonitorV2(context));
    }

    private static DpiContextSnapshot DescribeDpiContext(IntPtr context)
    {
        var awareness = NativeMethods.GetAwarenessFromDpiAwarenessContext(context);
        return new($"0x{context.ToInt64():X}", awareness, AwarenessName(awareness) + (IsPerMonitorV2(context) ? "V2" : ""));
    }

    private static bool IsPerMonitorV2(IntPtr context) => context != IntPtr.Zero && NativeMethods.AreDpiAwarenessContextsEqual(context, PerMonitorAwareV2Context);

    private static string AwarenessName(int awareness) => awareness switch { 0 => "Unaware", 1 => "SystemAware", 2 => "PerMonitorAware", _ => "Unknown" };
}

internal sealed record DpiContextSnapshot(string Value, int Awareness, string Name);
internal sealed record DpiAwarenessSnapshot(int ProcessDpiAwarenessHResult, int ProcessAwareness, DpiContextSnapshot ThreadContext, bool PerMonitorV2Verified);

internal record MonitorRecord(string Device, RECTBounds Bounds, RECTBounds WorkArea, bool Primary);
internal static class MonitorInfo
{
    public static List<MonitorRecord> All()
    {
        var result = new List<MonitorRecord>();
        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (h, _, _, _) =>
        {
            var info = new NativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>(), szDevice = "" };
            if (NativeMethods.GetMonitorInfo(h, ref info)) result.Add(new(info.szDevice, Win32.Bounds(info.rcMonitor), Win32.Bounds(info.rcWork), (info.dwFlags & 1) != 0));
            return true;
        }, IntPtr.Zero);
        return result;
    }
}

internal static class LogStore
{
    public static string LogDirectory { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopLayerTest", "Logs");
    public static JsonSerializerOptions JsonOptions { get; } = CreateJsonOptions();

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions { WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        options.Converters.Add(new HwndJsonConverter());
        return options;
    }

    public static void Write(string path, IEnumerable<string> events, IEnumerable<ManualCheck> checks)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var lines = events.Concat(checks.Select(c => JsonSerializer.Serialize(new
        {
            timestamp = DateTimeOffset.Now,
            eventName = "ManualCheck",
            detail = new { c.Name, result = CheckResultLabels.Korean(c.Result), c.Notes }
        }, JsonOptions)));
        File.WriteAllLines(path, lines);
    }
}

internal sealed class HwndJsonConverter : JsonConverter<IntPtr>
{
    public override IntPtr Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number) return new IntPtr(reader.GetInt64());
        if (reader.TokenType == JsonTokenType.String)
        {
            var value = reader.GetString() ?? "0";
            if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return new IntPtr(long.Parse(value.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            return new IntPtr(long.Parse(value, CultureInfo.InvariantCulture));
        }
        throw new JsonException("HWND must be a hexadecimal string or integer.");
    }

    public override void Write(Utf8JsonWriter writer, IntPtr value, JsonSerializerOptions options) =>
        writer.WriteStringValue($"0x{value.ToInt64():X}");
}
