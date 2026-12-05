# Desktop icon grouping: feasibility and prototype results

## Scope and existing work

The existing `DesktopLayerTest` and `UnityDesktopLayerTest` projects remain unchanged. Their recorded leading desktop background path is `RaisedDesktopLayer + Win32 GDI` and Unity Standalone `-parentHWND` direct mode. This experiment adds a separate WPF prototype at `IconGroupingTest/`; it does not alter the background-layer host or Unity process management.

The prototype is a regular window with its own workspace for the group model, plus an opt-in native GDI overlay probe that can be placed over the live desktop. The overlay is separate from the workspace and is only a minimal layer/input feasibility probe, not the finished icon surface.

## Architecture comparison

| Approach | What it can do | Main constraint | Assessment |
|---|---|---|---|
| A. Keep Explorer's actual desktop icons | Preserves native selection, context menus, shell execution, and positions. Shell folder-view interfaces can inspect and change view properties. | Explorer owns icon hit testing, drag behavior, sorting, and placement. A native icon cannot become a member of an app-owned virtual group just by drawing a panel behind it. Intercepting/replacing Explorer drag behavior would be brittle and risks fighting the shell. | Keep as a compatibility mode or use for background-only features; poor fit for complete virtual grouping. |
| B. Render and manage Shell-backed items ourselves | Full control of groups, drag/drop, item positions, and JSON persistence. Obtain associated file/shortcut icons through `SHGetFileInfo`; launch paths through the Shell. Grouping only changes metadata and never moves/deletes the source. | Must replace Explorer's visible desktop icon presentation to avoid duplicates. Hide/show must recover after Explorer restart, app crash, and shutdown. File namespace notifications, shortcut targets, context menus, selection, and accessibility need more implementation. | Recommended product direction for independent grouping, with explicit shell-icon visibility/recovery validation before integration. |
| C. Keep native icons and add group panels | Least disruptive to Explorer and suitable for visual group-panel experiments. | Two interaction systems overlap. Native icons do not become virtual group members; overlay hit testing and z-order can block native icons or desktop context menus. | Useful as an optional decorative/organizing aid, not sufficient for the requested drag-into-group behavior. |

### Hiding native icons and restoring them

The prototype has explicit inspect, temporary-hide, and restore controls. The current hide path sends Explorer's desktop `WM_COMMAND 0x7402`, checks the `SysListView32` visibility, and falls back to `ShowWindow` on that icon-list HWND if needed. It stores the original visibility in an in-memory session and does not change registry values or capture/restore icon positions.

The hide flow now starts a detached instance of the same executable before changing visibility. It waits for the owner process to exit and, if a recovery marker remains, requests visible state and writes `%LOCALAPPDATA%\\AwesomeWallPaper\\HostRecovery\\recovery.log`. Normal restore removes the marker. This force-termination fallback is implemented but still requires user runtime verification; it cannot protect against machine shutdown or failure of the recovery process itself. The prototype also listens for `TaskbarCreated` after Explorer restart, attempts to restore the new icon view, and closes its overlay (fail-open; automatic re-hosting is not implemented). That path also requires user runtime verification. Until both paths are tested, do not enable icon hiding in DesktopHub. If recovery fails, use the desktop context menu → View → Show desktop icons. Do not move, add, or remove desktop items while hidden.

## Recommended architecture

Keep the three responsibilities separate:

1. **Background host:** existing RaisedDesktopLayer + Unity Standalone EXE, with no icon-group logic in its renderer.
2. **Icon/group model:** stable item identity based on canonical parsing name/path, group membership, per-desktop/group coordinates, and JSON persistence. A group operation updates metadata only; it never moves or deletes the underlying item.
3. **Icon surface and Shell adapter:** app-owned icon/group visuals above the background and below ordinary windows. Use Shell APIs for display names, icons, launch, context menus, drag/drop, and change notifications. Keep Shell-view discovery, icon visibility, and recovery behind a replaceable adapter.

For a first real-desktop integration, test an app-owned icon surface with Shell icons and a reversible `FWF_NOICONS` toggle as an isolated feature. Do not rely on moving Explorer's internal ListView children into group panels. Preserve native desktop icons as the fallback if hiding, overlay input, or recovery fails.

