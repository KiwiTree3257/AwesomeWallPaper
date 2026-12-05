using System.Runtime.InteropServices;
using System.Text;

namespace UnityDesktopLayerTest;

// Separate probe host, adapted from DesktopLayerTest's proven RaisedDesktopLayer
// sequence. The existing DesktopLayerTest source remains unchanged.
internal sealed class DesktopLayerHost : IDisposable
{
    private const string Class = "UnityDesktopLayerTest.Host";
    private static readonly Win32Native.WndProc Callback = WindowProc;
    private static readonly object Gate = new();
    private static readonly Dictionary<IntPtr, string> Labels = [];
    private static ushort _classAtom;
    private IntPtr _hwnd;
    private IntPtr _progman;
    private IntPtr _defView;
    private IntPtr _worker;
    private DisplayInfo? _display;
    private bool _compact;

    internal IntPtr Handle => _hwnd;
    internal IntPtr UnityHwnd { get; set; }
    internal bool IsCompact => _compact;
    internal DisplayInfo? Display => _display;

    internal object CreateAndPlace()
    {
        var shell = DiscoverShell();
        _progman = shell.Progman;
        _defView = shell.DefView;
        _worker = shell.Worker;
        _display = NativeDiagnostics.Displays().FirstOrDefault(d => d.Primary) ?? throw new InvalidOperationException("No primary display was found.");
        var bounds = _display.Bounds;
        var p = new Win32Native.POINT { X = bounds.Left, Y = bounds.Top };
        Win32Native.ScreenToClient(_progman, ref p);
        var classAtom = EnsureClass();
        var module = Win32Native.GetModuleHandle(null);
        UnityRunLog.Write("Host window class registered", new { className = Class, classAtom, classAtomPointer = NativeDiagnostics.Hex(new IntPtr(classAtom)), module = NativeDiagnostics.Hex(module), callbackPointer = NativeDiagnostics.Hex(Marshal.GetFunctionPointerForDelegate(Callback)) });
        Win32Native.SetLastError(0);
        _hwnd = Win32Native.CreateWindowExByAtom(0, new IntPtr(classAtom), "Unity desktop-layer rendering host", 0x80000000,
            p.X, p.Y, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, IntPtr.Zero, IntPtr.Zero,
            module, IntPtr.Zero);
        var createError = Marshal.GetLastWin32Error();
        if (_hwnd == IntPtr.Zero)
        {
            UnityRunLog.Write("Host CreateWindowEx failed", new { className = Class, classAtom, classAtomPointer = NativeDiagnostics.Hex(new IntPtr(classAtom)), module = NativeDiagnostics.Hex(module), error = createError, errorMessage = new System.ComponentModel.Win32Exception(createError).Message });
            throw new InvalidOperationException($"CreateWindowEx(host) failed: {createError} ({new System.ComponentModel.Win32Exception(createError).Message})");
        }
        lock (Gate) Labels[_hwnd] = "Unity Player will render here";

        var oldStyle = NativeDiagnostics.Style(_hwnd, Win32Native.GWL_STYLE);
        var oldEx = NativeDiagnostics.Style(_hwnd, Win32Native.GWL_EXSTYLE);
        var styleOk = SetLong(_hwnd, Win32Native.GWL_STYLE, (oldStyle & ~Win32Native.WS_POPUP) | Win32Native.WS_CHILD, out var styleError);
        var exOk = SetLong(_hwnd, Win32Native.GWL_EXSTYLE, (oldEx | Win32Native.WS_EX_TOOLWINDOW | Win32Native.WS_EX_LAYERED) & ~Win32Native.WS_EX_APPWINDOW, out var exError);
        Win32Native.SetLastError(0);
        var previousParent = Win32Native.SetParent(_hwnd, _progman);
        var parentError = Marshal.GetLastWin32Error();
        Win32Native.SetLastError(0);
        var alphaOk = Win32Native.SetLayeredWindowAttributes(_hwnd, 0, 255, Win32Native.LWA_ALPHA);
        var alphaError = Marshal.GetLastWin32Error();
        Win32Native.SetLastError(0);
        var positioned = Win32Native.SetWindowPos(_hwnd, _defView, p.X, p.Y, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top,
            Win32Native.SWP_NOACTIVATE | Win32Native.SWP_SHOWWINDOW | Win32Native.SWP_FRAMECHANGED);
        var posError = Marshal.GetLastWin32Error();
        Win32Native.ShowWindow(_hwnd, 5);
        var actualParent = Win32Native.GetParent(_hwnd);
        var previous = Win32Native.GetWindow(_hwnd, Win32Native.GW_HWNDPREV);
        var next = Win32Native.GetWindow(_hwnd, Win32Native.GW_HWNDNEXT);
        var ok = styleOk && exOk && (actualParent == _progman) && alphaOk && positioned && previous == _defView && next == _worker;
        var detail = new { Hwnd = NativeDiagnostics.Capture(_hwnd), TargetParent = NativeDiagnostics.Hex(_progman), DefView = NativeDiagnostics.Hex(_defView), ExpectedNextSibling = NativeDiagnostics.Hex(_worker), PreviousSibling = NativeDiagnostics.Hex(previous), NextSibling = NativeDiagnostics.Hex(next), previousParent = NativeDiagnostics.Hex(previousParent), ParentError = parentError, styleOk, styleError, exOk, exError, alphaOk, alphaError, positioned, posError, Bounds = new { bounds.Left, bounds.Top, Width = bounds.Right - bounds.Left, Height = bounds.Bottom - bounds.Top }, ApiAndOrderSucceeded = ok };
        UnityRunLog.Write("Raised host placement", detail);
        if (!ok) throw new InvalidOperationException("RaisedDesktopLayer host placement or expected shell sibling order did not validate. See diagnostic log.");
        InvalidateLabel("Unity Player will render here");
        return detail;
    }

