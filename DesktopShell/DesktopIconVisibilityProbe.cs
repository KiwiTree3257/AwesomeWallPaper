using System.Runtime.InteropServices;

namespace DesktopShell;

/// <summary>
/// Temporarily changes only the desktop icon view visibility. It first sends
/// Explorer's desktop-view command, then falls back to the icon ListView HWND.
/// </summary>
public static class DesktopIconVisibilityProbe
{
    private const uint WM_COMMAND = 0x0111;
    private const int CommandShowDesktopIcons = 0x7402;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const uint SMTO_BLOCK = 0x0001;
    private const int SW_HIDE = 0;
    private const int SW_SHOWNA = 8;

    public sealed record ChangeResult(bool Visible, string Method, IntPtr DefView, IntPtr IconList);

    public static Session Hide()
    {
        var view = FindDesktopView();
        var originalVisible = IsWindowVisible(view.IconList);
        if (!originalVisible)
            return new Session(false, "Desktop icons were already hidden; the original state will be preserved.");

        var result = SetVisible(false);
        return new Session(originalVisible, result.Method);
    }

    public static bool GetVisibility() => IsWindowVisible(FindDesktopView().IconList);

    public static ChangeResult SetVisible(bool visible)
    {
        var view = FindDesktopView();
        var current = IsWindowVisible(view.IconList);
        if (current == visible)
            return new ChangeResult(current, "Already in requested state", view.DefView, view.IconList);

        Marshal.SetLastPInvokeError(0);
        var sent = SendMessageTimeout(view.DefView, WM_COMMAND, new IntPtr(CommandShowDesktopIcons), IntPtr.Zero,
            SMTO_ABORTIFHUNG | SMTO_BLOCK, 1500, out _);
        var commandError = sent == IntPtr.Zero ? Marshal.GetLastPInvokeError() : 0;

        // The shell command is synchronous. Re-discover the windows in case Explorer
        // recreated the desktop view while processing it.
        var afterCommand = TryFindDesktopView();
        if (afterCommand is not null && IsWindowVisible(afterCommand.Value.IconList) == visible)
            return new ChangeResult(visible, $"Explorer WM_COMMAND 0x{CommandShowDesktopIcons:X} (return={sent}, error={commandError})", afterCommand.Value.DefView, afterCommand.Value.IconList);

        // Some current Windows builds ignore the undocumented shell command.
        // Hide/show only the icon ListView, never SHELLDLL_DefView itself.
        var fallbackView = afterCommand ?? FindDesktopView();
        _ = ShowWindow(fallbackView.IconList, visible ? SW_SHOWNA : SW_HIDE);
        var fallbackState = IsWindowVisible(fallbackView.IconList);
        if (fallbackState != visible)
            throw new InvalidOperationException($"Could not set desktop icon visibility. WM_COMMAND return={sent}, GetLastError={commandError}; ShowWindow verification={fallbackState}, DefView=0x{fallbackView.DefView.ToInt64():X}, SysListView32=0x{fallbackView.IconList.ToInt64():X}.");

        return new ChangeResult(fallbackState, $"SysListView32 ShowWindow fallback (WM_COMMAND return={sent}, error={commandError})", fallbackView.DefView, fallbackView.IconList);
    }

    private static bool IsWindowVisible(IntPtr hwnd)
    {
        if (!IsWindow(hwnd)) throw new InvalidOperationException($"Desktop icon HWND 0x{hwnd.ToInt64():X} is no longer valid.");
        return IsWindowVisibleNative(hwnd);
    }

    private static DesktopView FindDesktopView() => TryFindDesktopView()
        ?? throw new InvalidOperationException("Could not locate the desktop SHELLDLL_DefView and its SysListView32 icon window.");

    private static DesktopView? TryFindDesktopView()
    {
        var progman = FindWindow("Progman", null);
        if (progman != IntPtr.Zero)
        {
            var direct = FindDefViewChild(progman);
            if (direct is not null) return direct;
        }

        var worker = IntPtr.Zero;
        while ((worker = FindWindowEx(IntPtr.Zero, worker, "WorkerW", null)) != IntPtr.Zero)
        {
            var found = FindDefViewChild(worker);
            if (found is not null) return found;
        }
        return null;
    }

    private static DesktopView? FindDefViewChild(IntPtr parent)
    {
        var defView = FindWindowEx(parent, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (defView == IntPtr.Zero) return null;
        var listView = FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
        return listView == IntPtr.Zero ? null : new DesktopView(defView, listView);
    }

    private readonly record struct DesktopView(IntPtr DefView, IntPtr IconList);

    public sealed class Session : IDisposable
    {
        private readonly bool _originalVisible;
        private readonly string _hideMethod;
        private readonly object _sync = new();
        private bool _restored;

        internal Session(bool originalVisible, string hideMethod)
        {
            _originalVisible = originalVisible;
            _hideMethod = hideMethod;
        }

        public string HideMethod => _hideMethod;

        public string Restore()
        {
            lock (_sync)
            {
                if (_restored) return "Desktop icon visibility was already restored.";
                var result = SetVisible(_originalVisible);
                if (result.Visible != _originalVisible)
                    throw new InvalidOperationException("Desktop icon visibility restore did not match the original state.");
                _restored = true;
                return $"Desktop icons restored to their original state (visible={_originalVisible}). Method={result.Method}; DefView=0x{result.DefView.ToInt64():X}; SysListView32=0x{result.IconList.ToInt64():X}.";
            }
        }

        public void Dispose()
        {
            if (!_restored) Restore();
        }
    }

    [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindow(string? className, string? windowName);

    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? className, string? windowName);

    [DllImport("user32.dll", EntryPoint = "IsWindow", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "IsWindowVisible")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisibleNative(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "ShowWindow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam,
        uint flags, uint timeoutMilliseconds, out IntPtr result);
}
