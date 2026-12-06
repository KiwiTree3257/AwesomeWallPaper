# UnityDesktopLayerTest — Results and status

## Desktop occlusion signal (implemented; current Player performance needs a fresh build check)

DesktopHub now checks once per second whether visible opaque application windows cover every monitor work area and sends state transitions to Unity over the existing state pipe as `type: desktop_visibility`. This signal does not depend on the PC/media forwarding checkbox. `UnityDesktopStateReceiver` exposes `HasDesktopOcclusionState`, `IsDesktopOccluded`, and `DesktopOcclusionChanged`. The reusable package automatically lowers the Player to 1 FPS while covered and restores its previous target frame rate and v-sync setting when visible; the cap can be configured through `DesktopHubOcclusionFrameLimiter` static properties. The Hub records five-second process CPU, working-set, and private-memory samples, displays a rolling five-minute graph on the Overview page only while Unity is running, and retains the CSV log under the user's local application data. Unity scene memory is expected to remain allocated while only its frame rate is limited.

### Initial occlusion resource sample supplied by the user

The CSV `unity-occlusion-resources-20261206-065555.csv` shows a clear preliminary CPU reduction. Stable visible samples were about 13.5–20.3% of total system CPU; stable covered samples were about 0.08–0.39%. Several samples near visibility transitions spiked (up to 16.2%), so transition samples should not be treated as steady-state. The sample does not yet establish a repeatable memory reduction: after Unity's initial memory growth, working set stayed around 598–621 MB and private memory around 1007–1095 MB, with a later drop that may reflect runtime cleanup rather than occlusion itself. CPU reduction is **observed on the user's PC**; a causal or repeatable memory reduction remains **unverified**.

## Scope

This is a separate Unity Standalone integration probe. The original `DesktopLayerTest` and `docs/Results.md` remain intact. The host embeds a Unity Player window under a native host HWND, then puts that host in the previously tested RaisedDesktopLayer position. The user supplied an ignored Unity project and standalone build under this test directory; those binaries are not tracked in Git.

### Follow-up resource check — 2026-12-06 11:26–11:29 KST

The latest CSVs `unity-occlusion-resources-20261206-112631.csv` and `...-112819.csv` report `desktop_occluded=true` for every sample, while Unity process CPU remains about 19–23% of total system capacity. This shows the Hub's geometric detector is reporting covered; it does **not** confirm that the Unity-side limiter is present or active.

The launched Player was `UnityDesktopLayerTest/UnityBuild/InputStateProbe/3DWallPaper.exe` (timestamp 06:55 KST). The current UPM sources `DesktopHubStateReceiver.cs` and `DesktopHubOcclusionFrameLimiter.cs` were last changed around 11:01–11:03 KST. The run therefore used a Player built before the current automatic limiter source and is not a valid measurement of that implementation. Rebuild the Windows x64 Player from `UnityDesktopLayerTest/UnitySample/3DWallPaper` after package resolution, then relaunch it through DesktopHub and repeat visible/covered sampling. If CPU remains high in a fresh build, inspect the Player log and add an explicit Unity-side acknowledgement of limiter state before changing the coverage detector.

### Follow-up after rebuilding the Player — 2026-12-06 11:34–11:37 KST

The next CSVs continued to classify every sample as covered. In `unity-occlusion-resources-20261206-113450.csv`, CPU fell from a startup sample of 6.34% to 0.26–0.50% for the following samples, confirming the rebuilt Player's frame limiter was applying. The persistent `true` state explains why it remained at 1 FPS after the user expected the desktop to be visible. The detector has since been changed to consider only top-level Z-order windows above Progman and to fail open if it cannot find the desktop boundary. This correction is **built but not yet runtime-verified**.

The startup log `unity-startup-20261206-113700-391-28388.log` records video playback starting twice; the media position advanced from about 0.08s to 0.22s and the host was placed between `SHELLDLL_DefView` and WorkerW. This confirms the media decoder advanced and the structural layer order matched, but does not prove video pixels were visible. Unity was selected again at 11:37:10, so this log does not contain a sustained video-only visual check. The renderer now waits for `MediaOpened`, checks that a video frame size exists, and positions/shows the child render HWND before reporting ready. That change is **built but not yet runtime-verified**.

## Current implementation status

