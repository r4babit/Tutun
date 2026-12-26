; Установщик Tutun для Windows в один файл (Inno Setup 6).
; Собирается скриптом installer\build-installer.ps1: он сначала делает dist\Tutun, потом этот файл.
; Сначала извлекаем полный комплект в Program Files. Там же запускается
; общий с ZIP-обновлением установщик в уже повышенном процессе.

#include "..\dist\Tutun-payload.iss"

#ifndef AppVer
  #define AppVer "1.0.0"
#endif

[Setup]
AppId={{5C7E4B1A-6A2D-4F0E-9B3C-7475747501AA}
AppName=Tutun
AppVersion={#AppVer}
AppVerName=Tutun {#AppVer}
AppPublisher=Tutun
DefaultDirName={autopf}\Tutun
UsePreviousAppDir=no
DisableDirPage=yes
; Две дополнительные копии для окна и сетевых компонентов.
ExtraDiskSpaceRequired={#PayloadExtraSpace}
; Не наследуем старые правила удаления по маске и завершение всех Tutun.exe.
UninstallLogMode=overwrite
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\dist
OutputBaseFilename=Tutun-Setup-{#AppVer}
SetupIconFile=..\src\Tutun.App\Assets\tutun.ico
UninstallDisplayIcon={app}\Tutun.exe
UninstallDisplayName=Tutun
#ifdef Fast
Compression=lzma2/fast
#else
Compression=lzma2/ultra64
#endif
SolidCompression=yes
WizardStyle=modern
SetupMutex=Global\Tutun.Setup
AppMutex=Local\Tutun.App
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "uk"; MessagesFile: "compiler:Languages\Ukrainian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[CustomMessages]
ru.Finishing=Завершаем установку Tutun…
en.Finishing=Finishing Tutun installation…
uk.Finishing=Завершуємо встановлення Tutun…
ru.InvalidFolder=Tutun можно установить только в %1.
en.InvalidFolder=Tutun can only be installed in %1.
uk.InvalidFolder=Tutun можна встановити лише в %1.
ru.InstallFailed=Не удалось установить Tutun. Код %1.
en.InstallFailed=Tutun installation failed. Error %1.
uk.InstallFailed=Не вдалося встановити Tutun. Код %1.

[Files]
; Tutun.exe должен извлекаться последним. До этого момента прежняя установка работает.
Source: "..\dist\Tutun\*"; Excludes: "\Tutun.exe"; DestDir: "{code:StagingDir}"; Flags: ignoreversion recursesubdirs deleteafterinstall; AfterInstall: CountFile
Source: "..\dist\Tutun\Tutun.exe"; DestDir: "{code:StagingDir}"; Flags: ignoreversion deleteafterinstall; AfterInstall: InstallTutun

[Icons]
Name: "{autoprograms}\Tutun"; Filename: "{app}\Tutun.exe"
Name: "{autodesktop}\Tutun"; Filename: "{app}\Tutun.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Tutun.exe"; Description: "{cm:LaunchProgram,Tutun}"; Flags: nowait postinstall skipifsilent runasoriginaluser; Check: Installed

[UninstallRun]
Filename: "{app}\Tutun.exe"; Parameters: "--uninstall-service"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveService"

[UninstallDelete]
; Папку службы создаёт сам Tutun, журнал и состояние — служба.
Type: filesandordirs; Name: "{app}\service"
; Старые выпуски Windows хранили вторую копию этих файлов в bin.
Type: files; Name: "{app}\bin\xray.exe"
Type: files; Name: "{app}\bin\sing-box.exe"
Type: files; Name: "{app}\bin\libcronet.dll"
Type: files; Name: "{app}\bin\geoip.dat"
Type: files; Name: "{app}\bin\geosite.dat"
Type: files; Name: "{app}\bin\geoip.dat.bak"
Type: files; Name: "{app}\bin\geosite.dat.bak"
Type: dirifempty; Name: "{app}\bin"
Type: filesandordirs; Name: "{commonappdata}\Tutun"

[Code]
var
  Extracted: Integer;
  Completed: Boolean;

function FileAttributes(Name: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function StagingDir(Param: String): String;
begin
  Result := ExpandConstant('{app}\.setup-') + ExtractFileName(ExpandConstant('{tmp}'));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Expected: String;
begin
  WizardForm.FilenameLabel.Visible := False;
  Expected := ExpandConstant('{autopf}\Tutun');
  Result := '';
  if (CompareText(RemoveBackslashUnlessRoot(ExpandConstant('{app}')), Expected) <> 0)
     or (DirExists(Expected) and ((FileAttributes(Expected) and $400) <> 0)) then
    Result := FmtMessage(CustomMessage('InvalidFolder'), [Expected])
  else if DirExists(StagingDir('')) or FileExists(StagingDir('')) then
    Result := FmtMessage(CustomMessage('InstallFailed'), ['183']);
end;

procedure CountFile;
begin
  Extracted := Extracted + 1;
end;

procedure InstallTutun;
var
  Stage: String;
  ExitCode: Integer;
begin
  CountFile;
  if Extracted <> {#PayloadCount} then
    RaiseException(FmtMessage(CustomMessage('InstallFailed'), ['13']));
  Stage := StagingDir('');
  WizardForm.StatusLabel.Caption := CustomMessage('Finishing');
  WizardForm.CancelButton.Enabled := False;
  if not Exec(Stage + '\Tutun.exe', '--setup', Stage, SW_HIDE, ewWaitUntilTerminated, ExitCode) or (ExitCode <> 0) then
    RaiseException(FmtMessage(CustomMessage('InstallFailed'), [IntToStr(ExitCode)]));
  Completed := True;
end;

function Installed: Boolean;
begin
  Result := Completed;
end;
