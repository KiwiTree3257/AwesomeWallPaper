using System.Runtime.InteropServices;
using System.Text.Json;

namespace DesktopLayerTest;

internal interface IPlacementStrategy { PlacementKind Kind { get; } object Place(IntPtr hwnd, MonitorRecord monitor); }
internal static class PlacementFactory
{
    public static IPlacementStrategy Create(PlacementKind kind) => kind switch { PlacementKind.WorkerW => new WorkerWPlacement(), PlacementKind.ProgmanDirect => new ProgmanPlacement(), PlacementKind.RaisedDesktopLayer => new RaisedDesktopLayerPlacement(), _ => new TopLevelBottomPlacement() };
}

internal abstract class PlacementBase : IPlacementStrategy
{
    public abstract PlacementKind Kind { get; }
    protected abstract IntPtr FindParent();
    protected virtual IntPtr InsertAfter => new(1); // HWND_BOTTOM
    protected virtual string InsertAfterDescription => "HWND_BOTTOM";
    protected virtual long AdditionalExStyle => 0;
    protected virtual bool UseOpaqueLayeredWindow => false;
    protected virtual IntPtr ExpectedNextSibling => IntPtr.Zero;
    public object Place(IntPtr hwnd, MonitorRecord monitor)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) throw new InvalidOperationException("Renderer HWND is not valid.");
        var target = FindParent();
        if (Kind != PlacementKind.TopLevelBottom && target == IntPtr.Zero) throw new InvalidOperationException($"Could not locate target parent for {Kind}. Test window was not reparented.");
        var oldParent = Win32.ParentWindow(hwnd);
        var oldStyle = NativeMethods.GetWindowLongPtrW(hwnd, NativeMethods.GWL_STYLE).ToInt64();
        var oldExStyle = NativeMethods.GetWindowLongPtrW(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        var style = (oldStyle & ~NativeMethods.WS_POPUP) | (target == IntPtr.Zero ? NativeMethods.WS_POPUP : NativeMethods.WS_CHILD);
        var styleSet = Win32.SetLong(hwnd, NativeMethods.GWL_STYLE, new IntPtr(style), out var styleError);
        var exStyle = ((oldExStyle | NativeMethods.WS_EX_TOOLWINDOW | AdditionalExStyle) & ~NativeMethods.WS_EX_APPWINDOW);
        var exStyleSet = Win32.SetLong(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle), out var exError);
        var parentResult = Win32.SetParentChecked(hwnd, target);
        bool? layeredAttributesSet = null;
        var layeredAttributesError = 0;
        if (UseOpaqueLayeredWindow)
        {
            NativeMethods.SetLastError(0);
            layeredAttributesSet = NativeMethods.SetLayeredWindowAttributes(hwnd, 0, 255, 0x00000002); // LWA_ALPHA
            layeredAttributesError = Marshal.GetLastWin32Error();
        }
        var parentAfter = Win32.ParentWindow(hwnd);
        var bounds = monitor.Bounds;
        var x = bounds.X; var y = bounds.Y;
        if (target != IntPtr.Zero) { var point = new NativeMethods.POINT { X = x, Y = y }; NativeMethods.ScreenToClient(target, ref point); x = point.X; y = point.Y; }
        NativeMethods.SetLastError(0);
        var setPos = NativeMethods.SetWindowPos(hwnd, InsertAfter, x, y, bounds.Width, bounds.Height, NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_FRAMECHANGED);
        var setPosError = Marshal.GetLastWin32Error();
        NativeMethods.ShowWindow(hwnd, 5);
        // A top-level HWND's GA_PARENT ancestor is the desktop window, while SetParent(NULL)
        // uses NULL to request that top-level relationship. Compare against the desktop HWND.
        var expectedParent = target == IntPtr.Zero ? NativeMethods.GetDesktopWindow() : target;
        var parentMatches = parentAfter == expectedParent;
        var succeeded = parentMatches && styleSet && exStyleSet && setPos && (layeredAttributesSet is null or true);
        if (!succeeded)
        {
            Win32.SetParentChecked(hwnd, IntPtr.Zero);
            Win32.SetLong(hwnd, NativeMethods.GWL_STYLE, new IntPtr(oldStyle), out _);
            Win32.SetLong(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(oldExStyle), out _);
            NativeMethods.SetWindowPos(hwnd, new IntPtr(1), bounds.X, bounds.Y, Math.Min(900, bounds.Width), Math.Min(600, bounds.Height), NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_FRAMECHANGED);
        }
        var zPrevious = NativeMethods.GetWindow(hwnd, NativeMethods.GW_HWNDPREV);
        var zNext = NativeMethods.GetWindow(hwnd, NativeMethods.GW_HWNDNEXT);
        var expectedNext = ExpectedNextSibling;
        var zOrderMatches = InsertAfter != new IntPtr(1) && zPrevious == InsertAfter && (expectedNext == IntPtr.Zero || zNext == expectedNext);
        return new { Strategy = Kind.ToString(), Hwnd = hwnd, TargetParent = target, ExpectedParent = expectedParent, PreviousParent = oldParent, ParentAfter = parentAfter, ParentMatches = parentMatches, SetParentPrevious = parentResult.PreviousParent, SetParentLastError = parentResult.Error, StyleBefore = oldStyle, StyleAfter = NativeMethods.GetWindowLongPtrW(hwnd, NativeMethods.GWL_STYLE).ToInt64(), StyleSet = styleSet, StyleSetError = styleError, ExStyleBefore = oldExStyle, ExStyleAfter = NativeMethods.GetWindowLongPtrW(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64(), ExStyleSet = exStyleSet, ExStyleSetError = exError, LayeredAttributesSet = layeredAttributesSet, LayeredAttributesLastError = layeredAttributesError, Monitor = monitor, Bounds = bounds, ChildPosition = new { x, y }, ZOrderAnchor = InsertAfterDescription, ExpectedNextSibling = expectedNext, ZOrderPreviousSibling = zPrevious, ZOrderNextSibling = zNext, ZOrderMatches = zOrderMatches, SetWindowPos = setPos, SetWindowPosLastError = setPosError, ApiSucceeded = succeeded, FailureRecovery = succeeded ? null : "Restored test window as a top-level window.", VisualResult = "Not automatically verified; mark manually after viewing the test window." };
    }
}

