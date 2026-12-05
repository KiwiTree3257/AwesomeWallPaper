# Desktop layer technology investigation

Research snapshot: 2026-12-03. Repository source and license references were reviewed for feasibility. This project does not copy source code from those repositories.

## Open-source projects

| Project | License | Observed implementation and relevance |
|---|---|---|
| [Lively Wallpaper](https://github.com/rocksdanister/lively) | GPL-3.0 | `WinDesktopCore.cs` sends `0x052C` with `wParam=0xD`, `lParam=1`, enumerates top-level windows for `SHELLDLL_DefView`, and chooses its following WorkerW. It checks `WS_EX_NOREDIRECTIONBITMAP` and uses a child-layer/Z-order strategy for raised desktop layouts. It positions wallpapers per monitor and has recovery/recreation code. Its renderers include external media and browser engines; this is a full product rather than a minimal HWND test. See [the inspected source](https://github.com/lively-community/lively/blob/core-separation/src/Lively/Lively/Core/WinDesktopCore.cs#L2440-L2560) and [license](https://github.com/lively-community/lively/blob/core-separation/LICENSE).
| [WallpaperPlatform](https://github.com/eaengle/WallpaperPlatform) | MIT | `DesktopHelper.cs` sends both `(0xD,1)` and `(0,0)`, first looks for a WorkerW child of Progman, then uses a top-level sibling search after finding SHELLDLL_DefView, and finally falls back to Progman. It adds `WS_CHILD`, reparents, sizes, and writes a diagnostic text file. It does not check most API return values or fully restore window styles. The repo describes WebView2, Windows 10/11 and multi-DPI support. [Inspected source](https://github.com/eaengle/WallpaperPlatform/blob/master/DesktopHelper.cs), [repository README](https://github.com/eaengle/WallpaperPlatform#readme), [license](https://github.com/eaengle/WallpaperPlatform/blob/master/LICENSE).
| [Ivy Windows Wallpaper](https://github.com/Ivy-Interactive/Ivy-Windows-Wallpaper) | Apache-2.0 | `DesktopInterop.cs` detects `WS_EX_NOREDIRECTIONBITMAP`, checks for SHELLDLL_DefView under Progman, selects Progman and positions behind that view for its modern path, otherwise enumerates the classic sibling WorkerW. It sets tool-window/click-through styles and `WS_CHILD`, then calls SetParent. API outcomes are not checked before returning true. The README identifies single-monitor coverage and less-tested 24H2 support. It hosts WebView2. [Inspected source](https://github.com/Ivy-Interactive/Ivy-Windows-Wallpaper/blob/main/src/Ivy.Windows.Wallpaper/DesktopInterop.cs), [repository README](https://github.com/Ivy-Interactive/Ivy-Windows-Wallpaper#readme), [license](https://github.com/Ivy-Interactive/Ivy-Windows-Wallpaper/blob/main/LICENSE).

The mechanisms above are shell internals and undocumented message behavior. Project descriptions and source implementations are evidence of those projects' choices, not a Windows compatibility guarantee. Their source also illustrates why this harness records parent/style/position API results separately: a helper may return success after unchecked SetParent/SetWindowPos calls. Lively is GPL-3.0; this project uses independently written interop code and does not embed Lively source. MIT and Apache-2.0 license notices are recorded for reference only; no code is copied from those projects.

## Windows shell and placement methods

### WorkerW

The classic pattern finds Progman, sends message `0x052C` with a timeout, enumerates windows, finds the desktop icon host (`SHELLDLL_DefView`) and takes the WorkerW immediately following that host in sibling order. Recent Windows 11 builds can put relevant windows under Progman, so top-level-only enumeration is insufficient. The diagnostic harness records both top-level windows and descendants, tries both classic `(0,0)` and raised-desktop `(0xD,1)` message arguments, and uses sibling order plus a documented-in-log no-DefView heuristic to identify a candidate.

SetParent changes the parent relationship but does not guarantee that a framework renderer keeps presenting. Child windows require `WS_CHILD` and parent-relative coordinates; the harness changes styles and calculates the selected monitor origin in target-client coordinates. It logs API status independently from manual visual confirmation. A missing candidate is reported as an error without attempting to parent to a null HWND.

### Progman direct

The harness inspects Progman, SHELLDLL_DefView, and WorkerW before reparenting. Explorer folder windows also contain SHELLDLL_DefView, so discovery now accepts only a DefView whose parent chain reaches the desktop Progman. The plain ProgmanDirect method still provides the basic parent test.

### RaisedDesktopLayer

On the observed build, Progman has `WS_EX_NOREDIRECTIONBITMAP`, the desktop icon view is a direct Progman child, and a full-monitor WorkerW is another Progman child. The new experiment creates the renderer using the existing factory, reparents it to Progman as a child, adds `WS_EX_LAYERED`, sets alpha to 255, and calls SetWindowPos with the verified desktop DefView as the insertion anchor. It then records the HWND immediately above and below the test HWND; the expected order is DefView, test HWND, WorkerW. It refuses to run when the raised-desktop prerequisites cannot be identified and does not modify shell-owned windows.

This is an implementation experiment, not a validated rendering result. In particular, WPF's redirected surface may not render correctly as a layered child; the Win32 renderer provides an independent comparison. Log `ZOrderMatches` and the manual visual checklist separately. The design follows the modern raised-desktop arrangement discussed in [Lively's implementation notes/source](https://github.com/lively-community/lively/blob/core-separation/src/Lively/Lively/Core/WinDesktopCore.cs#L2440-L2560), but contains no copied project code.

### Top-level HWND_BOTTOM

This mode keeps a normal top-level window and requests `HWND_BOTTOM`. It is only a comparison. It does not infer desktop integration from SetWindowPos success.

## Rendering and known limitations

WPF and a GDI-rendered Win32 window have independent HWND renderers. Their parent changes and on-screen output are separate test results. The current prototype does **not** contain a DirectComposition device, target, visual, or surface; that choice is visibly labelled unavailable and is not presented as a tested renderer. A future DComp probe needs its own real composition surface and frame updates to provide meaningful rendering evidence.

This app lets the operator select one monitor at a time and records monitor bounds, including negative virtual-screen coordinates. It does not automatically create one wallpaper window per display or observe display-change events. Explorer recovery listens for the registered `TaskbarCreated` notification, re-discovers the shell tree, and retries the current placement; this is a smoke mechanism and still requires manual verification. It does not modify SHELLDLL_DefView, registry values, or system settings.

## Official API and shell alternative

Microsoft's [IDesktopWallpaper interface](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-idesktopwallpaper) manages wallpaper images, slideshow settings, background color/position, and monitor identification/rectangles. It exposes no method to attach an arbitrary HWND, swap chain, or application-rendered surface to the desktop. It is useful for wallpaper configuration and monitor metadata, not as a window embedding API.

A replacement desktop shell could own the desktop surface and its content directly, avoiding Explorer's private WorkerW structure. It would entail shell replacement, startup/session integration, icon and context-menu behavior, compatibility with Windows shell features, and substantial recovery/support costs. It is deliberately outside this test application's scope.

## Current development environment

The implementation environment reported Windows version `10.0.26300`, .NET SDK `10.0.300`, and Windows Desktop Runtime `10.0.8`. The OS marketing release and desktop behavior are not inferred from the numeric version. Runtime shell hierarchy and available display topology are captured in the application's JSONL log when run.

## Expanded research: successful RaisedDesktopLayer path

Research update: 2026-12-04. These sources were found after the initial three-project survey. Repository feature statements are treated as project claims, not independent verification. No third-party implementation code was copied.

| Source | What it adds | Evidence quality / limitation |
|---|---|---|
| [Microsoft Window Features](https://learn.microsoft.com/en-us/windows/win32/winmsg/window-features) and [Extended Window Styles](https://learn.microsoft.com/en-us/windows/win32/winmsg/extended-window-styles) | `WS_EX_LAYERED` is supported on child windows starting with Windows 8. `SetLayeredWindowAttributes` uses a redirected window image; `UpdateLayeredWindow` is the direct bitmap update option. Layered-window hit testing depends on alpha/shape, while `WS_EX_TRANSPARENT` passes input through. | Primary API documentation. It establishes API support and behavior, not Explorer's undocumented desktop Z-order contract or performance of a live full-screen surface.
| [Lively WinDesktopCore.cs](https://github.com/lively-community/lively/blob/core-separation/src/Lively/Lively/Core/WinDesktopCore.cs#L2418-L2632) | Detects `WS_EX_NOREDIRECTIONBITMAP`, locates the Progman child WorkerW in raised-desktop mode, places wallpaper HWNDs behind the icon view, and reestablishes order when WorkerW is destroyed. This matches the hierarchy observed in our build. | Maintained, substantial open-source implementation (GPL-3.0). The code is a useful implementation reference, not a Windows support guarantee; no source was copied.
| [Lively maintainer discussion](https://github.com/lively-community/lively/discussions/3004) | The maintainer reported the newer layered-child approach caused input problems and hangs for some users and said they were trying a different method. | Strong caution from an upstream maintainer, but no frequency, affected hardware/build matrix, or final root cause is supplied. It directly makes input and hang testing a release gate for our approach.
| [NakTaWallpaper](https://github.com/codingnakta/NakTaWallpaper) | Claims a Windows 10/11 implementation that switches between classic WorkerW and raised-desktop Progman + `WS_EX_LAYERED`, keeping desktop icons usable. | MIT repository and a close structural comparison, but a small project with no independent compatibility results. Treat as a corroborating experiment, not evidence of long-term stability.
| [WebWallpaper](https://github.com/ZebLawrence/web-wallpaper) | Claims Win10/11 24H2+ support, one wallpaper window per monitor, and a WebView2 CompositionController + DirectComposition path that separates rendering from system hit testing. | MIT, recent small project; capabilities are author claims. Its input architecture is a useful alternative to attaching a directly interactive renderer HWND.
| [Unity Wallpaper Plugin](https://github.com/Antonio-Gorisek/Live-Wallpaper-Plugin) | Shows a C++ DLL called from a Unity player, waits for the Unity HWND to exist, enables background execution, then reparents the player window to WorkerW. | Repository identifies MIT, but is small/low-activity and describes the classic WorkerW technique; it does not validate this raised-desktop route or current Unity graphics backends.
| [Gesso](https://github.com/zhanglun/gesso) | Describes a modern architecture with native platform wallpaper windows, per-monitor sessions, WebView child content, WorkerW placement, PMv2 DPI, and Explorer-restart recovery. | Dual MIT/Apache-2.0 repository with a self-reported single-display hardware validation. Useful architecture comparison, not independent proof for our layered child method.

### Rendering implications for the future engine

The Win32 GDI result proves the HWND can be visible in the exact shell slot on the observed machine. It does not prove a Unity/D3D swap chain, WPF redirection surface, WebView, or DirectComposition visual will render in the same slot. Our own run already separates those cases: Win32 GDI succeeds; WPF fails. A renderer must therefore remain an independent backend with its own visible-frame test.

Microsoft supports a DirectComposition target on a child or layered HWND, but the target HWND must belong to the process that creates the target. [CreateTargetForHwnd](https://learn.microsoft.com/en-us/windows/win32/api/dcomp/nf-dcomp-idcompositiondesktopdevice-createtargetforhwnd) can bind a visual tree to an app-owned host; [CreateSwapChainForComposition](https://learn.microsoft.com/en-us/windows/desktop/api/dxgi1_2/nf-dxgi1_2-idxgifactory2-createswapchainforcomposition) provides the Direct3D composition swap chain. This is a documented path for a native D3D host, but not a way for a separate manager process to directly target an HWND owned by a Unity process. Unity would need an in-process native plugin that owns the target, or a defined frame/texture-sharing bridge into an app-owned composition host. Both require an explicit prototype before selection.

`SetParent` also has process and DPI-context consequences: Windows documents style changes as the caller's responsibility, and mismatched DPI awareness can fail or reset awareness depending on same-process/cross-process cases ([SetParent](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setparent)). The successful 23:59 test log reports System-aware process context despite the apphost manifest requesting Per-Monitor V2; repeat via the built EXE and check that the actual context is Per-Monitor before treating DPI as validated.

### Project feasibility and recommendation

The central placement technology is viable as a Windows platform adapter, not as one universal HWND recipe. Use shell inspection to select among raised-desktop layered insertion and classic WorkerW placement, then verify actual parent, adjacent Z-order, renderer output, and input. Keep the renderer, input policy, and Explorer recovery separate from placement so changes to one do not hide failures in another.

For the next rendering spike, add a minimal native D3D11/DXGI or DirectComposition renderer in the app-owned layered child, then test a real Unity Standalone build separately. A Unity plugin that reparents the Unity HWND is a cheap first experiment, but do not infer success from the GDI probe. Keep WPF as a known failing comparison. Do not build production media/Unity features until ordinary-window occlusion, empty-desktop context menu/input, Win+D, Explorer recreation, monitor topology/DPI, and clean shutdown have been rechecked on the supported builds.

Desktop icon grouping is a separate shell/UI problem. The wallpaper layer proof does not establish a safe way to organize, replace, or overlay Explorer's icon view. A group overlay above the wallpaper could interfere with icon hit testing and context menus; that feature needs its own interaction/layout spike and must not modify or destroy `SHELLDLL_DefView`.
