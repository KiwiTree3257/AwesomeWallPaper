using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using UnityEngine;

namespace AwesomeWallpaper.DesktopInputBridge
{
    [Serializable]
    public sealed class UnityDesktopStatePacket
    {
        public int version;
        public long sequence;
        public string type;
        public string timestampUtc;
        public bool desktopOccluded;
        public string osVersion;
        public int osBuild;
        public int cpuPercent;
        public ulong memoryTotalBytes;
        public ulong memoryAvailableBytes;
        public bool batteryPresent;
        public int batteryPercent;
        public bool powerLineConnected;
        public int monitorCount;
        public int primaryDisplayWidth;
        public int primaryDisplayHeight;
        public int primaryDisplayRefreshRate;
        public uint dpi;
        public bool hasMedia;
        public string sourceAppId;
        public string title;
        public string artist;
        public string albumTitle;
        public string subtitle;
        public string playbackStatus;
        public double positionSeconds;
        public double durationSeconds;
        public bool thumbnailUpdated;
        public string thumbnailBase64;
        public string error;
        public float audioRms;
        public float[] audioBands;
    }

    public sealed class UnityDesktopStateReceiver : MonoBehaviour
    {
        public const string PipeEnvironmentVariable = "AWESOMEWALLPAPER_UNITY_STATE_PIPE";
        private const int MaxQueuedPackets = 32;
        private static UnityDesktopStateReceiver _instance;
        private readonly ConcurrentQueue<string> _lines = new ConcurrentQueue<string>();
        private Thread _readerThread;
        private NamedPipeClientStream _activePipe;
        private volatile bool _stop;
        private volatile string _connectionStatus = "Not enabled";
        private long _packetsReceived;
        private long _packetsApplied;

        public static UnityDesktopStateReceiver Instance => _instance;
        public string ConnectionStatus => _connectionStatus;
        public long PacketsReceived => Interlocked.Read(ref _packetsReceived);
        public long PacketsApplied => Interlocked.Read(ref _packetsApplied);
        public UnityDesktopStatePacket LatestSystemState { get; private set; }
        public UnityDesktopStatePacket LatestMediaState { get; private set; }
        public UnityDesktopStatePacket LatestAudioState { get; private set; }
        public byte[] LatestThumbnail { get; private set; }
        public bool HasDesktopOcclusionState { get; private set; }
        public bool IsDesktopOccluded { get; private set; }

        public event Action<UnityDesktopStatePacket> SystemStateReceived;
        public event Action<UnityDesktopStatePacket, byte[]> MediaStateReceived;
        public event Action<UnityDesktopStatePacket> AudioLevelsReceived;
        public event Action<bool> DesktopOcclusionChanged;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Initialize()
        {
            var pipeName = Environment.GetEnvironmentVariable(PipeEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(pipeName) || _instance != null) return;
            var host = new GameObject("DesktopHub State Bridge");
            DontDestroyOnLoad(host);
            _instance = host.AddComponent<UnityDesktopStateReceiver>();
            host.AddComponent<DesktopHubOcclusionFrameLimiter>();
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }
            _instance = this;
            var pipeName = Environment.GetEnvironmentVariable(PipeEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(pipeName)) return;
            _connectionStatus = "Connecting";
            _readerThread = new Thread(() => ReadPipe(pipeName))
            {
                IsBackground = true,
                Name = "DesktopHub state pipe"
            };
            _readerThread.Start();
        }

        private void Update()
        {
            for (var count = 0; count < MaxQueuedPackets && _lines.TryDequeue(out var line); count++)
            {
                try
                {
                    var packet = JsonUtility.FromJson<UnityDesktopStatePacket>(line);
                    if (packet == null || packet.version != 1) continue;
                    Interlocked.Increment(ref _packetsApplied);
                    if (packet.type == "system")
                    {
                        LatestSystemState = packet;
                        SystemStateReceived?.Invoke(packet);
                    }
                    else if (packet.type == "media")
                    {
                        LatestMediaState = packet;
                        if (packet.thumbnailUpdated)
                        {
                            LatestThumbnail = string.IsNullOrEmpty(packet.thumbnailBase64)
                                ? null
                                : Convert.FromBase64String(packet.thumbnailBase64);
                        }
                        MediaStateReceived?.Invoke(packet, LatestThumbnail);
                    }
                    else if (packet.type == "audio")
                    {
                        LatestAudioState = packet;
                        AudioLevelsReceived?.Invoke(packet);
                    }
                    else if (packet.type == "desktop_visibility")
                    {
                        HasDesktopOcclusionState = true;
                        IsDesktopOccluded = packet.desktopOccluded;
                        DesktopOcclusionChanged?.Invoke(IsDesktopOccluded);
                    }
                    else if (packet.type == "disabled")
                    {
                        LatestSystemState = null;
                        LatestMediaState = null;
                        LatestAudioState = null;
                        LatestThumbnail = null;
                        SystemStateReceived?.Invoke(null);
                        MediaStateReceived?.Invoke(null, null);
                        AudioLevelsReceived?.Invoke(null);
                    }
                }
                catch (Exception exception)
                {
                    Debug.LogWarning("DesktopHub state packet ignored: " + exception.Message);
                }
            }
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
                                while (_lines.Count >= MaxQueuedPackets) _lines.TryDequeue(out _);
                                _lines.Enqueue(line);
                                Interlocked.Increment(ref _packetsReceived);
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
    }
}
