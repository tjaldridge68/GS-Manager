; GS Manager 1.0.2 Community Preview.
; No user data migration, firmware, downloads, or application launch.
[Setup]
AppId=GSManager.Community.ReleaseCandidate
AppName=GS Manager
AppVersion=1.0.2
AppPublisher=TJ Aldridge
VersionInfoVersion=1.0.2.0
VersionInfoTextVersion=1.0.2.0
VersionInfoProductVersion=1.0.2.0
VersionInfoProductTextVersion=1.0.2
DefaultDirName={localappdata}\Programs\GSManager
DefaultGroupName=GS Manager
DisableDirPage=yes
DisableProgramGroupPage=yes
UsePreviousAppDir=no
UsePreviousGroup=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0
OutputDir=output
OutputBaseFilename=GSManager_Setup_win-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
InfoBeforeFile=INSTALL_INFO.txt
UninstallDisplayName=GS Manager
UninstallDisplayIcon={app}\GSManager.exe
CloseApplications=no
RestartApplications=no
SetupMutex=GSManagerCommunitySetup

[Files]
#include "RuntimeFiles.iss"

[Icons]
Name: "{userprograms}\GS Manager"; Filename: "{app}\GSManager.exe"; WorkingDir: "{app}"

[Code]
function FileAttributesW(Path: String): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function NoReparseParents(Path: String): Boolean;
var
  Attr: LongWord;
  Parent: String;
begin
  Result := False;
  while Path <> '' do begin
    Attr := FileAttributesW(Path);
    if Attr <> $FFFFFFFF then begin
      if (Attr and $400) <> 0 then Exit;
      if (Attr and $10) = 0 then Exit;
    end;
    Parent := ExtractFileDir(Path);
    if CompareText(Parent, Path) = 0 then Break;
    Path := Parent;
  end;
  Result := True;
end;

function ExpectedInstallPath: String;
begin
  Result := ExpandConstant('{localappdata}\Programs\GSManager');
end;

function TrimTrailingBackslash(S: String): String;
begin
  Result := S;
  while (Length(Result) > 0) and (Result[Length(Result)] = '\') do
    Delete(Result, Length(Result), 1);
end;

function IsPreviousInstall(Destination: String): Boolean;
var
  InstallLocation: String;
begin
  Result := False;
  if not FileExists(Destination + '\unins000.exe') then Exit;
  if not RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\GSManager.Community.ReleaseCandidate_is1', 'InstallLocation', InstallLocation) then Exit;
  if TrimTrailingBackslash(InstallLocation) <> TrimTrailingBackslash(Destination) then Exit;
  Result := True;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Destination: String;
  ResultCode: Integer;
  Waited: Integer;
begin
  Result := 'Installation refused. The fixed program directory must be absent and must not traverse a redirected directory.';
  Destination := ExpandConstant('{app}');
  if CompareText(Destination, ExpectedInstallPath) <> 0 then Exit;
  if not NoReparseParents(Destination) then Exit;
  if not (DirExists(Destination) or FileExists(Destination)) then
  begin
    Result := '';
    Exit;
  end;
  if not IsPreviousInstall(Destination) then Exit;
  if not WizardSilent then
  begin
    if SuppressibleMsgBox('GS Manager is already installed.' + #13#10#13#10 + 'The existing installation must be removed before this version can be installed.' + #13#10#13#10 + 'Remove it and continue?', mbConfirmation, MB_YESNO, IDNO) <> IDYES then
    begin
      Result := 'Installation cancelled. The existing GS Manager installation was not removed.';
      Exit;
    end;
  end;
  if not Exec(Destination + '\unins000.exe', '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', Destination, SW_HIDE, ewWaitUntilTerminated, ResultCode) then
  begin
    Result := 'Installation refused. The previous version could not be uninstalled. Please close GS Manager and try again.';
    Exit;
  end;
  if ResultCode <> 0 then
  begin
    Result := 'Installation refused. The previous version uninstaller failed (code ' + IntToStr(ResultCode) + '). Please close GS Manager and try again.';
    Exit;
  end;
  Waited := 0;
  while (Waited < 60000) and DirExists(Destination) do
  begin
    Sleep(500);
    Waited := Waited + 500;
  end;
  if DirExists(Destination) then
  begin
    Result := 'Installation refused. The previous version could not be fully removed. Please close GS Manager and try again.';
    Exit;
  end;
  Result := '';
end;

function InitializeUninstall: Boolean;
var
  Destination: String;
begin
  Destination := ExpandConstant('{app}');
  Result := (CompareText(Destination, ExpectedInstallPath) = 0) and NoReparseParents(Destination);
  if not Result then MsgBox('Uninstall refused: program path changed or redirected. Preserve all user data.', mbError, MB_OK);
end;
