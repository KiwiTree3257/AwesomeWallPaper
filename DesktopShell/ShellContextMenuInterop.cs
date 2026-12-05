using System.Runtime.InteropServices;

namespace DesktopShell;

/// <summary>Shows the real Desktop Shell context menu for one or more filesystem items.</summary>
public static class ShellContextMenuInterop
{
    private static readonly Guid ContextMenuIid = new("000214E4-0000-0000-C000-000000000046");
    private static IContextMenu2? _activeMenu2;
    private static IContextMenu3? _activeMenu3;

    public static void Show(nint owner, IReadOnlyList<DesktopShellItem> items, int screenX, int screenY, Action<string> report)
    {
        if (items.Count == 0) return;
        try
        {
            if (TryShow(owner, items, screenX, screenY, report)) return;
            report(items.Count == 1
                ? "The Shell context menu could not be created for the selected item."
                : $"The Shell could not create one context menu for all {items.Count} selected items. No single-item menu was substituted.");
        }
        catch (Exception ex)
        {
            report($"Shell context menu failed for {items.Count} selected item(s): {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static bool TryShow(nint owner, IReadOnlyList<DesktopShellItem> items, int screenX, int screenY, Action<string> report)
    {
        if (items.Any(item => item.RelativePidl == 0)) throw new ObjectDisposedException(nameof(DesktopShellItem));
        DesktopShellNamespace.IShellFolderNative? parentFolder = null;
        nint menuHandle = 0;
        IContextMenu? contextMenu = null;
        try
        {
            var hr = SHGetDesktopFolder(out parentFolder);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            if (parentFolder is null) throw new InvalidOperationException("SHGetDesktopFolder returned no Desktop Shell folder.");
            var childPidls = items.Select(item => item.RelativePidl).ToArray();

            var iid = ContextMenuIid;
            var getMenuHr = parentFolder.GetUIObjectOf(owner, (uint)childPidls.Length, childPidls, ref iid, 0, out var menuPointer);
            if (getMenuHr < 0 || menuPointer == 0)
            {
                report($"Desktop IShellFolder.GetUIObjectOf(IContextMenu) failed for {items.Count} selected item(s): HRESULT=0x{getMenuHr:X8}.");
                return false;
            }
            try { contextMenu = (IContextMenu)Marshal.GetTypedObjectForIUnknown(menuPointer, typeof(IContextMenu)); }
            finally { Marshal.Release(menuPointer); }

            menuHandle = CreatePopupMenu();
            if (menuHandle == 0) throw new InvalidOperationException($"CreatePopupMenu failed: {Marshal.GetLastWin32Error()}.");
            const uint firstCommand = 1, lastCommand = 0x7FFF, cmfNormal = 0;
            var queryHr = contextMenu.QueryContextMenu(menuHandle, 0, firstCommand, lastCommand, cmfNormal);
            if (queryHr < 0) Marshal.ThrowExceptionForHR(queryHr);

            _activeMenu2 = contextMenu as IContextMenu2;
            _activeMenu3 = contextMenu as IContextMenu3;
            var foregroundRoot = GetAncestor(owner, 2); // GA_ROOT: the overlay is a child of Progman.
            SetForegroundWindow(foregroundRoot == 0 ? owner : foregroundRoot);

            if (items.Count > 1)
            {
                var multiCommand = TrackPopupMenuEx(menuHandle, 0x0102, screenX, screenY, owner, 0);
                if (multiCommand != 0)
                {
                    var info = new CMINVOKECOMMANDINFO
                    {
                        cbSize = (uint)Marshal.SizeOf<CMINVOKECOMMANDINFO>(),
                        hwnd = owner,
                        lpVerb = new nint(multiCommand - firstCommand),
                        nShow = 1
                    };
                    var invokeHr = contextMenu.InvokeCommand(ref info);
                    report($"Native Desktop Shell multi-item menu verb invoked: commandId={multiCommand}, offset={multiCommand - firstCommand}, selectedItems={items.Count}, HRESULT=0x{invokeHr:X8}.");
                }
                else report($"Native Desktop Shell multi-item context menu dismissed: selectedItems={items.Count}.");
                PostMessage(owner, 0, 0, 0);
                return true;
            }

            var compactMenu = CreatePopupMenu();
            if (compactMenu == 0) throw new InvalidOperationException($"CreatePopupMenu(compact) failed: {Marshal.GetLastWin32Error()}.");
            try
            {
                AddFrequentVerbs(contextMenu, menuHandle, compactMenu, firstCommand);
                AppendMenu(compactMenu, 0x0800, 0, null); // MF_SEPARATOR
                const uint moreOptions = 0xF000;
                AppendMenu(compactMenu, 0, moreOptions, "추가 옵션 표시");

                var command = TrackPopupMenuEx(compactMenu, 0x0102, screenX, screenY, owner, 0); // TPM_RETURNCMD | TPM_RIGHTBUTTON
                var expanded = false;
                if (command == moreOptions)
                {
                    expanded = true;
                    command = TrackPopupMenuEx(menuHandle, 0x0102, screenX, screenY, owner, 0);
                }
                if (command != 0)
                {
                    var info = new CMINVOKECOMMANDINFO
                    {
                        cbSize = (uint)Marshal.SizeOf<CMINVOKECOMMANDINFO>(),
                        hwnd = owner,
                        lpVerb = new nint(command - firstCommand),
                        nShow = 1
                    };
                    var invokeHr = contextMenu.InvokeCommand(ref info);
                    report($"Native Shell single-item menu verb invoked: commandId={command}, offset={command - firstCommand}, menu={(expanded ? "expanded" : "compact")}, HRESULT=0x{invokeHr:X8}.");
                }
                else report($"Native Shell single-item context menu dismissed: menu={(expanded ? "expanded" : "compact")}.");
                PostMessage(owner, 0, 0, 0);
                return true;
            }
            finally { DestroyMenu(compactMenu); }
        }
        finally
        {
            _activeMenu2 = null;
            _activeMenu3 = null;
            if (menuHandle != 0) DestroyMenu(menuHandle);
            if (contextMenu is not null && Marshal.IsComObject(contextMenu)) Marshal.ReleaseComObject(contextMenu);
            if (parentFolder is not null && Marshal.IsComObject(parentFolder)) Marshal.ReleaseComObject(parentFolder);
        }
    }

    private static void AddFrequentVerbs(IContextMenu contextMenu, nint fullMenu, nint compactMenu, uint firstCommand)
    {
        var preferred = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "open", "cut", "copy", "delete", "rename", "properties" };
        var count = GetMenuItemCount(fullMenu);
        for (var i = 0; i < count; i++)
        {
            var id = GetMenuItemID(fullMenu, i);
            if (id < firstCommand || id == uint.MaxValue) continue;
            var verbBuffer = Marshal.AllocHGlobal(512 * sizeof(char));
            try
            {
                var hr = contextMenu.GetCommandString((nuint)(id - firstCommand), 4, 0, verbBuffer, 512); // GCS_VERBW
                if (hr < 0) continue;
                var verb = Marshal.PtrToStringUni(verbBuffer);
                if (string.IsNullOrWhiteSpace(verb) || !preferred.Contains(verb)) continue;
                var length = GetMenuString(fullMenu, (uint)i, null, 0, 0x0400); // MF_BYPOSITION
                var label = new System.Text.StringBuilder(Math.Max(length + 1, 2));
                GetMenuString(fullMenu, (uint)i, label, label.Capacity, 0x0400);
                if (label.Length > 0) AppendMenu(compactMenu, 0, id, label.ToString());
            }
            finally { Marshal.FreeHGlobal(verbBuffer); }
        }
    }

    public static bool HandleMenuMessage(uint message, nint wParam, nint lParam, out nint result)
    {
        result = 0;
        if (_activeMenu3 is not null)
        {
            var hr = _activeMenu3.HandleMenuMsg2(message, wParam, lParam, out result);
            return hr >= 0;
        }
        if (_activeMenu2 is not null) return _activeMenu2.HandleMenuMsg(message, wParam, lParam) >= 0;
        return false;
    }

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(nint menu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFO info);
        [PreserveSig] int GetCommandString(nuint command, uint type, nint reserved, nint name, uint maxName);
    }

    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2 : IContextMenu
    {
        [PreserveSig] new int QueryContextMenu(nint menu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
        [PreserveSig] new int InvokeCommand(ref CMINVOKECOMMANDINFO info);
        [PreserveSig] new int GetCommandString(nuint command, uint type, nint reserved, nint name, uint maxName);
        [PreserveSig] int HandleMenuMsg(uint message, nint wParam, nint lParam);
    }

    [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3 : IContextMenu2
    {
        [PreserveSig] new int QueryContextMenu(nint menu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
        [PreserveSig] new int InvokeCommand(ref CMINVOKECOMMANDINFO info);
        [PreserveSig] new int GetCommandString(nuint command, uint type, nint reserved, nint name, uint maxName);
        [PreserveSig] new int HandleMenuMsg(uint message, nint wParam, nint lParam);
        [PreserveSig] int HandleMenuMsg2(uint message, nint wParam, nint lParam, out nint result);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CMINVOKECOMMANDINFO
    {
        public uint cbSize, fMask;
        public nint hwnd, lpVerb, lpParameters, lpDirectory;
        public int nShow;
        public uint dwHotKey;
        public nint hIcon;
    }

    [DllImport("shell32.dll")] private static extern int SHGetDesktopFolder(out DesktopShellNamespace.IShellFolderNative desktopFolder);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool AppendMenu(nint menu, uint flags, uint idNewItem, string? newItem);
    [DllImport("user32.dll", SetLastError = true)] private static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint GetMenuItemID(nint menu, int position);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern int GetMenuString(nint menu, uint item, System.Text.StringBuilder? text, int maxCount, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint owner, nint parameters);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(nint hwnd, uint message, nint wParam, nint lParam);
}
