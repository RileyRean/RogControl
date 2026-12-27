; RogControl-Setup.exe (Inno Setup 6.4 or newer). Built by .github/workflows/release.yml from the publish folder:
;   ISCC.exe Installer\RogControl.iss            (or /DPublishDir=<folder with the published files>)
;
; Rules this script keeps, because the in-app updater (Services/UpdateService.cs) and the starter check the program folder:
; - RogControl is always installed to C:\Program Files\RogControl, which only administrators can change.
; - Nothing but RogControl's own files goes into that folder. The uninstaller has its own folder next to it: the updater
;   mirrors a release into the program folder (it would delete unins000.exe) and refuses a folder with a foreign .exe.
; - The prerequisites (.NET Desktop Runtime, PawnIO) are not installed here; the starter does that at the first start.
; - Start with Windows stays a setting of the app. The app points an existing task to this folder at its first start.
; The starter (Launcher/Program.cs, UpdateInstalledVersion) keeps DisplayVersion right after an in-app update; it uses AppId.

#ifndef PublishDir
  #define PublishDir "..\publish"
#endif
#define AppVer GetVersionNumbersString(AddBackslash(PublishDir) + "RogControl.App.exe")
#if AppVer == ""
  #error RogControl.App.exe was not found in PublishDir, or it has no version
#endif

