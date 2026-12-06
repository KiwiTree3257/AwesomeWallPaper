using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using CanvasLine = System.Windows.Shapes.Line;
using CanvasPolyline = System.Windows.Shapes.Polyline;
using CanvasRectangle = System.Windows.Shapes.Rectangle;
using Microsoft.Win32;
using DesktopShell;
using DesktopHub.Models;
using DesktopHub.Services;

namespace DesktopHub;

public partial class MainWindow : Window
{
    private const int OverlayToggleHotKeyId = 0xD351;
    private const uint ModAlt = 0x0001, ModControl = 0x0002, ModNoRepeat = 0x4000;
    private const int WmHotKey = 0x0312;
    private const uint VkH = 0x48;
    private readonly App _app;
    private bool _isInitializingAppearance;
    private readonly Button[] _navigationButtons;
    private readonly FrameworkElement[] _pages;
    private readonly ObservableCollection<WallpaperItem> _wallpapers = [];
    private readonly DispatcherTimer _slideshowTimer = new();
    private readonly DispatcherTimer _unityStateTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _desktopOcclusionTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _unityAudioTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer _desktopChangeRefreshTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private readonly List<FileSystemWatcher> _desktopDirectoryWatchers = [];
    private readonly DesktopWallpaperRenderer _wallpaperRenderer = new();
    private readonly WindowsMediaSessionReader _mediaSessionReader = new();
    private WallpaperItem? _activeRenderedWallpaper;
    private WallpaperItem? _activeSlideshowWallpaper;
    private int _slideshowIndex;
    private readonly ObservableCollection<DesktopGroup> _groups = [];
    private readonly ObservableCollection<DesktopItemRow> _desktopItems = [];
    private readonly ICollectionView _desktopItemsView;
    private DesktopGroupState _groupState = new();
    private DesktopGroup? _selectedGroup;
    private bool _groupStoreReady;
    private bool _groupStateDirty;
    private string? _groupStoreError;
    private string? _groupSaveError;
    private string? _selectedWallpaper;
    private DesktopOverlayProbe? _overlay;
    private bool _overlayHidden;
    private DesktopIconVisibilityProbe.Session? _desktopIconSession;
    private DesktopIconRecoveryWatchdog? _recoveryWatchdog;
    private Window? _desktopOverlayContextMenu;
    private bool _desktopOverlayContextMenuIsClosing;
    private uint _taskbarCreatedMessage;
    private bool _explorerRecoveryInProgress;
    private bool _isRefreshingDesktopItems;
    private bool _isArrangingIcons;
    private bool _isStartingOverlay;
    private bool _isChangingSnapSetting;
    private bool _isInitializingLayoutSettings = true;
    private bool _isChangingLayoutSettings;
    private bool _isRefreshingOverlayItems;
    private bool _isRefreshingDesktopItemView;
    private HwndSource? _windowMessageSource;
    private bool _overlayToggleHotKeyRegistered;
    private bool _unityStateCaptureInProgress;
    private int _desktopOcclusionScanInProgress;
    private bool? _lastDesktopOccluded;
    private DateTimeOffset _lastUnityResourceSampleAt;
    private TimeSpan? _lastUnityProcessCpuTime;
    private string? _desktopResourceLogPath;
    private readonly List<UnityResourceSample> _unityResourceSamples = [];
    private WindowsAudioLevelCapture? _audioLevelCapture;
    private bool _isInitializingHubSettings;
    private bool _isRestoringDesktopSession;
    private bool _suppressUnityOptionPersistence;

