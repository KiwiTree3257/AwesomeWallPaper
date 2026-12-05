# Unity input and PC state probe

This test extends the existing Unity 6000.4.7f1 sample under `UnityDesktopLayerTest/UnitySample/3DWallPaper`. It is diagnostic-only and builds to a separate directory so the existing Unity build and QuitProbe remain untouched.

## What the probe displays

- Mouse position, left/right/middle button down/up counts, drag distance, and wheel input.
- Unity Player frame rate.
- Windows-wide CPU usage, available/total physical memory, battery level/status when available, display resolution/refresh rate, operating system, and local time.
- Cube interaction: left click toggles color, right click chooses a random color, middle click resets it, and wheel changes its size while the pointer is over the cube.

The HUD is passive: it uses labels only and does not create clickable Unity UI controls that would consume the test inputs. PC CPU and memory values are read by the Unity process using Windows APIs; battery fields can report unavailable on desktops.

## Build

1. Open `UnityDesktopLayerTest/UnitySample/3DWallPaper` with Unity Editor **6000.4.7f1**.
2. Wait for script compilation and confirm the Console has no errors.
3. Choose **Desktop Layer Test → Build Input and PC State Probe**. This diagnostic build temporarily enables Unity's Run In Background setting and restores the Editor setting afterward; the Editor setting is left unchanged.
4. The standalone x64 build is written to `UnityDesktopLayerTest/UnityBuild/InputStateProbe/3DWallPaper.exe`. The existing `UnityBuild/3DWallPaper.exe` and `UnityBuild/QuitProbe` are not overwritten.

## Test sequence

1. Launch the new EXE directly as a normal window and keep it focused. Check that status values update, FPS is shown, and the HUD reports its focus state.
2. Click the cube with the left, right, and middle buttons; drag with each button; move the wheel over and away from the cube. The counters and last-input line should change, and cube color/size should respond as described above.
3. Add this EXE to DesktopHub as a Unity wallpaper and start it. Repeat the input checks with the groups overlay stopped, then with the groups overlay running. Note the HUD's focus state in each case.
4. Compare the button counters. The Hub's desktop input HWND currently sends pointer messages to the group overlay and does not forward them to Unity. If input works in the focused standalone window but not as a desktop wallpaper, this confirms the Hub input-routing limitation. If input also fails in the focused standalone window, inspect the Unity build/Console because that points to the probe or Input System setup instead.
5. Stop the wallpaper and verify the Hub and desktop continue to respond.

Do not treat a static HUD or a successful Unity process launch as input success. Record each input type separately and distinguish normal-window behavior from the desktop-background/overlay behavior.

## Current limitations

- The probe is Windows-only because CPU and memory sampling use `GetSystemTimes` and `GlobalMemoryStatusEx`.
- Unity has not yet been rebuilt or run with this probe in this workspace. Build and runtime results remain unverified until the above steps are completed in Unity Editor and on the user's PC.
- This probe reports the machine state inside Unity but does not yet receive state data from DesktopHub. It establishes Unity-side presentation and input behavior before adding Hub-to-Unity IPC.
