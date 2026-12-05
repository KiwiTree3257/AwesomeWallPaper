namespace UnityDesktopLayerTest;

internal static class UnityWindowFinder
{
    internal static IntPtr Find(uint processId, IntPtr host, bool includeChildren)
    {
        var matches = new List<IntPtr>();
        void Add(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !Win32Native.IsWindow(hwnd)) return;
            Win32Native.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == processId) matches.Add(hwnd);
        }
        Win32Native.EnumWindows((hwnd, _) => { Add(hwnd); return true; }, IntPtr.Zero);
        if (includeChildren && host != IntPtr.Zero)
            Win32Native.EnumChildWindows(host, (hwnd, _) => { Add(hwnd); return true; }, IntPtr.Zero);
        return matches.Distinct()
            .OrderByDescending(Win32Native.IsWindowVisible)
            .ThenByDescending(h => NativeDiagnostics.Style(h, Win32Native.GWL_STYLE) & Win32Native.WS_CHILD)
            .FirstOrDefault();
    }
}
