# Unity Desktop Layer: one-pass test guide

This runbook is for the supplied Unity 6000.4.7f1 x64 Player and the currently tested single-monitor PC. The test is for the **Raised host + `-parentHWND` direct** route. The delayed route is already a failed visual comparison on this PC and is optional; do not spend this run trying to make it pass.

## Prepared baseline

- Player: `UnityDesktopLayerTest\UnityBuild\3DWallPaper.exe`
- Keep `3DWallPaper_Data`, `UnityPlayer.dll`, `MonoBleedingEdge`, and the other build runtime files beside the EXE.
- The app auto-selects the latest valid Player at startup. Confirm the path field shows the above build. Use **Auto-find** if it does not.
- Use the Unity build as-is; its Player log records the graphics backend. Previous runs used D3D12 / RTX 3060.
- Keep Windows display scale at the scale you intend to test for this pass (current baseline: 100%, 1920×1080). Unity-specific 120% DPI behavior is not yet confirmed.
- The host now listens for `WM_DISPLAYCHANGE`, re-reads the primary display size and resizes the host/Unity child. The result is written to the session log. Build this revision before the run.

## Run once, in this order

1. In PowerShell at the repository root, run:

   ```powershell
   dotnet build .\DesktopLayerTest.sln
   dotnet run --project .\UnityDesktopLayerTest\UnityDesktopLayerTest.csproj
   ```

2. Confirm the Player path, then click **Raised host + -parentHWND**. Wait for the Unity logo and rotating cube. Do not start a second mode over it.
3. Confirm the cube continues animating. Click **Toggle host size** twice (compact 800×450, then full display). Check that the picture repaints, is not black or distorted, and the desktop icon layer remains in front.
4. On the desktop, check several existing icons: click and drag them. Right-click an icon and blank desktop space. Open an ordinary app window and confirm it covers the Unity image. Use **Win+D** twice and confirm the image returns.
5. Change resolution while Unity is running: open **Settings → System → Display → Display resolution**, choose another resolution Windows offers, apply it, and keep it only long enough to inspect the desktop. Confirm the cube and icons are positioned correctly and the session log contains `Display change host refresh` with successful host resizing. Restore the original resolution and confirm the same again. If Windows offers no alternate resolution, mark this item unverified.
6. Restart Explorer once using Task Manager (**Windows Explorer → Restart**). Wait for the app to relaunch the Player; confirm the cube, icon input, and foreground-window behavior return. This is an intentional restart of Explorer, so save work in open apps first.
7. Click **Stop Unity**. Confirm the desktop is fully restored and icons/menus work. Record the exit result as shown in the log; a recovered desktop does not by itself mean Unity exited cleanly.
8. Click **Save log...** and also copy the matching Unity Player log. Both are under `%LOCALAPPDATA%\UnityDesktopLayerTest\Logs` by default. The JSONL session log and Unity Player log have the same session timestamp in their filenames.

## Record each item

Use **성공 / 실패 / 미검증** and add a short observation for failures. In particular, keep separate entries for visible animation, resize/repaint, icon input, ordinary-window Z-order, Win+D, resolution change, Explorer recovery, and Unity process exit. Do not infer rendering success from HWND parent/API results.

| Check | Result | Observation |
|---|---|---|
| Player path auto-detected |  |  |
| Unity splash and rotating scene visible |  |  |
| Animation continues; no black/transparent frame |  |  |
| Compact/full resize repaints correctly |  |  |
| Icons click and drag; desktop menus work |  |  |
| Ordinary window covers Unity image |  |  |
| Win+D hides and restores correctly |  |  |
| Resolution change and restoration |  |  |
| Explorer restart relaunches and restores |  |  |
| Stop restores desktop; Unity exit code |  |  |

## Decision after this pass

The 2026-12-04 direct pass completed the visible rendering, input, Z-order, resize, Win+D, resolution, and Explorer recovery checks on this PC. Direct `-parentHWND` is the selected route for this PC/build; delayed remains a failed optional comparison. The log still shows a non-clean Unity exit (`0xC0000005`) on Stop and force termination during Explorer recovery, so process lifecycle needs separate follow-up. This probe does not validate other Windows builds, Unity at 120% DPI, multi-monitor configurations, or production performance.

### Completed pass: `UnityDesktopLayerTest-20261204-181223.jsonl`

| Check | Result | Observation |
|---|---|---|
| Player path auto-detected | 성공 | Unity 6000.4.7f1 Player selected |
| Unity splash and rotating scene visible | 성공 | User confirmed visible output and animation |
| Animation continues; no black/transparent frame | 성공 | User confirmed normal operation |
| Compact/full resize repaints correctly | 성공 | 800×450 and 1920×1080 resize APIs succeeded; user confirmed |
| Icons click and drag; desktop menus work | 성공 | User confirmed normal |
| Ordinary window covers Unity image | 성공 | User confirmed normal |
| Win+D hides and restores correctly | 성공 | User confirmed normal |
| Resolution change and restoration | 성공 | 1920×1080 → 1680×1050 → 1920×1080; host and child resize succeeded |
| Explorer restart relaunches and restores | 성공 | New shell hierarchy and Player graphics-ready state logged; user confirmed recovery |
| Stop restores desktop | 성공 | Desktop restored normally |
| Unity process exits cleanly | 실패 | Final exit `0xC0000005`; Explorer recovery also force-terminated the old Player after timeout |