| Item | Status | Notes |
|---|---|---|
| New x64 WPF host project | Build success | `dotnet build DesktopLayerTest.sln` succeeds with 0 warnings and 0 errors |
| RaisedDesktopLayer host HWND | Success on observed shell | Host HWND is created and placed between DefView and WorkerW; API/sibling checks pass |
| Direct `-parentHWND <host HWND>` path | Success on tested PC | Visible Unity output and animation confirmed by user; graphics-ready bit, resize calls, shell Z-order, resolution refresh and Explorer re-host logged successfully |
| Delayed `-parentHWND <host HWND> delayed` + `SetParent` path | First run: visual failure; corrected arguments need rerun | Original run omitted the HWND argument, then found a Unity HWND and SetParent succeeded while graphics-ready bit remained 0 at discovery |
| Unity animation / actual rendering | Success in direct mode; delayed failed | User confirms normal visible output and animation in direct mode; delayed showed no output |
| Icon input, desktop menus, foreground Z-order | Success in direct mode | User reports the one-pass desktop interaction checks all worked |
| Win+D | Success in direct mode | User reports normal hide/restore behavior |
| Explorer restart recovery | Success in direct mode on this run | New Progman/DefView/WorkerW handles were found; new host placed correctly and Unity relaunched with graphics-ready bit true |
| Resolution change and restore | Success in direct mode on this run | Log records 1680×1050 and restored 1920×1080; host and Unity `SetWindowPos` both succeeded after each change |
| DPI, performance | Unverified for Unity | This run used 96 DPI (100%); prior 120% validation was for the GDI probe, not Unity. No performance measurement recorded |
| Unity clean process exit | Failed / unresolved | `WM_CLOSE` and Unity-managed `Application.Quit(0)` both ended with the same `0xC0000005` in `UnityPlayer.dll`; during Explorer recovery the old Player exceeded the graceful-close timeout and was force-terminated |

## Connection approaches

### Direct parent at launch

The host first creates and places its native host HWND. It starts the selected Standalone EXE with `-parentHWND <decimal HWND>`, plus windowed resolution and a dedicated `-logFile`. The harness discovers the Unity HWND in the host's child tree and logs parent, owner, styles, visibility, DPI context, `GWLP_USERDATA`, shell sibling order, and Unity process ID. It does not call `SetParent` again in this mode.

### Delayed parent and `SetParent`

The intended Unity 6000-series invocation is `-parentHWND <host HWND> delayed`. Unity starts hidden; the host finds the Player's top-level HWND by process ID, sets `WS_CHILD` and clears `WS_POPUP` before `SetParent`, then places it inside the host HWND. The harness records API return values and resulting HWND state. A successful API call is not a rendering verdict.

Unity's documentation describes both direct HWND parenting and the delayed hidden-start approach. It also states that `GWLP_USERDATA` bit 0 indicates graphics initialization and that resizing is safe after that bit is set. The harness waits for this bit before resizing the Unity HWND. Windows warns that cross-process `SetParent` across different DPI awareness modes can reset the child process's DPI mode; the harness captures both host and Player HWND DPI contexts for comparison.

## Test environment and results

The user supplied a Unity project under `UnityDesktopLayerTest\UnitySample\3DWallPaper` and its Windows Player under `UnityDesktopLayerTest\UnityBuild`. The project reports Editor `6000.4.7f1 (f3c3c4248748)`. The output contains `3DWallPaper.exe`, `3DWallPaper_Data`, `UnityPlayer.dll`, and the Mono runtime folder; the EXE and DLL product versions agree with the project version. `CubeAnimation.cs` rotates its object continuously.

The pasted C# `CS0246` errors refer to files in `Library\PackageCache` and are not a Unity Player runtime log. Unity Editor had added its generated `Assembly-CSharp.csproj` plus Unity solution folders to `DesktopLayerTest.sln`; attempting to build that generated project from the desktop harness solution caused Unity package-cache sources to be compiled without Unity's build pipeline. I removed only the Unity-generated project/folder entries from the harness solution; the actual Unity project and build files were left untouched. The WPF project also explicitly excludes its nested `UnitySample` and `UnityBuild` folders from SDK file globs. After separating those projects, `dotnet build DesktopLayerTest.sln` succeeds with 0 warnings and 0 errors. Build Unity Players through Unity Editor Build Profiles/Build, not by compiling its generated `Assembly-CSharp.csproj` with dotnet.

