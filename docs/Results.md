# Integration test results

The first user run is recorded below. Each cell is a visual observation on that exact environment; it is not generalized to other builds. API calls returning success do not count as visual success.

| Placement | Renderer | Win 10 | Win 11 pre-24H2 | Win 11 24H2+ | Observed build 26300 | Icons and interaction | Rendering | Ordinary-window Z-order | Explorer recovery | Multi-monitor |
|---|---|---|---|---|---|---|---|---|---|---|
| WorkerW | WPF | Unverified | Unverified | Unverified | State 1 (correct full-size candidate; no output) | Success (icons remain interactive) | Failure (not visible) | Unverified | Unverified | Unverified |
| WorkerW | Win32 | Unverified | Unverified | Unverified | State 1 (correct full-size candidate; no output) | Success (icons remain interactive) | Failure (not visible) | Unverified | Unverified | Unverified |
| Progman direct | WPF | Unverified | Unverified | Unverified | State 1 (latest run; used HWND_BOTTOM after selecting the wrong DefView) | Success (icons remain interactive) | Failure (not visible) | Unverified | Unverified | Unverified |
| Progman direct | Win32 | Unverified | Unverified | Unverified | State 1 (latest run; used HWND_BOTTOM after selecting the wrong DefView) | Success (icons remain interactive) | Failure (not visible) | Unverified | Unverified | Unverified |
| RaisedDesktopLayer | WPF | Unverified | Unverified | Unverified | Failure (state 3; wrong layer) | Success (visible) | Unverified | Unverified | Unverified | Unverified |
| RaisedDesktopLayer | Win32 | Unverified | Unverified | Unverified | Success (behind icons; Z-order retained through resize and Explorer restart) | Success (icon and blank-desktop interaction user-reported) | Success (ordinary window covers test surface, user-reported) | Success (recovered twice in latest run) | Unverified | Unverified |
| Top-level HWND_BOTTOM | WPF | Unverified | Unverified | Unverified | Failure (state 3) | Success (visible) | Unverified | Unverified | Unverified | Unverified |
| Top-level HWND_BOTTOM | Win32 | Unverified | Unverified | Unverified | Failure (state 3) | Success (visible) | Unverified | Unverified | Unverified | Unverified |
| Any placement | DirectComposition | Unverified (renderer unavailable in this prototype) | Unverified (renderer unavailable in this prototype) | Unverified (renderer unavailable in this prototype) | Unverified | Unverified | Unverified | Unverified | Unverified |

Record the build, renderer, placement, monitor, result, and evidence in the app's Manual checks tab and save the JSONL log. Do not generalize a run on one build to other Windows releases.

## User run: Windows build 26300

Environment from `DesktopLayerTest-20261203-225532.jsonl`: Windows `10.0.26300.0`, .NET `10.0.15`, x64 process, Per-Monitor DPI awareness, one 1920 by 1080 display. The shell snapshot reports `WS_EX_NOREDIRECTIONBITMAP` on Progman and the `SHELLDLL_DefView` immediate parent as `CtrlNotifySink`.

The user observed three visual states:

| Placement / renderer | User observation | Assessment for behind-icon goal | API evidence |
|---|---|---|---|
| WorkerW / WPF and Win32 | State 1: no test surface; desktop and icons remain interactive | Failure: rendering was not visible | SetParent and SetWindowPos reported success in the log |
| Progman direct / WPF and Win32 | State 2: blank area blocks icon interaction while wallpaper remains visible | Failure: child area intercepts input without visible output | SetParent and SetWindowPos reported success in the log |
| Top-level HWND_BOTTOM / WPF and Win32 | State 3: visible surface covers icons and desktop | Failure as a behind-icon layer; expected comparison behavior | Win32 reported success. WPF was falsely marked unsuccessful by the old owner/parent check and went through fallback recovery |
| Any placement / DirectComposition | Renderer creation rejected as unsupported | Unverified; no DirectComposition window was created | Log records `NotSupportedException`, not a rendering result |

