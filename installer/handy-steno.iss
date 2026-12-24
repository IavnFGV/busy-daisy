; Built by package.ps1. Installs for the current user, without administrator rights.
; Python and the libraries are inside. The models are not: the program downloads them itself.
[Setup]
AppId={{6E0B7A52-3C1D-4B0E-9B57-5A0C6C1E7D41}
AppName=Ромашка
AppVersion={#Version}
AppVerName=Ромашка {#Version}
AppPublisher=IavnFGV
VersionInfoDescription=HandySteno {#Version}
DefaultDirName={localappdata}\Programs\HandySteno
DisableProgramGroupPage=yes
DefaultGroupName=Ромашка
; The old group had the old name.
UsePreviousGroup=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputBaseFilename=HandySteno-{#Version}-win-x64-setup
#ifdef Trial
Compression=lzma2/fast
#else
Compression=lzma2/max
#endif
LZMAUseSeparateProcess=yes
SolidCompression=yes
WizardStyle=modern
SetupIconFile={#Payload}\app\app.ico
UninstallDisplayIcon={app}\app\HandySteno.exe
UninstallDisplayName=Ромашка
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
Type: filesandordirs; Name: "{app}\runtime"
Type: files; Name: "{app}\setup.cmd"
Type: files; Name: "{app}\installer\fetch-python.ps1"
; Before 0.20 the program was called «Стенограф».
Type: files; Name: "{userprograms}\Стенограф\Стенограф.lnk"
Type: files; Name: "{userprograms}\Стенограф\Стенограф, показ на выдуманном звонке.lnk"
Type: files; Name: "{userprograms}\Стенограф\Докачать библиотеки и модели.lnk"
Type: files; Name: "{userprograms}\Стенограф\Научить различать собеседников.lnk"
Type: dirifempty; Name: "{userprograms}\Стенограф"
Type: files; Name: "{autodesktop}\Стенограф.lnk"

[Files]
Source: "processes.ps1"; Flags: dontcopy
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Ромашка"; Filename: "{app}\app\HandySteno.exe"
Name: "{group}\Ромашка, показ на выдуманном звонке"; Filename: "{app}\app\HandySteno.exe"; Parameters: "--demo"
Name: "{autodesktop}\Ромашка"; Filename: "{app}\app\HandySteno.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\app\HandySteno.exe"; Description: "Запустить Ромашку"; Flags: postinstall nowait skipifsilent
Filename: "{app}\app\HandySteno.exe"; Parameters: "{code:RelaunchArguments}"; Flags: nowait runascurrentuser; Check: Relaunch

[UninstallDelete]
; What appeared while the program worked. Recordings stay.
Type: filesandordirs; Name: "{app}\runtime"
Type: filesandordirs; Name: "{app}\models"

[Code]
function Relaunch: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:RELAUNCH|0}') = '1');
end;

function RelaunchArguments(Param: String): String;
begin
  Result := '--updated';
  if ExpandConstant('{param:DEMO|0}') = '1' then Result := Result + ' --demo';
end;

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
  Result := 'Не удалось проверить, запущена ли Ромашка. Закройте её и повторите.';
  if not Processes(Script, '', Code) then exit;
  if Code = 0 then begin
    Result := '';
    exit;
  end;
  if Code <> 64 then exit;
  Result := 'Ромашка ещё работает. Закройте её и повторите. Файлы не изменены.';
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

function InitializeUninstall(): Boolean;
var
  Reason: String;
begin
  Reason := Free(ExpandConstant('{app}\installer\processes.ps1'), UninstallSilent);
  Result := Reason = '';
  if not Result and not UninstallSilent then MsgBox(Reason, mbError, MB_OK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Models: String;
begin
  if (CurUninstallStep <> usPostUninstall) or UninstallSilent then exit;
  { Another copy of the program may use the same models, so the person decides. }
  Models := ExpandConstant('{localappdata}\HandySteno\models');
  if DirExists(Models) and (MsgBox('Удалить и скачанные модели? Это около гигабайта.' + #13#10#13#10 +
    'Записи звонков останутся в любом случае.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES) then
    DelTree(Models, True, True, True);
end;
