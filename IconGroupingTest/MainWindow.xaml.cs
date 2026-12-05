using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using DesktopShell;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace IconGroupingTest;

public partial class MainWindow : Window
{
    private const string ItemFormat = "IconGroupingTest.Item";
    private readonly string _statePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IconGroupingTest", "groups.json");
    private readonly List<GroupModel> _groups = [];
    private readonly List<ItemModel> _items = [];
    private bool _movingGroup;
    private Point _moveOrigin;
    private GroupModel? _movingModel;
    private DesktopOverlayProbe? _overlay;
    private DesktopIconVisibilityProbe.Session? _desktopIconSession;
    private DesktopIconRecoveryWatchdog? _recoveryWatchdog;
    private uint _taskbarCreatedMessage;
    private bool _explorerRecoveryInProgress;

    public MainWindow()
    {
        InitializeComponent();
        _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource source) source.AddHook(WindowMessageHook);
        };
        LoadState();
        RenderAll();
        StatusText.Text = $"저장: {_statePath}";
        Closing += (_, _) =>
        {
            if (_desktopIconSession is not null)
            {
                try
                {
                    var result = _desktopIconSession.Restore();
                    DesktopIconStatus("종료 시 자동 복원: " + result);
                    _desktopIconSession = null;
                    _recoveryWatchdog?.MarkRestored();
                    _recoveryWatchdog = null;
                }
                catch (Exception ex)
                {
                    DesktopIconStatus("종료 시 복원 실패: " + ex);
                    MessageBox.Show("바탕화면 아이콘 자동 복원에 실패했습니다. 바탕화면에서 우클릭 → 보기 → 바탕 화면 아이콘 표시를 선택하세요.\n\n" + ex.Message,
                        "바탕화면 아이콘 복원 확인", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            _overlay?.Dispose(); _overlay = null; SaveState();
        };
    }

    private IntPtr WindowMessageHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMessage != 0 && unchecked((uint)message) == _taskbarCreatedMessage)
        {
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
            if (_desktopIconSession is null && _overlay is null) return;

            for (var attempt = 1; attempt <= 5; attempt++)
            {
                await Task.Delay(attempt == 1 ? 750 : 1000);
                try
                {
                    if (_desktopIconSession is not null)
                    {
                        var result = _desktopIconSession.Restore();
                        _desktopIconSession = null;
                        _recoveryWatchdog?.MarkRestored();
                        _recoveryWatchdog = null;
                        DesktopIconStatus($"Explorer 재시작 후 기본 아이콘 복원: {result}");
                    }

                    _overlay?.Dispose();
                    _overlay = null;
                    DesktopIconStatus("Explorer가 재시작되어 테스트 오버레이를 종료했습니다. 기본 아이콘은 복원됐으며, 오버레이는 다시 시작해야 합니다.");
                    return;
                }
                catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or IOException)
                {
                    DesktopIconStatus($"Explorer 복구 {attempt}/5회 시도 실패: {ex.Message}");
                }
            }

            MessageBox.Show(this,
                "Explorer 재시작 후 바탕화면 아이콘을 자동 복원하지 못했습니다. 바탕화면에서 우클릭 → 보기 → 바탕 화면 아이콘 표시를 확인하세요.",
                "바탕화면 복구 확인", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _explorerRecoveryInProgress = false;
        }
    }

    private void InspectDesktopIcons_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var state = DesktopIconFlagProbe.Inspect();
            var visibility = (state.FolderFlags & 0x1000) == 0 ? "표시" : "숨김";
            var message = $"검사 완료: Progman=0x{state.Progman.ToInt64():X}, ShellWindow=0x{state.ShellWindow.ToInt64():X}, 아이콘 수={state.ItemCount}, FolderFlags=0x{state.FolderFlags:X}, ViewOptions=0x{state.ViewOptions:X}, 기본 아이콘={visibility}";
            DesktopIconStatus(message);
        }
        catch (Exception ex) { DesktopIconFailure("상태 확인 실패", ex); }
    }

    private void HideDesktopIcons_Click(object sender, RoutedEventArgs e)
    {
        if (_desktopIconSession is not null) { DesktopIconStatus("임시 숨김 세션이 이미 있습니다. 먼저 복원하세요."); return; }
        try
        {
            _recoveryWatchdog = DesktopIconRecoveryWatchdog.Start();
            _desktopIconSession = DesktopIconVisibilityProbe.Hide();
            DesktopIconStatus($"Explorer 기본 아이콘을 임시 숨김 처리했습니다. 방법={_desktopIconSession.HideMethod}. 앱 강제 종료 시 복구 감시자가 복원을 시도합니다.");
        }
        catch (Exception ex)
        {
            try
            {
                _recoveryWatchdog?.MarkRestored();
                _recoveryWatchdog = null;
            }
            catch (Exception cleanupException) when (cleanupException is IOException or UnauthorizedAccessException)
            {
                DesktopIconFailure("복구 감시 표식 정리 실패", cleanupException);
            }
            DesktopIconFailure("임시 숨김 실패", ex);
        }
    }

    private void RestoreDesktopIcons_Click(object sender, RoutedEventArgs e)
    {
        if (_desktopIconSession is null) { DesktopIconStatus("이 프로그램에서 시작한 임시 숨김 세션이 없습니다."); return; }
        try
        {
            DesktopIconStatus(_desktopIconSession.Restore());
            _desktopIconSession = null;
            _recoveryWatchdog?.MarkRestored();
            _recoveryWatchdog = null;
        }
        catch (Exception ex) { DesktopIconFailure("복원 실패(세션 유지, 다시 시도 가능)", ex); }
    }

    private void DesktopIconStatus(string message)
    {
        StatusText.Text = message;
        try
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IconGroupingTest", "Logs");
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "desktop-icon-probe.jsonl"), JsonSerializer.Serialize(new { At = DateTimeOffset.Now, Message = message }) + Environment.NewLine);
        }
        catch { }
    }

    private void DesktopIconFailure(string operation, Exception exception)
    {
        DesktopIconStatus($"{operation}: {exception.GetType().Name}: {exception.Message}");
        try
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IconGroupingTest", "Logs");
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "desktop-icon-probe.jsonl"), JsonSerializer.Serialize(new { At = DateTimeOffset.Now, Operation = operation, Exception = exception.ToString() }) + Environment.NewLine);
        }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string message);

    private async void StartOverlay_Click(object sender, RoutedEventArgs e)
    {
        if (_overlay is not null) { StatusText.Text = "오버레이가 이미 실행 중입니다."; return; }
        try
        {
            _overlay = new DesktopOverlayProbe(message => Dispatcher.BeginInvoke(new Action(() =>
            {
                OverlayStatus(message);
                if (message.StartsWith("Overlay HWND destroyed", StringComparison.Ordinal)) _overlay = null;
            })));
            var result = await _overlay.StartAsync();
            OverlayStatus(result);
        }
        catch (Exception ex)
        {
            _overlay?.Dispose(); _overlay = null;
            OverlayStatus("오버레이 시작 실패: " + ex.Message);
        }
    }

    private async void StartDesktopGroupProbe_Click(object sender, RoutedEventArgs e)
    {
        if (_overlay is not null) { DesktopIconStatus("오버레이가 이미 실행 중입니다. 먼저 제거하세요."); return; }
        var dialog = new OpenFileDialog
        {
            Title = "바탕화면 테스트 아이콘으로 사용할 파일 또는 바로가기 선택",
            CheckFileExists = true,
            Multiselect = false,
            Filter = "모든 파일 (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            _overlay = new DesktopOverlayProbe(message => Dispatcher.BeginInvoke(new Action(() =>
            {
                OverlayStatus(message);
                if (message.StartsWith("Overlay HWND destroyed", StringComparison.Ordinal)) _overlay = null;
            })));
            OverlayStatus(await _overlay.StartAsync(dialog.FileName));
        }
        catch (Exception ex)
        {
            _overlay?.Dispose(); _overlay = null;
            OverlayStatus("실제 아이콘 그룹 통합 테스트 시작 실패: " + ex.Message);
        }
    }

    private async void StartShellSelectionProbe_Click(object sender, RoutedEventArgs e)
    {
        if (_overlay is not null) { DesktopIconStatus("오버레이가 이미 실행 중입니다. 먼저 제거하세요."); return; }
        List<DesktopShellItem>? desktopItems = null;
        DesktopShellItem[]? selectedItems = null;
        var selectionTransferred = false;
        try
        {
            desktopItems = DesktopShellNamespace.EnumerateItems();
            if (desktopItems.Count == 0)
            {
                OverlayStatus("바탕화면 namespace에서 선택할 수 있는 파일/폴더/바로가기를 찾지 못했습니다.");
                return;
            }

            selectedItems = SelectDesktopShellItems(desktopItems);
            if (selectedItems is null) return;

            var selectedSet = selectedItems.ToHashSet();
            foreach (var item in desktopItems.Where(item => !selectedSet.Contains(item))) item.Dispose();

            _overlay = new DesktopOverlayProbe(message => Dispatcher.BeginInvoke(new Action(() =>
            {
                OverlayStatus(message);
                if (message.StartsWith("Overlay HWND destroyed", StringComparison.Ordinal)) _overlay = null;
            })));
            var startTask = _overlay.StartSelectionAsync(selectedItems);
            selectionTransferred = true;
            OverlayStatus(await startTask);
        }
        catch (Exception ex)
        {
            _overlay?.Dispose(); _overlay = null;
            OverlayStatus("Shell 메뉴·다중 선택 검증 시작 실패: " + ex.Message);
        }
        finally
        {
            if (desktopItems is not null)
            {
                foreach (var item in desktopItems)
                {
                    if (!selectionTransferred || selectedItems is null || !selectedItems.Contains(item)) item.Dispose();
                }
            }
        }
    }

    private DesktopShellItem[]? SelectDesktopShellItems(IReadOnlyList<DesktopShellItem> items)
    {
        var picker = new Window
        {
            Title = "바탕화면 Shell 항목 선택",
            Width = 720,
            Height = 520,
            MinWidth = 520,
            MinHeight = 360,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.CanResizeWithGrip
        };
        var layout = new DockPanel();
        var instructions = new TextBlock
        {
            Text = "실제 바탕화면의 파일·폴더·바로가기를 선택하세요. Ctrl/Shift로 여러 항목을 선택할 수 있으며 최대 9개까지 검증합니다.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12)
        };
        DockPanel.SetDock(instructions, Dock.Top);
        layout.Children.Add(instructions);

        var list = new ListBox { SelectionMode = SelectionMode.Extended, Margin = new Thickness(12, 0, 12, 12) };
        foreach (var item in items) list.Items.Add(item);
        layout.Children.Add(list);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(12, 0, 12, 12)
        };
        var start = new Button { Content = "선택 항목으로 시작", IsDefault = true, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
        start.Click += (_, _) =>
        {
            if (list.SelectedItems.Count == 0)
            {
                MessageBox.Show(picker, "바탕화면 항목을 하나 이상 선택하세요.", "항목 선택", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (list.SelectedItems.Count > 9)
            {
                MessageBox.Show(picker, "이 검증 화면은 최대 9개 항목까지 지원합니다.", "항목 선택", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            picker.DialogResult = true;
        };
        var cancel = new Button { Content = "취소", IsCancel = true, Padding = new Thickness(12, 6, 12, 6) };
        cancel.Click += (_, _) => picker.DialogResult = false;
        buttons.Children.Add(start);
        buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);

        picker.Content = layout;
        if (picker.ShowDialog() != true) return null;
        return list.SelectedItems.Cast<DesktopShellItem>().ToArray();
    }

    private void StopOverlay_Click(object sender, RoutedEventArgs e)
    {
        if (_overlay is null) { OverlayStatus("실행 중인 오버레이가 없습니다."); return; }
        _overlay.Dispose();
        OverlayStatus("오버레이 제거를 요청했습니다. Explorer 창/설정은 수정하지 않았습니다.");
    }

    private void OverlayStatus(string message)
    {
        StatusText.Text = message;
        try
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IconGroupingTest", "Logs");
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "overlay-probe.jsonl"), JsonSerializer.Serialize(new { At = DateTimeOffset.Now, Message = message }) + Environment.NewLine);
        }
        catch { }
    }

    private void AddGroup_Click(object sender, RoutedEventArgs e)
    {
        var group = new GroupModel { Name = $"새 그룹 {_groups.Count + 1}", X = 260 + (_groups.Count % 3) * 280, Y = 20 + (_groups.Count / 3) * 280 };
        _groups.Add(group);
        SaveState(); RenderAll();
    }

    private void AddItems_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "아이콘으로 표시할 파일 또는 바로가기 선택", Multiselect = true, CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) AddPaths(dialog.FileNames, null);
    }

    private void ImportDesktop_Click(object sender, RoutedEventArgs e)
    {
        var paths = new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) }
            .Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(p => Directory.EnumerateFileSystemEntries(p)).ToArray();
        AddPaths(paths, null);
    }

    private void AddPaths(IEnumerable<string> paths, GroupModel? target)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changed = 0;
        foreach (var path in paths.Where(File.Exists).Concat(paths.Where(Directory.Exists)))
        {
            if (!seen.Add(NormalizePath(path))) continue;
            var existing = _items.FirstOrDefault(i => string.Equals(NormalizePath(i.Path), NormalizePath(path), StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                // Explorer file drops represent a move into/out of a virtual group when this path is already known.
                if (target is not null && existing.GroupId != target.Id)
                {
                    existing.GroupId = target.Id;
                    SetNextItemPosition(existing, target);
                    changed++;
                }
                continue;
            }
            var n = target is null ? _items.Count(i => i.GroupId is null) : _items.Count(i => i.GroupId == target.Id);
            _items.Add(new ItemModel { Path = path, Name = Path.GetFileNameWithoutExtension(path), GroupId = target?.Id, X = 10 + (n % 2) * 100, Y = 8 + (n / 2) * 104 });
            changed++;
        }
        SaveState(); RenderAll();
        StatusText.Text = $"{changed}개 항목 추가/이동 · 원본 파일은 이동하지 않음";
    }

    private void SetNextItemPosition(ItemModel item, GroupModel? group)
    {
        var n = _items.Count(i => i.GroupId == group?.Id);
        item.X = 10 + (n % 2) * 100;
        item.Y = 8 + (n / 2) * 104;
    }

    private static string NormalizePath(string path) { try { return Path.GetFullPath(path); } catch { return path; } }

    private void RenderAll()
    {
        DesktopItems.Children.Clear();
        foreach (var item in _items.Where(i => i.GroupId is null)) DesktopItems.Children.Add(CreateItemView(item));
        foreach (var group in _groups) RenderGroup(group);
    }

    private void RenderGroup(GroupModel model)
    {
        var existing = Workspace.Children.OfType<FrameworkElement>().FirstOrDefault(e => ReferenceEquals(e.Tag, model));
        if (existing is not null) Workspace.Children.Remove(existing);
        var outer = new Border { Width = model.Width, Height = model.Collapsed ? 42 : model.Height, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromRgb(96, 129, 167)), Background = new SolidColorBrush(Color.FromArgb(235, 41, 53, 68)), Tag = model, AllowDrop = true };
        outer.Drop += (_, e) => DropItem(e, model, outer);
        var root = new Grid(); root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) }); root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var header = new DockPanel { Background = new SolidColorBrush(Color.FromRgb(49, 66, 86)), Cursor = Cursors.SizeAll };
        var collapse = new Button { Content = model.Collapsed ? "+" : "−", Width = 34, Margin = new Thickness(3) }; DockPanel.SetDock(collapse, Dock.Right);
        collapse.Click += (_, _) => { model.Collapsed = !model.Collapsed; SaveState(); RenderGroup(model); };
        var title = new TextBlock { Text = model.Name, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        header.Children.Add(collapse); header.Children.Add(title); header.MouseLeftButtonDown += (_, e) => { _movingGroup = true; _movingModel = model; _moveOrigin = e.GetPosition(Workspace); header.CaptureMouse(); e.Handled = true; };
        header.MouseMove += (_, e) => { if (_movingGroup && ReferenceEquals(_movingModel, model) && e.LeftButton == MouseButtonState.Pressed) { var p = e.GetPosition(Workspace); model.X = Math.Max(0, model.X + p.X - _moveOrigin.X); model.Y = Math.Max(0, model.Y + p.Y - _moveOrigin.Y); _moveOrigin = p; Canvas.SetLeft(outer, model.X); Canvas.SetTop(outer, model.Y); } };
        header.MouseLeftButtonUp += (_, _) => { _movingGroup = false; _movingModel = null; header.ReleaseMouseCapture(); SaveState(); };
        var context = new ContextMenu();
        var rename = new MenuItem { Header = "이름 변경" }; rename.Click += (_, _) => RenameGroup(model);
        var delete = new MenuItem { Header = "그룹 삭제 (항목은 바탕화면으로 반환)" }; delete.Click += (_, _) => { _groups.Remove(model); foreach (var item in _items.Where(i => i.GroupId == model.Id)) item.GroupId = null; SaveState(); RenderAll(); };
        context.Items.Add(rename); context.Items.Add(delete); outer.ContextMenu = context;
        root.Children.Add(header);
        var inner = new Canvas { AllowDrop = true, Background = Brushes.Transparent, ClipToBounds = true };
        inner.Drop += (_, e) => DropItem(e, model, inner);
        foreach (var item in _items.Where(i => i.GroupId == model.Id)) inner.Children.Add(CreateItemView(item));
        Grid.SetRow(inner, 1); root.Children.Add(inner);
        if (model.Collapsed) inner.Visibility = Visibility.Collapsed;
        outer.Child = root;
        var resize = new Thumb { Width = 18, Height = 18, Cursor = Cursors.SizeNWSE, Background = new SolidColorBrush(Color.FromRgb(119, 160, 204)), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 3, 3) };
        resize.DragDelta += (_, e) => { model.Width = Math.Max(210, model.Width + e.HorizontalChange); model.Height = Math.Max(170, model.Height + e.VerticalChange); outer.Width = model.Width; outer.Height = model.Height; SaveState(); };
        Grid.SetRow(resize, 1); root.Children.Add(resize);
        Canvas.SetLeft(outer, model.X); Canvas.SetTop(outer, model.Y); Workspace.Children.Add(outer);
    }

    private void RenameGroup(GroupModel group)
    {
        var box = new TextBox { Text = group.Name, Width = 300, Margin = new Thickness(8) };
        var panel = new StackPanel(); panel.Children.Add(new TextBlock { Text = "그룹 이름", Margin = new Thickness(8, 8, 8, 0) }); panel.Children.Add(box);
        var window = new Window { Title = "그룹 이름 변경", Content = panel, Width = 350, Height = 130, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) window.DialogResult = true; };
        if (window.ShowDialog() == true && !string.IsNullOrWhiteSpace(box.Text)) { group.Name = box.Text.Trim(); SaveState(); RenderGroup(group); }
    }

    private FrameworkElement CreateItemView(ItemModel item)
    {
        var stack = new StackPanel { Width = 92, Height = 96, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = true };
        var image = new Image { Width = 42, Height = 42, Stretch = Stretch.Uniform, Source = ShellIcon.Load(item.Path), HorizontalAlignment = HorizontalAlignment.Center };
        var label = new TextBlock { Text = item.Name, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxHeight = 40, Foreground = Brushes.White, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        stack.Children.Add(image); stack.Children.Add(label);
        var host = new Border { Width = 96, Height = 100, CornerRadius = new CornerRadius(4), Background = Brushes.Transparent, Child = stack, Tag = item };
        host.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) { Launch(item.Path); e.Handled = true; } };
        host.MouseMove += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) { var data = new DataObject(ItemFormat, item); DragDrop.DoDragDrop(host, data, DragDropEffects.Move); } };
        host.AllowDrop = true;
        if (item.GroupId is null) { Canvas.SetLeft(host, item.X); Canvas.SetTop(host, item.Y); }
        else { Canvas.SetLeft(host, item.X); Canvas.SetTop(host, item.Y); }
        return host;
    }

    private void DropItem(DragEventArgs e, GroupModel? target, FrameworkElement surface)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop)) { AddPaths((string[])e.Data.GetData(DataFormats.FileDrop)!, target); e.Handled = true; return; }
        if (!e.Data.GetDataPresent(ItemFormat)) return;
        var item = (ItemModel)e.Data.GetData(ItemFormat)!; item.GroupId = target?.Id;
        var p = e.GetPosition(surface);
        item.X = Math.Max(4, Math.Min(p.X - 48, target is null ? 110 : (target.Width - 100)));
        item.Y = Math.Max(4, p.Y - 48);
        SaveState(); RenderAll(); StatusText.Text = target is null ? $"'{item.Name}' 항목을 그룹 밖으로 이동" : $"'{item.Name}' 항목을 '{target.Name}' 그룹에 배치";
        e.Handled = true;
    }

    private void DesktopArea_Drop(object sender, DragEventArgs e) => DropItem(e, null, DesktopItems);
    private void Workspace_Drop(object sender, DragEventArgs e) => DropItem(e, null, DesktopItems);

    private void Launch(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) { MessageBox.Show(this, "원본 항목을 찾을 수 없습니다:\n" + path, "항목 없음", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "실행 실패", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void LoadState()
    {
        try
        {
            if (!File.Exists(_statePath)) return;
            var state = JsonSerializer.Deserialize<StoreModel>(File.ReadAllText(_statePath));
            if (state is null) return;
            _groups.AddRange(state.Groups); _items.AddRange(state.Items);
            foreach (var item in _items) if (string.IsNullOrWhiteSpace(item.Name)) item.Name = Path.GetFileNameWithoutExtension(item.Path);
        }
        catch (Exception ex) { MessageBox.Show(this, $"저장 상태를 읽지 못했습니다. 빈 상태로 시작합니다.\n{ex.Message}", "상태 불러오기", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void SaveState()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            var temp = _statePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new StoreModel { Groups = _groups, Items = _items }, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, _statePath, true);
        }
        catch (Exception ex) { StatusText.Text = "저장 실패: " + ex.Message; }
    }
}

public sealed class StoreModel { public List<GroupModel> Groups { get; set; } = []; public List<ItemModel> Items { get; set; } = []; }
public sealed class GroupModel { public Guid Id { get; set; } = Guid.NewGuid(); public string Name { get; set; } = "그룹"; public double X { get; set; } public double Y { get; set; } public double Width { get; set; } = 250; public double Height { get; set; } = 230; public bool Collapsed { get; set; } }
public sealed class ItemModel { public string Path { get; set; } = ""; public string Name { get; set; } = ""; public Guid? GroupId { get; set; } public double X { get; set; } public double Y { get; set; } }

internal static class ShellIcon
{
    private const uint SHGFI_ICON = 0x100, SHGFI_LARGEICON = 0, SHGFI_USEFILEATTRIBUTES = 0x10;
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct SHFILEINFO { public IntPtr hIcon; public int iIcon; public uint dwAttributes; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SHGetFileInfo(string path, uint attributes, out SHFILEINFO info, uint size, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    public static ImageSource? Load(string path)
    {
        var exists = File.Exists(path) || Directory.Exists(path);
        if (SHGetFileInfo(path, exists ? 0u : 0x10u, out var info, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_ICON | SHGFI_LARGEICON | (exists ? 0u : SHGFI_USEFILEATTRIBUTES)) == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
        try { var source = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(48, 48)); source.Freeze(); return source; }
        finally { DestroyIcon(info.hIcon); }
    }
}
