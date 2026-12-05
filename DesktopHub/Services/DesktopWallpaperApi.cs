using System.Runtime.InteropServices;
using System.IO;

namespace DesktopHub.Services;

/// <summary>Small IDesktopWallpaper projection. SetWallpaper is the first IUnknown method.</summary>
public sealed class DesktopWallpaperApi : IDisposable
{
    private static readonly Guid ClassId = new("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD");
    private IDesktopWallpaper? _wallpaper;

    public DesktopWallpaperApi()
    {
        var type = Type.GetTypeFromCLSID(ClassId, throwOnError: true)!;
        _wallpaper = (IDesktopWallpaper)Activator.CreateInstance(type)!;
    }

    public void SetAllMonitors(string imagePath)
    {
        if (!File.Exists(imagePath)) throw new FileNotFoundException("배경 이미지 파일을 찾을 수 없습니다.", imagePath);
        Marshal.ThrowExceptionForHR(_wallpaper!.SetWallpaper(null, Path.GetFullPath(imagePath)));
    }

    public void Dispose()
    {
        if (_wallpaper is not null && Marshal.IsComObject(_wallpaper)) Marshal.FinalReleaseComObject(_wallpaper);
        _wallpaper = null;
    }

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        [PreserveSig]
        int SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorID,
                         [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
    }
}
