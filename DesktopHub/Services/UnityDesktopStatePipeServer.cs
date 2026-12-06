using System.IO.Pipes;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace DesktopHub.Services;

public sealed class UnityDesktopStatePacket
{
    public int Version { get; init; } = 1;
    public long Sequence { get; init; }
    public string Type { get; init; } = "system";
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
    public bool? DesktopOccluded { get; init; }

    public string? OsVersion { get; init; }
    public int? OsBuild { get; init; }
    public int? CpuPercent { get; init; }
    public ulong? MemoryTotalBytes { get; init; }
    public ulong? MemoryAvailableBytes { get; init; }
    public bool? BatteryPresent { get; init; }
    public int? BatteryPercent { get; init; }
    public bool? PowerLineConnected { get; init; }
    public int? MonitorCount { get; init; }
    public int? PrimaryDisplayWidth { get; init; }
    public int? PrimaryDisplayHeight { get; init; }
    public int? PrimaryDisplayRefreshRate { get; init; }
    public uint? Dpi { get; init; }

    public bool? HasMedia { get; init; }
    public string? SourceAppId { get; init; }
    public string? Title { get; init; }
    public string? Artist { get; init; }
    public string? AlbumTitle { get; init; }
    public string? Subtitle { get; init; }
    public string? PlaybackStatus { get; init; }
    public double? PositionSeconds { get; init; }
    public double? DurationSeconds { get; init; }
    public bool? ThumbnailUpdated { get; init; }
    public string? ThumbnailBase64 { get; init; }
    public string? Error { get; init; }
    public float? AudioRms { get; init; }
    public float[]? AudioBands { get; init; }
}

/// <summary>Independent, latest-state channel. Pointer traffic remains on its own pipe.</summary>
public sealed class UnityDesktopStatePipeServer : IDisposable
{
    public const string PipeEnvironmentVariable = "AWESOMEWALLPAPER_UNITY_STATE_PIPE";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly Channel<string> _outbound = Channel.CreateBounded<string>(new BoundedChannelOptions(8)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.DropOldest
    });
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _serverTask;
    private long _sequence;
    private int _connected;
    private int _disposed;

    public UnityDesktopStatePipeServer()
    {
        PipeName = $"AwesomeWallpaper.DesktopState.{Environment.ProcessId}.{Guid.NewGuid():N}";
        _serverTask = Task.Run(RunAsync);
    }

    public string PipeName { get; }
    public bool IsConnected => Volatile.Read(ref _connected) != 0;

    public bool TrySend(UnityDesktopStatePacket packet)
    {
        if (Volatile.Read(ref _disposed) != 0) return false;
        var serialized = JsonSerializer.Serialize(WithSequence(packet, Interlocked.Increment(ref _sequence)), JsonOptions);
        return _outbound.Writer.TryWrite(serialized);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _outbound.Writer.TryComplete();
        _stop.Cancel();
        try { _serverTask.Wait(TimeSpan.FromMilliseconds(300)); } catch { }
        _stop.Dispose();
        Interlocked.Exchange(ref _connected, 0);
    }

    private async Task RunAsync()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(
                    PipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                Interlocked.Exchange(ref _connected, 1);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
                await foreach (var line in _outbound.Reader.ReadAllAsync(token).ConfigureAwait(false))
                    await writer.WriteLineAsync(line.AsMemory(), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (IOException) { }
            catch (ObjectDisposedException) when (token.IsCancellationRequested) { break; }
            catch { }
            finally { Interlocked.Exchange(ref _connected, 0); }
        }
    }

    private static UnityDesktopStatePacket WithSequence(UnityDesktopStatePacket packet, long sequence) => new()
    {
        Version = packet.Version,
        Sequence = sequence,
        Type = packet.Type,
        TimestampUtc = packet.TimestampUtc,
        DesktopOccluded = packet.DesktopOccluded,
        OsVersion = packet.OsVersion,
        OsBuild = packet.OsBuild,
        CpuPercent = packet.CpuPercent,
        MemoryTotalBytes = packet.MemoryTotalBytes,
        MemoryAvailableBytes = packet.MemoryAvailableBytes,
        BatteryPresent = packet.BatteryPresent,
        BatteryPercent = packet.BatteryPercent,
        PowerLineConnected = packet.PowerLineConnected,
        MonitorCount = packet.MonitorCount,
        PrimaryDisplayWidth = packet.PrimaryDisplayWidth,
        PrimaryDisplayHeight = packet.PrimaryDisplayHeight,
        PrimaryDisplayRefreshRate = packet.PrimaryDisplayRefreshRate,
        Dpi = packet.Dpi,
        HasMedia = packet.HasMedia,
        SourceAppId = packet.SourceAppId,
        Title = packet.Title,
        Artist = packet.Artist,
        AlbumTitle = packet.AlbumTitle,
        Subtitle = packet.Subtitle,
        PlaybackStatus = packet.PlaybackStatus,
        PositionSeconds = packet.PositionSeconds,
        DurationSeconds = packet.DurationSeconds,
        ThumbnailUpdated = packet.ThumbnailUpdated,
        ThumbnailBase64 = packet.ThumbnailBase64,
        Error = packet.Error,
        AudioRms = packet.AudioRms,
        AudioBands = packet.AudioBands
    };
}
