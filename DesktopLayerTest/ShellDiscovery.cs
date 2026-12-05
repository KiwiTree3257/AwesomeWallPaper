namespace DesktopLayerTest;

internal sealed record WindowRecord(nint Hwnd, string ClassName, string Title, nint Parent, string ParentClass, nint Owner, string OwnerClass, long Style, long ExStyle, RECTBounds? Bounds);
internal sealed record ShellSnapshot(DateTimeOffset CapturedAt, nint Progman, WindowRecord? ProgmanInfo, nint DefView, WindowRecord? DefViewInfo, IReadOnlyList<WindowRecord> WorkerWindows, IReadOnlyList<WindowRecord> WindowTree, IReadOnlyList<string> SpawnAttempts, string? SelectedWorkerW, string? SelectionReason, string? Notes)
{
    public bool RaisedDesktopDetected => ProgmanInfo is not null && (ProgmanInfo.ExStyle & 0x00200000L) != 0; // WS_EX_NOREDIRECTIONBITMAP
}

internal static class ShellDiscovery
{
    public static ShellSnapshot Capture()
    {
        var progman = NativeMethods.FindWindow("Progman", null);
        var attempts = new List<string>();
        if (progman != IntPtr.Zero)
        {
            foreach (var (w, l, label) in new[] { (IntPtr.Zero, IntPtr.Zero, "wParam=0,lParam=0"), (new IntPtr(0xD), new IntPtr(1), "wParam=0xD,lParam=1") })
            {
                NativeMethods.SetLastError(0);
                var ok = NativeMethods.SendMessageTimeout(progman, 0x052C, w, l, 0x0002 | 0x0001, 1200, out var result);
                attempts.Add($"SendMessageTimeout(Progman,0x052C,{label}) return={ok} result={result} lastError={System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
            }
        }
        var top = new List<IntPtr>();
        NativeMethods.EnumWindows((h, _) => { top.Add(h); return true; }, IntPtr.Zero);
        var all = new List<IntPtr>(top);
        foreach (var h in top) NativeMethods.EnumChildWindows(h, (child, _) => { all.Add(child); return true; }, IntPtr.Zero);
        var records = all.Distinct().Select(Describe).ToList();
        // Explorer folder windows also contain SHELLDLL_DefView. Select only the
        // DefView whose parent chain reaches this session's Progman.
        var def = records
            .Where(x => x.ClassName == "SHELLDLL_DefView")
            .Where(x => IsDescendantOf(x, progman, records))
            .OrderByDescending(x => x.Parent == progman)
            .FirstOrDefault();
        var workers = records.Where(x => x.ClassName == "WorkerW").ToList();
        var (selected, reason) = SelectWorker(progman, records, def, workers);
        var selectedWindow = workers.FirstOrDefault(x => $"0x{x.Hwnd.ToInt64():X}" == selected);
        return new(DateTimeOffset.Now, progman, progman == IntPtr.Zero ? null : Describe(progman), def?.Hwnd ?? IntPtr.Zero, def, workers, records, attempts, selected, reason, selectedWindow is null ? "No WorkerW candidate could be tied to the raised-desktop Progman child or the icon-host sibling order. No arbitrary WorkerW was selected." : null);
    }

    private static bool IsDescendantOf(WindowRecord window, IntPtr ancestor, IReadOnlyList<WindowRecord> records)
    {
        if (ancestor == IntPtr.Zero) return false;
        var byHandle = records.ToDictionary(x => x.Hwnd, x => x);
        var parent = window.Parent;
        var visited = new HashSet<IntPtr>();
        while (parent != IntPtr.Zero && visited.Add(parent))
        {
            if (parent == ancestor) return true;
            if (!byHandle.TryGetValue(parent, out var parentRecord)) return false;
            parent = parentRecord.Parent;
        }
        return false;
    }

    public static IntPtr SelectWorkerHandle()
    {
        var snapshot = Capture();
        var target = snapshot.WorkerWindows.FirstOrDefault(w => $"0x{w.Hwnd.ToInt64():X}" == snapshot.SelectedWorkerW);
        return target?.Hwnd ?? IntPtr.Zero;
    }

    private static (string? Hwnd, string? Reason) SelectWorker(IntPtr progman, List<WindowRecord> all, WindowRecord? def, List<WindowRecord> workers)
    {
        if (def is null) return (null, null);

        // Raised-desktop layouts place the wallpaper WorkerW directly under Progman.
        // Prefer the full-surface child instead of an unrelated top-level WorkerW.
        if (progman != IntPtr.Zero && Win32.HasExtendedStyle(progman, 0x00200000L)) // WS_EX_NOREDIRECTIONBITMAP
        {
            var raisedWorker = workers
                .Where(w => w.Parent == progman && w.Bounds is { Width: > 0, Height: > 0 })
                .OrderByDescending(w => (long)w.Bounds!.Width * w.Bounds.Height)
                .FirstOrDefault();
            if (raisedWorker is not null)
                return ($"0x{raisedWorker.Hwnd.ToInt64():X}", "Largest visible WorkerW child of raised-desktop Progman.");
        }

        // Classic layouts put the icon host and wallpaper WorkerW among top-level siblings.
        // Walk from the DefView root, not from DefView itself (which may be nested under CtrlNotifySink).
        var iconRoot = NativeMethods.GetAncestor(def.Hwnd, 2); // GA_ROOT
        var sibling = iconRoot == IntPtr.Zero ? IntPtr.Zero : NativeMethods.GetWindow(iconRoot, NativeMethods.GW_HWNDNEXT);
        while (sibling != IntPtr.Zero)
        {
            if (Win32.ClassName(sibling) == "WorkerW")
            {
                var candidate = workers.FirstOrDefault(w => w.Hwnd == sibling);
                if (candidate is not null && candidate.Bounds is { Width: > 0, Height: > 0 })
                    return ($"0x{sibling.ToInt64():X}", "First visible top-level WorkerW following the desktop icon host root.");
            }
            sibling = NativeMethods.GetWindow(sibling, NativeMethods.GW_HWNDNEXT);
        }
        return (null, null);
    }

    private static WindowRecord Describe(IntPtr hwnd)
    {
        var parent = Win32.ParentWindow(hwnd);
        var owner = Win32.OwnerWindow(hwnd);
        var bounds = NativeMethods.GetWindowRect(hwnd, out var r) ? Win32.Bounds(r) : null;
        return new(hwnd, Win32.ClassName(hwnd), Win32.Title(hwnd), parent, parent == IntPtr.Zero ? "" : Win32.ClassName(parent), owner, owner == IntPtr.Zero ? "" : Win32.ClassName(owner), NativeMethods.GetWindowLongPtrW(hwnd, NativeMethods.GWL_STYLE).ToInt64(), NativeMethods.GetWindowLongPtrW(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64(), bounds);
    }
}
