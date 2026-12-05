# Unity desktop input routing decision

## Decision

For an interactive desktop wallpaper, DesktopHub will own desktop hit-testing and route eligible pointer events to a Unity-side adapter over a per-user local IPC channel. The Unity adapter will queue those events into Unity's Input System on Unity's main thread. Unity's native Input System remains the API used by scenes and gameplay code; Hub becomes the input source for the desktop-wallpaper mode.

Do not rely on Unity's native window receiving ordinary hardware mouse messages while it is embedded behind Explorer and the Hub desktop input layer. Do not use global `SendInput` injection as the bridge.

## Why

The Unity build uses `-parentHWND` and has already been validated as a background rendering child. That option embeds the Player window; Unity's documentation does not promise that mouse events intercepted by a different HWND will be forwarded to it. [Unity's Windows Player command-line documentation](https://docs.unity.cn/Manual/PlayerCommandLineArguments.html) describes `-parentHWND` as embedding behavior.

Windows ordinarily sends a mouse message to the window under the pointer. `SetCapture` redirects messages to the capturing window while a button is held. In this project, the full-desktop Hub input HWND is above the desktop and its WndProc forwards pointer messages to the Hub's GDI overlay HWND; it never forwards them to the Unity HWND. When that overlay is stopped, Explorer's desktop icon view remains above the wallpaper child and receives desktop mouse input. [Microsoft's mouse input overview](https://learn.microsoft.com/en-us/windows/win32/inputdev/about-mouse-input) documents hit-target delivery and mouse capture.

`Application.runInBackground` only keeps Unity's player loop running after focus loss; it does not change Windows hit-testing or transfer input ownership. Unity's Input System also applies its `backgroundBehavior` when focus changes; its default is `ResetAndDisableNonBackgroundDevices`. The desktop test must account for both facts. [Unity Player settings](https://docs.unity.cn/6000.0/Documentation/Manual/playersettings-windows.html), [InputSettings 1.19](https://docs.unity.cn/Packages/com.unity.inputsystem%401.19/api/UnityEngine.InputSystem.InputSettings.html), and [BackgroundBehavior 1.19](https://docs.unity.cn/Packages/com.unity.inputsystem%401.19/api/UnityEngine.InputSystem.InputSettings.BackgroundBehavior.html).

Unity exposes `InputSystem.QueueStateEvent` for queueing a state update for a device. This provides a supported Unity-side endpoint for Hub-provided position/button state. The queue will be fed from Unity's main thread after IPC messages are received. [InputSystem 1.19 event documentation](https://docs.unity.cn/Packages/com.unity.inputsystem%401.19/manual/Events.html).

## Compared approaches

| Approach | Assessment for this product |
|---|---|
| Unity native window receives desktop mouse directly | Not reliable in this window order. Explorer and Hub are the hit-test targets in front of the wallpaper HWND. `runInBackground` does not alter this. |
| Hub calls `SendMessage` with `WM_MOUSE*` to the Unity HWND | Not selected. It fabricates window messages rather than delivering device input; it may not reach the Input System's native input backend and bypasses the OS's intended pointer routing/capture semantics. It can be a throwaway diagnostic, not the product contract. |
| Hub calls `SendInput` | Not selected. It injects system-wide input based on global cursor/focus and can activate or affect unrelated windows and desktop icons. It does not target the Unity process. |
| Hub-owned input routing over named pipe; Unity queues Input System events | Selected. The Hub already owns the actual desktop pointer target and can arbitrate between groups/icons and wallpaper. Unity scene code continues to consume normal Input System devices/actions. |

## Ownership and routing rules

1. In normal desktop mode, Hub handles groups and icons exactly as it does now. Unity receives no pointer events.
2. In an explicit wallpaper-interaction mode, a pointer sequence that starts on blank wallpaper is assigned to Unity. Hub streams movement, button down/up, wheel, and cancellation until that sequence ends.
3. A sequence that starts on a group or icon remains owned by Hub through release, even if the cursor moves elsewhere. This preserves drag/drop and prevents double delivery.
4. Right-click on a group/icon remains Hub/Shell behavior. Right-click on blank wallpaper can be routed to Unity in interaction mode.
5. If Unity exits, the pipe disconnects, or a state message is malformed, Hub drops that Unity route and continues desktop interaction without blocking its UI thread.
6. Unity maps the incoming desktop coordinate into its Player surface, processes IPC snapshots on its main thread, queues mouse state, and releases all held buttons on disconnect or mode change.

The first implementation should cover mouse position, left/right/middle buttons, wheel, drag capture, pointer cancellation, and a monotonically increasing sequence number. Keyboard input is a separate decision because desktop shortcuts and shell commands must remain with Windows.

## Background Input System configuration

The diagnostic Unity Player must set `Application.runInBackground = true`. For injected desktop pointer state, configure the Input System background behavior to `IgnoreFocus` in this diagnostic Player so loss of keyboard focus does not disable the mouse device that receives Hub events. This setting applies only to the dedicated desktop-interaction Player/test; normal Unity games may want the default focus behavior. Hub still routes only the event stream it owns; it does not subscribe to or globally duplicate raw hardware input.

## Validation gates

1. Run a normal focused Player and verify Unity's direct hardware-input probe.
2. Run the same build as the desktop child without the group overlay; verify that the native counter stalls, confirming Explorer's hit-test ownership.
3. Enable the Hub-to-Unity bridge and confirm the Unity Input System receives Hub-originated state events while the HUD reports background focus.
4. Test all three mouse buttons, wheel, drag, group/icon drag ownership, button-up after leaving the starting area, and disconnect/reset behavior.
5. Check that no event is delivered twice and that stopping Unity or the Hub immediately releases input ownership.

## Implementation status

The first Hub-to-Unity bridge implementation is now present, but it has **not yet been verified in a Unity Player on the user's desktop**. The Hub passes a unique current-user named-pipe name to each Unity process using `AWESOMEWALLPAPER_UNITY_INPUT_PIPE`. The Unity UPM package `UnityDesktopLayerTest/UnityDesktopInputBridge/com.awesomewallpaper.desktop-input` receives protocol v1 and calls `InputSystem.QueueStateEvent` on Unity's main thread. The Icon Grouping page exposes an opt-in checkbox for forwarding blank-desktop pointer input; managed icons and groups remain owned by Hub.

The Hub/WPF side builds successfully. Unity package compilation, actual mouse delivery, duplicate-input behavior, and disconnect behavior still require a Unity Editor import/build and desktop run. Therefore, input integration remains **unverified** until the validation gates below pass on the target Windows machine.

## Reuse in other Unity projects

Add the local UPM package from `UnityDesktopLayerTest/UnityDesktopInputBridge/com.awesomewallpaper.desktop-input` to the target Unity project's Package Manager, install/enable the Input System, and include the package in the Windows x64 Player build. The package requires no scene object and no reference to DesktopHub assemblies. It activates only when the Hub supplies its pipe environment variable. Projects read `Mouse.current` and Input Actions as usual. See the package README for the portable protocol and limits.

For a distributable setup, move this package to its own Git repository or publish it to a UPM registry, then pin a tag/version in each Unity project's `manifest.json`. The current relative `file:` dependency is only convenient for this monorepo.