internal sealed class WorkerWPlacement : PlacementBase
{
    public override PlacementKind Kind => PlacementKind.WorkerW;
    protected override IntPtr FindParent() => ShellDiscovery.SelectWorkerHandle();
}
internal sealed class ProgmanPlacement : PlacementBase
{
    public override PlacementKind Kind => PlacementKind.ProgmanDirect;
    private ShellSnapshot? _snapshot;
    private ShellSnapshot Shell => _snapshot ??= ShellDiscovery.Capture();
    protected override IntPtr FindParent() => Shell.Progman;
    private bool IsDefViewSibling => Shell.DefViewInfo is not null && Shell.DefViewInfo.Parent == Shell.Progman;
    protected override IntPtr InsertAfter => IsDefViewSibling ? Shell.DefView : new IntPtr(1);
    protected override string InsertAfterDescription => IsDefViewSibling ? "SHELLDLL_DefView sibling (same Progman parent)" : "HWND_BOTTOM (DefView is not a Progman child; sibling ordering cannot be asserted)";
}
internal sealed class RaisedDesktopLayerPlacement : PlacementBase
{
    private readonly ShellSnapshot _shell = ShellDiscovery.Capture();
    public override PlacementKind Kind => PlacementKind.RaisedDesktopLayer;
    protected override IntPtr FindParent()
    {
        if (!_shell.RaisedDesktopDetected)
            throw new InvalidOperationException("Raised desktop layer requires Progman WS_EX_NOREDIRECTIONBITMAP; the current shell does not match this experiment.");
        if (_shell.DefView == IntPtr.Zero || _shell.DefViewInfo?.Parent != _shell.Progman)
            throw new InvalidOperationException("Could not identify the desktop SHELLDLL_DefView as a direct Progman child. No parenting was performed.");
        var wallpaperWorker = _shell.WorkerWindows.FirstOrDefault(w => w.Parent == _shell.Progman && w.Bounds is { Width: > 0, Height: > 0 });
        if (wallpaperWorker is null)
            throw new InvalidOperationException("No visible WorkerW child of Progman was found. No parenting was performed.");
        return _shell.Progman;
    }
    protected override IntPtr InsertAfter => _shell.DefView;
    protected override string InsertAfterDescription => "Immediately below desktop SHELLDLL_DefView (same Progman parent); expected above Progman WorkerW";
    protected override long AdditionalExStyle => NativeMethods.WS_EX_LAYERED;
    protected override bool UseOpaqueLayeredWindow => true;
    protected override IntPtr ExpectedNextSibling => _shell.WorkerWindows.FirstOrDefault(w => w.Parent == _shell.Progman && w.Bounds is { Width: > 0, Height: > 0 })?.Hwnd ?? IntPtr.Zero;
}
internal sealed class TopLevelBottomPlacement : PlacementBase
{
    public override PlacementKind Kind => PlacementKind.TopLevelBottom;
    protected override IntPtr FindParent() => IntPtr.Zero;
}
