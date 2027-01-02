; The installer of Smart Quiet Cinema for Inno Setup 7. Installer/Build-Installer.ps1 compiles it; see Installer/README.md for the design and the limits.
; The requirements are in INSTALLER-REQUIREMENTS.md. This script never installs, enables or removes VB-CABLE by itself: it only asks the helper of the application.

#ifndef AppVersion
  #error Start Build-Installer.ps1. It defines AppVersion, PayloadFolder and RecoveryFormat.
#endif

#define AppName "Smart Quiet Cinema"
#define AppExe "SmartQuietCinema.Maui.exe"
#define HelperExe "SmartQuietCinema.Helper.exe"
#define ManifestName "SmartQuietCinema.files.txt"

; A test build replaces everything that Windows or the real application would notice. See Test-Installer.ps1.
#ifdef TestFolder
  #define AppKey "SmartQuietCinema.InstallerTest"
  #define InstallFolder TestFolder + "\app"
  #define MenuFolder TestFolder + "\menu"
  #define DesktopFolder TestFolder + "\desktop"
  #define ObjectPrefix "Test."
  #define CloseSeconds 4
  #define RenameAttempts 4
#else
  #define AppKey "{{6D6FC7B1-612C-495B-AE27-776CEF7A1B51}"
  #define InstallFolder "{autopf}\SmartQuietCinema"
  #define MenuFolder "{autoprograms}"
  #define DesktopFolder "{autodesktop}"
  #define ObjectPrefix ""
  #define CloseSeconds 45
  #define RenameAttempts 20
#endif

