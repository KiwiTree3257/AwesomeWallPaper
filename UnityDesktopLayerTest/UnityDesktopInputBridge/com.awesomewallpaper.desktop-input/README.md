# Awesome Wallpaper Desktop Input Bridge

Optional Windows Player UPM package that receives pointer events and opt-in PC/media state from Awesome Wallpaper Hub.

## Add to a Unity project

Install `com.awesomewallpaper.desktop-input` using **Window > Package Manager > + > Add package from disk...** and select this package's `package.json`. Alternatively, add the package directory as a local UPM dependency in `Packages/manifest.json`:

```json
"com.awesomewallpaper.desktop-input": "file:../path/to/com.awesomewallpaper.desktop-input"
```

The project must have the Input System package installed and configured as its active input handling system. Receivers initialize themselves at Player startup; no scene object or Hub assembly reference is needed. Input reception is enabled when `AWESOMEWALLPAPER_UNITY_INPUT_PIPE` is set. State reception is enabled when `AWESOMEWALLPAPER_UNITY_STATE_PIPE` is set and the Hub's **PC state and current media** option is checked.

## Input ownership

Hub retains hit testing and interaction for its groups and managed icons. When the user enables **Forward blank desktop input to Unity**, pointer events over blank desktop space are sent to the Unity child window. The bridge forwards move, left/right/middle down/up, wheel, cancel and leave events. It does not capture keyboard input or synthesize global Windows input.

Use `DesktopHubInputReceiver.Instance` to inspect `ConnectionStatus`, `PacketsQueued`, and `PacketsInjected`, or subscribe to Unity's normal `Mouse.current` controls. The included sample probe displays the bridge connection and packet counts.

## Protocol

UTF-8 newline-delimited records over a current-user-only named pipe. Version 1 fields are:

`version|sequence|kind|button|normalizedX|normalizedY|buttonsMask|wheelX|wheelY|timestamp`

Pointer coordinates are normalized to the Unity Player client area, origin at top-left. The receiver converts Y to Unity's bottom-left screen coordinates. Button mask bits are left=1, right=2, middle=4. `kind` values are Move=0, ButtonDown=1, ButtonUp=2, Wheel=3, Cancel=4, Leave=5.

The protocol is intentionally independent of Hub assemblies so future Unity projects can consume it without referencing WPF or Win32 host code. The environment variable and pipe name are supplied per Player run; the receiver does not require a fixed pipe name.

## PC and media state

Subscribe to `UnityDesktopStateReceiver.Instance.SystemStateReceived` and `MediaStateReceived`, or read `LatestSystemState`, `LatestMediaState`, and `LatestThumbnail`. Callbacks run on Unity's main thread. System snapshots are sent about once per second and include Windows version/build, CPU, physical memory, battery/power-line state, monitor count, primary display size, and system DPI. Media snapshots include source app ID, title, artist, album, subtitle, playback status, current position/duration, and an optional base64 thumbnail. Artwork is sent only when the current track changes. Media fields can be empty when a player does not publish them through Windows media controls.

State uses a separate UTF-8 newline-delimited JSON pipe. Every packet has `version`, `sequence`, `type`, and `timestampUtc`; `type` is `system`, `media`, `audio`, or `disabled`. The queue keeps recent state and drops stale snapshots under load, so state reporting does not back up or alter pointer input. Audio is opt-in in the Hub. When enabled, the Hub analyzes the shared Windows output mix and sends only `audioRms` plus 16 normalized `audioBands` values, about 30 times per second. Raw audio samples are not stored or sent. Subscribe to `AudioLevelsReceived` or read `LatestAudioState`.

Desktop visibility is sent independently of the PC/media forwarding checkbox. `UnityDesktopStateReceiver` exposes `HasDesktopOcclusionState`, `IsDesktopOccluded`, and the `DesktopOcclusionChanged` event. The Hub marks the desktop occluded only when opaque visible application windows collectively cover every monitor work area. Its check runs once per second. When launched through the Hub, the package automatically caps Unity to 1 FPS while occluded and restores the prior frame-rate/v-sync settings when the desktop is visible. This greatly reduces Unity update/render frequency without freezing application state. Set `DesktopHubOcclusionFrameLimiter.OccludedTargetFrameRate` or `AutomaticFrameLimitEnabled` from your Unity code to customize or disable the policy. The Hub also records Unity process CPU, working-set, and private-memory samples every five seconds to `%LOCALAPPDATA%\AwesomeWallpaper\Logs\unity-occlusion-resources-*.csv`; use these to compare visible and covered periods. Frame limiting can reduce CPU/GPU work, but it does not normally release the scene's allocated memory.

## Scope and limits

- Windows x64 Unity Standalone Player with the Input System package.
- Pointer input only; keyboard/gamepad are outside this bridge's contract.
- Events are queued to Unity's Input System from the main thread after IPC reception.
- Input reaches the Player only in blank desktop areas selected by the Hub; group/icon regions remain Hub-owned.
- A Unity project must include this package in its own build. Existing Unity binaries do not gain the receiver merely because Hub can launch them.