An initial attempt to open the host GUI produced a live process but no discoverable WPF main-window handle; no Unity Player was launched and no desktop host HWND was created. That process was closed. Startup-stage and unhandled-exception logging has since been added. Run the host from the user's visible PowerShell terminal (`dotnet run --project .\UnityDesktopLayerTest\UnityDesktopLayerTest.csproj`) and check the JSONL if the UI still does not appear. This host-window startup issue is separate from Unity rendering and leaves the Unity runtime tests unstarted.

### Host HWND creation failure and follow-up fix

In `UnityDesktopLayerTest-20261204-173636.jsonl`, Progman, direct-child `SHELLDLL_DefView`, and the visible WorkerW were found successfully, all reporting PMv2. Both launch modes then failed at `CreateWindowEx(host)` with Win32 error 1407. The host was changed to create its registered class by the atom returned from `RegisterClassEx` and to log the registration details. The next run successfully created and placed the host HWND; this part is now confirmed.

### First Unity runtime comparison: `UnityDesktopLayerTest-20261204-174410.jsonl`

The host was placed between DefView and WorkerW with `ApiAndOrderSucceeded=true`. In direct-parent mode the Unity `UnityWndClass` HWND parent matched the host. Unity's `GWLP_USERDATA` graphics-ready bit became 1; the 800×450 and 1920×1080 size toggles returned success and preserved the shell siblings. The user reports direct mode's visible output and drag/resize behavior were normal.

In delayed mode, `SetParent` returned error 0 and the Unity HWND parent matched the host, but at discovery `GWLP_USERDATA=0`, the graphics-ready bit was false, and no later graphics-ready snapshot was logged. The user observed no Unity logo/splash or scene. The launch arguments in this first run were `-parentHWND delayed` without the host HWND. Unity 6000-series documentation specifies the delayed form with the HWND preceding `delayed`; the harness has been corrected to pass that handle. This is a strong syntax mismatch candidate, not yet confirmed as the sole cause; rerun delayed mode before deciding it is unsupported.

The Unity Player logs identify Direct3D 12 on an NVIDIA GeForce RTX 3060, so the actual rendering backend for both first-run modes was D3D12, despite the earlier suggested D3D11 test configuration. Both direct and delayed Player shutdowns returned `-1073741819` (`0xC0000005`, access violation) after normal-looking Unity cleanup messages. The Stop path was sending `WM_CLOSE` and also calling `CloseMainWindow`, which could deliver duplicate close requests; it now sends one close request and only falls back to `CloseMainWindow` if posting fails. The corrected delayed arguments and single-close change both need a new runtime pass. The shell host was detached and removed afterward.

### Corrected delayed rerun: `UnityDesktopLayerTest-20261204-180445.jsonl`

The delayed launch arguments now include the correct host HWND followed by `delayed`, so the earlier argument omission is ruled out as the only explanation. The direct-parent run again reported the graphics-ready bit, successful Unity resize API calls, and preserved shell sibling order; the user had previously confirmed its visible output. In delayed mode, `SetParent` returned success and the Unity HWND's parent became the raised host, but the window remained with an empty title, `GWLP_USERDATA=0`, and `graphicsReadyBit=false`; both `SetWindowPos` resize calls for the Unity HWND returned false. The user again saw no logo or scene. The Player log shows D3D12 device initialization and normal engine/input initialization, so Unity starts its graphics subsystem, but that is not evidence that a frame was presented or that the scene rendered. This points to a child-window/graphics-ready/attachment problem after startup rather than failure to launch Unity or create a D3D12 device. The delayed mode is currently a **Failed visual integration test on this PC**; no cause is proven.

Both direct and delayed stop requests in this run ended with `0xC0000005` after Unity cleanup messages. Desktop host cleanup completed, but graceful Unity shutdown remains **Failed / unresolved** and must not be reported as a clean process exit.

### One-pass direct validation: `UnityDesktopLayerTest-20261204-181223.jsonl`

The user reports all visible checklist items worked normally. The log confirms that the Unity window was parented to the raised host, `GWLP_USERDATA` reached `0x1`, the graphics-ready snapshot was recorded, and both 800×450/full-screen resize calls succeeded. The user-confirmed checks include animation, icon click/drag, desktop menus, ordinary-window covering, and Win+D. During the resolution test the display changed from 1920×1080 to 1680×1050 and back; both host and Unity resize calls succeeded on each notification. On Explorer restart, the shell handles changed, the host was placed in the new hierarchy, and a new Player reached graphics-ready; the user confirmed the desktop image recovered.

