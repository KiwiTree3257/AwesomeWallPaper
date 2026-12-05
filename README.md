# AwesomeWallpaper Desktop Hub

A Windows desktop customization app with virtual icon groups and image, slideshow, video, and Unity wallpapers. The Hub is built with C# and WPF; desktop Shell integration is isolated in `DesktopShell`.

## Requirements

- Windows 10 or 11, x64
- .NET 10 SDK for building, or .NET 10 Desktop Runtime for the portable build

## Build and run

```powershell
dotnet build .\DesktopLayerTest.sln
dotnet run --project .\DesktopHub\DesktopHub.csproj
```

The solution also contains the desktop-layer and Unity host diagnostic projects. `IconGroupingTest` is a separate prototype and is not part of the solution build.

For a folder that runs independently of VS Code and the repository, use the Windows x64 publish output described in [PortableBuild.md](docs/PortableBuild.md). Launch `DesktopHub.exe` from that folder.

## Unity

Unity Player EXEs are selected from the Hub's wallpaper library and remain external files. The reusable Unity input/state bridge package is in `UnityDesktopLayerTest/UnityDesktopInputBridge/com.awesomewallpaper.desktop-input`. The Unity Editor project and user-specific Player build are intentionally excluded from Git.

## User data

Settings, wallpaper library records, desktop group placement, and logs are stored under `%LOCALAPPDATA%\AwesomeWallPaper`. Media and Unity Player paths point to user-selected files and are not copied automatically.

## Technical notes

- [Desktop layer results](docs/Results.md)
- [Icon grouping results](docs/IconGroupingResults.md)
- [Icon grouping guide](docs/IconGroupingUserGuide.md)
- [Unity results](docs/UnityResults.md)
- [Wallpaper integration](docs/WallpaperIntegration.md)
- [Hub runtime and login startup](docs/DesktopHubRuntime.md)
