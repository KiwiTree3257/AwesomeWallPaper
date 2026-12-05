# DesktopHub background operation and desktop refresh

## Desktop item refresh

DesktopHub watches the current user's Desktop folder and the shared Public Desktop folder. Create, delete, rename, and metadata events are debounced for 700 ms, then the Hub refreshes its Desktop Shell item list. If the desktop group overlay is running, its Shell icon surface is refreshed too. A renamed item keeps its group membership and stored position. An item that disappears from disk but remains assigned to a group is retained as unavailable so its saved grouping can recover if the file returns.

The existing **새로고침** action remains available for a manual refresh. If a watched folder cannot be opened, the Settings page reports that watcher startup failed; manual refresh remains available.

## Tray and Windows startup

Closing the Hub window hides it to the notification area. Double-clicking the tray icon or choosing **허브 열기** restores the window. Choose **종료** from the tray menu to run the normal shutdown path, restore desktop icons, stop the wallpaper and overlay, and exit the process.

**Windows 로그인 시 허브 자동 시작** is off by default. Turning it on registers the current Hub launch path under the current user's Windows Run key and passes `--background`, so the next login starts it hidden in the tray. Turning it off removes that Hub entry. The preference is also recorded in `%LOCALAPPDATA%\AwesomeWallPaper\hub-settings.json`.

The Hub also records the last successfully applied wallpaper ID, whether the desktop group overlay should resume, and the Unity input/state/audio forwarding preferences. On the next Hub launch it recreates the overlay first, applies the saved wallpaper, waits for Unity bridge availability, and restores the saved forwarding options. Stopping the overlay clears its resume preference; stopping the wallpaper clears the active wallpaper and Unity forwarding preferences. Windows logoff shutdown preserves these resume preferences while stopping the current processes and restoring native desktop icons.

## Manual verification

1. Start DesktopHub and open the desktop group page. Add a file or shortcut to either Desktop folder; wait about a second and confirm the item list updates without pressing **새로고침**.
2. Start the desktop overlay and repeat with a new item. Confirm it appears. Delete an ungrouped item and confirm it disappears.
3. Put an item in a group, rename it in Explorer, and confirm the new name appears in the same group. Confirm the group remains saved after restarting the Hub.
4. Click the Hub window's close button. Confirm the window disappears while the tray icon remains; open it from the tray.
5. Choose **종료** from the tray menu. Confirm the Hub process exits and the desktop icons and overlay are restored.
6. Enable Windows login startup, sign out and back in, and confirm the Hub starts hidden in the tray. Disable the option afterward if desired.
7. With the overlay and a wallpaper active, log out and back in. Confirm the overlay and wallpaper return and that Unity forwarding checkboxes restore after the Unity Player bridge connects.

Build verification does not prove the Windows Shell watcher, tray interaction, or login startup at runtime. Record those manual results separately.
