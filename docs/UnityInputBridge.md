# Unity input bridge integration guide

## Purpose

Unity is embedded as a background wallpaper, behind Explorer and the Hub overlay. It is not the Windows hit-test target, so the Unity Player's native mouse input does not receive pointer events that Hub/Explorer already received. The bridge keeps desktop hit testing in Hub and forwards only pointer input assigned to blank wallpaper into Unity's Input System.

## Components

- `DesktopShell/DesktopPointerInputEvent.cs`: shared Hub-side pointer event model.
- `DesktopHub/Services/UnityDesktopInputPipeServer.cs`: unique per-Player, current-user-only named-pipe sender and protocol v1 serializer.
- `DesktopHub/Services/DesktopWallpaperRenderer.cs`: creates the pipe before launching Unity, exports its name through `AWESOMEWALLPAPER_UNITY_INPUT_PIPE`, and maps screen coordinates into the Unity child client rectangle.
- `DesktopShell/DesktopOverlayProbe.cs`: applies two pointer policies. With the overlay visible, groups and managed icons remain Hub-owned; Unity gets hover and a short left click only. With the overlay hidden, Unity can receive the full blank-desktop pointer stream.
- `DesktopHub/MainWindow.xaml`: opt-in **Forward blank desktop input to Unity** control, enabled only while the Unity wallpaper and desktop overlay are active.
- `UnityDesktopLayerTest/UnityDesktopInputBridge/com.awesomewallpaper.desktop-input`: reusable local UPM package; receives events on a worker thread and queues Unity Input System state events from `Update`.

No global `SendInput` calls or OS-wide input hooks are used. Keyboard is intentionally outside the bridge.

## Input priority

- **Overlay visible:** Unity receives pointer movement and wheel events over blank desktop, plus left clicks that stay below a 6-pixel movement threshold. Crossing the threshold cancels the Unity button state; Hub keeps processing the marquee/drag. Right-click and middle-click remain with Hub/Windows. Group and managed icon hit regions never go to Unity.
- **Overlay hidden:** Unity receives all blank-desktop mouse buttons, wheel and drag input while the forwarding checkbox remains enabled.

Hiding the overlay changes the input policy but does not turn the bridge checkbox off. Showing it restores the restricted policy. Third-party desktop-layer widgets still need separate priority testing.

While the overlay is running, **Ctrl+Alt+H** toggles its visibility globally without opening or covering the desktop. The Hub's visibility button remains available. If another application already owns that hotkey, the Hub records the registration failure and the button can still be used.

## Reuse in another Unity project

1. In Unity Package Manager, choose **Add package from disk...** and select `UnityDesktopLayerTest/UnityDesktopInputBridge/com.awesomewallpaper.desktop-input/package.json`.
2. Ensure the Unity Input System package is installed and active. The package declares a minimum dependency and Unity resolves the project's compatible version.
3. Build a Windows x64 Standalone Player with the package included. The receiver self-initializes, so no scene prefab is required.
4. Launch the Player through DesktopHub's Unity wallpaper entry. The receiver is inert when `AWESOMEWALLPAPER_UNITY_INPUT_PIPE` is absent.
5. In the Hub's desktop group controls, start the overlay and enable **Forward blank desktop input to Unity**.
6. Check `DesktopHubInputReceiver.Instance.ConnectionStatus` and packet counters, then use ordinary `Mouse.current` or Input Actions in the scene.

The sample project already has a local `file:` dependency to the package. Unity Editor import and Player build still need to be performed on a machine with Unity installed.

## Protocol v1

UTF-8 newline-delimited messages over a named pipe:

`version|sequence|kind|button|normalizedX|normalizedY|buttonsMask|wheelX|wheelY|timestamp`

| Field | Meaning |
|---|---|
| `version` | `1` |
| `sequence` | Increasing message sequence number |
| `kind` | Move=0, ButtonDown=1, ButtonUp=2, Wheel=3, Cancel=4, Leave=5 |
| `button` | None=0, Left=1, Right=2, Middle=3 |
| `normalizedX`, `normalizedY` | Position in child client area, top-left origin, each 0..1 |
| `buttonsMask` | Left=1, Right=2, Middle=4 |
| `wheelX`, `wheelY` | Windows wheel delta for this event |
| `timestamp` | Hub monotonic tick count in milliseconds |

Each event contains a complete button snapshot so the receiver can preserve held-button state. Unity coordinates are scaled to `Screen.width`/`Screen.height` and Y is inverted for Unity's bottom-left origin. Protocol changes should use a new version or an explicitly backward-compatible extension.

## Test procedure

1. Reopen the Unity sample in Unity 6000.4.7f1 and allow Package Manager to resolve the local package.
2. Build Windows x64. Launch DesktopHub and choose the Unity wallpaper, then start the desktop overlay.
3. Enable the input checkbox. Confirm its status reports that the pipe connected (and the Unity sample HUD shows `Connected`).
4. With the overlay visible, test blank-area hover, wheel and a short left click. Unity should receive them without changing overlay visibility.
5. With the overlay visible, drag past 6 pixels. Unity should cancel the click and receive no drag stream; Hub should keep the marquee/drag. Right-click should still open the desktop menu and not reach Unity.
6. Test a managed group/icon. Hub should own its interaction and Unity's event count should not increase for that sequence.
7. Hide the overlay with forwarding enabled. Unity should receive all mouse buttons, wheel and drag. Show it again and confirm the restricted policy returns.
8. Disable the checkbox while a button is held, stop the overlay, stop Unity, and close Hub. Confirm the Unity mouse state releases all buttons and Hub remains responsive.
9. Test Win+D, Explorer restart, display resize, and DPI change. Record actual results separately.

## Desktop occlusion and frame-rate reduction

The Hub reports `desktop_visibility` independently of the PC/media forwarding setting. It scans visible opaque windows once per second and marks the desktop occluded only when every monitor work area is covered. In Unity, subscribe to `UnityDesktopStateReceiver.DesktopOcclusionChanged` or read `HasDesktopOcclusionState` / `IsDesktopOccluded`. The package automatically caps the Player at 1 FPS while occluded and restores the prior frame-rate and v-sync settings when visible. Set `DesktopHubOcclusionFrameLimiter.OccludedTargetFrameRate` to customize or `AutomaticFrameLimitEnabled = false` to turn off automatic limiting. It greatly reduces Unity update/render frequency but does not freeze the scene. The Hub records per-process CPU, working-set, and private-memory samples every five seconds in `%LOCALAPPDATA%\AwesomeWallpaper\Logs\unity-occlusion-resources-*.csv`; this measures the result. Allocated Unity scene memory is not normally released just because the desktop is covered.

## Policy comparison

The alternative render-only policy and its trade-offs are documented in [UnityOcclusionPolicies.md](UnityOcclusionPolicies.md). The Hub currently uses only the whole-frame 1 FPS cap; render-only pacing is not yet implemented as a selectable option.

## Current verification

- Hub and DesktopShell compile: **success**.
- Unity package import/build: **not verified here**.
- Unity Player receives bridge input: **not verified on target desktop yet**.
- The initial full-input bridge: user observed button counters and cube interaction; **success**.
- New visible-overlay restricted policy and drag cancellation: **implemented, needs user verification**.
- Keyboard input: intentionally not implemented.

The API queue accepting events is not sufficient evidence by itself: verify the sample's actual `Mouse.current` button transitions and interaction on the desktop.
