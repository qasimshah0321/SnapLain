; Inno Setup script for SnapLain. Build it with installer\build.ps1, which publishes the app first
; and passes the version from the project file; compiling this file on its own needs both.
; Both setups carry the .NET 10 runtime (self-contained publish), so they need no prerequisite.
; build.ps1 -Store defines StoreBuild: the setup for a Microsoft Store MSI/EXE submission. It installs for all
; users only, so it installs silently with /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- and registers in HKLM's Add or remove programs.

#ifndef AppVersion
  #error Run installer\build.ps1 (or pass /DAppVersion=x.y.z and /DPublishDir=...) to compile.
#endif

#define AppName "SnapLain"
#define AppExe "SnapLain.exe"

[Setup]
; Keep this AppId for every release: it is how upgrades and the uninstaller find an existing install.
AppId={{6F3C2E1A-8B4D-4C7E-9A52-3D1F0B7E64A9}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
#ifdef StoreBuild
; Kept as submitted to the Microsoft Store.
AppPublisher=SnapLain
#else
AppPublisher=Syed Muhammad Qasim
AppContact=Syed Muhammad Qasim, qasimshah33@hotmail.com
AppSupportPhone=+923344394026
#endif
AppCopyright=Copyright (c) 2026 Syed Muhammad Qasim
AppPublisherURL=https://github.com/qasimshah0321/Setups/tree/main/SnapLain
AppSupportURL=https://github.com/qasimshah0321/Setups/issues
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
#ifdef StoreBuild
PrivilegesRequired=admin
#else
; Installs for the current user without an admin prompt; the first page offers "all users" too.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
#endif
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 1809, the app's SupportedOSPlatformVersion.
MinVersion=10.0.17763
LicenseFile=..\LICENSE
SetupIconFile=..\src\SnapLain\Assets\snaplain.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
WizardSmallImageFile=..\src\SnapLain\Assets\mark.png
; SnapLain stays in the tray, so ask it to close before files are replaced or removed.
AppMutex=Local\SnapLain.Instance,Local\Pixora.Instance
CloseApplications=yes
OutputDir=Output
#ifdef StoreBuild
OutputBaseFilename=SnapLain-Setup-{#AppVersion}-Store
#else
OutputBaseFilename=SnapLain-Setup-{#AppVersion}
#endif
Compression=lzma2/ultra64
SolidCompression=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
#ifndef StoreBuild
; An all-users setup runs as the administrator, whose HKCU may not be the signed-in user's; the app's own
; Settings switch covers Start with Windows there.
Name: "startup"; Description: "Start SnapLain when I sign in to Windows (runs in the tray)"; GroupDescription: "Startup:"; Flags: unchecked
#endif

[InstallDelete]
; Clear the old DLLs out of an upgraded folder (some earlier builds carried a different runtime, others
; none) so no stale file from another runtime version is left behind. The new ones are
; copied straight after.
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\createdump.exe"
#ifndef StoreBuild
; Left by an MSI install in the same folder; it would keep the update check off for this setup's install.
Type: files; Name: "{app}\InstalledByMsi.txt"
#endif
; An upgrade from before the rename: the app's old files and shortcuts.
Type: files; Name: "{app}\Pixora.exe"
Type: files; Name: "{app}\Pixora.deps.json"
Type: files; Name: "{app}\Pixora.runtimeconfig.json"
Type: files; Name: "{autoprograms}\Pixora.lnk"
Type: files; Name: "{autodesktop}\Pixora.lnk"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

#ifndef StoreBuild
[Registry]
; Same per-user Run value the app's own "Start with Windows" switch writes (Settings/StartupRegistration.cs).
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "SnapLain"; ValueData: """{app}\{#AppExe}"" --background"; Tasks: startup
#endif

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  // The Run value may have been set from the app's Settings rather than by this installer.
  // Captures and %AppData%\SnapLain\settings.json are the user's, so they are left in place.
  if CurUninstallStep = usPostUninstall then
  begin
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'SnapLain');
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run', 'SnapLain');
    // Left by a version from before the rename, if the app never ran after the upgrade.
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Pixora');
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run', 'Pixora');
  end;
end;
