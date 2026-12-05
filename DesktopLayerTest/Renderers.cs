using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Controls;

namespace DesktopLayerTest;

internal interface ITestRenderer : IDisposable
{
    IntPtr Handle { get; }
    void Create(string label);
    object HandleSnapshot();
}
internal static class RendererFactory
{
    public static ITestRenderer Create(RendererKind kind) => kind switch
    {
        RendererKind.Wpf => new WpfRenderer(),
        RendererKind.Win32 => new NativeRenderer(),
        _ => throw new NotSupportedException("DirectComposition probe is not implemented in this build. This option records an explicit unsupported result; no DComp rendering success is inferred.")
    };
}

internal sealed class WpfRenderer : ITestRenderer
{
    private Window? _window;
    public IntPtr Handle => _window is null ? IntPtr.Zero : new WindowInteropHelper(_window).Handle;
    public void Create(string label)
    {
        var monitor = MonitorInfo.All().FirstOrDefault(x => x.Primary)?.Bounds ?? new(0, 0, 900, 600);
        _window = new Window { Title = "DesktopLayerTest WPF", Width = Math.Min(monitor.Width, 1000), Height = Math.Min(monitor.Height, 700), Left = monitor.X, Top = monitor.Y, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = false, Background = Brushes.DarkSlateBlue, Content = new Border { BorderBrush = Brushes.Lime, BorderThickness = new Thickness(5), Child = new StackPanel { Margin = new Thickness(36), Children = { new TextBlock { Text = label, FontSize = 36, Foreground = Brushes.White, FontWeight = FontWeights.Bold }, new TextBlock { Text = "WPF visual / resize or reparent to check rendering", Margin = new Thickness(0, 16, 0, 0), FontSize = 22, Foreground = Brushes.White }, new TextBlock { Text = DateTime.Now.ToString("HH:mm:ss"), Margin = new Thickness(0, 16, 0, 0), FontSize = 20, Foreground = Brushes.Yellow } } } } };
        _window.Show();
    }
    public object HandleSnapshot() => new { Handle, Parent = Win32.ParentWindow(Handle), Owner = Win32.OwnerWindow(Handle), ClassName = Win32.ClassName(Handle), Style = NativeMethods.GetWindowLongPtrW(Handle, NativeMethods.GWL_STYLE).ToInt64(), ExStyle = NativeMethods.GetWindowLongPtrW(Handle, NativeMethods.GWL_EXSTYLE).ToInt64(), Dpi = DiagnosticSnapshot.CaptureWindowDpi(Handle), Renderer = "WPF" };
    public void Dispose() { if (_window is { IsVisible: true }) _window.Close(); _window = null; }
}

internal sealed class NativeRenderer : ITestRenderer
{
    private const string Class = "DesktopLayerTest.NativeProbe";
    private IntPtr _handle;
    private static readonly NativeMethods.WndProc Callback = WindowProc;
    private static bool _registered;
    private static string _currentLabel = "Win32";
    public IntPtr Handle => _handle;
    public void Create(string label)
    {
        _currentLabel = label;
        if (!_registered)
        {
            var hinst = NativeMethods.GetModuleHandle(null);
            var wc = new NativeMethods.WNDCLASSEX { cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEX>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Callback), hInstance = hinst, lpszClassName = Class };
            if (NativeMethods.RegisterClassEx(ref wc) == 0) throw new InvalidOperationException($"RegisterClassEx failed: {Marshal.GetLastWin32Error()}");
            _registered = true;
        }
        var monitor = MonitorInfo.All().FirstOrDefault(x => x.Primary)?.Bounds ?? new(0, 0, 900, 600);
        _handle = NativeMethods.CreateWindowEx(0x00000080, Class, "DesktopLayerTest Win32", 0x80000000, monitor.X, monitor.Y, Math.Min(monitor.Width, 1000), Math.Min(monitor.Height, 700), IntPtr.Zero, IntPtr.Zero, NativeMethods.GetModuleHandle(null), IntPtr.Zero);
        if (_handle == IntPtr.Zero) throw new InvalidOperationException($"CreateWindowEx failed: {Marshal.GetLastWin32Error()}");
        NativeMethods.ShowWindow(_handle, 5); NativeMethods.UpdateWindow(_handle);
    }
    public object HandleSnapshot() => new { Handle, Parent = Win32.ParentWindow(Handle), Owner = Win32.OwnerWindow(Handle), ClassName = Win32.ClassName(Handle), Style = NativeMethods.GetWindowLongPtrW(Handle, NativeMethods.GWL_STYLE).ToInt64(), ExStyle = NativeMethods.GetWindowLongPtrW(Handle, NativeMethods.GWL_EXSTYLE).ToInt64(), Dpi = DiagnosticSnapshot.CaptureWindowDpi(Handle), Renderer = "Win32 GDI" };
    private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == NativeMethods.WM_ERASEBKGND) return new IntPtr(1);
        if (msg == NativeMethods.WM_PAINT)
        {
            var hdc = NativeMethods.BeginPaint(hwnd, out var ps);
            var brush = NativeMethods.CreateSolidBrush(0x00604020); NativeMethods.FillRect(hdc, ref ps.paint, brush); NativeMethods.DeleteObject(brush);
            NativeMethods.SetTextColor(hdc, 0x00FFFFFF); NativeMethods.SetBkMode(hdc, 1);
            var r = ps.paint; r.Left += 40; r.Top += 40;
            NativeMethods.DrawText(hdc, $"DesktopLayerTest / {_currentLabel} / Win32 GDI", -1, ref r, 0x00000000);
            r.Top += 40; NativeMethods.DrawText(hdc, "Resize, reparent, then visually inspect this surface.", -1, ref r, 0x00000000);
            NativeMethods.EndPaint(hwnd, ref ps); return IntPtr.Zero;
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    public void Dispose() { if (_handle != IntPtr.Zero && NativeMethods.IsWindow(_handle)) NativeMethods.DestroyWindow(_handle); _handle = IntPtr.Zero; }
}
