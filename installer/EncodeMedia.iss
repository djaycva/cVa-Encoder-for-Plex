; Inno Setup script for Encode Media.
; Build it with Build.bat in the repo root (it compiles dist\EncodeMedia.exe first, then runs ISCC on this file).
;
; Upgrades: AppId never changes, so a newer setup installs over the old copy in the same folder and keeps the user's
; settings. The version comes from EncodeMedia.exe (AssemblyFileVersion in EncodeMedia.cs) - bump it there for a release.

; The name shown everywhere. The exe, data folders (%APPDATA%\EncodeMedia, %LOCALAPPDATA%\EncodeMedia) and AppId keep
; their old names so settings and logs carry over; an upgrade keeps the folder it was installed in.
#define AppName      "cVa Encoder for Plex"
#define AppExe       "EncodeMedia.exe"
#define AppPublisher "cVa"
#define AppURL       "https://github.com/djaycva/cVa-Encoder-for-Plex"
; Never change this GUID: it is how a new version finds the installed one.
#define AppGuid      "6F1D2B7C-4E8A-4C39-9B57-2A6E0C8D3F41"
#define AppVersion   GetVersionNumbersString(AddBackslash(SourcePath) + "..\dist\" + AppExe)
#define MkvWingetId  "MoritzBunkus.MKVToolNix"

