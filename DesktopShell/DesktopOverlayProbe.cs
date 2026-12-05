using System.Runtime.InteropServices;
using System.Text;
using System.Diagnostics;
using System.IO;
using DesktopShell;

namespace DesktopShell;

/// <summary>
/// Hosts GDI desktop surfaces for the isolated icon-grouping probe and DesktopHub's saved groups.
/// It never reparents or changes styles on Explorer-owned windows.
/// </summary>
public sealed class DesktopOverlayProbe : IDisposable
{
    private static string ClassName => $"IconGroupingTest.DesktopOverlayProbe.{Environment.ProcessId}";
    private const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    private const uint WS_CHILD = 0x40000000, WS_CLIPSIBLINGS = 0x04000000;
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_LAYERED = 0x00080000;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const uint WS_EX_TRANSPARENT = 0x00000020;
    private const uint LWA_ALPHA = 0x2;
    private const uint LWA_COLORKEY = 0x1;
    private const int DesktopColorKey = 0x00030201;
    private const int IDC_ARROW = 32512;
    private const int IDC_SIZENWSE = 32643;
    private const int IDC_SIZEALL = 32646;
    private int _gridSpacing = 88;
    private int _iconSize = 48;
    private int IconGridCellSize => _gridSpacing;
    private int ItemWidth => _iconSize + 24;
    private int ItemHeight => _iconSize + 26;
    private const int ItemLabelWidth = 72;
    private const int DesktopGridOriginX = 12;
    private const int DesktopGridOriginY = 44;
    private const int GroupGridOriginY = 46;
    private const int ShadowOffsetX = 4;
    private const int ShadowOffsetY = 6;
    private const uint WM_APP_APPLY_THEME = 0x8001;
    private const uint WM_APP_SET_VISIBILITY = 0x8002;
    private const uint WM_APP_ARRANGE_ICONS = 0x8003;
    private const uint WM_APP_SET_SNAP_TO_GRID = 0x8004;
    private const uint WM_APP_REFRESH_DESKTOP_ITEMS = 0x8005;
    private const uint WM_APP_SET_LAYOUT_SETTINGS = 0x8006;
    private const uint WM_APP_UPDATE_GROUPS = 0x8007;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONDOWN = 0x0204;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_MBUTTONDOWN = 0x0207;
    private const uint WM_MBUTTONUP = 0x0208;
    private const uint WM_MBUTTONDBLCLK = 0x0209;
    private const uint WM_MOUSEWHEEL = 0x020A;
    private const uint WM_MOUSEHWHEEL = 0x020E;
    private const uint WM_APP_CANCEL_UNITY_POINTER = 0x8008;
    private const int UnityDragCancelThreshold = 6;
    private const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40, SWP_FRAMECHANGED = 0x20;
    private const uint GW_HWNDNEXT = 2, GW_HWNDPREV = 3;
    private const uint WM_PAINT = 0x000F, WM_ERASEBKGND = 0x0014, WM_DESTROY = 0x0002;
    private const uint RDW_INVALIDATE = 0x0001, RDW_ERASE = 0x0004, RDW_UPDATENOW = 0x0100, RDW_ALLCHILDREN = 0x0080;
    private static readonly object RegistryLock = new();
    private static readonly Dictionary<nint, DesktopOverlayProbe> Instances = [];
    private static readonly WndProcDelegate WindowProc = Dispatch;
    private static bool _classRegistered;
    private static ushort _classAtom;

    private readonly Action<string> _report;
    private nint _hwnd;
    private nint _desktopIconBackgroundHwnd;
    private nint _desktopIconInputHwnd;
    private nint _progman;
    private nint _defView;
    private nint _anchor;
    private nint _paintBufferDc;
    private nint _paintBufferBitmap;
    private nint _paintBufferOriginalBitmap;
    private bool _paintBufferUnavailable;
    private int _surfaceWidth, _surfaceHeight;
    private int _panelX, _panelY;
    private int _windowWidth = 360, _windowHeight = 138;
    private int _dragOffsetX, _dragOffsetY;
    private bool _dragging;
    private bool _draggingItem;
    private bool _draggingGroup;
    private bool _resizingGroup;
    private string? _resizingGroupId;
    private int _resizeStartWidth, _resizeStartHeight;
    private int _resizeStartMouseX, _resizeStartMouseY;
    private bool _interactive;
    private bool _selectionProbe;
    private bool _desktopGroupsMode;
    private bool _overlayHidden;
    private bool _snapToGrid;
    private readonly List<SelectionProbeItem> _selectionItems = [];
    private readonly List<DesktopOverlayGroup> _desktopGroups = [];
    private readonly Dictionary<string, DesktopOverlayItemPosition> _desktopItemPositions = new(StringComparer.OrdinalIgnoreCase);
    private DesktopShellItem?[]? _pendingDesktopItems;
    private Dictionary<string, string> _groupIdByPath = new(StringComparer.OrdinalIgnoreCase);
    private Action<IReadOnlyList<DesktopOverlayItemChange>>? _itemChanged;
    private Action<string, int, int>? _groupPositionChanged;
    private Action<string, int, int>? _groupSizeChanged;
    private Action<DesktopOverlayContextMenuRequest>? _contextMenuRequested;
    private Action<DesktopOverlayPointerRequest>? _desktopPointerInput;
    private Func<DesktopPointerInputEvent, bool>? _unityPointerInputForwarder;
    private int _unityInputForwardingEnabled;
    private int _unityUnrestrictedPointerMode;
    private bool _unityPointerCaptured;
    private bool _unityPointerHovering;
    private bool _unityLeftClickTracking;
    private bool _unityLeftClickCancelled;
    private POINT _unityLeftClickStart;
    private byte _unityPointerButtons;
    private DesktopIconArrangeDirection _arrangeDirection;
    private DesktopIconSortOrder _sortOrder;
    private DesktopIconSortCriteria _sortCriteria;
    private IReadOnlyList<DesktopOverlayGroup>? _pendingGroups;
    private TaskCompletionSource<bool>? _groupsUpdateCompletion;
    private TaskCompletionSource<bool>? _visibilityChangeCompletion;
    private TaskCompletionSource<bool>? _arrangeCompletion;
    private TaskCompletionSource<bool>? _snapChangeCompletion;
    private TaskCompletionSource<bool>? _surfaceRefreshCompletion;
    private TaskCompletionSource<bool>? _layoutSettingsCompletion;
    private string? _movingGroupId;
    private int _desktopScrollRows;
    private readonly Dictionary<string, int> _groupScrollRows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _groupItemCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DesktopOverlayGroup> _desktopGroupById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<SelectionProbeItem>> _itemsByGroup = new(StringComparer.Ordinal);
    private DesktopOverlayTheme _overlayTheme = new(0x00332925, 0x003E322D, 0x003E322D, 0x00F59878, 0x00F5F2F1, 255, 255, true, 12);
    private DesktopOverlayTheme? _pendingOverlayTheme;
    private readonly HashSet<int> _selectedItems = [];
    private int _selectionAnchor = -1;
    private bool _draggingSelection;
    private int _selectionDragX, _selectionDragY;
    private bool _marqueeSelecting;
    private int _marqueeStartX, _marqueeStartY, _marqueeEndX, _marqueeEndY;
    private MarqueeSelectionMode _marqueeSelectionMode;
    private readonly HashSet<int> _marqueeInitialSelection = [];
    private readonly Dictionary<int, (int X, int Y)> _selectionDragOrigins = [];
    private string? _itemPath;
    private string _itemName = "Test item";
    private nint _itemIcon;
    private int _itemX = 35, _itemY = 105;
    private int _dragStartX, _dragStartY;
    private int _groupX = 300, _groupY = 84;
    private int _groupDragStartX, _groupDragStartY;
    private bool _itemInGroup;
    private int _clickCount;
    private bool _disposed;
    private Thread? _windowThread;
    private uint _windowThreadId;
    private readonly TaskCompletionSource<string> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private enum MarqueeSelectionMode { Replace, Toggle, ExtendRange }

    public DesktopOverlayProbe(Action<string> report)
    {
        _report = report;
    }

    public Task<string> StartDesktopGroupsAsync(
        DesktopShellItem[] items,
        IReadOnlyList<DesktopOverlayGroup> groups,
        IReadOnlyDictionary<string, DesktopOverlayItemPosition> desktopItemPositions,
        Action<IReadOnlyList<DesktopOverlayItemChange>> itemChanged,
        Action<string, int, int> groupPositionChanged,
        Action<string, int, int> groupSizeChanged,
        bool snapToGrid,
        int gridSpacing,
        int iconSize,
        DesktopOverlayTheme theme,
        DesktopIconArrangeDirection arrangeDirection = DesktopIconArrangeDirection.HorizontalFirst,
        DesktopIconSortOrder sortOrder = DesktopIconSortOrder.NameAscending,
        DesktopIconSortCriteria sortCriteria = DesktopIconSortCriteria.Name,
        Action<DesktopOverlayContextMenuRequest>? contextMenuRequested = null,
        Action<DesktopOverlayPointerRequest>? desktopPointerInput = null,
        Func<DesktopPointerInputEvent, bool>? unityPointerInputForwarder = null)
    {
        if (_windowThread is not null) throw new InvalidOperationException("Overlay startup was already requested.");
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(desktopItemPositions);
        ArgumentNullException.ThrowIfNull(itemChanged);
        ArgumentNullException.ThrowIfNull(groupPositionChanged);
        ArgumentNullException.ThrowIfNull(groupSizeChanged);
        ArgumentNullException.ThrowIfNull(theme);
        if (gridSpacing is < 80 or > 160 || iconSize is < 24 or > 64 || gridSpacing < iconSize + 26)
            throw new ArgumentOutOfRangeException(nameof(gridSpacing), "Grid spacing must accommodate the selected icon size.");
        if (items.Length == 0) throw new InvalidOperationException("The Desktop Shell returned no filesystem-backed items to display.");
        _pendingDesktopItems = items;

        _desktopGroupsMode = true;
        _selectionProbe = true;
        _interactive = true;
        _itemChanged = itemChanged;
        _groupPositionChanged = groupPositionChanged;
        _groupSizeChanged = groupSizeChanged;
        _snapToGrid = snapToGrid;
        _gridSpacing = gridSpacing;
        _iconSize = iconSize;
        _overlayTheme = theme;
        _arrangeDirection = arrangeDirection;
        _sortOrder = sortOrder;
        _sortCriteria = sortCriteria;
        _contextMenuRequested = contextMenuRequested;
        _desktopPointerInput = desktopPointerInput;
        _unityPointerInputForwarder = unityPointerInputForwarder;
        foreach (var (path, position) in desktopItemPositions)
            _desktopItemPositions.Add(path, position);
        _desktopGroups.AddRange(groups);
        foreach (var group in groups)
        {
            _desktopGroupById.Add(group.Id, group);
            _groupItemCounts.Add(group.Id, 0);
            _itemsByGroup.Add(group.Id, []);
        }
        try
        {
            foreach (var group in groups)
            {
                foreach (var path in group.ItemPaths)
                {
                    if (!_groupIdByPath.TryAdd(path, group.Id))
                        throw new InvalidDataException($"Desktop item '{path}' is assigned to more than one group.");
                }
            }

            _windowThread = new Thread(WindowThreadMain) { IsBackground = true, Name = "DesktopHub desktop group overlay" };
            _windowThread.SetApartmentState(ApartmentState.STA);
            _windowThread.Start();
        }
        catch
        {
            ReleaseSelectionIcons();
            ReleasePendingDesktopItems();
            foreach (var item in items) item.Dispose();
            throw;
        }

        return _started.Task;
    }

    public Task<string> StartAsync(string? itemPath = null)
    {
        if (_windowThread is not null) throw new InvalidOperationException("Overlay startup was already requested.");
        if (!string.IsNullOrWhiteSpace(itemPath))
        {
            if (!File.Exists(itemPath) && !Directory.Exists(itemPath)) throw new FileNotFoundException("Select an existing file, shortcut, or folder for the desktop icon probe.", itemPath);
            _interactive = true;
            _itemPath = Path.GetFullPath(itemPath);
            _itemName = Path.GetFileNameWithoutExtension(_itemPath);
            _windowWidth = 640; _windowHeight = 380;
        }
        _windowThread = new Thread(WindowThreadMain) { IsBackground = true, Name = "IconGrouping desktop overlay" };
        _windowThread.SetApartmentState(ApartmentState.STA);
        _windowThread.Start();
        return _started.Task;
    }

    public Task<string> StartSelectionAsync(DesktopShellItem[] items)
    {
        if (_windowThread is not null) throw new InvalidOperationException("Overlay startup was already requested.");
        if (items.Length < 1) throw new ArgumentException("Choose at least one Desktop item for the Shell menu probe.", nameof(items));
        if (items.Length > 9) throw new ArgumentException("Choose no more than nine items for this compact probe.", nameof(items));
        _selectionProbe = true;
        _interactive = true;
        _windowWidth = 640; _windowHeight = 380;
        try
        {
            for (var i = 0; i < items.Length; i++)
            {
                if (!DesktopShellNamespace.TryGetIcon(items[i], out var icon))
                    throw new InvalidOperationException($"SHGetFileInfo could not return a Shell icon for Desktop item '{items[i].Name}'.");
                var col = i % 3; var row = i / 3;
                _selectionItems.Add(new SelectionProbeItem(items[i], icon, 22 + col * 98, 104 + row * 88));
            }

            _windowThread = new Thread(WindowThreadMain) { IsBackground = true, Name = "IconGrouping Shell selection overlay" };
            _windowThread.SetApartmentState(ApartmentState.STA);
            _windowThread.Start();
        }
        catch
        {
            ReleaseSelectionIcons();
            foreach (var item in items) item.Dispose();
            throw;
        }
        return _started.Task;
    }

    private void WindowThreadMain()
    {
        _windowThreadId = GetCurrentThreadId();
        var oleResult = OleInitialize(0);
        if (oleResult < 0)
        {
            _started.TrySetException(Marshal.GetExceptionForHR(oleResult)
                ?? new COMException($"OleInitialize failed: 0x{oleResult:X8}.", oleResult));
            ReleaseSelectionIcons();
            ReleasePendingDesktopItems();
            _stopped.TrySetResult();
            return;
        }
        try
        {
            var summary = StartOnWindowThread();
            _started.TrySetResult(summary);
        }
        catch (Exception ex)
        {
            _started.TrySetException(ex);
            ReleaseSelectionIcons();
            ReleasePendingDesktopItems();
            _stopped.TrySetResult();
            OleUninitialize();
            return;
        }

        while (GetMessage(out var message, 0, 0, 0) > 0)
        {
            TranslateMessage(ref message);
            DispatchMessage(ref message);
        }
        _stopped.TrySetResult();
        OleUninitialize();
    }

    private string StartOnWindowThread()
    {
        if (_hwnd != 0) throw new InvalidOperationException("Overlay already started.");
        _progman = FindWindow("Progman", null);
        if (_progman == 0) throw new InvalidOperationException("Progman was not found; no window was created.");
        _defView = FindDesktopDefView(_progman);
        if (_defView == 0) throw new InvalidOperationException("Could not identify a SHELLDLL_DefView directly under Progman; no window was created.");
        if (!GetClientRect(_progman, out var client)) throw new InvalidOperationException($"GetClientRect(Progman) failed: {Marshal.GetLastWin32Error()}");
        _surfaceWidth = client.Right - client.Left;
        _surfaceHeight = client.Bottom - client.Top;
        if (_surfaceWidth <= 0 || _surfaceHeight <= 0) throw new InvalidOperationException("Progman client area has invalid dimensions.");

        if (_desktopGroupsMode)
        {
            _windowWidth = _surfaceWidth;
            _windowHeight = _surfaceHeight;
            _panelX = 0;
            _panelY = 0;
            LoadDesktopShellItems();
            LayoutDesktopGroups();
        }

        _anchor = GetWindow(_defView, GW_HWNDPREV);
        EnsureClass();
        var module = GetModuleHandle(null);
        if (!_desktopGroupsMode)
        {
            _panelX = Math.Max(12, (_surfaceWidth - _windowWidth) / 2);
            _panelY = Math.Max(12, (_surfaceHeight - _windowHeight) / 2);
        }
        if (_interactive && !_selectionProbe && !TryLoadShellIcon(_itemPath!, out _itemIcon))
            throw new InvalidOperationException($"SHGetFileInfo could not return a Shell icon for '{_itemPath}'.");
        Marshal.SetLastPInvokeError(0);
        _hwnd = CreateWindowEx(0, ClassName, _desktopGroupsMode ? "Awesome Wallpaper desktop groups" : "IconGrouping overlay probe",
            WS_POPUP | WS_CLIPSIBLINGS, _panelX, _panelY, _windowWidth, _windowHeight, 0, 0, module, 0);
        if (_hwnd == 0)
        {
            throw new InvalidOperationException($"CreateWindowExW(top-level probe) failed: {Marshal.GetLastPInvokeError()}, class={ClassName}, atom=0x{_classAtom:X4}");
        }
        lock (RegistryLock) Instances[_hwnd] = this;

        var originalStyle = GetWindowLongPtr(_hwnd, GWL_STYLE).ToInt64();
        var originalExStyle = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
        Marshal.SetLastPInvokeError(0);
        var stylePrevious = SetWindowLongPtr(_hwnd, GWL_STYLE, new nint((originalStyle & ~WS_POPUP) | WS_CHILD | WS_CLIPSIBLINGS));
        var styleWriteError = Marshal.GetLastPInvokeError();
        var childStyle = GetWindowLongPtr(_hwnd, GWL_STYLE).ToInt64();
        if ((childStyle & WS_CHILD) == 0 || (childStyle & WS_POPUP) != 0)
        {
            Dispose();
            throw new InvalidOperationException($"SetWindowLongPtrW(GWL_STYLE, WS_CHILD) did not apply: previous=0x{stylePrevious.ToInt64():X}, error={styleWriteError}, actual=0x{childStyle:X}");
        }

        Marshal.SetLastPInvokeError(0);
        var exStylePrevious = SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new nint(originalExStyle | WS_EX_LAYERED));
        var exStyleWriteError = Marshal.GetLastPInvokeError();
        var exStyleAfter = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
        if ((exStyleAfter & WS_EX_LAYERED) == 0)
        {
            Dispose();
            throw new InvalidOperationException($"SetWindowLongPtrW(GWL_EXSTYLE, WS_EX_LAYERED) did not apply: previous=0x{exStylePrevious.ToInt64():X}, error={exStyleWriteError}, actual=0x{exStyleAfter:X}");
        }

        Marshal.SetLastPInvokeError(0);
        var previousParent = SetParent(_hwnd, _progman);
        var parentError = Marshal.GetLastPInvokeError();
        var parentAfter = GetParent(_hwnd);
        if (parentAfter != _progman)
        {
            Dispose();
            throw new InvalidOperationException($"SetParent(Progman) did not apply: previous=0x{previousParent:X}, error={parentError}, actualParent=0x{parentAfter:X}");
        }

        var layeredFlags = _desktopGroupsMode ? LWA_COLORKEY | LWA_ALPHA : LWA_ALPHA;
        if (!SetLayeredWindowAttributes(
            _hwnd,
            DesktopColorKey,
            _desktopGroupsMode ? _overlayTheme.Opacity : (byte)255,
            layeredFlags))
        {
            var error = Marshal.GetLastWin32Error();
            Dispose();
            throw new InvalidOperationException($"SetLayeredWindowAttributes failed: {error}, exStyleAfter=0x{exStyleAfter:X}, styleWriteError={exStyleWriteError}, parentError={parentError}");
        }

        var insertAfter = _anchor; // SetWindowPos inserts immediately behind this sibling; HWND_TOP if there is no previous sibling.
        var positioned = SetWindowPos(_hwnd, insertAfter, _panelX, _panelY, _windowWidth, _windowHeight,
            SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_FRAMECHANGED);
        var positionError = Marshal.GetLastWin32Error();
        if (!positioned) { Dispose(); throw new InvalidOperationException($"SetWindowPos(overlay) failed: {positionError}"); }
        ShowWindow(_hwnd, 4); // SW_SHOWNOACTIVATE
        InvalidateRect(_hwnd, 0, true);

