using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Data;
using Microsoft.Win32;

namespace DesktopLayerTest;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<ManualCheck> _checks = [];
    private readonly List<string> _log = [];
    private ITestRenderer? _renderer;
    private IPlacementStrategy? _placement;
    private RendererKind? _rendererKind;
    private uint _explorerTaskbarMessage;
    private bool _explorerRecoveryInProgress;
    private bool _compactSize;
    private long? _originalStyle;
    private long? _originalExStyle;

    public MainWindow()
    {
        InitializeComponent();
        PlacementBox.ItemsSource = Enum.GetValues<PlacementKind>();
        PlacementBox.SelectedItem = PlacementKind.WorkerW;
        RendererBox.ItemsSource = Enum.GetValues<RendererKind>();
        RendererBox.SelectedItem = RendererKind.Wpf;
        RefreshMonitors();
        foreach (var name in CheckCatalog.Names)
        {
            var check = new ManualCheck(name);
            check.PropertyChanged += (_, _) => UpdateCheckSummary();
            _checks.Add(check);
        }
        ChecksGrid.ItemsSource = _checks;
        UpdateCheckSummary();
        EnvironmentText.Text = DiagnosticSnapshot.EnvironmentSummary();
        StateText.Text = "No test window created.";
        FooterText.Text = $"Logs: {LogStore.LogDirectory}   |   Explorer recovery: fresh shell discovery with up to 5 retries";
        _explorerTaskbarMessage = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        Log("Application started", DiagnosticSnapshot.Capture());
        Log("DPI awareness validation", new { summary = DiagnosticSnapshot.EnvironmentSummary(), details = DiagnosticSnapshot.Capture() });
        RefreshShellDiagnostics();
        SourceInitialized += (_, _) => HwndSourceHookSetup();
    }

    private void HwndSourceHookSetup()
    {
        if (PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource source) source.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (unchecked((uint)msg) == _explorerTaskbarMessage && msg != 0)
        {
            Log("Explorer restart notification received; scheduling fresh shell discovery.", DiagnosticSnapshot.Capture());
            handled = true;
            if (!_explorerRecoveryInProgress)
            {
                _explorerRecoveryInProgress = true;
                _ = RecoverAfterExplorerRestartAsync();
            }
        }
        return IntPtr.Zero;
    }

    private async Task RecoverAfterExplorerRestartAsync()
    {
        try
        {
            var placementKind = _placement?.Kind;
            var rendererKind = _rendererKind;
            if (placementKind is null || rendererKind is null || _renderer is null)
            {
                await Task.Delay(750);
                RefreshShellDiagnostics();
                return;
            }

            for (var attempt = 1; attempt <= 5; attempt++)
            {
                await Task.Delay(attempt == 1 ? 750 : 1000);
                try
                {
                    RefreshShellDiagnostics();
                    if (!NativeMethods.IsWindow(_renderer.Handle))
                    {
                        var oldHandle = _renderer.Handle;
                        _renderer.Dispose();
                        _renderer = RendererFactory.Create(rendererKind.Value);
                        _renderer.Create($"{placementKind.Value} / {rendererKind.Value}");
                        _originalStyle = NativeMethods.GetWindowLongPtrW(_renderer.Handle, NativeMethods.GWL_STYLE).ToInt64();
                        _originalExStyle = NativeMethods.GetWindowLongPtrW(_renderer.Handle, NativeMethods.GWL_EXSTYLE).ToInt64();
                        Log("Renderer recreated after Explorer restart", new { attempt, oldHandle, snapshot = _renderer.HandleSnapshot() });
                    }

                    // The strategy stores shell HWNDs. Recreate it after Explorer builds a new tree.
                    _placement = PlacementFactory.Create(placementKind.Value);
                    var monitor = (MonitorRecord?)MonitorBox.SelectedItem ?? MonitorInfo.All().First();
                    var result = _placement.Place(_renderer.Handle, monitor);
                    var resultJson = JsonSerializer.SerializeToElement(result, LogStore.JsonOptions);
                    var apiSucceeded = resultJson.TryGetProperty("ApiSucceeded", out var status) && status.ValueKind == System.Text.Json.JsonValueKind.True;
                    Log(apiSucceeded ? "Explorer recovery succeeded" : "Explorer recovery attempt incomplete", new { attempt, result });
                    if (apiSucceeded) Log("Post-recovery DPI validation", new { summary = DiagnosticSnapshot.EnvironmentSummary(), window = DiagnosticSnapshot.CaptureWindowDpi(_renderer.Handle) });
                    SetState(JsonSerializer.Serialize(result, LogStore.JsonOptions));
                    if (apiSucceeded) return;
                }
                catch (Exception ex)
                {
                    Log("Explorer recovery attempt failed", new { attempt, error = ex.ToString() });
                    SetState($"Explorer recovery attempt {attempt}/5: {ex.Message}");
                }
            }

            SetState("Explorer recovery did not succeed after 5 attempts. Wait for the desktop to finish loading, then use Create / place.");
            Log("Explorer recovery exhausted retries", new { placement = placementKind, renderer = rendererKind, attempts = 5 });
        }
        finally { _explorerRecoveryInProgress = false; }
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            RemoveCurrent(false);
            var rendererKind = (RendererKind)RendererBox.SelectedItem!;
            var placementKind = (PlacementKind)PlacementBox.SelectedItem!;
            _renderer = RendererFactory.Create(rendererKind);
            _rendererKind = rendererKind;
            _placement = PlacementFactory.Create(placementKind);
            _renderer.Create($"{placementKind} / {rendererKind}");
            _originalStyle = NativeMethods.GetWindowLongPtrW(_renderer.Handle, NativeMethods.GWL_STYLE).ToInt64();
            _originalExStyle = NativeMethods.GetWindowLongPtrW(_renderer.Handle, NativeMethods.GWL_EXSTYLE).ToInt64();
            Log("Renderer created", _renderer.HandleSnapshot());
            var monitor = (MonitorRecord?)MonitorBox.SelectedItem ?? MonitorInfo.All().First();
            var result = _placement.Place(_renderer.Handle, monitor);
            Log("Placement result", result);
            Log("Post-placement DPI validation", new { summary = DiagnosticSnapshot.EnvironmentSummary(), window = DiagnosticSnapshot.CaptureWindowDpi(_renderer.Handle) });
            SetState(JsonSerializer.Serialize(result, LogStore.JsonOptions));
        }
        catch (Exception ex) { Log("Create/place failed", ex.ToString()); SetState(ex.Message); }
    }

    private void Resize_Click(object sender, RoutedEventArgs e)
    {
        if (_renderer is null) { SetState("Create a test window first."); return; }
        var monitor = (MonitorRecord?)MonitorBox.SelectedItem ?? MonitorInfo.All().First();
        _compactSize = !_compactSize;
        var rect = monitor.Bounds;
        var width = _compactSize ? Math.Min(800, rect.Width) : rect.Width;
        var height = _compactSize ? Math.Min(450, rect.Height) : rect.Height;
        var previousSiblingBefore = NativeMethods.GetWindow(_renderer.Handle, NativeMethods.GW_HWNDPREV);
        var nextSiblingBefore = NativeMethods.GetWindow(_renderer.Handle, NativeMethods.GW_HWNDNEXT);
        var parent = Win32.ParentWindow(_renderer.Handle);
        var x = rect.X; var y = rect.Y;
        var currentStyle = NativeMethods.GetWindowLongPtrW(_renderer.Handle, NativeMethods.GWL_STYLE).ToInt64();
        if ((currentStyle & NativeMethods.WS_CHILD) != 0 && parent != IntPtr.Zero) { var point = new NativeMethods.POINT { X = x, Y = y }; NativeMethods.ScreenToClient(parent, ref point); x = point.X; y = point.Y; }
        // Preserve the current shell-relative Z order. A null hWndInsertAfter without
        // SWP_NOZORDER means HWND_TOP and can move the wallpaper above desktop icons.
        NativeMethods.SetLastError(0);
        var ok = NativeMethods.SetWindowPos(_renderer.Handle, IntPtr.Zero, x, y, width, height, NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        var error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        var previousSiblingAfter = NativeMethods.GetWindow(_renderer.Handle, NativeMethods.GW_HWNDPREV);
        var nextSiblingAfter = NativeMethods.GetWindow(_renderer.Handle, NativeMethods.GW_HWNDNEXT);
        Log("Resize test window", new { hwnd = _renderer.Handle, monitor = monitor.Device, x, y, width, height, ok, error, ZOrderPreserved = previousSiblingBefore == previousSiblingAfter && nextSiblingBefore == nextSiblingAfter, previousSiblingBefore, nextSiblingBefore, previousSiblingAfter, nextSiblingAfter });
    }

    private void RefreshMonitors()
    {
        var monitors = MonitorInfo.All(); MonitorBox.ItemsSource = monitors;
        MonitorBox.SelectedItem = monitors.FirstOrDefault(m => m.Primary) ?? monitors.FirstOrDefault();
    }

    private void Remove_Click(object sender, RoutedEventArgs e) => RemoveCurrent(true);
    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        RemoveCurrent(true);
        foreach (var check in _checks) { check.Result = CheckResult.Unverified; check.Notes = ""; }
        Log("Reset all", "Window removed and manual checks reset.");
    }

    private void RemoveCurrent(bool updateUi)
    {
        try
        {
            if (_renderer is not null)
            {
                var hwnd = _renderer.Handle;
                if (hwnd != IntPtr.Zero && NativeMethods.IsWindow(hwnd))
                {
                    var restoreStyle = _originalStyle ?? NativeMethods.GetWindowLongPtrW(hwnd, NativeMethods.GWL_STYLE).ToInt64();
                    var restoreExStyle = _originalExStyle ?? NativeMethods.GetWindowLongPtrW(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
                    Win32.SetLong(hwnd, NativeMethods.GWL_STYLE, new IntPtr(restoreStyle), out var styleError);
                    Win32.SetLong(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(restoreExStyle), out var exStyleError);
                    var parentResult = Win32.SetParentChecked(hwnd, IntPtr.Zero);
                    var positioned = NativeMethods.SetWindowPos(hwnd, new IntPtr(1), 60, 60, 900, 600, NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_FRAMECHANGED);
                    Log("Restore renderer as top-level window", new { hwnd, previousParent = parentResult.PreviousParent, parentAfter = Win32.ParentWindow(hwnd), owner = Win32.OwnerWindow(hwnd), parentLastError = parentResult.Error, styleError, exStyleError, positioned, style = restoreStyle, exStyle = restoreExStyle });
                }
                _renderer.Dispose();
                Log("Renderer removed", hwnd);
            }
        }
        catch (Exception ex) { Log("Remove failed", ex.ToString()); }
        finally { _renderer = null; _placement = null; _rendererKind = null; _originalStyle = null; _originalExStyle = null; if (updateUi) SetState("No test window created."); }
    }

    private void RefreshShellDiagnostics()
    {
        var snapshot = ShellDiscovery.Capture();
        Log("Desktop shell hierarchy", snapshot);
        StateText.Text = $"{DiagnosticSnapshot.EnvironmentSummary()}\n\n{JsonSerializer.Serialize(snapshot, LogStore.JsonOptions)}";
    }

    private void SaveLog_Click(object sender, RoutedEventArgs e)
    {
        ChecksGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Cell, true);
        ChecksGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Row, true);
        var dialog = new SaveFileDialog { Filter = "JSON Lines (*.jsonl)|*.jsonl", FileName = $"DesktopLayerTest-{DateTime.Now:yyyyMMdd-HHmmss}.jsonl", InitialDirectory = LogStore.LogDirectory };
        if (dialog.ShowDialog() != true) return;
        LogStore.Write(dialog.FileName, _log, _checks);
        SetState($"Log saved: {dialog.FileName}");
    }

    private void UpdateCheckSummary()
    {
        if (CheckSummaryText is null) return;
        var success = _checks.Count(c => c.Result == CheckResult.Success);
        var failure = _checks.Count(c => c.Result == CheckResult.Failure);
        var unverified = _checks.Count(c => c.Result == CheckResult.Unverified);
        CheckSummaryText.Text = $"기록 현황  ·  성공 {success}  ·  실패 {failure}  ·  미검증 {unverified}";
    }

    private void Log(string eventName, object detail)
    {
        var line = JsonSerializer.Serialize(new { timestamp = DateTimeOffset.Now, eventName, detail }, LogStore.JsonOptions);
        _log.Add(line);
        LogText.AppendText(line + Environment.NewLine);
        LogText.ScrollToEnd();
    }

    private void SetState(string text) => StateText.Text = $"{DiagnosticSnapshot.EnvironmentSummary()}\n\nCurrent state: {text}";
    protected override void OnClosed(EventArgs e) { RemoveCurrent(false); base.OnClosed(e); }
}