    internal object SetUnityChild(IntPtr child, bool changeStyle)
    {
        if (child == IntPtr.Zero || !Win32Native.IsWindow(child)) throw new InvalidOperationException("Unity HWND is not valid.");
        UnityHwnd = child;
        var oldParent = Win32Native.GetParent(child);
        var oldStyle = NativeDiagnostics.Style(child, Win32Native.GWL_STYLE);
        var oldEx = NativeDiagnostics.Style(child, Win32Native.GWL_EXSTYLE);
        var styleOk = true; var styleError = 0; var exOk = true; var exError = 0;
        if (changeStyle)
        {
            styleOk = SetLong(child, Win32Native.GWL_STYLE, (oldStyle & ~Win32Native.WS_POPUP) | Win32Native.WS_CHILD, out styleError);
            exOk = SetLong(child, Win32Native.GWL_EXSTYLE, oldEx & ~Win32Native.WS_EX_APPWINDOW, out exError);
        }
        Win32Native.SetLastError(0);
        var previousParent = Win32Native.SetParent(child, _hwnd);
        var parentError = Marshal.GetLastWin32Error();
        var data = NativeDiagnostics.Style(child, Win32Native.GWLP_USERDATA);
        var graphicsReady = (data & 1) != 0;
        var splashFinished = (data & 2) != 0;
        var sizeOk = ResizeUnityChild();
        Win32Native.ShowWindow(child, 5);
        var info = NativeDiagnostics.Capture(child);
        var detail = new { Unity = info, OldParent = NativeDiagnostics.Hex(oldParent), ParentAfter = NativeDiagnostics.Hex(Win32Native.GetParent(child)), SetParentPrevious = NativeDiagnostics.Hex(previousParent), ParentError = parentError, oldStyle, styleAfter = NativeDiagnostics.Style(child, Win32Native.GWL_STYLE), styleOk, styleError, oldEx, exAfter = NativeDiagnostics.Style(child, Win32Native.GWL_EXSTYLE), exOk, exError, GwlUserData = NativeDiagnostics.Hex(new IntPtr(data)), GraphicsReadyBit = graphicsReady, SplashFinishedBit = splashFinished, sizeOk };
        InvalidateLabel($"Unity HWND {NativeDiagnostics.Hex(child)} | DPI {info.Dpi} | Parent {info.Parent}");
        return detail;
    }

    internal object Resize(bool compact)
    {
        if (_hwnd == IntPtr.Zero || _display is null) throw new InvalidOperationException("Create and place the desktop host first.");
        _compact = compact;
        var b = _display.Bounds;
        var width = compact ? Math.Min(800, b.Right - b.Left) : b.Right - b.Left;
        var height = compact ? Math.Min(450, b.Bottom - b.Top) : b.Bottom - b.Top;
        var point = new Win32Native.POINT { X = b.Left, Y = b.Top };
        Win32Native.ScreenToClient(_progman, ref point);
        var hostOk = Win32Native.SetWindowPos(_hwnd, IntPtr.Zero, point.X, point.Y, width, height, Win32Native.SWP_NOZORDER | Win32Native.SWP_NOACTIVATE | Win32Native.SWP_SHOWWINDOW | Win32Native.SWP_FRAMECHANGED);
        var childOk = ResizeUnityChild();
        InvalidateLabel(_compact ? "Compact 800x450: check Unity redraw" : "Full display: check Unity redraw");
        return new { Host = NativeDiagnostics.Capture(_hwnd), Unity = _hwnd == IntPtr.Zero || UnityHwnd == IntPtr.Zero ? null : NativeDiagnostics.Capture(UnityHwnd), Width = width, Height = height, HostSetWindowPos = hostOk, UnitySetWindowPos = childOk, ZOrderExpectedPrevious = NativeDiagnostics.Hex(Win32Native.GetWindow(_hwnd, Win32Native.GW_HWNDPREV)), ZOrderExpectedNext = NativeDiagnostics.Hex(Win32Native.GetWindow(_hwnd, Win32Native.GW_HWNDNEXT)) };
    }

