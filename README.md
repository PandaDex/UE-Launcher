# UE Launcher

A small desktop launcher for Unreal Engine projects and engines, written in C# with Avalonia. It covers the main features of [UnrealLauncher](https://github.com/NeelFrostrain/UnrealLauncher) with far less memory, and its window stays responsive while it measures projects of 100 GB and more.

## Why

I loved using [UnrealLauncher](https://github.com/NeelFrostrain/UnrealLauncher), but my work pushed it to its limit. 
I work on a game that is released on multiple platforms: current and previous-gen consoles and Windows. 
The project alone was over 150 GB, and it required a source build of Unreal Engine that weighs over 360 GB after cleanup. 
The Electron-based version lagged while waiting for the disk, and its memory usage wasn't great either.

## Build

You need the .NET 10 SDK. The native build also needs the "Desktop development with C++" workload of Visual Studio.

```powershell
dotnet run --project src/UeLaunch.App   # run from source
./publish.ps1                           # native build in artifacts\UE Launcher
dotnet test                             # all tests
```

## Layout

| Folder | Contents |
| --- | --- |
| `src/UeLaunch.Core` | Discovery, size scanner, cleanup, snapshots, Git and so on. No UI |
| `src/UeLaunch.App` | Avalonia views and view models |
| `assets/icon` | The app icon in every size, and its SVG source |
| `tests/UeLaunch.Tests` | Core tests, on temporary folders |
| `tests/UeLaunch.UiTests` | The real window, rendered without a screen |

## Release a new version

```powershell
git tag v0.2.0
git push origin v0.2.0
```

The tag starts `.github/workflows/release.yml`, which tests, builds and publishes the release. The version comes from the tag. Each release has two files:

- `UE-Launcher-Setup-x64.exe`: the Windows installer. It installs for the current user, without administrator rights.
- `UE-Launcher-win-x64.zip`: the portable version. The built-in updater downloads it too, so keep that name.

`./pack.ps1 0.2.0` builds both on your own computer, in `artifacts\release`. It needs [Inno Setup 6](https://jrsoftware.org/isdl.php).

The repository must be public for updates to work.

## Good to know

- At startup the app asks GitHub whether there is a newer release. Nothing else is sent, and you can turn it off in Settings. Downloads are checked against the SHA-256 that GitHub publishes.
- Settings, favorites and measured sizes are in `%APPDATA%\UE Launcher\state.json`. Set `UELAUNCH_DATA` to use another folder.
- Projects are found through the editor's own `EditorSettings.ini` files, plus folders you add.
- Size scans read folder listings only and never open files. They do not follow links.
- Cleanup deletes only a fixed list of generated folders, asks first, and refuses while the project is open in the editor.
- Restoring a snapshot always creates a new folder.

Icons: [Lucide](https://lucide.dev), ISC licence.

## Disclaimer

UE Launcher is an independent project. It is not affiliated with, endorsed by or sponsored by Epic Games, Inc. Unreal, Unreal Engine, Fab and Epic Games are trademarks or registered trademarks of Epic Games, Inc. in the United States and elsewhere. All other trademarks belong to their owners. <br/>
The app icon is made by AI. If anyone wants to make something by hand with a similar style, contact me via issues or e-mail. 