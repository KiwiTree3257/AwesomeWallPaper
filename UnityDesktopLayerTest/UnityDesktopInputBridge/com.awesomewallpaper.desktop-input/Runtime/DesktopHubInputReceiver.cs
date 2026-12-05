using System;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Collections.Concurrent;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace AwesomeWallpaper.DesktopInputBridge
{
    /// <summary>
    /// Optional Unity Player adapter for pointer snapshots sent by DesktopHub.
    /// Add the package to a Windows Player project; it activates only when the
    /// AWESOMEWALLPAPER_UNITY_INPUT_PIPE environment variable is present.
    /// </summary>
    public sealed class DesktopHubInputReceiver : MonoBehaviour
    {
        public const string PipeEnvironmentVariable = "AWESOMEWALLPAPER_UNITY_INPUT_PIPE";
        private const string ProtocolVersion = "1";
        private static DesktopHubInputReceiver _instance;
        private readonly ConcurrentQueue<PointerPacket> _packets = new ConcurrentQueue<PointerPacket>();
        private Thread _readerThread;
        private NamedPipeClientStream _activePipe;
        private volatile bool _stop;
        private volatile string _connectionStatus = "Not enabled";
        private long _packetsQueued;
        private long _packetsInjected;
        private Vector2 _previousPosition;
        private bool _hasPosition;

        public static DesktopHubInputReceiver Instance => _instance;
        public string ConnectionStatus => _connectionStatus;
        public long PacketsQueued => Interlocked.Read(ref _packetsQueued);
        public long PacketsInjected => Interlocked.Read(ref _packetsInjected);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Initialize()
        {
            var pipeName = Environment.GetEnvironmentVariable(PipeEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(pipeName)) return;
            if (_instance != null) return;
            var host = new GameObject("DesktopHub Input Bridge");
            DontDestroyOnLoad(host);
            _instance = host.AddComponent<DesktopHubInputReceiver>();
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }
            _instance = this;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            var pipeName = Environment.GetEnvironmentVariable(PipeEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(pipeName))
            {
                _connectionStatus = "Not enabled";
                return;
            }
            _connectionStatus = "Connecting";
            _readerThread = new Thread(() => ReadPipe(pipeName)) { IsBackground = true, Name = "DesktopHub input pipe" };
            _readerThread.Start();
        }

        private void Update()
        {
            while (_packets.TryDequeue(out var packet))
                Inject(packet);
        }

        private void OnDestroy()
        {
            _stop = true;
            try { _activePipe?.Dispose(); } catch { }
            try { _readerThread?.Join(250); } catch { }
            if (_instance == this) _instance = null;
        }

        private void ReadPipe(string pipeName)
        {
            while (!_stop)
            {
                try
                {
                    using (var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.In, PipeOptions.None))
                    {
                        _activePipe = pipe;
                        pipe.Connect(1000);
                        _connectionStatus = "Connected";
                        using (var reader = new StreamReader(pipe))
                        {
                            while (!_stop)
                            {
                                var line = reader.ReadLine();
                                if (line == null) break;
                                if (TryParse(line, out var packet))
                                {
                                    _packets.Enqueue(packet);
                                    Interlocked.Increment(ref _packetsQueued);
                                }
                            }
                        }
                        _activePipe = null;
                    }
                }
                catch (Exception) { }
                if (!_stop)
                {
                    _connectionStatus = "Disconnected / retrying";
                    Thread.Sleep(250);
                }
            }
            _connectionStatus = "Stopped";
        }

        private void Inject(PointerPacket packet)
        {
            var mouse = Mouse.current;
            if (mouse == null) return;
            if (packet.Kind == 4)
            {
                QueueState(mouse, _previousPosition, Vector2.zero, Vector2.zero, 0);
                Interlocked.Increment(ref _packetsInjected);
                return;
            }
            if (packet.Kind == 5)
            {
                Interlocked.Increment(ref _packetsInjected);
                return;
            }

            var position = new Vector2(packet.X * Screen.width, (1f - packet.Y) * Screen.height);
            var delta = packet.Kind == 0 && _hasPosition ? position - _previousPosition : Vector2.zero;
            var scroll = packet.Kind == 3 ? new Vector2(packet.WheelX, packet.WheelY) : Vector2.zero;
            QueueState(mouse, position, delta, scroll, packet.Buttons);
            _previousPosition = position;
            _hasPosition = true;
            Interlocked.Increment(ref _packetsInjected);
        }

        private void QueueState(Mouse mouse, Vector2 position, Vector2 delta, Vector2 scroll, byte buttons)
        {
            var state = new MouseState { position = position, delta = delta, scroll = scroll };
            state = state.WithButton(MouseButton.Left, (buttons & 1) != 0);
            state = state.WithButton(MouseButton.Right, (buttons & 2) != 0);
            state = state.WithButton(MouseButton.Middle, (buttons & 4) != 0);
            InputSystem.QueueStateEvent(mouse, state);
        }

        private static bool TryParse(string line, out PointerPacket packet)
        {
            packet = default;
            var p = line.Split('|');
            if (p.Length != 10 || p[0] != ProtocolVersion) return false;
            if (!long.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
                || !byte.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var kind)
                || kind > 5
                || !byte.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var button)
                || button > 3
                || !byte.TryParse(p[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out var buttons)
                || !int.TryParse(p[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out var wheelX)
                || !int.TryParse(p[8], NumberStyles.Integer, CultureInfo.InvariantCulture, out var wheelY)
                || !long.TryParse(p[9], NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
                || !float.TryParse(p[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                || !float.TryParse(p[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                || float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(y) || float.IsInfinity(y)) return false;
            packet = new PointerPacket(kind, buttons, Mathf.Clamp01(x), Mathf.Clamp01(y), wheelX, wheelY);
            return true;
        }

        private readonly struct PointerPacket
        {
            public PointerPacket(byte kind, byte buttons, float x, float y, int wheelX, int wheelY)
            { Kind = kind; Buttons = buttons; X = x; Y = y; WheelX = wheelX; WheelY = wheelY; }
            public byte Kind { get; }
            public byte Buttons { get; }
            public float X { get; }
            public float Y { get; }
            public int WheelX { get; }
            public int WheelY { get; }
        }
    }
}
