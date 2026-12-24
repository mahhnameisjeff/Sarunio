; The installer for one user, without administrator rights: the program, an entry in the Start menu and one to uninstall it,
; and nothing else. Built by publish.ps1, which passes AppVersion, AppFolder (the program with installed.txt in it) and
; Picture (the icon of the app as a PNG).

#ifndef AppFolder
  #error Run publish.ps1. It lays out the program and then builds this.
#endif
#if !FileExists(AddBackslash(AppFolder) + "installed.txt")
  #error Without installed.txt the app would save next to the program.
#endif

[Setup]
; Never to change: a new version finds the old one by it.
AppId={{256CF7D2-5570-497C-8CF1-5163BDA6F5A9}
AppName=Sarunio
AppVersion={#AppVersion}
AppVerName=Sarunio {#AppVersion}
AppPublisher=mahhnameisjeff
AppPublisherURL=https://github.com/mahhnameisjeff/Sarunio
VersionInfoVersion={#AppVersion}
PrivilegesRequired=lowest
DefaultDirName={autopf}\Sarunio
DisableProgramGroupPage=yes
; FindFolderProblem is stricter than the usual question.
DirExistsWarning=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
; Held by SingleInstance.cs, so neither installing nor uninstalling goes on while the app runs.
AppMutex=Sarunio-installed
SetupMutex=Sarunio-setup
RestartApplications=no
WizardStyle=modern dynamic
SetupIconFile=..\src\Sarunio.App\Assets\sarunio.ico
WizardImageFile={#Picture}
WizardSmallImageFile={#Picture}
UninstallDisplayIcon={app}\Sarunio.exe
Compression=lzma2/max
SolidCompression=yes
OutputBaseFilename=Sarunio-{#AppVersion}-win-x64-setup

[InstallDelete]
; What an older version had and this one does not. The app loads every engine it finds, so an old one would do harm.
Type: files; Name: "{app}\*.dll"
Type: filesandordirs; Name: "{app}\runtimes"
Type: filesandordirs; Name: "{app}\kokoro-voices"
Type: filesandordirs; Name: "{app}\kokoro-pronunciation"
Type: filesandordirs; Name: "{app}\sarunio-drawing"
Type: filesandordirs; Name: "{app}\tools"
Type: filesandordirs; Name: "{app}\starter"
Type: filesandordirs; Name: "{app}\licenses"

[Files]
Source: "{#AppFolder}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Sarunio"; Filename: "{app}\Sarunio.exe"; WorkingDir: "{app}"

[Run]
Filename: "{app}\Sarunio.exe"; Description: "Start Sarunio"; Flags: nowait postinstall skipifsilent

[Messages]
FinishedHeadingLabel=Sarunio is installed
FinishedLabel=You find it in the Start menu.
ConfirmUninstall=Remove %1 from this PC?%n%nIf there is something of yours, you are asked next whether to keep it.
UninstalledAll=%1 was removed from this PC.

[Code]
var
  DeletesModels, DeletesData: Boolean;

{ Where the installed app saves; see AppFolders.cs. }
function OwnFolder(): String;
begin
  Result := ExpandConstant('{localappdata}\Sarunio');
end;

function IsEmptyFolder(const Folder: String): Boolean;
var
  Found: TFindRec;
begin
  Result := True;
  if FindFirst(AddBackslash(Folder) + '*', Found) then
  try
    repeat
      if (Found.Name <> '.') and (Found.Name <> '..') then
        Result := False;
    until not Result or not FindNext(Found);
  finally
    FindClose(Found);
  end;
end;

{ The picture on the last page has room for a tall one, and would be stretched. }
procedure InitializeWizard();
begin
  with WizardForm.WizardBitmapImage2 do
  begin
    Top := ScaleY(32);
    Height := Width;
  end;
end;

{ Files in the folder of the program are deleted by a new version and by uninstalling, so nothing else may be in it. }
function FindFolderProblem(const Folder: String): String;
begin
  Result := '';
  if Pos(Lowercase(AddBackslash(OwnFolder())), Lowercase(AddBackslash(Folder))) = 1 then
    Result := 'Sarunio saves your characters, conversations and models in ' + OwnFolder() + '. The program needs a folder of its own, so choose another one.'
  else if FileExists(AddBackslash(Folder) + 'Sarunio.exe') and FileExists(AddBackslash(Folder) + 'installed.txt') then
    Log('An older version is there, and is replaced.')
  else if FileExists(AddBackslash(Folder) + 'Sarunio.exe') then
    Result := 'The Sarunio in ' + Folder + ' was unpacked from the zip and keeps your characters, conversations and models right there. It goes on working as it is. Choose another folder for this one.'
  else if DirExists(Folder) and not IsEmptyFolder(Folder) then
    Result := 'There are other files in ' + Folder + '. Choose a new or an empty folder.';
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Problem: String;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    Problem := FindFolderProblem(WizardDirValue());
    if Problem <> '' then
    begin
      SuppressibleMsgBox(Problem, mbError, MB_OK, IDOK);
      Result := False;
    end;
  end;
end;

{ Once more, because the page with the folder is not shown when there is an older version. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := FindFolderProblem(WizardDirValue());
end;

{ Links to other places are not followed, as DelTree does not follow them either. }
function MeasureFolder(const Folder: String): Int64;
var
  Found: TFindRec;
begin
  Result := 0;
  if FindFirst(AddBackslash(Folder) + '*', Found) then
  try
    repeat
      if (Found.Attributes and FILE_ATTRIBUTE_DIRECTORY) = 0 then
        Result := Result + Int64(Found.SizeHigh) * 65536 * 65536 + Int64(Found.SizeLow)
      else if (Found.Name <> '.') and (Found.Name <> '..') and ((Found.Attributes and FILE_ATTRIBUTE_REPARSE_POINT) = 0) then
        Result := Result + MeasureFolder(AddBackslash(Folder) + Found.Name);
    until not FindNext(Found);
  finally
    FindClose(Found);
  end;
end;

function DescribeSize(const Bytes: Int64): String;
var
  Megabytes: Int64;
begin
  Megabytes := Bytes div 1048576;
  if Megabytes >= 1024 then
    Result := IntToStr(Megabytes div 1024) + '.' + IntToStr((Megabytes mod 1024) * 10 div 1024) + ' GB'
  else
    Result := IntToStr(Megabytes) + ' MB';
end;

{ Unticked, so whoever just goes on keeps everything. }
function AddBox(const Form: TSetupForm; const Caption: String; var Y: Integer): TNewCheckBox;
begin
  Result := TNewCheckBox.Create(Form);
  Result.Parent := Form;
  Result.SetBounds(ScaleX(16), Y, Form.ClientWidth - ScaleX(32), ScaleY(24));
  Result.Caption := Caption;
  Y := Y + Result.Height + ScaleY(8);
end;

function AddButton(const Form: TSetupForm; const Caption: String; const ModalResult, Y: Integer): TNewButton;
begin
  Result := TNewButton.Create(Form);
  Result.Parent := Form;
  Result.Caption := Caption;
  Result.Width := Form.CalculateButtonWidth(['Uninstall', 'Cancel']);
  Result.Height := ScaleY(24);
  Result.Top := Y;
  Result.ModalResult := ModalResult;
end;

{ Asks what else to delete. Cancel, or closing the window, leaves everything as it is, the program as well. }
procedure AskWhatElseToDelete();
var
  Form: TSetupForm;
  Text: TNewStaticText;
  Models, Data: TNewCheckBox;
  Go, Stop: TNewButton;
  HasModels, HasData: Boolean;
  Y: Integer;
begin
  HasData := DirExists(OwnFolder() + '\data');
  HasModels := DirExists(OwnFolder() + '\models') or DirExists(OwnFolder() + '\tools') or DirExists(OwnFolder() + '\downloads');
  if not HasData and not HasModels then
    Exit;

  { Inno Setup scales this size itself, but none of the others. }
  Form := CreateCustomForm(480, 200, False, False);
  try
    Form.Caption := 'Uninstall Sarunio';

    Text := TNewStaticText.Create(Form);
    Text.Parent := Form;
    Text.Left := ScaleX(16);
    Text.Top := ScaleY(16);
    Text.AutoSize := False;
    Text.WordWrap := True;
    Text.Width := Form.ClientWidth - ScaleX(32);
    Text.Caption := 'What you leave unticked stays in ' + OwnFolder() + ', and is there again if you install Sarunio later.'
      + ' Models in other folders are never deleted.';
    Text.AdjustHeight();
    Y := Text.Top + Text.Height + ScaleY(16);

    if HasModels then
      Models := AddBox(Form, 'Also delete the &models and added parts (' + DescribeSize(MeasureFolder(OwnFolder() + '\models')
        + MeasureFolder(OwnFolder() + '\tools') + MeasureFolder(OwnFolder() + '\downloads')) + ')', Y);
    if HasData then
      Data := AddBox(Form, 'Also delete all &characters, conversations and settings, for good', Y);

    Y := Y + ScaleY(8);
    Go := AddButton(Form, '&Uninstall', mrOk, Y);
    Go.Default := True;
    Stop := AddButton(Form, 'Cancel', mrCancel, Y);
    Stop.Cancel := True;
    Stop.Left := Form.ClientWidth - ScaleX(16) - Stop.Width;
    Go.Left := Stop.Left - ScaleX(8) - Go.Width;
    Form.ClientHeight := Go.Top + Go.Height + ScaleY(16);
    Form.ActiveControl := Go;
    Form.FlipAndCenterIfNeeded(True, UninstallProgressForm, False);

    if Form.ShowModal() <> mrOk then
      Abort();
    DeletesModels := HasModels and Models.Checked;
    DeletesData := HasData and Data.Checked;
  finally
    Form.Free();
  end;
end;
{ Only what the app has made itself. Anything else someone has put there stays. }
procedure DeleteOwn(const Name: String);
begin
  if DirExists(OwnFolder() + '\' + Name) and not DelTree(OwnFolder() + '\' + Name, True, True, True) then
    SuppressibleMsgBox('Not everything in ' + OwnFolder() + '\' + Name + ' could be deleted, because something is using it. You can delete the folder yourself later.', mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  { By now the app is closed, and nothing is removed yet. Without questions, everything is kept. }
  if (CurUninstallStep = usUninstall) and not UninstallSilent() then
    AskWhatElseToDelete();

  if CurUninstallStep = usPostUninstall then
  begin
    if DeletesModels then
    begin
      DeleteOwn('downloads');
      DeleteOwn('models');
      DeleteOwn('tools');
    end;
    if DeletesData then
      DeleteOwn('data');
    { Goes only when it is empty. }
    if DeletesModels or DeletesData then
      RemoveDir(OwnFolder());
  end;
end;
