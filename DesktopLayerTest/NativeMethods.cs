using System.Runtime.InteropServices;
using System.Text;

namespace DesktopLayerTest;

internal static class NativeMethods
{
    internal const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    internal const long WS_CHILD = 0x40000000L, WS_POPUP = 0x80000000L;
    internal const long WS_EX_TOOLWINDOW = 0x00000080L, WS_EX_APPWINDOW = 0x00040000L, WS_EX_LAYERED = 0x00080000L;
    internal const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_FRAMECHANGED = 0x0020, SWP_SHOWWINDOW = 0x0040;
    internal const uint GW_HWNDNEXT = 2, GW_OWNER = 4, GW_HWNDPREV = 3;
    internal const uint GA_PARENT = 1;
    internal const uint GA_ROOT = 2;
    internal const uint WM_PAINT = 0x000F, WM_ERASEBKGND = 0x0014, WM_DESTROY = 0x0002;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern IntPtr FindWindow(string? className, string? windowName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? className, string? windowName);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool ScreenToClient(IntPtr hwnd, ref POINT point);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr SetParent(IntPtr child, IntPtr newParent);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);
    [DllImport("user32.dll", SetLastError = true)] internal static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr GetThreadDpiAwarenessContext();
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] internal static extern int GetAwarenessFromDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool AreDpiAwarenessContextsEqual(IntPtr first, IntPtr second);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern uint RegisterWindowMessage(string name);
    [DllImport("kernel32.dll")] internal static extern void SetLastError(uint errorCode);
    [DllImport("kernel32.dll")] internal static extern uint GetCurrentProcessId();
    [DllImport("kernel32.dll")] internal static extern IntPtr GetCurrentProcess();
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr BeginPaint(IntPtr hwnd, out PAINTSTRUCT paint);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT paint);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int DrawText(IntPtr hdc, string text, int count, ref RECT rect, uint format);
    [DllImport("gdi32.dll")] internal static extern uint SetTextColor(IntPtr hdc, uint colorRef);
    [DllImport("gdi32.dll")] internal static extern int SetBkMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] internal static extern IntPtr CreateSolidBrush(uint colorRef);
    [DllImport("user32.dll")] internal static extern int FillRect(IntPtr hdc, ref RECT rect, IntPtr brush);
    [DllImport("gdi32.dll")] internal static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern ushort RegisterClassEx(ref WNDCLASSEX windowClass);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern IntPtr CreateWindowEx(uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr GetModuleHandle(string? moduleName);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool UpdateWindow(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);
    [DllImport("shcore.dll", SetLastError = true)] internal static extern int GetProcessDpiAwareness(IntPtr process, out int awareness);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);

    internal delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    internal delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);
    internal delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] internal struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] internal struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] internal struct PAINTSTRUCT { public IntPtr hdc; public int erase; public RECT paint; public int restore; public int incUpdate; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] reserved; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] internal struct WNDCLASSEX { public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra; public IntPtr hInstance, hIcon, hCursor, hbrBackground; [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName; [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName; public IntPtr hIconSm; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] internal struct MONITORINFOEX { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice; }
}

internal static class Win32
{
    internal static IntPtr ParentWindow(IntPtr hwnd) => NativeMethods.GetAncestor(hwnd, NativeMethods.GA_PARENT);
    internal static IntPtr OwnerWindow(IntPtr hwnd) => NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER);
    internal static bool HasExtendedStyle(IntPtr hwnd, long style) => (NativeMethods.GetWindowLongPtrW(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64() & style) != 0;
    internal static IntPtr GetLong(IntPtr hwnd, int index) => NativeMethods.GetWindowLongPtrW(hwnd, index);
    internal static bool SetLong(IntPtr hwnd, int index, IntPtr value, out int error)
    {
        NativeMethods.SetLastError(0);
        var old = NativeMethods.SetWindowLongPtrW(hwnd, index, value);
        error = Marshal.GetLastWin32Error();
        return old != IntPtr.Zero || error == 0;
    }
    internal static (IntPtr PreviousParent, int Error) SetParentChecked(IntPtr hwnd, IntPtr parent)
    {
        NativeMethods.SetLastError(0);
        var previous = NativeMethods.SetParent(hwnd, parent);
        return (previous, Marshal.GetLastWin32Error());
    }
    internal static string ClassName(IntPtr hwnd)
    {
        var value = new StringBuilder(256); NativeMethods.GetClassName(hwnd, value, value.Capacity); return value.ToString();
    }
    internal static string Title(IntPtr hwnd)
    {
        var value = new StringBuilder(512); NativeMethods.GetWindowText(hwnd, value, value.Capacity); return value.ToString();
    }
    internal static RECTBounds Bounds(NativeMethods.RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
}

internal record RECTBounds(int X, int Y, int Width, int Height);