Two process-lifecycle details remain visible in this otherwise successful pass: the old Player during Explorer recovery did not close within the graceful-close timeout and was force-terminated (logged exit code `-1`); the final Stop ended with `0xC0000005`. The desktop was restored, but a clean Unity process exit is not yet established. The run used Windows build 26300, Unity 6000.4.7f1, D3D12 / RTX 3060 per prior Player logs, one 1920×1080 primary display, and 96 DPI (100%).

### Unparented Player baseline: 2026-12-04 18:33

The same Player EXE was launched directly, without `-parentHWND` or the WPF host. Windows recorded Event ID 1000/1001 with `3DWallPaper.exe` faulting in `UnityPlayer.dll`, `0xC0000005`, offset `0x0000000000107ae1` (PID `0x53C8`). Its default Player log recorded D3D12 initialization and normal input startup. The fault therefore reproduces outside the desktop-layer host; RaisedDesktopLayer/SetParent is not required to trigger it. The visible-window state and exact user action preceding the fault were not recorded, so this confirms an unparented Player crash, not specifically that closing an ordinary standalone window caused it.

### Shutdown fault assessment

Windows Application Error / WER events for the repeated Stop attempts report `3DWallPaper.exe` crashing in `UnityPlayer.dll`, exception `0xC0000005`, fault offset `0x0000000000107ae1`, Player/UnityPlayer version `6000.4.7.50116`. The same faulting module and offset recur in the 18:05 and 18:15 hosted Stop attempts and in the 18:33 unparented Player run. The Unity Player text log prints normal-looking engine/input cleanup before the hosted Stop faults, but Event ID 1000/1001 proves the process then faults. This is stronger evidence than the process exit code alone; it still does not identify the failing function without a symbolized crash dump.

The current host sends `WM_CLOSE` directly to the Unity child HWND, waits seven seconds, and then kills the Player process tree if it did not exit. This follows the Windows close-message contract, but the repeatable fault inside `UnityPlayer.dll` makes the Player shutdown path the leading area to investigate. It does not prove that `WM_CLOSE`, desktop parenting, or D3D12 alone is the cause. In the Explorer-restart case the old child HWND was already unavailable, so the host could not post `WM_CLOSE`; the seven-second wait expired and the selected process tree was force-terminated. The shell and new Unity session were recovered successfully.

#### Is it a release blocker?

It is **not a blocker for the desktop-layer rendering proof or for selecting direct `-parentHWND` on this PC**: the process terminates, the wallpaper host is removed, and the desktop returns. It **is a reliability defect to resolve or consciously accept before product release**. Repeated application-crash events are undesirable even if no dialog appeared; Explorer recovery also currently depends on forced process termination in this case. A wallpaper generally has no unsaved user document, which lowers data-loss risk, but does not make a crashing shutdown healthy.

#### Likelihood and shortest diagnostic path

Resolution is feasible to investigate, with a reasonable chance of isolating a workaround, but a code-level fix cannot be promised without a dump or a controlled comparison. Use these tests in order:

1. **Unparented Player baseline — completed:** launch the same EXE without `-parentHWND`. It reproduced the same `UnityPlayer.dll` access violation at the same offset. The desktop-layer parent is not required for the fault, though the exact close action was not captured.
2. **Unity-managed quit — completed; same crash:** the named-pipe request reached `UnityQuitBridge`, which logged that it called `Application.Quit(0)`. The Player then ended with `0xC0000005`; WER again reports `UnityPlayer.dll` offset `0x0000000000107ae1`. This rules out the host's `WM_CLOSE` message as the sole cause. The run used D3D12, so it does not yet isolate graphics-backend teardown.
3. **D3D11 backend comparison — completed, same crash:** `UnityDesktopLayerTest-20261204-192018.jsonl` records `forceD3D11=true`; the Player log explicitly says `Forcing GfxDevice: Direct3D 11` and reports Direct3D 11.0 / feature level 11.1 on the RTX 3060. The quit pipe and `Application.Quit(0)` were both confirmed. The Player still exited with `0xC0000005`; WER Event ID 1000 again names `UnityPlayer.dll`, offset `0x0000000000107ae1` (report ID `4d7afc0a-9c12-4bb8-acbb-79b88508e895`). D3D11 therefore does not avoid this fault. The shared fault offset across D3D12 and D3D11 points away from a D3D12-only shutdown fault, but does not identify the bad function or rule out a shared Unity teardown path.
4. **Crash dump — next:** the latest WER event lists a temporary `.dmp`, but that temp file is no longer present; reading its archived report directory returned Access Denied. WinDbg/CDB is not installed in the current environment. The fault offset alone cannot identify the faulty function. Do not change global system settings or registry configuration just to collect another dump; use an accessible archived dump if the user can provide one, or arrange a debugger/dump workflow separately.

