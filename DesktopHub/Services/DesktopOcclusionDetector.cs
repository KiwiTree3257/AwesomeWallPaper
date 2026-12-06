using System.Runtime.InteropServices;

namespace DesktopHub.Services;

/// <summary>Estimates whether visible application windows cover every monitor work area.</summary>
public static class DesktopOcclusionDetector
{
    private const int GwlExStyle = -20;
    private const int DwmaCloaked = 14;
    private const int DwmaExtendedFrameBounds = 9;
    private const long WsExLayered = 0x00080000L;
    private const long WsExTransparent = 0x20;
    private const uint LwaColorKey = 0x1;
    private const uint LwaAlpha = 0x2;
    private const uint GwHwndNext = 2;
    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
        { "Progman", "WorkerW", "SHELLDLL_DefView", "SysListView32", "Shell_TrayWnd", "Shell_SecondaryTrayWnd" };

    public static bool IsDesktopFullyCovered(int? wallpaperProcessId = null)
    {
        var monitors = new List<Rect>();
        MonitorEnum monitorCallback = (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info)) monitors.Add(info.Work);
            return true;
        };
        EnumDisplayMonitors(0, 0, monitorCallback, 0);
        GC.KeepAlive(monitorCallback);
        if (monitors.Count == 0) return false;

        // EnumWindows/whole-list geometry also includes windows behind the
        // desktop surface. Those can leave the Unity Player throttled after
        // the user returns to the desktop. Walk the top-level Z-order and stop
        // at Progman: only windows above the desktop can occlude its wallpaper.
        var progman = FindWindow("Progman", null);
        if (progman == 0) return false;

        var windows = new List<Rect>();
        var reachedDesktop = false;
        var hwnd = GetTopWindow(0);
        for (var visited = 0; hwnd != 0 && visited < 4096; visited++)
        {
            if (hwnd == progman)
            {
                reachedDesktop = true;
                break;
            }
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd))
            {
                hwnd = GetWindow(hwnd, GwHwndNext);
                continue;
            }
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == Environment.ProcessId || (wallpaperProcessId.HasValue && pid == wallpaperProcessId.Value))
            {
                hwnd = GetWindow(hwnd, GwHwndNext);
                continue;
            }
            var name = new char[256];
            var len = GetClassName(hwnd, name, name.Length);
            if (len > 0 && ShellClasses.Contains(new string(name, 0, len)))
            {
                hwnd = GetWindow(hwnd, GwHwndNext);
                continue;
            }
            if (DwmGetWindowAttribute(hwnd, DwmaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            {
                hwnd = GetWindow(hwnd, GwHwndNext);
                continue;
            }
            var exStyle = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
            if ((exStyle & WsExTransparent) != 0)
            {
                hwnd = GetWindow(hwnd, GwHwndNext);
                continue;
            }
            if ((exStyle & WsExLayered) != 0)
            {
                if (!GetLayeredWindowAttributes(hwnd, out uint colorKey, out var alpha, out var flags)
                    || (flags & LwaColorKey) != 0
                    || ((flags & LwaAlpha) != 0 && alpha < byte.MaxValue))
                {
                    hwnd = GetWindow(hwnd, GwHwndNext);
                    continue;
                }
            }
            if (DwmGetWindowAttribute(hwnd, DwmaExtendedFrameBounds, out Rect rect, Marshal.SizeOf<Rect>()) != 0
                && !GetWindowRect(hwnd, out rect))
            {
                hwnd = GetWindow(hwnd, GwHwndNext);
                continue;
            }
            windows.Add(rect);
            hwnd = GetWindow(hwnd, GwHwndNext);
        }

        // Fail open if the shell boundary cannot be found. A false negative
        // costs some optimization; a false positive can leave Unity at 1 FPS.
        if (!reachedDesktop) return false;
        return monitors.All(monitor => Covered(monitor, windows));
    }

    private static bool Covered(Rect area, List<Rect> windows)
    {
        var clipped = windows.Select(r => new Rect(Math.Max(r.Left, area.Left), Math.Max(r.Top, area.Top), Math.Min(r.Right, area.Right), Math.Min(r.Bottom, area.Bottom)))
            .Where(r => r.Right > r.Left && r.Bottom > r.Top).ToArray();
        var xs = clipped.SelectMany(r => new[] { r.Left, r.Right }).Append(area.Left).Append(area.Right).Distinct().OrderBy(x => x).ToArray();
        for (var i = 0; i < xs.Length - 1; i++)
        {
            var intervals = clipped.Where(r => r.Left <= xs[i] && r.Right >= xs[i + 1]).Select(r => (r.Top, r.Bottom)).OrderBy(r => r.Top);
            var y = area.Top;
            foreach (var interval in intervals) { if (interval.Top > y) break; y = Math.Max(y, interval.Bottom); }
            if (y < area.Bottom) return false;
        }
        return true;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; public Rect(int l, int t, int r, int b) { Left=l; Top=t; Right=r; Bottom=b; } }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor; public Rect Work; public uint Flags; }
    private delegate bool MonitorEnum(nint monitor, nint dc, nint rect, nint data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorEnum callback, nint data);
    [DllImport("user32.dll", EntryPoint="GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern nint FindWindow(string className, string? title);
    [DllImport("user32.dll")] private static extern nint GetTopWindow(nint hwnd);
    [DllImport("user32.dll", SetLastError=true)] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetClassName(nint hwnd, char[] name, int max);
    [DllImport("user32.dll", EntryPoint="GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(nint hwnd, out uint colorKey, out byte alpha, out uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out Rect value, int size);
}
