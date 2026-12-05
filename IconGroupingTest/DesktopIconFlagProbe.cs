using System.Runtime.InteropServices;

namespace IconGroupingTest;

/// <summary>Reads and temporarily changes only the desktop folder-view NOICONS flag.</summary>
internal static class DesktopIconFlagProbe
{
    private const uint FWF_NOICONS = 0x00001000;
    private const uint FVO_CUSTOMPOSITION = 0x00000002;
    private const uint SVGIO_ALLVIEW = 0x00000002;
    private const uint SVSI_POSITIONITEM = 0x80000000;
    private const uint SVSI_NOTAKEFOCUS = 0x10000000;
    private static readonly Guid SidTopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid IidShellBrowser = new("000214E2-0000-0000-C000-000000000046");

    internal sealed record ItemPosition(IntPtr Pidl, ShellPoint Position);
    internal sealed record ViewState(IntPtr Progman, IntPtr ShellWindow, uint FolderFlags, uint ViewOptions, int ItemCount, IReadOnlyList<ItemPosition> Positions);

    internal static ViewState Inspect()
    {
        using var view = DesktopShellView.Open();
        var state = Capture(view);
        FreePositions(state.Positions);
        return state with { Positions = [] };
    }

    internal static Session Hide()
    {
        var view = DesktopShellView.Open();
        ViewState? original = null;
        var mutationStarted = false;
        try
        {
            original = Capture(view);
            if ((original.FolderFlags & FWF_NOICONS) != 0)
                throw new InvalidOperationException("Explorer already reports FWF_NOICONS. The probe will not change this pre-existing hidden-icon state.");

            var customPositionChanged = (original.ViewOptions & FVO_CUSTOMPOSITION) == 0;
            if (customPositionChanged)
            {
                Check(view.Options.SetFolderViewOptions(FVO_CUSTOMPOSITION, original.ViewOptions | FVO_CUSTOMPOSITION), "IFolderViewOptions.SetFolderViewOptions(enable FVO_CUSTOMPOSITION)");
                mutationStarted = true;
                var optionsAfter = ReadOptions(view.Options);
                if ((optionsAfter & FVO_CUSTOMPOSITION) == 0)
                    throw new InvalidOperationException($"FVO_CUSTOMPOSITION read-back failed. Before=0x{original.ViewOptions:X}, after=0x{optionsAfter:X}.");
            }

            mutationStarted = true;
            Check(view.Folder.SetCurrentFolderFlags(FWF_NOICONS, original.FolderFlags | FWF_NOICONS), "IFolderView2.SetCurrentFolderFlags(FWF_NOICONS)");
            var flagsAfter = ReadFlags(view.Folder);
            if ((flagsAfter & FWF_NOICONS) == 0)
                throw new InvalidOperationException($"FWF_NOICONS read-back failed. Before=0x{original.FolderFlags:X}, after=0x{flagsAfter:X}.");

            return new Session(original, customPositionChanged);
        }
        catch (Exception ex)
        {
            if (original is not null && mutationStarted)
            {
                try
                {
                    TryRestore(view, original, restoreViewOptions: true);
                    var flags = ReadFlags(view.Folder);
                    var options = ReadOptions(view.Options);
                    if ((flags & FWF_NOICONS) != (original.FolderFlags & FWF_NOICONS) ||
                        (options & FVO_CUSTOMPOSITION) != (original.ViewOptions & FVO_CUSTOMPOSITION))
                        throw new InvalidOperationException("Rollback read-back did not match the captured desktop flags/options.");
                }
                catch (Exception rollbackError)
                {
                    throw new InvalidOperationException($"Hide failed: {ex.Message} Rollback also failed: {rollbackError.Message}", ex);
                }
            }
            if (original is not null) FreePositions(original.Positions);
            throw;
        }
        finally
        {
            // The session stores only the original values and PIDLs; COM objects are reacquired for restore.
            view.Dispose();
        }
    }

