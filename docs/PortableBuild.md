# DesktopHub portable release

The release is a framework-dependent Windows x64 application folder. It runs independently of the repository and VS Code. Keep the published files together and launch `DesktopHub.exe`.

## Requirements

- Windows x64 supported by the target framework.
- Microsoft .NET 10 Desktop Runtime x64. The Desktop Runtime includes the WPF runtime used by this application.

## User data

Settings, wallpaper-library entries, group layouts, and logs are stored in `%LOCALAPPDATA%\AwesomeWallPaper`. The app does not place these files in the installation directory. Wallpaper images, videos, and Unity Player executables are referenced by their selected paths and are not copied into the release folder.

## Login startup

Enabling **Windows 로그인 시 허브 자동 시작** registers the current published `DesktopHub.exe` for the current user. Keep the application in a stable local folder. If it is moved, launch it from the new folder and turn login startup off and on to refresh the registered executable path.

## Publish

From the repository root:

```powershell
dotnet publish .\DesktopHub\DesktopHub.csproj -c Release --no-restore -p:SelfContained=false -p:UseAppHost=true -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false -o .\artifacts\DesktopHub-portable
```

This keeps the release smaller and uses the .NET Desktop Runtime installed on the target PC. A self-contained publish is not used because the Windows runtime packs were unavailable in the offline build environment.

For a step-by-step Korean installation and rollback procedure, see [InstallationGuide.md](InstallationGuide.md).
