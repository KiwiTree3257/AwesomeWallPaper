using System.IO;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace DesktopHub.Services;

/// <summary>Reads metadata exposed through Windows' Global System Media Transport Controls.</summary>
public sealed class WindowsMediaSessionReader
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private string? _lastTrackKey;
    private string? _lastThumbnail;

    public async Task<UnityDesktopStatePacket> ReadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            cancellationToken.ThrowIfCancellationRequested();
            var session = _manager.GetCurrentSession();
            if (session is null)
            {
                _lastTrackKey = null;
                _lastThumbnail = null;
                return new UnityDesktopStatePacket { Type = "media", HasMedia = false, ThumbnailUpdated = true };
            }

            var properties = await session.TryGetMediaPropertiesAsync();
            cancellationToken.ThrowIfCancellationRequested();
            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();
            var trackKey = string.Join('\u001f', session.SourceAppUserModelId, properties.Title, properties.Artist, properties.AlbumTitle);
            var trackChanged = !StringComparer.Ordinal.Equals(trackKey, _lastTrackKey);
            if (trackChanged)
            {
                _lastTrackKey = trackKey;
                _lastThumbnail = await ReadThumbnailAsync(properties.Thumbnail, cancellationToken);
            }

            var duration = timeline.EndTime - timeline.StartTime;
            var position = timeline.Position;
            if (playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                && timeline.LastUpdatedTime != default)
            {
                var elapsed = DateTimeOffset.UtcNow - timeline.LastUpdatedTime;
                position += elapsed;
                if (duration > TimeSpan.Zero) position = TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0, duration.Ticks));
            }

            return new UnityDesktopStatePacket
            {
                Type = "media",
                HasMedia = !string.IsNullOrWhiteSpace(properties.Title) || !string.IsNullOrWhiteSpace(properties.Artist),
                SourceAppId = session.SourceAppUserModelId,
                Title = properties.Title,
                Artist = properties.Artist,
                AlbumTitle = properties.AlbumTitle,
                Subtitle = properties.Subtitle,
                PlaybackStatus = playback.PlaybackStatus.ToString(),
                PositionSeconds = Math.Max(0, position.TotalSeconds),
                DurationSeconds = duration > TimeSpan.Zero ? duration.TotalSeconds : null,
                ThumbnailUpdated = trackChanged,
                ThumbnailBase64 = trackChanged ? _lastThumbnail : null
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return new UnityDesktopStatePacket
            {
                Type = "media",
                HasMedia = false,
                ThumbnailUpdated = true,
                Error = ex.Message
            };
        }
    }

    private static async Task<string?> ReadThumbnailAsync(IRandomAccessStreamReference? thumbnail, CancellationToken cancellationToken)
    {
        if (thumbnail is null) return null;
        try
        {
            using var stream = await thumbnail.OpenReadAsync();
            cancellationToken.ThrowIfCancellationRequested();
            if (stream.Size == 0 || stream.Size > 2 * 1024 * 1024) return null;
            using var reader = new DataReader(stream.GetInputStreamAt(0));
            await reader.LoadAsync((uint)stream.Size);
            cancellationToken.ThrowIfCancellationRequested();
            var bytes = new byte[(int)stream.Size];
            reader.ReadBytes(bytes);
            return Convert.ToBase64String(bytes);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return null;
        }
    }
}
