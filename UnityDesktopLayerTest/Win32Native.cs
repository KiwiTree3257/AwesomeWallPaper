using System.Runtime.InteropServices;
using System.Text;

namespace UnityDesktopLayerTest;

internal static class Win32Native
{
    internal const int GWL_STYLE = -16, GWL_EXSTYLE = -20, GWLP_USERDATA = -21;
    internal const long WS_CHILD = 0x40000000L, WS_POPUP = unchecked((int)0x80000000);
    internal const long WS_EX_TOOLWINDOW = 0x80L, WS_EX_APPWINDOW = 0x40000L, WS_EX_LAYERED = 0x80000L;
    internal const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_FRAMECHANGED = 0x0020, SWP_SHOWWINDOW = 0x0040;
    internal const uint GW_HWNDNEXT = 2, GW_HWNDPREV = 3, GW_OWNER = 4, GA_PARENT = 1;
    internal const uint WM_PAINT = 0x000F, WM_ERASEBKGND = 0x0014, WM_DESTROY = 0x0002;
    internal const uint LWA_ALPHA = 2;
    internal static readonly IntPtr HWND_TOP = IntPtr.Zero;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern IntPtr FindWindow(string? className, string? windowName);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool EnumWindows(EnumWindowsProc callback, IntPtr data);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr data);
    [DllImport("user32.dll", SetLastError = true)] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool ScreenToClient(IntPtr hwnd, ref POINT point);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool UpdateWindow(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr BeginPaint(IntPtr hwnd, out PAINTSTRUCT paint);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT paint);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int DrawText(IntPtr hdc, string text, int count, ref RECT rect, uint format);
    [DllImport("gdi32.dll")] internal static extern uint SetTextColor(IntPtr hdc, uint color);
    [DllImport("gdi32.dll")] internal static extern int SetBkMode(IntPtr hdc, int mode);
    [DllImport("user32.dll", SetLastError = true)] internal static extern ushort RegisterClassEx(ref WNDCLASSEX windowClass);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)] internal static extern IntPtr CreateWindowExByAtom(uint exStyle, IntPtr classAtom, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern uint RegisterWindowMessage(string message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);
    [DllImport("user32.dll", SetLastError = true)] internal static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr GetThreadDpiAwarenessContext();
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool AreDpiAwarenessContextsEqual(IntPtr first, IntPtr second);
    [DllImport("user32.dll", SetLastError = true)] internal static extern int GetAwarenessFromDpiAwarenessContext(IntPtr context);
    [DllImport("kernel32.dll")] internal static extern IntPtr GetModuleHandle(string? moduleName);
    [DllImport("kernel32.dll")] internal static extern void SetLastError(uint error);
    [DllImport("gdi32.dll")] internal static extern IntPtr CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] internal static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll")] internal static extern int FillRect(IntPtr hdc, ref RECT rect, IntPtr brush);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);
    [DllImport("user32.dll")] internal static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    internal delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr data);
    internal delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);
    internal delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] internal struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] internal struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] internal struct PAINTSTRUCT { public IntPtr hdc; public int erase; public RECT paint; public int restore; public int incUpdate; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] reserved; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] internal struct WNDCLASSEX { public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra; public IntPtr hInstance, hIcon, hCursor, hbrBackground; [MarshalAs(UnmanagedType.LPWStr)] public string? menuName; [MarshalAs(UnmanagedType.LPWStr)] public string className; public IntPtr hIconSm; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] internal struct MONITORINFOEX { public int cbSize; public RECT monitor, work; public uint flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string device; }
}

internal sealed record DisplayInfo(string Device, Win32Native.RECT Bounds, bool Primary);
internal sealed record HwndInfo(string Hwnd, string ClassName, string Title, string Parent, string Owner, long Style, long ExStyle, uint Dpi, string DpiContext, bool Visible, int ProcessId);

internal static class NativeDiagnostics
{
    private static readonly IntPtr PmV2 = new(-4);
    internal static string Hex(IntPtr value) => $"0x{value.ToInt64():X}";
    internal static string ClassName(IntPtr hwnd) { var b = new StringBuilder(256); Win32Native.GetClassName(hwnd, b, b.Capacity); return b.ToString(); }
    internal static string Title(IntPtr hwnd) { var b = new StringBuilder(512); Win32Native.GetWindowText(hwnd, b, b.Capacity); return b.ToString(); }
    internal static long Style(IntPtr hwnd, int index) => Win32Native.GetWindowLongPtrW(hwnd, index).ToInt64();
    internal static string DpiContext(IntPtr hwnd) => DescribeDpiContext(Win32Native.GetWindowDpiAwarenessContext(hwnd));
    internal static string ThreadDpiContext() => DescribeDpiContext(Win32Native.GetThreadDpiAwarenessContext());
    private static string DescribeDpiContext(IntPtr c)
    {
        var a = Win32Native.GetAwarenessFromDpiAwarenessContext(c);
        return $"{Hex(c)} awareness={a} PMv2={Win32Native.AreDpiAwarenessContextsEqual(c, PmV2)}";
    }
    internal static HwndInfo Capture(IntPtr hwnd)
    {
        Win32Native.GetWindowThreadProcessId(hwnd, out var pid);
        return new(Hex(hwnd), ClassName(hwnd), Title(hwnd), Hex(Win32Native.GetParent(hwnd)), Hex(Win32Native.GetWindow(hwnd, Win32Native.GW_OWNER)), Style(hwnd, Win32Native.GWL_STYLE), Style(hwnd, Win32Native.GWL_EXSTYLE), Win32Native.GetDpiForWindow(hwnd), DpiContext(hwnd), Win32Native.IsWindowVisible(hwnd), (int)pid);
    }
    internal static IReadOnlyList<DisplayInfo> Displays()
    {
        var list = new List<DisplayInfo>();
        Win32Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (h, _, _, _) =>
        {
            var info = new Win32Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Win32Native.MONITORINFOEX>(), device = "" };
            if (Win32Native.GetMonitorInfo(h, ref info)) list.Add(new(info.device, info.monitor, (info.flags & 1) != 0));
            return true;
        }, IntPtr.Zero);
        return list;
    }
}