    public MainWindow()
    {
        InitializeComponent();
        var workArea = SystemParameters.WorkArea;
        MaxWidth = workArea.Width;
        MaxHeight = workArea.Height;
        Width = Math.Min(Width, workArea.Width);
        Height = Math.Min(Height, workArea.Height);
        MinWidth = Math.Min(MinWidth, workArea.Width);
        MinHeight = Math.Min(MinHeight, workArea.Height);
        _app = (App)Application.Current;
        _isInitializingHubSettings = true;
        StartWithWindowsCheckBox.IsChecked = _app.HubSettings.StartWithWindows;
        StartupRestoreDelaySlider.Value = Math.Clamp(_app.HubSettings.StartupRestoreDelaySeconds, 0, 180);
        StartupRestoreDelayValue.Text = $"{(int)StartupRestoreDelaySlider.Value}초";
        StartupRestoreDelaySlider.ValueChanged += StartupRestoreDelaySlider_ValueChanged;
        _isInitializingHubSettings = false;
        AppBehaviorStatusText.Text = _app.HubSettings.StartWithWindows
            ? "Windows 로그인 자동 시작 설정됨"
            : "Windows 로그인 자동 시작 꺼짐";
        _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource source)
            {
                _windowMessageSource = source;
                source.AddHook(WindowMessageHook);
            }
        };
        Closing += MainWindow_Closing;
        Loaded += MainWindow_Loaded;
        Closed += (_, _) => _app.Shutdown();
        _navigationButtons = [OverviewNav, GroupsNav, WallpaperNav, AppearanceNav];
        _pages = [OverviewPage, GroupsPage, WallpaperPage, AppearancePage];
        WallpaperLibraryList.ItemsSource = _wallpapers;
        LoadWallpapers();
        SlideshowIntervalPicker.SelectedIndex = 1;
        _wallpaperRenderer.PlaybackError += message => Dispatcher.BeginInvoke(new Action(() =>
        {
            _desktopOcclusionTimer.Stop();
            UnityResourceChartPanel.Visibility = Visibility.Collapsed;
            _wallpaperRenderer.Stop();
            _activeRenderedWallpaper = null;
            StopSlideshowButton.IsEnabled = false;
            WallpaperStatusText.Text = message;
        }));
        _wallpaperRenderer.PlaybackEnded += message => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_activeRenderedWallpaper is null) return;
            _desktopOcclusionTimer.Stop();
            UnityResourceChartPanel.Visibility = Visibility.Collapsed;
            _wallpaperRenderer.Stop();
            _activeRenderedWallpaper = null;
            StopSlideshowButton.IsEnabled = false;
            WallpaperStatusText.Text = message;
        }));
        _slideshowTimer.Tick += (_, _) => AdvanceSlideshow();
        _unityStateTimer.Tick += async (_, _) => await PublishUnityStateAsync();
        _desktopOcclusionTimer.Tick += DesktopOcclusionTimer_Tick;
        _unityAudioTimer.Tick += (_, _) => PublishUnityAudio();
        _desktopChangeRefreshTimer.Tick += DesktopChangeRefreshTimer_Tick;

        _desktopItemsView = CollectionViewSource.GetDefaultView(_desktopItems);
        _desktopItemsView.Filter = FilterDesktopItem;
        DesktopItemsFilterPicker.SelectedIndex = 0;
        GroupsList.ItemsSource = _groups;
        DesktopItemsList.ItemsSource = _desktopItemsView;
        LoadDesktopGroups();
        LoadAppearanceIntoControls();
        SetPage(0);
        StartDesktopDirectoryWatchers();
        _ = RefreshDesktopItemsAsync();
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= MainWindow_Loaded;
        var settings = _app.HubSettings;
        if (!settings.ResumeDesktopOverlayOnLogin && settings.ActiveWallpaperId is null) return;

        if (_app.IsBackgroundLaunch && settings.StartupRestoreDelaySeconds > 0)
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(settings.StartupRestoreDelaySeconds, 0, 180)));

        _isRestoringDesktopSession = true;
        try
        {
            if (settings.ResumeDesktopOverlayOnLogin)
            {
                try
                {
                    await StartOverlayAsync();
                }
                catch (Exception ex)
                {
                    OverlayStatusText.Text = $"로그인 후 오버레이 복원 실패: {ex.Message}";
                }
            }

            if (settings.ActiveWallpaperId is Guid activeId)
            {
                var wallpaper = _wallpapers.FirstOrDefault(candidate => candidate.Id == activeId);
                if (wallpaper is null)
                {
                    WallpaperStatusText.Text = "마지막 배경화면 설정을 찾을 수 없습니다. 라이브러리에서 다시 선택해 주세요.";
                }
                else
                {
                    try
                    {
                        WallpaperLibraryList.SelectedItem = wallpaper;
                        ResetWallpaperPreview();
                        await ApplyWallpaperAsync(wallpaper);
                    }
                    catch (Exception ex)
                    {
                        WallpaperStatusText.Text = $"로그인 후 배경화면 복원 실패: {ex.Message}";
                    }
                }
            }

        }
        catch (Exception ex)
        {
            WallpaperStatusText.Text = $"로그인 후 데스크톱 복원 실패: {ex.Message}";
        }
        finally
        {
            _isRestoringDesktopSession = false;
        }

    }

    private void LoadDesktopGroups()
    {
        try
        {
            _groupState = _app.DesktopGroupStore.Load();
            SnapToGridCheckBox.IsChecked = _groupState.SnapToGrid;
            SelectComboTag(GridSpacingPicker, _groupState.GridSpacing);
            SelectComboTag(IconSizePicker, _groupState.IconSize);
            SelectComboTag(SortOrderPicker, (int)_groupState.SortOrder);
            SelectComboTag(SortCriteriaPicker, (int)_groupState.SortCriteria);
            SelectComboTag(ArrangeDirectionPicker, (int)_groupState.ArrangeDirection);
            _isInitializingLayoutSettings = false;
            foreach (var group in _groupState.Groups) _groups.Add(group);
            _groupStoreReady = true;
            var desktopSize = GetDesktopPixelSize();
            var positionsAssigned = DesktopGroupLayoutService.AssignMissingPositions(
                _groups,
                desktopSize.Width,
                desktopSize.Height);
            if (positionsAssigned)
            {
                SaveGroupChanges("저장된 그룹의 초기 위치를 배정했습니다.");
            }
            UpdateOverviewGroupCount();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
        {
            _groupStoreError = ex.Message;
            DesktopGroupCount.Text = "—";
            DesktopGroupCountStatus.Text = "불러오기 실패";
            DesktopGroupCountStatus.ToolTip = ex.Message;
            GroupStatusText.Text = $"저장된 그룹을 불러오지 못했습니다. 그룹 변경은 비활성화됩니다. {ex.Message}";
            SetGroupControlsEnabled(false);
        }
    }

    private async Task RefreshDesktopItemsAsync(bool rethrowShellErrors = false)
    {
        if (_isRefreshingDesktopItems) return;
        _isRefreshingDesktopItems = true;
        UpdateOverlayControls(_overlay is not null);
        List<DesktopShellItem>? shellItems = null;
        try
        {
            var selectedPaths = DesktopItemsList.SelectedItems.Cast<DesktopItemRow>()
                .Select(item => item.Path).ToHashSet(PathComparer);
            shellItems = await EnumerateDesktopShellItemsAsync();
            var rows = shellItems.Select(item => new DesktopItemRow(item.Name, item.Path, true)).ToList();
            var availablePaths = new HashSet<string>(rows.Select(item => item.Path), StringComparer.OrdinalIgnoreCase);
            var savedPaths = _groups.SelectMany(group => group.ItemPaths).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var path in savedPaths.Where(path => !availablePaths.Contains(path)))
            {
                rows.Add(new DesktopItemRow(Path.GetFileName(path), path, false));
            }
            rows.Sort((left, right) => StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name));

            _desktopItems.Clear();
            foreach (var row in rows) _desktopItems.Add(row);
            foreach (var row in rows.Where(row => selectedPaths.Contains(row.Path)))
                DesktopItemsList.SelectedItems.Add(row);
            DesktopItemCount.Text = shellItems.Count.ToString();
            DesktopItemCountStatus.Text = "실제 Desktop Shell 항목";
            DesktopItemCountStatus.ToolTip = null;
            UpdateItemGroupLabels();
            GroupStatusText.Text = _groupStoreError is not null
                ? $"그룹 저장소를 사용할 수 없습니다: {_groupStoreError}"
                : _groupStateDirty
                    ? $"그룹 변경을 저장하지 못했습니다: {_groupSaveError}"
                    : $"바탕화면 항목 {shellItems.Count}개를 불러왔습니다.";
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            DesktopItemCount.Text = "—";
            DesktopItemCountStatus.Text = "조회 실패";
            DesktopItemCountStatus.ToolTip = ex.Message;
            if (rethrowShellErrors) throw;
            GroupStatusText.Text = $"바탕화면 항목 조회에 실패했습니다: {ex.Message}";
        }
        finally
        {
            if (shellItems is not null)
            {
                foreach (var item in shellItems) item.Dispose();
            }
            _isRefreshingDesktopItems = false;
            UpdateOverlayControls(_overlay is not null);
        }
    }

    private void StartDesktopDirectoryWatchers()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
        };
        foreach (var root in roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var watcher = new FileSystemWatcher(root)
                {
                    Filter = "*",
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                    InternalBufferSize = 16 * 1024,
                    EnableRaisingEvents = false
                };
                watcher.Created += DesktopDirectoryWatcher_Changed;
                watcher.Deleted += DesktopDirectoryWatcher_Changed;
                watcher.Renamed += DesktopDirectoryWatcher_Renamed;
                watcher.Changed += DesktopDirectoryWatcher_Changed;
                watcher.Error += DesktopDirectoryWatcher_Error;
                watcher.EnableRaisingEvents = true;
                _desktopDirectoryWatchers.Add(watcher);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                DesktopWatchStatusText.Text = $"바탕화면 변경 감시 시작 실패: {ex.Message}";
            }
        }
        if (_desktopDirectoryWatchers.Count > 0)
            DesktopWatchStatusText.Text = "바탕화면 파일 추가·삭제·이름 변경을 감시 중이며, 목록과 실행 중인 오버레이에 자동 반영합니다.";
        else
            DesktopWatchStatusText.Text = "바탕화면 폴더를 감시하지 못했습니다. 새로고침 버튼으로 목록을 갱신할 수 있습니다.";
    }

    private void DesktopDirectoryWatcher_Changed(object sender, FileSystemEventArgs e) => QueueDesktopChangeRefresh();
    private void DesktopDirectoryWatcher_Renamed(object sender, RenamedEventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            _ = Dispatcher.BeginInvoke(new Action(() => PreserveDesktopItemRename(e.OldFullPath, e.FullPath)));
        QueueDesktopChangeRefresh();
    }
    private void DesktopDirectoryWatcher_Error(object sender, ErrorEventArgs e) => QueueDesktopChangeRefresh();

    private void PreserveDesktopItemRename(string oldPath, string newPath)
    {
        if (!_groupStoreReady || string.IsNullOrWhiteSpace(oldPath) || string.IsNullOrWhiteSpace(newPath)) return;
        var changed = false;
        foreach (var group in _groups)
        {
            var index = group.ItemPaths.FindIndex(path => PathComparer.Equals(path, oldPath));
            if (index < 0) continue;
            if (!group.ItemPaths.Contains(newPath, PathComparer)) group.ItemPaths[index] = newPath;
            else group.ItemPaths.RemoveAt(index);
            if (group.ItemPositions.Remove(oldPath, out var itemPosition))
                group.ItemPositions[newPath] = itemPosition;
            changed = true;
            group.NotifyItemsChanged();
        }
        if (_groupState.DesktopItemPositions.Remove(oldPath, out var desktopPosition))
        {
            _groupState.DesktopItemPositions[newPath] = desktopPosition;
            changed = true;
        }
        if (!changed) return;
        UpdateItemGroupLabels();
        GroupsList.Items.Refresh();
        SaveGroupChanges($"바탕화면 항목 이름 변경을 그룹 배정에 반영했습니다: {Path.GetFileName(newPath)}");
        if (_overlay is not null) _ = UpdateOverlayGroupsAsync();
    }

    private void QueueDesktopChangeRefresh()
    {
        if (_shutdownInProgress || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            _desktopChangeRefreshTimer.Stop();
            _desktopChangeRefreshTimer.Start();
        }));
    }

    private async void DesktopChangeRefreshTimer_Tick(object? sender, EventArgs e)
    {
        _desktopChangeRefreshTimer.Stop();
        if (_shutdownInProgress) return;
        if (_isStartingOverlay || _explorerRecoveryInProgress || _isRefreshingDesktopItems || _isRefreshingOverlayItems)
        {
            _desktopChangeRefreshTimer.Start();
            return;
        }

        if (_overlay is not null)
            await RefreshDesktopItemsOverlayAsync(showErrors: false);
        else
            await RefreshDesktopItemsAsync();
    }

    private void LoadAppearanceIntoControls()
    {
        _isInitializingAppearance = true;
        ThemePicker.SelectedIndex = (int)_app.Appearance.Theme;
        SurfaceColorInput.Text = _app.Appearance.SurfaceColor ?? ThemeService.GetDefaultSurfaceColor(_app.Appearance.Theme);
        GroupHeaderColorInput.Text = _app.Appearance.GroupHeaderColor ?? ThemeService.GetDefaultGroupHeaderColor(_app.Appearance.Theme);
        IconBackgroundColorInput.Text = _app.Appearance.IconBackgroundColor ?? ThemeService.GetDefaultIconBackgroundColor(_app.Appearance.Theme);
        TextColorInput.Text = _app.Appearance.TextColor ?? ThemeService.GetDefaultTextColor(_app.Appearance.Theme);
        CornerRadiusSlider.Value = _app.Appearance.CornerRadius;
        TransparencySlider.Value = _app.Appearance.Transparency;
        IconBackgroundTransparencySlider.Value = _app.Appearance.IconBackgroundTransparency;
        ShadowCheckBox.IsChecked = _app.Appearance.UseShadow;
        AnimationCheckBox.IsChecked = _app.Appearance.UseAnimations;
        _isInitializingAppearance = false;
        UpdateAppearanceLabels();
    }

    private void OverviewNav_Click(object sender, RoutedEventArgs e) => SetPage(0);
    private void GroupsNav_Click(object sender, RoutedEventArgs e) => SetPage(1);
    private void WallpaperNav_Click(object sender, RoutedEventArgs e) => SetPage(2);
    private void AppearanceNav_Click(object sender, RoutedEventArgs e) => SetPage(3);
    private async void CreateGroup_Click(object sender, RoutedEventArgs e) => await CreateGroupAsync(false);

    private async Task CreateGroupAsync(bool topmostPrompt)
    {
        if (!_groupStoreReady) return;
        try
        {
            var name = PromptForGroupName("새 바탕화면 그룹", string.Empty, forceTopmost: topmostPrompt);
            if (name is null) return;

            var desktopSize = GetDesktopPixelSize();
            var position = DesktopGroupLayoutService.GetNextPosition(_groups, desktopSize.Width, desktopSize.Height);
            var group = new DesktopGroup
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = name,
                PositionX = position.X,
                PositionY = position.Y
            };
            _groups.Add(group);
            GroupsList.SelectedItem = group;
            SaveGroupChanges($"그룹 '{name}'을(를) 저장했습니다.");
            await UpdateOverlayGroupsAsync();
        }
        catch (Exception ex)
        {
            GroupStatusText.Text = $"그룹을 만들지 못했습니다: {ex.Message}";
            MessageBox.Show(this, GroupStatusText.Text, "그룹 생성 실패", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void RenameGroup_Click(object sender, RoutedEventArgs e)
    {
        if (!_groupStoreReady || _selectedGroup is null) return;
        var name = PromptForGroupName("그룹 이름 변경", _selectedGroup.Name, _selectedGroup.Id);
        if (name is null) return;

        _selectedGroup.Name = name;
        GroupsList.Items.Refresh();
        UpdateItemGroupLabels();
        SaveGroupChanges($"그룹 이름을 '{name}'(으)로 저장했습니다.");
        await UpdateOverlayGroupsAsync();
    }

    private async void DeleteGroup_Click(object sender, RoutedEventArgs e)
    {
        if (!_groupStoreReady || _selectedGroup is null) return;
        var group = _selectedGroup;
        var result = MessageBox.Show(
            this,
            $"'{group.Name}' 그룹을 삭제할까요? 포함된 항목은 그룹에서 제외되며, 실제 파일과 폴더는 삭제되지 않습니다.",
            "그룹 삭제",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes) return;

        _groups.Remove(group);
        _selectedGroup = null;
        GroupsList.SelectedItem = null;
        UpdateItemGroupLabels();
        SaveGroupChanges($"그룹 '{group.Name}'을(를) 삭제했습니다. 원본 파일은 변경하지 않았습니다.");
        await UpdateOverlayGroupsAsync();
    }

    private DesktopOverlayGroup[] CreateOverlayGroupSnapshot() => _groups
        .Select(group => new DesktopOverlayGroup(
            group.Id,
            group.Name,
            group.ItemPaths,
            group.PositionX,
            group.PositionY,
            group.ItemPositions.ToDictionary(
                pair => pair.Key,
                pair => new DesktopOverlayItemPosition(pair.Value.X, pair.Value.Y),
                PathComparer),
            group.Width,
            group.Height))
        .ToArray();

    private async Task UpdateOverlayGroupsAsync()
    {
        if (_overlay is null) return;
        try
        {
            await _overlay.UpdateGroupsAsync(CreateOverlayGroupSnapshot());
        }
        catch (Exception ex)
        {
            GroupStatusText.Text = $"실행 중인 오버레이에 그룹 변경을 적용하지 못했습니다: {ex.Message}";
        }
    }

    private async void RefreshDesktopItems_Click(object sender, RoutedEventArgs e)
    {
        if (_overlay is not null)
        {
            await RefreshDesktopItemsOverlayAsync();
            return;
        }

        await RefreshDesktopItemsAsync();
    }

    private async void StartOverlay_Click(object sender, RoutedEventArgs e)
        => await StartOverlayAsync();

    private async Task StartOverlayAsync()
    {
        if (!_groupStoreReady || _overlay is not null) return;

        List<DesktopShellItem>? shellItems = null;
        var recoveryRequired = false;
        _isStartingOverlay = true;
        StartOverlayButton.IsEnabled = false;
        SnapToGridCheckBox.IsEnabled = false;
        OverlayStatusText.Text = "오버레이 준비 중…";
        try
        {
            shellItems = await EnumerateDesktopShellItemsAsync();
            if (shellItems.Count == 0)
                throw new InvalidOperationException("표시할 파일시스템 기반 Desktop Shell 항목이 없습니다.");

            var restoreDesktopIconsVisible = await Task.Run(DesktopIconVisibilityProbe.GetVisibility);
            _recoveryWatchdog = DesktopIconRecoveryWatchdog.Start(restoreDesktopIconsVisible);
            _overlay = new DesktopOverlayProbe(ReportOverlayMessage);
            var groups = CreateOverlayGroupSnapshot();
            var startTask = _overlay.StartDesktopGroupsAsync(
                shellItems.ToArray(),
                groups,
                _groupState.DesktopItemPositions.ToDictionary(
                    pair => pair.Key,
                    pair => new DesktopOverlayItemPosition(pair.Value.X, pair.Value.Y),
                    PathComparer),
                SaveOverlayItemChanges,
                SaveOverlayGroupPosition,
                SaveOverlayGroupSize,
                _groupState.SnapToGrid,
                _groupState.GridSpacing,
                _groupState.IconSize,
                CreateDesktopOverlayTheme(),
                _groupState.ArrangeDirection,
                _groupState.SortOrder,
                _groupState.SortCriteria,
                request => Dispatcher.BeginInvoke(new Action(() => ShowDesktopOverlayContextMenu(request))),
                request => Dispatcher.BeginInvoke(new Action(() => HandleDesktopOverlayPointer(request))),
                input => _wallpaperRenderer.TryQueueDesktopPointerInput(input));
            shellItems = null;
            var overlaySummary = await startTask;
            _overlay.SetUnityInputInteractionMode(unrestricted: false);
            _desktopIconSession = await Task.Run(DesktopIconVisibilityProbe.Hide);
            SetOverlayToggleHotKey(true);
            _overlayHidden = false;
            OverlayStatusText.Text = "실행 중 · 아이콘 복구 감시 활성";
            GroupStatusText.Text = overlaySummary;
            UpdateOverlayControls(true);
            _app.HubSettings.ResumeDesktopOverlayOnLogin = true;
            _app.SaveHubSettings();
            if (_activeRenderedWallpaper?.Kind == WallpaperKind.Unity)
                await RestoreUnityIntegrationOptionsAsync();
        }
        catch (Exception ex)
        {
            SetOverlayToggleHotKey(_overlay is not null && recoveryRequired);
            if (shellItems is not null)
            {
                foreach (var item in shellItems) item.Dispose();
            }

            if (_desktopIconSession is not null)
            {
                try
                {
                    _desktopIconSession.Restore();
                    _desktopIconSession = null;
                    _recoveryWatchdog?.MarkRestored();
                    _recoveryWatchdog = null;
                }
                catch (Exception restoreException)
                {
                    recoveryRequired = true;
                    OverlayStatusText.Text = "시작 실패 · 복원 대기 중";
                    MessageBox.Show(this,
                        $"오버레이 시작에 실패했고 기본 아이콘 복원도 완료되지 않았습니다. 복구 감시자가 종료 시 복원을 시도합니다.\n\n{restoreException.Message}",
                        "바탕화면 복구 확인", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            else
            {
                try
                {
                    _recoveryWatchdog?.MarkRestored();
                    _recoveryWatchdog = null;
                }
                catch (Exception markerException)
                {
                    ReportOverlayMessage($"복구 표식 정리 실패: {markerException}");
                }
            }

            if (recoveryRequired)
            {
                UpdateOverlayControls(true);
                return;
            }

            if (_overlay is not null) await _overlay.StopAsync();
            _overlay = null;
            _overlayHidden = false;
            OverlayStatusText.Text = "시작 실패";
            GroupStatusText.Text = $"오버레이를 시작하지 못했습니다: {ex.Message}";
            MessageBox.Show(this, GroupStatusText.Text, "오버레이 시작 실패", MessageBoxButton.OK, MessageBoxImage.Error);
            UpdateOverlayControls(false);
        }
        finally
        {
            _isStartingOverlay = false;
            UpdateOverlayControls(_overlay is not null);
        }
    }

    private async Task RefreshDesktopItemsOverlayAsync(bool showErrors = true)
    {
        if (_overlay is null || _isRefreshingOverlayItems) return;
        _isRefreshingOverlayItems = true;
        UpdateOverlayControls(true);
        try
        {
            await _overlay.RefreshDesktopItemsAsync();
            await RefreshDesktopItemsAsync(rethrowShellErrors: true);
            GroupStatusText.Text = "Desktop Shell 항목을 다시 불러왔습니다.";
        }
        catch (Exception ex)
        {
            GroupStatusText.Text = $"바탕화면 항목을 새로 고치지 못했습니다: {ex.Message}";
            if (showErrors)
                MessageBox.Show(this, GroupStatusText.Text, "항목 새로 고침 실패", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _isRefreshingOverlayItems = false;
            UpdateOverlayControls(_overlay is not null);
        }
    }

    private async void StopOverlay_Click(object sender, RoutedEventArgs e)
    {
        if (_explorerRecoveryInProgress) return;
        _suppressUnityOptionPersistence = true;
        UnityInputForwardingCheckBox.IsChecked = false;
        _suppressUnityOptionPersistence = false;
        StartOverlayButton.IsEnabled = false;
        HideOverlayButton.IsEnabled = false;
        StopOverlayButton.IsEnabled = false;
        if (_overlay is not null && _overlayHidden)
        {
            try
            {
                await _overlay.SetHiddenAsync(false);
                _overlayHidden = false;
            }
            catch (Exception ex)
            {
                OverlayStatusText.Text = $"오버레이를 다시 표시하지 못해 중지할 수 없습니다: {ex.Message}";
                MessageBox.Show(this, OverlayStatusText.Text, "오버레이 표시 실패", MessageBoxButton.OK, MessageBoxImage.Warning);
                UpdateOverlayControls(true);
                return;
            }
        }

        if (_desktopIconSession is not null)
        {
            try
            {
                var session = _desktopIconSession;
                var restoreMessage = await Task.Run(session.Restore);
                _desktopIconSession = null;
                GroupStatusText.Text = restoreMessage;
            }
            catch (Exception ex)
            {
                OverlayStatusText.Text = "복원 실패 · 오버레이 유지 중";
                MessageBox.Show(this,
                    $"기본 아이콘을 복원하지 못해 오버레이를 계속 표시합니다. 복원 후 다시 중지하세요.\n\n{ex.Message}",
                    "바탕화면 복원 실패", MessageBoxButton.OK, MessageBoxImage.Warning);
                UpdateOverlayControls(_overlay is not null);
                return;
            }
        }

        if (_overlay is not null) await _overlay.StopAsync();
        _overlay = null;
        SetOverlayToggleHotKey(false);
        _overlayHidden = false;
        try
        {
            _recoveryWatchdog?.MarkRestored();
            _recoveryWatchdog = null;
        }
        catch (Exception ex)
        {
            GroupStatusText.Text = $"오버레이는 중지했지만 복구 표식을 정리하지 못했습니다: {ex.Message}";
        }
        OverlayStatusText.Text = "중지됨 · 기본 아이콘 복원";
        _app.HubSettings.ResumeDesktopOverlayOnLogin = false;
        _app.SaveHubSettings();
        UpdateOverlayControls(false);
    }

    private async void ToggleOverlayVisibility_Click(object sender, RoutedEventArgs e)
    {
        if (_overlay is null) return;
        HideOverlayButton.IsEnabled = false;
        StopOverlayButton.IsEnabled = false;
        var hide = !_overlayHidden;
        try
        {
            await _overlay.SetHiddenAsync(hide);
            _overlayHidden = hide;
            _overlay.SetUnityInputInteractionMode(unrestricted: hide);
            UnityInputForwardingCheckBox.ToolTip = hide
                ? "오버레이가 숨겨져 있습니다. 체크하면 빈 바탕화면의 전체 마우스 입력을 Unity로 전달합니다."
                : "오버레이가 표시되어 있습니다. Unity에는 포인터 이동과 짧은 좌클릭만 전달하고 드래그와 우클릭은 Hub/Windows가 처리합니다.";
            OverlayStatusText.Text = hide
                ? "숨김 · 바탕화면 입력 차단 중"
                : "실행 중 · 아이콘 복구 감시 활성";
        }
        catch (Exception ex)
        {
            OverlayStatusText.Text = $"오버레이 표시 상태를 변경하지 못했습니다: {ex.Message}";
            MessageBox.Show(this, OverlayStatusText.Text, "오버레이 상태 변경 실패", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            UpdateOverlayControls(_overlay is not null);
            OverlayStatusText.Text = _overlayHidden
                ? "오버레이 숨김 · Unity 전체 마우스 입력 허용"
                : "오버레이 표시 · Hub/Windows 우선, Unity는 포인터와 짧은 좌클릭만";
        }
    }

    private async void UnityInputForwardingCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        var enabled = UnityInputForwardingCheckBox.IsChecked == true;
        if (!_suppressUnityOptionPersistence)
        {
            _app.HubSettings.UnityInputForwarding = enabled;
            _app.SaveHubSettings();
        }
        if (enabled && !_wallpaperRenderer.HasUnityInputBridge)
        {
            UnityInputForwardingCheckBox.IsChecked = false;
            UnityInputBridgeStatusText.Text = "먼저 Unity 배경화면을 시작하세요.";
            return;
        }

        _overlay?.SetUnityInputForwarding(enabled);
        if (!enabled)
        {
            UnityInputBridgeStatusText.Text = "빈 바탕화면 입력을 Unity로 전달하지 않습니다.";
            return;
        }

        UnityInputBridgeStatusText.Text = "Unity 입력 브리지 연결 대기 중…";
        for (var attempt = 0; attempt < 40 && !_wallpaperRenderer.UnityInputBridgeConnected; attempt++)
            await Task.Delay(100);
        UnityInputBridgeStatusText.Text = _wallpaperRenderer.UnityInputBridgeConnected
            ? "연결됨 · 그룹과 아이콘은 Hub가, 빈 바탕화면 입력은 Unity가 처리합니다."
            : "연결 대기 중 · Unity Player 빌드에 Desktop Input Bridge 패키지가 포함됐는지 확인하세요.";
    }

    private async void UnityStateForwardingCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_suppressUnityOptionPersistence)
        {
            _app.HubSettings.UnityStateForwarding = UnityStateForwardingCheckBox.IsChecked == true;
            if (!_app.HubSettings.UnityStateForwarding)
                _app.HubSettings.UnityAudioForwarding = false;
            _app.SaveHubSettings();
        }
        if (UnityStateForwardingCheckBox.IsChecked == true)
        {
            if (!_wallpaperRenderer.HasUnityStateBridge)
            {
                UnityStateForwardingCheckBox.IsChecked = false;
                UnityStateBridgeStatusText.Text = "먼저 Unity 배경화면을 실행하세요.";
                return;
            }
            _unityStateTimer.Start();
            UnityAudioForwardingCheckBox.IsEnabled = true;
            UnityStateBridgeStatusText.Text = "Unity 상태 채널 연결 중…";
            await PublishUnityStateAsync();
        }
        else
        {
            _unityStateTimer.Stop();
            UnityAudioForwardingCheckBox.IsChecked = false;
            UnityAudioForwardingCheckBox.IsEnabled = false;
            _wallpaperRenderer.TrySendUnityState(new UnityDesktopStatePacket { Type = "disabled" });
            UnityStateBridgeStatusText.Text = _wallpaperRenderer.HasUnityStateBridge
                ? "상태 전달 꺼짐"
                : "Unity 배경을 실행하면 상태 전달을 켤 수 있습니다.";
        }
    }

    private void UnityAudioForwardingCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_suppressUnityOptionPersistence)
        {
            _app.HubSettings.UnityAudioForwarding = UnityAudioForwardingCheckBox.IsChecked == true;
            _app.SaveHubSettings();
        }
        if (UnityAudioForwardingCheckBox.IsChecked == true)
        {
            if (UnityStateForwardingCheckBox.IsChecked != true || !_wallpaperRenderer.HasUnityStateBridge)
            {
                UnityAudioForwardingCheckBox.IsChecked = false;
                return;
            }
            try
            {
                _audioLevelCapture ??= new WindowsAudioLevelCapture();
                _unityAudioTimer.Start();
                UnityStateBridgeStatusText.Text = "시스템 오디오 반응값 분석 및 전달 중 (원본 오디오 미저장)";
            }
            catch (Exception ex)
            {
                _audioLevelCapture?.Dispose();
                _audioLevelCapture = null;
                UnityAudioForwardingCheckBox.IsChecked = false;
                UnityStateBridgeStatusText.Text = $"시스템 오디오 캡처 시작 실패: {ex.Message}";
            }
        }
        else
        {
            _unityAudioTimer.Stop();
            _audioLevelCapture?.Dispose();
            _audioLevelCapture = null;
        }
    }

    private void PublishUnityAudio()
    {
        if (UnityAudioForwardingCheckBox.IsChecked != true || _audioLevelCapture is null
            || !_wallpaperRenderer.HasUnityStateBridge) return;
        _wallpaperRenderer.TrySendUnityState(_audioLevelCapture.Snapshot());
    }

    private void StartDesktopOcclusionMonitoring()
    {
        _lastDesktopOccluded = null;
        _lastUnityProcessCpuTime = null;
        _lastUnityResourceSampleAt = DateTimeOffset.MinValue;
        _unityResourceSamples.Clear();
        UnityResourceChartPanel.Visibility = Visibility.Visible;
        UnityResourceChartSummary.Text = "CPU와 메모리 측정 중…";
        DrawUnityResourceCharts();
        try
        {
            var logDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AwesomeWallpaper", "Logs");
            Directory.CreateDirectory(logDirectory);
            _desktopResourceLogPath = Path.Combine(logDirectory, $"unity-occlusion-resources-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
            File.WriteAllText(_desktopResourceLogPath, "timestamp_utc,desktop_occluded,unity_pid,cpu_percent_total,working_set_mb,private_memory_mb" + Environment.NewLine);
        }
        catch
        {
            _desktopResourceLogPath = null;
        }
        _desktopOcclusionTimer.Start();
        _ = CheckDesktopOcclusionAsync();
    }

    private async void DesktopOcclusionTimer_Tick(object? sender, EventArgs e)
        => await CheckDesktopOcclusionAsync();

    private async Task CheckDesktopOcclusionAsync()
    {
        if (!_wallpaperRenderer.HasUnityStateBridge
            || Interlocked.Exchange(ref _desktopOcclusionScanInProgress, 1) != 0) return;
        try
        {
            var occluded = await Task.Run(() => DesktopOcclusionDetector.IsDesktopFullyCovered(_wallpaperRenderer.UnityProcessId));
            RecordUnityResourceSample(occluded);
            if (_lastDesktopOccluded == occluded) return;
            _lastDesktopOccluded = occluded;
            _wallpaperRenderer.TrySendUnityState(new UnityDesktopStatePacket
            {
                Type = "desktop_visibility",
                DesktopOccluded = occluded
            });
        }
        catch (Exception ex)
        {
            ReportOverlayMessage($"Unity 바탕화면 가림 상태 감지 실패: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _desktopOcclusionScanInProgress, 0);
        }
    }

    private void RecordUnityResourceSample(bool desktopOccluded)
    {
        if (_desktopResourceLogPath is null || _wallpaperRenderer.UnityProcessId is not int processId) return;
        var now = DateTimeOffset.UtcNow;
        if (_lastUnityResourceSampleAt != DateTimeOffset.MinValue
            && now - _lastUnityResourceSampleAt < TimeSpan.FromSeconds(5)) return;

        try
        {
            using var process = Process.GetProcessById(processId);
            var cpuTime = process.TotalProcessorTime;
            var elapsed = _lastUnityResourceSampleAt == DateTimeOffset.MinValue
                ? TimeSpan.Zero
                : now - _lastUnityResourceSampleAt;
            var cpuDelta = _lastUnityProcessCpuTime is TimeSpan previousCpu ? cpuTime - previousCpu : TimeSpan.Zero;
            var cpuPercent = elapsed > TimeSpan.Zero
                ? 100d * cpuDelta.TotalMilliseconds / elapsed.TotalMilliseconds / Math.Max(1, Environment.ProcessorCount)
                : (double?)null;
            var line = string.Join(",",
                now.ToString("O", CultureInfo.InvariantCulture),
                desktopOccluded ? "true" : "false",
                processId.ToString(CultureInfo.InvariantCulture),
                cpuPercent?.ToString("F2", CultureInfo.InvariantCulture) ?? string.Empty,
                (process.WorkingSet64 / 1048576d).ToString("F1", CultureInfo.InvariantCulture),
                (process.PrivateMemorySize64 / 1048576d).ToString("F1", CultureInfo.InvariantCulture));
            File.AppendAllText(_desktopResourceLogPath, line + Environment.NewLine);
            _lastUnityResourceSampleAt = now;
            _lastUnityProcessCpuTime = cpuTime;
            _unityResourceSamples.Add(new UnityResourceSample(now, desktopOccluded, cpuPercent,
                process.WorkingSet64 / 1048576d, process.PrivateMemorySize64 / 1048576d));
            if (_unityResourceSamples.Count > 60) _unityResourceSamples.RemoveAt(0);
            UpdateUnityResourceChartSummary();
            DrawUnityResourceCharts();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            // The player may exit between process discovery and sampling.
        }
    }

    private void UnityResourceChart_SizeChanged(object sender, SizeChangedEventArgs e) => DrawUnityResourceCharts();

    private void UpdateUnityResourceChartSummary()
    {
        if (_unityResourceSamples.Count == 0) return;
        var cpuSamples = _unityResourceSamples.Where(sample => sample.CpuPercent.HasValue).ToArray();
        var visible = cpuSamples.Where(sample => !sample.DesktopOccluded).Select(sample => sample.CpuPercent!.Value).ToArray();
        var covered = cpuSamples.Where(sample => sample.DesktopOccluded).Select(sample => sample.CpuPercent!.Value).ToArray();
        var latest = _unityResourceSamples[^1];
        var visibleText = visible.Length == 0 ? "—" : $"{visible.Average():F1}%";
        var coveredText = covered.Length == 0 ? "—" : $"{covered.Average():F1}%";
        UnityResourceChartSummary.Text = $"최근 5분 · CPU 평균: 바탕화면 보임 {visibleText} / 가림 {coveredText} · 현재 메모리: 작업 집합 {latest.WorkingSetMb:F0} MB, Private {latest.PrivateMemoryMb:F0} MB";
    }

    private void DrawUnityResourceCharts()
    {
        if (!IsLoaded || UnityCpuChart is null || UnityMemoryChart is null) return;
        DrawUnityChart(UnityCpuChart, sample => sample.CpuPercent, 0, 100, Brushes.DeepSkyBlue, "100%", "50%", "0%");
        if (_unityResourceSamples.Count == 0)
        {
            DrawUnityChart(UnityMemoryChart, _ => null, 0, 1, Brushes.Orange, "—", "", "—");
            return;
        }
        var memoryValues = _unityResourceSamples.SelectMany(sample => new[] { sample.WorkingSetMb, sample.PrivateMemoryMb }).ToArray();
        var memoryMin = Math.Max(0, memoryValues.Min() - Math.Max(10, (memoryValues.Max() - memoryValues.Min()) * 0.08));
        var memoryMax = memoryValues.Max() + Math.Max(10, (memoryValues.Max() - memoryValues.Min()) * 0.08);
        DrawUnityChart(UnityMemoryChart, sample => sample.WorkingSetMb, memoryMin, memoryMax, Brushes.DeepSkyBlue,
            $"{memoryMax:F0}", $"{(memoryMax + memoryMin) / 2:F0}", $"{memoryMin:F0}");
        DrawUnityChart(UnityMemoryChart, sample => sample.PrivateMemoryMb, memoryMin, memoryMax, Brushes.Orange,
            $"{memoryMax:F0}", $"{(memoryMax + memoryMin) / 2:F0}", $"{memoryMin:F0}", drawGrid: false, clear: false);
    }

    private void DrawUnityChart(Canvas canvas, Func<UnityResourceSample, double?> selector,
        double minimum, double maximum, Brush lineBrush, string topLabel, string middleLabel, string bottomLabel,
        bool drawGrid = true, bool clear = true)
    {
        if (clear) canvas.Children.Clear();
        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;
        if (width < 80 || height < 50) return;
        const double left = 34, right = 6, top = 6, bottom = 16;
        var plotWidth = width - left - right;
        var plotHeight = height - top - bottom;
        if (maximum <= minimum) maximum = minimum + 1;

        if (drawGrid)
        {
            for (var i = 0; i < 3; i++)
            {
                var y = top + plotHeight * i / 2;
                canvas.Children.Add(new CanvasLine
                {
                    X1 = left, X2 = left + plotWidth, Y1 = y, Y2 = y,
                    Stroke = new SolidColorBrush(Color.FromArgb(45, 190, 200, 220)), StrokeThickness = 1
                });
                var label = new TextBlock { Text = i == 0 ? topLabel : i == 1 ? middleLabel : bottomLabel, FontSize = 9, Foreground = Brushes.Gray };
                Canvas.SetLeft(label, 1);
                Canvas.SetTop(label, y - 7);
                canvas.Children.Add(label);
            }
        }
        if (_unityResourceSamples.Count < 2) return;

        var points = new PointCollection();
        for (var i = 0; i < _unityResourceSamples.Count; i++)
        {
            var x = left + plotWidth * i / (_unityResourceSamples.Count - 1);
            if (_unityResourceSamples[i].DesktopOccluded && i > 0)
            {
                var band = new CanvasRectangle
                {
                    Width = plotWidth / (_unityResourceSamples.Count - 1) + 1,
                    Height = plotHeight,
                    Fill = new SolidColorBrush(Color.FromArgb(24, 90, 200, 130))
                };
                Canvas.SetLeft(band, x - plotWidth / (_unityResourceSamples.Count - 1));
                Canvas.SetTop(band, top);
                canvas.Children.Add(band);
            }
            var value = selector(_unityResourceSamples[i]);
            if (!value.HasValue) continue;
            var normalized = Math.Clamp((value.Value - minimum) / (maximum - minimum), 0, 1);
            points.Add(new Point(x, top + plotHeight * (1 - normalized)));
        }
        if (points.Count >= 2)
            canvas.Children.Add(new CanvasPolyline { Points = points, Stroke = lineBrush, StrokeThickness = 2, SnapsToDevicePixels = true });
    }

    private sealed record UnityResourceSample(DateTimeOffset Timestamp, bool DesktopOccluded,
        double? CpuPercent, double WorkingSetMb, double PrivateMemoryMb);

    private async Task PublishUnityStateAsync()
    {
        if (_unityStateCaptureInProgress || UnityStateForwardingCheckBox.IsChecked != true
            || !_wallpaperRenderer.HasUnityStateBridge) return;

        _unityStateCaptureInProgress = true;
        try
        {
            _wallpaperRenderer.TrySendUnityState(WindowsSystemStateProvider.Capture());
            var media = await _mediaSessionReader.ReadAsync();
            _wallpaperRenderer.TrySendUnityState(media);
            if (UnityAudioForwardingCheckBox.IsChecked == true)
            {
                UnityStateBridgeStatusText.Text = _wallpaperRenderer.UnityStateBridgeConnected
                    ? "Unity state bridge connected · PC/media and audio reaction values forwarding"
                    : "Unity state bridge waiting for Player connection";
                return;
            }
            UnityStateBridgeStatusText.Text = _wallpaperRenderer.UnityStateBridgeConnected
                ? "Unity 상태 채널 연결됨 · 시스템 1초 주기 / 미디어 세션 정보 전달 중"
                : "Unity 상태 채널 연결 대기 중 · Unity Player에 Desktop Input Bridge 패키지를 포함하세요.";
        }
        catch (Exception ex)
        {
            UnityStateBridgeStatusText.Text = $"상태 수집 오류: {ex.Message}";
        }
        finally { _unityStateCaptureInProgress = false; }
    }

    private async void ArrangeIcons_Click(object sender, RoutedEventArgs e)
    {
        if (_overlay is null || _isArrangingIcons) return;

        var overlay = _overlay;
        _isArrangingIcons = true;
        UpdateOverlayControls(true);
        try
        {
            await overlay.ArrangeIconsAsync(_groupState.ArrangeDirection, _groupState.SortOrder, _groupState.SortCriteria);
            GroupStatusText.Text = $"아이콘 정리 완료 · {ArrangeDirectionLabel(_groupState.ArrangeDirection)} · {SortOrderLabel(_groupState.SortOrder)}";
        }
        catch (Exception ex)
        {
            GroupStatusText.Text = $"아이콘을 정리하지 못했습니다: {ex.Message}";
            MessageBox.Show(this, GroupStatusText.Text, "아이콘 정리 실패", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _isArrangingIcons = false;
            UpdateOverlayControls(_overlay is not null);
        }
    }

    private async void SnapToGridCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_isChangingSnapSetting) return;
        await SetSnapToGridAsync(SnapToGridCheckBox.IsChecked == true);
    }

    private async Task SetSnapToGridFromContextMenuAsync(bool enabled) => await SetSnapToGridAsync(enabled);

    private async Task SetSnapToGridAsync(bool enabled)
    {
        if (_isChangingSnapSetting || _groupState.SnapToGrid == enabled) return;
        _isChangingSnapSetting = true;
        UpdateOverlayControls(_overlay is not null);
        try
        {
            if (_overlay is not null)
                await _overlay.SetSnapToGridAsync(enabled);

            _groupState.SnapToGrid = enabled;
            SnapToGridCheckBox.IsChecked = enabled;
            SaveGroupChanges(enabled
                ? "드래그 격자 스냅을 켰습니다."
                : "드래그 격자 스냅을 껐습니다.");
        }
        catch (Exception ex)
        {
            SnapToGridCheckBox.IsChecked = _groupState.SnapToGrid;
            GroupStatusText.Text = $"드래그 격자 스냅을 변경하지 못했습니다: {ex.Message}";
            MessageBox.Show(this, GroupStatusText.Text, "스냅 설정 변경 실패", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _isChangingSnapSetting = false;
            UpdateOverlayControls(_overlay is not null);
        }
    }

    private async void LayoutSettingsPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingLayoutSettings || _isChangingLayoutSettings || !_groupStoreReady) return;
        if (!TryReadComboTag(GridSpacingPicker, out var spacing) || !TryReadComboTag(IconSizePicker, out var iconSize)) return;

        _isInitializingLayoutSettings = true;
        try
        {
            if (spacing < iconSize + 26)
            {
                if (ReferenceEquals(sender, IconSizePicker))
                {
                    var nextSpacing = GridSpacingPicker.Items.OfType<ComboBoxItem>()
                        .Select(item => int.Parse(item.Tag!.ToString()!))
                        .FirstOrDefault(value => value >= iconSize + 26);
                    if (nextSpacing == 0) return;
                    spacing = nextSpacing;
                    SelectComboTag(GridSpacingPicker, spacing);
                }
                else
                {
                    var nextIconSize = IconSizePicker.Items.OfType<ComboBoxItem>()
                        .Select(item => int.Parse(item.Tag!.ToString()!))
                        .Where(value => value <= spacing - 26)
                        .DefaultIfEmpty(0)
                        .Max();
                    if (nextIconSize == 0) return;
                    iconSize = nextIconSize;
                    SelectComboTag(IconSizePicker, iconSize);
                }
            }
        }
        finally
        {
            _isInitializingLayoutSettings = false;
        }

        if (spacing == _groupState.GridSpacing && iconSize == _groupState.IconSize) return;
        var oldSpacing = _groupState.GridSpacing;
        var oldIconSize = _groupState.IconSize;
        _isChangingLayoutSettings = true;
        UpdateOverlayControls(_overlay is not null);
        try
        {
            if (_overlay is not null)
                await _overlay.SetLayoutSettingsAsync(spacing, iconSize);

            _groupState.GridSpacing = spacing;
            _groupState.IconSize = iconSize;
            SaveGroupChanges($"아이콘 격자 간격 {spacing}px, 크기 {iconSize}px를 저장했습니다.");
        }
        catch (Exception ex)
        {
            _isInitializingLayoutSettings = true;
            try
            {
                SelectComboTag(GridSpacingPicker, oldSpacing);
                SelectComboTag(IconSizePicker, oldIconSize);
            }
            finally
            {
                _isInitializingLayoutSettings = false;
            }
            GroupStatusText.Text = $"아이콘 배치 설정을 적용하지 못했습니다: {ex.Message}";
            MessageBox.Show(this, GroupStatusText.Text, "아이콘 배치 설정 실패", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _isChangingLayoutSettings = false;
            UpdateOverlayControls(_overlay is not null);
        }
    }

    private void ArrangementOptionsPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingLayoutSettings || !IsLoaded
            || !TryReadComboTag(SortOrderPicker, out var sortValue)
            || !TryReadComboTag(SortCriteriaPicker, out var criteriaValue)
            || !TryReadComboTag(ArrangeDirectionPicker, out var directionValue)
            || !Enum.IsDefined((DesktopIconSortOrder)sortValue)
            || !Enum.IsDefined((DesktopIconSortCriteria)criteriaValue)
            || !Enum.IsDefined((DesktopIconArrangeDirection)directionValue)) return;
        var sortOrder = (DesktopIconSortOrder)sortValue;
        var sortCriteria = (DesktopIconSortCriteria)criteriaValue;
        var direction = (DesktopIconArrangeDirection)directionValue;
        if (_groupState.SortOrder == sortOrder && _groupState.SortCriteria == sortCriteria && _groupState.ArrangeDirection == direction) return;
        _groupState.SortOrder = sortOrder;
        _groupState.SortCriteria = sortCriteria;
        _groupState.ArrangeDirection = direction;
        SaveGroupChanges($"정렬 옵션 저장 · {ArrangeDirectionLabel(direction)} · {SortOrderLabel(sortOrder)}. 아이콘 정리 실행 시 적용됩니다.");
    }

    private static string ArrangeDirectionLabel(DesktopIconArrangeDirection direction) => direction switch
    {
        DesktopIconArrangeDirection.HorizontalFirst => "가로 우선",
        DesktopIconArrangeDirection.VerticalFirst => "세로 우선",
        _ => direction.ToString()
    };

    private static string SortOrderLabel(DesktopIconSortOrder order) => order switch
    {
        DesktopIconSortOrder.NameAscending => "오름차순",
        DesktopIconSortOrder.NameDescending => "내림차순",
        _ => order.ToString()
    };

    private static string SortCriteriaLabel(DesktopIconSortCriteria criteria) => criteria switch
    {
        DesktopIconSortCriteria.Name => "이름",
        DesktopIconSortCriteria.Type => "유형",
        DesktopIconSortCriteria.DateModified => "수정 날짜",
        DesktopIconSortCriteria.Size => "크기",
        _ => criteria.ToString()
    };

    private void ShowDesktopOverlayContextMenu(DesktopOverlayContextMenuRequest request)
    {
        if (_overlay is null || _overlayHidden) return;
        if (_desktopOverlayContextMenu is { IsVisible: true }) return;
        _desktopOverlayContextMenu = null;
        _desktopOverlayContextMenuIsClosing = false;
        var menu = new Window
        {
            Title = "Desktop context menu",
            Width = 252,
            SizeToContent = SizeToContent.Height,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Owner = this,
            ShowInTaskbar = false,
            ShowActivated = true,
            Topmost = true
        };
        var menuClosing = false;
        _desktopOverlayContextMenu = menu;
        var panel = new StackPanel();
        var group = request.GroupId is null ? null : _groups.FirstOrDefault(candidate => candidate.Id == request.GroupId);
        if (group is null)
        {
            AddHeader("바탕화면");
            AddAction("아이콘 정리", () => ArrangeIcons_Click(this, new RoutedEventArgs()));
            AddHeader("정렬 기준");
            AddAction(Mark(_groupState.SortCriteria == DesktopIconSortCriteria.Name, "이름"),
                () => _ = ApplyArrangementOptionsAsync(DesktopIconSortCriteria.Name, _groupState.SortOrder, _groupState.ArrangeDirection));
            AddAction(Mark(_groupState.SortCriteria == DesktopIconSortCriteria.Type, "유형"),
                () => _ = ApplyArrangementOptionsAsync(DesktopIconSortCriteria.Type, _groupState.SortOrder, _groupState.ArrangeDirection));
            AddAction(Mark(_groupState.SortCriteria == DesktopIconSortCriteria.DateModified, "수정 날짜"),
                () => _ = ApplyArrangementOptionsAsync(DesktopIconSortCriteria.DateModified, _groupState.SortOrder, _groupState.ArrangeDirection));
            AddAction(Mark(_groupState.SortCriteria == DesktopIconSortCriteria.Size, "크기"),
                () => _ = ApplyArrangementOptionsAsync(DesktopIconSortCriteria.Size, _groupState.SortOrder, _groupState.ArrangeDirection));
            AddHeader("정렬 순서");
            AddAction(Mark(_groupState.SortOrder == DesktopIconSortOrder.NameAscending, "오름차순"),
                () => _ = ApplyArrangementOptionsAsync(_groupState.SortCriteria, DesktopIconSortOrder.NameAscending, _groupState.ArrangeDirection));
            AddAction(Mark(_groupState.SortOrder == DesktopIconSortOrder.NameDescending, "내림차순"),
                () => _ = ApplyArrangementOptionsAsync(_groupState.SortCriteria, DesktopIconSortOrder.NameDescending, _groupState.ArrangeDirection));
            AddHeader("정렬 방향");
            AddAction(Mark(_groupState.ArrangeDirection == DesktopIconArrangeDirection.HorizontalFirst, "가로 우선 · 왼쪽에서 오른쪽"),
                () => _ = ApplyArrangementOptionsAsync(_groupState.SortCriteria, _groupState.SortOrder, DesktopIconArrangeDirection.HorizontalFirst));
            AddAction(Mark(_groupState.ArrangeDirection == DesktopIconArrangeDirection.VerticalFirst, "세로 우선 · 위에서 아래"),
                () => _ = ApplyArrangementOptionsAsync(_groupState.SortCriteria, _groupState.SortOrder, DesktopIconArrangeDirection.VerticalFirst));
            AddSeparator();
            AddAction("새 그룹 만들기", () => _ = CreateGroupAsync(true));
            AddSeparator();
            AddAction(Mark(_groupState.SnapToGrid, _groupState.SnapToGrid ? "격자 스냅 끄기" : "격자 스냅 켜기"),
                () => _ = SetSnapToGridFromContextMenuAsync(!_groupState.SnapToGrid));
        }
        else
        {
            AddHeader(group.Name);
            AddAction("이름 변경", () => RunForSelectedGroup(group.Id, RenameGroup_Click));
            AddAction("그룹 삭제", () => RunForSelectedGroup(group.Id, DeleteGroup_Click));
        }

        var root = new Border
        {
            Background = (Brush)Application.Current.Resources["ElevatedSurfaceBrush"],
            BorderBrush = (Brush)Application.Current.Resources["BorderBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(6),
            Effect = ((DropShadowEffect)Application.Current.Resources["CardShadow"]).CloneCurrentValue(),
            Child = panel
        };
        menu.Content = root;
        menu.Closing += (_, _) =>
        {
            menuClosing = true;
            _desktopOverlayContextMenuIsClosing = true;
        };
        menu.Closed += (_, _) =>
        {
            menuClosing = true;
            if (ReferenceEquals(_desktopOverlayContextMenu, menu)) _desktopOverlayContextMenu = null;
            _desktopOverlayContextMenuIsClosing = false;
        };
        void CloseContextMenu()
        {
            if (menuClosing || !menu.IsVisible) return;
            menuClosing = true;
            menu.Close();
        }
        menu.Deactivated += (_, _) =>
        {
            if (menuClosing) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (!menuClosing && menu.IsVisible && !menu.IsActive)
                    CloseContextMenu();
            }, DispatcherPriority.Background);
        };
        menu.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            CloseContextMenu();
        };
        var source = PresentationSource.FromVisual(this) as HwndSource;
        var location = source?.CompositionTarget is { } target
            ? target.TransformFromDevice.Transform(new Point(request.ScreenX, request.ScreenY))
            : new Point(request.ScreenX, request.ScreenY);
        menu.Left = location.X;
        menu.Top = location.Y;
        menu.Show();
        menu.Activate();
        _ = SetForegroundWindow(new WindowInteropHelper(menu).Handle);

        void AddHeader(string text)
        {
            panel.Children.Add(new TextBlock
            {
                Text = text,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)Application.Current.Resources["SecondaryTextBrush"],
                Margin = new Thickness(10, 6, 10, 4)
            });
        }

        void AddAction(string text, Action action)
        {
            var button = new Button
            {
                Content = text,
                Style = (Style)FindResource("OverlayMenuActionButtonStyle"),
                HorizontalContentAlignment = HorizontalAlignment.Left
            };
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                CloseContextMenu();
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    GroupStatusText.Text = $"바탕화면 메뉴 명령을 실행하지 못했습니다: {ex.Message}";
                    MessageBox.Show(this, GroupStatusText.Text, "메뉴 명령 실패", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            };
            panel.Children.Add(button);
        }

        void AddSeparator() => panel.Children.Add(new Border
        {
            Height = 1,
            Background = (Brush)Application.Current.Resources["BorderBrush"],
            Margin = new Thickness(8, 5, 8, 5)
        });

        static string Mark(bool selected, string label) => selected ? "✓  " + label : "    " + label;
    }

    private void HandleDesktopOverlayPointer(DesktopOverlayPointerRequest request)
    {
        if (_desktopOverlayContextMenuIsClosing || _desktopOverlayContextMenu is not { IsVisible: true } menu)
            return;
        var hwnd = new WindowInteropHelper(menu).Handle;
        if (hwnd != 0 && GetWindowRect(hwnd, out var rect)
            && request.ScreenX >= rect.Left && request.ScreenX < rect.Right
            && request.ScreenY >= rect.Top && request.ScreenY < rect.Bottom)
            return;

        menu.Close();
    }

    private async Task ApplyArrangementOptionsAsync(DesktopIconSortCriteria criteria, DesktopIconSortOrder sortOrder, DesktopIconArrangeDirection direction)
    {
        try
        {
            _groupState.SortCriteria = criteria;
            _groupState.SortOrder = sortOrder;
            _groupState.ArrangeDirection = direction;
            SelectComboTag(SortCriteriaPicker, (int)criteria);
            SelectComboTag(SortOrderPicker, (int)sortOrder);
            SelectComboTag(ArrangeDirectionPicker, (int)direction);
            SaveGroupChanges($"정렬 옵션 저장 · {SortCriteriaLabel(criteria)} · {ArrangeDirectionLabel(direction)} · {SortOrderLabel(sortOrder)}");
            if (_overlay is null) return;
            await _overlay.ArrangeIconsAsync(direction, sortOrder, criteria);
            GroupStatusText.Text = $"아이콘 정리 완료 · {SortCriteriaLabel(criteria)} · {ArrangeDirectionLabel(direction)} · {SortOrderLabel(sortOrder)}";
        }
        catch (Exception ex)
        {
            GroupStatusText.Text = $"선택한 정렬 옵션을 적용하지 못했습니다: {ex}";
            MessageBox.Show(this, GroupStatusText.Text, "정렬 옵션 적용 실패", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RunForSelectedGroup(string groupId, RoutedEventHandler action)
    {
        var group = _groups.FirstOrDefault(candidate => candidate.Id == groupId);
        if (group is null) return;
        GroupsList.SelectedItem = group;
        action(this, new RoutedEventArgs());
    }

    private static bool TryReadComboTag(ComboBox combo, out int value)
    {
        if (combo.SelectedItem is ComboBoxItem { Tag: not null } item
            && int.TryParse(item.Tag.ToString(), out value)) return true;
        value = 0;
        return false;
    }

    private static void SelectComboTag(ComboBox combo, int value)
    {
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => int.TryParse(item.Tag?.ToString(), out var tag) && tag == value)
            ?? throw new InvalidDataException($"No layout option exists for value {value}.");
    }

    private void SaveOverlayItemChanges(IReadOnlyList<DesktopOverlayItemChange> changes)
    {
        Dispatcher.BeginInvoke(() =>
        {
            foreach (var change in changes)
            {
                foreach (var group in _groups)
                {
                    if (group.Id == change.GroupId) continue;
                    var removedPath = group.ItemPaths.RemoveAll(path => PathComparer.Equals(path, change.ItemPath)) > 0;
                    var removedPosition = group.ItemPositions.Remove(change.ItemPath);
                    if (removedPath || removedPosition)
                        group.NotifyItemsChanged();
                }

                if (change.GroupId is not null)
                {
                    _groupState.DesktopItemPositions.Remove(change.ItemPath);
                    var target = _groups.FirstOrDefault(group => group.Id == change.GroupId);
                    if (target is null)
                    {
                        GroupStatusText.Text = $"오버레이가 알 수 없는 그룹 ID를 반환했습니다: {change.GroupId}";
                        return;
                    }
                    if (!target.ItemPaths.Contains(change.ItemPath, PathComparer))
                    {
                        target.ItemPaths.Add(change.ItemPath);
                        target.NotifyItemsChanged();
                    }
                    if (change.X is int x && change.Y is int y)
                        target.ItemPositions[change.ItemPath] = new DesktopGroupItemPosition(x, y);
                }
                else if (change.X is int desktopX && change.Y is int desktopY)
                {
                    _groupState.DesktopItemPositions[change.ItemPath] =
                        new DesktopGroupItemPosition(desktopX, desktopY);
                }
            }

            UpdateItemGroupLabels();
            GroupsList.Items.Refresh();
            SaveGroupChanges($"{changes.Count}개 항목의 그룹 배정을 저장했습니다.");
        });
    }

    private void SaveOverlayGroupPosition(string groupId, int x, int y)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var group = _groups.FirstOrDefault(candidate => candidate.Id == groupId);
            if (group is null) return;
            if (group.PositionX == x && group.PositionY == y) return;
            group.PositionX = x;
            group.PositionY = y;
            SaveGroupChanges($"'{group.Name}' 그룹 위치를 저장했습니다.");
            UpdateGroupSelection();
        });
    }

    private void SaveOverlayGroupSize(string groupId, int width, int height)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var group = _groups.FirstOrDefault(candidate => candidate.Id == groupId);
            if (group is null || (group.Width == width && group.Height == height)) return;
            group.Width = width;
            group.Height = height;
            SaveGroupChanges($"'{group.Name}' 그룹 크기를 저장했습니다.");
            UpdateGroupSelection();
        });
    }

    private void ReportOverlayMessage(string message)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_overlay is not null) OverlayStatusText.Text = message;
        });
    }

    private DesktopOverlayTheme CreateDesktopOverlayTheme()
    {
        var resources = Application.Current.Resources;
        var surface = ((SolidColorBrush)resources["SurfaceBrush"]).Color;
        var elevated = ((SolidColorBrush)resources["GroupHeaderBrush"]).Color;
        var accent = ((SolidColorBrush)resources["AccentBrush"]).Color;
        var text = ((SolidColorBrush)resources["PrimaryTextBrush"]).Color;
        var opacity = (byte)Math.Round(255 * (1 - Math.Clamp(_app.Appearance.Transparency, 0, 100) / 100));
        var iconBackground = ParseColor(
            _app.Appearance.IconBackgroundColor ?? ThemeService.GetDefaultIconBackgroundColor(_app.Appearance.Theme));
        var iconBackgroundOpacity = (byte)Math.Round(255 * (1 - Math.Clamp(_app.Appearance.IconBackgroundTransparency, 0, 100) / 100));
        return new DesktopOverlayTheme(
            ToColorRef(surface),
            ToColorRef(elevated),
            ToColorRef(iconBackground),
            ToColorRef(accent),
            ToColorRef(text),
            opacity,
            iconBackgroundOpacity,
            _app.Appearance.UseShadow,
            (int)Math.Round(_app.Appearance.CornerRadius));
    }

    private static int ToColorRef(Color color) => color.R | (color.G << 8) | (color.B << 16);

    private void UpdateOverlayControls(bool running)
    {
        StartOverlayButton.IsEnabled = !running && _groupStoreReady && !_isRefreshingDesktopItems;
        StopOverlayButton.IsEnabled = running;
        HideOverlayButton.IsEnabled = running && !_explorerRecoveryInProgress;
        ArrangeIconsButton.IsEnabled = running && !_explorerRecoveryInProgress && !_isArrangingIcons;
        SnapToGridCheckBox.IsEnabled = _groupStoreReady && !_isRefreshingDesktopItems
            && !_explorerRecoveryInProgress && !_isStartingOverlay && !_isChangingSnapSetting && !_isChangingLayoutSettings;
        var canChangeLayout = _groupStoreReady && !_isRefreshingDesktopItems && !_explorerRecoveryInProgress
            && !_isStartingOverlay && !_isChangingLayoutSettings;
        GridSpacingPicker.IsEnabled = canChangeLayout;
        IconSizePicker.IsEnabled = canChangeLayout;
        SortOrderPicker.IsEnabled = canChangeLayout;
        SortCriteriaPicker.IsEnabled = canChangeLayout;
        ArrangeDirectionPicker.IsEnabled = canChangeLayout;
        HideOverlayButton.Content = _overlayHidden ? "오버레이 다시 표시" : "오버레이 숨기기";
        var canRouteUnityInput = running && !_explorerRecoveryInProgress && _wallpaperRenderer.HasUnityInputBridge;
        UnityInputForwardingCheckBox.IsEnabled = canRouteUnityInput;
        UnityInputForwardingCheckBox.ToolTip = _wallpaperRenderer.HasUnityInputBridge
            ? "빈 바탕화면 포인터 입력을 Unity Input System으로 전달합니다. 그룹과 아이콘 입력은 Hub가 처리합니다."
            : "체크할 수 있지만, 입력을 전달하려면 Hub의 배경화면 페이지에서 Unity Player를 먼저 실행해야 합니다.";
        if (!canRouteUnityInput && UnityInputForwardingCheckBox.IsChecked == true)
        {
            _suppressUnityOptionPersistence = true;
            UnityInputForwardingCheckBox.IsChecked = false;
            _suppressUnityOptionPersistence = false;
        }
        if (_wallpaperRenderer.HasUnityInputBridge)
        {
            UnityInputForwardingCheckBox.ToolTip = _overlayHidden
                ? "오버레이 숨김 상태: 체크하면 빈 바탕화면의 전체 마우스 입력을 Unity로 전달합니다."
                : "오버레이 표시 상태: Unity는 포인터와 짧은 좌클릭만 받습니다. 드래그와 우클릭은 Hub/Windows가 처리합니다.";
        }
        UnityInputBridgeStatusText.Text = !running
            ? "Unity 배경과 바탕화면 오버레이를 시작하면 입력 전달을 설정할 수 있습니다."
            : !_wallpaperRenderer.HasUnityInputBridge
                ? "실행 중인 Unity 배경이 입력 브리지를 제공하지 않습니다."
                : UnityInputForwardingCheckBox.IsChecked == true
                    ? _wallpaperRenderer.UnityInputBridgeConnected
                        ? "연결됨 · 그룹과 아이콘은 Hub가, 빈 바탕화면 입력은 Unity가 처리합니다."
                        : "Unity 입력 브리지 연결 대기 중…"
                    : "빈 바탕화면 입력 전달 꺼짐";
        UpdateUnityStateBridgeControls();
        var canManageGroups = _groupStoreReady && !_isRefreshingDesktopItems && !_explorerRecoveryInProgress && !_isStartingOverlay;
        var canEditItems = !running && _groupStoreReady && !_isRefreshingDesktopItems;
        CreateGroupButton.IsEnabled = canManageGroups;
        // Group create/rename/delete are synchronized with the live overlay;
        // file-to-group assignment remains disabled while the overlay is active.
        GroupsList.IsEnabled = _groupStoreReady;
        DesktopItemsList.IsEnabled = canEditItems;
        RefreshDesktopItemsButton.IsEnabled = _groupStoreReady && !_isRefreshingDesktopItems
            && !_isRefreshingOverlayItems && !_explorerRecoveryInProgress;
        UpdateGroupSelection();
    }

    private void UpdateUnityStateBridgeControls()
    {
        var available = _wallpaperRenderer.HasUnityStateBridge;
        UnityStateForwardingCheckBox.IsEnabled = available;
        UnityAudioForwardingCheckBox.IsEnabled = available && UnityStateForwardingCheckBox.IsChecked == true;
        if (!available && UnityStateForwardingCheckBox.IsChecked == true)
        {
            _suppressUnityOptionPersistence = true;
            UnityStateForwardingCheckBox.IsChecked = false;
            UnityAudioForwardingCheckBox.IsChecked = false;
            _suppressUnityOptionPersistence = false;
        }
        if (!available)
            UnityStateBridgeStatusText.Text = "Unity 배경을 실행하면 상태 전달을 켤 수 있습니다.";
    }

    private bool _allowClose;
    private bool _shutdownInProgress;

    public void RequestApplicationExit()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(new Action(RequestApplicationExit));
            return;
        }
        Close();
    }

    public void RestoreDesktopIconsForSessionEnding()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(new Action(RestoreDesktopIconsForSessionEnding));
            return;
        }

        if (_desktopIconSession is null) return;
        try
        {
            _desktopIconSession.Restore();
            _desktopIconSession = null;
            _recoveryWatchdog?.MarkRestored();
            _recoveryWatchdog = null;
        }
        catch (Exception ex)
        {
            // Keep the watchdog marker intact so it can recover after this
            // process exits; normal application shutdown can also retry.
            ReportOverlayMessage($"로그아웃 중 바탕화면 아이콘 복구 실패: {ex}");
        }
    }

    private async void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;
        if (!_app.ExitRequested)
        {
            e.Cancel = true;
            Hide();
            AppBehaviorStatusText.Text = "허브가 트레이에서 계속 실행 중입니다.";
            return;
        }
        e.Cancel = true;
        // Closing may be raised again while an async restoration is in flight
        // (for example, from the context-menu deactivation path). Keep the
        // window alive and let the first shutdown pass finish.
        if (_shutdownInProgress) return;
        _shutdownInProgress = true;
        SetOverlayToggleHotKey(false);
        IsEnabled = false;
        _suppressUnityOptionPersistence = true;
        UnityInputForwardingCheckBox.IsChecked = false;
        UnityStateForwardingCheckBox.IsChecked = false;
        UnityAudioForwardingCheckBox.IsChecked = false;
        _suppressUnityOptionPersistence = false;
        _unityAudioTimer.Stop();
        _audioLevelCapture?.Dispose();
        _audioLevelCapture = null;
        if (_desktopIconSession is not null)
        {
            try
            {
                var session = _desktopIconSession;
                var message = await Task.Run(session.Restore);
                _desktopIconSession = null;
                _recoveryWatchdog?.MarkRestored();
                _recoveryWatchdog = null;
                GroupStatusText.Text = "종료 시 자동 복원: " + message;
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"종료 중 아이콘 복원에 실패했습니다. 복구 감시자가 프로세스 종료 후 복원을 시도합니다. 실패하면 바탕화면 우클릭 → 보기 → 바탕 화면 아이콘 표시를 사용하세요.\n\n{ex.Message}",
                    "바탕화면 복구 확인", MessageBoxButton.OK, MessageBoxImage.Warning);
                IsEnabled = true;
                _shutdownInProgress = false;
                return;
            }
        }
        else
        {
            try
            {
                _recoveryWatchdog?.MarkRestored();
                _recoveryWatchdog = null;
            }
            catch (Exception ex)
            {
                ReportOverlayMessage($"복구 표식 정리 실패: {ex}");
            }
        }

        try
        {
            _unityStateTimer.Stop();
            _desktopOcclusionTimer.Stop();
            _slideshowTimer.Stop();
            ResetWallpaperPreview();
            _activeRenderedWallpaper = null;
            _wallpaperRenderer.Stop();
            if (_overlay is not null) await _overlay.StopAsync();
        }
        catch (Exception ex)
        {
            IsEnabled = true;
            _shutdownInProgress = false;
            MessageBox.Show(this, $"오버레이 종료를 완료하지 못했습니다. 다시 종료를 시도해 주세요.\n\n{ex.Message}",
                "오버레이 종료 실패", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _desktopChangeRefreshTimer.Stop();
        foreach (var watcher in _desktopDirectoryWatchers) watcher.Dispose();
        _desktopDirectoryWatchers.Clear();
        _overlay = null;
        // Defer the final Close until this Closing event's dispatcher/message
        // stack has unwound. Calling Close inline can re-enter WPF's close
        // pipeline and throw VerifyNotClosing from an async continuation.
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _allowClose = true;
            Close();
        }));
    }

    private IntPtr WindowMessageHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMessage != 0 && unchecked((uint)message) == _taskbarCreatedMessage)
        {
            handled = true;
            if (!_explorerRecoveryInProgress)
            {
                _explorerRecoveryInProgress = true;
                SetOverlayToggleHotKey(false);
                UpdateOverlayControls(_overlay is not null);
                _ = RecoverAfterExplorerRestartAsync();
            }
        }
        if (message == WmHotKey && wParam.ToInt32() == OverlayToggleHotKeyId)
        {
            handled = true;
            if (_overlay is not null && !_explorerRecoveryInProgress)
                _ = Dispatcher.BeginInvoke(new Action(() => ToggleOverlayVisibility_Click(this, new RoutedEventArgs())));
        }
        return IntPtr.Zero;
    }

    private void SetOverlayToggleHotKey(bool enabled)
    {
        var hwnd = _windowMessageSource?.Handle ?? 0;
        if (enabled)
        {
            if (_overlayToggleHotKeyRegistered || hwnd == 0) return;
            _overlayToggleHotKeyRegistered = RegisterHotKey(
                hwnd, OverlayToggleHotKeyId, ModControl | ModAlt | ModNoRepeat, VkH);
            if (!_overlayToggleHotKeyRegistered)
                ReportOverlayMessage($"Overlay toggle hotkey Ctrl+Alt+H unavailable: RegisterHotKey error={Marshal.GetLastWin32Error()}.");
            return;
        }

        if (!_overlayToggleHotKeyRegistered || hwnd == 0) return;
        UnregisterHotKey(hwnd, OverlayToggleHotKeyId);
        _overlayToggleHotKeyRegistered = false;
    }

    private async Task RecoverAfterExplorerRestartAsync()
    {
        _suppressUnityOptionPersistence = true;
        UnityInputForwardingCheckBox.IsChecked = false;
        _suppressUnityOptionPersistence = false;
        var renderedWallpaper = _activeRenderedWallpaper;
        try
        {
            if (_desktopIconSession is null && _overlay is null && renderedWallpaper is null) return;

            for (var attempt = 1; attempt <= 5; attempt++)
            {
                await Task.Delay(attempt == 1 ? 750 : 1000);
                try
                {
                    if (_desktopIconSession is not null)
                    {
                        var session = _desktopIconSession;
                        var result = await Task.Run(session.Restore);
                        _desktopIconSession = null;
                        _recoveryWatchdog?.MarkRestored();
                        _recoveryWatchdog = null;
                        GroupStatusText.Text = $"Explorer 재시작 후 기본 아이콘 복원: {result}";
                    }

                    if (_overlay is not null) await _overlay.StopAsync();
                    _overlay = null;
                    _overlayHidden = false;
                    OverlayStatusText.Text = "Explorer 재시작으로 중지됨 · 오버레이를 다시 시작하세요";
                    if (renderedWallpaper is not null && _activeRenderedWallpaper?.Id == renderedWallpaper.Id)
                    {
                        _wallpaperRenderer.Stop();
                        await Task.Delay(500);
                        if (renderedWallpaper.Kind == WallpaperKind.Video)
                            await _wallpaperRenderer.StartVideoAsync(renderedWallpaper.Sources.Single());
                        else
                        {
                            await _wallpaperRenderer.StartUnityAsync(renderedWallpaper.Sources.Single());
                            StartDesktopOcclusionMonitoring();
                        }
                        WallpaperStatusText.Text = $"Explorer 재시작 후 {renderedWallpaper.KindLabel} 배경을 다시 배치했습니다.";
                    }
                    UpdateOverlayControls(false);
                    return;
                }
                catch (Exception ex)
                {
                    OverlayStatusText.Text = $"Explorer 복구 {attempt}/5회 재시도: {ex.Message}";
                }
            }

            MessageBox.Show(this,
                "Explorer 재시작 후 기본 아이콘을 자동 복원하지 못했습니다. 바탕화면에서 우클릭 → 보기 → 바탕 화면 아이콘 표시를 확인하세요. 복구 감시자는 종료 시 다시 시도합니다.",
                "바탕화면 복구 확인", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _explorerRecoveryInProgress = false;
            UpdateOverlayControls(_overlay is not null);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessage(string message);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint hwnd, int id);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private static Task<List<DesktopShellItem>> EnumerateDesktopShellItemsAsync()
    {
        var completion = new TaskCompletionSource<List<DesktopShellItem>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.TrySetResult(DesktopShellNamespace.EnumerateItems());
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "Desktop Shell enumeration"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static (int Width, int Height) GetDesktopPixelSize() =>
        (Math.Max(1, GetSystemMetrics(0)), Math.Max(1, GetSystemMetrics(1)));

    private void AssignItems_Click(object sender, RoutedEventArgs e)
    {
        if (!_groupStoreReady || _selectedGroup is null) return;
        var selected = DesktopItemsList.SelectedItems.Cast<DesktopItemRow>().Where(item => item.IsAvailable).ToArray();
        if (selected.Length == 0)
        {
            GroupStatusText.Text = "현재 바탕화면에서 확인되는 항목을 하나 이상 선택하세요.";
            return;
        }

        foreach (var item in selected)
        {
            if (_selectedGroup.ItemPaths.Contains(item.Path, PathComparer)) continue;
            foreach (var group in _groups)
            {
                var removedPath = group.ItemPaths.RemoveAll(path => PathComparer.Equals(path, item.Path)) > 0;
                var removedPosition = group.ItemPositions.Remove(item.Path);
                if (removedPath || removedPosition) group.NotifyItemsChanged();
            }
            _selectedGroup.ItemPaths.Add(item.Path);
            _selectedGroup.NotifyItemsChanged();
        }
        UpdateItemGroupLabels();
        GroupsList.Items.Refresh();
        SaveGroupChanges($"{selected.Length}개 항목을 '{_selectedGroup.Name}' 그룹에 배정했습니다. 파일 위치는 변경하지 않았습니다.");
    }

    private void UnassignItems_Click(object sender, RoutedEventArgs e)
    {
        if (!_groupStoreReady || _selectedGroup is null) return;
        var selected = DesktopItemsList.SelectedItems.Cast<DesktopItemRow>().ToArray();
        var removedCount = 0;
        foreach (var item in selected)
        {
            removedCount += _selectedGroup.ItemPaths.RemoveAll(path => PathComparer.Equals(path, item.Path));
            _selectedGroup.ItemPositions.Remove(item.Path);
        }
        if (removedCount == 0)
        {
            GroupStatusText.Text = "선택한 항목은 현재 그룹에 배정되어 있지 않습니다.";
            return;
        }

        _selectedGroup.NotifyItemsChanged();
        UpdateItemGroupLabels();
        GroupsList.Items.Refresh();
        SaveGroupChanges($"{removedCount}개 항목을 '{_selectedGroup.Name}' 그룹에서 제외했습니다.");
    }

    private string? PromptForGroupName(string title, string initialName, string? excludedGroupId = null, bool forceTopmost = false)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 400,
            Height = 170,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.ToolWindow,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            Topmost = forceTopmost,
            ShowActivated = true,
            ShowInTaskbar = false,
            Background = (Brush)Application.Current.Resources["SurfaceBrush"],
            Foreground = (Brush)Application.Current.Resources["PrimaryTextBrush"]
        };
        var input = new TextBox
        {
            Text = initialName,
            Margin = new Thickness(0, 7, 0, 14),
            Background = (Brush)Application.Current.Resources["ElevatedSurfaceBrush"],
            Foreground = (Brush)Application.Current.Resources["PrimaryTextBrush"],
            BorderBrush = (Brush)Application.Current.Resources["BorderBrush"],
            MaxLength = 64
        };
        string? result = null;
        var confirm = new Button { Content = "확인", IsDefault = true, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0) };
        confirm.Click += (_, _) =>
        {
            var name = input.Text.Trim();
            if (name.Length == 0 || name.Any(char.IsControl))
            {
                MessageBox.Show(dialog, "그룹 이름을 입력하세요.", title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (_groups.Any(group => group.Id != excludedGroupId && string.Equals(group.Name, name, StringComparison.CurrentCultureIgnoreCase)))
            {
                MessageBox.Show(dialog, "같은 이름의 그룹이 이미 있습니다.", title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            result = name;
            dialog.DialogResult = true;
        };
        var cancel = new Button { Content = "취소", IsCancel = true, Padding = new Thickness(12, 5, 12, 5) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(confirm);
        buttons.Children.Add(cancel);
        var content = new StackPanel { Margin = new Thickness(16) };
        content.Children.Add(new TextBlock { Text = "그룹 이름", Foreground = (Brush)Application.Current.Resources["SecondaryTextBrush"] });
        content.Children.Add(input);
        content.Children.Add(buttons);
        dialog.Content = content;
        dialog.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        dialog.ShowDialog();
        return dialog.DialogResult == true ? result : null;
    }

    private void SaveGroupChanges(string successMessage)
    {
        _groupState.Groups = _groups.ToList();
        try
        {
            _app.DesktopGroupStore.Save(_groupState);
            GroupStatusText.Text = successMessage;
            _groupStateDirty = false;
            _groupSaveError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            _groupStateDirty = true;
            _groupSaveError = ex.Message;
            GroupStatusText.Text = $"그룹 변경은 화면에 반영됐지만 저장하지 못했습니다: {ex.Message}";
            MessageBox.Show(this, GroupStatusText.Text, "그룹 저장 실패", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        UpdateOverviewGroupCount();
        UpdateGroupSelection();
    }

    private void UpdateOverviewGroupCount()
    {
        DesktopGroupCount.Text = _groupStoreReady ? _groups.Count.ToString() : "—";
        DesktopGroupCountStatus.Text = !_groupStoreReady ? "불러오기 실패" : _groupStateDirty ? "저장되지 않음" : "Hub 저장 데이터";
        DesktopGroupCountStatus.ToolTip = _groupStoreError ?? _groupSaveError;
    }

    private void GroupsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedGroup = GroupsList.SelectedItem as DesktopGroup;
        UpdateGroupSelection();
    }

    private void DesktopItemsList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateGroupSelection();

    private void UpdateGroupSelection()
    {
        var selectedGroup = GroupsList.SelectedItem as DesktopGroup;
        var groupChanged = !string.Equals(_selectedGroup?.Id, selectedGroup?.Id, StringComparison.Ordinal);
        _selectedGroup = selectedGroup;
        if (groupChanged) RefreshDesktopItemsView();
        var hasSelectedItems = DesktopItemsList.SelectedItems.Count > 0;
        var canManageGroups = _groupStoreReady && !_isRefreshingDesktopItems && !_explorerRecoveryInProgress && !_isStartingOverlay;
        var canEditItems = _groupStoreReady && _overlay is null && !_isRefreshingDesktopItems;
        RenameGroupButton.IsEnabled = canManageGroups && _selectedGroup is not null;
        DeleteGroupButton.IsEnabled = canManageGroups && _selectedGroup is not null;
        AssignItemsButton.IsEnabled = canEditItems && _selectedGroup is not null && hasSelectedItems;
        UnassignItemsButton.IsEnabled = canEditItems && _selectedGroup is not null && hasSelectedItems;
        GroupSelectionLabel.Text = _selectedGroup is null
            ? "그룹을 선택해 항목을 배정하세요."
            : $"선택 그룹: {_selectedGroup.Name} · {_selectedGroup.ItemPaths.Count}개 항목";
        GroupGeometryLabel.Text = _selectedGroup is null
            ? "위치와 크기는 오버레이에서 조절합니다."
            : $"위치 {_selectedGroup.PositionX ?? 0}, {_selectedGroup.PositionY ?? 0} · 크기 {_selectedGroup.Width ?? 280} × {(_selectedGroup.Height is int height ? height.ToString() : "자동")} px";
    }

    private void DesktopItemsSearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshDesktopItemsView();

    private void DesktopItemsFilterPicker_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshDesktopItemsView();

    private bool FilterDesktopItem(object value)
    {
        if (value is not DesktopItemRow item) return false;

        var query = DesktopItemsSearchBox?.Text?.Trim();
        if (!string.IsNullOrEmpty(query)
            && !item.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            && !item.Path.Contains(query, StringComparison.CurrentCultureIgnoreCase)) return false;

        return DesktopItemsFilterPicker?.SelectedIndex switch
        {
            1 => !_groups.Any(group => group.ItemPaths.Contains(item.Path, PathComparer)),
            2 => _selectedGroup is not null && _selectedGroup.ItemPaths.Contains(item.Path, PathComparer),
            3 => !item.IsAvailable,
            _ => true
        };
    }

    private void RefreshDesktopItemsView()
    {
        if (_isRefreshingDesktopItemView) return;
        _isRefreshingDesktopItemView = true;
        try { _desktopItemsView.Refresh(); }
        finally { _isRefreshingDesktopItemView = false; }
    }

    private void SetGroupControlsEnabled(bool enabled)
    {
        CreateGroupButton.IsEnabled = enabled;
        StartOverlayButton.IsEnabled = enabled;
        GroupsList.IsEnabled = enabled;
        RefreshDesktopItemsButton.IsEnabled = enabled;
        GridSpacingPicker.IsEnabled = enabled;
        IconSizePicker.IsEnabled = enabled;
        SnapToGridCheckBox.IsEnabled = enabled;
        RenameGroupButton.IsEnabled = false;
        DeleteGroupButton.IsEnabled = false;
        AssignItemsButton.IsEnabled = false;
        UnassignItemsButton.IsEnabled = false;
    }

    private void UpdateItemGroupLabels()
    {
        var assignmentByPath = new Dictionary<string, string>(PathComparer);
        foreach (var group in _groups)
        {
            foreach (var path in group.ItemPaths) assignmentByPath[path] = group.Name;
        }

        foreach (var item in _desktopItems)
        {
            item.GroupName = assignmentByPath.TryGetValue(item.Path, out var groupName) ? groupName : "미배정";
        }
        RefreshDesktopItemsView();
    }

    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

    private void SetPage(int pageIndex)
    {
        if (pageIndex != 2) ResetWallpaperPreview();
        foreach (var page in _pages)
        {
            page.Visibility = Visibility.Collapsed;
        }

        _pages[pageIndex].Visibility = Visibility.Visible;
        PageTitle.Text = new[] { "개요", "바탕화면 그룹", "배경화면", "설정" }[pageIndex];

        for (var index = 0; index < _navigationButtons.Length; index++)
        {
            var selected = index == pageIndex;
            _navigationButtons[index].Background = selected
                ? new SolidColorBrush(Color.FromArgb(38, ParseColor(_app.Appearance.AccentColor).R, ParseColor(_app.Appearance.AccentColor).G, ParseColor(_app.Appearance.AccentColor).B))
                : Brushes.Transparent;
            _navigationButtons[index].BorderBrush = selected ? new SolidColorBrush(Color.FromArgb(90, ParseColor(_app.Appearance.AccentColor).R, ParseColor(_app.Appearance.AccentColor).G, ParseColor(_app.Appearance.AccentColor).B)) : Brushes.Transparent;
            _navigationButtons[index].Foreground = selected
                ? (Brush)Application.Current.Resources["AccentBrush"]
                : (Brush)Application.Current.Resources["PrimaryTextBrush"];
        }

        if (_app.Appearance.UseAnimations)
        {
            _pages[pageIndex].Opacity = 0;
            _pages[pageIndex].BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        }
        else
        {
            foreach (var page in _pages)
            {
                page.BeginAnimation(OpacityProperty, null);
                page.Opacity = 1;
            }
        }
    }

    private void ThemePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingAppearance || ThemePicker.SelectedIndex < 0)
        {
            return;
        }

        _app.Appearance.Theme = (DesktopHub.Models.ThemeMode)ThemePicker.SelectedIndex;
        _isInitializingAppearance = true;
        SurfaceColorInput.Text = _app.Appearance.SurfaceColor ?? ThemeService.GetDefaultSurfaceColor(_app.Appearance.Theme);
        GroupHeaderColorInput.Text = _app.Appearance.GroupHeaderColor ?? ThemeService.GetDefaultGroupHeaderColor(_app.Appearance.Theme);
        IconBackgroundColorInput.Text = _app.Appearance.IconBackgroundColor ?? ThemeService.GetDefaultIconBackgroundColor(_app.Appearance.Theme);
        TextColorInput.Text = _app.Appearance.TextColor ?? ThemeService.GetDefaultTextColor(_app.Appearance.Theme);
        _isInitializingAppearance = false;
        ApplyAppearance();
    }

    private void IconBackgroundTransparencySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializingAppearance || !IsLoaded) return;

        _app.Appearance.IconBackgroundTransparency = Math.Round(IconBackgroundTransparencySlider.Value);
        UpdateAppearanceLabels();
        ApplyAppearance();
    }

    private void Accent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string color })
        {
            _app.Appearance.AccentColor = color;
            ApplyAppearance();
        }
    }

    private void SurfaceColorInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitializingAppearance)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(SurfaceColorInput.Text))
        {
            _app.Appearance.SurfaceColor = null;
            ApplyAppearance();
        }
        else if (ThemeService.IsValidColor(SurfaceColorInput.Text))
        {
            _app.Appearance.SurfaceColor = SurfaceColorInput.Text;
            ApplyAppearance();
        }
    }

    private void GroupHeaderColorInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitializingAppearance) return;

        if (string.IsNullOrWhiteSpace(GroupHeaderColorInput.Text))
        {
            _app.Appearance.GroupHeaderColor = null;
            ApplyAppearance();
        }
        else if (ThemeService.IsValidColor(GroupHeaderColorInput.Text))
        {
            _app.Appearance.GroupHeaderColor = GroupHeaderColorInput.Text;
            ApplyAppearance();
        }
    }

    private void IconBackgroundColorInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitializingAppearance) return;

        if (string.IsNullOrWhiteSpace(IconBackgroundColorInput.Text))
        {
            _app.Appearance.IconBackgroundColor = null;
            ApplyAppearance();
        }
        else if (ThemeService.IsValidColor(IconBackgroundColorInput.Text))
        {
            _app.Appearance.IconBackgroundColor = IconBackgroundColorInput.Text;
            ApplyAppearance();
        }
    }

    private void TextColorInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitializingAppearance)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(TextColorInput.Text))
        {
            _app.Appearance.TextColor = null;
            ApplyAppearance();
        }
        else if (ThemeService.IsValidColor(TextColorInput.Text))
        {
            _app.Appearance.TextColor = TextColorInput.Text;
            ApplyAppearance();
        }
    }

    private void CornerRadiusSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializingAppearance || !IsLoaded)
        {
            return;
        }

        _app.Appearance.CornerRadius = Math.Round(CornerRadiusSlider.Value);
        UpdateAppearanceLabels();
        ApplyAppearance();
    }

    private void TransparencySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializingAppearance || !IsLoaded)
        {
            return;
        }

        _app.Appearance.Transparency = Math.Round(TransparencySlider.Value);
        UpdateAppearanceLabels();
        ApplyAppearance();
    }

    private void EffectsCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializingAppearance)
        {
            return;
        }

        _app.Appearance.UseShadow = ShadowCheckBox.IsChecked == true;
        _app.Appearance.UseAnimations = AnimationCheckBox.IsChecked == true;
        ApplyAppearance();
    }

    private void StartWithWindowsCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializingHubSettings) return;
        var enabled = StartWithWindowsCheckBox.IsChecked == true;
        var previous = _app.HubSettings.StartWithWindows;
        try
        {
            WindowsStartupRegistration.SetEnabled(enabled);
            _app.HubSettings.StartWithWindows = enabled;
            _app.SaveHubSettings();
            AppBehaviorStatusText.Text = enabled
                ? "자동 시작이 설정됐습니다. 다음 로그인부터 허브가 트레이에서 시작됩니다."
                : "Windows 로그인 시 자동 시작을 해제했습니다.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException)
        {
            _app.HubSettings.StartWithWindows = previous;
            try { WindowsStartupRegistration.SetEnabled(previous); } catch { }
            _isInitializingHubSettings = true;
            StartWithWindowsCheckBox.IsChecked = previous;
            _isInitializingHubSettings = false;
            AppBehaviorStatusText.Text = $"자동 시작 설정에 실패했습니다: {ex.Message}";
        }
    }

    private void StartupRestoreDelaySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var seconds = Math.Clamp((int)Math.Round(e.NewValue / 5.0) * 5, 0, 180);
        StartupRestoreDelayValue.Text = $"{seconds}초";
        if (_isInitializingHubSettings) return;
        _app.HubSettings.StartupRestoreDelaySeconds = seconds;
        _app.SaveHubSettings();
    }
    private void ApplyAppearance()
    {
        ThemeService.Apply(Application.Current.Resources, _app.Appearance);
        UpdateNavigationColors();
        _app.SaveAppearance();
        if (_overlay is not null)
        {
            try
            {
                _overlay.UpdateTheme(CreateDesktopOverlayTheme());
            }
            catch (InvalidOperationException ex)
            {
                GroupStatusText.Text = $"Appearance는 저장됐지만 오버레이에 적용하지 못했습니다: {ex.Message}";
            }
        }
    }

    private void UpdateNavigationColors()
    {
        var selectedIndex = Array.FindIndex(_pages, page => page.Visibility == Visibility.Visible);
        for (var index = 0; index < _navigationButtons.Length; index++)
        {
            var selected = index == selectedIndex;
            var accent = ParseColor(_app.Appearance.AccentColor);
            _navigationButtons[index].Background = selected
                ? new SolidColorBrush(Color.FromArgb(38, accent.R, accent.G, accent.B))
                : Brushes.Transparent;
            _navigationButtons[index].BorderBrush = selected
                ? new SolidColorBrush(Color.FromArgb(90, accent.R, accent.G, accent.B))
                : Brushes.Transparent;
            _navigationButtons[index].Foreground = selected
                ? (Brush)Application.Current.Resources["AccentBrush"]
                : (Brush)Application.Current.Resources["PrimaryTextBrush"];
        }
    }

    private void UpdateAppearanceLabels()
    {
        CornerRadiusValue.Text = $"{Math.Round(CornerRadiusSlider.Value)}";
        TransparencyValue.Text = $"{Math.Round(TransparencySlider.Value)}%";
        IconBackgroundTransparencyValue.Text = $"{Math.Round(IconBackgroundTransparencySlider.Value)}%";
    }

    private void LoadWallpapers()
    {
        try
        {
            foreach (var wallpaper in _app.WallpaperLibraryStore.Load()) _wallpapers.Add(wallpaper);
            WallpaperStatusText.Text = $"라이브러리 {_wallpapers.Count}개 항목 · 설정 파일: %LOCALAPPDATA%\\AwesomeWallPaper\\wallpapers.json";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            WallpaperStatusText.Text = $"배경화면 목록을 읽지 못했습니다: {ex.Message}";
        }

        UpdateWallpaperOverviewCount();
    }

    private void UpdateWallpaperOverviewCount()
    {
        WallpaperCount.Text = _wallpapers.Count.ToString();
        WallpaperCountStatus.Text = "저장된 항목";
    }

    private void AddWallpaperMenu_Click(object sender, RoutedEventArgs e)
    {
        AddWallpaperPopup.IsOpen = !AddWallpaperPopup.IsOpen;
    }

    private void AddWallpaperImage_Click(object sender, RoutedEventArgs e)
    {
        AddWallpaperPopup.IsOpen = false;
        AddWallpaperFiles(WallpaperKind.Image, "이미지|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.webp", false);
    }

    private void AddWallpaperSlideshow_Click(object sender, RoutedEventArgs e)
    {
        AddWallpaperPopup.IsOpen = false;
        AddWallpaperFiles(WallpaperKind.Slideshow, "이미지|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.webp", true);
    }

    private void AddWallpaperVideo_Click(object sender, RoutedEventArgs e)
    {
        AddWallpaperPopup.IsOpen = false;
        AddWallpaperFiles(WallpaperKind.Video, "동영상|*.mp4;*.wmv;*.avi;*.mov", false);
    }

    private void AddWallpaperUnity_Click(object sender, RoutedEventArgs e)
    {
        AddWallpaperPopup.IsOpen = false;
        AddWallpaperFiles(WallpaperKind.Unity, "Unity Player|*.exe", false);
    }

    private void AddWallpaperFiles(WallpaperKind kind, string filter, bool multiple)
    {
        var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true, Multiselect = multiple, Title = kind == WallpaperKind.Slideshow ? "슬라이드쇼에 사용할 이미지 선택" : "배경화면 파일 선택" };
        if (dialog.ShowDialog(this) != true) return;
        var paths = dialog.FileNames.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (kind == WallpaperKind.Slideshow && paths.Count < 2)
        {
            MessageBox.Show(this, "슬라이드쇼에는 이미지를 두 장 이상 선택해 주세요.", "슬라이드쇼", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var name = kind == WallpaperKind.Slideshow ? $"이미지 슬라이드쇼 ({paths.Count})" : Path.GetFileNameWithoutExtension(paths[0]);
        AddWallpaper(new WallpaperItem { Name = name, Kind = kind, Sources = paths });
    }

    private void AddWallpaper(WallpaperItem item)
    {
        _wallpapers.Add(item);
        WallpaperLibraryList.SelectedItem = item;
        SaveWallpapers();
    }

    private void RemoveWallpaper_Click(object sender, RoutedEventArgs e)
    {
        if (WallpaperLibraryList.SelectedItem is not WallpaperItem item) return;
        StopSlideshow();
        _wallpapers.Remove(item);
        SaveWallpapers();
        UpdateWallpaperDetails();
    }

    private void SaveWallpapers()
    {
        UpdateWallpaperOverviewCount();
        try
        {
            _app.WallpaperLibraryStore.Save(_wallpapers);
            WallpaperStatusText.Text = $"라이브러리 저장 완료 · {_wallpapers.Count}개 항목";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            WallpaperStatusText.Text = $"라이브러리 저장 실패: {ex.Message}";
        }
    }

    private void WallpaperLibraryList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateWallpaperDetails();

    private void UpdateWallpaperDetails()
    {
        ResetWallpaperPreview();
        if (WallpaperLibraryList.SelectedItem is not WallpaperItem item)
        {
            UnityIntegrationPanel.Visibility = Visibility.Collapsed;
            WallpaperDetailTitle.Text = "배경을 선택하거나 추가하세요";
            WallpaperDetailKind.Text = "지원 형식: 이미지 · 슬라이드쇼 · 동영상 · Unity";
            WallpaperDetailSource.Text = "";
            WallpaperPreviewPlaceholder.Text = "이미지, 슬라이드쇼, 동영상을 선택하면 미리보기가 표시됩니다.";
            ApplyWallpaperButton.IsEnabled = false;
            SlideshowIntervalPanel.Visibility = Visibility.Collapsed;
            return;
        }
        _selectedWallpaper = item.Name;
        UnityIntegrationPanel.Visibility = item.Kind == WallpaperKind.Unity
            ? Visibility.Visible
            : Visibility.Collapsed;
        WallpaperDetailTitle.Text = item.Name;
        WallpaperDetailKind.Text = item.KindLabel;
        WallpaperDetailSource.Text = string.Join(Environment.NewLine, item.Sources);
        SlideshowIntervalPanel.Visibility = item.Kind == WallpaperKind.Slideshow ? Visibility.Visible : Visibility.Collapsed;
        if (item.Kind == WallpaperKind.Unity)
        {
            WallpaperPreviewPlaceholder.Text = "Unity 배경은 별도 플레이어에서 실행됩니다.";
        }
        else if (item.Kind is WallpaperKind.Image or WallpaperKind.Slideshow)
        {
            var imagePath = item.Sources.FirstOrDefault(File.Exists);
            if (imagePath is null)
            {
                WallpaperPreviewPlaceholder.Text = "이미지 파일을 찾을 수 없습니다.";
            }
            else
            {
                try
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 960;
                    bitmap.UriSource = new Uri(imagePath, UriKind.Absolute);
                    bitmap.EndInit();
                    bitmap.Freeze();
                    WallpaperImagePreview.Source = bitmap;
                    WallpaperImagePreview.Visibility = Visibility.Visible;
                    WallpaperPreviewPlaceholder.Visibility = Visibility.Collapsed;
                    if (item.Kind == WallpaperKind.Slideshow && item.Sources.Count > 1)
                        WallpaperDetailKind.Text += $" · 첫 이미지 미리보기 ({item.Sources.Count}장)";
                }
                catch (Exception ex)
                {
                    WallpaperPreviewPlaceholder.Text = $"이미지를 미리볼 수 없습니다: {ex.Message}";
                    WallpaperPreviewPlaceholder.Visibility = Visibility.Visible;
                    WallpaperImagePreview.Source = null;
                    WallpaperImagePreview.Visibility = Visibility.Collapsed;
                }
            }
        }
        else if (item.Kind == WallpaperKind.Video)
        {
            var videoPath = item.Sources.FirstOrDefault(File.Exists);
            if (videoPath is null)
            {
                WallpaperPreviewPlaceholder.Text = "동영상 파일을 찾을 수 없습니다.";
            }
            else
            {
                WallpaperVideoPreview.Source = new Uri(videoPath, UriKind.Absolute);
                WallpaperVideoPreview.Visibility = Visibility.Visible;
                WallpaperPreviewPlaceholder.Visibility = Visibility.Collapsed;
                WallpaperVideoPreview.Play();
            }
        }
        SelectComboTag(SlideshowIntervalPicker, item.IntervalMinutes);
        ApplyWallpaperButton.IsEnabled = true;
        WallpaperStatusText.Text = item.Kind switch
        {
            WallpaperKind.Image => "Windows 공식 데스크톱 배경 API로 전체 모니터에 적용할 수 있습니다.",
            WallpaperKind.Slideshow => $"이미지 {item.Sources.Count}개 · {item.IntervalMinutes}분 간격 · 앱 실행 중 순환합니다.",
            WallpaperKind.Video => "RaisedDesktopLayer에서 음소거 재생합니다. 지원 코덱은 Windows 환경에 따라 달라집니다.",
            WallpaperKind.Unity => "Unity Standalone을 -parentHWND로 RaisedDesktopLayer에 연결합니다.",
            _ => ""
        };
    }

    private void ResetWallpaperPreview()
    {
        if (WallpaperVideoPreview.Source is not null)
        {
            try { WallpaperVideoPreview.Stop(); }
            catch (InvalidOperationException) { }
            WallpaperVideoPreview.Source = null;
        }
        WallpaperVideoPreview.Visibility = Visibility.Collapsed;
        WallpaperImagePreview.Source = null;
        WallpaperImagePreview.Visibility = Visibility.Collapsed;
        WallpaperPreviewPlaceholder.Visibility = Visibility.Visible;
    }

    private void WallpaperVideoPreview_MediaEnded(object sender, RoutedEventArgs e)
    {
        if (WallpaperLibraryList.SelectedItem is not WallpaperItem { Kind: WallpaperKind.Video }) return;
        WallpaperVideoPreview.Position = TimeSpan.Zero;
        WallpaperVideoPreview.Play();
    }

    private void WallpaperVideoPreview_MediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (WallpaperLibraryList.SelectedItem is not WallpaperItem { Kind: WallpaperKind.Video }) return;
        try { WallpaperVideoPreview.Stop(); }
        catch (InvalidOperationException) { }
        WallpaperVideoPreview.Source = null;
        WallpaperVideoPreview.Visibility = Visibility.Collapsed;
        WallpaperPreviewPlaceholder.Text = "동영상을 미리볼 수 없습니다. 코덱 또는 파일을 확인하세요.";
        WallpaperPreviewPlaceholder.Visibility = Visibility.Visible;
    }

    private void SlideshowIntervalPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (WallpaperLibraryList.SelectedItem is not WallpaperItem { Kind: WallpaperKind.Slideshow } item
            || SlideshowIntervalPicker.SelectedItem is not ComboBoxItem { Tag: string minutesText }
            || !int.TryParse(minutesText, out var minutes)) return;
        item.IntervalMinutes = minutes;
        SaveWallpapers();
        if (_slideshowTimer.IsEnabled) _slideshowTimer.Interval = TimeSpan.FromMinutes(minutes);
    }

    private async void ApplyWallpaper_Click(object sender, RoutedEventArgs e)
    {
        if (WallpaperLibraryList.SelectedItem is not WallpaperItem item) return;
        await ApplyWallpaperAsync(item);
    }

    private async Task ApplyWallpaperAsync(WallpaperItem item)
    {
        try
        {
            StopSlideshow(clearRestoreSettings: false);
            if (!_isRestoringDesktopSession)
            {
                _app.HubSettings.ActiveWallpaperId = null;
                _app.SaveHubSettings();
            }
            if (item.Kind == WallpaperKind.Image)
            {
                using var api = new DesktopWallpaperApi();
                api.SetAllMonitors(item.Sources.Single());
                SaveActiveWallpaper(item);
                WallpaperStatusText.Text = "이미지를 Windows 바탕화면에 적용했습니다.";
            }
            else if (item.Kind == WallpaperKind.Slideshow)
            {
                var valid = item.Sources.Where(File.Exists).ToList();
                if (valid.Count < 2) throw new FileNotFoundException("슬라이드쇼 이미지가 두 장 이상 필요합니다.");
                item.Sources = valid;
                _slideshowIndex = 0;
                _activeSlideshowWallpaper = item;
                ApplyDesktopImage(valid[_slideshowIndex]);
                SaveActiveWallpaper(item);
                _slideshowTimer.Interval = TimeSpan.FromMinutes(Math.Clamp(item.IntervalMinutes, 1, 1440));
                _slideshowTimer.Start();
                StopSlideshowButton.IsEnabled = true;
                WallpaperStatusText.Text = $"슬라이드쇼 적용 중 · {valid.Count}개 이미지 · {item.IntervalMinutes}분 간격";
            }
            else if (item.Kind == WallpaperKind.Video)
            {
                await _wallpaperRenderer.StartVideoAsync(item.Sources.Single());
                _activeRenderedWallpaper = item;
                SaveActiveWallpaper(item);
                StopSlideshowButton.IsEnabled = true;
                WallpaperStatusText.Text = $"Video decoder ready · {_wallpaperRenderer.VideoDimensions ?? "dimensions unavailable"}. Confirm it is visible on the desktop.";
            }
            else if (item.Kind == WallpaperKind.Unity)
            {
                WallpaperStatusText.Text = "Unity Player 시작 중…";
                ApplyWallpaperButton.IsEnabled = false;
                await _wallpaperRenderer.StartUnityAsync(item.Sources.Single());
                StartDesktopOcclusionMonitoring();
                _activeRenderedWallpaper = item;
                SaveActiveWallpaper(item);
                await RestoreUnityIntegrationOptionsAsync();
                StopSlideshowButton.IsEnabled = true;
                WallpaperStatusText.Text = $"Unity 배경 실행 중 · PID {_wallpaperRenderer.UnityProcessId} · HWND 0x{_wallpaperRenderer.UnityWindowHandle.ToInt64():X}";
            }
        }
        catch (Exception ex)
        {
            WallpaperStatusText.Text = $"배경 적용 실패: {ex.Message}";
        }
        finally
        {
            ApplyWallpaperButton.IsEnabled = WallpaperLibraryList.SelectedItem is WallpaperItem;
            UpdateUnityStateBridgeControls();
        }
    }

    private void ApplyDesktopImage(string path)
    {
        using var api = new DesktopWallpaperApi();
        api.SetAllMonitors(path);
    }

    private void AdvanceSlideshow()
    {
        if (_activeSlideshowWallpaper is not { Kind: WallpaperKind.Slideshow } item) { StopSlideshow(); return; }
        try
        {
            var valid = item.Sources.Where(File.Exists).ToList();
            if (valid.Count == 0) { StopSlideshow(); WallpaperStatusText.Text = "슬라이드쇼 이미지가 모두 사라져 순환을 중지했습니다."; return; }
            _slideshowIndex = (_slideshowIndex + 1) % valid.Count;
            ApplyDesktopImage(valid[_slideshowIndex]);
        }
        catch (Exception ex) { StopSlideshow(); WallpaperStatusText.Text = $"슬라이드쇼 오류: {ex.Message}"; }
    }

    private void StopSlideshow_Click(object sender, RoutedEventArgs e) => StopSlideshow();

    private void StopSlideshow(bool clearRestoreSettings = true)
    {
        _suppressUnityOptionPersistence = true;
        try
        {
            UnityInputForwardingCheckBox.IsChecked = false;
            UnityStateForwardingCheckBox.IsChecked = false;
            UnityAudioForwardingCheckBox.IsChecked = false;
        }
        finally
        {
            _suppressUnityOptionPersistence = false;
        }
        _unityAudioTimer.Stop();
        _audioLevelCapture?.Dispose();
        _audioLevelCapture = null;
        _unityStateTimer.Stop();
        _desktopOcclusionTimer.Stop();
        UnityResourceChartPanel.Visibility = Visibility.Collapsed;
        _slideshowTimer.Stop();
        _activeSlideshowWallpaper = null;
        _wallpaperRenderer.Stop();
        UpdateUnityStateBridgeControls();
        _activeRenderedWallpaper = null;
        StopSlideshowButton.IsEnabled = false;
        if (clearRestoreSettings)
        {
            _app.HubSettings.ActiveWallpaperId = null;
            _app.HubSettings.UnityInputForwarding = false;
            _app.HubSettings.UnityStateForwarding = false;
            _app.HubSettings.UnityAudioForwarding = false;
            _app.SaveHubSettings();
        }
    }

    private void SaveActiveWallpaper(WallpaperItem item)
    {
        _app.HubSettings.ActiveWallpaperId = item.Id;
        _app.SaveHubSettings();
    }

    private async Task RestoreUnityIntegrationOptionsAsync()
    {
        var settings = _app.HubSettings;
        for (var attempt = 0; attempt < 50
             && ((settings.UnityInputForwarding && !_wallpaperRenderer.HasUnityInputBridge)
                 || (settings.UnityStateForwarding && !_wallpaperRenderer.HasUnityStateBridge)); attempt++)
            await Task.Delay(100);

        _suppressUnityOptionPersistence = true;
        try
        {
            UnityStateForwardingCheckBox.IsChecked = settings.UnityStateForwarding && _wallpaperRenderer.HasUnityStateBridge;
            UnityAudioForwardingCheckBox.IsChecked = settings.UnityAudioForwarding && UnityStateForwardingCheckBox.IsChecked == true;
            UnityInputForwardingCheckBox.IsChecked = settings.UnityInputForwarding && _wallpaperRenderer.HasUnityInputBridge;
        }
        finally
        {
            _suppressUnityOptionPersistence = false;
        }
    }

    private sealed class DesktopItemRow(string name, string path, bool isAvailable) : INotifyPropertyChanged
    {
        private string _groupName = "미배정";

        public string Name { get; } = name;
        public string Path { get; } = path;
        public bool IsAvailable { get; } = isAvailable;
        public string Availability => IsAvailable ? "확인됨" : "찾을 수 없음";
        public string GroupName
        {
            get => _groupName;
            set
            {
                if (_groupName == value) return;
                _groupName = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GroupName)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private static Color ParseColor(string color)
    {
        return (Color)ColorConverter.ConvertFromString(color);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hwnd);
}