    private static ViewState Capture(DesktopShellView view)
    {
        var flags = ReadFlags(view.Folder);
        var options = ReadOptions(view.Options);
        Check(view.Folder.ItemCount(SVGIO_ALLVIEW, out var count), "IFolderView.ItemCount(ALLVIEW)");
        var positions = new List<ItemPosition>(Math.Max(0, count));
        try
        {
            for (var i = 0; i < count; i++)
            {
                Check(view.Folder.Item(i, out var pidl), $"IFolderView.Item({i})");
                if (pidl == IntPtr.Zero) throw new InvalidOperationException($"IFolderView.Item({i}) returned a null PIDL.");
                try
                {
                    Check(view.Folder.GetItemPosition(pidl, out var point), $"IFolderView.GetItemPosition({i})");
                    positions.Add(new ItemPosition(ClonePidl(pidl), new ShellPoint(point.X, point.Y)));
                }
                finally { Marshal.FreeCoTaskMem(pidl); }
            }
        }
        catch
        {
            FreePositions(positions);
            throw;
        }
        return new ViewState(view.Progman, view.ShellWindow, flags, options, count, positions);
    }

    private static IntPtr ClonePidl(IntPtr pidl)
    {
        var bytes = 0;
        var cursor = pidl;
        while (true)
        {
            var size = (ushort)Marshal.ReadInt16(cursor);
            bytes += size;
            if (size == 0) { bytes += sizeof(ushort); break; }
            cursor = IntPtr.Add(cursor, size);
            if (bytes > 1024 * 1024) throw new InvalidOperationException("Desktop PIDL exceeded the safety limit.");
        }
        var clone = Marshal.AllocCoTaskMem(bytes);
        for (var i = 0; i < bytes; i++) Marshal.WriteByte(clone, i, Marshal.ReadByte(pidl, i));
        return clone;
    }

    private static uint ReadFlags(IFolderView2Native folder)
    {
        Check(folder.GetCurrentFolderFlags(out var flags), "IFolderView2.GetCurrentFolderFlags");
        return flags;
    }

    private static uint ReadOptions(IFolderViewOptionsNative options)
    {
        Check(options.GetFolderViewOptions(out var flags), "IFolderViewOptions.GetFolderViewOptions");
        return flags;
    }

    private static void TryRestore(DesktopShellView view, ViewState original, bool restoreViewOptions)
    {
        try { view.Folder.SetCurrentFolderFlags(FWF_NOICONS, original.FolderFlags); } catch { }
        try { RestorePositions(view.Folder, original.Positions); } catch { }
        if (restoreViewOptions)
            try { view.Options.SetFolderViewOptions(FVO_CUSTOMPOSITION, original.ViewOptions); } catch { }
    }

    private static void RestorePositions(IFolderView2Native folder, IReadOnlyList<ItemPosition> positions)
    {
        if (positions.Count == 0) return;
        var pidls = positions.Select(p => p.Pidl).ToArray();
        var points = positions.Select(p => new NativePoint(p.Position.X, p.Position.Y)).ToArray();
        Check(folder.SelectAndPositionItems((uint)pidls.Length, pidls, points, SVSI_POSITIONITEM | SVSI_NOTAKEFOCUS), "IFolderView.SelectAndPositionItems(restore desktop icon positions)");
    }

