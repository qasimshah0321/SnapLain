; Inno Setup script for SnapLain. Build it with installer\build.ps1, which publishes the app first
; and passes the version from the project file; compiling this file on its own needs both.
; build.ps1 -Store defines StoreBuild: the setup for a Microsoft Store MSI/EXE submission. That one carries the
; .NET runtime (self-contained publish), installs for all users and needs no prerequisite, so it installs
; silently with /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- and registers in HKLM's Add or remove programs.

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
AppPublisher=SnapLain
AppPublisherURL=https://github.com/qasimshah0321/SnapLain
AppSupportURL=https://github.com/qasimshah0321/SnapLain/issues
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
; Up to 0.8.0 the app shipped self-contained. Clear that runtime out of an upgraded folder: a leftover
; hostfxr.dll would make SnapLain.exe start as self-contained against the old files. The app's own
; DLLs are copied back straight after.
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\createdump.exe"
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
#ifndef StoreBuild
// The app is published framework-dependent, so it needs the .NET 8 Desktop Runtime (x64).
// This link always points at Microsoft's latest 8.0 patch.
const
  RuntimeUrl = 'https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe';
  RuntimeFile = 'windowsdesktop-runtime-win-x64.exe';

var
  DownloadPage: TDownloadWizardPage;

function DesktopRuntimeInstalled: Boolean;
var
  FindRec: TFindRec;
begin
  // SnapLain targets net8.0, which rolls forward to newer 8.x patches but not to 9.0.
  Result := FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\8.*'), FindRec);
  if Result then
    FindClose(FindRec);
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage('Downloading .NET 8 Desktop Runtime',
    'SnapLain needs the .NET 8 Desktop Runtime, which is not on this PC yet.', nil);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
  Params: String;
begin
  Result := '';
  if DesktopRuntimeInstalled then
    Exit;

  DownloadPage.Clear;
  DownloadPage.Add(RuntimeUrl, RuntimeFile, '');
  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
    except
      Result := 'Could not download the .NET 8 Desktop Runtime (' + GetExceptionMessage + '). ' +
        'Check the internet connection, or install it from https://dotnet.microsoft.com/download/dotnet/8.0 and run setup again.';
      Exit;
    end;
  finally
    DownloadPage.Hide;
  end;

  // The runtime installs for all users and asks for administrator approval itself. A silent setup
  // installs it without a window too.
  if WizardSilent then
    Params := '/install /quiet /norestart'
  else
    Params := '/install /passive /norestart';
  if not ShellExec('', ExpandConstant('{tmp}\' + RuntimeFile), Params, '',
    SW_SHOW, ewWaitUntilTerminated, ResultCode) then
    Result := 'Could not start the .NET 8 Desktop Runtime installer: ' + SysErrorMessage(ResultCode)
  // 3010 and 1641 mean installed but a restart is due; 1638 means a newer copy is already there.
  else if (ResultCode = 3010) or (ResultCode = 1641) then
    NeedsRestart := True
  else if (ResultCode <> 0) and (ResultCode <> 1638) and not DesktopRuntimeInstalled then
    Result := 'The .NET 8 Desktop Runtime was not installed (code ' + IntToStr(ResultCode) + '). ' +
      'Install it from https://dotnet.microsoft.com/download/dotnet/8.0 and run setup again.';
end;
#endif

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