        if (_desktopGroupsMode)
        {
            try
            {
                CreateDesktopIconBackgroundLayer(module);
                CreateDesktopIconInputLayer(module);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        var previous = GetWindow(_hwnd, GW_HWNDPREV);
        var next = GetWindow(_hwnd, GW_HWNDNEXT);
        var parent = GetParent(_hwnd);
        var expectedPrevious = _anchor;
        var backgroundNext = _desktopIconBackgroundHwnd == 0 ? 0 : GetWindow(_desktopIconBackgroundHwnd, GW_HWNDNEXT);
        var inputPrevious = _desktopIconInputHwnd == 0 ? 0 : GetWindow(_desktopIconInputHwnd, GW_HWNDPREV);
        var inputNext = _desktopIconInputHwnd == 0 ? 0 : GetWindow(_desktopIconInputHwnd, GW_HWNDNEXT);
        var orderMatches = (_desktopGroupsMode
                ? inputPrevious == expectedPrevious
                    && inputNext == _hwnd
                    && previous == _desktopIconInputHwnd
                    && next == _desktopIconBackgroundHwnd
                    && GetWindow(_desktopIconBackgroundHwnd, GW_HWNDPREV) == _hwnd
                    && backgroundNext == _defView
                : previous == expectedPrevious && next == _defView);
        if (_desktopGroupsMode && !orderMatches)
        {
            Dispose();
            throw new InvalidOperationException($"Desktop group overlay Z-order verification failed: input=0x{_desktopIconInputHwnd:X}, inputPrevious=0x{inputPrevious:X}, inputNext=0x{inputNext:X}, previous=0x{previous:X}, next=0x{next:X}, background=0x{_desktopIconBackgroundHwnd:X}, backgroundNext=0x{backgroundNext:X}, expectedPrevious=0x{expectedPrevious:X}, expectedNext=0x{_defView:X}.");
        }
        var mode = _desktopGroupsMode ? "DesktopHub saved-group host"
            : _selectionProbe ? "Shell selection probe"
            : _interactive ? $"Shell icon/group probe for '{_itemName}'"
            : "click probe";
        var summary = $"Overlay created: HWND=0x{_hwnd:X}, inputHWND=0x{_desktopIconInputHwnd:X}, iconBackgroundHWND=0x{_desktopIconBackgroundHwnd:X}, parent=0x{parent:X}, Progman=0x{_progman:X}, DefView=0x{_defView:X}, inputPrevious=0x{inputPrevious:X}, inputNext=0x{inputNext:X}, previous=0x{previous:X}, next=0x{next:X}, backgroundNext=0x{backgroundNext:X}, expected previous=0x{expectedPrevious:X}, style 0x{originalStyle:X}->0x{GetWindowLongPtr(_hwnd, GWL_STYLE).ToInt64():X}, exStyle 0x{originalExStyle:X}->0x{GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64():X}, styleErrors={styleWriteError}/{exStyleWriteError}/{parentError}, surface={_windowWidth}x{_windowHeight} at ({_panelX},{_panelY}), Z-order={(orderMatches ? "matches" : "MISMATCH")}. Mode={mode}.";
        _report(summary);
        return summary;
    }

    private void CreateDesktopIconBackgroundLayer(nint module)
    {
        var hwnd = CreateWindowEx(
            0,
            ClassName,
            "Awesome Wallpaper desktop icon backgrounds",
            WS_POPUP | WS_CLIPSIBLINGS,
            0,
            0,
            _windowWidth,
            _windowHeight,
            0,
            0,
            module,
            0);
        if (hwnd == 0)
            throw new InvalidOperationException($"Could not create the desktop icon background layer: {Marshal.GetLastWin32Error()}.");

        _desktopIconBackgroundHwnd = hwnd;
        lock (RegistryLock) Instances[hwnd] = this;
        var originalStyle = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        var stylePrevious = SetWindowLongPtr(hwnd, GWL_STYLE,
            new nint((originalStyle & ~WS_POPUP) | WS_CHILD | WS_CLIPSIBLINGS));
        var styleError = Marshal.GetLastWin32Error();
        var styleAfter = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        if ((styleAfter & WS_CHILD) == 0 || (styleAfter & WS_POPUP) != 0)
            throw new InvalidOperationException($"Could not make the desktop icon background layer a child window: previous=0x{stylePrevious.ToInt64():X}, error={styleError}, actual=0x{styleAfter:X}.");

        var originalExStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        var exStylePrevious = SetWindowLongPtr(hwnd, GWL_EXSTYLE,
            new nint(originalExStyle | WS_EX_LAYERED | WS_EX_TRANSPARENT));
        var exStyleError = Marshal.GetLastWin32Error();
        var exStyleAfter = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        if ((exStyleAfter & (WS_EX_LAYERED | WS_EX_TRANSPARENT)) != (WS_EX_LAYERED | WS_EX_TRANSPARENT))
            throw new InvalidOperationException($"Could not set layered pass-through styles on the desktop icon background layer: previous=0x{exStylePrevious.ToInt64():X}, error={exStyleError}, actual=0x{exStyleAfter:X}.");

        var previousParent = SetParent(hwnd, _progman);
        var parentError = Marshal.GetLastWin32Error();
        if (GetParent(hwnd) != _progman)
            throw new InvalidOperationException($"Could not parent the desktop icon background layer to Progman: previous=0x{previousParent:X}, error={parentError}, actual=0x{GetParent(hwnd):X}.");

        if (!SetLayeredWindowAttributes(
            hwnd,
            DesktopColorKey,
            GetDesktopIconBackgroundLayerOpacity(),
            LWA_COLORKEY | LWA_ALPHA))
            throw new InvalidOperationException($"Could not set desktop icon background opacity: {Marshal.GetLastWin32Error()}.");

        if (!SetWindowPos(hwnd, _hwnd, 0, 0, _windowWidth, _windowHeight,
                SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_FRAMECHANGED))
            throw new InvalidOperationException($"Could not position the desktop icon background layer: {Marshal.GetLastWin32Error()}.");

        ShowWindow(hwnd, 4);
        InvalidateRect(hwnd, 0, true);
    }

    private void CreateDesktopIconInputLayer(nint module)
    {
        var hwnd = CreateWindowEx(
            WS_EX_LAYERED | WS_EX_NOACTIVATE,
            ClassName,
            "Awesome Wallpaper desktop input layer",
            WS_POPUP | WS_CLIPSIBLINGS,
            0, 0, _windowWidth, _windowHeight,
            0, 0, module, 0);
        if (hwnd == 0)
            throw new InvalidOperationException($"Could not create the desktop input layer: {Marshal.GetLastWin32Error()}.");

        _desktopIconInputHwnd = hwnd;
        lock (RegistryLock) Instances[hwnd] = this;
        var oldStyle = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        var oldExStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        var stylePrevious = SetWindowLongPtr(hwnd, GWL_STYLE,
            new nint((oldStyle & ~WS_POPUP) | WS_CHILD | WS_CLIPSIBLINGS));
        var styleError = Marshal.GetLastWin32Error();
        var styleAfter = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        if ((styleAfter & WS_CHILD) == 0 || (styleAfter & WS_POPUP) != 0)
            throw new InvalidOperationException($"Could not make the desktop input layer a child window: previous=0x{stylePrevious.ToInt64():X}, error={styleError}, actual=0x{styleAfter:X}.");

        var parentPrevious = SetParent(hwnd, _progman);
        var parentError = Marshal.GetLastWin32Error();
        if (GetParent(hwnd) != _progman)
            throw new InvalidOperationException($"Could not parent the desktop input layer to Progman: previous=0x{parentPrevious:X}, error={parentError}, actual=0x{GetParent(hwnd):X}.");

        var exStyleAfter = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        if ((exStyleAfter & (WS_EX_LAYERED | WS_EX_NOACTIVATE)) != (WS_EX_LAYERED | WS_EX_NOACTIVATE))
            throw new InvalidOperationException($"Desktop input layer styles did not apply: requested=0x{WS_EX_LAYERED | WS_EX_NOACTIVATE:X}, actual=0x{exStyleAfter:X}.");
        if (!SetLayeredWindowAttributes(hwnd, 0, 1, LWA_ALPHA))
            throw new InvalidOperationException($"Could not set desktop input layer hit-test alpha: {Marshal.GetLastWin32Error()}.");
        if (!SetWindowPos(hwnd, _anchor, 0, 0, _windowWidth, _windowHeight,
                SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_FRAMECHANGED))
            throw new InvalidOperationException($"Could not position desktop input layer: {Marshal.GetLastWin32Error()}.");
        ShowWindow(hwnd, 4);
        _report($"Desktop input layer active: HWND=0x{hwnd:X}, alpha=1, styles=0x{exStyleAfter:X}, styleError={styleError}, parentError={parentError}.");
    }

    private static nint FindDesktopDefView(nint progman)
    {
        nint found = 0;
        EnumChildWindows(progman, (hwnd, _) =>
        {
            if (GetParent(hwnd) == progman && ReadClassName(hwnd) == "SHELLDLL_DefView") { found = hwnd; return false; }
            return true;
        }, 0);
        return found;
    }

    private static string ReadClassName(nint hwnd)
    {
        var value = new StringBuilder(256);
        GetClassName(hwnd, value, value.Capacity);
        return value.ToString();
    }

    private static void EnsureClass()
    {
        if (_classRegistered) return;
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            style = 0x0008,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(WindowProc),
            hInstance = GetModuleHandle(null),
            hCursor = LoadCursor(0, new nint(IDC_ARROW)),
            lpszClassName = ClassName
        };
        _classAtom = RegisterClassEx(ref wc);
        if (_classAtom == 0)
        {
            var error = Marshal.GetLastWin32Error();
            throw new InvalidOperationException($"RegisterClassExW failed: {error}, className={ClassName}");
        }
        _classRegistered = true;
    }

    private static nint Dispatch(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        DesktopOverlayProbe? self;
        lock (RegistryLock) Instances.TryGetValue(hwnd, out self);
        try { return self?.WndProc(hwnd, msg, wParam, lParam) ?? DefWindowProc(hwnd, msg, wParam, lParam); }
        catch (Exception ex)
        {
            try { self?._report($"Overlay window procedure exception: {ex}"); } catch { }
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }
    }