The JSONL manual-check entries remain Unverified because the UI checklist was not marked before saving. The observations above came from the user's direct report. Common scenarios such as icon context menu, Win+D, Explorer restart, resolution changes, and display topology changes remain Unverified.

The follow-up log from 23:15 confirms the same visual states. It also shows TopLevelBottom reported `ApiSucceeded=false` for WPF and Win32 despite successful `SetParent`/`SetWindowPos` calls. The cause was a validation bug: `GetAncestor(GA_PARENT)` excludes owners, but returns the desktop HWND for a top-level window, not NULL. The code now compares that result with `GetDesktopWindow()` when the requested parent is NULL. Microsoft's [GetAncestor documentation](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getancestor) defines the parent-only behavior.

The corrected 23:24 run reports TopLevelBottom WPF and Win32 as `ApiSucceeded=true`, with the desktop HWND as the expected parent and no fallback recovery. The user reports the visual state remains state 3. The test window is now 1920×1080 because all strategies are sized to the selected monitor rectangle; the log also records the resize toggle at 800×450 and back to 1920×1080. This full-monitor size is intentional for the Z-order comparison.

The 23:24 shell snapshot showed Progman has `WS_EX_NOREDIRECTIONBITMAP`, its child WorkerW `0x70916` covers 1920×1080, while the old WorkerW selector chose top-level WorkerW `0xE60672` at 136×39. The 23:34 run now selects `0x70916`; SetParent and SetWindowPos succeed, but WPF and Win32 still produce no visible output (state 1). Thus the old WorkerW run was invalid, while the corrected run shows that the raised-desktop WorkerW child alone still does not make these renderers visible.

Correction after tracing the complete 23:34 window tree: the first `SHELLDLL_DefView` record was from the open Explorer window (`0xCF08B6` under `CabinetWClass`), not the desktop. The actual desktop DefView was `0x30154`, a direct child of Progman `0x205A0`; the same Progman also owns WorkerW `0x70916`. As a result, that run's ProgmanDirect strategy fell back to `HWND_BOTTOM`. Its state 1 observation is valid for that run, but does not measure insertion relative to the desktop icons. Discovery now filters DefView candidates by their ancestor chain to Progman.

The 23:59 RaisedDesktopLayer run validates the structural placement for Win32 GDI: `ParentMatches`, `LayeredAttributesSet`, `ZOrderMatches`, and `ApiSucceeded` are true, with the test HWND between desktop DefView `0x30154` and WorkerW `0x70916`. The user directly reports icons remain in front and icon drag/left-click/right-click work. Two size changes preserve the same sibling order. WPF reports `LayeredAttributesSet=false`, `ZOrderMatches=false`, and `ApiSucceeded=false` on its first attempt, and the user observes state 3. The log checklist itself is still Unverified; the direct visual report is recorded separately.

## RaisedDesktopLayer user observation

The user reports that WPF renders as state 3 (covers the icons/desktop), while Win32 GDI renders behind the icons and permits icon drag, left-click, and right-click. This is the first reported visual success for the behind-icon goal. The report did not include a JSONL log, so API/Z-order fields and the other checklist items remain unverified.

The user initially reported that Toggle test size moved the Win32 window to the foreground (state 3). Code inspection identified the cause: resize called `SetWindowPos` with a null insertion-order handle and omitted `SWP_NOZORDER`, which requests the top of the Z order. The resize call now includes `SWP_NOZORDER` and logs adjacent siblings before/after. In `DesktopLayerTest-20261203-235940.jsonl`, Win32 placement has `ParentMatches=true`, `LayeredAttributesSet=true`, `ZOrderMatches=true`, and `ApiSucceeded=true`. Two resize operations (1920×1080 → 800×450 → 1920×1080) both report `ZOrderPreserved=true`, with SHELLDLL_DefView `0x30154` before and WorkerW `0x70916` after the test HWND on both sides of each resize. The user confirms the visual behavior is fixed. This is a successful proof of concept for Win32 GDI on this shell/build; it is not evidence yet for Unity, other renderers, or other Windows builds.