[Setup]
; The identity of the installation. Never change it, otherwise an existing installation is not found any more.
AppId={#AppKey}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
VersionInfoVersion={#AppVersion}
VersionInfoDescription={#AppName} Setup
VersionInfoProductName={#AppName}
OutputBaseFilename=SmartQuietCinema-Setup-{#AppVersion}-x64
SetupIconFile={#PayloadFolder}\appicon.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
; One fixed folder that only administrators can change. The helper gets administrator rights, so nobody else may be able to replace it.
DefaultDirName={#InstallFolder}
DisableDirPage=yes
UsePreviousAppDir=no
DirExistsWarning=no
DisableProgramGroupPage=yes
DisableReadyPage=yes
SetupArchitecture=x64
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
WizardStyle=modern dynamic
ShowLanguageDialog=yes
Compression=lzma2/max
SolidCompression=yes
; The script closes the application in the normal way, so that it can restore the sound. Windows must never end it instead.
CloseApplications=no
RestartApplications=no
SetupMutex={#ObjectPrefix}SmartQuietCinema.Setup,Global\{#ObjectPrefix}SmartQuietCinema.Setup
; The folder is always new, so an old list of files is never continued.
UninstallLogMode=overwrite
#ifdef TestFolder
PrivilegesRequired=lowest
CreateUninstallRegKey=no
UsePreviousTasks=no
UsePreviousLanguage=no
#else
PrivilegesRequired=admin
#endif

[Languages]
; Belarusian (Latin) has no own identifier in Windows, so it is only found in the list of the first dialog.
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "uk"; MessagesFile: "compiler:Languages\Ukrainian.isl"
Name: "be"; MessagesFile: "compiler:Default.isl,Languages\Belarusian.isl"
Name: "belatn"; MessagesFile: "compiler:Default.isl,Languages\BelarusianLatin.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Messages]
; The official translations use a long dash here, which this project does not use.
uk.SetupWindowTitle=Установлення - %1
uk.UninstallAppFullTitle=Видалення - %1
ru.SetupWindowTitle=Установка - %1
ru.UninstallAppFullTitle=Удаление - %1

#include "Languages\CustomMessages.iss"

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopShortcut}"; Flags: unchecked

[Files]
Source: "{#PayloadFolder}\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{#MenuFolder}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{#DesktopFolder}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

#ifndef TestFolder
[Registry]
; The helper records here whether it installed VB-CABLE. Only the record disappears, never VB-CABLE.
Root: HKLM64; Subkey: "SOFTWARE\SmartQuietCinema"; Flags: dontcreatekey uninsdeletekey
#endif

[Run]
; Never with the administrator rights of the installer.
Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Description: "{cm:LaunchApplication,{#AppName}}"; Flags: nowait postinstall skipifsilent runasoriginaluser; Check: IsInstalledCompletely

[UninstallDelete]
; The own remains of an interrupted operation.
Type: filesandordirs; Name: "{app}\VbCablePackage"
Type: filesandordirs; Name: "{app}.previous"
Type: filesandordirs; Name: "{app}.removed"

[Code]
const
  // The names of the objects that the application uses; see SingleInstanceGate, CloseRequest and MaintenanceLock.
  ApplicationMutex = 'Local\{#ObjectPrefix}SmartQuietCinema.SingleInstance.Main';
  CloseEvent = 'Local\{#ObjectPrefix}SmartQuietCinema.SingleInstance.Close';
  MaintenanceMutex = 'Global\{#ObjectPrefix}SmartQuietCinema.Maintenance';
  DeviceMutex = 'Global\{#ObjectPrefix}SmartQuietCinema.DeviceOperation';
  SetupMutexName = 'Global\{#ObjectPrefix}SmartQuietCinema.Setup';

  // The contract with the helper: see Program.DataResult, Program.DataFailed and UserDataState.
  HelperResult = $60000000;
  HelperResultMask = $7FFE0000;
  HelperFailed = $00010000;
  OtherUserFlag = 1;
  SettingsFlag = 2;
  LogsFlag = 4;
  WaitingFlags = 24;
  IncompatibleFlag = 32;
  CableFlag = 64;
  CableOwnedFlag = 128;

  SynchronizeAccess = $00100000;
  ModifyEventAccess = $0002;
  AccessDeniedError = 5;
  AlreadyExistsError = 183;
  AnyProcess = $FFFFFFFF;
  ReparsePoint = $400;

  PollMilliseconds = 250;
  CloseSeconds = {#CloseSeconds};
  RenameAttempts = {#RenameAttempts};
  RenameMilliseconds = 500;

type
  TMaintenance = (opInstall, opUpdate, opRepair, opDowngrade);

var
  Operation: TMaintenance;
  InstalledVersion: String;
  ChoicePage: TInputOptionWizardPage;
  Maintenance: THandle;
  IsPreviousAside, IsInstalled, IsComplete, IsLeaving: Boolean;
  // The decisions of the user about the uninstallation.
  IsInteractive, MustDeleteSettings, MustDeleteLogs, MustRemoveCable, IsUninstalled: Boolean;
  ResultText: String;

function OpenMutex(Access: DWORD; Inherit: BOOL; Name: String): THandle; external 'OpenMutexW@kernel32.dll stdcall';
function CreateNamedMutex(Security: THandle; Owner: BOOL; Name: String): THandle; external 'CreateMutexW@kernel32.dll stdcall';
function OpenEvent(Access: DWORD; Inherit: BOOL; Name: String): THandle; external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Event: THandle): BOOL; external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): BOOL; external 'CloseHandle@kernel32.dll stdcall';
function AllowSetForegroundWindow(Process: DWORD): BOOL; external 'AllowSetForegroundWindow@user32.dll stdcall';

// ---------------------------------------------------------------------------------------------------------------------------------------------------------------
// Coordination with the application and the helper
// ---------------------------------------------------------------------------------------------------------------------------------------------------------------

{ Checks whether a named mutex exists. One that cannot be opened exists too. }
function IsHeld(const Name: String): Boolean;
var
  Handle: THandle;
begin
  Handle := OpenMutex(SynchronizeAccess, False, Name);
  if Handle <> 0 then begin
    CloseHandle(Handle);
    Result := True;
  end else
    Result := DLLGetLastError = AccessDeniedError;
end;

{ Prevents a start of the application, also of a portable copy, until the operation has ended. }
procedure HoldMaintenance;
begin
  if Maintenance = 0 then Maintenance := CreateNamedMutex(0, False, MaintenanceMutex);
end;

procedure ReleaseMaintenance;
begin
  if Maintenance <> 0 then CloseHandle(Maintenance);
  Maintenance := 0;
end;

{ Shows a question with one action and a way out. With suppressed messages the given answer is used. }
function Ask(const Title, Text, Action: String; Silent: Integer): Boolean;
begin
  Result := SuppressibleTaskDialogMsgBox(FmtMessage(Title, ['{#AppName}']), FmtMessage(Text, ['{#AppName}']), mbConfirmation, MB_OKCANCEL, [Action, SetupMessage(msgButtonCancel)], 0, Silent) = IDOK;
end;

{ Asks the application to close like its user would do it, and waits. The application can show a question, so it may come to the front. }
function RequestClose: Boolean;
var
  Event: THandle;
  Page: TOutputMarqueeProgressWizardPage;
  Attempt: Integer;
begin
  Result := False;
  Event := OpenEvent(ModifyEventAccess, False, CloseEvent);
  if Event = 0 then begin
    Log('The running application does not know the request to close.');
    Exit;
  end;
  AllowSetForegroundWindow(AnyProcess);
  SetEvent(Event);
  CloseHandle(Event);
  if not IsUninstaller then begin
    Page := CreateOutputMarqueeProgressPage(SetupMessage(msgWizardPreparing), '');
    Page.SetText(FmtMessage(CustomMessage('Closing'), ['{#AppName}']), '');
    Page.Show;
  end;
  try
    for Attempt := 1 to CloseSeconds * 1000 / PollMilliseconds do begin
      if not IsHeld(ApplicationMutex) then begin
        Result := True;
        Break;
      end;
      if not IsUninstaller then Page.Animate;
      Sleep(PollMilliseconds);
    end;
  finally
    if not IsUninstaller then Page.Hide;
  end;
end;

{ Closes the running application after one question. It is never terminated. }
function CloseApplication: Boolean;
var
  MayTry: Boolean;
begin
  Result := not IsHeld(ApplicationMutex);
  if Result then Exit;
  MayTry := Ask(CustomMessage('RunningTitle'), CustomMessage('RunningText'), CustomMessage('ButtonCloseAndContinue'), IDOK);
  while MayTry and not Result do begin
    Result := RequestClose or not IsHeld(ApplicationMutex);
    if not Result then MayTry := Ask(CustomMessage('StillRunningTitle'), CustomMessage('StillRunningText'), CustomMessage('ButtonTryAgain'), IDCANCEL);
  end;
end;

{ Runs a task of the installed helper. The installer uses the account of the user at the screen, because the settings belong to it. Returns 0 when nothing is known. }
function RunHelper(const Task: String): Integer;
var
  Helper: String;
  IsStarted: Boolean;
begin
  Result := 0;
  Helper := ExpandConstant('{app}\{#HelperExe}');
  if not FileExists(Helper) then Exit;
  try
    if IsUninstaller then
      IsStarted := Exec(Helper, Task, '', SW_HIDE, ewWaitUntilTerminated, Result)
    else
      IsStarted := ExecAsOriginalUser(Helper, Task, '', SW_HIDE, ewWaitUntilTerminated, Result);
  except
    IsStarted := False;
  end;
  LogFmt('Helper %s: started %d, result %x', [Task, Integer(IsStarted), Result]);
  if not IsStarted then Result := 0;
end;

function IsHelperResult(Code: Integer): Boolean;
begin
  Result := Code and HelperResultMask = HelperResult;
end;

{ Reads what is known about the data of the user and VB-CABLE. Returns 0 when the helper gives no answer. }
function ReadStatus: Integer;
begin
  Result := RunHelper('data-status {#RecoveryFormat}');
  if not IsHelperResult(Result) then Result := 0;
end;

{ Opens the application without administrator rights, so that it can restore the sound. }
procedure OpenApplication;
var
  Code: Integer;
begin
  ReleaseMaintenance;
  // The uninstaller has no function for the account without administrator rights. The Explorer, which runs without them, starts the application for it.
  if IsUninstaller then
    Exec(ExpandConstant('{win}\explorer.exe'), ExpandConstant('"{app}\{#AppExe}"'), '', SW_SHOWNORMAL, ewNoWait, Code)
  else
    ExecAsOriginalUser(ExpandConstant('{app}\{#AppExe}'), '', ExpandConstant('{app}'), SW_SHOWNORMAL, ewNoWait, Code);
end;

// ---------------------------------------------------------------------------------------------------------------------------------------------------------------
// The files of an installation. The old version stays complete beside the new one until the new one is complete, so an interrupted operation can go back.
// ---------------------------------------------------------------------------------------------------------------------------------------------------------------

function CurrentFolder: String; begin Result := ExpandConstant('{#InstallFolder}'); end;
function PreviousFolder: String; begin Result := CurrentFolder + '.previous'; end;
function RemovedFolder: String; begin Result := CurrentFolder + '.removed'; end;

{ Compares an installation with its own list of files: one line for each file with its path, a vertical bar and its size. }
function HasAllFiles(const Folder: String): Boolean;
var
  Lines: TArrayOfString;
  Index, Bar: Integer;
  Size: Int64;
begin
  Result := LoadStringsFromFile(Folder + '\{#ManifestName}', Lines) and (GetArrayLength(Lines) > 0);
  if not Result then Exit;
  for Index := 0 to GetArrayLength(Lines) - 1 do begin
    Bar := Pos('|', Lines[Index]);
    if (Bar = 0) or not FileSize64(Folder + '\' + Copy(Lines[Index], 1, Bar - 1), Size) or (IntToStr(Size) <> Copy(Lines[Index], Bar + 1, MaxInt)) then begin
      Log('Missing or different: ' + Lines[Index]);
      Result := False;
    end;
  end;
end;

{ Renames a folder. A program that has just ended, or a virus scanner, can keep it busy for a moment. }
function MoveFolder(const Source, Target: String): Boolean;
var
  Attempt: Integer;
begin
  Result := False;
  for Attempt := 1 to RenameAttempts do begin
    Result := RenameFile(Source, Target);
    if Result then Exit;
    Sleep(RenameMilliseconds);
  end;
  LogFmt('%s could not be renamed.', [Source]);
end;

{ Creates a shortcut again that the undone installation has removed. }
procedure RestoreShortcut(const Name: String);
var
  Target: String;
begin
  Target := CurrentFolder + '\{#AppExe}';
  try
    if not FileExists(Name) and FileExists(Target) then CreateShellLink(Name, '', Target, '', CurrentFolder, '', 0, SW_SHOWNORMAL);
  except
    Log('A shortcut could not be created again: ' + GetExceptionMessage);
  end;
end;

{ Puts the previous version back after an interrupted or failed operation. }
function RestorePrevious: Boolean;
begin
  Log('The previous version is restored.');
  if DirExists(CurrentFolder) then DelTree(CurrentFolder, True, True, True);
  Result := not DirExists(CurrentFolder) and MoveFolder(PreviousFolder, CurrentFolder);
  if Result then RestoreShortcut(ExpandConstant('{#MenuFolder}\{#AppName}.lnk'));
end;

{ Moves files back that did not belong to the previous version. Nothing that somebody else has stored there is deleted. }
procedure KeepUnknownFiles(const Known: TStringList; const Folder: String);
var
  Item: TFindRec;
  Name, Target: String;
begin
  if not FindFirst(PreviousFolder + '\' + Folder + '*', Item) then Exit;
  try
    repeat
      Name := Folder + Item.Name;
      Target := CurrentFolder + '\' + Name;
      if (Item.Name = '.') or (Item.Name = '..') or (Item.Attributes and ReparsePoint <> 0) then Continue;
      if Item.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0 then begin
        if CompareText(Name, 'VbCablePackage') <> 0 then KeepUnknownFiles(Known, Name + '\');
      end else if (Known.IndexOf(Name) < 0) and (CompareText(Name, '{#ManifestName}') <> 0) and (Pos('unins', Lowercase(Name)) <> 1) and not FileExists(Target) then begin
        ForceDirectories(ExtractFileDir(Target));
        if RenameFile(PreviousFolder + '\' + Name, Target) then Log('Kept an unknown file: ' + Name);
      end;
    until not FindNext(Item);
  finally
    FindClose(Item);
  end;
end;

{ Removes the previous version after the new one is complete. }
procedure RemovePrevious;
var
  Lines: TArrayOfString;
  Known: TStringList;
  Index: Integer;
begin
  Known := TStringList.Create;
  try
    if LoadStringsFromFile(PreviousFolder + '\{#ManifestName}', Lines) then
      for Index := 0 to GetArrayLength(Lines) - 1 do Known.Add(Copy(Lines[Index], 1, Pos('|', Lines[Index]) - 1));
    KeepUnknownFiles(Known, '');
  finally
    Known.Free;
  end;
  // Another name first: from now on an interruption must not bring the old version back.
  if MoveFolder(PreviousFolder, RemovedFolder) then DelTree(RemovedFolder, True, True, True);
end;

{ Finishes an operation that was interrupted, for example by a power failure, before anything else happens. }
procedure RecoverInterrupted;
begin
  if DirExists(RemovedFolder) then DelTree(RemovedFolder, True, True, True);
  if not DirExists(PreviousFolder) then Exit;
  Log('An earlier operation was interrupted.');
  if HasAllFiles(CurrentFolder) and FileExists(CurrentFolder + '\unins000.dat') then RemovePrevious else RestorePrevious;
end;

// ---------------------------------------------------------------------------------------------------------------------------------------------------------------
// Installation, repair, update and downgrade
// ---------------------------------------------------------------------------------------------------------------------------------------------------------------

{ Reads the version of the registered installation. An existing folder or a portable copy is no installation. }
function FindInstalledVersion: String;
begin
  Result := '';
#ifdef TestFolder
  GetVersionNumbersString(CurrentFolder + '\{#AppExe}', Result);
#else
  if RegKeyExists(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{#Copy(AppKey, 2)}_is1') then
    if not RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{#Copy(AppKey, 2)}_is1', 'DisplayVersion', Result) or (Result = '') then Result := '?';
#endif
end;

{ Compares both versions as numbers. An unreadable version can only be repaired or removed. }
function FindOperation: TMaintenance;
var
  Old, New: Int64;
  Order: Integer;
begin
  Result := opInstall;
  if InstalledVersion = '' then Exit;
  Result := opRepair;
  if not StrToVersion(InstalledVersion, Old) or not StrToVersion('{#AppVersion}', New) then Exit;
  Order := ComparePackedVersion(New, Old);
  if Order > 0 then Result := opUpdate else if Order < 0 then Result := opDowngrade;
end;

function HasParameter(const Name: String): Boolean;
var
  Index: Integer;
begin
  Result := False;
  for Index := 1 to ParamCount do if CompareText(ParamStr(Index), Name) = 0 then Result := True;
end;

function InitializeSetup: Boolean;
begin
  Result := True;
  RecoverInterrupted;
  InstalledVersion := FindInstalledVersion;
  Operation := FindOperation;
  LogFmt('Installed: "%s", this version: {#AppVersion}, operation: %d', [InstalledVersion, Ord(Operation)]);
  // A downgrade is permitted, but never without an explicit choice. Without a page the command line has to make it.
  if (Operation = opDowngrade) and WizardSilent and not HasParameter('/DOWNGRADE') then begin
    Log('A newer version is installed. Use /DOWNGRADE to replace it.');
    Result := False;
  end;
end;

procedure InitializeWizard;
var
  Option, Version: String;
begin
  if Operation = opInstall then Exit;
  case Operation of
    opUpdate: Option := CustomMessage('OptionUpdate');
    opDowngrade: Option := CustomMessage('OptionDowngrade');
  else
    Option := CustomMessage('OptionRepair');
  end;
  Version := InstalledVersion;
  if Version = '?' then Version := CustomMessage('UnknownVersion');
  ChoicePage := CreateInputOptionPage(wpWelcome, FmtMessage(CustomMessage('MaintenanceTitle'), ['{#AppName}']), CustomMessage('MaintenanceDescription'), FmtMessage(CustomMessage('MaintenanceVersions'), [Version, '{#AppVersion}']), True, False);
  ChoicePage.Add(FmtMessage(Option, ['{#AppVersion}']));
  ChoicePage.Add(FmtMessage(CustomMessage('OptionUninstall'), ['{#AppName}']));
  ChoicePage.SelectedValueIndex := 0;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  // The shortcut was decided by the first installation.
  Result := (PageID = wpSelectTasks) and (Operation <> opInstall);
end;

function IsInstalledCompletely: Boolean;
begin
  Result := IsComplete;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpSelectTasks then begin
    WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall);
    WizardForm.PageNameLabel.Caption := SetupMessage(msgWizardReady);
    WizardForm.PageDescriptionLabel.Caption := '';
    WizardForm.SelectTasksLabel.Caption := FmtMessage(CustomMessage('InstallIntroduction'), ['{#AppVersion}', CurrentFolder]);
  end else if (ChoicePage <> nil) and (CurPageID = ChoicePage.ID) then
    WizardForm.NextButton.Caption := CustomMessage('ButtonContinue')
  else if CurPageID = wpFinished then begin
    ReleaseMaintenance;
    if IsComplete then
      WizardForm.FinishedLabel.Caption := WizardForm.FinishedLabel.Caption + #13#10#13#10 + FmtMessage(CustomMessage('FinishedCable'), ['{#AppName}'])
    else
      WizardForm.FinishedLabel.Caption := CustomMessage('Incomplete');
    WizardForm.RunList.Top := WizardForm.RunList.Top + WizardForm.FinishedLabel.AdjustHeight + ScaleY(8);
  end;
end;

{ Starts the uninstaller, which has its own page, and leaves the wizard. }
procedure StartUninstaller;
var
  Code: Integer;
  Uninstaller: String;
begin
  Uninstaller := CurrentFolder + '\unins000.exe';
  if FileExists(Uninstaller) and Exec(Uninstaller, '/SILENT /ASK', '', SW_SHOWNORMAL, ewNoWait, Code) then begin
    IsLeaving := True;
    WizardForm.Close;
  end else
    SuppressibleMsgBox(FmtMessage(SetupMessage(msgUninstallNotFound), [Uninstaller]), mbError, MB_OK, IDOK);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := (ChoicePage = nil) or (CurPageID <> ChoicePage.ID) or (ChoicePage.SelectedValueIndex = 0);
  if not Result then StartUninstaller;
end;

procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  if IsLeaving then Confirm := False;
end;

{ Saves the settings before an older version replaces a newer one. Returns the text for the user when this is not possible. }
function PrepareDowngrade: String;
var
  Status: Integer;
begin
  Result := '';
  Status := ReadStatus;
  if Status and IncompatibleFlag <> 0 then begin
    Result := FmtMessage(CustomMessage('RestoreFirstText'), ['{#AppVersion}']);
    if Ask(CustomMessage('RestoreFirstTitle'), Result, FmtMessage(CustomMessage('ButtonOpenApplication'), ['{#AppName}']), IDCANCEL) then OpenApplication;
  end else if (Status = 0) or (RunHelper('data-backup ' + InstalledVersion) <> HelperResult) then
    Result := CustomMessage('BackupFailed');
end;

{ Does everything that is necessary before the first change of the files. Returns the text for the user when the operation cannot begin. }
function Prepare: String;
begin
  Result := '';
  if IsHeld(DeviceMutex) then
    Result := CustomMessage('DeviceBusy')
  else if not CloseApplication then
    Result := CustomMessage('StillRunningText')
  else if Operation = opDowngrade then
    Result := PrepareDowngrade;
  if (Result <> '') or not DirExists(CurrentFolder) then Exit;
  if DirExists(PreviousFolder) or not MoveFolder(CurrentFolder, PreviousFolder) then
    Result := FmtMessage(CustomMessage('FilesInUse'), ['{#AppName}'])
  else
    IsPreviousAside := True;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  HoldMaintenance;
  Result := Prepare;
  if Result <> '' then ReleaseMaintenance;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep <> ssPostInstall then Exit;
  IsInstalled := True;
  IsComplete := HasAllFiles(CurrentFolder);
  if IsPreviousAside then RemovePrevious;
  // Only for the log: it shows that the helper and its runtime work on this computer.
  ReadStatus;
end;

procedure DeinitializeSetup;
begin
  if IsPreviousAside and not IsInstalled then
    if RestorePrevious then
      SuppressibleMsgBox(CustomMessage('PreviousRestored'), mbInformation, MB_OK, IDOK)
    else
      SuppressibleMsgBox(CustomMessage('PreviousNotRestored'), mbError, MB_OK, IDOK);
  ReleaseMaintenance;
end;

// ---------------------------------------------------------------------------------------------------------------------------------------------------------------
// Uninstallation
// ---------------------------------------------------------------------------------------------------------------------------------------------------------------

{ Adds a text below the previous control. }
function AddText(Form: TSetupForm; var Top: Integer; const Text: String; Indent: Integer): TNewStaticText;
begin
  Result := TNewStaticText.Create(Form);
  Result.Parent := Form;
  Result.Left := ScaleX(16 + Indent);
  Result.Top := Top;
  Result.Width := Form.ClientWidth - Result.Left - ScaleX(16);
  Result.AutoSize := False;
  Result.WordWrap := True;
  Result.Caption := FmtMessage(Text, ['{#AppName}']);
  Result.AdjustHeight;
  Top := Result.Top + Result.Height + ScaleY(10);
end;

{ Adds an option that is off, with its explanation. }
function AddOption(Form: TSetupForm; var Top: Integer; const Caption, Note: String): TNewCheckBox;
begin
  Result := TNewCheckBox.Create(Form);
  Result.Parent := Form;
  Result.Left := ScaleX(16);
  Result.Top := Top;
  Result.Width := Form.ClientWidth - ScaleX(32);
  Result.Height := ScaleY(18);
  Result.Caption := Caption;
  Top := Result.Top + Result.Height + ScaleY(2);
  if Note <> '' then AddText(Form, Top, Note, 18) else Top := Top + ScaleY(8);
end;

{ Builds the only page of the uninstallation and returns whether the user agreed. With a height of 0 it only measures the page and returns the height. }
function ShowOptions(Status: Integer; var Height: Integer): Boolean;
var
  Form: TSetupForm;
  Accept, Cancel: TNewButton;
  Settings, Logs, Cable: TNewCheckBox;
  Top: Integer;
  Note: String;
begin
  Form := CreateCustomForm(480, Height, True, True);
  try
    Form.Caption := FmtMessage(SetupMessage(msgUninstallAppFullTitle), ['{#AppName}']);
    Top := ScaleY(16);
    AddText(Form, Top, CustomMessage('UninstallIntroduction'), 0);
    if Status and OtherUserFlag <> 0 then AddText(Form, Top, CustomMessage('OtherUser'), 0);
    if Status and SettingsFlag <> 0 then Settings := AddOption(Form, Top, CustomMessage('DeleteSettings'), CustomMessage('DeleteSettingsNote'));
    if Status and LogsFlag <> 0 then Logs := AddOption(Form, Top, CustomMessage('DeleteLogs'), '');
    if Status and (SettingsFlag or LogsFlag) <> 0 then AddText(Form, Top, CustomMessage('SharedData'), 18);
    if Status and CableFlag <> 0 then begin
      if Status and CableOwnedFlag <> 0 then Note := CustomMessage('RemoveCableOwned') else Note := CustomMessage('RemoveCableUnknown');
      Cable := AddOption(Form, Top, CustomMessage('RemoveCable'), Note);
    end;

    Cancel := TNewButton.Create(Form);
    Cancel.Parent := Form;
    Cancel.Caption := SetupMessage(msgButtonCancel);
    Accept := TNewButton.Create(Form);
    Accept.Parent := Form;
    Accept.Caption := CustomMessage('ButtonUninstall');
    Cancel.Width := Form.CalculateButtonWidth([Accept.Caption, Cancel.Caption]);
    Accept.Width := Cancel.Width;
    Cancel.Height := ScaleY(25);
    Accept.Height := Cancel.Height;
    Cancel.Left := Form.ClientWidth - Cancel.Width - ScaleX(16);
    Accept.Left := Cancel.Left - Accept.Width - ScaleX(8);
    Cancel.Top := Top + ScaleY(8);
    Accept.Top := Cancel.Top;
    Cancel.ModalResult := mrCancel;
    Cancel.Cancel := True;
    Accept.ModalResult := mrOk;
    Accept.Default := True;

    Result := False;
    if Height = 1 then begin
      // CreateCustomForm scales the height itself.
      Height := (Cancel.Top + Cancel.Height + ScaleY(16)) * 1000 / ScaleY(1000) + 1;
      Exit;
    end;
    Form.ActiveControl := Cancel;
    Result := Form.ShowModal = mrOk;
    MustDeleteSettings := (Settings <> nil) and Settings.Checked;
    MustDeleteLogs := (Logs <> nil) and Logs.Checked;
    MustRemoveCable := (Cable <> nil) and Cable.Checked;
  finally
    Form.Free;
  end;
end;

{ Shows the page with its exact height. }
function AskOptions(Status: Integer): Boolean;
var
  Height: Integer;
begin
  Height := 1;
  ShowOptions(Status, Height);
  Result := ShowOptions(Status, Height);
end;

{ Handles an output that still waits for its restoration. The record is never deleted. }
function MayIgnoreWaiting: Boolean;
begin
  Result := True;
  MustRemoveCable := False;
  if not IsInteractive then Exit;
  case TaskDialogMsgBox(CustomMessage('WaitingTitle'), FmtMessage(CustomMessage('WaitingText'), ['{#AppName}']), mbInformation, MB_YESNOCANCEL, [FmtMessage(CustomMessage('ButtonOpenApplication'), ['{#AppName}']), CustomMessage('ButtonUninstallAnyway'), SetupMessage(msgButtonCancel)], 0) of
    IDYES: begin
      OpenApplication;
      Result := False;
    end;
    IDNO: Result := True;
  else
    Result := False;
  end;
end;

{ Waits for the setup that has started this uninstallation, and then keeps another one away. }
function HoldSetup: Boolean;
var
  Attempt: Integer;
begin
  for Attempt := 1 to RenameAttempts do begin
    Result := not CheckForMutexes(SetupMutexName);
    if Result then begin
      CreateMutex(SetupMutexName);
      Exit;
    end;
    Sleep(RenameMilliseconds);
  end;
  SuppressibleMsgBox(SetupMessage(msgSetupAlreadyRunning), mbError, MB_OK, IDOK);
end;

function InitializeUninstall: Boolean;
var
  Code, Status: Integer;
begin
  Result := False;
  IsInteractive := HasParameter('/ASK');
  if not UninstallSilent and not IsInteractive then begin
    // Inno Setup would only ask whether everything should be removed. The own page of a second start explains what stays.
    Exec(ExpandConstant('{uninstallexe}'), '/SILENT /ASK', '', SW_SHOWNORMAL, ewNoWait, Code);
    Exit;
  end;
  if not HoldSetup then Exit;
  if IsInteractive and not AskOptions(ReadStatus) then Exit;

  HoldMaintenance;
  if IsHeld(DeviceMutex) then begin
    SuppressibleMsgBox(CustomMessage('DeviceBusy'), mbError, MB_OK, IDOK);
    Exit;
  end;
  if not CloseApplication then Exit;
  // Only now it is known whether the application could restore everything.
  Status := ReadStatus;
  Result := (Status and WaitingFlags = 0) or MayIgnoreWaiting;
end;

procedure AddResult(const Text: String);
begin
  ResultText := ResultText + #13#10#13#10 + Text;
end;

{ Removes what the user has selected. The helper does it, so this happens before its files disappear. }
procedure RemoveSelected;
var
  Status: Integer;
begin
  if MustRemoveCable then begin
    RunHelper('vbcable-remove');
    // The result of a program is no proof. Only a new inspection is.
    Status := ReadStatus;
    if (Status <> 0) and (Status and CableFlag = 0) then AddResult(CustomMessage('ResultCableRemoved')) else AddResult(CustomMessage('ResultCableUnknown'));
  end;
  Status := HelperResult;
  if MustDeleteSettings and (RunHelper('data-delete-settings') <> HelperResult) then Status := HelperFailed;
  if MustDeleteLogs and (RunHelper('data-delete-logs') <> HelperResult) then Status := HelperFailed;
  if Status = HelperFailed then AddResult(CustomMessage('ResultDataKept'));
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then RemoveSelected;
  if CurUninstallStep = usDone then IsUninstalled := True;
end;

procedure DeinitializeUninstall;
begin
  ReleaseMaintenance;
  if IsInteractive and IsUninstalled then SuppressibleMsgBox(FmtMessage(CustomMessage('UninstallFinished'), ['{#AppName}']) + ResultText, mbInformation, MB_OK, IDOK);
end;