[Setup]
AppId=RogControl
AppName=RogControl
AppVersion={#AppVer}
AppVerName=RogControl {#AppVer}
AppPublisher=RileyRean
AppPublisherURL=https://github.com/RileyRean/RogControl
UninstallDisplayName=RogControl
UninstallDisplayIcon={app}\RogControl.exe
VersionInfoVersion={#AppVer}
DefaultDirName={commonpf64}\RogControl
UninstallFilesDir={commonpf64}\RogControl.uninstall
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
; RogControl has to be closed with Exit, so that it puts back what it changed; it is never closed from outside (see NotRunning).
CloseApplications=no
RestartApplications=no
SetupMutex=RogControl_Setup
SetupIconFile=..\Assets\RogControl.ico
WizardStyle=modern
ShowLanguageDialog=auto
Compression=lzma2
SolidCompression=yes
OutputDir=..
OutputBaseFilename=RogControl-Setup

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "sk"; MessagesFile: "compiler:Languages\Slovak.isl"

[Messages]
en.ConfirmUninstall=Remove %1 from this computer?%n%nTo put Windows settings back as they were, first open RogControl and use Reset, "Hand control back to Windows". Power limits it sent stay until Windows restarts.
sk.ConfirmUninstall=Odstrániť %1 z tohto počítača?%n%nAk chcete vrátiť nastavenia Windows do pôvodného stavu, najprv otvorte RogControl a v sekcii obnovenia vráťte riadenie systému Windows. Odoslané limity výkonu platia do reštartu Windows.

[CustomMessages]
en.CloseFirst=RogControl is running. Right-click its icon next to the clock and choose Exit (closing the window may only hide it), then press Retry.
sk.CloseFirst=RogControl je spustený. Kliknite pravým tlačidlom na jeho ikonu pri hodinách a ukončite ho (zatvorenie okna ho môže iba skryť), potom stlačte Opakovať.
en.StillRunning=RogControl is still running, so nothing was changed.
sk.StillRunning=RogControl je stále spustený, preto sa nič nezmenilo.
en.FixedFolder=RogControl can only be installed to %1.
sk.FixedFolder=RogControl sa dá nainštalovať iba do %1.
en.DeleteData=Also delete RogControl's settings, profiles, recordings and logs?%n%n%1%n%nChoose No to keep them for a later installation.
sk.DeleteData=Odstrániť aj nastavenia, profily, záznamy a logy RogControl?%n%n%1%n%nAk ich chcete ponechať pre neskoršiu inštaláciu, zvoľte Nie.
en.GpuPowerLeft=The values RogControl wrote for the raised GPU power limit could not be removed. Reinstall RogControl and use "Back to factory" in Tuning, NVIDIA GPU, or the raise stays after the next restart. The settings folder is kept, because RogControl recognises its values by a file in it.
sk.GpuPowerLeft=Hodnoty, ktoré RogControl zapísal pre zvýšený limit výkonu GPU, sa nepodarilo odstrániť. Nainštalujte RogControl znova a vráťte výrobné nastavenie v časti pre grafickú kartu NVIDIA, inak zvýšenie zostane aj po ďalšom reštarte. Priečinok s nastaveniami zostáva, lebo RogControl podľa súboru v ňom spozná svoje hodnoty.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

; Build files of an older version (a copy unzipped by hand, or files an in-app update added). Only file types RogControl's
; releases contain, never the whole folder.
[InstallDelete]
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.pdb"
Type: files; Name: "{app}\*.json"
Type: files; Name: "{app}\*.config"
Type: filesandordirs; Name: "{app}\runtimes"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\RogControl"; Filename: "{app}\RogControl.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\RogControl"; Filename: "{app}\RogControl.exe"; WorkingDir: "{app}"; Tasks: desktopicon

; Setup is already elevated, and the starter needs that too.
[Run]
Filename: "{app}\RogControl.exe"; WorkingDir: "{app}"; Description: "{cm:LaunchProgram,RogControl}"; Flags: nowait postinstall skipifsilent runascurrentuser

; Also what in-app updates added after the installation.
[UninstallDelete]
Type: files; Name: "{app}\RogControl.exe"
Type: files; Name: "{app}\RogControl.App.exe"
Type: files; Name: "{app}\RogControl.Autostart.exe"
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.pdb"
Type: files; Name: "{app}\*.json"
Type: files; Name: "{app}\*.config"
Type: filesandordirs; Name: "{app}\runtimes"
Type: dirifempty; Name: "{app}"
Type: filesandordirs; Name: "{app}.previous"
Type: files; Name: "{app}.update-failed.txt"

[Code]
function IsRunning: Boolean;
var
  Locator, Service, Found: Variant;
begin
  Result := False;
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Locator.ConnectServer('.', 'root\cimv2');
    Found := Service.ExecQuery('SELECT ProcessId FROM Win32_Process WHERE Name=''RogControl.App.exe'' OR Name=''RogControl.exe''');
    Result := Found.Count > 0;
  except
    Log('Could not look for a running RogControl: ' + GetExceptionMessage);
  end;
end;

{ Asks to close RogControl until it is closed or the user gives up. A silent run gives up at once. }
function NotRunning: Boolean;
begin
  Result := True;
  while IsRunning do
    if SuppressibleMsgBox(CustomMessage('CloseFirst'), mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then
    begin
      Result := False;
      Exit;
    end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Fixed: String;
begin
  Result := '';
  { /DIR= could still name another folder. }
  Fixed := ExpandConstant('{commonpf64}\RogControl');
  if CompareText(RemoveBackslashUnlessRoot(ExpandConstant('{app}')), Fixed) <> 0 then
    Result := FmtMessage(CustomMessage('FixedFolder'), [Fixed])
  else if not NotRunning then
    Result := CustomMessage('StillRunning');
end;

function InitializeUninstall: Boolean;
begin
  Result := NotRunning;
end;

{ Removes the logon task, but only when it starts this copy. }
procedure DeleteTask;
var
  Output: TExecOutput;
  Code, I: Integer;
  Schtasks, Line: String;
begin
  Schtasks := ExpandConstant('{sys}\schtasks.exe');
  try
    if not ExecAndCaptureOutput(Schtasks, '/Query /TN RogControl /XML', '', SW_HIDE, ewWaitUntilTerminated, Code, Output) or (Code <> 0) then Exit;
    for I := 0 to GetArrayLength(Output.StdOut) - 1 do
    begin
      { The app writes the path without quotes; a task made with schtasks /TR has them. }
      Line := Output.StdOut[I];
      StringChangeEx(Line, '&quot;', '', True);
      StringChangeEx(Line, '"', '', True);
      if Pos(Lowercase(ExpandConstant('<Command>{app}\')), Lowercase(Line)) > 0 then
      begin
        Exec(Schtasks, '/Delete /TN RogControl /F', '', SW_HIDE, ewWaitUntilTerminated, Code);
        Log('Autostart task removed, exit code ' + IntToStr(Code));
        Exit;
      end;
    end;
  except
    Log('Autostart task not checked: ' + GetExceptionMessage);
  end;
end;

{ A raised GPU power limit is kept in the graphics driver's registry key. The app knows which values are its own, so it deletes them
  itself, before its files go. The state file is there only when a raise was ever chosen. }
var
  GpuPowerFailed: Boolean;

{ False only for a file that is missing or says that nothing of ours can be in the registry (State 2 = Off and no deletion open, or
  no records): the app needs .NET, which may be gone. A file that was cut off does not end with a brace and counts as unknown. }
function MayHaveRecords(Name: String): Boolean;
var
  Raw: AnsiString;
  Text: String;
begin
  Name := ExpandConstant('{commonappdata}\RogControl\') + Name;
  Result := FileExists(Name);
  if not Result or not LoadStringFromFile(Name, Raw) then Exit;
  Text := String(Raw);
  StringChangeEx(Text, ' ', '', True);
  StringChangeEx(Text, #9, '', True);
  StringChangeEx(Text, #13, '', True);
  StringChangeEx(Text, #10, '', True);
  if (Text = '') or (Text[Length(Text)] <> '}') then Exit;
  Result := (Pos('"Records":[]', Text) = 0) and ((Pos('"State":2,', Text) = 0) or (Pos('"Deleting":false', Text) = 0));
end;

procedure RemoveGpuPower;
var
  App: String;
  Code: Integer;
begin
  App := ExpandConstant('{app}\RogControl.App.exe');
  if not MayHaveRecords('gpu-power-override.json') and not MayHaveRecords('gpu-power-override.json.bak') then Exit;
  if FileExists(App) and Exec(App, '--remove-gpu-power', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0) then
    Log('GPU power limit: nothing of RogControl is left in the registry')
  else
  begin
    GpuPowerFailed := True;
    SuppressibleMsgBox(CustomMessage('GpuPowerLeft'), mbError, MB_OK, IDOK);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    DeleteTask;
    RemoveGpuPower;
  end;
  { Without the state file nobody could recognise the values that are left. }
  if (CurUninstallStep = usPostUninstall) and not GpuPowerFailed then
  begin
    Data := ExpandConstant('{commonappdata}\RogControl');
    if DirExists(Data) and (SuppressibleMsgBox(FmtMessage(CustomMessage('DeleteData'), [Data]), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES) then
      DelTree(Data, True, True, True);
  end;
end;
