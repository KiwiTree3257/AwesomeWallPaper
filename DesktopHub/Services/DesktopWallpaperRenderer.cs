using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using DesktopShell;

namespace DesktopHub.Services;

/// <summary>Raised desktop HWND shared by WPF video and Unity's documented -parentHWND launch path.</summary>
public sealed class DesktopWallpaperRenderer : IDisposable
{
    private const string WindowClass = "AwesomeWallpaper.DesktopWallpaperLayer";
    private const long WsChild = 0x40000000L, WsPopup = unchecked((int)0x80000000);
    private const long WsExLayered = 0x80000L, WsExToolWindow = 0x80L;
    private const uint SwpNoActivate = 0x10, SwpShowWindow = 0x40, SwpFrameChanged = 0x20;
    private static readonly WndProc Proc = WindowProc;
    private static ushort _classAtom;
    private static readonly object ClassLock = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, DesktopWallpaperRenderer> Instances = new();
    private nint _host, _progman, _defView, _unityHwnd;
    private HwndSource? _videoSource;
    private MediaElement? _media;
    private Process? _unity;
    private UnityDesktopInputPipeServer? _unityInputPipe;
    private UnityDesktopStatePipeServer? _unityStatePipe;
    private bool _disposed;
    private volatile bool _stopping;

    public bool IsRunning => _host != 0;
    public nint HostHandle => _host;
    public int? UnityProcessId => _unity is { HasExited: false } ? _unity.Id : null;
    public nint UnityWindowHandle => _unityHwnd;
    public bool HasUnityInputBridge => _unity is { HasExited: false } && _unityInputPipe is not null;
    public bool UnityInputBridgeConnected => _unityInputPipe?.IsConnected == true;
    public bool HasUnityStateBridge => _unity is { HasExited: false } && _unityStatePipe is not null;
    public bool UnityStateBridgeConnected => _unityStatePipe?.IsConnected == true;
    public string? VideoDimensions => _media is { NaturalVideoWidth: > 0, NaturalVideoHeight: > 0 } media
        ? $"{media.NaturalVideoWidth}x{media.NaturalVideoHeight}"
        : null;
    public event Action<string>? PlaybackError;
    public event Action<string>? PlaybackEnded;

