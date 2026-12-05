# DesktopHub portable build

The `artifacts/DesktopHub-portable` folder is a framework-dependent Windows x64 publish output. It is a normal application folder and does not depend on VS Code, the repository, or the caller's current working directory.

## Requirements

- Windows 10 or 11, x64
- Microsoft .NET 10 Desktop Runtime, x64

The publish output includes `DesktopHub.exe`, `DesktopHub.dll`, `DesktopShell.dll`, and the required application dependencies. Launch `DesktopHub.exe` directly. Keep the files together in the folder.

## User data and media

Hub settings, wallpaper library entries, group data, and logs are stored under `%LOCALAPPDATA%\AwesomeWallPaper`. Wallpaper images, videos, and Unity Player executables are referenced by their selected paths; they are not copied into the application folder. Keep those files at the same paths or reselect them if they move.

The Unity Input/State Bridge is part of the Unity Player build. The Hub does not need the Unity Editor project or the local UPM package source at runtime.

## Login startup

Enable **Windows login startup** in the Hub settings. It registers the published `DesktopHub.exe` path for the current Windows user. If the application folder is moved later, launch it from the new location and toggle login startup off and on so the registration is updated.

## Rebuild

From the repository root, run:

```powershell
dotnet publish .\DesktopHub\DesktopHub.csproj -c Release --no-restore -p:SelfContained=false -p:UseAppHost=true -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false -o .\artifacts\DesktopHub-portable
```

This framework-dependent package needs .NET 10 Desktop Runtime installed on the target PC. A self-contained package requires the matching Windows runtime packs during publish; those packs were unavailable offline in this environment.