    internal object RefreshDisplayAndResize()
    {
        var previous = _display;
        _display = NativeDiagnostics.Displays().FirstOrDefault(d => d.Primary)
            ?? throw new InvalidOperationException("No primary display was found after the display configuration changed.");
        var resize = Resize(_compact);
        return new { previousDisplay = previous, currentDisplay = _display, resize };
    }

    internal bool ResizeUnityChild()
    {
        if (UnityHwnd == IntPtr.Zero || !Win32Native.IsWindow(UnityHwnd) || _hwnd == IntPtr.Zero) return false;
        var data = NativeDiagnostics.Style(UnityHwnd, Win32Native.GWLP_USERDATA);
        if ((data & 1) == 0) return false; // Unity documentation: wait for graphics initialization before resizing.
        var b = _display!.Bounds;
        var width = _compact ? Math.Min(800, b.Right - b.Left) : b.Right - b.Left;
        var height = _compact ? Math.Min(450, b.Bottom - b.Top) : b.Bottom - b.Top;
        return Win32Native.SetWindowPos(UnityHwnd, IntPtr.Zero, 0, 0, width, height, Win32Native.SWP_NOZORDER | Win32Native.SWP_NOACTIVATE | Win32Native.SWP_SHOWWINDOW | Win32Native.SWP_FRAMECHANGED);
    }

    internal object? RestoreHost()
    {
        if (_hwnd == IntPtr.Zero || !Win32Native.IsWindow(_hwnd)) return null;
        var previousParent = Win32Native.GetParent(_hwnd);
        var oldStyle = NativeDiagnostics.Style(_hwnd, Win32Native.GWL_STYLE);
        var oldEx = NativeDiagnostics.Style(_hwnd, Win32Native.GWL_EXSTYLE);
        var styleOk = SetLong(_hwnd, Win32Native.GWL_STYLE, (oldStyle & ~Win32Native.WS_CHILD) | Win32Native.WS_POPUP, out var styleError);
        var exOk = SetLong(_hwnd, Win32Native.GWL_EXSTYLE, oldEx & ~Win32Native.WS_EX_LAYERED, out var exError);
        Win32Native.SetLastError(0);
        var old = Win32Native.SetParent(_hwnd, IntPtr.Zero);
        var parentError = Marshal.GetLastWin32Error();
        var pos = Win32Native.SetWindowPos(_hwnd, new IntPtr(1), 100, 100, 900, 600, Win32Native.SWP_NOACTIVATE | Win32Native.SWP_SHOWWINDOW | Win32Native.SWP_FRAMECHANGED);
        var result = new { Hwnd = NativeDiagnostics.Hex(_hwnd), PreviousParent = NativeDiagnostics.Hex(previousParent), ParentAfter = NativeDiagnostics.Hex(Win32Native.GetParent(_hwnd)), SetParentPrevious = NativeDiagnostics.Hex(old), parentError, styleOk, styleError, exOk, exError, positioned = pos };
        InvalidateLabel("Desktop host restored as a regular window");
        return result;
    }

