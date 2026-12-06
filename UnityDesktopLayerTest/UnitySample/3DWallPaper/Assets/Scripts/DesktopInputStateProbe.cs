using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using AwesomeWallpaper.DesktopInputBridge;

/// <summary>
/// Input and host-state diagnostic for the Unity desktop-layer test Player.
/// Uses the new Input System and draws a passive HUD so it does not consume UI input.
/// </summary>
public sealed class DesktopInputStateProbe : MonoBehaviour
{
    private const int StatusRefreshMilliseconds = 1000;
    private static readonly Color DefaultCubeColor = new(0.18f, 0.72f, 0.95f, 1f);

    private Camera _camera;
    private Transform _cube;
    private Renderer _cubeRenderer;
    private Color _cubeColor = DefaultCubeColor;
    private Vector2 _mousePosition;
    private Vector2 _dragStart;
    private Vector2 _dragPosition;
    private bool _dragging;
    private int _leftDown, _leftUp, _rightDown, _rightUp, _middleDown, _middleUp;
    private string _lastInput = "입력 대기 중";
    private string _focusState = "포커스 확인 중";
    private string _systemStatus = "상태 수집 중";
    private float _nextStatusRefresh;
    private float _cpuPercent;
    private ulong _previousSystemIdle;
    private ulong _previousSystemKernel;
    private ulong _previousSystemUser;
    private float _fps;
    private float _smoothedFrameSeconds;
    private GUIStyle _hudStyle;
    private UnityDesktopStatePacket _hubSystemState;
    private UnityDesktopStatePacket _hubMediaState;
    private UnityDesktopStatePacket _hubAudioState;
    private long _lastHubMediaSequence;
    private Texture2D _hubArtwork;

    private void Awake()
    {
        // This is a diagnostic-only Player. It remains active as a desktop
        // child without keyboard focus; the production routing decision is
        // documented separately and will feed Unity events through InputSystem.
        InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        _focusState = Application.isFocused ? "포커스 있음" : "백그라운드";
        _camera = Camera.main;
        var cubeObject = GameObject.Find("Cube");
        if (cubeObject != null)
        {
            _cube = cubeObject.transform;
            _cubeRenderer = cubeObject.GetComponent<Renderer>();
            if (_cubeRenderer != null)
            {
                _cubeRenderer.material.color = _cubeColor;
            }
        }

        SampleCpu();
        RefreshSystemStatus();
    }

