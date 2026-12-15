; Built by package.ps1. Installs for the current user, without administrator rights.
; The libraries and models are not inside: setup.cmd downloads them at the end of the installation.
[Setup]
AppId={{6E0B7A52-3C1D-4B0E-9B57-5A0C6C1E7D41}
AppName=Стенограф
AppVersion={#Version}
AppVerName=Стенограф {#Version}
AppPublisher=IavnFGV
VersionInfoDescription=HandySteno {#Version}
DefaultDirName={localappdata}\Programs\HandySteno
DisableProgramGroupPage=yes
DefaultGroupName=Стенограф
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputBaseFilename=HandySteno-{#Version}-win-x64-setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile={#Payload}\app\app.ico
UninstallDisplayIcon={app}\app\HandySteno.exe
UninstallDisplayName=Стенограф
SetupLogging=yes
; Windows' own "close the applications" would also offer to close an editor or a browser.
CloseApplications=no
RestartApplications=no

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "Ярлык на рабочем столе"; Flags: unchecked

[InstallDelete]
; Files that the new version no longer has, such as the key for feedback, must not stay.
Type: filesandordirs; Name: "{app}\app"
Type: filesandordirs; Name: "{app}\core"

[Files]
Source: "processes.ps1"; Flags: dontcopy
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Стенограф"; Filename: "{app}\app\HandySteno.exe"
Name: "{group}\Стенограф, показ на выдуманном звонке"; Filename: "{app}\app\HandySteno.exe"; Parameters: "--demo"
Name: "{group}\Докачать библиотеки и модели"; Filename: "{app}\setup.cmd"; IconFilename: "{app}\app\app.ico"
Name: "{group}\Научить различать собеседников"; Filename: "{app}\setup.cmd"; Parameters: "--speakers"; IconFilename: "{app}\app\app.ico"
Name: "{autodesktop}\Стенограф"; Filename: "{app}\app\HandySteno.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\app\HandySteno.exe"; Description: "Запустить Стенограф"; Flags: postinstall nowait skipifsilent

[UninstallDelete]
; Everything that setup.cmd downloaded. Recordings stay.
Type: filesandordirs; Name: "{app}\runtime"
Type: filesandordirs; Name: "{app}\models"

[Code]
function Processes(Script, Arguments: String; var Code: Integer): Boolean;
begin
  Result := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + Script + '" -Root "' + ExpandConstant('{app}') +
    '" -Snapshot "' + ExpandConstant('{tmp}\running.txt') + '"' + Arguments, '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

{ Empty when nothing from the folder is running any more, otherwise the reason to stop. }
function Free(Script: String; Silent: Boolean): String;
var
  Code: Integer;
  Names: AnsiString;
begin
  Result := '';
  if not DirExists(ExpandConstant('{app}')) then exit;
  Result := 'Не удалось проверить, запущен ли Стенограф. Закройте его и повторите.';
  if not Processes(Script, '', Code) then exit;
  if Code = 0 then begin
    Result := '';
    exit;
  end;
  if Code <> 64 then exit;
  Result := 'Стенограф ещё работает. Закройте его и повторите. Файлы не изменены.';
  LoadStringFromFile(ExpandConstant('{tmp}\running.txt.names'), Names);
  Log('Running: ' + String(Names));
  if Silent then exit; { Nobody was asked, so nothing may be stopped. }
  if MsgBox('Сейчас работает:' + #13#10#13#10 + String(Names) + #13#10 +
    'Закрыть и продолжить?' + #13#10#13#10 +
    'Если идёт звонок, запись остановится и сохранится. На это даётся минута.',
    mbConfirmation, MB_YESNO or MB_DEFBUTTON2) <> IDYES then exit;
  if Processes(Script, ' -Stop', Code) and (Code = 0) then Result := '';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if DirExists(ExpandConstant('{app}\.git')) then begin
    Result := 'В этой папке лежит исходный код. Выберите другую.';
    exit;
  end;
  { The new script, also when an older version is being replaced. }
  ExtractTemporaryFile('processes.ps1');
  Result := Free(ExpandConstant('{tmp}\processes.ps1'), WizardSilent);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if (CurStep <> ssPostInstall) or WizardSilent then exit;
  WizardForm.StatusLabel.Caption := 'Скачиваем библиотеки и модели. Ход виден в чёрном окне.';
  WizardForm.FilenameLabel.Caption := 'Первый раз это около 3,5 ГБ. Прерваться можно, потом продолжится с того же места.';
  if not Exec(ExpandConstant('{app}\setup.cmd'), '', ExpandConstant('{app}'), SW_SHOWNORMAL, ewWaitUntilTerminated, Code) or (Code <> 0) then
    MsgBox('Библиотеки и модели скачались не полностью, поэтому звонки пока не расшифровать.' + #13#10#13#10 +
      'Продолжить можно в любое время: меню «Пуск», «Стенограф», «Докачать библиотеки и модели».', mbInformation, MB_OK);
end;

function InitializeUninstall(): Boolean;
var
  Reason: String;
begin
  Reason := Free(ExpandConstant('{app}\installer\processes.ps1'), UninstallSilent);
  Result := Reason = '';
  if not Result and not UninstallSilent then MsgBox(Reason, mbError, MB_OK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usPostUninstall) and DirExists(ExpandConstant('{app}\recordings')) and not UninstallSilent then
    MsgBox('Записи звонков остались в папке' + #13#10 + ExpandConstant('{app}\recordings'), mbInformation, MB_OK);
end;