public enum PlacementKind { WorkerW, ProgmanDirect, RaisedDesktopLayer, TopLevelBottom }
public enum RendererKind { Wpf, Win32, DirectCompositionUnavailable }
public enum CheckResult { Unverified, Success, Failure }

public sealed class CheckResultMatchConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        value is CheckResult result && string.Equals(result.ToString(), parameter?.ToString(), StringComparison.Ordinal);

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        value is true && Enum.TryParse<CheckResult>(parameter?.ToString(), out var result) ? result : Binding.DoNothing;
}

public static class CheckResultLabels
{
    public static string Korean(CheckResult result) => result switch
    {
        CheckResult.Success => "성공",
        CheckResult.Failure => "실패",
        _ => "미검증"
    };
}

public sealed class ManualCheck(string name) : INotifyPropertyChanged
{
    private CheckResult _result = CheckResult.Unverified;
    private string _notes = "";
    public string Name { get; } = name;
    public CheckResult Result { get => _result; set { _result = value; Changed(); } }
    public string Notes { get => _notes; set { _notes = value; Changed(); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

public static class CheckCatalog
{
    public static readonly string[] Names = [
        "바탕화면 아이콘 표시", "아이콘 클릭 및 실행", "아이콘 드래그", "바탕화면 우클릭 메뉴",
        "일반 프로그램 창이 테스트 창을 가리는가", "Win+D 후 바탕화면 복귀", "파일 탐색기(Explorer) 재시작 후 재배치",
        "해상도 변경 후 표시", "멀티모니터 위치", "앱 종료 후 바탕화면 복구",
        "테스트 화면 출력(검은색·투명 화면 여부)", "크기 변경 후 다시 그리기", "DPI 변경 후 출력", "부모 변경 후 출력"
    ];
}
