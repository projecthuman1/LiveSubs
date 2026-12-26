; Inno Setup 6. Run through installer\build.ps1, which fills publish\ and passes the version.
#ifndef AppVersion
  #error Run installer\build.ps1, it passes /DAppVersion
#endif

; build.ps1 -TryOut makes an installer that can be tried next to the LiveSubs that is really used here.
#ifdef TryOut
  #define AppName "LiveSubs try-out"
  #define AppId "{{0D7C5E52-3C1F-4B0E-8E0B-6A2F5C9D7711}"
#else
  #define AppName "LiveSubs"
  #define AppId "{{6E0B1C0A-5C1D-4B7E-9A53-2B8D7F4E1C96}"
#endif

[Setup]
AppId={#AppId}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=projecthuman1
AppPublisherURL=https://github.com/projecthuman1/LiveSubs
VersionInfoVersion={#AppVersion}
; Only for the current user, so no admin rights are needed.
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
; "force": the app hides in the tray when its window is closed, so asking it nicely is not enough. History and settings survive that.
CloseApplications=force
RestartApplications=no
; Files that were replaced already do not come back, so stopping half-way would leave a broken program.
AllowCancelDuringInstall=no
OutputDir=..\dist
OutputBaseFilename=LiveSubs-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\LiveSubs.exe
#ifexist "..\src\LiveSubs.App\Assets\LiveSubs.ico"
SetupIconFile=..\src\LiveSubs.App\Assets\LiveSubs.ico
#endif

[Tasks]
Name: desktopicon; Description: "Put an icon on the desktop"; Flags: unchecked

[InstallDelete]
; Files of an older version must not be picked up by the new one. On a first install, folders with these names are not ours.
Type: filesandordirs; Name: "{app}\llama"; Check: IsUpgrade
Type: filesandordirs; Name: "{app}\runtimes"; Check: IsUpgrade

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\LiveSubs.exe"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\LiveSubs.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\LiveSubs.exe"; Description: "Start LiveSubs"; Flags: nowait postinstall skipifsilent
Filename: "{app}\LiveSubs.exe"; Parameters: "--updated"; Flags: nowait; Check: IsUpdate

[Code]
var
  KeepModels, DeleteModels, DeleteHistory, Installed: Boolean;

{ Asked before the new files are copied, so a LiveSubs.exe can only be from an older version. }
function IsUpgrade: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\LiveSubs.exe'));
end;

{ LiveSubs started this to update itself. What it passes is the name of the mutex it holds while it runs. }
function RunningName: String;
begin
  Result := ExpandConstant('{param:update|}');
end;

function IsUpdate: Boolean;
begin
  Result := RunningName <> '';
end;

{ LiveSubs saves and closes by itself, for which it takes 8 seconds at most. After that CloseApplications ends it. }
function InitializeSetup: Boolean;
var
  I: Integer;
begin
  Result := True;
  if not IsUpdate then Exit;
  for I := 1 to 150 do
  begin
    if not CheckForMutexes(RunningName) then Break;
    Sleep(100);
  end;
  Sleep(500);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then Installed := True;
end;

{ An update that was cancelled or failed must not leave the user without the program that was open before. }
procedure DeinitializeSetup;
var
  Code: Integer;
  Exe: String;
begin
  if Installed or not IsUpdate then Exit;
  Exe := AddBackslash(ExpandConstant('{param:dir|}')) + 'LiveSubs.exe';
  if FileExists(Exe) then Exec(Exe, '', '', SW_SHOWNORMAL, ewNoWait, Code);
end;

function DataFolder: String;
begin
  Result := ExpandConstant('{localappdata}\{#AppName}');
end;

{ The folder for the downloaded files if the user chose one, else empty. Read from the settings file, where it stands as
  "ModelFolder": "D:\\Some\\Folder" }
function ChosenModelFolder: String;
var
  Raw: AnsiString;
  Text: String;
  P: Integer;
begin
  Result := '';
  if not LoadStringFromFile(DataFolder + '\settings.json', Raw) then Exit;
  Text := UTF8Decode(Raw);
  P := Pos('"ModelFolder": "', Text);
  if P = 0 then Exit;
  Delete(Text, 1, P + Length('"ModelFolder": "') - 1);
  P := Pos('"', Text);
  if P = 0 then Exit;
  Result := Copy(Text, 1, P - 1);
  StringChangeEx(Result, '\\', '\', True);
end;

{ Removes one folder with downloads. The name alone proves nothing (somebody may have a "mozilla-central"), so it must hold the
  list that LiveSubs writes after the first finished file. Without that only half downloads go. }
procedure DeletePack(Folder: String);
begin
  if FileExists(Folder + '\installed.json') then
    DelTree(Folder, True, True, True)
  else
  begin
    DelTree(Folder + '\*.onnx.part', False, True, False);
    DelTree(Folder + '\*.bin.part', False, True, False);
    DelTree(Folder + '\*.gguf.part', False, True, False);
    DelTree(Folder + '\*.spm.part', False, True, False);
    RemoveDir(Folder);   { only when nothing is left in it }
  end;
end;

{ In a folder the user chose there may be other things, so only the folders LiveSubs made are removed. }
procedure DeletePacks(Folder: String);
var
  Find: TFindRec;
begin
  if (Folder = '') or not FindFirst(Folder + '\*', Find) then Exit;
  try
    repeat
      if (Find.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0) and
         ((Find.Name = 'parakeet-ultra') or (Find.Name = 'whisper-turbo') or (Find.Name = 'hy-mt3') or (Pos('mozilla-', Find.Name) = 1)) then
        DeletePack(Folder + '\' + Find.Name);
    until not FindNext(Find);
  finally
    FindClose(Find);
  end;
  RemoveDir(Folder);
end;

{ Ends LiveSubs and its translation helper, but only the ones started from this folder. }
procedure CloseRunningApp;
var
  Locator, Wmi, List: Variant;
  I: Integer;
  Path: String;
begin
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Wmi := Locator.ConnectServer('.', 'root\CIMV2');
    List := Wmi.ExecQuery('SELECT * FROM Win32_Process WHERE Name = ''LiveSubs.exe'' OR Name = ''llama-server.exe''');
    for I := 0 to List.Count - 1 do
      if not VarIsNull(List.ItemIndex(I).ExecutablePath) then
      begin
        Path := List.ItemIndex(I).ExecutablePath;
        if Pos(Lowercase(ExpandConstant('{app}\')), Lowercase(Path)) = 1 then
        begin
          List.ItemIndex(I).Terminate(0);
          Sleep(1000);
        end;
      end;
  except
    Log('Could not look for a running LiveSubs: ' + GetExceptionMessage);
  end;
end;

function InitializeUninstall: Boolean;
var
  Folder: String;
begin
  Result := True;
  { A silent uninstall answers No and keeps everything. }
  Folder := ChosenModelFolder;
  if Folder = '' then Folder := DataFolder + '\models';
  if DirExists(DataFolder + '\models') or (ChosenModelFolder <> '') then
  begin
    DeleteModels := SuppressibleMsgBox('Also delete the downloaded language files?' #13#10#13#10 + Folder + #13#10#13#10
      'They are large. If you want to install LiveSubs again, keep them, so they do not have to be downloaded again.',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES;
    KeepModels := not DeleteModels;
  end;
  if DirExists(DataFolder) then
    DeleteHistory := SuppressibleMsgBox('Also delete your saved subtitles and settings?' #13#10#13#10 'This cannot be undone.',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then CloseRunningApp;
  if CurUninstallStep <> usPostUninstall then Exit;
  if DeleteModels then
  begin
    DeletePacks(ChosenModelFolder);
    DelTree(DataFolder + '\models', True, True, True);
  end;
  if DeleteHistory then
  begin
    DelTree(DataFolder + '\settings.json*', False, True, False);
    DelTree(DataFolder + '\history.db*', False, True, False);
    DelTree(DataFolder + '\log*', False, True, False);
  end;
  { The lists of the files of each language. The kept downloads need them to work without internet. }
  if not KeepModels then DelTree(DataFolder + '\cache', True, True, True);
  DelTree(DataFolder + '\updates', True, True, True);
  RemoveDir(DataFolder);   { only when nothing is left in it }
end;