The same log records WPF's first RaisedDesktopLayer attempt as `LayeredAttributesSet=false`, `ZOrderMatches=false`, and `ApiSucceeded=false`; the following successful placement entries are Win32 GDI. The user reports WPF still appears as state 3. The manual checklist in the log remains entirely Unverified, so ordinary-window covering, Win+D, Explorer restart, resolution change, multi-monitor, and exit recovery have not been established.

One environment caveat: the 23:59 log reports process DPI awareness `1` (System aware), whereas the project manifest requests Per-Monitor V2 and earlier logs reported `2`. If launched with `dotnet path\DesktopLayerTest.dll`, the process is `dotnet.exe` and the application's embedded apphost manifest may not govern its DPI mode. Repeat the critical resize/render checks by launching the built `DesktopLayerTest.exe` directly (or using `dotnet run`, which uses the apphost) and verify the diagnostic line says Per-Monitor V2. The current success remains valid for the logged System-aware process, but DPI/mixed-monitor behavior stays unverified.

## Engineering assessment (not a runtime result)

| Method | Likely implementation effort | Maintenance outlook | Current decision |
|---|---|---|---|
| WorkerW | Medium | Depends on undocumented Explorer behavior; needs build-specific discovery and recovery | Candidate for primary experiment; do not adopt until measured |
| Progman direct | Medium to high | Tied to shell child ordering and renderer compatibility, especially on modern Windows | Candidate fallback experiment |
| RaisedDesktopLayer + Win32 GDI | Medium to high | Uses shell child ordering and layered HWND behavior; still needs build, DPI, GPU-renderer, input, and recovery coverage | Successful proof of concept on the observed build; current leading placement adapter candidate |
| Top-level HWND_BOTTOM | Low | Uses public window APIs, but does not provide a desktop surface contract | Comparison only |
| IDesktopWallpaper | Low for image settings | Official API, but does not host arbitrary application renderers | Not a placement method |
| Replacement shell | Very high | Owns the desktop surface but must replace shell experiences and session integration | Outside project scope |

## Overall progress assessment (2026-12-04)

| Area | Status | Evidence / remaining scope |
|---|---|---|
| Raised-desktop hierarchy discovery | Success on observed shell | Correct desktop DefView and WorkerW selected from Progman; one environment only |
| Win32 GDI placement and resize | Success on observed shell | Visible behind icons; API sibling order correct; two sizes preserve Z-order |
| Basic desktop interaction | User-reported success | Empty desktop right-click, icon click/drag, and ordinary-window covering were reported normal; latest saved checklist still has those rows as Unverified |
| WPF renderer | Failure for this method in the logged attempt | WPF's layered setup/API check failed and its visual state covers icons |
| Unity / D3D / DirectComposition | Unverified | No GPU renderer or Unity Standalone window tested |
| DPI scale transition | User-reported success | Earlier testing at DPI 100 and latest testing at DPI 120 both displayed normally; latest renderer HWND reports DPI 120 and Per-Monitor V2 |
| Multi-monitor | Excluded from current test scope | User does not use multiple monitors; no compatibility claim is made |
| Recovery and normal desktop scenarios | Success on this machine | Win+D, two Explorer recovery attempts, desktop interactions, app-exit restoration, and the user's resolution-change visual check are reported working |

