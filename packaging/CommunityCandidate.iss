; GS Manager 1.0.1 Community Preview.
; No user data migration, firmware, downloads, or application launch.
[Setup]
AppId=GSManager.Community.ReleaseCandidate
AppName=GS Manager
AppVersion=1.0.1
AppPublisher=TJ Aldridge
VersionInfoVersion=1.0.1.0
VersionInfoTextVersion=1.0.1.0
VersionInfoProductVersion=1.0.1.0
VersionInfoProductTextVersion=1.0.1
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

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Destination: String;
begin
  Result := 'Installation refused. The fixed program directory must be absent and must not traverse a redirected directory.';
  Destination := ExpandConstant('{app}');
  if CompareText(Destination, ExpectedInstallPath) <> 0 then Exit;
  if not NoReparseParents(Destination) then Exit;
  if FileAttributesW(Destination) <> $FFFFFFFF then Exit;
  if DirExists(Destination) or FileExists(Destination) then Exit;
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
