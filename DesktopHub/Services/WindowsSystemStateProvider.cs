using System.Runtime.InteropServices;

namespace DesktopHub.Services;

public static class WindowsSystemStateProvider
{
    private static long _previousIdle;
    private static long _previousTotal;

    public static UnityDesktopStatePacket Capture()
    {
        GetSystemTimes(out var idleTime, out var kernelTime, out var userTime);
        var idle = ToInt64(idleTime);
        var total = ToInt64(kernelTime) + ToInt64(userTime);
        int? cpuPercent = null;
        if (_previousTotal > 0 && total > _previousTotal)
        {
            var totalDelta = total - _previousTotal;
            var idleDelta = Math.Max(0, idle - _previousIdle);
            cpuPercent = Math.Clamp((int)Math.Round(100.0 * (totalDelta - idleDelta) / totalDelta), 0, 100);
        }
        _previousIdle = idle;
        _previousTotal = total;

        var memory = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        var hasMemory = GlobalMemoryStatusEx(ref memory);
        var hasPower = GetSystemPowerStatus(out var power);
        var os = Environment.OSVersion.Version;

        return new UnityDesktopStatePacket
        {
            Type = "system",
            TimestampUtc = DateTimeOffset.UtcNow,
            OsVersion = $"{os.Major}.{os.Minor}",
            OsBuild = os.Build,
            CpuPercent = cpuPercent,
            MemoryTotalBytes = hasMemory ? memory.TotalPhysical : null,
            MemoryAvailableBytes = hasMemory ? memory.AvailablePhysical : null,
            BatteryPresent = hasPower ? (power.BatteryFlag & 0x80) == 0 : null,
            BatteryPercent = hasPower && power.BatteryLifePercent != 255 ? power.BatteryLifePercent : null,
            PowerLineConnected = hasPower ? power.AcLineStatus == 1 : null,
            MonitorCount = GetSystemMetrics(80),
            PrimaryDisplayWidth = GetSystemMetrics(0),
            PrimaryDisplayHeight = GetSystemMetrics(1),
            Dpi = GetDpiForSystem()
        };
    }

    private static long ToInt64(SystemTime value) => unchecked((long)(((ulong)value.High << 32) | value.Low));

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemTime { public uint Low; public uint High; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetSystemTimes(out SystemTime idle, out SystemTime kernel, out SystemTime user);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
}
