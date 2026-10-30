; Inno Setup script for Pixora. Build it with installer\build.ps1, which publishes the app first
; and passes the version from the project file; compiling this file on its own needs both.

#ifndef AppVersion
  #error Run installer\build.ps1 (or pass /DAppVersion=x.y.z and /DPublishDir=...) to compile.
#endif

#define AppName "Pixora"
#define AppExe "Pixora.exe"

[Setup]
; Keep this AppId for every release: it is how upgrades and the uninstaller find an existing install.
AppId={{6F3C2E1A-8B4D-4C7E-9A52-3D1F0B7E64A9}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Syed Muhammad Qasim
AppPublisherURL=https://github.com/qasimshah0321/PixoraCapture
AppSupportURL=https://github.com/qasimshah0321/PixoraCapture/issues
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Installs for the current user without an admin prompt; the first page offers "all users" too.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 1809, the app's SupportedOSPlatformVersion.
MinVersion=10.0.17763
LicenseFile=..\LICENSE
SetupIconFile=..\src\Pixora\Assets\pixora.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
WizardSmallImageFile=..\src\Pixora\Assets\mark.png
; Pixora stays in the tray, so ask it to close before files are replaced or removed.
AppMutex=Local\Pixora.Instance
CloseApplications=yes
OutputDir=Output
OutputBaseFilename=Pixora-Setup-{#AppVersion}
Compression=lzma2/ultra64
SolidCompression=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "startup"; Description: "Start Pixora when I sign in to Windows (runs in the tray)"; GroupDescription: "Startup:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Same per-user Run value the app's own "Start with Windows" switch writes (Settings/StartupRegistration.cs).
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Pixora"; ValueData: """{app}\{#AppExe}"" --background"; Tasks: startup

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  // The Run value may have been set from the app's Settings rather than by this installer.
  // Captures and %AppData%\Pixora\settings.json are the user's, so they are left in place.
  if CurUninstallStep = usPostUninstall then
  begin
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Pixora');
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run', 'Pixora');
  end;
end;