    private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (_desktopGroupsMode && hwnd == _desktopIconInputHwnd)
            return DesktopIconInputWndProc(hwnd, msg, wParam, lParam);
        if (_desktopGroupsMode && hwnd == _desktopIconBackgroundHwnd)
            return DesktopIconBackgroundWndProc(hwnd, msg, wParam, lParam);
        if ((msg is 0x0117 or 0x002B or 0x002C or 0x0120) && ShellContextMenuInterop.HandleMenuMessage(msg, wParam, lParam, out var menuResult)) return menuResult;
        if (_desktopGroupsMode) return DesktopGroupsWndProc(hwnd, msg, wParam, lParam);
        switch (msg)
        {
            case WM_ERASEBKGND: return 1;
            case WM_PAINT: Paint(hwnd); return 0;
            case WM_DESTROY:
                if (_hwnd == hwnd)
                {
                    if (_desktopIconInputHwnd != 0)
                    {
                        var inputHwnd = _desktopIconInputHwnd;
                        if (!DestroyWindow(inputHwnd))
                            _report($"Could not destroy the desktop icon input layer: {Marshal.GetLastWin32Error()}.");
                    }
                    if (_desktopIconBackgroundHwnd != 0)
                    {
                        var backgroundHwnd = _desktopIconBackgroundHwnd;
                        if (!DestroyWindow(backgroundHwnd))
                            _report($"Could not destroy the desktop icon background layer: {Marshal.GetLastWin32Error()}.");
                    }
                    _hwnd = 0;
                    lock (RegistryLock) Instances.Remove(hwnd);
                    if (_itemIcon != 0) { DestroyIcon(_itemIcon); _itemIcon = 0; }
                    ReleaseSelectionIcons();
                    _report("Overlay HWND destroyed and removed.");
                    _stopped.TrySetResult();
                    PostQuitMessage(0);
                }
                return 0;
            case 0x0010: // WM_CLOSE
                DestroyWindow(hwnd);
                return 0;
            case WM_LBUTTONDOWN:
            {
                var x = SignedLow(lParam); var y = SignedHigh(lParam);
                if (_selectionProbe && HitTestSelectionItem(x, y, out var selectionIndex))
                {
                    UpdateSelection(selectionIndex);
                    SetCapture(hwnd);
                    _draggingSelection = true;
                    _selectionDragX = x; _selectionDragY = y;
                    _selectionDragOrigins.Clear();
                    foreach (var selected in _selectedItems)
                    {
                        _selectionDragOrigins[selected] = (_selectionItems[selected].X, _selectionItems[selected].Y);
                    }
                    InvalidateRect(hwnd, 0, true);
                    InvalidateDesktopIconBackgroundLayer();
                }
                else if (_selectionProbe && InsideSurface(x, y) && !HitTestGroupHeader(x, y))
                {
                    _marqueeSelecting = true;
                    _marqueeStartX = _marqueeEndX = x; _marqueeStartY = _marqueeEndY = y;
                    var shift = (GetKeyState(0x10) & 0x8000) != 0;
                    var control = (GetKeyState(0x11) & 0x8000) != 0;
                    _marqueeSelectionMode = shift ? MarqueeSelectionMode.ExtendRange
                        : control ? MarqueeSelectionMode.Toggle
                        : MarqueeSelectionMode.Replace;
                    _marqueeInitialSelection.Clear();
                    _marqueeInitialSelection.UnionWith(_selectedItems);
                    if (_marqueeSelectionMode == MarqueeSelectionMode.Replace) _selectedItems.Clear();
                    SetCapture(hwnd);
                    InvalidateRect(hwnd, 0, true);
                }
                else if (_interactive && HitTestGroupHeader(x, y))
                {
                    SetCapture(hwnd);
                    _draggingGroup = true;
                    _groupDragStartX = _groupX; _groupDragStartY = _groupY;
                    _dragOffsetX = x - _groupX;
                    _dragOffsetY = y - _groupY;
                }
                else if (_interactive && HitTestItem(x, y))
                {
                    SetCapture(hwnd);
                    _draggingItem = true;
                    _dragOffsetX = x - _itemX;
                    _dragOffsetY = y - _itemY;
                    _dragStartX = _itemX; _dragStartY = _itemY;
                }
                else if (!_interactive && InsideSurface(x, y))
                {
                    SetCapture(hwnd);
                    if (y < 34)
                    {
                        _dragging = true;
                        var cursor = new POINT();
                        if (GetCursorPos(out cursor) && ScreenToClient(_progman, ref cursor)) { _dragOffsetX = cursor.X - _panelX; _dragOffsetY = cursor.Y - _panelY; }
                    }
                    else if (x >= 18 && x <= 154 && y >= 76 && y <= 112)
                    {
                        _clickCount++;
                        _report($"Overlay panel received click #{_clickCount}; HWND=0x{_hwnd:X}.");
                        InvalidateRect(hwnd, 0, true);
                    }
                }
                return 0;
            }
            case WM_LBUTTONDBLCLK when _interactive:
                if (_selectionProbe && HitTestSelectionItem(SignedLow(lParam), SignedHigh(lParam), out var doubleClickIndex)) LaunchPath(_selectionItems[doubleClickIndex].Path);
                else if (HitTestItem(SignedLow(lParam), SignedHigh(lParam))) LaunchProbeItem();
                return 0;
            case 0x0205 when _selectionProbe: // WM_RBUTTONUP
            {
                var x = SignedLow(lParam); var y = SignedHigh(lParam);
                if (HitTestSelectionItem(x, y, out var itemIndex))
                {
                    if (!_selectedItems.Contains(itemIndex)) { _selectedItems.Clear(); _selectedItems.Add(itemIndex); _selectionAnchor = itemIndex; }
                    var selectedItems = new[] { _selectionItems[itemIndex].ShellItem }
                        .Concat(_selectedItems.Where(i => i != itemIndex).Order().Select(i => _selectionItems[i].ShellItem)).ToArray();
                    var point = new POINT { X = x, Y = y };
                    ClientToScreen(hwnd, ref point);
                    _report($"Desktop Shell context menu requested: selected={selectedItems.Length}, items={string.Join(" | ", selectedItems.Select(item => $"{item.Name} [{item.Path}]"))}.");
                    ShellContextMenuInterop.Show(hwnd, selectedItems, point.X, point.Y, _report);
                }
                else
                {
                    var point = new POINT { X = x, Y = y };
                    ClientToScreen(hwnd, ref point);
                    _report("Desktop background context menu forwarded to Explorer SHELLDLL_DefView.");
                    SendMessage(_defView, 0x007B, _defView, new nint((point.Y << 16) | (point.X & 0xFFFF))); // WM_CONTEXTMENU
                }
                InvalidateRect(hwnd, 0, true);
                return 0;
            }
            case WM_MOUSEMOVE when _draggingSelection:
            {
                if ((wParam.ToInt64() & 0x0001) == 0 && (GetKeyState(0x01) & 0x8000) == 0) { FinishSelectionDrag(); return 0; }
                var dx = SignedLow(lParam) - _selectionDragX; var dy = SignedHigh(lParam) - _selectionDragY;
                foreach (var pair in _selectionDragOrigins)
                {
                    _selectionItems[pair.Key].X = Math.Clamp(pair.Value.X + dx, 8, 314);
                    _selectionItems[pair.Key].Y = Math.Clamp(pair.Value.Y + dy, 82, _windowHeight - 82);
                }
                InvalidateRect(hwnd, 0, true);
                return 0;
            }
            case WM_MOUSEMOVE when _marqueeSelecting:
            {
                _marqueeEndX = SignedLow(lParam); _marqueeEndY = SignedHigh(lParam);
                UpdateMarqueeSelection();
                InvalidateRect(hwnd, 0, true);
                return 0;
            }
            case WM_MOUSEMOVE when _draggingItem:
            {
                if ((wParam.ToInt64() & 0x0001) == 0 && (GetKeyState(0x01) & 0x8000) == 0) { FinishItemDrag(); return 0; }
                var cursor = new POINT();
                if (GetCursorPos(out cursor) && ScreenToClient(_progman, ref cursor))
                {
                    _itemX = Math.Clamp(cursor.X - _panelX - _dragOffsetX, 8, _windowWidth - 92);
                    _itemY = Math.Clamp(cursor.Y - _panelY - _dragOffsetY, 58, _windowHeight - 108);
                    InvalidateRect(hwnd, 0, true);
                }
                return 0;
            }
            case WM_MOUSEMOVE when _draggingGroup:
            {
                if ((wParam.ToInt64() & 0x0001) == 0 && (GetKeyState(0x01) & 0x8000) == 0) { FinishGroupDrag(); return 0; }
                var cursor = new POINT();
                if (GetCursorPos(out cursor) && ScreenToClient(_progman, ref cursor))
                {
                    var oldX = _groupX; var oldY = _groupY;
                    _groupX = Math.Clamp(cursor.X - _panelX - _dragOffsetX, 0, _windowWidth - 284);
                    _groupY = Math.Clamp(cursor.Y - _panelY - _dragOffsetY, 52, _windowHeight - 274);
                    if (_itemInGroup)
                    {
                        _itemX = Math.Clamp(_itemX + _groupX - oldX, 8, _windowWidth - 92);
                        _itemY = Math.Clamp(_itemY + _groupY - oldY, 58, _windowHeight - 108);
                    }
                    if (_selectionProbe)
                    {
                        foreach (var item in _selectionItems.Where(i => i.InGroup)) { item.X += _groupX - oldX; item.Y += _groupY - oldY; }
                    }
                    InvalidateRect(hwnd, 0, true);
                }
                return 0;
            }
            case WM_MOUSEMOVE when _dragging:
            {
                if ((wParam.ToInt64() & 0x0001) == 0 && (GetKeyState(0x01) & 0x8000) == 0) { _dragging = false; ReleaseCapture(); return 0; }
                var cursor = new POINT();
                if (GetCursorPos(out cursor) && ScreenToClient(_progman, ref cursor))
                {
                    _panelX = Math.Clamp(cursor.X - _dragOffsetX, 0, Math.Max(0, _surfaceWidth - _windowWidth));
                    _panelY = Math.Clamp(cursor.Y - _dragOffsetY, 0, Math.Max(0, _surfaceHeight - _windowHeight));
                    SetWindowPos(hwnd, 0, _panelX, _panelY, _windowWidth, _windowHeight, SWP_NOACTIVATE | SWP_NOZORDER);
                }
                InvalidateRect(hwnd, 0, true);
                return 0;
            }
            case WM_LBUTTONUP:
                if (_draggingSelection) FinishSelectionDrag();
                else if (_marqueeSelecting) FinishMarqueeSelection();
                else if (_draggingGroup) FinishGroupDrag();
                else if (_draggingItem) FinishItemDrag();
                else { _dragging = false; ReleaseCapture(); }
                return 0;
            case 0x0219: // WM_DEVICECHANGE / shell refresh fallback is not a shell notification.
                return DefWindowProc(hwnd, msg, wParam, lParam);
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private nint DesktopIconInputWndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM_APP_CANCEL_UNITY_POINTER:
                CancelUnityPointerRoute(hwnd);
                return 0;
            case 0x0084: // WM_NCHITTEST: even alpha=1 desktop pixels remain interactive.
                return 1; // HTCLIENT
            case 0x0021: // WM_MOUSEACTIVATE
                return 3; // MA_NOACTIVATE
            case WM_ERASEBKGND:
                return 1;
            case WM_PAINT:
            {
                _ = BeginPaint(hwnd, out var paint);
                EndPaint(hwnd, ref paint);
                return 0;
            }
            case WM_MOUSEMOVE:
            case WM_LBUTTONDOWN:
            case WM_LBUTTONUP:
            case WM_LBUTTONDBLCLK:
            case WM_RBUTTONDOWN:
            case WM_RBUTTONUP:
            case WM_MBUTTONDOWN:
            case WM_MBUTTONUP:
            case WM_MBUTTONDBLCLK:
            case WM_MOUSEWHEEL:
            case WM_MOUSEHWHEEL:
            case 0x007B: // WM_CONTEXTMENU
                if (_hwnd == 0) return 0;
                if (TryRoutePointerToUnity(hwnd, msg, wParam, lParam)) return 0;
                if (_overlayHidden) return 0;
                if (msg is WM_LBUTTONDOWN or WM_RBUTTONUP)
                {
                    var screenPoint = new POINT { X = SignedLow(lParam), Y = SignedHigh(lParam) };
                    if (ClientToScreen(hwnd, ref screenPoint))
                        _desktopPointerInput?.Invoke(new DesktopOverlayPointerRequest(
                            screenPoint.X, screenPoint.Y, msg == WM_RBUTTONUP));
                }
                return SendMessage(_hwnd, msg, wParam, lParam);
            case WM_DESTROY:
                CancelUnityPointerRoute(hwnd);
                if (_desktopIconInputHwnd == hwnd)
                {
                    _desktopIconInputHwnd = 0;
                    lock (RegistryLock) Instances.Remove(hwnd);
                }
                return 0;
            case 0x0010: // WM_CLOSE
                DestroyWindow(hwnd);
                return 0;
            default:
                return DefWindowProc(hwnd, msg, wParam, lParam);
        }
    }

    public void SetUnityInputForwarding(bool enabled)
    {
        Interlocked.Exchange(ref _unityInputForwardingEnabled, enabled ? 1 : 0);
        if (!enabled && _desktopIconInputHwnd != 0)
            PostMessage(_desktopIconInputHwnd, WM_APP_CANCEL_UNITY_POINTER, 0, 0);
    }

    /// <summary>
    /// Visible overlay mode yields gestures to Hub/Shell and forwards only hover
    /// plus non-drag left clicks. Hidden overlay mode gives Unity the full blank-
    /// desktop pointer stream.
    /// </summary>
    public void SetUnityInputInteractionMode(bool unrestricted)
    {
        Interlocked.Exchange(ref _unityUnrestrictedPointerMode, unrestricted ? 1 : 0);
        if (_desktopIconInputHwnd != 0)
            PostMessage(_desktopIconInputHwnd, WM_APP_CANCEL_UNITY_POINTER, 0, 0);
    }

    private bool TryRoutePointerToUnity(nint inputHwnd, uint msg, nint wParam, nint lParam)
    {
        if (Volatile.Read(ref _unityInputForwardingEnabled) == 0 || _unityPointerInputForwarder is null)
            return false;
        if (!TryGetInputScreenPoint(inputHwnd, msg, lParam, out var screenPoint, out var desktopPoint))
            return _unityPointerCaptured || _unityLeftClickTracking;

        var x = desktopPoint.X;
        var y = desktopPoint.Y;
        var unrestricted = Volatile.Read(ref _unityUnrestrictedPointerMode) != 0;
        var hubOwnsPoint = !_overlayHidden && (HitTestSelectionItem(x, y, out _)
            || _desktopGroups.Any(group => x >= group.X && x <= group.X + GetDesktopGroupWidth(group)
                && y >= group.Y && y <= group.Y + GetDesktopGroupHeight(group)));
        var buttonEvent = GetPointerButtonEvent(msg);
        var wheelX = msg == WM_MOUSEHWHEEL ? SignedHigh(wParam) : 0;
        var wheelY = msg == WM_MOUSEWHEEL ? SignedHigh(wParam) : 0;

        // With groups/icons visible, Hub owns all gestures. Unity receives only
        // hover and left clicks that remain below the drag threshold. This avoids
        // forwarding a desktop marquee/icon drag into Unity while Explorer or
        // Hub is processing it. Right-click and other inputs stay with the shell.
        if (!unrestricted)
        {
            if (_unityLeftClickTracking)
            {
                if (msg == WM_MOUSEMOVE)
                {
                    var dx = screenPoint.X - _unityLeftClickStart.X;
                    var dy = screenPoint.Y - _unityLeftClickStart.Y;
                    if (!_unityLeftClickCancelled
                        && dx * dx + dy * dy >= UnityDragCancelThreshold * UnityDragCancelThreshold)
                    {
                        _unityLeftClickCancelled = true;
                        _unityPointerButtons = 0;
                        _unityPointerInputForwarder(CreateUnityPointerEvent(
                            DesktopPointerInputKind.Cancel, DesktopPointerButton.None, screenPoint, 0, 0));
                    }
                    return false;
                }

                if (msg == WM_LBUTTONUP)
                {
                    if (!_unityLeftClickCancelled)
                    {
                        _unityPointerButtons = 0;
                        _unityPointerInputForwarder(CreateUnityPointerEvent(
                            DesktopPointerInputKind.ButtonUp, DesktopPointerButton.Left, screenPoint, 0, 0));
                    }
                    _unityLeftClickTracking = false;
                    _unityLeftClickCancelled = false;
                    return false;
                }

                return false;
            }

            if (hubOwnsPoint)
            {
                SendUnityPointerLeave(screenPoint);
                return false;
            }

            if (msg is WM_MOUSEWHEEL or WM_MOUSEHWHEEL)
            {
                var wheel = CreateUnityPointerEvent(DesktopPointerInputKind.Wheel,
                    DesktopPointerButton.None, screenPoint, wheelX, wheelY);
                if (!_unityPointerInputForwarder(wheel)) return false;
                _unityPointerHovering = true;
                return true;
            }

            if (buttonEvent.IsDown && buttonEvent.Button == DesktopPointerButton.Left)
            {
                _unityPointerButtons = 1;
                if (!_unityPointerInputForwarder(CreateUnityPointerEvent(
                        DesktopPointerInputKind.ButtonDown, DesktopPointerButton.Left, screenPoint, 0, 0)))
                {
                    _unityPointerButtons = 0;
                    return false;
                }
                _unityLeftClickTracking = true;
                _unityLeftClickCancelled = false;
                _unityLeftClickStart = screenPoint;
                return false;
            }

            if (msg == WM_MOUSEMOVE)
            {
                var input = CreateUnityPointerEvent(DesktopPointerInputKind.Move,
                    DesktopPointerButton.None, screenPoint, 0, 0);
                if (_unityPointerInputForwarder(input)) _unityPointerHovering = true;
            }
            return false;
        }

        if (_unityPointerCaptured)
        {
            ApplyUnityPointerButtonEvent(buttonEvent);
            var input = CreateUnityPointerEvent(
                buttonEvent.IsDown ? DesktopPointerInputKind.ButtonDown
                    : buttonEvent.IsUp ? DesktopPointerInputKind.ButtonUp
                    : (wheelX != 0 || wheelY != 0) ? DesktopPointerInputKind.Wheel
                    : DesktopPointerInputKind.Move,
                buttonEvent.Button, screenPoint, wheelX, wheelY);
            _unityPointerInputForwarder(input);
            if (_unityPointerButtons == 0 && buttonEvent.IsUp)
            {
                _unityPointerCaptured = false;
                if (GetCapture() == inputHwnd) ReleaseCapture();
            }
            return true;
        }

        if (hubOwnsPoint)
        {
            SendUnityPointerLeave(screenPoint);
            return false;
        }

        if (buttonEvent.IsDown)
        {
            ApplyUnityPointerButtonEvent(buttonEvent);
            var input = CreateUnityPointerEvent(DesktopPointerInputKind.ButtonDown,
                buttonEvent.Button, screenPoint, 0, 0);
            if (!_unityPointerInputForwarder(input))
            {
                ApplyUnityPointerButtonEvent((false, buttonEvent.Button, true));
                return false;
            }
            _unityPointerCaptured = true;
            _unityPointerHovering = true;
            SetCapture(inputHwnd);
            return true;
        }

        if (msg is WM_MOUSEWHEEL or WM_MOUSEHWHEEL)
        {
            var input = CreateUnityPointerEvent(DesktopPointerInputKind.Wheel,
                DesktopPointerButton.None, screenPoint, wheelX, wheelY);
            if (!_unityPointerInputForwarder(input)) return false;
            _unityPointerHovering = true;
            return true;
        }

        if (msg == WM_MOUSEMOVE)
        {
            var input = CreateUnityPointerEvent(DesktopPointerInputKind.Move,
                DesktopPointerButton.None, screenPoint, 0, 0);
            if (!_unityPointerInputForwarder(input)) return false;
            _unityPointerHovering = true;
            return true;
        }

        return false;
    }

    private void SendUnityPointerLeave(POINT screenPoint)
    {
        if (!_unityPointerHovering) return;
        _unityPointerInputForwarder?.Invoke(CreateUnityPointerEvent(
            DesktopPointerInputKind.Leave, DesktopPointerButton.None, screenPoint, 0, 0));
        _unityPointerHovering = false;
    }

    private void CancelUnityPointerRoute(nint inputHwnd)
    {
        var cancelHubGesture = _unityLeftClickTracking;
        if (_unityPointerCaptured || _unityPointerHovering || _unityLeftClickTracking)
        {
            var point = new POINT();
            GetCursorPos(out point);
            _unityPointerInputForwarder?.Invoke(CreateUnityPointerEvent(
                DesktopPointerInputKind.Cancel, DesktopPointerButton.None, point, 0, 0));
        }
        _unityPointerButtons = 0;
        _unityPointerCaptured = false;
        _unityPointerHovering = false;
        _unityLeftClickTracking = false;
        _unityLeftClickCancelled = false;
        if (GetCapture() == inputHwnd) ReleaseCapture();
        if (cancelHubGesture && _hwnd != 0)
            PostMessage(_hwnd, WM_APP_CANCEL_UNITY_POINTER, 0, 0);
    }

    private bool TryGetInputScreenPoint(nint inputHwnd, uint msg, nint lParam, out POINT screenPoint, out POINT desktopPoint)
    {
        if (msg is WM_MOUSEWHEEL or WM_MOUSEHWHEEL)
        {
            screenPoint = new POINT { X = SignedLow(lParam), Y = SignedHigh(lParam) };
        }
        else
        {
            screenPoint = new POINT { X = SignedLow(lParam), Y = SignedHigh(lParam) };
            if (!ClientToScreen(inputHwnd, ref screenPoint))
            {
                desktopPoint = default;
                return false;
            }
        }
        desktopPoint = screenPoint;
        return ScreenToClient(_progman, ref desktopPoint);
    }

    private DesktopPointerInputEvent CreateUnityPointerEvent(
        DesktopPointerInputKind kind, DesktopPointerButton button, POINT screenPoint, int wheelX, int wheelY) =>
        new(kind, button, screenPoint.X, screenPoint.Y, _unityPointerButtons,
            wheelX, wheelY, Environment.TickCount64);

    private void ApplyUnityPointerButtonEvent((bool IsDown, DesktopPointerButton Button, bool IsUp) buttonEvent)
    {
        var mask = buttonEvent.Button switch
        {
            DesktopPointerButton.Left => (byte)1,
            DesktopPointerButton.Right => (byte)2,
            DesktopPointerButton.Middle => (byte)4,
            _ => (byte)0
        };
        if (buttonEvent.IsDown) _unityPointerButtons |= mask;
        else if (buttonEvent.IsUp) _unityPointerButtons &= unchecked((byte)~mask);
    }

    private static (bool IsDown, DesktopPointerButton Button, bool IsUp) GetPointerButtonEvent(uint message) => message switch
    {
        WM_LBUTTONDOWN or WM_LBUTTONDBLCLK => (true, DesktopPointerButton.Left, false),
        WM_LBUTTONUP => (false, DesktopPointerButton.Left, true),
        WM_RBUTTONDOWN => (true, DesktopPointerButton.Right, false),
        WM_RBUTTONUP => (false, DesktopPointerButton.Right, true),
        WM_MBUTTONDOWN or WM_MBUTTONDBLCLK => (true, DesktopPointerButton.Middle, false),
        WM_MBUTTONUP => (false, DesktopPointerButton.Middle, true),
        _ => (false, DesktopPointerButton.None, false)
    };

    private bool InsideSurface(int x, int y) => x >= 0 && x < _windowWidth && y >= 0 && y < _windowHeight;

    private void LayoutDesktopGroups()
    {
        const int defaultGroupWidth = 280;
        const int margin = 20;
        const int gap = 16;
        var columns = Math.Max(1, (_surfaceWidth - margin * 2 + gap) / (defaultGroupWidth + gap));
        var rows = Math.Max(1, (_surfaceHeight - margin * 2 + gap) / (220 + gap));

        for (var index = 0; index < _desktopGroups.Count; index++)
        {
            var group = _desktopGroups[index];
            var oldX = group.X;
            var oldY = group.Y;
            var groupWidth = GetDesktopGroupWidth(group);
            var groupHeight = GetDesktopGroupHeight(group);
            var column = index % columns;
            var row = index / columns;
            var x = group.X ?? (_surfaceWidth - margin - groupWidth - column * (defaultGroupWidth + gap));
            var y = group.Y ?? (margin + (row % rows) * (220 + gap));
            group.X = Math.Clamp(x, 0, Math.Max(0, _surfaceWidth - groupWidth));
            group.Y = Math.Clamp(y, 0, Math.Max(0, _surfaceHeight - Math.Min(_surfaceHeight, groupHeight)));
            if (oldX != group.X || oldY != group.Y)
                _groupPositionChanged?.Invoke(group.Id, group.X.Value, group.Y.Value);
        }

        var desktopItems = _selectionItems.Where(item => item.GroupId is null).ToArray();
        var occupiedDesktopCells = new HashSet<(int X, int Y)>(_desktopItemPositions.Values.Select(position => (position.X, position.Y)));
        var nextDesktopCell = 0;
        _desktopScrollRows = 0;
        var initialPositions = new List<DesktopOverlayItemChange>();
        for (var index = 0; index < desktopItems.Length; index++)
        {
            var item = desktopItems[index];
            if (!_desktopItemPositions.TryGetValue(item.Path, out var position))
            {
                position = GetNextAvailableDesktopGridPosition(ref nextDesktopCell, occupiedDesktopCells);
                _desktopItemPositions[item.Path] = position;
                initialPositions.Add(new DesktopOverlayItemChange(item.Path, null, position.X, position.Y));
            }

            var x = Math.Clamp(position.X, 0, Math.Max(0, _surfaceWidth - ItemWidth));
            var y = Math.Max(0, position.Y);
            if (x != position.X || y != position.Y)
            {
                position = new DesktopOverlayItemPosition(x, y);
                _desktopItemPositions[item.Path] = position;
                initialPositions.Add(new DesktopOverlayItemChange(item.Path, null, x, y));
            }
            occupiedDesktopCells.Add((x, y));
        }
        ApplyDesktopItemPositions();

        foreach (var group in _desktopGroups)
            InitializeGroupItemPositions(group, initialPositions);
        if (initialPositions.Count > 0) _itemChanged?.Invoke(initialPositions);
    }

    // Loose desktop items share the entire desktop grid. Groups are obstacles inside that grid,
    // not a divider that reserves a narrow left-hand strip for ungrouped icons.
    private int GetDesktopAreaWidth() => _surfaceWidth;

    private int GetDesktopGridColumnCount() =>
        Math.Max(1, (_surfaceWidth - DesktopGridOriginX - ItemWidth) / IconGridCellSize + 1);

    private int GetDesktopGridRowCount() =>
        Math.Max(1, (_surfaceHeight - DesktopGridOriginY - ItemHeight) / IconGridCellSize + 1);

    private DesktopOverlayItemPosition GetDesktopGridPosition(int cellIndex, int columns, int rows)
    {
        int column, row;
        if (_arrangeDirection == DesktopIconArrangeDirection.HorizontalFirst)
        {
            column = cellIndex % columns;
            row = cellIndex / columns;
        }
        else if (cellIndex < columns * rows)
        {
            column = cellIndex / rows;
            row = cellIndex % rows;
        }
        else
        {
            column = columns - 1;
            row = rows + cellIndex - columns * rows;
        }
        return new DesktopOverlayItemPosition(
            DesktopGridOriginX + column * IconGridCellSize,
            DesktopGridOriginY + row * IconGridCellSize);
    }

    private DesktopOverlayItemPosition GetNextAvailableDesktopGridPosition(
        ref int nextCellIndex,
        HashSet<(int X, int Y)> occupiedCells)
    {
        var columns = GetDesktopGridColumnCount();
        var rows = GetDesktopGridRowCount();
        var groupBottom = _desktopGroups.Count == 0
            ? _surfaceHeight
            : _desktopGroups.Max(group => group.Y!.Value + GetDesktopGroupHeight(group) + ShadowOffsetY);
        var maximumRows = Math.Max(
            Math.Max(1, (groupBottom - DesktopGridOriginY) / IconGridCellSize + 3),
            occupiedCells.Count / columns + 3);
        var maximumCells = maximumRows * columns;
        while (nextCellIndex < maximumCells)
        {
            var cell = nextCellIndex++;
            var position = GetDesktopGridPosition(cell, columns, rows);
            var bounds = new RECT { Left = position.X, Top = position.Y, Right = position.X + ItemWidth, Bottom = position.Y + ItemHeight };
            if (occupiedCells.Contains((position.X, position.Y)) || _desktopGroups.Any(group => Intersects(bounds, GetDesktopGroupBounds(group))))
                continue;
            occupiedCells.Add((position.X, position.Y));
            return position;
        }
        throw new InvalidOperationException("데스크톱 아이콘 배치 공간을 찾지 못했습니다.");
    }

    private int GetDesktopScrollOffset() => _desktopScrollRows * IconGridCellSize;

    private int GetMaximumDesktopScrollRows()
    {
        var bottom = 0;
        foreach (var item in _selectionItems)
        {
            if (item.GroupId is null && _desktopItemPositions.TryGetValue(item.Path, out var position))
                bottom = Math.Max(bottom, position.Y + ItemHeight);
        }
        return Math.Max(0, (bottom - _surfaceHeight + IconGridCellSize - 1) / IconGridCellSize);
    }

    private void ApplyDesktopItemPositions()
    {
        var scrollOffset = GetDesktopScrollOffset();
        foreach (var item in _selectionItems)
        {
            if (item.GroupId is null && _desktopItemPositions.TryGetValue(item.Path, out var position))
            {
                item.X = position.X;
                item.Y = position.Y - scrollOffset;
            }
        }
    }

    private List<DesktopOverlayItemChange> ArrangeDesktopItems()
    {
        var changes = new List<DesktopOverlayItemChange>(_selectionItems.Count);
        _desktopScrollRows = 0;

        var desktopItems = _selectionItems
            .Where(item => item.GroupId is null)
            .ToArray();
        desktopItems = SortItems(desktopItems);
        var nextDesktopCell = 0;
        var occupiedDesktopCells = new HashSet<(int X, int Y)>();
        for (var index = 0; index < desktopItems.Length; index++)
        {
            var item = desktopItems[index];
            var position = GetNextAvailableDesktopGridPosition(ref nextDesktopCell, occupiedDesktopCells);
            _desktopItemPositions[item.Path] = position;
            item.X = position.X;
            item.Y = position.Y;
            changes.Add(new DesktopOverlayItemChange(item.Path, null, position.X, position.Y));
        }

        foreach (var group in _desktopGroups)
        {
            _groupScrollRows[group.Id] = 0;
            var groupItems = SortItems(_itemsByGroup[group.Id]);
            var columns = Math.Max(1, (GetDesktopGroupWidth(group) - DesktopGridOriginX) / IconGridCellSize);
            var rows = Math.Max(1, (GetDesktopGroupHeight(group) - GroupGridOriginY - 10) / IconGridCellSize);
            for (var index = 0; index < groupItems.Length; index++)
            {
                var item = groupItems[index];
                int column, row;
                if (_arrangeDirection == DesktopIconArrangeDirection.HorizontalFirst)
                {
                    column = index % columns;
                    row = index / columns;
                }
                else if (index < columns * rows)
                {
                    column = index / rows;
                    row = index % rows;
                }
                else
                {
                    column = columns - 1;
                    row = rows + index - columns * rows;
                }
                var position = new DesktopOverlayItemPosition(
                    DesktopGridOriginX + column * IconGridCellSize,
                    GroupGridOriginY + row * IconGridCellSize);
                group.ItemPositions[item.Path] = position;
                item.X = group.X!.Value + position.X;
                item.Y = group.Y!.Value + position.Y;
                changes.Add(new DesktopOverlayItemChange(item.Path, group.Id, position.X, position.Y));
            }
        }

        return changes;
    }

    private SelectionProbeItem[] SortItems(IEnumerable<SelectionProbeItem> source)
    {
        var items = source.ToArray();
        Array.Sort(items, (left, right) =>
        {
            var comparison = _sortCriteria switch
            {
                DesktopIconSortCriteria.Type => StringComparer.CurrentCultureIgnoreCase.Compare(GetTypeSortKey(left), GetTypeSortKey(right)),
                DesktopIconSortCriteria.DateModified => GetModifiedSortKey(left).CompareTo(GetModifiedSortKey(right)),
                DesktopIconSortCriteria.Size => GetSizeSortKey(left).CompareTo(GetSizeSortKey(right)),
                _ => StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name)
            };
            if (_sortOrder == DesktopIconSortOrder.NameDescending) comparison = -comparison;
            return comparison != 0 ? comparison : StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name);
        });
        return items;
    }

    private static string GetTypeSortKey(SelectionProbeItem item)
    {
        try { return Directory.Exists(item.Path) ? "Folder" : Path.GetExtension(item.Path); }
        catch { return string.Empty; }
    }

    private static DateTime GetModifiedSortKey(SelectionProbeItem item)
    {
        try { return File.GetLastWriteTime(item.Path); }
        catch { return DateTime.MinValue; }
    }

    private static long GetSizeSortKey(SelectionProbeItem item)
    {
        try { return Directory.Exists(item.Path) ? 0 : new FileInfo(item.Path).Length; }
        catch { return 0; }
    }

    private void ApplyLayoutSettings(int gridSpacing, int iconSize)
    {
        if (gridSpacing is < 80 or > 160 || iconSize is < 24 or > 64 || gridSpacing < iconSize + 26)
            throw new ArgumentOutOfRangeException(nameof(gridSpacing), "Grid spacing must accommodate the selected icon size.");

        var spacingChanged = _gridSpacing != gridSpacing;
        var iconSizeChanged = _iconSize != iconSize;
        var shouldSnapExistingItems = _snapToGrid && (spacingChanged || iconSizeChanged);
        _gridSpacing = gridSpacing;
        _iconSize = iconSize;
        _desktopScrollRows = 0;
        foreach (var group in _desktopGroups) _groupScrollRows[group.Id] = 0;

        var changes = new List<DesktopOverlayItemChange>();
        var occupiedDesktopCells = new HashSet<(int X, int Y)>();
        var occupiedGroupCells = _desktopGroups.ToDictionary(
            group => group.Id,
            _ => new HashSet<(int X, int Y)>(),
            StringComparer.Ordinal);
        foreach (var item in _selectionItems)
        {
            if (item.GroupId is null)
            {
                if (!_desktopItemPositions.TryGetValue(item.Path, out var oldPosition)) continue;
                var position = shouldSnapExistingItems
                    ? SnapDesktopItemPosition(oldPosition.X, oldPosition.Y)
                    : oldPosition;
                position = position with { X = Math.Clamp(position.X, 0, Math.Max(0, _surfaceWidth - ItemWidth)) };
                if (shouldSnapExistingItems)
                {
                    while (!occupiedDesktopCells.Add((position.X, position.Y)))
                        position = position with { Y = position.Y + IconGridCellSize };
                }
                _desktopItemPositions[item.Path] = position;
                if (position != oldPosition)
                    changes.Add(new DesktopOverlayItemChange(item.Path, null, position.X, position.Y));
            }
            else if (_desktopGroupById.TryGetValue(item.GroupId, out var group)
                && group.ItemPositions.TryGetValue(item.Path, out var oldPosition))
            {
                var position = shouldSnapExistingItems
                    ? SnapGroupItemPosition(group, oldPosition.X, oldPosition.Y)
                    : oldPosition;
                position = position with
                {
                    X = Math.Clamp(position.X, 8, Math.Max(8, GetDesktopGroupWidth(group) - ItemWidth)),
                    Y = Math.Max(42, position.Y)
                };
                if (shouldSnapExistingItems)
                {
                    var cells = occupiedGroupCells[group.Id];
                    while (!cells.Add((position.X, position.Y)))
                        position = position with { Y = position.Y + IconGridCellSize };
                }
                group.ItemPositions[item.Path] = position;
                if (position != oldPosition)
                    changes.Add(new DesktopOverlayItemChange(item.Path, group.Id, position.X, position.Y));
            }
        }

        ApplyDesktopItemPositions();
        foreach (var group in _desktopGroups) ApplyGroupItemPositions(group);
        if (changes.Count > 0) _itemChanged?.Invoke(changes);
        InvalidateRect(_hwnd, 0, true);
        InvalidateDesktopIconBackgroundLayer();
        _report($"Icon layout settings applied: gridSpacing={_gridSpacing}, iconSize={_iconSize}, repositioned={changes.Count}.");
    }

    private DesktopOverlayItemPosition SnapDesktopItemPosition(int x, int worldY)
    {
        var columns = GetDesktopGridColumnCount();
        var targetColumn = Math.Clamp(GetNearestGridIndex(x, DesktopGridOriginX), 0, columns - 1);
        var targetRow = GetNearestGridIndex(worldY, DesktopGridOriginY);
        var lowestGroupBottom = _desktopGroups.Count == 0
            ? _surfaceHeight
            : _desktopGroups.Max(group => group.Y!.Value + GetDesktopGroupHeight(group) + ShadowOffsetY);
        var maxRow = Math.Max(targetRow + 2, GetNearestGridIndex(lowestGroupBottom, DesktopGridOriginY) + 2);
        var best = new DesktopOverlayItemPosition(
            DesktopGridOriginX + targetColumn * IconGridCellSize,
            DesktopGridOriginY + targetRow * IconGridCellSize);
        long bestDistance = long.MaxValue;
        for (var row = 0; row <= maxRow; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var candidate = new DesktopOverlayItemPosition(
                    DesktopGridOriginX + column * IconGridCellSize,
                    DesktopGridOriginY + row * IconGridCellSize);
                var candidateBounds = new RECT
                {
                    Left = candidate.X, Top = candidate.Y,
                    Right = candidate.X + ItemWidth, Bottom = candidate.Y + ItemHeight
                };
                if (_desktopGroups.Any(group => Intersects(candidateBounds, GetDesktopGroupBounds(group)))) continue;
                var deltaX = (long)candidate.X - x;
                var deltaY = (long)candidate.Y - worldY;
                var distance = deltaX * deltaX + deltaY * deltaY;
                if (distance >= bestDistance) continue;
                best = candidate;
                bestDistance = distance;
            }
        }
        return best;
    }

    private DesktopOverlayItemPosition SnapGroupItemPosition(DesktopOverlayGroup group, int x, int worldY)
    {
        var columns = Math.Max(1, (GetDesktopGroupWidth(group) - DesktopGridOriginX) / IconGridCellSize);
        var column = Math.Clamp(GetNearestGridIndex(x, DesktopGridOriginX), 0, columns - 1);
        var row = GetNearestGridIndex(worldY, GroupGridOriginY);
        return new DesktopOverlayItemPosition(
            DesktopGridOriginX + column * IconGridCellSize,
            GroupGridOriginY + row * IconGridCellSize);
    }

    private int GetNearestGridIndex(int position, int origin) =>
        Math.Max(0, (int)Math.Round((position - origin) / (double)IconGridCellSize, MidpointRounding.AwayFromZero));

    private int SnapCoordinateWithinBounds(int position, int origin, int maximum)
    {
        maximum = Math.Max(0, maximum);
        if (maximum < origin) return maximum;
        var maximumIndex = (maximum - origin) / IconGridCellSize;
        var index = Math.Clamp(GetNearestGridIndex(position, origin), 0, maximumIndex);
        return origin + index * IconGridCellSize;
    }

    private void InitializeGroupItemPositions(DesktopOverlayGroup group, List<DesktopOverlayItemChange> initialPositions)
    {
        foreach (var item in _itemsByGroup[group.Id])
        {
            if (!group.ItemPositions.TryGetValue(item.Path, out var position))
            {
                position = GetNextAvailableGroupPosition(group);
                group.ItemPositions[item.Path] = position;
                initialPositions.Add(new DesktopOverlayItemChange(item.Path, group.Id, position.X, position.Y));
            }

            var x = Math.Clamp(position.X, 8, GetDesktopGroupWidth(group) - ItemWidth);
            var y = Math.Max(42, position.Y);
            if (x != position.X || y != position.Y)
            {
                position = new DesktopOverlayItemPosition(x, y);
                group.ItemPositions[item.Path] = position;
                initialPositions.Add(new DesktopOverlayItemChange(item.Path, group.Id, x, y));
            }

            item.X = group.X!.Value + position.X;
            item.Y = group.Y!.Value + position.Y;
        }
    }

    private DesktopOverlayItemPosition GetNextAvailableGroupPosition(DesktopOverlayGroup group)
    {
        for (var row = 0; row <= _itemsByGroup[group.Id].Count; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                var columns = Math.Max(1, (GetDesktopGroupWidth(group) - 12) / IconGridCellSize);
                if (column >= columns) continue;
                var candidate = new DesktopOverlayItemPosition(
                    DesktopGridOriginX + column * IconGridCellSize,
                    GroupGridOriginY + row * IconGridCellSize);
                if (group.ItemPositions.Values.All(position =>
                    candidate.X + ItemWidth <= position.X || position.X + ItemWidth <= candidate.X
                    || candidate.Y + ItemHeight <= position.Y || position.Y + ItemHeight <= candidate.Y))
                    return candidate;
            }
        }

        throw new InvalidOperationException($"Could not find an initial position for an icon in group '{group.Name}'.");
    }

    private void LoadDesktopShellItems()
    {
        var items = _pendingDesktopItems
            ?? throw new InvalidOperationException("The Desktop Shell item snapshot is unavailable.");
        try
        {
            for (var index = 0; index < items.Length; index++)
            {
                var shellItem = items[index];
                if (shellItem is null) continue;
                if (!DesktopShellNamespace.TryGetIcon(shellItem, out var icon))
                    throw new InvalidOperationException($"SHGetFileInfo could not return a Shell icon for Desktop item '{shellItem.Name}'.");

                var col = index % 8;
                var row = index / 8;
                var selectionItem = new SelectionProbeItem(shellItem, icon, 24 + col * 88, 52 + row * 88)
                {
                    GroupId = _groupIdByPath.TryGetValue(shellItem.Path, out var groupId) ? groupId : null
                };
                selectionItem.InGroup = selectionItem.GroupId is not null;
                if (selectionItem.GroupId is not null)
                {
                    _groupItemCounts[selectionItem.GroupId]++;
                    _itemsByGroup[selectionItem.GroupId].Add(selectionItem);
                }
                _selectionItems.Add(selectionItem);
                items[index] = null;
            }
        }
        finally
        {
            ReleasePendingDesktopItems();
        }
    }

    private void RefreshDesktopShellSnapshot()
    {
        if (!_desktopGroupsMode) throw new InvalidOperationException("Desktop item refresh requires the DesktopHub overlay mode.");

        var freshItems = DesktopShellNamespace.EnumerateItems();
        var existingByPath = _selectionItems
            .GroupBy(item => item.Path, PathComparerStatic)
            .ToDictionary(group => group.Key, group => group.First(), PathComparerStatic);
        var freshPaths = new HashSet<string>(freshItems.Select(item => item.Path), PathComparerStatic);
        var removedItems = _selectionItems.Where(item => !freshPaths.Contains(item.Path)).ToArray();
        foreach (var removed in removedItems)
        {
            if (removed.GroupId is not null)
            {
                _itemsByGroup[removed.GroupId].Remove(removed);
                _groupItemCounts[removed.GroupId]--;
            }
            _selectionItems.Remove(removed);
            DesktopShellNamespace.DestroyIcon(removed.Icon);
            removed.ShellItem.Dispose();
        }

        foreach (var item in freshItems)
        {
            if (existingByPath.ContainsKey(item.Path))
            {
                item.Dispose();
                continue;
            }

            try
            {
                if (!DesktopShellNamespace.TryGetIcon(item, out var icon))
                    throw new InvalidOperationException($"SHGetFileInfo could not return a Shell icon for '{item.Name}'.");
                var selectionItem = new SelectionProbeItem(item, icon, DesktopGridOriginX, DesktopGridOriginY);
                if (_groupIdByPath.TryGetValue(item.Path, out var groupId) && _desktopGroupById.ContainsKey(groupId))
                {
                    selectionItem.GroupId = groupId;
                    selectionItem.InGroup = true;
                    _itemsByGroup[groupId].Add(selectionItem);
                    _groupItemCounts[groupId]++;
                }
                _selectionItems.Add(selectionItem);
                _desktopScrollRows = 0;
                if (selectionItem.GroupId is null && !_desktopItemPositions.ContainsKey(item.Path))
                {
                    var occupied = new HashSet<(int X, int Y)>(_desktopItemPositions.Values.Select(position => (position.X, position.Y)));
                    var nextCell = 0;
                    _desktopItemPositions[item.Path] = GetNextAvailableDesktopGridPosition(ref nextCell, occupied);
                }
                else if (selectionItem.GroupId is not null
                    && !_desktopGroupById[groupId!].ItemPositions.ContainsKey(item.Path))
                {
                    _desktopGroupById[groupId!].ItemPositions[item.Path] = GetNextAvailableGroupPosition(_desktopGroupById[groupId!]);
                }
            }
            catch
            {
                item.Dispose();
                foreach (var pending in freshItems)
                {
                    if (!_selectionItems.Any(existing => ReferenceEquals(existing.ShellItem, pending)))
                        pending.Dispose();
                }
                throw;
            }
        }

        _selectionItems.Sort((left, right) => StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name));
        _selectedItems.Clear();
        _marqueeInitialSelection.Clear();
        _selectionAnchor = -1;
        ApplyDesktopItemPositions();
        foreach (var group in _desktopGroups) ApplyGroupItemPositions(group);
        InvalidateRect(_hwnd, 0, true);
        InvalidateDesktopIconBackgroundLayer();
        _report($"Desktop Shell snapshot refreshed: {freshItems.Count} current item(s), removed={removedItems.Length}.");
    }

    private static readonly StringComparer PathComparerStatic = StringComparer.OrdinalIgnoreCase;

    private void ReleasePendingDesktopItems()
    {
        if (_pendingDesktopItems is null) return;
        foreach (var item in _pendingDesktopItems) item?.Dispose();
        _pendingDesktopItems = null;
    }

    private nint DesktopIconBackgroundWndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM_ERASEBKGND:
                return 1;
            case WM_PAINT:
                PaintDesktopIconBackgroundLayer(hwnd);
                return 0;
            case WM_DESTROY:
                _desktopIconBackgroundHwnd = 0;
                lock (RegistryLock) Instances.Remove(hwnd);
                return 0;
            case 0x0010:
                DestroyWindow(hwnd);
                return 0;
            default:
                return DefWindowProc(hwnd, msg, wParam, lParam);
        }
    }

    private nint DesktopGroupsWndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_APP_CANCEL_UNITY_POINTER)
        {
            _dragging = false;
            _draggingSelection = false;
            _marqueeSelecting = false;
            _draggingGroup = false;
            _draggingItem = false;
            _resizingGroup = false;
            _resizingGroupId = null;
            if (GetCapture() == hwnd) ReleaseCapture();
            InvalidateRect(hwnd, 0, true);
            return 0;
        }
        if (_unityLeftClickTracking && (msg is WM_MOUSEMOVE or WM_LBUTTONUP))
            _ = TryRoutePointerToUnity(hwnd, msg, wParam, lParam);
        if (_overlayHidden && msg is >= 0x0200 and <= 0x020E) return 0;

        switch (msg)
        {
            case 0x0020:
            {
                var cursorId = IDC_ARROW;
                if (!_overlayHidden && GetCursorPos(out var cursor) && ScreenToClient(hwnd, ref cursor))
                {
                    if (HitTestDesktopGroupResizeHandle(cursor.X, cursor.Y, out _))
                        cursorId = IDC_SIZENWSE;
                    else if (HitTestDesktopGroupHeader(cursor.X, cursor.Y, out _))
                        cursorId = IDC_SIZEALL;
                }
                var cursorHandle = LoadCursor(0, new nint(cursorId));
                if (cursorHandle != 0) SetCursor(cursorHandle);
                return 1;
            }
            case WM_APP_APPLY_THEME:
                var theme = Interlocked.Exchange(ref _pendingOverlayTheme, null);
                if (theme is not null)
                {
                    _overlayTheme = theme;
                    var alpha = _overlayHidden ? (byte)1 : theme.Opacity;
                    var flags = _overlayHidden ? LWA_ALPHA : LWA_COLORKEY | LWA_ALPHA;
                    if (_desktopIconBackgroundHwnd != 0
                        && !SetLayeredWindowAttributes(
                            _desktopIconBackgroundHwnd,
                            DesktopColorKey,
                            _overlayHidden ? (byte)0 : GetDesktopIconBackgroundLayerOpacity(),
                            LWA_COLORKEY | LWA_ALPHA))
                        _report($"Could not update desktop icon background opacity: {Marshal.GetLastWin32Error()}.");
                    if (!SetLayeredWindowAttributes(hwnd, DesktopColorKey, alpha, flags))
                        _report($"Could not update desktop overlay opacity: {Marshal.GetLastWin32Error()}.");
                    InvalidateRect(hwnd, 0, true);
                    InvalidateDesktopIconBackgroundLayer();
                }
                return 0;
            case WM_APP_ARRANGE_ICONS:
            {
                var completion = Interlocked.Exchange(ref _arrangeCompletion, null);
                if (completion is null) return 0;
                try
                {
                    var direction = (DesktopIconArrangeDirection)wParam.ToInt32();
                    var packedOptions = lParam.ToInt32();
                    var sortOrder = (DesktopIconSortOrder)(packedOptions & 0xFF);
                    var sortCriteria = (DesktopIconSortCriteria)((packedOptions >> 8) & 0xFF);
                    if (!Enum.IsDefined(direction) || !Enum.IsDefined(sortOrder) || !Enum.IsDefined(sortCriteria))
                        throw new ArgumentOutOfRangeException(nameof(wParam), "The requested icon arrangement option is invalid.");
                    _arrangeDirection = direction;
                    _sortOrder = sortOrder;
                    _sortCriteria = sortCriteria;
                    var changes = ArrangeDesktopItems();
                    if (changes.Count > 0) _itemChanged?.Invoke(changes);
                    InvalidateRect(hwnd, 0, true);
                    InvalidateDesktopIconBackgroundLayer();
                    completion.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                    _report($"Could not arrange desktop icons: {ex}.");
                }
                return 0;
            }
            case WM_APP_UPDATE_GROUPS:
            {
                var completion = Interlocked.Exchange(ref _groupsUpdateCompletion, null);
                var groups = Interlocked.Exchange(ref _pendingGroups, null);
                if (completion is null || groups is null) return 0;
                try
                {
                    ReplaceDesktopGroups(groups);
                    completion.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                    _report($"Could not update desktop groups: {ex}.");
                }
                return 0;
            }
            case WM_APP_SET_SNAP_TO_GRID:
                _snapToGrid = wParam != 0;
                Interlocked.Exchange(ref _snapChangeCompletion, null)?.TrySetResult(true);
                return 0;
            case WM_APP_SET_LAYOUT_SETTINGS:
            {
                var completion = Interlocked.Exchange(ref _layoutSettingsCompletion, null);
                if (completion is null) return 0;
                try
                {
                    ApplyLayoutSettings(wParam.ToInt32(), lParam.ToInt32());
                    completion.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                    _report($"Could not apply icon layout settings: {ex}.");
                }
                return 0;
            }
            case WM_APP_REFRESH_DESKTOP_ITEMS:
            {
                var completion = Interlocked.Exchange(ref _surfaceRefreshCompletion, null);
                if (completion is null) return 0;
                try
                {
                    RefreshDesktopShellSnapshot();
                    completion.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                    _report($"Could not refresh Desktop Shell items: {ex}.");
                }
                return 0;
            }
            case WM_APP_SET_VISIBILITY:
            {
                var hidden = wParam != 0;
                var alpha = hidden ? (byte)1 : _overlayTheme.Opacity;
                var flags = hidden ? LWA_ALPHA : LWA_COLORKEY | LWA_ALPHA;
                if (_desktopIconBackgroundHwnd != 0
                    && !SetLayeredWindowAttributes(
                        _desktopIconBackgroundHwnd,
                        DesktopColorKey,
                        hidden ? (byte)0 : GetDesktopIconBackgroundLayerOpacity(),
                        LWA_COLORKEY | LWA_ALPHA))
                {
                    var error = Marshal.GetLastWin32Error();
                    Interlocked.Exchange(ref _visibilityChangeCompletion, null)?.TrySetException(
                        new InvalidOperationException($"Could not change desktop icon background visibility: {error}."));
                    _report($"Could not change desktop icon background visibility: {error}.");
                    return 0;
                }
                if (!SetLayeredWindowAttributes(hwnd, DesktopColorKey, alpha, flags))
                {
                    var error = Marshal.GetLastWin32Error();
                    if (_desktopIconBackgroundHwnd != 0)
                        SetLayeredWindowAttributes(
                            _desktopIconBackgroundHwnd,
                            DesktopColorKey,
                            _overlayHidden ? (byte)0 : GetDesktopIconBackgroundLayerOpacity(),
                            LWA_COLORKEY | LWA_ALPHA);
                    Interlocked.Exchange(ref _visibilityChangeCompletion, null)?.TrySetException(
                        new InvalidOperationException($"Could not change overlay visibility: {error}."));
                    _report($"Could not change overlay visibility: {error}.");
                    return 0;
                }

                _overlayHidden = hidden;
                if (hidden)
                {
                    _draggingSelection = false;
                    _marqueeSelecting = false;
                    _draggingGroup = false;
                    _resizingGroup = false;
                    _resizingGroupId = null;
                    ReleaseCapture();
                }
                InvalidateRect(hwnd, 0, true);
                _report(hidden
                    ? "Overlay hidden; desktop pointer input is blocked."
                    : "Overlay shown; desktop pointer input is enabled.");
                Interlocked.Exchange(ref _visibilityChangeCompletion, null)?.TrySetResult(true);
                return 0;
            }
            case WM_ERASEBKGND:
                return 1;
            case WM_PAINT:
                Paint(hwnd);
                return 0;
            case WM_DESTROY:
                if (_hwnd == hwnd)
                {
                    if (_desktopIconInputHwnd != 0)
                    {
                        var inputHwnd = _desktopIconInputHwnd;
                        if (!DestroyWindow(inputHwnd))
                            _report($"Could not destroy the desktop icon input layer: {Marshal.GetLastWin32Error()}.");
                    }
                    if (_desktopIconBackgroundHwnd != 0)
                    {
                        var backgroundHwnd = _desktopIconBackgroundHwnd;
                        if (!DestroyWindow(backgroundHwnd))
                            _report($"Could not destroy the desktop icon background layer: {Marshal.GetLastWin32Error()}.");
                    }
                    _hwnd = 0;
                    lock (RegistryLock) Instances.Remove(hwnd);
                    ReleaseSelectionIcons();
                    ReleasePendingDesktopItems();
                    ReleasePaintBuffer();
                    Interlocked.Exchange(ref _visibilityChangeCompletion, null)?.TrySetException(
                        new ObjectDisposedException(nameof(DesktopOverlayProbe)));
                    Interlocked.Exchange(ref _arrangeCompletion, null)?.TrySetException(
                        new ObjectDisposedException(nameof(DesktopOverlayProbe)));
                    Interlocked.Exchange(ref _snapChangeCompletion, null)?.TrySetException(
                        new ObjectDisposedException(nameof(DesktopOverlayProbe)));
                    Interlocked.Exchange(ref _layoutSettingsCompletion, null)?.TrySetException(
                        new ObjectDisposedException(nameof(DesktopOverlayProbe)));
                    Interlocked.Exchange(ref _groupsUpdateCompletion, null)?.TrySetException(
                        new ObjectDisposedException(nameof(DesktopOverlayProbe)));
                    _report("Desktop group overlay HWND destroyed and resources released.");
                    _stopped.TrySetResult();
                    PostQuitMessage(0);
                }
                return 0;
            case 0x0010:
                DestroyWindow(hwnd);
                return 0;
            case WM_LBUTTONDOWN:
            {
                var x = SignedLow(lParam);
                var y = SignedHigh(lParam);
                if (HitTestDesktopGroupResizeHandle(x, y, out var resizingGroup))
                {
                    _resizingGroupId = resizingGroup.Id;
                    _resizingGroup = true;
                    _resizeStartWidth = GetDesktopGroupWidth(resizingGroup);
                    _resizeStartHeight = GetDesktopGroupHeight(resizingGroup);
                    _resizeStartMouseX = x;
                    _resizeStartMouseY = y;
                    SetCapture(hwnd);
                }
                else if (HitTestDesktopGroupHeader(x, y, out var group))
                {
                    _movingGroupId = group.Id;
                    _draggingGroup = true;
                    _groupDragStartX = group.X!.Value;
                    _groupDragStartY = group.Y!.Value;
                    _dragOffsetX = x - group.X.Value;
                    _dragOffsetY = y - group.Y.Value;
                    SetCapture(hwnd);
                }
                else if (HitTestSelectionItem(x, y, out var index))
                {
                    var previousSelection = _selectedItems.ToArray();
                    UpdateSelection(index);
                    _draggingSelection = true;
                    _selectionDragX = x;
                    _selectionDragY = y;
                    _selectionDragOrigins.Clear();
                    foreach (var selected in _selectedItems)
                        _selectionDragOrigins[selected] = (_selectionItems[selected].X, _selectionItems[selected].Y);
                    SetCapture(hwnd);
                    InvalidateDesktopItems(hwnd, previousSelection);
                    InvalidateDesktopItems(hwnd, _selectedItems);
                }
                else if (InsideSurface(x, y))
                {
                    _marqueeSelecting = true;
                    _marqueeStartX = _marqueeEndX = x;
                    _marqueeStartY = _marqueeEndY = y;
                    var shift = (GetKeyState(0x10) & 0x8000) != 0;
                    var control = (GetKeyState(0x11) & 0x8000) != 0;
                    _marqueeSelectionMode = shift ? MarqueeSelectionMode.ExtendRange
                        : control ? MarqueeSelectionMode.Toggle
                        : MarqueeSelectionMode.Replace;
                    _marqueeInitialSelection.Clear();
                    _marqueeInitialSelection.UnionWith(_selectedItems);
                    if (_marqueeSelectionMode == MarqueeSelectionMode.Replace) _selectedItems.Clear();
                    SetCapture(hwnd);
                    InvalidateDesktopItems(hwnd, _marqueeInitialSelection);
                }
                return 0;
            }
            case WM_LBUTTONDBLCLK:
                if (HitTestSelectionItem(SignedLow(lParam), SignedHigh(lParam), out var doubleClickIndex))
                    LaunchPath(_selectionItems[doubleClickIndex].Path);
                return 0;
            case 0x020A:
            {
                var point = new POINT { X = SignedLow(lParam), Y = SignedHigh(lParam) };
                ScreenToClient(hwnd, ref point);
                var delta = SignedHigh(wParam);
                var group = _desktopGroups.LastOrDefault(candidate =>
                    point.X >= candidate.X && point.X <= candidate.X + GetDesktopGroupWidth(candidate)
                    && point.Y >= candidate.Y && point.Y <= candidate.Y + GetDesktopGroupHeight(candidate));
                if (group is not null)
                {
                    var groupBounds = GetDesktopGroupBounds(group);
                    var maxRows = GetMaximumGroupScrollRows(group);
                    var current = _groupScrollRows.TryGetValue(group.Id, out var saved) ? saved : 0;
                    _groupScrollRows[group.Id] = Math.Clamp(current - Math.Sign(delta), 0, maxRows);
                    ApplyGroupItemPositions(group);
                    InvalidateRect(hwnd, ref groupBounds, false);
                }
                else
                {
                    _desktopScrollRows = Math.Clamp(_desktopScrollRows - Math.Sign(delta), 0, GetMaximumDesktopScrollRows());
                    ApplyDesktopItemPositions();
                    var desktopArea = new RECT { Left = 0, Top = 0, Right = GetDesktopAreaWidth(), Bottom = _surfaceHeight };
                    InvalidateRect(hwnd, ref desktopArea, false);
                    InvalidateDesktopIconBackgroundLayer(ref desktopArea);
                }
                return 0;
            }
            case WM_MOUSEMOVE when _draggingSelection:
            {
                if ((wParam.ToInt64() & 1) == 0 && (GetKeyState(0x01) & 0x8000) == 0)
                {
                    FinishSelectionDrag();
                    return 0;
                }
                var dx = SignedLow(lParam) - _selectionDragX;
                var dy = SignedHigh(lParam) - _selectionDragY;
                if (_selectionDragOrigins.Count > 0)
                {
                    var minDx = _selectionDragOrigins.Values.Max(origin => -origin.X);
                    var maxDx = _selectionDragOrigins.Values.Min(origin => Math.Max(0, _windowWidth - 80) - origin.X);
                    var minDy = _selectionDragOrigins.Values.Max(origin => -origin.Y);
                    var maxDy = _selectionDragOrigins.Values.Min(origin => Math.Max(0, _windowHeight - ItemHeight) - origin.Y);
                    dx = Math.Clamp(dx, minDx, Math.Max(minDx, maxDx));
                    dy = Math.Clamp(dy, minDy, Math.Max(minDy, maxDy));
                }
                var invalidationBounds = default(RECT);
                var hasInvalidationBounds = false;
                foreach (var pair in _selectionDragOrigins)
                {
                    var item = _selectionItems[pair.Key];
                    AddBounds(ref invalidationBounds, ref hasInvalidationBounds, GetDesktopItemBounds(item));
                    item.X = pair.Value.X + dx;
                    item.Y = pair.Value.Y + dy;
                    AddBounds(ref invalidationBounds, ref hasInvalidationBounds, GetDesktopItemBounds(item));
                }
                InvalidateBounds(hwnd, invalidationBounds, hasInvalidationBounds);
                return 0;
            }
            case WM_MOUSEMOVE when _marqueeSelecting:
            {
                var previousMarquee = GetMarqueeBounds();
                _marqueeEndX = SignedLow(lParam);
                _marqueeEndY = SignedHigh(lParam);
                UpdateMarqueeSelection();
                var currentMarquee = GetMarqueeBounds();
                InvalidateRect(hwnd, ref previousMarquee, false);
                InvalidateRect(hwnd, ref currentMarquee, false);
                InvalidateDesktopItems(hwnd, _selectedItems);
                return 0;
            }
            case WM_MOUSEMOVE when _draggingGroup && _movingGroupId is not null:
            {
                if ((wParam.ToInt64() & 1) == 0 && (GetKeyState(0x01) & 0x8000) == 0)
                {
                    FinishGroupDrag();
                    return 0;
                }
                var moving = _desktopGroups.First(group => group.Id == _movingGroupId);
                var cursor = new POINT();
                if (GetCursorPos(out cursor) && ScreenToClient(_progman, ref cursor))
                {
                    var oldX = moving.X!.Value;
                    var oldY = moving.Y!.Value;
                    var oldGroupBounds = GetDesktopGroupBounds(moving);
                    var invalidationBounds = default(RECT);
                    var hasInvalidationBounds = false;
                    AddBounds(ref invalidationBounds, ref hasInvalidationBounds, oldGroupBounds);
                    var movingItems = _itemsByGroup[moving.Id];
                    foreach (var item in movingItems)
                        AddBounds(ref invalidationBounds, ref hasInvalidationBounds, GetDesktopItemBounds(item));
                    var nextX = Math.Clamp(cursor.X - _dragOffsetX, 0, Math.Max(0, _surfaceWidth - GetDesktopGroupWidth(moving)));
                    var nextY = Math.Clamp(cursor.Y - _dragOffsetY, 0,
                        Math.Max(0, _surfaceHeight - Math.Min(_surfaceHeight, GetDesktopGroupHeight(moving))));
                    moving.X = nextX;
                    moving.Y = nextY;
                    foreach (var item in movingItems)
                    {
                        item.X += nextX - oldX;
                        item.Y += nextY - oldY;
                        AddBounds(ref invalidationBounds, ref hasInvalidationBounds, GetDesktopItemBounds(item));
                    }
                    var newGroupBounds = GetDesktopGroupBounds(moving);
                    AddBounds(ref invalidationBounds, ref hasInvalidationBounds, newGroupBounds);
                    InvalidateBounds(hwnd, invalidationBounds, hasInvalidationBounds);
                }
                return 0;
            }
            case WM_MOUSEMOVE when _resizingGroup && _resizingGroupId is not null:
            {
                if ((wParam.ToInt64() & 1) == 0 && (GetKeyState(0x01) & 0x8000) == 0)
                {
                    FinishGroupResize();
                    return 0;
                }
                var resizing = _desktopGroupById[_resizingGroupId];
                var cursor = new POINT();
                if (GetCursorPos(out cursor) && ScreenToClient(_progman, ref cursor))
                {
                    var invalidationBounds = default(RECT);
                    var hasInvalidationBounds = false;
                    AddBounds(ref invalidationBounds, ref hasInvalidationBounds, GetDesktopGroupBounds(resizing));
                    var groupItems = _itemsByGroup[resizing.Id];
                    foreach (var item in groupItems)
                        AddBounds(ref invalidationBounds, ref hasInvalidationBounds, GetDesktopItemBounds(item));

                    var maxWidth = Math.Max(180, _surfaceWidth - resizing.X!.Value);
                    var maxHeight = Math.Max(128, _surfaceHeight - resizing.Y!.Value);
                    resizing.Width = Math.Clamp(_resizeStartWidth + cursor.X - _resizeStartMouseX, 180, maxWidth);
                    resizing.Height = Math.Clamp(_resizeStartHeight + cursor.Y - _resizeStartMouseY, 128, maxHeight);

                    var itemPositionChanges = new List<DesktopOverlayItemChange>();
                    foreach (var item in groupItems)
                    {
                        if (!resizing.ItemPositions.TryGetValue(item.Path, out var position)) continue;
                        var x = Math.Clamp(position.X, 8, GetDesktopGroupWidth(resizing) - ItemWidth);
                        if (x != position.X)
                        {
                            position = new DesktopOverlayItemPosition(x, position.Y);
                            resizing.ItemPositions[item.Path] = position;
                            itemPositionChanges.Add(new DesktopOverlayItemChange(item.Path, resizing.Id, position.X, position.Y));
                        }
                    }

                    var currentScroll = _groupScrollRows.TryGetValue(resizing.Id, out var scroll) ? scroll : 0;
                    _groupScrollRows[resizing.Id] = Math.Clamp(currentScroll, 0, GetMaximumGroupScrollRows(resizing));
                    ApplyGroupItemPositions(resizing);
                    AddBounds(ref invalidationBounds, ref hasInvalidationBounds, GetDesktopGroupBounds(resizing));
                    foreach (var item in groupItems)
                        AddBounds(ref invalidationBounds, ref hasInvalidationBounds, GetDesktopItemBounds(item));
                    InvalidateBounds(hwnd, invalidationBounds, hasInvalidationBounds);
                    if (itemPositionChanges.Count > 0) _itemChanged?.Invoke(itemPositionChanges);
                }
                return 0;
            }
            case WM_LBUTTONUP:
                if (_draggingSelection) FinishSelectionDrag();
                else if (_marqueeSelecting) FinishMarqueeSelection();
                else if (_resizingGroup) FinishGroupResize();
                else if (_draggingGroup) FinishGroupDrag();
                else ReleaseCapture();
                return 0;
            case 0x0205: // WM_RBUTTONUP
            {
                var x = SignedLow(lParam);
                var y = SignedHigh(lParam);
                var point = new POINT { X = x, Y = y };
                ClientToScreen(hwnd, ref point);
                HandleDesktopRightClick(hwnd, x, y, point.X, point.Y);
                InvalidateRect(hwnd, 0, true);
                return 0;
            }
            case 0x007B: // WM_CONTEXTMENU is handled by our themed menu; do not forward it to Explorer.
                return 0;
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void HandleDesktopRightClick(nint hwnd, int x, int y, int screenX, int screenY)
    {
        if (HitTestSelectionItem(x, y, out var itemIndex))
        {
            if (!_selectedItems.Contains(itemIndex))
            {
                _selectedItems.Clear();
                _selectedItems.Add(itemIndex);
                _selectionAnchor = itemIndex;
            }
            var selected = new[] { _selectionItems[itemIndex].ShellItem }
                .Concat(_selectedItems.Where(index => index != itemIndex).Order().Select(index => _selectionItems[index].ShellItem))
                .ToArray();
            ShellContextMenuInterop.Show(hwnd, selected, screenX, screenY, _report);
            return;
        }

        var group = _desktopGroups.LastOrDefault(candidate =>
            x >= candidate.X && x <= candidate.X + GetDesktopGroupWidth(candidate)
            && y >= candidate.Y && y <= candidate.Y + GetDesktopGroupHeight(candidate));
        _contextMenuRequested?.Invoke(new DesktopOverlayContextMenuRequest(group?.Id, screenX, screenY, _progman));
    }

    private bool HitTestDesktopGroupHeader(int x, int y, out DesktopOverlayGroup group)
    {
        group = _desktopGroups.LastOrDefault(candidate =>
            x >= candidate.X && x <= candidate.X + GetDesktopGroupWidth(candidate)
            && y >= candidate.Y && y <= candidate.Y + 38)!;
        return group is not null;
    }

    private bool HitTestDesktopGroupResizeHandle(int x, int y, out DesktopOverlayGroup group)
    {
        group = _desktopGroups.LastOrDefault(candidate =>
        {
            var width = GetDesktopGroupWidth(candidate);
            var height = GetDesktopGroupHeight(candidate);
            return x >= candidate.X + width - 18 && x < candidate.X + width
                && y >= candidate.Y + height - 18 && y < candidate.Y + height;
        })!;
        return group is not null;
    }

    private bool HitTestSelectionItem(int x, int y, out int index)
    {
        for (var i = _selectionItems.Count - 1; i >= 0; i--)
        {
            var item = _selectionItems[i];
            if (_desktopGroupsMode && !IsDesktopHostItemVisible(item)
                && !(_draggingSelection && _selectedItems.Contains(i))) continue;
            if (x >= item.X - 8 && x <= item.X + ItemWidth && y >= item.Y - 8 && y <= item.Y + ItemHeight) { index = i; return true; }
        }
        index = -1; return false;
    }

    private void UpdateSelection(int index)
    {
        var ctrl = (GetKeyState(0x11) & 0x8000) != 0;
        var shift = (GetKeyState(0x10) & 0x8000) != 0;
        if (shift && _selectionAnchor >= 0 && SameSelectionWorld(_selectionItems[_selectionAnchor], _selectionItems[index]))
        {
            if (!ctrl) _selectedItems.Clear();
            var anchor = _selectionItems[_selectionAnchor];
            var ordered = GetItemsInVisualOrder(anchor.GroupId, anchor.InGroup);
            var anchorPosition = ordered.IndexOf(_selectionAnchor);
            var targetPosition = ordered.IndexOf(index);
            if (anchorPosition >= 0 && targetPosition >= 0)
            {
                for (var position = Math.Min(anchorPosition, targetPosition); position <= Math.Max(anchorPosition, targetPosition); position++)
                    _selectedItems.Add(ordered[position]);
            }
        }
        else if (ctrl)
        {
            if (!_selectedItems.Add(index)) _selectedItems.Remove(index);
            _selectionAnchor = index;
        }
        else if (shift && _selectionAnchor >= 0)
        {
            _selectedItems.Clear(); _selectedItems.Add(index); _selectionAnchor = index;
        }
        else if (!_selectedItems.Contains(index))
        {
            _selectedItems.Clear(); _selectedItems.Add(index); _selectionAnchor = index;
        }
        _report($"Selection changed: count={_selectedItems.Count}, indices={string.Join(",", _selectedItems.Order())}, modifiers={(ctrl ? "Ctrl " : "")}{(shift ? "Shift" : "")}");
    }

    private bool SameSelectionWorld(SelectionProbeItem left, SelectionProbeItem right) => _desktopGroupsMode
        ? string.Equals(left.GroupId, right.GroupId, StringComparison.Ordinal)
        : left.InGroup == right.InGroup;

    private List<int> GetItemsInVisualOrder(string? groupId, bool inGroup) => Enumerable.Range(0, _selectionItems.Count)
        .Where(i => _desktopGroupsMode
            ? string.Equals(_selectionItems[i].GroupId, groupId, StringComparison.Ordinal)
            : _selectionItems[i].InGroup == inGroup)
        .OrderBy(i => _selectionItems[i].Y)
        .ThenBy(i => _selectionItems[i].X)
        .ThenBy(i => i)
        .ToList();

    private void UpdateMarqueeSelection()
    {
        var left = Math.Min(_marqueeStartX, _marqueeEndX);
        var right = Math.Max(_marqueeStartX, _marqueeEndX);
        var top = Math.Min(_marqueeStartY, _marqueeEndY);
        var bottom = Math.Max(_marqueeStartY, _marqueeEndY);
        var enclosedItems = new HashSet<int>();

        for (var i = 0; i < _selectionItems.Count; i++)
        {
            var item = _selectionItems[i];
            if (_desktopGroupsMode && _selectionAnchor >= 0 && _selectionAnchor < _selectionItems.Count
                && !string.Equals(_selectionItems[_selectionAnchor].GroupId, item.GroupId, StringComparison.Ordinal)) continue;
            var iconCenterX = item.X + ItemWidth / 2;
            var iconCenterY = item.Y + _iconSize / 2;
            if (iconCenterX >= left && iconCenterX <= right && iconCenterY >= top && iconCenterY <= bottom)
            {
                enclosedItems.Add(i);
            }
        }

        _selectedItems.Clear();
        if (_marqueeSelectionMode == MarqueeSelectionMode.Toggle)
        {
            _selectedItems.UnionWith(_marqueeInitialSelection);
            foreach (var index in enclosedItems)
            {
                if (!_selectedItems.Add(index)) _selectedItems.Remove(index);
            }
            return;
        }

        if (_marqueeSelectionMode == MarqueeSelectionMode.ExtendRange)
        {
            _selectedItems.UnionWith(_marqueeInitialSelection);
        }
        _selectedItems.UnionWith(enclosedItems);
        if (_marqueeSelectionMode != MarqueeSelectionMode.ExtendRange
            || _selectionAnchor < 0
            || _selectionAnchor >= _selectionItems.Count)
        {
            return;
        }

        var anchor = _selectionItems[_selectionAnchor];
        var anchorGroup = anchor.InGroup;
        var orderedItems = GetItemsInVisualOrder(anchor.GroupId, anchorGroup);
        var anchorPosition = orderedItems.IndexOf(_selectionAnchor);
        var targetPositions = enclosedItems
            .Select(i => orderedItems.IndexOf(i))
            .Where(position => position >= 0)
            .ToArray();

        if (anchorPosition < 0 || targetPositions.Length == 0) return;

        var firstPosition = Math.Min(anchorPosition, targetPositions.Min());
        var lastPosition = Math.Max(anchorPosition, targetPositions.Max());
        for (var position = firstPosition; position <= lastPosition; position++)
        {
            _selectedItems.Add(orderedItems[position]);
        }
    }

    private void FinishMarqueeSelection()
    {
        var marqueeBounds = GetMarqueeBounds();
        _marqueeSelecting = false;
        ReleaseCapture();
        if (_marqueeSelectionMode == MarqueeSelectionMode.Replace || _selectionAnchor < 0)
        {
            _selectionAnchor = _selectedItems.Count == 0
                ? -1
                : _selectedItems
                    .OrderBy(i =>
                    {
                        var deltaX = _selectionItems[i].X + ItemWidth / 2 - _marqueeStartX;
                        var deltaY = _selectionItems[i].Y + _iconSize / 2 - _marqueeStartY;
                        return (long)deltaX * deltaX + (long)deltaY * deltaY;
                    })
                    .First();
        }

        var mode = _marqueeSelectionMode;
        _marqueeInitialSelection.Clear();
        _report($"Marquee selection completed: mode={mode}, selected={_selectedItems.Count}.");
        InvalidateRect(_hwnd, ref marqueeBounds, false);
    }

    private void FinishSelectionDrag()
    {
        _draggingSelection = false;
        ReleaseCapture();
        if (_desktopGroupsMode)
        {
            List<DesktopOverlayItemChange>? changes = null;
            var affectedGroups = new HashSet<string>(StringComparer.Ordinal);
            var capturedGroups = new HashSet<string>(StringComparer.Ordinal);
            var invalidationBounds = default(RECT);
            var hasInvalidationBounds = false;
            foreach (var index in _selectedItems)
            {
                var item = _selectionItems[index];
                AddBounds(ref invalidationBounds, ref hasInvalidationBounds, GetDesktopItemBounds(item));
                var centerX = item.X + ItemWidth / 2;
                var centerY = item.Y + ItemHeight / 2;
                var targetGroup = _desktopGroups.LastOrDefault(group =>
                    centerX >= group.X && centerX <= group.X + GetDesktopGroupWidth(group)
                    && centerY >= group.Y + 38 && centerY <= group.Y + GetDesktopGroupHeight(group));
                var nextGroupId = targetGroup?.Id;
                var previousGroupId = item.GroupId;
                var positionChanged = _selectionDragOrigins.TryGetValue(index, out var origin)
                    && (item.X != origin.X || item.Y != origin.Y);
                var membershipChanged = !string.Equals(previousGroupId, nextGroupId, StringComparison.Ordinal);
                if (!membershipChanged && !positionChanged) continue;

                var previousGroup = previousGroupId is null ? null : _desktopGroupById[previousGroupId];
                if (membershipChanged || positionChanged)
                {
                    if (previousGroup is not null) CaptureGroupLayout(previousGroup);
                    if (targetGroup is not null) CaptureGroupLayout(targetGroup);
                }

                if (membershipChanged)
                {
                    if (previousGroup is not null)
                    {
                        affectedGroups.Add(previousGroupId!);
                        _groupItemCounts[previousGroupId!]--;
                        _itemsByGroup[previousGroupId!].Remove(item);
                        previousGroup.ItemPositions.Remove(item.Path);
                        _groupIdByPath.Remove(item.Path);
                    }
                    if (targetGroup is not null)
                    {
                        affectedGroups.Add(nextGroupId!);
                        _groupItemCounts[nextGroupId!]++;
                        _itemsByGroup[nextGroupId!].Add(item);
                        _groupIdByPath[item.Path] = nextGroupId!;
                    }
                    item.GroupId = nextGroupId;
                    item.InGroup = targetGroup is not null;
                }

                if (targetGroup is not null)
                {
                    if (positionChanged || membershipChanged)
                    {
                        affectedGroups.Add(targetGroup.Id);
                        ClampItemToGroup(item, targetGroup);
                        var scrollOffset = GetGroupScrollOffset(targetGroup);
                        var position = _snapToGrid
                            ? SnapGroupItemPosition(
                                targetGroup,
                                item.X - targetGroup.X!.Value,
                                item.Y - targetGroup.Y!.Value + scrollOffset)
                            : new DesktopOverlayItemPosition(
                                item.X - targetGroup.X!.Value,
                                item.Y - targetGroup.Y!.Value + scrollOffset);
                        item.X = targetGroup.X!.Value + position.X;
                        item.Y = targetGroup.Y!.Value + position.Y - scrollOffset;
                        targetGroup.ItemPositions[item.Path] = position;
                        (changes ??= []).Add(new DesktopOverlayItemChange(item.Path, targetGroup.Id, position.X, position.Y));
                    }
                }
                else
                {
                    var scrollOffset = GetDesktopScrollOffset();
                    var position = _snapToGrid
                        ? SnapDesktopItemPosition(item.X, item.Y + scrollOffset)
                        : new DesktopOverlayItemPosition(item.X, item.Y + scrollOffset);
                    item.X = position.X;
                    item.Y = position.Y - scrollOffset;
                    _desktopItemPositions[item.Path] = position;
                    (changes ??= []).Add(new DesktopOverlayItemChange(item.Path, null, position.X, position.Y));
                }
            }
            if (changes is not null)
            {
                foreach (var groupId in affectedGroups)
                {
                    var group = _desktopGroupById[groupId];
                    AddBounds(ref invalidationBounds, ref hasInvalidationBounds, GetDesktopGroupBounds(group));
                    foreach (var item in _itemsByGroup[groupId])
                        AddBounds(ref invalidationBounds, ref hasInvalidationBounds, GetDesktopItemBounds(item));
                }
                foreach (var index in _selectedItems)
                    AddBounds(ref invalidationBounds, ref hasInvalidationBounds, GetDesktopItemBounds(_selectionItems[index]));
                _itemChanged?.Invoke(changes);
            }
            _report($"Desktop group drop completed: selected={_selectedItems.Count}, membershipsChanged={changes?.Count ?? 0}.");
            InvalidateBounds(_hwnd, invalidationBounds, hasInvalidationBounds);
            RefreshDesktopComposition();
            return;

            void CaptureGroupLayout(DesktopOverlayGroup group)
            {
                if (!capturedGroups.Add(group.Id)) return;
                AddBounds(ref invalidationBounds, ref hasInvalidationBounds, GetDesktopGroupBounds(group));
                foreach (var groupItem in _itemsByGroup[group.Id])
                    AddBounds(ref invalidationBounds, ref hasInvalidationBounds, GetDesktopItemBounds(groupItem));
            }
        }

        var stateChanged = false;
        foreach (var index in _selectedItems)
        {
            var item = _selectionItems[index];
            if (_selectionDragOrigins.TryGetValue(index, out var origin) && (item.X != origin.X || item.Y != origin.Y))
            {
                stateChanged = true;
            }

            var centerX = item.X + ItemWidth / 2; var centerY = item.Y + ItemHeight / 2;
            var inGroup = centerX >= _groupX && centerX <= _groupX + 284 && centerY >= _groupY + 36 && centerY <= _groupY + 274;
            stateChanged |= item.InGroup != inGroup;
            item.InGroup = inGroup;
        }
        var ownership = string.Join(", ", _selectedItems.Order().Select(i => $"{_selectionItems[i].Name}:{(_selectionItems[i].InGroup ? "Group" : "Desktop")}"));
        _report($"Selection drag/drop completed: selected={_selectedItems.Count}; ownership={ownership}; stateChanged={stateChanged}.");
        InvalidateRect(_hwnd, 0, true);
        RefreshDesktopComposition();
    }

    private void LaunchPath(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); _report($"Shell launch requested: '{path}'."); }
        catch (Exception ex) { _report($"Shell launch failed: '{path}': {ex}"); }
    }

    private void ReleaseSelectionIcons()
    {
        foreach (var item in _selectionItems)
        {
            if (item.Icon != 0) DesktopShellNamespace.DestroyIcon(item.Icon);
            item.ShellItem.Dispose();
        }
        _selectionItems.Clear();
    }

    private bool HitTestItem(int x, int y) => x >= _itemX - 12 && x <= _itemX + 82 && y >= _itemY - 10 && y <= _itemY + 98;

    private bool HitTestGroupHeader(int x, int y) => x >= _groupX && x <= _groupX + 284 && y >= _groupY && y <= _groupY + 36;

    private void FinishGroupDrag()
    {
        _draggingGroup = false;
        ReleaseCapture();
        if (_desktopGroupsMode && _movingGroupId is not null)
        {
            var group = _desktopGroups.FirstOrDefault(candidate => candidate.Id == _movingGroupId);
            if (group?.X is int x && group.Y is int y)
            {
                var moved = _groupDragStartX != x || _groupDragStartY != y;
                if (moved && _snapToGrid)
                {
                    var rawX = x;
                    var rawY = y;
                    var snappedX = SnapCoordinateWithinBounds(
                        x, DesktopGridOriginX, _surfaceWidth - GetDesktopGroupWidth(group));
                    var snappedY = SnapCoordinateWithinBounds(
                        y, DesktopGridOriginY, _surfaceHeight - GetDesktopGroupHeight(group));
                    var deltaX = snappedX - rawX;
                    var deltaY = snappedY - rawY;
                    if (deltaX != 0 || deltaY != 0)
                    {
                        var invalidationBounds = default(RECT);
                        var hasInvalidationBounds = false;
                        AddBounds(ref invalidationBounds, ref hasInvalidationBounds, GetDesktopGroupBounds(group));
                        foreach (var item in _itemsByGroup[group.Id])
                        {
                            AddBounds(ref invalidationBounds, ref hasInvalidationBounds, GetDesktopItemBounds(item));
                            item.X += deltaX;
                            item.Y += deltaY;
                            AddBounds(ref invalidationBounds, ref hasInvalidationBounds, GetDesktopItemBounds(item));
                        }
                        group.X = snappedX;
                        group.Y = snappedY;
                        AddBounds(ref invalidationBounds, ref hasInvalidationBounds, GetDesktopGroupBounds(group));
                        InvalidateBounds(_hwnd, invalidationBounds, hasInvalidationBounds);
                    }
                }

                if (group.X != _groupDragStartX || group.Y != _groupDragStartY)
                {
                    _groupPositionChanged?.Invoke(group.Id, group.X!.Value, group.Y!.Value);
                    _report($"Desktop group moved: id={group.Id}, position=({group.X},{group.Y}), snapped={_snapToGrid}.");
                }
            }
            _movingGroupId = null;
            RefreshDesktopComposition();
            return;
        }
        if (_groupDragStartX != _groupX || _groupDragStartY != _groupY)
        {
            if (_selectionProbe)
            {
                var groupedItems = _selectionItems.Count(item => item.InGroup);
                _report($"Test Group moved: from=({_groupDragStartX},{_groupDragStartY}), to=({_groupX},{_groupY}), groupedItemsMoved={groupedItems}.");
            }
            else
            {
                _report($"Test Group moved: from=({_groupDragStartX},{_groupDragStartY}), to=({_groupX},{_groupY}), groupedIconMoved={_itemInGroup}.");
            }
        }
        InvalidateRect(_hwnd, 0, true);
    }

    private void FinishGroupResize()
    {
        _resizingGroup = false;
        ReleaseCapture();
        if (_resizingGroupId is not null && _desktopGroupById.TryGetValue(_resizingGroupId, out var group)
            && (GetDesktopGroupWidth(group) != _resizeStartWidth || GetDesktopGroupHeight(group) != _resizeStartHeight))
        {
            _groupSizeChanged?.Invoke(group.Id, GetDesktopGroupWidth(group), GetDesktopGroupHeight(group));
            _report($"Desktop group resized: id={group.Id}, size=({GetDesktopGroupWidth(group)},{GetDesktopGroupHeight(group)}).");
        }
        _resizingGroupId = null;
    }

    private void FinishItemDrag()
    {
        _draggingItem = false;
        ReleaseCapture();
        var centerX = _itemX + 35;
        var centerY = _itemY + 40;
        var inside = centerX >= _groupX && centerX <= _groupX + 284 && centerY >= _groupY && centerY <= _groupY + 274;
        var membershipChanged = inside != _itemInGroup;
        var positionChanged = _dragStartX != _itemX || _dragStartY != _itemY;
        if (membershipChanged || positionChanged)
        {
            _itemInGroup = inside;
            _report($"Desktop icon dropped: name='{_itemName}', path='{_itemPath}', group='{(_itemInGroup ? "Test Group" : "Desktop")}', icon position=({_itemX},{_itemY}), membershipChanged={membershipChanged}.");
        }
        InvalidateRect(_hwnd, 0, true);
    }

    private void LaunchProbeItem()
    {
        try
        {
            Process.Start(new ProcessStartInfo(_itemPath!) { UseShellExecute = true });
            _report($"Desktop icon double-click launched Shell item: name='{_itemName}', path='{_itemPath}'.");
        }
        catch (Exception ex) { _report($"Desktop icon launch failed: path='{_itemPath}', error={ex}"); }
    }

    private sealed class SelectionProbeItem(DesktopShellItem shellItem, nint icon, int x, int y)
    {
        public DesktopShellItem ShellItem { get; } = shellItem;
        public string Path => ShellItem.Path;
        public string Name => ShellItem.Name;
        public nint Icon { get; } = icon;
        public int X { get; set; } = x;
        public int Y { get; set; } = y;
        public string? GroupId { get; set; }
        public bool InGroup { get; set; }
    }

    private void Paint(nint hwnd)
    {
        var hdc = BeginPaint(hwnd, out var ps);
        if (_interactive)
        {
            // Color-key child windows must paint their transparent key pixels
            // into their own update DC. A shared compatible bitmap between the
            // visual and icon-background HWNDs can retain stale pixels during
            // partial drag invalidations.
            PaintInteractive(hdc, ps.rcPaint);
            EndPaint(hwnd, ref ps);
            return;
        }
        var panel = new RECT { Left = 0, Top = 0, Right = 360, Bottom = 138 };
        var panelBrush = CreateSolidBrush(0x00352B22); // RGB(34,43,53)
        FillRect(hdc, ref panel, panelBrush); DeleteObject(panelBrush);
        var header = new RECT { Left = 0, Top = 0, Right = 360, Bottom = 34 };
        var headerBrush = CreateSolidBrush(0x006B5135); // RGB(53,81,107)
        FillRect(hdc, ref header, headerBrush); DeleteObject(headerBrush);
        SetBkMode(hdc, 1);
        SetTextColor(hdc, 0x00FFFFFF);
        Draw(hdc, "Desktop icon overlay probe", 12, 8, 348, 29);
        SetTextColor(hdc, 0x00E6E6E6);
        Draw(hdc, "Icons outside this panel remain available.", 14, 45, 345, 66);
        Draw(hdc, "Drag this header; click the test button.", 14, 65, 345, 84);
        var button = new RECT { Left = 18, Top = 90, Right = 154, Bottom = 122 };
        var buttonBrush = CreateSolidBrush(0x00905D2F);
        FillRect(hdc, ref button, buttonBrush); DeleteObject(buttonBrush);
        SetTextColor(hdc, 0x00FFFFFF);
        Draw(hdc, $"Click test ({_clickCount})", button.Left + 8, button.Top + 8, button.Right - 5, button.Bottom - 4);
        SetTextColor(hdc, 0x00C8D7E7);
        Draw(hdc, "Remove from host to restore.", 165, 99, 350, 122);
        EndPaint(hwnd, ref ps);
    }

    private void PaintDesktopIconBackgroundLayer(nint hwnd)
    {
        var hdc = BeginPaint(hwnd, out var ps);
        PaintDesktopIconBackgrounds(hdc, ps.rcPaint);
        EndPaint(hwnd, ref ps);
    }

    private bool EnsurePaintBuffer(nint referenceDc)
    {
        if (_paintBufferDc != 0) return true;
        if (_paintBufferUnavailable) return false;

        var bufferDc = CreateCompatibleDC(referenceDc);
        if (bufferDc == 0)
        {
            _paintBufferUnavailable = true;
            _report($"Could not create the desktop group paint buffer DC: {Marshal.GetLastWin32Error()}.");
            return false;
        }

        var bitmap = CreateCompatibleBitmap(referenceDc, _windowWidth, _windowHeight);
        if (bitmap == 0)
        {
            DeleteDC(bufferDc);
            _paintBufferUnavailable = true;
            _report($"Could not create the desktop group paint buffer bitmap: {Marshal.GetLastWin32Error()}.");
            return false;
        }

        var originalBitmap = SelectObject(bufferDc, bitmap);
        if (originalBitmap == 0 || originalBitmap == new nint(-1))
        {
            DeleteObject(bitmap);
            DeleteDC(bufferDc);
            _paintBufferUnavailable = true;
            _report($"Could not select the desktop group paint buffer bitmap: {Marshal.GetLastWin32Error()}.");
            return false;
        }

        _paintBufferDc = bufferDc;
        _paintBufferBitmap = bitmap;
        _paintBufferOriginalBitmap = originalBitmap;
        return true;
    }

    private void ReleasePaintBuffer()
    {
        if (_paintBufferDc != 0 && _paintBufferOriginalBitmap != 0)
            SelectObject(_paintBufferDc, _paintBufferOriginalBitmap);
        if (_paintBufferBitmap != 0) DeleteObject(_paintBufferBitmap);
        if (_paintBufferDc != 0) DeleteDC(_paintBufferDc);
        _paintBufferDc = 0;
        _paintBufferBitmap = 0;
        _paintBufferOriginalBitmap = 0;
    }

    private void PaintInteractive(nint hdc, RECT paintArea)
    {
        if (_desktopGroupsMode) { PaintDesktopGroups(hdc, paintArea); return; }
        if (_selectionProbe) { PaintSelectionProbe(hdc); return; }
        var area = new RECT { Left = 0, Top = 0, Right = _windowWidth, Bottom = _windowHeight };
        var background = CreateSolidBrush(0x00212620);
        FillRect(hdc, ref area, background); DeleteObject(background);
        SetBkMode(hdc, 1);
        SetTextColor(hdc, 0x00FFFFFF);
        Draw(hdc, "Desktop icon group integration probe", 16, 10, _windowWidth - 12, 32);
        SetTextColor(hdc, 0x00D9E1EA);
        Draw(hdc, "Drag icon into/out of Test Group; double-click to launch.", 16, 34, _windowWidth - 12, 52);
        Draw(hdc, "Drag Test Group header to move the group.", 16, 54, _windowWidth - 12, 72);

        var group = new RECT { Left = _groupX, Top = _groupY, Right = _groupX + 284, Bottom = _groupY + 274 };
        var groupBrush = CreateSolidBrush(0x00342B20);
        FillRect(hdc, ref group, groupBrush); DeleteObject(groupBrush);
        var groupHeader = new RECT { Left = _groupX, Top = _groupY, Right = _groupX + 284, Bottom = _groupY + 36 };
        var headerBrush = CreateSolidBrush(0x005B4934);
        FillRect(hdc, ref groupHeader, headerBrush); DeleteObject(headerBrush);
        SetTextColor(hdc, 0x00FFFFFF);
        Draw(hdc, "Test Group (drag header to move)", _groupX + 14, _groupY + 10, _groupX + 274, _groupY + 30);

        var iconRect = new RECT { Left = _itemX - 8, Top = _itemY - 8, Right = _itemX + 82, Bottom = _itemY + 98 };
        var iconBrush = CreateSolidBrush(0x00382D24);
        FillRect(hdc, ref iconRect, iconBrush); DeleteObject(iconBrush);
        if (_itemIcon != 0) DrawIconEx(hdc, _itemX + 10, _itemY, _itemIcon, 48, 48, 0, 0, 0x0003);
        SetTextColor(hdc, 0x00FFFFFF);
        Draw(hdc, _itemName, _itemX - 4, _itemY + 53, _itemX + 88, _itemY + 89);
        SetTextColor(hdc, 0x00C8D7E7);
        Draw(hdc, _itemInGroup ? "Current owner: Test Group" : "Current owner: Desktop", 16, _windowHeight - 28, _windowWidth - 10, _windowHeight - 8);
    }

    private void PaintDesktopGroups(nint hdc, RECT paintArea)
    {
        var area = new RECT { Left = 0, Top = 0, Right = _windowWidth, Bottom = _windowHeight };
        if (_overlayHidden)
        {
            var hiddenBrush = CreateSolidBrush(0x000000);
            FillRect(hdc, ref area, hiddenBrush);
            DeleteObject(hiddenBrush);
            return;
        }
        var transparentBackground = CreateSolidBrush(DesktopColorKey);
        var surfaceBrush = CreateSolidBrush(_overlayTheme.SurfaceColor);
        var elevatedBrush = CreateSolidBrush(_overlayTheme.ElevatedSurfaceColor);
        var groupIconBackgroundBrush = CreateSolidBrush(BlendColor(
            _overlayTheme.IconBackgroundColor,
            _overlayTheme.SurfaceColor,
            _overlayTheme.IconBackgroundOpacity));
        var accentBrush = CreateSolidBrush(_overlayTheme.AccentColor);
        var shadowBrush = _overlayTheme.UseShadow ? CreateSolidBrush(0) : 0;
        var itemShadowStrength = (byte)Math.Round(40 * (_overlayTheme.IconBackgroundOpacity / 255d));
        var itemShadowBrush = _overlayTheme.UseShadow && itemShadowStrength > 0
            ? CreateSolidBrush(BlendColor(0, _overlayTheme.SurfaceColor, itemShadowStrength))
            : 0;
        FillRect(hdc, ref area, transparentBackground);
        DeleteObject(transparentBackground);
        SetBkMode(hdc, 1);

        foreach (var group in _desktopGroups)
        {
            var x = group.X!.Value;
            var y = group.Y!.Value;
            var width = GetDesktopGroupWidth(group);
            var height = GetDesktopGroupHeight(group);
            var panel = new RECT { Left = x, Top = y, Right = x + width, Bottom = y + height };
            var header = new RECT { Left = x, Top = y, Right = x + width, Bottom = y + 38 };
            var shadow = new RECT
            {
                Left = x + ShadowOffsetX,
                Top = y + ShadowOffsetY,
                Right = x + width + ShadowOffsetX,
                Bottom = y + height + ShadowOffsetY
            };
            if (!Intersects(panel, paintArea) && (shadowBrush == 0 || !Intersects(shadow, paintArea))) continue;
            if (shadowBrush != 0)
            {
                FillRoundedRectangle(hdc, shadow, shadowBrush);
            }
            FillRoundedRectangle(hdc, panel, surfaceBrush);
            FillRoundedRectangle(hdc, header, elevatedBrush);
            SetTextColor(hdc, unchecked((uint)_overlayTheme.TextColor));
            Draw(hdc, $"{group.Name} ({_groupItemCounts[group.Id]})",
                x + 12, y + 9, x + width - 12, y + 31);
            var resizeGrip = new RECT
            {
                Left = x + width - 12,
                Top = y + height - 12,
                Right = x + width - 4,
                Bottom = y + height - 4
            };
            FillRect(hdc, ref resizeGrip, accentBrush);
        }

        for (var index = 0; index < _selectionItems.Count; index++)
        {
            var item = _selectionItems[index];
            if (!IsDesktopHostItemVisible(item)
                && !(_draggingSelection && _selectedItems.Contains(index))) continue;
            var itemRect = new RECT { Left = item.X - 5, Top = item.Y - 4, Right = item.X + ItemWidth, Bottom = item.Y + ItemHeight };
            var itemShadow = new RECT
            {
                Left = itemRect.Left + ShadowOffsetX,
                Top = itemRect.Top + ShadowOffsetY,
                Right = itemRect.Right + ShadowOffsetX,
                Bottom = itemRect.Bottom + ShadowOffsetY
            };
            var itemIntersectsPaintArea = Intersects(itemRect, paintArea);
            if (!itemIntersectsPaintArea
                && (item.GroupId is null || itemShadowBrush == 0 || !Intersects(itemShadow, paintArea))) continue;
            if (item.GroupId is not null && itemShadowBrush != 0 && Intersects(itemShadow, paintArea))
                FillRoundedRectangle(hdc, itemShadow, itemShadowBrush);
            if (!itemIntersectsPaintArea) continue;
            if (item.GroupId is not null) FillRoundedRectangle(hdc, itemRect, groupIconBackgroundBrush);
            if (_selectedItems.Contains(index)) FrameRect(hdc, ref itemRect, accentBrush);
            if (item.Icon != 0) DrawIconEx(hdc, item.X + (ItemWidth - _iconSize) / 2, item.Y, item.Icon, _iconSize, _iconSize, 0, 0, 0x0003);
            SetTextColor(hdc, unchecked((uint)_overlayTheme.TextColor));
            var labelLeft = item.X + (ItemWidth - ItemLabelWidth) / 2;
            Draw(hdc, item.Name, labelLeft, item.Y + _iconSize + 2, labelLeft + ItemLabelWidth, item.Y + ItemHeight);
        }

        if (_marqueeSelecting)
        {
            var marquee = new RECT
            {
                Left = Math.Min(_marqueeStartX, _marqueeEndX),
                Top = Math.Min(_marqueeStartY, _marqueeEndY),
                Right = Math.Max(_marqueeStartX, _marqueeEndX),
                Bottom = Math.Max(_marqueeStartY, _marqueeEndY)
            };
            if (Intersects(marquee, paintArea)) FrameRect(hdc, ref marquee, accentBrush);
        }
        DeleteObject(surfaceBrush);
        DeleteObject(elevatedBrush);
        DeleteObject(groupIconBackgroundBrush);
        DeleteObject(accentBrush);
        if (shadowBrush != 0) DeleteObject(shadowBrush);
        if (itemShadowBrush != 0) DeleteObject(itemShadowBrush);
    }

    private void PaintDesktopIconBackgrounds(nint hdc, RECT paintArea)
    {
        var area = new RECT { Left = 0, Top = 0, Right = _windowWidth, Bottom = _windowHeight };
        var transparentBrush = CreateSolidBrush(DesktopColorKey);
        FillRect(hdc, ref area, transparentBrush);
        DeleteObject(transparentBrush);
        if (_overlayHidden) return;

        var iconBackgroundBrush = CreateSolidBrush(_overlayTheme.IconBackgroundColor);
        var shadowBrush = _overlayTheme.UseShadow ? CreateSolidBrush(0) : 0;
        for (var index = 0; index < _selectionItems.Count; index++)
        {
            var item = _selectionItems[index];
            if (item.GroupId is not null
                || !IsDesktopHostItemVisible(item)
                && !(_draggingSelection && _selectedItems.Contains(index))) continue;
            var itemRect = new RECT { Left = item.X - 5, Top = item.Y - 4, Right = item.X + ItemWidth, Bottom = item.Y + ItemHeight };
            var itemShadow = new RECT
            {
                Left = itemRect.Left + ShadowOffsetX,
                Top = itemRect.Top + ShadowOffsetY,
                Right = itemRect.Right + ShadowOffsetX,
                Bottom = itemRect.Bottom + ShadowOffsetY
            };
            if (shadowBrush != 0 && Intersects(itemShadow, paintArea))
                FillRoundedRectangle(hdc, itemShadow, shadowBrush);
            if (Intersects(itemRect, paintArea)) FillRoundedRectangle(hdc, itemRect, iconBackgroundBrush);
        }
        DeleteObject(iconBackgroundBrush);
        if (shadowBrush != 0) DeleteObject(shadowBrush);
    }

    private byte GetDesktopIconBackgroundLayerOpacity() =>
        (byte)Math.Round(_overlayTheme.IconBackgroundOpacity * (_overlayTheme.Opacity / 255d));

    private static int BlendColor(int foreground, int background, byte foregroundOpacity)
    {
        var backgroundOpacity = byte.MaxValue - foregroundOpacity;
        var red = ((foreground & 0xFF) * foregroundOpacity + (background & 0xFF) * backgroundOpacity + 127) / 255;
        var green = (((foreground >> 8) & 0xFF) * foregroundOpacity + ((background >> 8) & 0xFF) * backgroundOpacity + 127) / 255;
        var blue = (((foreground >> 16) & 0xFF) * foregroundOpacity + ((background >> 16) & 0xFF) * backgroundOpacity + 127) / 255;
        return red | (green << 8) | (blue << 16);
    }

    private void FillRoundedRectangle(nint hdc, RECT rectangle, nint brush)
    {
        var radius = Math.Max(0, _overlayTheme.CornerRadius);
        var region = CreateRoundRectRgn(rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom, radius * 2, radius * 2);
        if (region != 0)
        {
            FillRgn(hdc, region, brush);
            DeleteObject(region);
        }
        else
        {
            FillRect(hdc, ref rectangle, brush);
        }
    }

    private static bool Intersects(RECT left, RECT right) =>
        left.Left < right.Right && left.Right > right.Left
        && left.Top < right.Bottom && left.Bottom > right.Top;

    private RECT GetDesktopItemBounds(SelectionProbeItem item) =>
        new()
        {
            // DrawText can wrap labels into multiple lines and its glyph
            // rasterization extends beyond the nominal icon cell. Include a
            // generous gutter so old label pixels are also invalidated when
            // the icon moves.
            Left = item.X - 16,
            Top = item.Y - 12,
            Right = item.X + ItemWidth + ShadowOffsetX + 16,
            Bottom = item.Y + ItemHeight + ShadowOffsetY + 24
        };

    private void InvalidateDesktopItems(nint hwnd, IEnumerable<int> indices)
    {
        var bounds = default(RECT);
        var hasBounds = false;
        foreach (var index in indices)
            if (index >= 0 && index < _selectionItems.Count)
                AddBounds(ref bounds, ref hasBounds, GetDesktopItemBounds(_selectionItems[index]));
        InvalidateBounds(hwnd, bounds, hasBounds);
    }

    private static void AddBounds(ref RECT aggregate, ref bool hasAggregate, RECT bounds)
    {
        if (!hasAggregate)
        {
            aggregate = bounds;
            hasAggregate = true;
            return;
        }
        aggregate.Left = Math.Min(aggregate.Left, bounds.Left);
        aggregate.Top = Math.Min(aggregate.Top, bounds.Top);
        aggregate.Right = Math.Max(aggregate.Right, bounds.Right);
        aggregate.Bottom = Math.Max(aggregate.Bottom, bounds.Bottom);
    }

    private void InvalidateBounds(nint hwnd, RECT bounds, bool hasBounds)
    {
        if (!hasBounds) return;
        if (_desktopIconBackgroundHwnd != 0)
        {
            // Queue both color-key surfaces for the same paint cycle. Forcing
            // synchronous erase/update on every pointer move made the desktop
            // flash while dragging.
            InvalidateRect(_desktopIconBackgroundHwnd, ref bounds, false);
        }
        InvalidateRect(hwnd, ref bounds, false);
    }

    private void RefreshDesktopComposition()
    {
        if (!_desktopGroupsMode || _progman == 0) return;
        var surface = new RECT { Left = 0, Top = 0, Right = _surfaceWidth, Bottom = _surfaceHeight };
        // Moving a virtual desktop icon does not move an Explorer-owned HWND.
        // Ask Explorer to repaint the exposed desktop area as well as both
        // custom layers so stale color-key/composited pixels are discarded.
        RedrawWindow(_progman, ref surface, 0,
            RDW_INVALIDATE | RDW_ERASE | RDW_UPDATENOW | RDW_ALLCHILDREN);
        if (_desktopIconBackgroundHwnd != 0)
            RedrawWindow(_desktopIconBackgroundHwnd, ref surface, 0,
                RDW_INVALIDATE | RDW_ERASE | RDW_UPDATENOW);
        if (_hwnd != 0)
            RedrawWindow(_hwnd, ref surface, 0,
                RDW_INVALIDATE | RDW_ERASE | RDW_UPDATENOW);
    }

    private void InvalidateDesktopIconBackgroundLayer()
    {
        if (_desktopIconBackgroundHwnd != 0)
            InvalidateRect(_desktopIconBackgroundHwnd, 0, true);
    }

    private void InvalidateDesktopIconBackgroundLayer(ref RECT area)
    {
        if (_desktopIconBackgroundHwnd != 0)
            InvalidateRect(_desktopIconBackgroundHwnd, ref area, false);
    }

    private RECT GetDesktopGroupBounds(DesktopOverlayGroup group) =>
        new()
        {
            Left = group.X!.Value - 2,
            Top = group.Y!.Value - 2,
            Right = group.X.Value + GetDesktopGroupWidth(group) + ShadowOffsetX,
            Bottom = group.Y.Value + GetDesktopGroupHeight(group) + ShadowOffsetY
        };

    private RECT GetMarqueeBounds() =>
        new()
        {
            Left = Math.Min(_marqueeStartX, _marqueeEndX),
            Top = Math.Min(_marqueeStartY, _marqueeEndY),
            Right = Math.Max(_marqueeStartX, _marqueeEndX) + 1,
            Bottom = Math.Max(_marqueeStartY, _marqueeEndY) + 1
        };

    private int GetDesktopGroupHeight(DesktopOverlayGroup group)
    {
        var availableHeight = group.Y is int y ? _surfaceHeight - y : _surfaceHeight;
        if (group.Height is int savedHeight)
            return Math.Min(savedHeight, Math.Max(128, availableHeight));

        var itemCount = _groupItemCounts[group.Id];
        var columns = Math.Max(1, (GetDesktopGroupWidth(group) - 12) / IconGridCellSize);
        var rows = Math.Max(1, (itemCount + columns - 1) / columns);
        var positionedHeight = group.ItemPositions.Count == 0
            ? 0
            : group.ItemPositions.Values.Max(position => position.Y + ItemHeight + 10);
        var desiredHeight = Math.Max(128, Math.Max(48 + rows * IconGridCellSize, positionedHeight));
        return Math.Min(desiredHeight, Math.Max(128, availableHeight));
    }

    private int GetDesktopGroupWidth(DesktopOverlayGroup group) =>
        Math.Clamp(group.Width ?? 280, 180, Math.Max(180, _surfaceWidth));

    private int GetGroupScrollOffset(DesktopOverlayGroup group) =>
        (_groupScrollRows.TryGetValue(group.Id, out var saved) ? saved : 0) * IconGridCellSize;

    private int GetMaximumGroupScrollRows(DesktopOverlayGroup group)
    {
        var contentBottom = 0;
        foreach (var item in _itemsByGroup[group.Id])
        {
            if (group.ItemPositions.TryGetValue(item.Path, out var position))
                contentBottom = Math.Max(contentBottom, position.Y + ItemHeight);
        }
        var overflow = Math.Max(0, contentBottom - GetDesktopGroupHeight(group));
        return (overflow + IconGridCellSize - 1) / IconGridCellSize;
    }

    private void ApplyGroupItemPositions(DesktopOverlayGroup group)
    {
        var scrollOffset = GetGroupScrollOffset(group);
        foreach (var item in _itemsByGroup[group.Id])
        {
            if (!group.ItemPositions.TryGetValue(item.Path, out var position)) continue;
            item.X = group.X!.Value + position.X;
            item.Y = group.Y!.Value + position.Y - scrollOffset;
        }
    }

    private void ClampItemToGroup(SelectionProbeItem item, DesktopOverlayGroup group)
    {
        item.X = Math.Clamp(item.X, group.X!.Value + 8, group.X.Value + GetDesktopGroupWidth(group) - ItemWidth);
        var minY = group.Y!.Value + 42;
        var maxY = Math.Max(minY, group.Y.Value + GetDesktopGroupHeight(group) - ItemHeight);
        item.Y = Math.Clamp(item.Y, minY, maxY);
    }

    private bool IsDesktopHostItemVisible(SelectionProbeItem item)
    {
        if (item.GroupId is null) return item.Y >= 0 && item.Y + ItemHeight <= _surfaceHeight;
        return _desktopGroupById.TryGetValue(item.GroupId, out var group)
            && item.X >= group.X + 8
            && item.X + ItemWidth <= group.X + GetDesktopGroupWidth(group)
            && item.Y >= group.Y + 42
            && item.Y + ItemHeight <= group.Y + GetDesktopGroupHeight(group);
    }

    private void PaintSelectionProbe(nint hdc)
    {
        var area = new RECT { Left = 0, Top = 0, Right = _windowWidth, Bottom = _windowHeight };
        var background = CreateSolidBrush(0x00212620);
        FillRect(hdc, ref area, background); DeleteObject(background);
        SetBkMode(hdc, 1);
        SetTextColor(hdc, 0x00FFFFFF);
        Draw(hdc, "Shell context menu + multi-selection probe", 14, 10, _windowWidth - 10, 31);
        SetTextColor(hdc, 0x00D9E1EA);
        Draw(hdc, "Click / Ctrl-click / Shift-click. Drag blank space to select; Ctrl toggles, Shift extends range.", 14, 34, _windowWidth - 10, 53);
        Draw(hdc, "Right-click an icon for its Windows Shell menu; right-click blank space for desktop menu.", 14, 55, _windowWidth - 10, 74);

        var group = new RECT { Left = _groupX, Top = _groupY, Right = _groupX + 284, Bottom = _groupY + 274 };
        var groupBrush = CreateSolidBrush(0x00342B20);
        FillRect(hdc, ref group, groupBrush); DeleteObject(groupBrush);
        var groupHeader = new RECT { Left = _groupX, Top = _groupY, Right = _groupX + 284, Bottom = _groupY + 36 };
        var headerBrush = CreateSolidBrush(0x005B4934);
        FillRect(hdc, ref groupHeader, headerBrush); DeleteObject(headerBrush);
        SetTextColor(hdc, 0x00FFFFFF);
        Draw(hdc, $"Test Group ({_selectionItems.Count(i => i.InGroup)} items; drag header)", _groupX + 10, _groupY + 10, _groupX + 274, _groupY + 30);

        for (var i = 0; i < _selectionItems.Count; i++)
        {
            var item = _selectionItems[i];
            var itemRect = new RECT { Left = item.X - 8, Top = item.Y - 8, Right = item.X + 72, Bottom = item.Y + 74 };
            var itemBrush = CreateSolidBrush(_selectedItems.Contains(i) ? 0x00805A30 : 0x00382D24);
            FillRect(hdc, ref itemRect, itemBrush); DeleteObject(itemBrush);
            if (item.Icon != 0) DrawIconEx(hdc, item.X + 8, item.Y, item.Icon, 40, 40, 0, 0, 0x0003);
            SetTextColor(hdc, 0x00FFFFFF);
            Draw(hdc, item.Name, item.X - 5, item.Y + 45, item.X + 70, item.Y + 70);
            if (_selectedItems.Contains(i))
            {
                var selectionMark = new RECT { Left = item.X + 56, Top = item.Y - 4, Right = item.X + 68, Bottom = item.Y + 8 };
                var markBrush = CreateSolidBrush(0x00D9B36C);
                FillRect(hdc, ref selectionMark, markBrush); DeleteObject(markBrush);
            }
        }
        if (_marqueeSelecting)
        {
            var marquee = new RECT { Left = Math.Min(_marqueeStartX, _marqueeEndX), Top = Math.Min(_marqueeStartY, _marqueeEndY), Right = Math.Max(_marqueeStartX, _marqueeEndX), Bottom = Math.Max(_marqueeStartY, _marqueeEndY) };
            var frame = CreateSolidBrush(0x00D9B36C);
            FrameRect(hdc, ref marquee, frame); DeleteObject(frame);
        }
        SetTextColor(hdc, 0x00C8D7E7);
        Draw(hdc, $"Selected: {_selectedItems.Count} | Test layout resets when this probe closes.", 14, _windowHeight - 27, _windowWidth - 10, _windowHeight - 8);
    }

    private static bool TryLoadShellIcon(string path, out nint icon)
    {
        const uint SHGFI_ICON = 0x00000100, SHGFI_LARGEICON = 0;
        var result = SHGetFileInfo(path, 0, out var info, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_ICON | SHGFI_LARGEICON);
        icon = info.hIcon;
        return result != 0 && icon != 0;
    }

    private static void Draw(nint hdc, string text, int left, int top, int right, int bottom)
    {
        var r = new RECT { Left = left, Top = top, Right = right, Bottom = bottom };
        DrawText(hdc, text, -1, ref r, 0x00000000);
    }

    private static int SignedLow(nint value) => unchecked((short)(long)value);
    private static int SignedHigh(nint value) => unchecked((short)((long)value >> 16));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hwnd != 0)
        {
            if (GetCurrentThreadId() == _windowThreadId) DestroyWindow(_hwnd);
            else PostMessage(_hwnd, 0x0010, 0, 0); // WM_CLOSE, handled on the HWND's owning thread.
        }
        else
        {
            _stopped.TrySetResult();
        }
    }

    public Task StopAsync()
    {
        Dispose();
        return _stopped.Task;
    }

    public Task SetHiddenAsync(bool hidden)
    {
        if (!_desktopGroupsMode || _hwnd == 0)
            throw new InvalidOperationException("The desktop groups overlay is not running.");
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _visibilityChangeCompletion, completion, null) is not null)
            throw new InvalidOperationException("An overlay visibility change is already in progress.");
        if (!PostMessage(_hwnd, WM_APP_SET_VISIBILITY, new nint(hidden ? 1 : 0), 0))
        {
            Interlocked.CompareExchange(ref _visibilityChangeCompletion, null, completion);
            completion.TrySetException(new InvalidOperationException(
                $"Could not request an overlay visibility change: {Marshal.GetLastWin32Error()}."));
        }
        return completion.Task;
    }

    public Task ArrangeIconsAsync(DesktopIconArrangeDirection direction, DesktopIconSortOrder sortOrder, DesktopIconSortCriteria sortCriteria)
    {
        if (!_desktopGroupsMode || _hwnd == 0)
            throw new InvalidOperationException("The desktop groups overlay is not running.");
        if (!Enum.IsDefined(direction) || !Enum.IsDefined(sortOrder) || !Enum.IsDefined(sortCriteria))
            throw new ArgumentOutOfRangeException(nameof(direction));
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _arrangeCompletion, completion, null) is not null)
            throw new InvalidOperationException("An icon arrangement is already in progress.");
        var packedOptions = ((int)sortCriteria << 8) | (int)sortOrder;
        if (!PostMessage(_hwnd, WM_APP_ARRANGE_ICONS, new nint((int)direction), new nint(packedOptions)))
        {
            Interlocked.CompareExchange(ref _arrangeCompletion, null, completion);
            completion.TrySetException(new InvalidOperationException(
                $"Could not request desktop icon arrangement: {Marshal.GetLastWin32Error()}."));
        }
        return completion.Task;
    }

    public Task UpdateGroupsAsync(IReadOnlyList<DesktopOverlayGroup> groups)
    {
        if (!_desktopGroupsMode || _hwnd == 0)
            throw new InvalidOperationException("The desktop groups overlay is not running.");
        ArgumentNullException.ThrowIfNull(groups);
        var snapshot = groups.Select(group => new DesktopOverlayGroup(
            group.Id, group.Name, group.ItemPaths, group.X, group.Y,
            group.ItemPositions, group.Width, group.Height)).ToArray();
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _groupsUpdateCompletion, completion, null) is not null)
            throw new InvalidOperationException("A desktop group update is already in progress.");
        Interlocked.Exchange(ref _pendingGroups, snapshot);
        if (!PostMessage(_hwnd, WM_APP_UPDATE_GROUPS, 0, 0))
        {
            Interlocked.CompareExchange(ref _pendingGroups, null, snapshot);
            Interlocked.CompareExchange(ref _groupsUpdateCompletion, null, completion);
            completion.TrySetException(new InvalidOperationException(
                $"Could not request a desktop group update: {Marshal.GetLastWin32Error()}."));
        }
        return completion.Task;
    }

    private void ReplaceDesktopGroups(IReadOnlyList<DesktopOverlayGroup> groups)
    {
        var oldAssignments = _selectionItems.ToDictionary(item => item.Path, item => item.GroupId, PathComparerStatic);
        _desktopGroups.Clear();
        _desktopGroups.AddRange(groups);
        _desktopGroupById.Clear();
        _groupItemCounts.Clear();
        _itemsByGroup.Clear();
        _groupScrollRows.Clear();
        _groupIdByPath = new Dictionary<string, string>(PathComparerStatic);
        foreach (var group in _desktopGroups)
        {
            _desktopGroupById.Add(group.Id, group);
            _groupItemCounts.Add(group.Id, 0);
            _itemsByGroup.Add(group.Id, []);
            _groupScrollRows.Add(group.Id, 0);
            foreach (var path in group.ItemPaths) _groupIdByPath[path] = group.Id;
        }

        var occupiedDesktopCells = new HashSet<(int X, int Y)>(_desktopItemPositions.Values.Select(position => (position.X, position.Y)));
        var nextDesktopCell = 0;
        var changedItems = new List<DesktopOverlayItemChange>();
        foreach (var item in _selectionItems)
        {
            var previousGroupId = oldAssignments[item.Path];
            var nextGroupId = _groupIdByPath.TryGetValue(item.Path, out var groupId) ? groupId : null;
            item.GroupId = nextGroupId;
            item.InGroup = nextGroupId is not null;
            if (nextGroupId is null)
            {
                if (!_desktopItemPositions.TryGetValue(item.Path, out var desktopPosition))
                {
                    desktopPosition = GetNextAvailableDesktopGridPosition(ref nextDesktopCell, occupiedDesktopCells);
                    _desktopItemPositions[item.Path] = desktopPosition;
                }
                else occupiedDesktopCells.Add((desktopPosition.X, desktopPosition.Y));
                if (previousGroupId is not null || desktopPosition.X != item.X || desktopPosition.Y != item.Y)
                    changedItems.Add(new DesktopOverlayItemChange(item.Path, null, desktopPosition.X, desktopPosition.Y));
            }
            else
            {
                _desktopItemPositions.Remove(item.Path);
                var target = _desktopGroupById[nextGroupId];
                _itemsByGroup[nextGroupId].Add(item);
                _groupItemCounts[nextGroupId]++;
                if (!target.ItemPositions.ContainsKey(item.Path))
                    target.ItemPositions[item.Path] = GetNextAvailableGroupPosition(target);
                var position = target.ItemPositions[item.Path];
                if (previousGroupId != nextGroupId)
                    changedItems.Add(new DesktopOverlayItemChange(item.Path, nextGroupId, position.X, position.Y));
            }
        }

        LayoutDesktopGroups();
        if (changedItems.Count > 0) _itemChanged?.Invoke(changedItems);
        InvalidateRect(_hwnd, 0, true);
        InvalidateDesktopIconBackgroundLayer();
        _report($"Desktop groups updated live: count={_desktopGroups.Count}.");
    }

    public Task SetSnapToGridAsync(bool enabled)
    {
        if (!_desktopGroupsMode || _hwnd == 0)
            throw new InvalidOperationException("The desktop groups overlay is not running.");
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _snapChangeCompletion, completion, null) is not null)
            throw new InvalidOperationException("A drag snap setting change is already in progress.");
        if (!PostMessage(_hwnd, WM_APP_SET_SNAP_TO_GRID, new nint(enabled ? 1 : 0), 0))
        {
            Interlocked.CompareExchange(ref _snapChangeCompletion, null, completion);
            completion.TrySetException(new InvalidOperationException(
                $"Could not update the drag snap setting: {Marshal.GetLastWin32Error()}."));
        }
        return completion.Task;
    }

    public Task SetLayoutSettingsAsync(int gridSpacing, int iconSize)
    {
        if (!_desktopGroupsMode || _hwnd == 0)
            throw new InvalidOperationException("The DesktopHub group overlay is not running.");
        if (gridSpacing is < 80 or > 160 || iconSize is < 24 or > 64 || gridSpacing < iconSize + 26)
            throw new ArgumentOutOfRangeException(nameof(gridSpacing), "Grid spacing must accommodate the selected icon size.");

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _layoutSettingsCompletion, completion, null) is not null)
            throw new InvalidOperationException("An icon layout settings update is already in progress.");
        if (!PostMessage(_hwnd, WM_APP_SET_LAYOUT_SETTINGS, new nint(gridSpacing), new nint(iconSize)))
        {
            Interlocked.CompareExchange(ref _layoutSettingsCompletion, null, completion);
            completion.TrySetException(new InvalidOperationException(
                $"Could not request icon layout settings: {Marshal.GetLastWin32Error()}."));
        }
        return completion.Task;
    }

    public Task RefreshDesktopItemsAsync()
    {
        if (!_desktopGroupsMode || _hwnd == 0)
            throw new InvalidOperationException("The DesktopHub group overlay is not running.");
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _surfaceRefreshCompletion, completion, null) is not null)
            throw new InvalidOperationException("A Desktop Shell refresh is already in progress.");
        if (!PostMessage(_hwnd, WM_APP_REFRESH_DESKTOP_ITEMS, 0, 0))
        {
            Interlocked.CompareExchange(ref _surfaceRefreshCompletion, null, completion);
            completion.TrySetException(new InvalidOperationException($"Could not request Desktop Shell refresh: {Marshal.GetLastWin32Error()} ."));
        }
        return completion.Task;
    }

    public void UpdateTheme(DesktopOverlayTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (!_desktopGroupsMode) return;
        if (_hwnd == 0)
        {
            _overlayTheme = theme;
            return;
        }

        Interlocked.Exchange(ref _pendingOverlayTheme, theme);
        if (!PostMessage(_hwnd, WM_APP_APPLY_THEME, 0, 0))
            throw new InvalidOperationException($"Could not apply the Appearance theme to the desktop overlay: {Marshal.GetLastWin32Error()}.");
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint WndProcDelegate(nint hwnd, uint msg, nint wParam, nint lParam);
    private delegate bool EnumWindowsCallback(nint hwnd, nint lParam);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct SHFILEINFO { public nint hIcon; public int iIcon; public uint dwAttributes; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MSG { public nint hwnd; public uint message; public nuint wParam; public nint lParam; public uint time; public POINT pt; public uint lPrivate; }
    [StructLayout(LayoutKind.Sequential)] private struct PAINTSTRUCT { public nint hdc; public int fErase; public RECT rcPaint; public int fRestore, fIncUpdate; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] rgbReserved; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct WNDCLASSEX { public uint cbSize, style; public nint lpfnWndProc; public int cbClsExtra, cbWndExtra; public nint hInstance, hIcon, hCursor, hbrBackground; [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName; [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName; public nint hIconSm; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint FindWindow(string className, string? windowName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern int GetClassName(nint hwnd, StringBuilder text, int capacity);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint GetParent(nint hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EnumChildWindows(nint parent, EnumWindowsCallback callback, nint lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetClientRect(nint hwnd, out RECT rect);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll", EntryPoint = "LoadCursorW", ExactSpelling = true, SetLastError = true)] private static extern nint LoadCursor(nint instance, nint cursorName);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetCursor(nint cursor);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool ScreenToClient(nint hwnd, ref POINT point);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool ClientToScreen(nint hwnd, ref POINT point);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowEx(uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", ExactSpelling = true, SetLastError = true)] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", ExactSpelling = true, SetLastError = true)] private static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetParent(nint child, nint parent);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetLayeredWindowAttributes(nint hwnd, int colorKey, byte alpha, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool InvalidateRect(nint hwnd, nint rect, bool erase);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool InvalidateRect(nint hwnd, ref RECT rect, bool erase);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UpdateWindow(nint hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RedrawWindow(nint hwnd, ref RECT updateRect, nint updateRegion, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetCapture(nint hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint GetCapture();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool ReleaseCapture();
    [DllImport("user32.dll", SetLastError = true)] private static extern short GetKeyState(int key);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern int GetMessage(out MSG message, nint hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG message);
    [DllImport("user32.dll")] private static extern nint DispatchMessage(ref MSG message);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int exitCode);
    [DllImport("user32.dll", EntryPoint = "RegisterClassExW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WNDCLASSEX windowClass);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint DefWindowProc(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint BeginPaint(nint hwnd, out PAINTSTRUCT paint);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EndPaint(nint hwnd, ref PAINTSTRUCT paint);
    [DllImport("user32.dll", SetLastError = true)] private static extern int FillRect(nint hdc, ref RECT rect, nint brush);
    [DllImport("user32.dll", SetLastError = true)] private static extern int FrameRect(nint hdc, ref RECT rect, nint brush);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateSolidBrush(int color);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateCompatibleDC(nint hdc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateCompatibleBitmap(nint hdc, int width, int height);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint SelectObject(nint hdc, nint obj);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern bool DeleteDC(nint hdc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern int SaveDC(nint hdc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern bool RestoreDC(nint hdc, int savedDc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern int IntersectClipRect(nint hdc, int left, int top, int right, int bottom);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern bool BitBlt(nint hdcDest, int xDest, int yDest, int width, int height, nint hdcSource, int xSource, int ySource, uint rasterOperation);
    [DllImport("gdi32.dll")] private static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int ellipseWidth, int ellipseHeight);
    [DllImport("gdi32.dll")] private static extern int FillRgn(nint hdc, nint region, nint brush);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(nint hdc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(nint hdc, uint color);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawText(nint hdc, string text, int count, ref RECT rect, uint format);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern nint SHGetFileInfo(string path, uint fileAttributes, out SHFILEINFO info, uint cbFileInfo, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool DrawIconEx(nint hdc, int x, int y, nint icon, int width, int height, uint step, nint flickerFreeDraw, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool DestroyIcon(nint icon);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? moduleName);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("ole32.dll")] private static extern int OleInitialize(nint reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
}
