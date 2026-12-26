; Built by package.ps1. Installs for the current user, without administrator rights.
; Python and the libraries are inside. The models are not: the program downloads them itself.
[Setup]
AppId={{6E0B7A52-3C1D-4B0E-9B57-5A0C6C1E7D41}
AppName={cm:Program}
AppVersion={#Version}
AppVerName={cm:Title}, {#Version}
AppPublisher=IavnFGV
VersionInfoDescription=HandySteno {#Version}
DefaultDirName={localappdata}\Programs\HandySteno
DisableProgramGroupPage=yes
DefaultGroupName={cm:Program}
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
; The language of Windows; an update keeps the one chosen before.
ShowLanguageDialog=no
SetupIconFile={#Payload}\app\app.ico
UninstallDisplayIcon={app}\app\HandySteno.exe
UninstallDisplayName={cm:Title}
SetupLogging=yes
; Windows' own "close the applications" would also offer to close an editor or a browser.
CloseApplications=no
RestartApplications=no

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ru.Program=Ромашка
en.Program=Busy Daisy
ru.Title=Ромашка – превращает звонки в текст
en.Title=Busy Daisy – turns calls into text
ru.Desktop=Ярлык на рабочем столе
en.Desktop=Desktop shortcut
ru.Demo=Ромашка, показ на выдуманном звонке
en.Demo=Busy Daisy, demo with an invented call
ru.Launch=Запустить Ромашку
en.Launch=Start Busy Daisy
ru.Unknown=Не удалось проверить, запущена ли Ромашка. Закройте её и повторите.
en.Unknown=Could not check whether Busy Daisy is running. Close it and try again.
ru.Running=Ромашка ещё работает. Закройте её и повторите. Файлы не изменены.
en.Running=Busy Daisy is still running. Close it and try again. No files were changed.
ru.Close=Сейчас работает:%n%n%1%nЗакрыть и продолжить?%n%nЕсли идёт звонок, запись остановится и сохранится. На это даётся минута.
en.Close=Running now:%n%n%1%nClose and continue?%n%nIf a call is going on, the recording stops and is saved. This takes up to a minute.
ru.Source=В этой папке лежит исходный код. Выберите другую.
en.Source=This folder holds the source code. Choose another one.
ru.Models=Удалить и скачанные модели? Это около гигабайта.%n%nЗаписи звонков останутся в любом случае.
en.Models=Delete the downloaded models too? They take about a gigabyte.%n%nRecordings of calls stay in any case.

[Tasks]
Name: "desktopicon"; Description: "{cm:Desktop}"; Flags: unchecked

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
Name: "{group}\{cm:Program}"; Filename: "{app}\app\HandySteno.exe"
Name: "{group}\{cm:Demo}"; Filename: "{app}\app\HandySteno.exe"; Parameters: "--demo"
Name: "{autodesktop}\{cm:Program}"; Filename: "{app}\app\HandySteno.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\app\HandySteno.exe"; Description: "{cm:Launch}"; Flags: postinstall nowait skipifsilent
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
  Result := CustomMessage('Unknown');
  if not Processes(Script, '', Code) then exit;
  if Code = 0 then begin
    Result := '';
    exit;
  end;
  if Code <> 64 then exit;
  Result := CustomMessage('Running');
  LoadStringFromFile(ExpandConstant('{tmp}\running.txt.names'), Names);
  Log('Running: ' + String(Names));
  if Silent then exit; { Nobody was asked, so nothing may be stopped. }
  if MsgBox(FmtMessage(CustomMessage('Close'), [String(Names)]),
    mbConfirmation, MB_YESNO or MB_DEFBUTTON2) <> IDYES then exit;
  if Processes(Script, ' -Stop', Code) and (Code = 0) then Result := '';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if DirExists(ExpandConstant('{app}\.git')) then begin
    Result := CustomMessage('Source');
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
  Models, Line: String;
begin
  { The line that starts this very copy with Windows. }
  if (CurUninstallStep = usPostUninstall) and
    RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'HandySteno', Line) and
    (Pos(Lowercase(ExpandConstant('"{app}\')), Lowercase(Line)) = 1) then
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'HandySteno');
  if (CurUninstallStep <> usPostUninstall) or UninstallSilent then exit;
  { Another copy of the program may use the same models, so the person decides. }
  Models := ExpandConstant('{localappdata}\HandySteno\models');
  if DirExists(Models) and (MsgBox(CustomMessage('Models'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES) then
    DelTree(Models, True, True, True);
end;

{ The window of the garden shows how much is done while Setup itself is not seen. }
#include "..\busy-garden\installer\progress.iss"
