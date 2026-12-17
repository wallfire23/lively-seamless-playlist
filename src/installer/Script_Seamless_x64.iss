; Inno Setup script for the unofficial "Lively Seamless Playlist" fork.
; Adapted from Script_x64.iss. Differences from the official installer:
;  - Its own AppId and name, so it installs alongside official Lively instead of replacing it.
;  - Installs the self-contained release folder, so no .NET or Visual C++ downloads.
;  - Never deletes the shared data folder (%LOCALAPPDATA%\Lively Wallpaper) on uninstall.
; Build: ISCC.exe Script_Seamless_x64.iss /DSourceDir=<release folder> /DOutputDir=<output folder>
; https://jrsoftware.org/isinfo.php

#define MyAppName "Lively Seamless Playlist"
#define MyAppVersion "2.2.1.5"
#define MyAppPublisher "wallfire23 (unofficial fork of Lively Wallpaper)"
#define MyAppURL "https://github.com/wallfire23/lively-seamless-playlist"
#define MyAppExeName "Lively.exe"

#ifndef SourceDir
  #define SourceDir "Release"
#endif
#ifndef OutputDir
  #define OutputDir "Output"
#endif

[Setup]
; Unique to this fork. Do not reuse the official Lively AppId.
AppId={{737414D1-89E5-49B6-B788-3350113D6F9C}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}/releases
DefaultDirName={autopf}\{#MyAppName}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes
; Per-user install (no admin prompt): %LOCALAPPDATA%\Programs\Lively Seamless Playlist
PrivilegesRequired=lowest
OutputDir={#OutputDir}
OutputBaseFilename=lively-seamless-playlist-v{#MyAppVersion}-setup-x64
SetupIconFile=Icons\appicon_96.ico
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; Setup and uninstall wait while any Lively (official or fork) is running, since they share one data folder.
AppMutex=LIVELY:DESKTOPWALLPAPERSYSTEM
MinVersion=10.0.18362
WizardSmallImageFile=Theme\wizard_small.bmp
WizardImageFile=Theme\wizard_large.bmp
DisableWelcomePage=no
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"; LicenseFile: "License\License.txt"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"
Name: "startup"; Description: "Start {#MyAppName} when I sign in to Windows"

[Files]
Source: "{#SourceDir}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; Same value name Lively's own "Start with Windows" setting uses, so the two stay in step.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Lively"; ValueData: """{app}\{#MyAppExeName}"""; Flags: uninsdeletevalue; Tasks: startup

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
// Remove the previous install of this fork before installing a new version, so files
// from an older layout don't pile up. Only this fork's AppId is touched.
function GetUninstallString(): String;
var
  sUnInstPath: String;
  sUnInstallString: String;
begin
  sUnInstPath := ExpandConstant('Software\Microsoft\Windows\CurrentVersion\Uninstall\{#emit SetupSetting("AppId")}_is1');
  sUnInstallString := '';
  if not RegQueryStringValue(HKCU, sUnInstPath, 'UninstallString', sUnInstallString) then
    RegQueryStringValue(HKLM, sUnInstPath, 'UninstallString', sUnInstallString);
  Result := sUnInstallString;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  sUnInstallString: String;
  iResultCode: Integer;
begin
  if CurStep = ssInstall then
  begin
    sUnInstallString := GetUninstallString();
    if sUnInstallString <> '' then
      Exec(RemoveQuotes(sUnInstallString), '/VERYSILENT /NORESTART /SUPPRESSMSGBOXES', '', SW_HIDE, ewWaitUntilTerminated, iResultCode);
  end;
end;
