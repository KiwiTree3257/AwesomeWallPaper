# DesktopHub appearance and theme handoff

This note records the current appearance settings, color tokens, persistence, and native overlay mapping for follow-up development. `AppearanceSettings` is shared configuration; it is not owned by a single Hub page and is intended to be reusable by the desktop group overlay.

## Settings model and persistence

`DesktopHub.Models.AppearanceSettings` is loaded by `App` through `AppearanceSettingsStore`. The JSON file is:

```text
%LOCALAPPDATA%\AwesomeWallPaper\appearance.json
```

| Property | Default | Meaning / bounds |
|---|---:|---|
| `Theme` | `Dark` | `Dark`, `Light`, or `System`; invalid enum values normalize to `Dark`. |
| `AccentColor` | `#7898F5` | Accent color. Invalid values normalize to the default. |
| `SurfaceColor` | `null` | Optional group/card surface override; `null` uses the selected palette. |
| `GroupHeaderColor` | `null` | Optional group header/elevated surface override. |
| `IconBackgroundColor` | `null` | Optional icon-tile background override. |
| `TextColor` | `null` | Optional group text override. |
| `CornerRadius` | `12` | Corner radius; normalized to `0..24`. |
| `Transparency` | `0` | Whole-surface transparency; normalized to `0..80` percent. |
| `IconBackgroundTransparency` | `0` | Icon-tile transparency; normalized to `0..100` percent. |
| `UseShadow` | `true` | Enables Hub card and native overlay shadows. |
| `UseAnimations` | `true` | Enables short Hub page transitions. |

`DesktopGroupState` is a separate file, `%LOCALAPPDATA%\AwesomeWallPaper\desktop-groups.json`. It stores groups and their positions, free desktop item coordinates, and `SnapToGrid` (default `false`). Do not put theme colors in this file.

## Palette values

The palette tuple in `DesktopHub.Services.ThemeService` is ordered as: background, sidebar, surface, elevated surface, icon background, primary text, secondary text, border.

| Token | Dark | Light |
|---|---|---|
| Background | `#17191F` | `#F3F4F7` |
| Sidebar | `#1D2027` | `#E9EBF0` |
| Surface | `#252933` | `#FFFFFF` |
| Elevated surface / group header | `#2D323E` | `#F0F1F5` |
| Icon background | `#394457` | `#E3E7EF` |
| Primary text | `#F1F2F5` | `#20232A` |
| Secondary text | `#A1A6B2` | `#656B77` |
| Border | `#373C48` | `#DADDE5` |

Other fixed tokens: default accent `#7898F5`; success `#69C99A`. The accent color swatches in `MainWindow.xaml` are `#7898F5`, `#7BC8A4`, `#D89AE8`, and `#E9A66A`. The decorative appearance preview card was removed from the production UI. The Wallpaper page retains its functional preview for selected images, slideshows, and videos; Unity runs in its separate player window.

System mode reads `AppsUseLightTheme` from `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize`; value `0` selects Dark, otherwise Light.

## WPF resource keys

`ThemeService.Apply` updates these `Application.Resources` keys. UI styles should consume these shared resources rather than introducing page-specific copies.

| Resource key | Source |
|---|---|
| `AppBackgroundBrush` | Palette background |
| `SidebarBrush` | Palette sidebar |
| `SurfaceBrush`, `GroupPanelBrush` | `SurfaceColor` override or palette surface |
| `ElevatedSurfaceBrush`, `GroupHeaderBrush` | `GroupHeaderColor` override or palette elevated surface |
| `IconBackgroundBrush` | `IconBackgroundColor` override or palette icon background |
| `GroupTextBrush` | `TextColor` override or palette primary text |
| `AccentBrush` | `AccentColor` |
| `PrimaryTextBrush` | Palette primary text or `TextColor` override |
| `SecondaryTextBrush`, `DisabledBrush` | Palette secondary text |
| `BorderBrush` | Palette border |
| `SuccessBrush` | Fixed `#69C99A` |
| `CardCornerRadius` | `CornerRadius` |
| `CardShadow` | Black `DropShadowEffect`, blur `16`, depth `2`, opacity `0.18` when `UseShadow` is true, otherwise `0` |

The overall WPF alpha is `round(255 * (1 - Transparency / 100))`. Icon tile alpha is that value multiplied by `(1 - IconBackgroundTransparency / 100)`. The UI sliders and store enforce their model bounds.

## Native desktop overlay mapping

`MainWindow.CreateDesktopOverlayTheme` converts the active WPF settings into `DesktopShell.DesktopOverlayTheme`:

| Native field | Source |
|---|---|
| `SurfaceColor` | `SurfaceBrush` |
| `ElevatedSurfaceColor` | `GroupHeaderBrush` |
| `IconBackgroundColor` | Explicit icon background override or current palette default |
| `AccentColor` | `AccentBrush` |
| `TextColor` | `PrimaryTextBrush` |
| `Opacity` | `round(255 * (1 - Transparency / 100))` |
| `IconBackgroundOpacity` | `round(255 * (1 - IconBackgroundTransparency / 100))` |
| `UseShadow` | `AppearanceSettings.UseShadow` |
| `CornerRadius` | Rounded `AppearanceSettings.CornerRadius` |

The integer color fields use Win32 `COLORREF` order: `R | (G << 8) | (B << 16)`. The native group tile blends `IconBackgroundColor` over `SurfaceColor` using `IconBackgroundOpacity`.

Rendering is in `DesktopShell/DesktopOverlayProbe.cs`. Group panels and grouped icon tiles render on the interactive overlay HWND; their shadows are drawn before the tiles. Ungrouped desktop icon shadows and tiles render on the separate layered background HWND so the tile alpha can be controlled independently. Draw the shadow **before** its tile on the same HWND; drawing an ungrouped desktop shadow on the top interactive HWND puts it over/dims the tile and looks like a foreground block. The current GDI shadow is a solid offset silhouette (not a blurred, per-pixel-alpha shadow); the Hub card shadow is WPF `DropShadowEffect`.

When moving icons or groups, invalidate the old and new bounds including the shadow offset. For multi-item drag, repaint the desktop icon background HWND first and the interactive overlay HWND second so backgrounds do not trail the icons.

## Relevant implementation files

- `DesktopHub/Models/AppearanceSettings.cs`
- `DesktopHub/Services/AppearanceSettingsStore.cs`
- `DesktopHub/Services/ThemeService.cs`
- `DesktopHub/App.xaml` and `DesktopHub/MainWindow.xaml`
- `DesktopHub/MainWindow.xaml.cs` (`LoadAppearanceIntoControls`, `CreateDesktopOverlayTheme`)
- `DesktopShell/DesktopOverlayTheme.cs`
- `DesktopShell/DesktopOverlayProbe.cs`