[Setup]
AppId={{{#AppGuid}}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
UsePreviousAppDir=yes
UsePreviousGroup=no
; makes Explorer refresh its icons after install, so the new logo shows without signing out
ChangesAssociations=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
WizardStyle=modern
SetupIconFile=EncodeMedia.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
; the app holds this mutex while it is open, so setup and the uninstaller ask to close it first
AppMutex=EncodeMediaAppMutex
CloseApplications=yes
RestartApplications=no
Compression=lzma2/ultra64
SolidCompression=yes
OutputDir=..\dist
OutputBaseFilename=cVa-Encoder-for-Plex-Setup-{#AppVersion}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[InstallDelete]
; files from older versions that this one no longer uses (1.1.0 used bin\, DoviTool\, HDR10Tool\ and licenses\)
Type: filesandordirs; Name: "{app}\bin"
Type: filesandordirs; Name: "{app}\DoviTool"
Type: filesandordirs; Name: "{app}\HDR10Tool"
Type: filesandordirs; Name: "{app}\licenses"
; shortcuts from earlier names (Encode Media before 2.2.0, cVa Plex Encoder in 2.2.x)
Type: filesandordirs; Name: "{autoprograms}\cVa Plex Encoder"
Type: files; Name: "{autodesktop}\cVa Plex Encoder.lnk"
Type: filesandordirs; Name: "{autoprograms}\Encode Media"
Type: files; Name: "{autodesktop}\Encode Media.lnk"

[Files]
Source: "..\dist\{#AppExe}";                          DestDir: "{app}";                      Flags: ignoreversion
Source: "..\src\Encode-Media.ps1";                    DestDir: "{app}";                      Flags: ignoreversion
Source: "..\src\Run-Encode.bat";                      DestDir: "{app}";                      Flags: ignoreversion
Source: "EncodeMedia.ico";                            DestDir: "{app}";                      Flags: ignoreversion
; the shortcuts use a copy under a new name: Windows caches icons by file path, so the old logo would stay on
; shortcuts that point at the same EncodeMedia.exe / EncodeMedia.ico paths as before
Source: "EncodeMedia.ico";                            DestDir: "{app}"; DestName: "cVaPlexEncoder.ico"; Flags: ignoreversion
Source: "..\README.md";                               DestDir: "{app}";                      Flags: ignoreversion
; licenses: the app's own (MIT) and those of the bundled tools (FFmpeg GPL-3.0, dovi_tool / hdr10plus_tool MIT)
Source: "..\LICENSE";                                 DestDir: "{app}\licenses"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "licenses\*.txt";                             DestDir: "{app}\licenses";             Flags: ignoreversion
Source: "..\tools\ffmpeg\ffmpeg.exe";                 DestDir: "{app}\tools\ffmpeg";         Flags: ignoreversion
Source: "..\tools\ffmpeg\ffprobe.exe";                DestDir: "{app}\tools\ffmpeg";         Flags: ignoreversion
Source: "..\tools\dovi_tool\dovi_tool.exe";           DestDir: "{app}\tools\dovi_tool";      Flags: ignoreversion
Source: "..\tools\hdr10plus_tool\hdr10plus_tool.exe"; DestDir: "{app}\tools\hdr10plus_tool"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}";               Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; IconFilename: "{app}\cVaPlexEncoder.ico"; Comment: "Re-encode videos to 10-bit HEVC"
Name: "{group}\Uninstall {#AppName}";     Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}";         Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; IconFilename: "{app}\cVaPlexEncoder.ico"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Code]
const
  MkvDownloadUrl = 'https://mkvtoolnix.download/downloads.html#windows';

{ ---------- version comparison ("1.10.0" > "1.9.3") ---------- }
function NextPart(var S: String): Integer;
var
  P: Integer;
begin
  P := Pos('.', S);
  if P = 0 then begin
    Result := StrToIntDef(S, 0);
    S := '';
  end else begin
    Result := StrToIntDef(Copy(S, 1, P - 1), 0);
    Delete(S, 1, P);
  end;
end;

{ <0 if A is older than B, 0 if equal, >0 if A is newer }
function CompareVersions(A, B: String): Integer;
var
  I, X, Y: Integer;
begin
  Result := 0;
  for I := 1 to 4 do begin
    X := NextPart(A);
    Y := NextPart(B);
    if X <> Y then begin
      Result := X - Y;
      Exit;
    end;
  end;
end;

function InstalledVersion(): String;
begin
  Result := '';
  if not RegQueryStringValue(HKLM, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#AppGuid}}_is1', 'DisplayVersion', Result) then
    Result := '';
end;

{ ---------- install / upgrade / downgrade check ---------- }
function InitializeSetup(): Boolean;
var
  Old: String;
  Cmp: Integer;
begin
  Result := True;
  Old := InstalledVersion();
  if Old = '' then Exit;
  Cmp := CompareVersions('{#AppVersion}', Old);
  if Cmp < 0 then begin
    SuppressibleMsgBox('A newer version of {#AppName} (' + Old + ') is already installed.' + #13#10#13#10 +
      'This setup is version {#AppVersion}. To go back to an older version, uninstall the current one first.',
      mbError, MB_OK, IDOK);
    Result := False;
  end else if Cmp = 0 then begin
    Result := SuppressibleMsgBox('{#AppName} {#AppVersion} is already installed.' + #13#10#13#10 +
      'Install it again (repair)? Your settings are kept.', mbConfirmation, MB_YESNO, IDYES) = IDYES;
  end else begin
    Result := SuppressibleMsgBox('{#AppName} ' + Old + ' is installed. It will be upgraded to version {#AppVersion}.' + #13#10#13#10 +
      'Your settings, logs and output folder choice are kept.', mbInformation, MB_OKCANCEL, IDOK) = IDOK;
  end;
end;

{ ---------- MKVToolNix ---------- }
function MkvInFolder(Dir: String): Boolean;
begin
  Result := (Dir <> '') and FileExists(AddBackslash(Dir) + 'mkvmerge.exe');
end;

function MkvFromUninstallKey(Root: Integer): Boolean;
var
  U: String;
begin
  Result := False;
  if RegQueryStringValue(Root, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MKVToolNix', 'UninstallString', U) then
    Result := MkvInFolder(ExtractFileDir(RemoveQuotes(U)));
end;

function MkvToolNixInstalled(): Boolean;
begin
  Result := MkvInFolder(ExpandConstant('{commonpf64}\MKVToolNix'))
         or MkvInFolder(ExpandConstant('{commonpf32}\MKVToolNix'))
         or MkvInFolder(ExpandConstant('{localappdata}\Programs\MKVToolNix'))
         or MkvFromUninstallKey(HKLM64)
         or MkvFromUninstallKey(HKLM32)
         or MkvFromUninstallKey(HKCU);
end;

function WingetAvailable(): Boolean;
var
  Rc: Integer;
begin
  Result := Exec(ExpandConstant('{cmd}'), '/c winget --version', '', SW_HIDE, ewWaitUntilTerminated, Rc) and (Rc = 0);
end;

{ Runs winget in a visible console so the download progress can be seen. True when MKVToolNix is there afterwards. }
function InstallMkvWithWinget(): Boolean;
var
  Rc: Integer;
begin
  Exec(ExpandConstant('{cmd}'),
    '/c echo Installing MKVToolNix with winget... & winget install -e --id {#MkvWingetId} --source winget ' +
    '--accept-package-agreements --accept-source-agreements & if errorlevel 1 pause',
    '', SW_SHOW, ewWaitUntilTerminated, Rc);
  Result := MkvToolNixInstalled();
end;

{ Called just before files are copied. A non-empty result stops the installation with that message. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Answer, Rc: Integer;
begin
  Result := '';
  if MkvToolNixInstalled() then Exit;

  Answer := SuppressibleMsgBox(
    'MKVToolNix was not found on this PC. {#AppName} needs it (mkvmerge and mkvpropedit) to build the output files.' + #13#10#13#10 +
    'Install MKVToolNix now with winget?' + #13#10#13#10 +
    'Yes = install it now (needs an internet connection)' + #13#10 +
    'No = continue without it (encoding will not work until it is installed)' + #13#10 +
    'Cancel = stop the setup',
    mbConfirmation, MB_YESNOCANCEL, IDNO);

  if Answer = IDCANCEL then begin
    Result := 'Setup was cancelled. Install MKVToolNix (winget install -e --id {#MkvWingetId}) and run this setup again.';
    Exit;
  end;
  if Answer = IDNO then Exit;

  if not WingetAvailable() then begin
    if SuppressibleMsgBox('winget (the Windows Package Manager) is not available on this PC, so MKVToolNix cannot be installed automatically.' + #13#10#13#10 +
         'Open the MKVToolNix download page now? Setup will continue; install MKVToolNix before encoding.',
         mbError, MB_YESNO, IDNO) = IDYES then
      ShellExec('open', MkvDownloadUrl, '', '', SW_SHOWNORMAL, ewNoWait, Rc);
    Exit;
  end;

  if InstallMkvWithWinget() then
    SuppressibleMsgBox('MKVToolNix was installed.', mbInformation, MB_OK, IDOK)
  else if SuppressibleMsgBox('MKVToolNix could not be installed with winget.' + #13#10#13#10 +
         'Open the MKVToolNix download page? Setup will continue; install MKVToolNix before encoding.',
         mbError, MB_YESNO, IDNO) = IDYES then
    ShellExec('open', MkvDownloadUrl, '', '', SW_SHOWNORMAL, ewNoWait, Rc);
end;

{ ---------- uninstall: optionally remove the user's data ---------- }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  LocalData, RoamingData: String;
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  LocalData := ExpandConstant('{localappdata}\EncodeMedia');     { Logs, Pending }
  RoamingData := ExpandConstant('{userappdata}\EncodeMedia');    { settings.ini (output folder and options) }
  if not (DirExists(LocalData) or DirExists(RoamingData)) then Exit;
  if UninstallSilent() then Exit;
  if MsgBox('Also delete your {#AppName} settings and logs?' + #13#10#13#10 +
       LocalData + #13#10 + RoamingData + #13#10#13#10 +
       'Your encoded videos are not touched. MKVToolNix stays installed.',
       mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then begin
    DelTree(LocalData, True, True, True);
    DelTree(RoamingData, True, True, True);
  end;
end;