    public async Task StartVideoAsync(string videoPath)
    {
        Stop();
        try
        {
            EnsureHost();
            _media = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual, Stretch = System.Windows.Media.Stretch.Uniform, IsMuted = true };
            _videoSource = new HwndSource(new HwndSourceParameters("Desktop wallpaper video")
            {
                ParentWindow = _host, WindowStyle = unchecked((int)WsChild) | 0x10000000,
                Width = (int)Math.Round(Width / Math.Max(1.0, GetDpiForWindow(_host) / 96.0)),
                Height = (int)Math.Round(Height / Math.Max(1.0, GetDpiForWindow(_host) / 96.0)), PositionX = 0, PositionY = 0
            }) { RootVisual = _media };
            var mediaOpened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _media.Source = new Uri(Path.GetFullPath(videoPath));
            _media.MediaEnded += (_, _) => { _media.Position = TimeSpan.Zero; _media.Play(); };
            _media.MediaOpened += (_, _) => mediaOpened.TrySetResult(true);
            _media.MediaFailed += (_, e) =>
            {
                mediaOpened.TrySetException(e.ErrorException);
                PlaybackError?.Invoke($"Windows 영상 디코더가 파일을 열지 못했습니다: {e.ErrorException.Message}");
            };
            _media.Play();
            await mediaOpened.Task.WaitAsync(TimeSpan.FromSeconds(15));
            if (_media.NaturalVideoWidth <= 0 || _media.NaturalVideoHeight <= 0)
                throw new InvalidDataException("영상 스트림은 열렸지만 표시할 비디오 프레임 크기가 없습니다.");
            if (!SetWindowPos(_videoSource.Handle, 0, 0, 0, Width, Height, SwpNoActivate | SwpShowWindow | SwpFrameChanged))
                throw new InvalidOperationException($"동영상 렌더 창 표시/크기 설정 실패: {Marshal.GetLastWin32Error()}");
        }
        catch { Stop(); throw; }
    }

    public async Task StartUnityAsync(string executablePath)
    {
        Stop();
        try
        {
            EnsureHost();
            var start = new ProcessStartInfo
            {
                FileName = Path.GetFullPath(executablePath),
                WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(executablePath))!,
                UseShellExecute = false
            };
            start.ArgumentList.Add("-parentHWND");
            start.ArgumentList.Add(_host.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add("-screen-fullscreen"); start.ArgumentList.Add("0");
            start.ArgumentList.Add("-screen-width"); start.ArgumentList.Add(Width.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add("-screen-height"); start.ArgumentList.Add(Height.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add("-logFile");
            var logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AwesomeWallPaper", "Logs");
            Directory.CreateDirectory(logDir);
            start.ArgumentList.Add(Path.Combine(logDir, $"UnityWallpaper-{DateTime.Now:yyyyMMdd-HHmmss}.log"));
            _unityInputPipe = new UnityDesktopInputPipeServer();
            start.Environment[UnityDesktopInputPipeServer.PipeEnvironmentVariable] = _unityInputPipe.PipeName;
            _unityStatePipe = new UnityDesktopStatePipeServer();
            start.Environment[UnityDesktopStatePipeServer.PipeEnvironmentVariable] = _unityStatePipe.PipeName;
            var process = Process.Start(start) ?? throw new InvalidOperationException("Unity Player 프로세스를 시작하지 못했습니다.");
            _unity = process;
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) =>
            {
                if (_stopping) return;
                var code = -1;
                try { code = process.ExitCode; } catch (InvalidOperationException) { }
                PlaybackEnded?.Invoke($"Unity Player가 종료되었습니다 (code {code}).");
            };
            var until = Stopwatch.StartNew();
            while (until.Elapsed < TimeSpan.FromSeconds(120))
            {
                if (_unity.HasExited) throw new InvalidOperationException($"Unity Player가 시작 중 종료되었습니다. ExitCode={_unity.ExitCode}");
                _unityHwnd = FindProcessChild(_host, (uint)_unity.Id);
                if (_unityHwnd != 0) break;
                await Task.Delay(250);
            }
            if (_unityHwnd == 0) throw new TimeoutException("Unity 창을 120초 안에 찾지 못했습니다. Player 로그를 확인하세요.");
            SetWindowPos(_unityHwnd, 0, 0, 0, Width, Height, SwpNoActivate | SwpShowWindow | SwpFrameChanged);
            ShowWindow(_unityHwnd, 5);
        }
        catch { Stop(); throw; }
    }

    private int Width { get; set; }
    private int Height { get; set; }

    public bool TryQueueDesktopPointerInput(DesktopPointerInputEvent input)
    {
        var pipe = _unityInputPipe;
        var unityHwnd = _unityHwnd;
        if (pipe is null || !pipe.IsConnected || unityHwnd == 0 || !IsWindow(unityHwnd)) return false;

        var point = new PointNative { X = input.ScreenX, Y = input.ScreenY };
        if (!ScreenToClient(unityHwnd, ref point) || !GetClientRect(unityHwnd, out var client)) return false;
        var width = client.Right - client.Left;
        var height = client.Bottom - client.Top;
        if (width <= 0 || height <= 0) return false;
        return pipe.TrySend(input, point.X / (double)width, point.Y / (double)height);
    }

    public bool TrySendUnityState(UnityDesktopStatePacket packet) => _unityStatePipe?.TrySend(packet) == true;

    private void EnsureHost()
    {
        var shell = FindShell();
        _progman = shell.Progman; _defView = shell.DefView;
        var left = GetSystemMetrics(76); var top = GetSystemMetrics(77);
        Width = GetSystemMetrics(78); Height = GetSystemMetrics(79);
        if (Width <= 0 || Height <= 0) throw new InvalidOperationException("바탕화면 영역을 확인할 수 없습니다.");
        var pt = new PointNative { X = left, Y = top };
        ScreenToClient(_progman, ref pt);
        EnsureClass();
        var module = GetModuleHandle(null);
        _host = _classAtom == 0 ? 0 : CreateWindowExByAtom(0, new nint(_classAtom), "Desktop wallpaper layer", unchecked((int)WsPopup), pt.X, pt.Y, Width, Height, 0, 0, module, 0);
        var atomError = Marshal.GetLastWin32Error();
        if (_host == 0)
        {
            _host = CreateWindowEx(0, WindowClass, "Desktop wallpaper layer", unchecked((int)WsPopup), pt.X, pt.Y, Width, Height, 0, 0, module, 0);
            var nameError = Marshal.GetLastWin32Error();
            if (_host == 0) throw new InvalidOperationException($"배경 레이어 창 생성 실패: class={WindowClass}, atom=0x{_classAtom:X4}, module=0x{module.ToInt64():X}, atomError={atomError}, classNameError={nameError}");
        }
        Instances[_host] = this;
        var style = GetWindowLongPtr(_host, -16).ToInt64();
        SetWindowLongPtr(_host, -16, new nint((style & ~WsPopup) | WsChild));
        var ex = GetWindowLongPtr(_host, -20).ToInt64();
        SetWindowLongPtr(_host, -20, new nint(ex | WsExLayered | WsExToolWindow));
        SetLastError(0);
        var old = SetParent(_host, _progman);
        var error = Marshal.GetLastWin32Error();
        if (GetParent(_host) != _progman) throw new InvalidOperationException($"배경 레이어를 Progman에 연결하지 못했습니다. old=0x{old.ToInt64():X}, error={error}");
        if (!SetLayeredWindowAttributes(_host, 0, 255, 2)) throw new InvalidOperationException($"레이어 투명도 설정 실패: {Marshal.GetLastWin32Error()}");
        if (!SetWindowPos(_host, _defView, pt.X, pt.Y, Width, Height, SwpNoActivate | SwpShowWindow | SwpFrameChanged))
            throw new InvalidOperationException($"RaisedDesktopLayer Z-order 배치 실패: {Marshal.GetLastWin32Error()}");
        if (GetWindow(_host, 3) != _defView)
            throw new InvalidOperationException("RaisedDesktopLayer Z-order 확인 실패: 배경 레이어가 SHELLDLL_DefView 뒤에 배치되지 않았습니다.");
        ShowWindow(_host, 5);
    }

    private static (nint Progman, nint DefView) FindShell()
    {
        var p = FindWindow("Progman", null);
        if (p == 0) throw new InvalidOperationException("Progman을 찾지 못했습니다.");
        var d = FindWindowEx(p, 0, "SHELLDLL_DefView", null);
        if (d == 0) throw new InvalidOperationException("Progman 아래 SHELLDLL_DefView를 찾지 못했습니다.");
        return (p, d);
    }

    private static nint FindProcessChild(nint parent, uint processId)
    {
        nint found = 0;
        EnumChildWindows(parent, (hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == processId) { found = hwnd; return false; }
            return true;
        }, 0);
        return found;
    }

    private static void EnsureClass()
    {
        lock (ClassLock)
        {
            if (_classAtom != 0) return;
            var wc = new WndClass { Size = (uint)Marshal.SizeOf<WndClass>(), Procedure = Marshal.GetFunctionPointerForDelegate(Proc), Instance = GetModuleHandle(null), ClassName = WindowClass };
            _classAtom = RegisterClassEx(ref wc);
            if (_classAtom == 0 && Marshal.GetLastWin32Error() != 1410) throw new InvalidOperationException($"창 클래스 등록 실패: {Marshal.GetLastWin32Error()}");
        }
    }

    private static nint WindowProc(nint hwnd, uint msg, nint wp, nint lp)
    {
        if (msg == 0x0014) return 1;
        if (msg == 0x007E && Instances.TryGetValue(hwnd, out var instance))
        {
            instance.ResizeToDesktop();
            return 0;
        }
        return DefWindowProc(hwnd, msg, wp, lp);
    }

    private void ResizeToDesktop()
    {
        var left = GetSystemMetrics(76); var top = GetSystemMetrics(77);
        Width = GetSystemMetrics(78); Height = GetSystemMetrics(79);
        var pt = new PointNative { X = left, Y = top };
        ScreenToClient(_progman, ref pt);
        SetWindowPos(_host, _defView, pt.X, pt.Y, Width, Height, SwpNoActivate | SwpShowWindow | SwpFrameChanged);
        if (_videoSource is not null) SetWindowPos(_videoSource.Handle, 0, 0, 0, Width, Height, SwpNoActivate | SwpShowWindow | SwpFrameChanged);
        if (_unityHwnd != 0) SetWindowPos(_unityHwnd, 0, 0, 0, Width, Height, SwpNoActivate | SwpShowWindow | SwpFrameChanged);
    }

    public void Stop()
    {
        _stopping = true;
        if (_unityInputPipe is { } inputPipe)
        {
            if (_unityHwnd != 0 && IsWindow(_unityHwnd))
            {
                var screenPoint = new PointNative { X = 0, Y = 0 };
                ClientToScreen(_unityHwnd, ref screenPoint);
                inputPipe.TrySend(new DesktopPointerInputEvent(
                    DesktopPointerInputKind.Cancel, DesktopPointerButton.None,
                    screenPoint.X, screenPoint.Y, 0, 0, 0, Environment.TickCount64), 0, 0);
            }
            inputPipe.Dispose();
            _unityInputPipe = null;
        }
        _unityStatePipe?.Dispose();
        _unityStatePipe = null;
        try { _media?.Stop(); } catch { }
        _videoSource?.Dispose(); _videoSource = null; _media = null;
        if (_unity is { } process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.CloseMainWindow();
                    if (!process.WaitForExit(1500)) process.Kill(entireProcessTree: true);
                    if (!process.HasExited) process.WaitForExit(3000);
                }
            }
            catch { }
            process.Dispose(); _unity = null;
        }
        _unityHwnd = 0;
        if (_host != 0)
        {
            Instances.TryRemove(_host, out _);
            if (IsWindow(_host)) DestroyWindow(_host);
        }
        _host = 0;
        _stopping = false;
    }

    public void Dispose() { if (_disposed) return; _disposed = true; Stop(); }

    private delegate nint WndProc(nint hwnd, uint msg, nint wp, nint lp);
    private delegate bool EnumChildProc(nint hwnd, nint data);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct WndClass
    {
        public uint Size, Style; public nint Procedure; public int ClassExtra, WindowExtra; public nint Instance, Icon, Cursor, Background;
        [MarshalAs(UnmanagedType.LPWStr)] public string? MenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string ClassName; public nint SmallIcon;
    }
    [StructLayout(LayoutKind.Sequential)] private struct PointNative { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RectNative { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint FindWindow(string cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint FindWindowEx(nint parent, nint after, string cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowEx(uint ex, string cls, string title, int style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowExByAtom(uint ex, nint classAtom, string title, int style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetParent(nint child, nint parent);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint GetParent(nint hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool ScreenToClient(nint hwnd, ref PointNative point);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool ClientToScreen(nint hwnd, ref PointNative point);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetClientRect(nint hwnd, out RectNative rect);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EnumChildWindows(nint parent, EnumChildProc callback, nint data);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern ushort RegisterClassEx(ref WndClass wc);
    [DllImport("user32.dll")] private static extern nint DefWindowProc(nint hwnd, uint msg, nint wp, nint lp);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("kernel32.dll")] private static extern void SetLastError(uint error);
}