Unity's Windows integration guidance describes the external Standalone build with `-parentHWND` as the easier integration route and also documents Unity as a Library for applications that need lifecycle control. Unity as a Library is a larger architectural alternative, not a required response to this single shutdown fault. The current test deliberately uses a separate Player process; changing to Unity as a Library would increase integration cost and should only be considered if a managed quit bridge and supported external-Player behavior cannot provide acceptable lifecycle reliability.

Unity runtime results are mixed: direct mode passed visible integration on this PC; delayed mode failed visual integration. Unparented, managed-quit, D3D12, and D3D11 runs all show the same UnityPlayer access-violation signature. D3D11 did not fix it. Further root-cause identification requires the WER dump plus a native debugger; the dump is not currently accessible.

Record actual Windows build, Unity Editor version, scripting backend, architecture, graphics API, resolution, scale, launch mode, process ID, Unity HWND, parent HWND, styles, DPI context, Player log, visual rendering, icon interactions, ordinary-window covering, Win+D, Explorer recovery, stop/exit cleanup, and any measured performance counters. Do not fill unobserved values by inference.

## Next test procedure

1. In the Unity Editor already open for `UnityDesktopLayerTest\UnitySample\3DWallPaper`, wait for script import/compilation and confirm `UnityQuitBridge` is attached to the Cube in `SampleScene`.
2. Choose **Desktop Layer Test → Build Quit Probe**. It builds the Windows x64 Player to `UnityDesktopLayerTest\UnityBuild\QuitProbe\3DWallPaper.exe`; the existing `UnityBuild\3DWallPaper.exe` remains untouched. The host's **Auto-find** button selects the newest valid build.
3. The D3D12 and D3D11 managed-quit checks are complete; both fault at the same offset. The next step is native dump analysis, but the WER temporary dump is gone, the archive is access-denied, and WinDbg/CDB is not installed in the current environment. Continue only when an archived `.dmp` is available or a debugger/dump workflow is provided.
5. Keep delayed mode as a failed visual comparison. Once shutdown behavior is understood, proceed to reusable Unity host lifecycle integration, then performance and multi-monitor validation.

## Player executable discovery

The host auto-selects the newest valid standalone Player found in conventional output folders. It does not search the Unity project's `Library` or package cache, and it validates the adjacent `_Data` folder and `UnityPlayer.dll` so editor/helper executables are not selected as the Player. If the build is elsewhere, press **Auto-find** and select its containing folder; use **찾기...** to choose the EXE directly. Discovery is a convenience only: the selected path and Player log should still be checked before testing.

## Sources and implementation provenance

- The shell placement sequence was implemented independently for this probe, following the repository's observed RaisedDesktopLayer behavior. The original project files are not linked or modified.
- Unity command line: [Unity Player command line arguments](https://docs.unity.com/en-us/engine/6000.0/manual/unity-editor/command-line-arguments/player).
- Unity Windows embedding: [Integrate Unity into Windows applications](https://docs.unity.com/en-us/engine/6000.0/manual/platform-specific/windows/unityasa-library).
- Unity quit API: [Application.Quit](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Application.Quit.html).
- Microsoft close-message behavior: [WM_CLOSE](https://learn.microsoft.com/en-us/windows/desktop/winmsg/wm-close).
- Microsoft per-application crash-dump collection: [Collecting User-Mode Dumps](https://learn.microsoft.com/en-us/windows/win32/wer/collecting-user-mode-dumps).
- Microsoft parent/style/DPI behavior: [SetParent](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setparent).

## Recommendation

Use direct `-parentHWND` as the selected integration approach for this PC and this Unity build. It passed the visible rendering, desktop interaction, resize, resolution change, Win+D, and Explorer re-host checks. The corrected delayed `SetParent` mode is a failed visual comparison here and does not need to be fixed for this route. Treat process shutdown as a separate unresolved issue because Unity returned `0xC0000005` and Explorer recovery required force termination. Other Windows versions, Unity DPI scaling beyond 100%, multi-monitor setups, and performance remain unverified.