    private static void FreePositions(IEnumerable<ItemPosition> positions)
    {
        foreach (var item in positions) if (item.Pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(item.Pidl);
    }

    private static void Check(int hr, string operation)
    {
        if (hr == unchecked((int)0x80004001))
            throw new NotSupportedException($"{operation} returned E_NOTIMPL. Explorer exposes the read interface but does not implement this setting change for the current desktop view; FWF_NOICONS was not applied.");
        if (hr < 0) Marshal.ThrowExceptionForHR(hr, new IntPtr(-1));
    }

    internal sealed class Session : IDisposable
    {
        private readonly ViewState _original;
        private readonly bool _restoreViewOptions;
        private bool _restored;

        internal Session(ViewState original, bool restoreViewOptions)
        {
            _original = original;
            _restoreViewOptions = restoreViewOptions;
        }

        internal string Restore()
        {
            if (_restored) return "Desktop icon flags were already restored.";
            using var view = DesktopShellView.Open();
            Check(view.Folder.SetCurrentFolderFlags(FWF_NOICONS, _original.FolderFlags), "IFolderView2.SetCurrentFolderFlags(restore original FWF_NOICONS bit)");
            RestorePositions(view.Folder, _original.Positions);
            if (_restoreViewOptions)
                Check(view.Options.SetFolderViewOptions(FVO_CUSTOMPOSITION, _original.ViewOptions), "IFolderViewOptions.SetFolderViewOptions(restore original FVO_CUSTOMPOSITION bit)");

            var flagsAfter = ReadFlags(view.Folder);
            var optionsAfter = ReadOptions(view.Options);
            var noIconsRestored = (flagsAfter & FWF_NOICONS) == (_original.FolderFlags & FWF_NOICONS);
            var customPositionRestored = (optionsAfter & FVO_CUSTOMPOSITION) == (_original.ViewOptions & FVO_CUSTOMPOSITION);
            if (!noIconsRestored || !customPositionRestored)
                throw new InvalidOperationException($"Restore verification failed. Original flags/options=0x{_original.FolderFlags:X}/0x{_original.ViewOptions:X}; current=0x{flagsAfter:X}/0x{optionsAfter:X}.");

            _restored = true;
            FreePositions(_original.Positions);
            return $"Desktop icon flags restored and verified. FWF_NOICONS=0, FVO_CUSTOMPOSITION={(customPositionRestored ? "restored" : "mismatch")}, saved icon positions={_original.Positions.Count}.";
        }

        public void Dispose()
        {
            if (_restored) return;
            try { Restore(); }
            catch
            {
                // Keep the PIDL snapshot allocated while the process remains alive so the caller can retry.
            }
        }
    }

    private sealed class DesktopShellView : IDisposable
    {
        public IFolderView2Native Folder { get; }
        public IFolderViewOptionsNative Options { get; }
        public IntPtr Progman { get; }
        public IntPtr ShellWindow { get; }

        private DesktopShellView(IFolderView2Native folder, IFolderViewOptionsNative options, IntPtr progman, IntPtr shellWindow)
        {
            Folder = folder; Options = options; Progman = progman; ShellWindow = shellWindow;
        }

        public static DesktopShellView Open()
        {
            var progman = FindWindow("Progman", null);
            if (progman == IntPtr.Zero) throw new InvalidOperationException("Progman was not found.");
            var shellType = Type.GetTypeFromProgID("Shell.Application") ?? throw new InvalidOperationException("Shell.Application COM class is unavailable.");
            dynamic shell = Activator.CreateInstance(shellType) ?? throw new InvalidOperationException("Could not create Shell.Application.");
            dynamic windows = shell.Windows();
            object location = Type.Missing;
            object root = Type.Missing;
            int shellHwnd;
            object desktopDispatch = windows.FindWindowSW(ref location, ref root, 8, out shellHwnd, 1);
            if (desktopDispatch is null) throw new InvalidOperationException("IShellWindows.FindWindowSW(SWC_DESKTOP) returned no dispatch.");
            if (new IntPtr(shellHwnd) != progman)
                throw new InvalidOperationException($"Shell desktop window mismatch: FindWindowSW=0x{shellHwnd:X}, Progman=0x{progman:X}. No flags were changed.");

            var serviceProvider = (IServiceProviderNative)desktopDispatch;
            var sid = SidTopLevelBrowser;
            var iid = IidShellBrowser;
            Check(serviceProvider.QueryService(ref sid, ref iid, out var browser), "IServiceProvider.QueryService(SID_STopLevelBrowser, IID_IShellBrowser)");
            Check(browser.QueryActiveShellView(out var shellViewObject), "IShellBrowser.QueryActiveShellView");
            var folder = (IFolderView2Native)shellViewObject;
            var options = (IFolderViewOptionsNative)shellViewObject;
            return new DesktopShellView(folder, options, progman, new IntPtr(shellHwnd));
        }

        public void Dispose() { }
    }

    [StructLayout(LayoutKind.Sequential)] internal struct ShellPoint { public int X, Y; public ShellPoint(int x, int y) { X = x; Y = y; } }
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; public NativePoint(int x, int y) { X = x; Y = y; } }
    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid FormatId; public uint PropertyId; }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProviderNative
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid iid, out IShellBrowserNative browser);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowserNative
    {
        [PreserveSig] int GetWindow(out IntPtr hwnd);
        [PreserveSig] int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool enterMode);
        [PreserveSig] int InsertMenusSB(IntPtr sharedMenu, IntPtr menuWidths);
        [PreserveSig] int SetMenuSB(IntPtr sharedMenu, IntPtr oleMenu, IntPtr activeObject);
        [PreserveSig] int RemoveMenusSB(IntPtr sharedMenu);
        [PreserveSig] int SetStatusTextSB([MarshalAs(UnmanagedType.LPWStr)] string text);
        [PreserveSig] int EnableModelessSB([MarshalAs(UnmanagedType.Bool)] bool enable);
        [PreserveSig] int TranslateAcceleratorSB(IntPtr message, ushort commandId);
        [PreserveSig] int BrowseObject(IntPtr pidl, uint flags);
        [PreserveSig] int GetViewStateStream(uint mode, out IntPtr stream);
        [PreserveSig] int GetControlWindow(uint id, out IntPtr hwnd);
        [PreserveSig] int SendControlMsg(uint id, uint message, IntPtr wParam, IntPtr lParam, out IntPtr result);
        [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.Interface)] out object shellView);
        [PreserveSig] int OnViewWindowActive(IntPtr shellView);
        [PreserveSig] int SetToolbarItems(IntPtr buttons, uint count, uint flags);
    }

    [ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderViewNative
    {
        [PreserveSig] int GetCurrentViewMode(out uint mode);
        [PreserveSig] int SetCurrentViewMode(uint mode);
        [PreserveSig] int GetFolder(ref Guid iid, out IntPtr folder);
        [PreserveSig] int Item(int index, out IntPtr pidl);
        [PreserveSig] int ItemCount(uint flags, out int count);
        [PreserveSig] int Items(uint flags, ref Guid iid, out IntPtr items);
        [PreserveSig] int GetSelectionMarkedItem(out int index);
        [PreserveSig] int GetFocusedItem(out int index);
        [PreserveSig] int GetItemPosition(IntPtr pidl, out NativePoint point);
        [PreserveSig] int GetSpacing(out NativePoint point);
        [PreserveSig] int GetDefaultSpacing(out NativePoint point);
        [PreserveSig] int GetAutoArrange();
        [PreserveSig] int SelectItem(int index, uint flags);
        [PreserveSig] int SelectAndPositionItems(uint count, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IntPtr[] pidls, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] NativePoint[] points, uint flags);
    }

    // Keep the inherited IFolderView slots explicitly flattened here. Some COM
    // interop runtimes do not preserve the expected native vtable layout when
    // a ComImport interface is modeled through managed interface inheritance.
    [ComImport, Guid("1AF3A467-214F-4298-908E-06B03E0B39F9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView2Native
    {
        [PreserveSig] int GetCurrentViewMode(out uint mode);
        [PreserveSig] int SetCurrentViewMode(uint mode);
        [PreserveSig] int GetFolder(ref Guid iid, out IntPtr folder);
        [PreserveSig] int Item(int index, out IntPtr pidl);
        [PreserveSig] int ItemCount(uint flags, out int count);
        [PreserveSig] int Items(uint flags, ref Guid iid, out IntPtr items);
        [PreserveSig] int GetSelectionMarkedItem(out int index);
        [PreserveSig] int GetFocusedItem(out int index);
        [PreserveSig] int GetItemPosition(IntPtr pidl, out NativePoint point);
        [PreserveSig] int GetSpacing(out NativePoint point);
        [PreserveSig] int GetDefaultSpacing(out NativePoint point);
        [PreserveSig] int GetAutoArrange();
        [PreserveSig] int SelectItem(int index, uint flags);
        [PreserveSig] int SelectAndPositionItems(uint count, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IntPtr[] pidls, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] NativePoint[] points, uint flags);
        [PreserveSig] int SetGroupBy(ref PropertyKey key, int ascending);
        [PreserveSig] int GetGroupBy(out PropertyKey key, out int ascending);
        [PreserveSig] int SetViewProperty(IntPtr pidl, ref PropertyKey key, IntPtr value);
        [PreserveSig] int GetViewProperty(IntPtr pidl, ref PropertyKey key, IntPtr value);
        [PreserveSig] int SetTileViewProperties(IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string properties);
        [PreserveSig] int SetExtendedTileViewProperties(IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string properties);
        [PreserveSig] int SetText(uint type, [MarshalAs(UnmanagedType.LPWStr)] string? text);
        [PreserveSig] int SetCurrentFolderFlags(uint mask, uint flags);
        [PreserveSig] int GetCurrentFolderFlags(out uint flags);
    }

    [ComImport, Guid("3CC974D2-B302-4D36-AD3E-06D93F695D3F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderViewOptionsNative
    {
        [PreserveSig] int SetFolderViewOptions(uint mask, uint flags);
        [PreserveSig] int GetFolderViewOptions(out uint flags);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string className, string? windowName);
}