`SHGetFileInfo` can return an associated Shell icon and display name; when it returns an icon handle, the caller must release it with `DestroyIcon`. For file changes, `SHChangeNotifyRegister` can deliver Shell/filesystem notifications to a window. These APIs support a self-rendered icon layer, but do not by themselves provide a complete Explorer-equivalent desktop. Sources: [SHGetFileInfoW](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/nf-shellapi-shgetfileinfow), [SHChangeNotifyRegister](https://learn.microsoft.com/en-us/windows/win32/api/shlobj_core/nf-shlobj_core-shchangenotifyregister).

## Prototype implemented

Launch from the repository root:

```powershell
dotnet run --project .\IconGroupingTest\IconGroupingTest.csproj
```

The prototype currently supports:

- Importing files and `.lnk` shortcuts from a picker, or importing entries from the user/common Desktop folders.
- Displaying Shell-associated icons and names.
- Double-clicking to open the original path through the Windows Shell.
- Creating, renaming, moving, resizing, collapsing, and deleting groups.
- Dragging an item between groups and from a group to the prototype's desktop area.
- Dropping filesystem items from Explorer onto the desktop area or a group.
- JSON save/reload at `%LOCALAPPDATA%\IconGroupingTest\groups.json`.
- Deleting a group returns its virtual items to the prototype desktop area; it does not delete source files.
- Missing source paths remain in the model and show a message if launched.

## Results and verification status

| Requirement | Status | Evidence |
|---|---|---|
| Existing desktop/Unity tests preserved | Success | New standalone project and files; existing project source/docs were not edited. |
| Prototype compiles | Success | `dotnet build .\IconGroupingTest\IconGroupingTest.csproj` completed with 0 warnings and 0 errors. |
| Shell icon extraction implemented | Implemented; visual verification pending | `SHGetFileInfo` plus `DestroyIcon` in prototype. |
| Double-click launch implemented | Implemented; runtime verification pending | `Process.Start(... UseShellExecute = true)`. |
| Create group / move group / resize / collapse | Implemented; interaction verification pending | WPF workspace controls. |
| Drag into group / across groups / out of group | Implemented; interaction verification pending | WPF drag/drop on the prototype workspace. |
| Explorer file drop | Implemented; runtime verification pending | `DataFormats.FileDrop` handler. |
| Persist and restore state | Implemented; runtime verification pending | JSON write-on-change and startup load. |
| Real desktop layering and native icon replacement | Unverified | Prototype runs in a normal window and does not hide native icons. |
| Explorer desktop icon-state inspection | Implemented; runtime unverified | Reads `IFolderView2` flags, `IFolderViewOptions`, desktop HWNDs, item count, and temporary PIDL positions. |
| Temporary hide and restore through Windows desktop command | Success (user-reported) | User reports the code-controlled hide/restore now works cleanly. The status line identifying whether `WM_COMMAND 0x7402` or the `SysListView32` fallback handled the change was not provided. |
| Live desktop Shell icon/group vertical probe | Success (user-reported) | Shell icon rendering, icon drag/membership, double-click launch, icon/group position and membership reload, draggable group header, and normal-close native-icon restoration all reported normal. |
| Restore on normal host close | Success (user-reported) | User confirms native desktop icons return after normal app exit. |
| App process-exit icon recovery watcher | Success (user-reported) | After force-terminating the prototype, desktop icon hiding was disabled and native icons were visible again. Recovery log contents were not separately verified. |
| Explorer restart fail-open recovery | Success (user-reported) | After restarting Explorer, desktop icon hiding was disabled. Overlay re-hosting remains unimplemented and was not confirmed by this report. |
| Multiple monitors and DPI transitions for groups | Unverified | Not tested. |

### Real desktop overlay probe (implemented, awaiting user's visual run)

The **실제 바탕화면 오버레이 시작** button creates a separate Win32 GDI child window under Progman. It looks for the desktop `SHELLDLL_DefView` only as a direct child of Progman and places the test window immediately above that view in sibling Z-order. The probe creates an ordinary 360x138 child, adds `WS_EX_LAYERED` after creation, then uses `SetLayeredWindowAttributes(LWA_ALPHA, 255)`. Only this small opaque panel covers the desktop; there is no full-screen HWND, so the desktop outside its rectangle is naturally uncovered. The panel receives clicks and its header can be dragged. The host reports the parent/anchor/next-sibling HWNDs and records status messages in `%LOCALAPPDATA%\IconGroupingTest\Logs\overlay-probe.jsonl`.

Initial user run failed at `CreateWindowEx(child of Progman)` with Win32 error 1407 (`ERROR_CANNOT_FIND_WND_CLASS`). Subsequent diagnostics showed a plain child can be created, but `SetLayeredWindowAttributes(LWA_COLORKEY)` returned error 87. Switching to `LWA_ALPHA` then also returned error 87 and the diagnostic readback showed `GWL_EXSTYLE=0`; the layered style had not persisted on that child. The next iteration now follows the already-used RaisedDesktopLayer sequence more closely: create a hidden top-level popup, change its styles to `WS_CHILD` and `WS_EX_LAYERED`, attach it to Progman with `SetParent`, verify each actual style/parent value, then apply alpha and place it as a small panel. This compiled with 0 warnings/errors into a separate validation output because the normal EXE was still running. Actual overlay rendering and input remain unverified.

The user then received an `Overlay created` status showing the expected parent and sibling order, but reports that the host became Not Responding and closed immediately afterward. This is **not a successful runtime test**; it establishes only that the logged setup calls passed before the hang/exit. The exact failing step is unknown because no process dump or native event log was supplied. The next build moves the native overlay HWND and its message pump to a dedicated background STA thread, so a blocked paint/input/window message will not freeze the WPF control window. The WPF host can request `WM_CLOSE` on the overlay's owning thread. Managed exceptions in the native callback are logged and contained. This update compiles cleanly, but requires another supervised run; the host's responsiveness, panel paint, panel input, and cleanup are all unverified.

The dedicated-thread run produced an actionable callback log: `EntryPointNotFoundException` because `CreateSolidBrush` was incorrectly imported from `user32.dll`. The P/Invoke is corrected to `gdi32.dll`; the new code builds cleanly. This explains the paint exception observed in this run, but panel rendering/input/cleanup still need a rerun to confirm.

### User visual run after GDI import correction

The user reports the overlay click-test counter increased. The screenshots show the native panel rendered over the live desktop while the normal desktop icons remained visible elsewhere. The logged setup line shows the overlay HWND parent is Progman (`0x2045E`), its next sibling is the desktop `SHELLDLL_DefView` (`0x20464`), and the Z-order assertion matches. The overlay is a small opaque panel; it is not a full-screen transparent surface.

| Overlay check | Result | Evidence / limits |
|---|---|---|
| Create native HWND and attach under Progman | Success | User screenshot status reports `Overlay created`, parent equals Progman. |
| Place ahead of the desktop icon view | Success (structural and visible desktop result) | `next=DefView`, `Z-order=matches`; panel is visible on desktop. A screenshot placing it directly over an icon was not supplied. |
| Render GDI panel | Success | User screenshot shows the panel on the live desktop after the `CreateSolidBrush` import fix. |
| Panel receives click | Success (user-reported) | User confirms the test counter increased. Screenshot still shows an earlier count of 0, so no counter value is inferred from the image. |
| Drag panel header over an Explorer icon; panel covers the icon and still receives clicks | Success (user-reported) | User reports the requested follow-up interaction checks are normal. |
| Ordinary window covers overlay | Success (user-reported) | User reports normal behavior. |
| Remove button and host exit restore desktop | Success (user-reported) | User reports normal behavior. |
| Explorer restart, DPI, resolution, multiple monitors | Unverified | Not tested by this probe. |

This window does **not** hide icons, change Explorer-owned styles, change registry values, or reposition shell windows. The **오버레이 제거** button destroys only the test HWND; closing the host also destroys it. A successful `SetWindowPos`/Z-order match is structural evidence only. The user must visually verify that the panel draws over icons, the color-key holes show and pass input to the icons, and ordinary application windows still cover it. Microsoft documents child `WS_EX_LAYERED` support on Windows 8 and later and color-keyed pixels; layered-window hit testing is based on window shape/transparency, but the specific Progman integration remains to be verified on the target machine. [SetLayeredWindowAttributes](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setlayeredwindowattributes), [Window features / layered-window hit testing](https://learn.microsoft.com/en-us/windows/win32/winmsg/window-features).

Overlay probe results:

| Check | Status |
|---|---|
| New child HWND created without changing shell HWNDs | Implemented; runtime unverified |
| Window inserted in front of desktop DefView by sibling anchor | Implemented; runtime unverified |
| Color-key transparency and input pass-through | Failed on this machine: `SetLayeredWindowAttributes(LWA_COLORKEY)` returned error 87 |
| Opaque alpha layered panel creation | Implemented; runtime unverified |
| Host remains responsive while overlay HWND runs | Implemented with dedicated native message thread; runtime unverified |
| Opaque panel receives click and header drag | Implemented; interaction unverified |
| Remove/host-close cleanup | Implemented; runtime unverified |
| Explorer restart recovery / DPI / resolution / multi-monitor | Unverified |

No runtime success is claimed from compilation alone. Actual drag/drop, icon rendering, launch, persistence round-trip, DPI, Explorer restart, and Shell icon visibility need to be checked by running the prototype on the target Windows machine.

## Manual test sequence

1. Run the command above. Existing prototype actions do not change Explorer settings. The new icon controls are opt-in; begin with **바탕화면 아이콘 상태 확인**.
2. Choose **바탕화면 항목 불러오기** or **파일 / 바로가기 추가**. Confirm icons and labels appear.
3. Double-click a shortcut, folder, or file and confirm Windows opens the original target.
4. Create two groups. Drag an item from the desktop area to group 1, from group 1 to group 2, then back to the desktop area.
5. Drag a group by its title bar, resize from the lower-right handle, collapse/expand it, rename it using right-click, then delete it. Confirm deletion returns items to the desktop area.
6. Drag a file from Explorer into a group. Confirm it appears as a virtual entry and that the original remains in its original folder.
7. Close and relaunch the prototype. Confirm groups, locations, and memberships restore. Inspect `%LOCALAPPDATA%\IconGroupingTest\groups.json` if needed.
8. Move or rename an imported item in Explorer, relaunch the prototype, and confirm a missing entry does not crash it. Current prototype retains the saved path and reports the missing file on launch; automatic Shell change tracking is not implemented yet.

The first eight tests exercise the model in the prototype window. To check the overlay, then:

9. Click **실제 바탕화면 오버레이 시작**. Verify the small opaque test panel appears in front of the desktop icons. The rest of the desktop should remain visible because the test HWND is only panel-sized.
10. Move the panel by its header. Click **Click test** and confirm its count and host status/log update.
11. Outside the panel, try selecting/dragging desktop icons and using blank-desktop right-click. The panel's own rectangle is expected to cover icons beneath it during this probe.
12. Open a normal application window and confirm it covers the overlay. Use **오버레이 제거** and confirm the desktop returns to its prior state. Closing the host should also remove the overlay.
13. Record the full host status line and `overlay-probe.jsonl`; do not mark success based solely on HWND/API results.

Do not test Explorer restart, resolution/DPI transitions, or multi-monitor behavior in this first overlay pass; the probe has not yet implemented automatic rehosting or per-monitor surfaces. Those need a follow-up after the basic visual/input layering result is known.

### Programmatic Explorer icon visibility test

The `IFolderViewOptions.SetFolderViewOptions(FVO_CUSTOMPOSITION)` route returned `E_NOTIMPL` on the user's current desktop view. The probe therefore does not call `IFolderView2.SetCurrentFolderFlags(FWF_NOICONS, ...)` through that route. A separate controller now sends Explorer's desktop-view `WM_COMMAND 0x7402` command to the discovered `SHELLDLL_DefView`, the command used by the native **Show desktop icons** menu. It reads actual `SysListView32` visibility before and after, and if the shell command does not change the state, falls back to `ShowWindow` on that icon-list child only. It never hides or reparents `SHELLDLL_DefView` and does not edit registry values.

The controller captures the prior visible state and restores it through the same verified mechanism from the restore button or normal host close. Since `0x7402` is an undocumented Explorer command and some current Windows builds may ignore it, the status reports which path worked. If the process is force-terminated while the fallback is active, use the Windows desktop menu to show icons again.

Manual sequence: run the prototype, click **바탕화면 아이콘 상태 확인**, click **기본 아이콘 임시 숨김 (Windows 명령)**, verify desktop icons disappear while wallpaper/taskbar remain and the app stays responsive, then click **기본 아이콘 복원** and verify icons and their positions return. Repeat hide and close normally, then repeat and force-terminate the prototype from Task Manager; the detached recovery watcher should restore the original icon visibility after the owner exits. Do not move/add/delete desktop items while hidden. Prototype logs: `%LOCALAPPDATA%\\IconGroupingTest\\Logs\\desktop-icon-probe.jsonl`; crash-recovery result: `%LOCALAPPDATA%\\AwesomeWallPaper\\HostRecovery\\recovery.log`. Explorer restart while the overlay is active is still not recovered/rehosted and must be tested separately before Hub integration.

The user's earlier manual Windows-menu test with the GDI overlay was reported normal. The programmatic hide/restore path is also now reported to work cleanly. Which mechanism handled it, icon-position preservation, and close-time restore still need separate evidence. Sources: [desktop-icon-toggler (MIT; implementation and limitations)](https://github.com/klimek-dev/desktop-icon-toggler), [example using the Shell command `0x7402`](https://stackoverflow.com/questions/6402834/how-to-hide-desktop-icons-programmatically/39448763), [Microsoft `SetCurrentFolderFlags` requirement](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifolderview2-setcurrentfolderflags).

### Live desktop icon/group vertical slice

Added a separate live-desktop path from the small click probe. It selects an existing file/shortcut, obtains its associated icon with `SHGetFileInfo`, and displays a 640×380 GDI child surface in front of the native icon view. The surface draws one movable Shell icon and one draggable test-group panel. Drag the icon into/out of the group; drag the group header to move the group. Double-click launches the selected original path through the Shell. This remains a technical probe, not integration with the WPF workspace's complete group model. Earlier builds included local state persistence, but persistence has since been intentionally removed from the live overlay probes; positions and membership now reset when a probe is reopened. Product persistence is deferred to DesktopHub.

Earlier user-reported results included Shell icon rendering, icon drag/membership change, double-click launch, group panel drag, and normal app exit restoring native desktop icons. State reload was previously reported, but is no longer part of the current probe. The user reports the single-icon/single-group interaction works normally; persistence is intentionally deferred. Full integration with the WPF workspace, Explorer restart recovery for this overlay, combined Unity/background-layer operation, DPI/resolution for the icon layer, and multi-monitor remain unverified.
## Next development step

The single-icon/single-group live desktop probe is now user-reported working, including group movement, state reload, and normal-close restoration. The user is handing interface work to another AI: begin with Hub navigation and low-fidelity screen flow, then develop the real group/icon surface, and add the Unity wallpaper screen last. Preserve the proven placement/visibility adapters. Before a product release, integrate and retest the combined Unity background plus multi-icon/group layer, ordinary-window Z-order, Win+D, Explorer recovery, DPI/resolution, and process cleanup.

### Shell context menu and multi-selection probe (runtime partially verified)

Desktop Shell PIDL enumeration and native context-menu interop now live in the reusable `DesktopShell` project. Both `IconGroupingTest` and `DesktopHub` reference it; the GDI probe surface remains test-only.

The `IconGroupingTest` UI has **Shell 메뉴·다중 선택 검증**. This starts a separate mode in the existing native GDI desktop overlay, leaving the one-item probe path intact. The picker enumerates real filesystem-backed items from the Desktop Shell namespace and allows 1–9 selections; virtual Shell items without filesystem paths are excluded. The probe renders Shell icons and supports single selection, Ctrl-click toggle, Shift range selection, marquee selection, dragging the selected set into/out of a temporary test group, and double-click launch. For one selected item, right-click shows a compact menu of common Shell verbs and **추가 옵션 표시** opens the full Shell menu. For multiple selected items, it requests a full `IContextMenu` for all selected relative PIDLs from the common Desktop Shell folder and displays the native multi-item menu directly, rather than reusing the single-item compact menu. This permits filesystem-backed items whose paths have different physical parents when the Desktop namespace accepts them together. Owner-draw/cascading menu messages are forwarded through `IContextMenu2`/`IContextMenu3` when exposed. If Shell creation of the combined menu fails, the probe logs the HRESULT and does not substitute the clicked item's single-item menu. Right-click on blank overlay space forwards `WM_CONTEXTMENU` to Explorer's `SHELLDLL_DefView` as an exploratory desktop-background-menu path.

This statement applies to the `IconGroupingTest` prototype only: its test group and item positions/membership reset when the probe is reopened. DesktopHub now has a separate product overlay that reads its persisted group definitions, item paths, and panel coordinates, and saves membership/position changes. Keyboard navigation, Ctrl+A, accessibility, exact Explorer selection parity, and group-specific context actions are not implemented in either overlay.

Logs from 2026-12-05 around 09:25 show multi-item menus requested for entries with different physical parents, including user and public Desktop entries. Two menu commands were invoked with `HRESULT=0x00000000`; another two-item menu was dismissed normally. This confirms the Desktop namespace accepted the mixed-parent menu requests, but the log records command IDs rather than command labels, so it does not by itself prove what each verb did or that a specific file operation affected every item. The same run records Shift selection and a marquee `Toggle` mode. Explorer icon visibility was temporarily changed using `WM_COMMAND 0x7402`, then the process-exit restore logged `visible=True`, `return=1`, and `error=0`.

The latest overlay log does not contain an `Overlay HWND destroyed and removed` event after the 09:24 overlay creation, although no `IconGroupingTest` process remained when checked. Use **오버레이 제거** and confirm that explicit event on the next run. The blank desktop menu forwarding path remains unverified. Compilation is not evidence that untested runtime behaviors work.

Manual test:

1. Run `dotnet run --project .\IconGroupingTest\IconGroupingTest.csproj` and click **Shell 메뉴·다중 선택 검증**.
2. Choose one or more safe filesystem-backed Desktop items. One item is enough to test its Shell menu; choose two or more to test selection and combined menus. If available, include items from different physical parent folders (for example user and public Desktop items). The overlay covers only its own rectangle, so existing desktop items outside it remain available.
3. Click an item, Ctrl-click another, Ctrl-click it again to remove it, then select a range with Shift-click. Drag over empty surface space to replace the selection; Ctrl-drag toggles icons in the rectangle; Shift-drag extends the range from the anchor through icons in the rectangle. Selection is based on whether each icon's visual center is inside the rectangle.
4. Select two items and drag them into **Test Group** together, then drag them back out. Drag the group header and confirm its contained items move with it. This mode does not save membership or positions.
5. Right-click one selected item. Confirm the Windows Shell menu appears. Use only safe commands such as **Open** or **Properties**; do not test Delete on valuable files. Confirm Open starts the clicked file/shortcut.
6. With multiple same-folder items selected, right-click one selected item. Verify that the full Shell multi-item menu differs from the single-item compact menu and offers only applicable multi-item commands.
7. With items from different physical parent folders selected, repeat. Verify that the Desktop Shell multi-item menu receives the full selection; inspect the logged HRESULT if Shell rejects the combined request.
8. Reopen the probe and confirm the test layout resets; persistence is not implemented here.
9. Right-click blank overlay space away from icons/group. Check whether Explorer's normal desktop-background menu appears. This forwarding attempt may fail and is specifically under test.
10. Remove the overlay, then close the host. Confirm the desktop remains usable. Share the visible status line and `%LOCALAPPDATA%\IconGroupingTest\Logs\overlay-probe.jsonl`.

Current status: **build success (0 warnings/errors); all new runtime checks pending user execution.** This probe tests app-owned selection plus native Shell commands. It cannot make Explorer's own ListView selection controller operate on app-drawn icons.