**Technical verdict:** the desktop-layer method is now a credible core technology for the product, provided it is implemented as a replaceable Windows shell adapter. It is not ready to be treated as a single stable recipe for all Windows versions or renderers. Microsoft documents layered child HWND support, and Lively's implementation uses the raised-desktop arrangement, but Lively's maintainer has also reported input issues and hangs in some users while testing that approach ([discussion](https://github.com/lively-community/lively/discussions/3004)). This makes recovery and interaction testing essential before production use.

Recommended architecture: detect the live shell hierarchy rather than selecting by OS version alone; use RaisedDesktopLayer when the required Progman/DefView/WorkerW sibling chain is proven; keep classic WorkerW as a separate compatibility path; isolate placement from rendering and mouse-input policy. For Unity, first validate a real D3D11/DXGI renderer, then the actual Unity Standalone build. DirectComposition is a promising host-renderer path, but its target HWND must belong to the process creating the DComp target, so a separate manager cannot simply bind a target to Unity's external HWND.

For this user's current single-monitor machine, the planned manual checks are complete: DPI 100 and 120, display-resolution change, and restoration have been visually confirmed by the user. Multiple monitors are out of scope for this setup. Broader Windows-version compatibility, other rendering backends, and unrun combinations remain unverified. The diagnostics expose the UI-thread DPI awareness context, verify the Per-Monitor-V2 context explicitly, and include the context on each renderer HWND.

## Per-Monitor-V2 validation run

`DesktopLayerTest-20261204-160403.jsonl` reports build `10.0.26300.0`, .NET `10.0.15`, x64, and one 1920×1080 display. The process awareness is `2`, the UI thread context is `PerMonitorAwareV2` (`0x22`), and the Win32 GDI renderer HWND also reports Per-Monitor V2. This closes the launch-context discrepancy from the prior log; it does not test an actual DPI transition.

The run identifies desktop DefView `0x1022A` and WorkerW `0x10888` as Progman siblings and inserts Win32 GDI HWND `0x3017E` between them. `ParentMatches`, `LayeredAttributesSet`, `ZOrderMatches`, and `ApiSucceeded` are true. The 800×450 and 1920×1080 resize events both report `ZOrderPreserved=true` with the same adjacent shell HWNDs.

At save time, the user marked `Win+D 후 바탕화면 복귀` as Success and left 13 entries Unverified. In a follow-up, the user directly reported normal blank-desktop right-click, icon click/drag, and ordinary-window covering. Those observations are recorded as user-reported success, while the original JSONL remains unchanged and still records those checklist entries as Unverified.

## Explorer restart recovery validation procedure

The Explorer recovery handler has been updated to wait for the restarted shell, capture a fresh hierarchy, create a fresh placement strategy (so old Progman/DefView/WorkerW HWNDs are not reused), and retry up to five times. If Explorer destroyed the renderer HWND, the test renderer is recreated. This code compiles, but the recovery path has not yet been run on the user's desktop.

Run `DesktopLayerTest.exe`, select `RaisedDesktopLayer` + `Win32`, and create/place the test window. Keep the app open. Press Ctrl+Shift+Esc, find **Windows Explorer** under Processes, right-click it, and choose **Restart**. The taskbar/desktop may disappear briefly; wait for Explorer to return and give the harness several seconds to recover. Do not click Create/place during this wait. In the log, look for `Explorer restart notification received`, fresh `Desktop shell hierarchy` entries, and `Explorer recovery succeeded`. Confirm the wallpaper is visible and icons remain usable, then mark the Explorer-restart checklist item and save the JSONL. If recovery reports that retries were exhausted, save that log before manually clicking Create/place.

### Explorer restart result: two consecutive recoveries

In `DesktopLayerTest-20261204-161322.jsonl`, the user initiated two Explorer restarts at `16:12:41.730` and `16:13:09.099` local time (about 27 seconds apart). Both notifications were received. Explorer supplied new Progman/DefView/WorkerW handles; both times the old Win32 renderer HWND was gone, the harness created a replacement HWND, rediscovered the shell, and reported `Explorer recovery succeeded` on attempt 1 with `ParentMatches=true`, `ZOrderMatches=true`, and `ApiSucceeded=true`. The user reports icon actions remained normal after these restarts.

The installed Lively app then warned that Explorer had restarted twice within 30 seconds. The warning matches the two intentional Task Manager restarts and is not evidence that DesktopLayerTest crashed or restarted Explorer: this harness only receives `TaskbarCreated` and reattaches its test HWND. The manual checklist in this JSONL was left Unverified, so the user's follow-up observation is recorded separately. This confirms recovery twice on the observed build, but not recovery across other builds or monitor layouts.

## Final validation pass (Korean user guide)

Current leading combination: `RaisedDesktopLayer` + `Win32` (GDI). The user reports normal desktop blank-area right-click, icon click/drag, and ordinary windows covering the test window. `Win+D` and application-exit restoration have been reported successful. Explorer recovery succeeded twice on the observed Windows build. DPI 100 and DPI 120, and now the resolution-change display, have been visually confirmed by the user. Multi-monitor behavior is outside the user's current test scope.

1. Launch `DesktopLayerTest.exe`, select `RaisedDesktopLayer`, `Win32`, and the intended monitor, then choose **Create / place**. Record the current Scale percentage and resolution from Settings > System > Display. Check the startup diagnostic says `Per-Monitor-V2=VERIFIED`.
2. **Resolution test:** press `Win+I` > **System** > **Display** > **Display resolution**. Choose an available alternate resolution and apply/keep it. Check that the test surface covers the intended area, renders without blank/black regions, and leaves icon interaction normal. Restore the resolution marked **Recommended** and check again. Lower non-native resolutions can look blurry; record blur separately from a layer/render failure.
3. Save the log and record the observed result. Other manual checks have already been reported successful for this machine; multi-monitor behavior is outside the user's current scope.
4. The user has already confirmed desktop restoration after app exit. If repeating the final pass, choose **Remove test window** or **Reset all**, close the app, and confirm the wallpaper, icons, and desktop interactions are normal. Leave any genuinely unperformed in-scope item as **Unverified**.

Changing Scale may require an app restart or sign-out for some applications. If Windows indicates that is needed, note it, restore/finish the current session safely, then relaunch the harness and repeat the comparison; do not treat a process that was terminated by sign-out as a failed layer test.

References: [Microsoft: change display scale and resolution](https://support.microsoft.com/en-us/windows/hardware/display-graphics/change-your-screen-resolution-and-layout-in-windows), [GetDpiForWindow](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getdpiforwindow), [WM_DPICHANGED](https://learn.microsoft.com/en-us/windows/win32/hidpi/wm-dpichanged).

### Follow-up run: `DesktopLayerTest-20261204-162905.jsonl`

The user reports the test behaved normally, with no change from the prior successful run. The log records Windows build `26300`, .NET `10.0.15`, one 1920×1080 monitor, and a Per-Monitor-V2 renderer HWND reporting DPI `120`. `RaisedDesktopLayer + Win32` placement returned success; parent and expected Z-order matched. Seven resize operations returned success and preserved the expected siblings. The app restored the renderer to a top-level parent and removed it before creating/placing a fresh renderer.

Interpretation: the log confirms placement and resize behavior in an environment reporting 120 DPI (commonly 125% scaling). The user clarifies that earlier testing was at DPI 100 and that DPI 120 has now also been visually confirmed as normal; record the cross-scale outcome as user-reported success. The JSONL itself still marks the DPI manual-check row Unverified because that state was not updated in the UI. The user also reports normal desktop restoration after application exit. Multi-monitor testing is excluded from the user's current scope; only one monitor is logged.

### Resolution-change result: `DesktopLayerTest-20261204-164049.jsonl`

The user reports that after the resolution test there were no clipped or distorted areas and the result looked normal. The log records Windows build `26300`, one 1920×1080 monitor, DPI 96, Per-Monitor-V2, successful `RaisedDesktopLayer + Win32` placement, and resize operations that preserved the expected shell Z-order. It does not record an alternate monitor resolution: its environment snapshots show 1920×1080, and the in-app `해상도 변경 후 표시` checklist remained Unverified. Therefore the visual pass is recorded as user-reported; the JSONL supports placement/resize at the captured resolution but cannot independently establish which alternate resolution was applied or restored.

The user's planned manual checks for this single-monitor machine are now complete. Multi-monitor testing is excluded because the user does not use multiple monitors. Broader Windows builds and renderer combinations remain separate, unvalidated compatibility work.
