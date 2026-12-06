# Unity desktop occlusion policies

The implementation map and API list live in [ProjectHandoff.md](ProjectHandoff.md). This note describes the detection model and the two policies to keep distinct.

## Current policy: lower the whole Player frame rate

`DesktopHub.Services.DesktopOcclusionDetector` in the Hub estimates coverage from top-level window rectangles and monitor work areas. It walks top-level windows in Z-order and stops at Progman, so windows behind the desktop no longer count as occluders. It skips hidden/minimized/cloaked windows, the shell and the Hub/Unity processes, and common transparent window styles. If Progman cannot be found in that order, it returns visible (fail-open) instead of holding Unity at the reduced rate indefinitely. It reports covered only when the visible opaque rectangles above the desktop geometrically cover every monitor work area. The check runs about once a second. The Hub sends state transitions on its Unity state pipe; it does not depend on PC/media forwarding being enabled.

The Unity package component `DesktopHubOcclusionFrameLimiter` saves `Application.targetFrameRate` and `QualitySettings.vSyncCount`, sets vSync to 0 and applies a configurable `Application.targetFrameRate` while covered (default 1 FPS), then restores the saved values when visible or disabled. Unity continues running at a very low rate; this is not a pause. Unity time-based updates, animations, input response, and application logic may become slow. Scene assets remain allocated, so memory usually does not fall as a direct result.

Use this when lowering both Player update and render cadence is acceptable. If the Unity app changes its own frame settings while the limiter is active, the component's saved settings can become stale; establish which component owns those settings before integrating it into a larger Unity product.

## Alternative policy: render less often, keep the Player loop

Unity's `UnityEngine.Rendering.OnDemandRendering.renderFrameInterval` controls how often Unity renders relative to its normal frame cadence. For example, an interval of 6 renders every sixth frame; setting it back to 0 or 1 restores normal render scheduling. This is an API-level alternative, not a Hub option implemented in the current product. It may preserve update-side simulation more smoothly than lowering the whole frame rate, but can leave CPU-heavy `Update`, physics, audio, or background work running. It must be measured in the target Unity content and version. [Unity 6 API reference](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Rendering.OnDemandRendering-renderFrameInterval.html)

| Concern | Whole Player frame-rate cap (current) | Render interval (candidate) |
|---|---|---|
| Unity update cadence | Reduced with target FPS | Normally continues at Player cadence |
| Render cadence | Reduced | Reduced independently |
| Simulation/animation | Can slow | Can continue, but rendered motion appears in larger steps |
| Likely CPU reduction | Includes much update work; measure | Mostly render work; script/physics CPU may remain |
| State restoration | Current component stores/restores target FPS and vSync | A future component must store/restore the prior interval |
| Product verification | Implemented; user observed CPU reduction on their PC | Not implemented or measured in this product |

## Detection and measurement limits

The implementation uses `EnumDisplayMonitors`/`GetMonitorInfoW` for monitor work areas; `EnumWindows`, `IsWindowVisible`, and `IsIconic` for candidate top-level windows; `GetClassNameW` and `GetWindowLongPtrW` for shell/style filtering; `GetLayeredWindowAttributes` for common color-key/alpha layers; and `DwmGetWindowAttribute` with `DWMWA_CLOAKED` and `DWMWA_EXTENDED_FRAME_BOUNDS` for DWM state and visible frame bounds. `GetWindowRect` is a fallback if DWM bounds are unavailable. Microsoft notes that `GetWindowRect` is DPI-virtualized, while `DWMWA_EXTENDED_FRAME_BOUNDS` is not DPI adjusted; keep these coordinate spaces aligned when changing the detector or process DPI context. [DWM attributes](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwmwindowattribute), [DwmGetWindowAttribute](https://learn.microsoft.com/en-us/windows/desktop/api/Dwmapi/nf-dwmapi-dwmgetwindowattribute), [GetWindowRect](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getwindowrect).

This is a geometric heuristic, not a DWM per-pixel occlusion query. It cannot determine alpha composition, irregular window regions, video holes, or the actual final composed visibility. Window styles, tool windows, and unusual shell surfaces can also cause false positives or misses. Treat `desktopOccluded` as a performance hint; expose a disable/override setting in a production wallpaper engine if false detection would harm behavior. Cross-monitor and mixed-DPI coverage still needs explicit testing before making a general compatibility claim.

The Hub stores Unity process CPU, working set, and private memory samples every five seconds in `%LOCALAPPDATA%\\AwesomeWallpaper\\Logs\\unity-occlusion-resources-*.csv`. Compare stable visible and covered windows, excluding transition spikes. CPU reduction has been observed in a supplied user run. The provided sample did not establish a repeatable memory reduction; process memory can remain stable because Unity retains assets. The visual state, CPU, and memory are separate outcomes.
