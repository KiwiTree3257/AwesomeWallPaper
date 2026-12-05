# Unity bridge: input and PC/media state

The Hub and Unity use separate, per-run, current-user-only named pipes:

- `AWESOMEWALLPAPER_UNITY_INPUT_PIPE`: pointer events selected by Hub hit testing.
- `AWESOMEWALLPAPER_UNITY_STATE_PIPE`: opt-in system snapshots and Windows media-session state.

The state channel is separate from the pointer queue. System snapshots are sent about once per second. Media data includes the source app ID, title, artist, album, subtitle, playback status, current position, duration, and an optional thumbnail. Thumbnail bytes are only sent when the track metadata changes. Windows media-session data depends on the player publishing it; missing fields are expected for some apps or content. Optional audio reaction capture is separately unchecked by default. When enabled, the Hub analyzes the shared Windows output mix and sends only RMS level and 16 normalized frequency-band values; it does not save or send raw audio.

## Unity API

The local UPM package is `UnityDesktopLayerTest/UnityDesktopInputBridge/com.awesomewallpaper.desktop-input`. Unity packages can read the latest values from `UnityDesktopStateReceiver.Instance` or subscribe to `SystemStateReceived`, `MediaStateReceived`, and `AudioLevelsReceived`. The receiver raises these events on Unity's main thread. The thumbnail is exposed as decoded bytes in the event argument and as `LatestThumbnail`. Audio packets provide `audioRms` and `audioBands`.

Example:

```csharp
var bridge = UnityDesktopStateReceiver.Instance;
bridge.SystemStateReceived += state =>
{
    if (state == null) return;
    Debug.Log($"CPU {state.cpuPercent}% · {state.primaryDisplayWidth}x{state.primaryDisplayHeight}");
};
bridge.MediaStateReceived += (media, artworkBytes) =>
{
    if (media == null || !media.hasMedia) return;
    Debug.Log($"{media.title} — {media.artist} ({media.positionSeconds:F0}/{media.durationSeconds:F0}s)");
};
```

## Manual test

1. Open `UnityDesktopLayerTest/UnitySample/3DWallPaper` and let Unity resolve the local package.
2. Build a new Windows x64 Player. Existing Player binaries do not contain newly added bridge scripts.
3. In Hub, add/select that Player as a Unity wallpaper and start it.
4. In the wallpaper page, enable **PC 상태와 현재 미디어 정보를 Unity로 전달**. The sample probe should show the state bridge connected and system values changing.
5. Play media in a Windows media-session-enabled app or browser. Check title, playback state, progress and, when provided, artwork. Pause, resume, change tracks, and stop playback.
6. Enable the separate system-audio reaction checkbox. Play audio and confirm that `LatestAudioState.audioRms` and its 16 bands change. Disable it and confirm the values stop updating. Audio capture requires a working Windows output endpoint.
7. Disable PC/media forwarding. The receiver should clear the current state; pointer input forwarding should continue working independently.
8. Stop the Unity wallpaper and confirm both channels disconnect cleanly.

The Hub project build verifies the C# Windows implementation. Unity package compilation, live media-session coverage, artwork availability, and runtime behavior still require this manual Player test on the user's Windows installation.
