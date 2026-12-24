#ifndef Version
  #error Run pack.ps1, which passes the version.
#endif

[Setup]
AppId=PandaDex.UELauncher
AppName=UE Launcher
AppVersion={#Version}
AppVerName=UE Launcher
AppPublisher=PandaDex
AppPublisherURL=https://github.com/PandaDex/UE-Launcher
AppSupportURL=https://github.com/PandaDex/UE-Launcher/issues
VersionInfoVersion={#Version}
AppMutex=UELauncherIsRunning
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\UE Launcher
DisableProgramGroupPage=yes
LicenseFile=LICENSE.txt
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
SetupIconFile=src\UeLaunch.App\Assets\app.ico
UninstallDisplayIcon={app}\UE Launcher.exe
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
OutputDir=artifacts\release
OutputBaseFilename=UE-Launcher-Setup-x64

[Tasks]
Name: desktopicon; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "artifacts\UE Launcher\*"; DestDir: "{app}"; Flags: ignoreversion
Source: "LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\UE Launcher"; Filename: "{app}\UE Launcher.exe"
Name: "{autodesktop}\UE Launcher"; Filename: "{app}\UE Launcher.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\UE Launcher.exe"; Description: "{cm:LaunchProgram,UE Launcher}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: files; Name: "{app}\*.ue-launcher-old"
Type: filesandordirs; Name: "{app}\.ue-launcher-update"