    private static (IntPtr Progman, IntPtr DefView, IntPtr Worker) DiscoverShell()
    {
        var progman = Win32Native.FindWindow("Progman", null);
        if (progman == IntPtr.Zero) throw new InvalidOperationException("Progman was not found.");
        var attempts = new List<object>();
        foreach (var (w, l) in new[] { (IntPtr.Zero, IntPtr.Zero), (new IntPtr(0xD), new IntPtr(1)) })
        {
            Win32Native.SetLastError(0);
            var ok = Win32Native.SendMessageTimeout(progman, 0x052C, w, l, 3, 1500, out var result);
            attempts.Add(new { wParam = NativeDiagnostics.Hex(w), lParam = NativeDiagnostics.Hex(l), succeeded = ok != IntPtr.Zero, result = NativeDiagnostics.Hex(result), error = Marshal.GetLastWin32Error() });
        }
        var defView = IntPtr.Zero;
        var top = new List<IntPtr>();
        Win32Native.EnumWindows((hwnd, _) => { top.Add(hwnd); return true; }, IntPtr.Zero);
        foreach (var root in top)
        {
            Win32Native.EnumChildWindows(root, (hwnd, _) =>
            {
                if (Win32Native.GetParent(hwnd) == progman && NativeDiagnostics.ClassName(hwnd) == "SHELLDLL_DefView") defView = hwnd;
                return true;
            }, IntPtr.Zero);
        }
        if (defView == IntPtr.Zero) throw new InvalidOperationException("SHELLDLL_DefView direct child of Progman was not found.");
        var ex = NativeDiagnostics.Style(progman, Win32Native.GWL_EXSTYLE);
        if ((ex & 0x00200000L) == 0) throw new InvalidOperationException($"Raised desktop shell was not detected: Progman exStyle=0x{ex:X}. Refusing to change the shell hierarchy.");
        var workerCandidates = new List<(IntPtr Hwnd, long Area)>();
        foreach (var root in top)
        {
            Win32Native.EnumChildWindows(root, (hwnd, _) =>
            {
                if (Win32Native.GetParent(hwnd) == progman && NativeDiagnostics.ClassName(hwnd) == "WorkerW" && Win32Native.GetWindowRect(hwnd, out var r))
                {
                    var area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                    if (area > 0) workerCandidates.Add((hwnd, area));
                }
                return true;
            }, IntPtr.Zero);
        }
        var worker = workerCandidates.OrderByDescending(x => x.Area).FirstOrDefault().Hwnd;
        if (worker == IntPtr.Zero) throw new InvalidOperationException("No visible WorkerW child of Progman was found.");
        var capture = new { Progman = NativeDiagnostics.Capture(progman), DefView = NativeDiagnostics.Capture(defView), Worker = NativeDiagnostics.Capture(worker), WorkerCandidates = workerCandidates.Select(x => new { hwnd = NativeDiagnostics.Hex(x.Hwnd), area = x.Area }), SpawnAttempts = attempts };
        UnityRunLog.Write("Shell hierarchy", capture);
        return (progman, defView, worker);
    }

    private static bool SetLong(IntPtr hwnd, int index, long value, out int error)
    {
        Win32Native.SetLastError(0);
        var old = Win32Native.SetWindowLongPtrW(hwnd, index, new IntPtr(value));
        error = Marshal.GetLastWin32Error();
        return old != IntPtr.Zero || error == 0;
    }

    private ushort EnsureClass()
    {
        if (_classAtom != 0) return _classAtom;
        var wc = new Win32Native.WNDCLASSEX { cbSize = (uint)Marshal.SizeOf<Win32Native.WNDCLASSEX>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Callback), hInstance = Win32Native.GetModuleHandle(null), className = Class };
        _classAtom = Win32Native.RegisterClassEx(ref wc);
        if (_classAtom == 0) throw new InvalidOperationException($"RegisterClassEx failed: {Marshal.GetLastWin32Error()}");
        return _classAtom;
    }

    private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == Win32Native.WM_ERASEBKGND) return new IntPtr(1);
        if (msg == Win32Native.WM_PAINT)
        {
            var hdc = Win32Native.BeginPaint(hwnd, out var ps);
            var brush = Win32Native.CreateSolidBrush(0x00302010);
            Win32Native.FillRect(hdc, ref ps.paint, brush);
            Win32Native.DeleteObject(brush);
            Win32Native.SetTextColor(hdc, 0x00FFFFFF);
            Win32Native.SetBkMode(hdc, 1);
            var rect = ps.paint; rect.Left += 30; rect.Top += 30;
            string label; lock (Gate) Labels.TryGetValue(hwnd, out label!);
            Win32Native.DrawText(hdc, label ?? "Waiting for Unity Player", -1, ref rect, 0);
            Win32Native.EndPaint(hwnd, ref ps);
            return IntPtr.Zero;
        }
        return Win32Native.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void InvalidateLabel(string label)
    {
        lock (Gate) Labels[_hwnd] = label;
        if (_hwnd != IntPtr.Zero) Win32Native.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | Win32Native.SWP_NOZORDER | Win32Native.SWP_NOACTIVATE | 0x0100);
    }

    public void Dispose()
    {
        if (_hwnd != IntPtr.Zero && Win32Native.IsWindow(_hwnd)) Win32Native.DestroyWindow(_hwnd);
        lock (Gate) Labels.Remove(_hwnd);
        _hwnd = IntPtr.Zero;
    }
}