    private void OnApplicationFocus(bool hasFocus)
    {
        _focusState = hasFocus ? "포커스 있음" : "백그라운드";
        _lastInput = $"Unity 포커스 변경 · {_focusState}";
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CreateProbe()
    {
        var host = new GameObject("Desktop Input and State Probe");
        DontDestroyOnLoad(host);
        host.AddComponent<DesktopInputStateProbe>();
    }

    private void Update()
    {
        _smoothedFrameSeconds = Mathf.Lerp(_smoothedFrameSeconds, Time.unscaledDeltaTime, 0.08f);
        _fps = _smoothedFrameSeconds > 0 ? 1f / _smoothedFrameSeconds : 0;
        SyncHubState();
        if (Time.unscaledTime >= _nextStatusRefresh)
        {
            RefreshSystemStatus();
            _nextStatusRefresh = Time.unscaledTime + 1f;
        }

        var mouse = Mouse.current;
        if (mouse == null)
        {
            _lastInput = "Mouse.current 없음";
            _dragging = false;
            return;
        }

        _mousePosition = mouse.position.ReadValue();
        UpdateButton(mouse.leftButton, "왼쪽", ref _leftDown, ref _leftUp, OnLeftClick);
        UpdateButton(mouse.rightButton, "오른쪽", ref _rightDown, ref _rightUp, OnRightClick);
        UpdateButton(mouse.middleButton, "가운데", ref _middleDown, ref _middleUp, OnMiddleClick);

        if (mouse.leftButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame
            || mouse.middleButton.wasPressedThisFrame)
        {
            _dragStart = _mousePosition;
            _dragPosition = _mousePosition;
            _dragging = true;
        }
        else if (_dragging && (mouse.leftButton.isPressed || mouse.rightButton.isPressed || mouse.middleButton.isPressed))
        {
            _dragPosition = _mousePosition;
            var distance = Vector2.Distance(_dragStart, _dragPosition);
            if (distance >= 3f)
                _lastInput = $"드래그 중 · 시작 {_dragStart:F0} → 현재 {_dragPosition:F0} · {distance:F0}px";
        }
        else if (_dragging && (mouse.leftButton.wasReleasedThisFrame || mouse.rightButton.wasReleasedThisFrame
            || mouse.middleButton.wasReleasedThisFrame))
        {
            var distance = Vector2.Distance(_dragStart, _mousePosition);
            _lastInput = $"드래그 종료 · {distance:F0}px";
            _dragging = false;
        }

        var scroll = mouse.scroll.ReadValue();
        if (Mathf.Abs(scroll.y) > 0.01f)
        {
            _lastInput = $"휠 입력 · 세로 {scroll.y:F0}, 가로 {scroll.x:F0}";
            if (IsPointerOverCube() && _cube != null)
            {
                var scale = Mathf.Clamp(_cube.localScale.x + Mathf.Sign(scroll.y) * 0.08f, 0.35f, 2.5f);
                _cube.localScale = Vector3.one * scale;
            }
        }
    }

    private void UpdateButton(ButtonControl button, string label, ref int downCount, ref int upCount, Action onClick)
    {
        if (button.wasPressedThisFrame)
        {
            downCount++;
            _lastInput = $"{label} 버튼 누름 #{downCount} · {_mousePosition:F0}";
        }
        if (button.wasReleasedThisFrame)
        {
            upCount++;
            _lastInput = $"{label} 버튼 놓음 #{upCount} · {_mousePosition:F0}";
            onClick?.Invoke();
        }
    }

    private void OnLeftClick()
    {
        if (!IsPointerOverCube() || _cubeRenderer == null) return;
        _cubeColor = _cubeColor == DefaultCubeColor ? new Color(0.35f, 0.95f, 0.42f) : DefaultCubeColor;
        _cubeRenderer.material.color = _cubeColor;
        _lastInput = "왼쪽 클릭 · 큐브 색상 전환";
    }

    private void OnRightClick()
    {
        if (!IsPointerOverCube() || _cubeRenderer == null) return;
        _cubeColor = UnityEngine.Random.ColorHSV(0f, 1f, 0.65f, 1f, 0.75f, 1f);
        _cubeRenderer.material.color = _cubeColor;
        _lastInput = "오른쪽 클릭 · 큐브 임의 색상";
    }

    private void OnMiddleClick()
    {
        if (!IsPointerOverCube() || _cube == null || _cubeRenderer == null) return;
        _cube.localScale = Vector3.one;
        _cubeColor = DefaultCubeColor;
        _cubeRenderer.material.color = _cubeColor;
        _lastInput = "가운데 클릭 · 큐브 초기화";
    }

    private bool IsPointerOverCube()
    {
        if (_camera == null || _cube == null || Mouse.current == null) return false;
        var ray = _camera.ScreenPointToRay(Mouse.current.position.ReadValue());
        return Physics.Raycast(ray, out var hit) && hit.transform == _cube;
    }

    private void RefreshSystemStatus()
    {
        SampleCpu();
        var memory = ReadMemoryStatus();
        var battery = SystemInfo.batteryLevel < 0
            ? "배터리 정보 없음"
            : $"배터리 {SystemInfo.batteryLevel * 100f:F0}% ({SystemInfo.batteryStatus})";
        var resolution = $"화면 {Screen.width}×{Screen.height} ({Screen.currentResolution.refreshRateRatio.value:F0}Hz)";
        var memoryText = memory.Valid
            ? $"메모리 여유 {memory.AvailableGiB:F1}/{memory.TotalGiB:F1}GB"
            : "메모리 정보 읽기 실패";
        _systemStatus = $"PC CPU {_cpuPercent:F0}% · {memoryText}\n{battery} · {resolution}\n{SystemInfo.operatingSystem} · {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
    }

    private void SampleCpu()
    {
        try
        {
            if (!GetSystemTimes(out var idleTime, out var kernelTime, out var userTime))
            {
                _cpuPercent = 0;
                return;
            }
            var idle = ToUInt64(idleTime);
            var kernel = ToUInt64(kernelTime);
            var user = ToUInt64(userTime);
            if (_previousSystemKernel != 0 || _previousSystemUser != 0)
            {
                var idleDelta = idle - _previousSystemIdle;
                var totalDelta = (kernel - _previousSystemKernel) + (user - _previousSystemUser);
                if (totalDelta > 0)
                    _cpuPercent = Mathf.Clamp(100f * (1f - idleDelta / (float)totalDelta), 0f, 100f);
            }
            _previousSystemIdle = idle;
            _previousSystemKernel = kernel;
            _previousSystemUser = user;
        }
        catch { _cpuPercent = 0; }
    }

    private void OnGUI()
    {
        _hudStyle ??= new GUIStyle(GUI.skin.label)
        {
            fontSize = Mathf.Clamp(Screen.height / 72, 14, 22),
            normal = { textColor = Color.white },
            wordWrap = true
        };
        var scale = Mathf.Clamp(Screen.height / 900f, 0.8f, 1.35f);
        var rect = new Rect(16 * scale, 16 * scale, 620 * scale, 470 * scale);
        GUI.color = new Color(0.035f, 0.055f, 0.09f, 0.88f);
        GUI.Box(rect, GUIContent.none);
        GUI.color = Color.white;
        var hubSystemText = _hubSystemState == null
            ? "Hub system: waiting"
            : $"Hub system: CPU {_hubSystemState.cpuPercent}% · memory {ToGiB(_hubSystemState.memoryAvailableBytes):F1}/{ToGiB(_hubSystemState.memoryTotalBytes):F1} GB · battery {(_hubSystemState.batteryPresent ? $"{_hubSystemState.batteryPercent}%" : "not present")}\n"
                + $"Windows {_hubSystemState.osVersion} ({_hubSystemState.osBuild}) · displays {_hubSystemState.monitorCount} · {_hubSystemState.primaryDisplayWidth}×{_hubSystemState.primaryDisplayHeight} · DPI {_hubSystemState.dpi}";
        var hubMediaText = _hubMediaState == null || !_hubMediaState.hasMedia
            ? string.IsNullOrEmpty(_hubMediaState?.error) ? "Now playing: none" : $"Media session unavailable: {_hubMediaState.error}"
            : $"Now playing: {_hubMediaState.title} — {_hubMediaState.artist}\n"
                + $"{_hubMediaState.albumTitle} · {_hubMediaState.playbackStatus} · {FormatTime(_hubMediaState.positionSeconds)} / {FormatTime(_hubMediaState.durationSeconds)}\n"
                + $"Source: {_hubMediaState.sourceAppId}";
        var hubAudioText = _hubAudioState == null
            ? "System audio reaction: disabled"
            : $"System audio RMS: {_hubAudioState.audioRms:F3} | bands: {(_hubAudioState.audioBands == null ? "n/a" : string.Join(" ", Array.ConvertAll(_hubAudioState.audioBands, value => value.ToString("F1"))))}";
        var text = "UNITY INPUT + PC STATE PROBE\n"
            + "마우스: 왼쪽/오른쪽/가운데 클릭, 드래그, 휠을 시험하세요.\n"
            + $"포커스: {_focusState} · 백그라운드 실행: {Application.runInBackground}   위치: {_mousePosition:F0}   FPS: {_fps:F0}\n"
            + $"버튼 횟수  왼쪽 {_leftDown}/{_leftUp}  오른쪽 {_rightDown}/{_rightUp}  가운데 {_middleDown}/{_middleUp}\n"
            + $"마지막 입력: {_lastInput}\n\n{hubSystemText}\n{hubMediaText}\n\nLocal fallback: {_systemStatus}\n\n"
            + "큐브 위: 왼쪽=색 전환 · 오른쪽=임의 색 · 가운데=초기화 · 휠=크기 변경";
        GUI.Label(new Rect(rect.x + 12 * scale, rect.y + 10 * scale, rect.width - 112 * scale, rect.height - 54 * scale), text, _hudStyle);
        if (_hubArtwork != null)
            GUI.DrawTexture(new Rect(rect.x + rect.width - 88 * scale, rect.y + rect.height - 112 * scale, 72 * scale, 72 * scale), _hubArtwork, ScaleMode.ScaleToFit);
        var bridge = DesktopHubInputReceiver.Instance;
        var stateBridge = UnityDesktopStateReceiver.Instance;
        GUI.Label(new Rect(rect.x + 12 * scale, rect.y + rect.height - 34 * scale, rect.width - 24 * scale, 24 * scale),
            bridge == null ? "Hub input bridge: inactive" : $"Hub input bridge: {bridge.ConnectionStatus} | events {bridge.PacketsInjected}/{bridge.PacketsQueued}", _hudStyle);
        GUI.Label(new Rect(rect.x + 12 * scale, rect.y + rect.height - 60 * scale, rect.width - 24 * scale, 24 * scale),
            stateBridge == null ? "Hub state bridge: inactive" : $"Hub state bridge: {stateBridge.ConnectionStatus} | packets {stateBridge.PacketsApplied}/{stateBridge.PacketsReceived}", _hudStyle);
    }

    private void SyncHubState()
    {
        var bridge = UnityDesktopStateReceiver.Instance;
        if (bridge == null) return;
        _hubSystemState = bridge.LatestSystemState;
        _hubMediaState = bridge.LatestMediaState;
        _hubAudioState = bridge.LatestAudioState;
        if (_hubMediaState != null && _hubMediaState.sequence != _lastHubMediaSequence && _hubMediaState.thumbnailUpdated)
        {
            _lastHubMediaSequence = _hubMediaState.sequence;
            if (_hubArtwork != null) Destroy(_hubArtwork);
            var bytes = bridge.LatestThumbnail;
            if (bytes != null)
            {
                _hubArtwork = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!_hubArtwork.LoadImage(bytes))
                {
                    Destroy(_hubArtwork);
                    _hubArtwork = null;
                }
            }
        }
        else if (_hubMediaState == null && _hubArtwork != null)
        {
            Destroy(_hubArtwork);
            _hubArtwork = null;
        }
    }

