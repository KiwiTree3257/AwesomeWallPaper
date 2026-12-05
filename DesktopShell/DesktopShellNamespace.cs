using System.Runtime.InteropServices;

namespace DesktopShell;

public sealed class DesktopShellItem : IDisposable
{
    internal DesktopShellItem(string name, string path, nint absolutePidl, nint relativePidl)
    {
        Name = name;
        Path = path;
        AbsolutePidl = absolutePidl;
        RelativePidl = relativePidl;
    }

    public string Name { get; }
    public string Path { get; }
    internal nint AbsolutePidl { get; private set; }
    internal nint RelativePidl { get; private set; }

    public override string ToString() => $"{Name} - {Path}";

    public void Dispose()
    {
        if (AbsolutePidl != 0)
        {
            DesktopShellNamespace.CoTaskMemFree(AbsolutePidl);
            AbsolutePidl = 0;
        }
        if (RelativePidl != 0)
        {
            DesktopShellNamespace.CoTaskMemFree(RelativePidl);
            RelativePidl = 0;
        }
    }
}

public static class DesktopShellNamespace
{
    private const uint ShellFoldersAndFiles = 0x20 | 0x40;
    private const uint SigdnNormalDisplay = 0;
    private const uint SigdnFileSystemPath = 0x80058000;
    private const uint ShgfiIcon = 0x00000100;
    private const uint ShgfiLargeIcon = 0;
    private const uint ShgfiPidl = 0x00000008;

