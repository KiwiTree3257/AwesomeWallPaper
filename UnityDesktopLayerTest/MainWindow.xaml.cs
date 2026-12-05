using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;

namespace UnityDesktopLayerTest;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _graphicsTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private DesktopLayerHost? _host;
    private Process? _player;
    private IntPtr _unityHwnd;
    private string? _activeMode;
    private bool _compact;
    private bool _stopping;
    private bool _recovering;
    private bool _displayChangePending;
    private uint _taskbarCreated;
    private string? _unityQuitPipeName;

    public MainWindow()
    {
        UnityRunLog.Write("MainWindow constructor entered", new { time = DateTimeOffset.Now });
        InitializeComponent();
        UnityRunLog.Write("MainWindow XAML initialized", new { time = DateTimeOffset.Now });
        var detectedPlayers = UnityPlayerLocator.FindKnown();
        if (detectedPlayers.Count > 0)
        {
            PathBox.Text = detectedPlayers[0].ExePath;
            StateText.Text = $"자동 검색: {detectedPlayers.Count}개 Unity Player 발견. 선택됨: {Path.GetFileName(detectedPlayers[0].ExePath)} ({detectedPlayers[0].ProductVersion})";
            UnityRunLog.Write("Unity Player auto-discovery", new { selected = detectedPlayers[0], candidates = detectedPlayers });
        }
        else
        {
            StateText.Text = "Unity Player를 자동으로 찾지 못했습니다. Auto-find를 눌러 빌드 폴더를 지정하거나 찾기...를 사용하세요.";
            UnityRunLog.Write("Unity Player auto-discovery", new { candidates = detectedPlayers, note = "No known build directory contained an EXE with adjacent <name>_Data and UnityPlayer.dll." });
        }
        var os = Environment.OSVersion.Version;
        var displays = NativeDiagnostics.Displays();
        UnityRunLog.Write("Primary display enumeration completed", new { count = displays.Count, primary = displays.Where(d => d.Primary).Select(d => new { d.Device, x = d.Bounds.Left, y = d.Bounds.Top, width = d.Bounds.Right - d.Bounds.Left, height = d.Bounds.Bottom - d.Bounds.Top }) });
        EnvironmentText.Text = $"Windows {os} (build {os.Build}) | .NET {Environment.Version} | x64 | Displays={displays.Count} | Primary={FormatDisplay(displays.FirstOrDefault(d => d.Primary))} | UI thread DPI context={NativeDiagnostics.ThreadDpiContext()}";
        FooterText.Text = $"Session log: {UnityRunLog.PathName} | Uses existing RaisedDesktopLayer shell signature; Unity Player is a separate process.";
        UnityRunLog.Write("Application started", new { os = os.ToString(), build = os.Build, framework = Environment.Version.ToString(), processId = Environment.ProcessId, architecture = Environment.Is64BitProcess ? "x64" : "x86", displays = displays.Select(d => new { d.Device, Bounds = new { x = d.Bounds.Left, y = d.Bounds.Top, width = d.Bounds.Right - d.Bounds.Left, height = d.Bounds.Bottom - d.Bounds.Top }, d.Primary }), dpiContext = NativeDiagnostics.ThreadDpiContext() });
        _taskbarCreated = Win32Native.RegisterWindowMessage("TaskbarCreated");
        UnityRunLog.Write("WPF MainWindow configured", new { hwndExpectedAfterShow = true, taskbarCreatedMessage = _taskbarCreated });
        _graphicsTimer.Tick += GraphicsTimer_Tick;
        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource source) source.AddHook(WindowProc);
        };
        Closing += (_, _) => StopSynchronously();
    }

    private static string FormatDisplay(DisplayInfo? d) => d is null ? "not found" : $"{d.Device} {d.Bounds.Right - d.Bounds.Left}x{d.Bounds.Bottom - d.Bounds.Top} ({d.Bounds.Left},{d.Bounds.Top})";

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x007E) // WM_DISPLAYCHANGE
        {
            UnityRunLog.Write("Display change notification", new { bitsPerPixel = wParam.ToInt64(), packedResolution = NativeDiagnostics.Hex(lParam), activeMode = _activeMode, hostHwnd = NativeDiagnostics.Hex(_host?.Handle ?? IntPtr.Zero) });
            handled = true;
            if (!_displayChangePending && _host is not null) _ = RefreshAfterDisplayChangeAsync(_host);
        }
        if (unchecked((uint)msg) == _taskbarCreated && msg != 0)
        {
            UnityRunLog.Write("Explorer restart notification", new { time = DateTimeOffset.Now, activeMode = _activeMode, unityProcessId = _player?.Id, oldHostHwnd = NativeDiagnostics.Hex(_host?.Handle ?? IntPtr.Zero), oldUnityHwnd = NativeDiagnostics.Hex(_unityHwnd) });
            handled = true;
            if (!_recovering && _activeMode is not null && File.Exists(PathBox.Text)) _ = RecoverAfterExplorerRestartAsync();
        }
        return IntPtr.Zero;
    }

    private async Task RefreshAfterDisplayChangeAsync(DesktopLayerHost host)
    {
        _displayChangePending = true;
        try
        {
            await Task.Delay(600);
            if (!ReferenceEquals(host, _host)) return;
            var result = host.RefreshDisplayAndResize();
            UnityRunLog.Write("Display change host refresh", new { succeeded = true, result });
            StateText.Text = "해상도 변경을 감지해 테스트 창 크기를 다시 적용했습니다. Unity 화면과 아이콘 동작을 확인하세요.";
        }
        catch (Exception ex)
        {
            UnityRunLog.Write("Display change host refresh failed", new { error = ex.ToString() });
            StateText.Text = $"해상도 변경 후 크기 갱신 실패: {ex.Message}";
        }
        finally { _displayChangePending = false; }
    }

    private async Task RecoverAfterExplorerRestartAsync()
    {
        _recovering = true;
        var mode = _activeMode;
        var exe = PathBox.Text;
        try
        {
            await Task.Delay(1200);
            await StopSessionAsync("Explorer restart recovery");
            if (mode is not null && !string.IsNullOrWhiteSpace(exe) && File.Exists(exe)) await StartSessionAsync(exe, mode);
            UnityRunLog.Write("Explorer recovery result", new { mode, succeeded = _host is not null && _player is { HasExited: false }, host = NativeDiagnostics.Hex(_host?.Handle ?? IntPtr.Zero), unity = NativeDiagnostics.Hex(_unityHwnd), processId = _player?.Id });
        }
        catch (Exception ex)
        {
            UnityRunLog.Write("Explorer recovery failed", new { mode, error = ex.ToString() });
            await StopSessionAsync("Explorer recovery failure cleanup");
            StateText.Text = $"Explorer recovery failed: {ex.Message}. Unity may be started again manually.";
        }
        finally { _recovering = false; }
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Select Unity Windows Standalone Player", Filter = "Windows executable (*.exe)|*.exe", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) PathBox.Text = dialog.FileName;
    }

    private void FindPlayer_Click(object sender, RoutedEventArgs e)
    {
        var candidates = UnityPlayerLocator.FindKnown();
        if (candidates.Count == 0)
        {
            var folderDialog = new OpenFolderDialog { Title = "Unity Standalone 빌드 폴더 선택", InitialDirectory = Environment.CurrentDirectory };
            if (folderDialog.ShowDialog(this) != true) return;
            candidates = UnityPlayerLocator.FindInFolder(folderDialog.FolderName);
        }
        if (candidates.Count == 0)
        {
            StateText.Text = "Unity Player를 찾지 못했습니다. EXE와 같은 폴더에 <PlayerName>_Data 폴더와 UnityPlayer.dll이 있는 빌드 폴더를 지정하세요.";
            UnityRunLog.Write("Unity Player auto-discovery failed", new { note = "No valid Standalone Player was found." });
            return;
        }
        PathBox.Text = candidates[0].ExePath;
        StateText.Text = $"Unity Player {candidates.Count}개 발견. 최신 빌드 선택: {Path.GetFileName(candidates[0].ExePath)} ({candidates[0].ProductVersion})";
        UnityRunLog.Write("Unity Player auto-discovery", new { selected = candidates[0], candidates });
    }
    private async void StartDirect_Click(object sender, RoutedEventArgs e) => await StartFromUiAsync("parentHWND-direct");
    private async void StartDelayed_Click(object sender, RoutedEventArgs e) => await StartFromUiAsync("parentHWND-delayed-SetParent");

    private async Task StartFromUiAsync(string mode)
    {
        try
        {
            if (!File.Exists(PathBox.Text)) throw new FileNotFoundException("Select a Unity Windows Standalone Player EXE first.", PathBox.Text);
            await StopSessionAsync("Starting a new run");
            await StartSessionAsync(PathBox.Text, mode);
        }
        catch (Exception ex)
        {
            await StopSessionAsync("Start failure cleanup");
            UnityRunLog.Write("Start failed", new { mode, error = ex.ToString() });
            StateText.Text = $"Start failed: {ex.Message}";
            MessageBox.Show(this, $"Could not start the Unity desktop-layer run.\n\n{ex.Message}\n\nLog: {UnityRunLog.PathName}", "Unity Desktop Layer Test", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task StartSessionAsync(string executable, string mode)
    {
        var playerPath = Path.GetFullPath(executable);
        _activeMode = mode;
        _host = new DesktopLayerHost();
        var hostResult = _host.CreateAndPlace();
        UnityRunLog.Write("Desktop host ready", hostResult);
        StateText.Text = $"Host placed. Starting Unity using {mode}…";
        var playerLog = Path.Combine(UnityRunLog.DirectoryPath, $"UnityPlayer-{UnityRunLog.SessionId}-{mode}-{DateTime.Now:HHmmssfff}.log");
        var quitPipeName = $"UnityDesktopLayerTestQuit-{Environment.ProcessId}-{Guid.NewGuid():N}";
        Directory.CreateDirectory(UnityRunLog.DirectoryPath);
        var display = _host.Display ?? throw new InvalidOperationException("Primary display information is unavailable.");
        var width = display.Bounds.Right - display.Bounds.Left;
        var height = display.Bounds.Bottom - display.Bounds.Top;
        var start = new ProcessStartInfo { FileName = playerPath, WorkingDirectory = Path.GetDirectoryName(playerPath)!, UseShellExecute = false, WindowStyle = mode == "parentHWND-delayed-SetParent" ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal };
        start.Environment["UNITY_DESKTOP_LAYER_TEST_QUIT_PIPE"] = quitPipeName;
        if (mode == "parentHWND-direct")
        {
            start.ArgumentList.Add("-parentHWND");
            start.ArgumentList.Add(_host.Handle.ToInt64().ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            start.ArgumentList.Add("-parentHWND");
            start.ArgumentList.Add(_host.Handle.ToInt64().ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add("delayed");
        }
        start.ArgumentList.Add("-screen-fullscreen"); start.ArgumentList.Add("0");
        start.ArgumentList.Add("-screen-width"); start.ArgumentList.Add(width.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add("-screen-height"); start.ArgumentList.Add(height.ToString(CultureInfo.InvariantCulture));
        if (ForceD3D11CheckBox.IsChecked == true) start.ArgumentList.Add("-force-d3d11");
        start.ArgumentList.Add("-logFile"); start.ArgumentList.Add(playerLog);
        _unityQuitPipeName = quitPipeName;
        UnityRunLog.Write("Unity launch request", new { playerPath, mode, processWorkingDirectory = start.WorkingDirectory, hostHwnd = NativeDiagnostics.Hex(_host.Handle), host = NativeDiagnostics.Capture(_host.Handle), args = start.ArgumentList.ToArray(), playerLog, quitPipeName, quitBridge = "UNITY_DESKTOP_LAYER_TEST_QUIT_PIPE environment variable", forceD3D11 = ForceD3D11CheckBox.IsChecked == true, expectedUnityBackend = "Unity Player build setting or explicit diagnostic override; confirm in Player log" });
        _player = Process.Start(start) ?? throw new InvalidOperationException("Process.Start returned null.");
        _player.EnableRaisingEvents = true;
        _player.Exited += Player_Exited;
        UnityRunLog.Write("Unity process started", new { playerPath, processId = _player.Id, mode, playerLog, startUtc = DateTimeOffset.UtcNow });
        var hwnd = await WaitForUnityWindowAsync(_player, _host.Handle, mode == "parentHWND-direct", TimeSpan.FromSeconds(120));
        if (hwnd == IntPtr.Zero) throw new TimeoutException("Unity HWND was not discovered within 120 seconds. Check the Unity Player log and process state.");
        _unityHwnd = hwnd;
        object attach;
        if (mode == "parentHWND-delayed-SetParent") attach = _host.SetUnityChild(hwnd, changeStyle: true);
        else
        {
            _host.UnityHwnd = hwnd;
            var userData = NativeDiagnostics.Style(hwnd, Win32Native.GWLP_USERDATA);
            attach = new { Unity = NativeDiagnostics.Capture(hwnd), expectedHostParent = NativeDiagnostics.Hex(_host.Handle), parentMatches = Win32Native.GetParent(hwnd) == _host.Handle, GwlUserData = NativeDiagnostics.Hex(new IntPtr(userData)), graphicsReadyBit = (userData & 1) != 0, splashFinishedBit = (userData & 2) != 0, resizeOk = _host.ResizeUnityChild() };
            Win32Native.ShowWindow(hwnd, 5);
        }
        UnityRunLog.Write("Unity HWND attached", new { mode, attach, host = NativeDiagnostics.Capture(_host.Handle), shellZOrder = new { previous = NativeDiagnostics.Hex(Win32Native.GetWindow(_host.Handle, Win32Native.GW_HWNDPREV)), next = NativeDiagnostics.Hex(Win32Native.GetWindow(_host.Handle, Win32Native.GW_HWNDNEXT)) } });
        _graphicsTimer.Start();
        StateText.Text = $"Unity started. Mode={mode}; PID={_player.Id}; HWND={NativeDiagnostics.Hex(hwnd)}; graphics/raster output and input must be checked visually.";
        AppendUiLog($"Unity HWND discovered: {NativeDiagnostics.Hex(hwnd)} | parent={NativeDiagnostics.Hex(Win32Native.GetParent(hwnd))} | Unity log: {playerLog}");
    }

    private static async Task<IntPtr> WaitForUnityWindowAsync(Process process, IntPtr hostHwnd, bool includeHostChildren, TimeSpan timeout)
    {
        var start = Stopwatch.StartNew();
        while (start.Elapsed < timeout)
        {
            if (process.HasExited) throw new InvalidOperationException($"Unity Player exited during startup (exit code {process.ExitCode}).");
            var hwnd = includeHostChildren ? UnityWindowFinder.Find((uint)process.Id, hostHwnd, includeChildren: true) : UnityWindowFinder.Find((uint)process.Id, IntPtr.Zero, includeChildren: false);
            if (hwnd != IntPtr.Zero) return hwnd;
            await Task.Delay(250);
        }
        return IntPtr.Zero;
    }

    private void Player_Exited(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            var process = sender as Process;
            if (process is null || !ReferenceEquals(_player, process)) return;
            var exitCode = -1;
            try { if (process is not null && process.HasExited) exitCode = process.ExitCode; } catch { }
            UnityRunLog.Write(_stopping ? "Unity process stopped" : "Unity process exited unexpectedly", new { processId = process?.Id, exitCode, unityHwnd = NativeDiagnostics.Hex(_unityHwnd), mode = _activeMode });
            if (!_stopping)
            {
                _graphicsTimer.Stop();
                _host?.Dispose();
                _host = null;
                _unityHwnd = IntPtr.Zero;
                _activeMode = null;
                _player = null;
                process?.Dispose();
                StateText.Text = $"Unity exited (code {exitCode}); desktop host removed.";
            }
        }));
    }

    private async Task StopSessionAsync(string reason, bool requestManagedQuit = false)
    {
        _stopping = true;
        _graphicsTimer.Stop();
        if (_player is { } process)
        {
            try
            {
                if (!process.HasExited)
                {
                    bool closeMessageSent = false;
                    bool closeMainWindowUsed = false;
                    bool managedQuitRequestSent = false;
                    if (requestManagedQuit)
                    {
                        try
                        {
                            if (string.IsNullOrWhiteSpace(_unityQuitPipeName)) throw new InvalidOperationException("No Unity quit pipe is configured for this Player session.");
                            managedQuitRequestSent = await Task.Run(() => SendManagedQuitRequest(_unityQuitPipeName, 2000));
                            UnityRunLog.Write("Unity managed quit request", new { reason, processId = process.Id, pipeName = _unityQuitPipeName, sent = managedQuitRequestSent, api = "UnityQuitBridge -> Application.Quit(0)" });
                        }
                        catch (Exception ex)
                        {
                            UnityRunLog.Write("Unity managed quit request failed", new { reason, processId = process.Id, pipeName = _unityQuitPipeName, error = ex.ToString() });
                            StateText.Text = "Managed quit bridge did not respond. Player remains running; use Stop via WM_CLOSE if needed.";
                            _stopping = false;
                            _graphicsTimer.Start();
                            return;
                        }
                    }
                    else
                    {
                        closeMessageSent = _unityHwnd != IntPtr.Zero && Win32Native.IsWindow(_unityHwnd) && Win32Native.PostMessage(_unityHwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);
                        closeMainWindowUsed = !closeMessageSent && process.CloseMainWindow();
                    }
                    UnityRunLog.Write("Unity stop requested", new { reason, processId = process.Id, unityHwnd = NativeDiagnostics.Hex(_unityHwnd), requestManagedQuit, managedQuitRequestSent, closeMessageSent, closeMainWindowUsed });
                    var exited = await Task.Run(() => process.WaitForExit(7000));
                    if (!exited && !process.HasExited)
                    {
                        UnityRunLog.Write("Unity graceful close timed out; terminating the selected Unity process tree", new { processId = process.Id });
                        process.Kill(entireProcessTree: true);
                        await process.WaitForExitAsync();
                    }
                }
                UnityRunLog.Write("Unity process stop completed", new { processId = process.Id, hasExited = process.HasExited, exitCode = process.HasExited ? process.ExitCode : (int?)null, reason });
            }
            catch (Exception ex) { UnityRunLog.Write("Unity process stop error", new { reason, error = ex.ToString() }); }
            process.Dispose();
            _player = null;
        }
        if (_host is not null)
        {
            try { UnityRunLog.Write("Desktop host cleanup", _host.RestoreHost()); }
            catch (Exception ex) { UnityRunLog.Write("Desktop host restore failed", new { error = ex.ToString() }); }
            _host.Dispose();
            _host = null;
        }
        _unityHwnd = IntPtr.Zero;
        _unityQuitPipeName = null;
        _activeMode = null;
        _stopping = false;
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _ = StopFromUiAsync();
    private async void StopManaged_Click(object sender, RoutedEventArgs e)
    {
        await StopSessionAsync("User requested Unity-managed Application.Quit", requestManagedQuit: true);
        if (_player is null) StateText.Text = "Unity-managed quit finished; see the recorded Player exit code.";
    }

    private static bool SendManagedQuitRequest(string pipeName, int timeoutMilliseconds)
    {
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.None);
        client.Connect(timeoutMilliseconds);
        using var writer = new StreamWriter(client, new System.Text.UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
        writer.WriteLine("quit");
        return true;
    }

    private async Task StopFromUiAsync()
    {
        await StopSessionAsync("User requested Stop Unity");
        StateText.Text = "Unity stopped; the desktop host was removed.";
    }

    private void ToggleSize_Click(object sender, RoutedEventArgs e)
    {
        if (_host is null) { StateText.Text = "Start Unity first."; return; }
        _compact = !_compact;
        var result = _host.Resize(_compact);
        UnityRunLog.Write("Host and Unity resize", result);
        StateText.Text = $"Host resized to {(_compact ? "800x450" : "primary display size")}. Check Unity repaint and shell Z-order visually.";
    }

    private void GraphicsTimer_Tick(object? sender, EventArgs e)
    {
        if (_host is null || _unityHwnd == IntPtr.Zero || !Win32Native.IsWindow(_unityHwnd)) return;
        var data = NativeDiagnostics.Style(_unityHwnd, Win32Native.GWLP_USERDATA);
        if ((data & 1) == 0) return;
        if (!_host.ResizeUnityChild()) return;
        _graphicsTimer.Stop();
        var status = new { unity = NativeDiagnostics.Capture(_unityHwnd), host = NativeDiagnostics.Capture(_host.Handle), GwlUserData = NativeDiagnostics.Hex(new IntPtr(data)), graphicsReadyBit = true, splashFinishedBit = (data & 2) != 0, resizeOk = true };
        UnityRunLog.Write("Unity graphics-ready window snapshot", status);
        StateText.Text += " Graphics-ready flag observed; final rendering, clipping, icon interaction and window ordering need visual confirmation.";
    }

    private void SaveLog_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(UnityRunLog.PathName)) { MessageBox.Show(this, "No log file exists yet."); return; }
        var dialog = new SaveFileDialog { FileName = Path.GetFileName(UnityRunLog.PathName), Filter = "JSON Lines (*.jsonl)|*.jsonl|All files (*.*)|*.*", DefaultExt = ".jsonl" };
        if (dialog.ShowDialog(this) == true)
        {
            File.Copy(UnityRunLog.PathName, dialog.FileName, overwrite: true);
            StateText.Text = $"Log saved: {dialog.FileName}";
        }
    }

    private void AppendUiLog(string text)
    {
        LogText.AppendText($"[{DateTimeOffset.Now:HH:mm:ss}] {text}{Environment.NewLine}");
        LogText.ScrollToEnd();
    }

    private void StopSynchronously()
    {
        _stopping = true;
        _graphicsTimer.Stop();
        if (_player is { } process)
        {
            try
            {
                if (!process.HasExited)
                {
                    var closeMessageSent = _unityHwnd != IntPtr.Zero && Win32Native.IsWindow(_unityHwnd) && Win32Native.PostMessage(_unityHwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);
                    var closeMainWindowUsed = !closeMessageSent && process.CloseMainWindow();
                    if (!process.WaitForExit(2500) && !process.HasExited) process.Kill(entireProcessTree: true);
                    UnityRunLog.Write("Application closing Unity process", new { processId = process.Id, closeMessageSent, closeMainWindowUsed, hasExited = process.HasExited });
                }
            }
            catch (Exception ex) { UnityRunLog.Write("Application close cleanup error", new { error = ex.ToString() }); }
            process.Dispose();
            _player = null;
        }
        try { UnityRunLog.Write("Application closing host cleanup", _host?.RestoreHost()); }
        catch (Exception ex) { UnityRunLog.Write("Application close host restore failed", new { error = ex.ToString() }); }
        _host?.Dispose();
        _host = null;
    }
}