    private static double ToGiB(ulong bytes) => bytes / (1024d * 1024d * 1024d);

    private static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return "--:--";
        var time = TimeSpan.FromSeconds(Math.Min(seconds, 359999));
        return $"{(int)time.TotalMinutes:00}:{time.Seconds:00}";
    }

    private void OnDestroy()
    {
        if (_hubArtwork != null) Destroy(_hubArtwork);
    }

    private static MemoryStatus ReadMemoryStatus()
    {
        var status = new NativeMemoryStatus { Length = (uint)Marshal.SizeOf<NativeMemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref status)) return default;
        const double bytesPerGiB = 1024d * 1024d * 1024d;
        return new MemoryStatus
        {
            Valid = true,
            TotalGiB = status.TotalPhysical / bytesPerGiB,
            AvailableGiB = status.AvailablePhysical / bytesPerGiB
        };
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct NativeMemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    private struct MemoryStatus
    {
        public bool Valid;
        public double TotalGiB;
        public double AvailableGiB;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeFileTime
    {
        public uint Low;
        public uint High;
    }

    private static ulong ToUInt64(NativeFileTime fileTime) => ((ulong)fileTime.High << 32) | fileTime.Low;

    [DllImport("kernel32.dll", EntryPoint = "GlobalMemoryStatusEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref NativeMemoryStatus status);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out NativeFileTime idleTime, out NativeFileTime kernelTime, out NativeFileTime userTime);
}