    public static List<DesktopShellItem> EnumerateItems()
    {
        var items = new List<DesktopShellItem>();
        nint desktopPidl = 0;
        nint childPidl = 0;
        nint absolutePidl = 0;
        IShellFolderNative? desktopFolder = null;
        IEnumIDListNative? enumerator = null;
        try
        {
            var hr = SHGetDesktopFolder(out desktopFolder);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            if (desktopFolder is null) throw new InvalidOperationException("SHGetDesktopFolder returned no Desktop Shell folder.");

            hr = SHGetSpecialFolderLocation(0, 0, out desktopPidl);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            if (desktopPidl == 0) throw new InvalidOperationException("SHGetSpecialFolderLocation returned a null Desktop PIDL.");

            hr = desktopFolder.EnumObjects(0, ShellFoldersAndFiles, out enumerator);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            if (enumerator is null) throw new InvalidOperationException("The Desktop Shell folder returned no item enumerator.");

            while (true)
            {
                hr = enumerator.Next(1, out childPidl, out var fetched);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                if (fetched == 0) break;
                if (childPidl == 0) throw new InvalidOperationException("The Desktop Shell enumerator returned a null child PIDL.");

                absolutePidl = ILCombine(desktopPidl, childPidl);
                if (absolutePidl == 0) throw new InvalidOperationException("ILCombine could not create an absolute Desktop item PIDL.");

                var name = GetRequiredName(absolutePidl, SigdnNormalDisplay);
                var path = TryGetFileSystemPath(absolutePidl);
                if (path is null)
                {
                    CoTaskMemFree(absolutePidl);
                    CoTaskMemFree(childPidl);
                    absolutePidl = 0;
                    childPidl = 0;
                    continue;
                }

                items.Add(new DesktopShellItem(name, path, absolutePidl, childPidl));
                absolutePidl = 0;
                childPidl = 0;
            }

            items.Sort((left, right) => StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name));
            return items;
        }
        catch
        {
            foreach (var item in items) item.Dispose();
            throw;
        }
        finally
        {
            if (absolutePidl != 0) CoTaskMemFree(absolutePidl);
            if (childPidl != 0) CoTaskMemFree(childPidl);
            if (desktopPidl != 0) CoTaskMemFree(desktopPidl);
            if (enumerator is not null && Marshal.IsComObject(enumerator)) Marshal.ReleaseComObject(enumerator);
            if (desktopFolder is not null && Marshal.IsComObject(desktopFolder)) Marshal.ReleaseComObject(desktopFolder);
        }
    }

    public static int GetFileSystemItemCount()
    {
        var items = EnumerateItems();
        try { return items.Count; }
        finally
        {
            foreach (var item in items) item.Dispose();
        }
    }

    public static bool TryGetIcon(DesktopShellItem item, out nint icon)
    {
        ObjectDisposedException.ThrowIf(item.AbsolutePidl == 0, item);
        var result = SHGetFileInfo(item.AbsolutePidl, 0, out var info, (uint)Marshal.SizeOf<SHFILEINFO>(),
            ShgfiPidl | ShgfiIcon | ShgfiLargeIcon);
        if (result == 0 || info.Icon == 0)
        {
            if (info.Icon != 0) DestroyIcon(info.Icon);
            icon = 0;
            return false;
        }
        icon = info.Icon;
        return true;
    }

    public static void DestroyIcon(nint icon)
    {
        if (icon != 0) NativeDestroyIcon(icon);
    }

    private static string GetRequiredName(nint pidl, uint nameType)
    {
        var hr = SHGetNameFromIDList(pidl, nameType, out var namePointer);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        if (namePointer == 0) throw new InvalidOperationException("SHGetNameFromIDList returned a null name.");
        try
        {
            return Marshal.PtrToStringUni(namePointer)
                ?? throw new InvalidOperationException("SHGetNameFromIDList returned an empty name.");
        }
        finally { CoTaskMemFree(namePointer); }
    }

    private static string? TryGetFileSystemPath(nint pidl)
    {
        var hr = SHGetNameFromIDList(pidl, SigdnFileSystemPath, out var pathPointer);
        if (hr < 0 || pathPointer == 0)
        {
            if (pathPointer != 0) CoTaskMemFree(pathPointer);
            return null;
        }
        try { return Marshal.PtrToStringUni(pathPointer); }
        finally { CoTaskMemFree(pathPointer); }
    }

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellFolderNative
    {
        [PreserveSig] int ParseDisplayName(nint hwnd, nint bindContext, [MarshalAs(UnmanagedType.LPWStr)] string name, nint eaten, nint pidl, nint attributes);
        [PreserveSig] int EnumObjects(nint hwnd, uint flags, out IEnumIDListNative? enumerator);
        [PreserveSig] int BindToObject(nint pidl, nint bindContext, ref Guid iid, out nint result);
        [PreserveSig] int BindToStorage(nint pidl, nint bindContext, ref Guid iid, out nint result);
        [PreserveSig] int CompareIDs(nint lParam, nint pidl1, nint pidl2);
        [PreserveSig] int CreateViewObject(nint hwnd, ref Guid iid, out nint result);
        [PreserveSig] int GetAttributesOf(uint count, nint pidls, ref uint attributes);
        [PreserveSig] int GetUIObjectOf(nint hwnd, uint count, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] nint[] pidls, ref Guid iid, nint reserved, out nint result);
        [PreserveSig] int GetDisplayNameOf(nint pidl, uint flags, nint name);
        [PreserveSig] int SetNameOf(nint hwnd, nint pidl, [MarshalAs(UnmanagedType.LPWStr)] string name, uint flags, out nint result);
    }

    [ComImport, Guid("000214F2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IEnumIDListNative
    {
        [PreserveSig] int Next(uint count, out nint item, out uint fetched);
        [PreserveSig] int Skip(uint count);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(out IEnumIDListNative enumerator);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public nint Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string? DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string? TypeName;
    }

    [DllImport("shell32.dll")] private static extern int SHGetDesktopFolder(out IShellFolderNative desktopFolder);
    [DllImport("shell32.dll", EntryPoint = "SHGetSpecialFolderLocation")] private static extern int SHGetSpecialFolderLocation(nint hwnd, int folder, out nint pidl);
    [DllImport("shell32.dll")] private static extern nint ILCombine(nint parent, nint child);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHGetNameFromIDList(nint pidl, uint nameType, out nint name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern nint SHGetFileInfo(nint path, uint fileAttributes, out SHFILEINFO info, uint fileInfoSize, uint flags);
    [DllImport("user32.dll", EntryPoint = "DestroyIcon")] private static extern bool NativeDestroyIcon(nint icon);
    [DllImport("ole32.dll")] internal static extern void CoTaskMemFree(nint memory);
}
