#define MyAppName "LogGrokX"
#define MyAppPublisher "LogGrokX"
#define MyAppURL "https://github.com/zhenyatnk/LogGrokX"
#define MyAppExeName "LogGrokX.exe"

#ifndef MyAppVersion
  #define MyAppVersion "0.0.0"
#endif
#ifndef MyAppIdLine
  #define MyAppIdLine "AppId={{E9F2AF62-B22A-458C-88CF-1078F8A6CB65}"
#endif
#ifndef MyArchSuffix
  #define MyArchSuffix "x64"
#endif
#ifndef MyArchitecturesAllowed
  #define MyArchitecturesAllowed "x64compatible"
#endif
#ifndef MyArchitecturesInstallIn64BitModeLine
  #define MyArchitecturesInstallIn64BitModeLine "ArchitecturesInstallIn64BitMode=x64compatible"
#endif
#ifndef MySourceDir
  #define MySourceDir "publish-x64"
#endif

[Setup]
{#MyAppIdLine}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputBaseFilename=LogGrokX-{#MyAppVersion}-{#MyArchSuffix}-setup
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed={#MyArchitecturesAllowed}
{#MyArchitecturesInstallIn64BitModeLine}
UninstallDisplayIcon={app}\{#MyAppExeName}
AppMutex=2A7759B1-AA14-4ABA-A05C-CFFEF9CE1D5A
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
#ifdef MySignTool
; Name of the Sign Tool passed to ISCC with /S. Signs Setup, its temporary self-copies and Uninstall.
SignTool={#MySignTool}
SignedUninstaller=yes
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "polish"; MessagesFile: "compiler:Languages\Polish.isl"
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "fileassoc_log"; Description: "{cm:AssocLog}"; GroupDescription: "{cm:FileAssoc}"
Name: "autoinstallupdates"; Description: "{cm:AutoInstallUpdates}"; GroupDescription: "{cm:Updates}"

[Dirs]
; Logs and crash dumps go under %ProgramData%\LogGrokX\Users\<user>. Grant the Users group
; modify access so each user can create their own subfolder without admin rights.
; (Per-user settings and caches live under %LOCALAPPDATA% and need no special permissions.)
Name: "{commonappdata}\LogGrokX"; Permissions: users-modify
Name: "{commonappdata}\LogGrokX\Users"; Permissions: users-modify

[Files]
Source: "{#MySourceDir}\*"; DestDir: "{app}"; Excludes: "appsettings.yaml,setup-defaults.ini"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[UninstallDelete]
Type: files; Name: "{app}\setup-defaults.ini"

[Registry]
Root: HKA; Subkey: "Software\Classes\.log\OpenWithProgids"; ValueType: string; ValueName: "LogGrokX.log"; ValueData: ""; Flags: uninsdeletevalue; Tasks: fileassoc_log
Root: HKA; Subkey: "Software\Classes\LogGrokX.log"; ValueType: string; ValueName: ""; ValueData: "{cm:LogFile}"; Flags: uninsdeletekey; Tasks: fileassoc_log
Root: HKA; Subkey: "Software\Classes\LogGrokX.log\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"; Tasks: fileassoc_log
Root: HKA; Subkey: "Software\Classes\LogGrokX.log\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: fileassoc_log

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[CustomMessages]
english.LogFile=Log File
russian.LogFile=Файл журнала
german.LogFile=Protokolldatei
french.LogFile=Fichier journal
spanish.LogFile=Archivo de registro
japanese.LogFile=ログファイル
polish.LogFile=Plik dziennika
brazilianportuguese.LogFile=Arquivo de log
english.FileAssoc=File associations:
english.AssocLog=Associate with .log files
russian.FileAssoc=Ассоциации файлов:
russian.AssocLog=Связать с файлами .log
german.FileAssoc=Dateizuordnungen:
german.AssocLog=Mit .log-Dateien verknüpfen
french.FileAssoc=Associations de fichiers :
french.AssocLog=Associer aux fichiers .log
spanish.FileAssoc=Asociaciones de archivos:
spanish.AssocLog=Asociar con archivos .log
japanese.FileAssoc=ファイルの関連付け:
japanese.AssocLog=.log ファイルに関連付ける
polish.FileAssoc=Skojarzenia plików:
polish.AssocLog=Skojarz z plikami .log
brazilianportuguese.FileAssoc=Associações de arquivos:
brazilianportuguese.AssocLog=Associar a arquivos .log
english.Updates=Updates:
english.AutoInstallUpdates=Install updates automatically
russian.Updates=Обновления:
russian.AutoInstallUpdates=Устанавливать обновления автоматически
german.Updates=Aktualisierungen:
german.AutoInstallUpdates=Updates automatisch installieren
french.Updates=Mises à jour :
french.AutoInstallUpdates=Installer automatiquement les mises à jour
spanish.Updates=Actualizaciones:
spanish.AutoInstallUpdates=Instalar actualizaciones automáticamente
japanese.Updates=更新:
japanese.AutoInstallUpdates=更新を自動的にインストールする
polish.Updates=Aktualizacje:
polish.AutoInstallUpdates=Automatycznie instaluj aktualizacje
brazilianportuguese.Updates=Atualizações:
brazilianportuguese.AutoInstallUpdates=Instalar atualizações automaticamente
english.UpdateModeWriteFailed=Could not save your update preference. Set it in LogGrokX under Settings → View.
russian.UpdateModeWriteFailed=Не удалось сохранить режим обновлений. Выберите его в LogGrokX в разделе «Настройки → Вид».
german.UpdateModeWriteFailed=Die Einstellung für Updates konnte nicht gespeichert werden. Wählen Sie sie in LogGrokX unter Einstellungen → Ansicht.
french.UpdateModeWriteFailed=Impossible d’enregistrer le mode de mise à jour. Sélectionnez-le dans LogGrokX sous Paramètres → Affichage.
spanish.UpdateModeWriteFailed=No se pudo guardar el modo de actualización. Selecciónelo en LogGrokX en Configuración → Vista.
japanese.UpdateModeWriteFailed=更新方法を保存できませんでした。LogGrokX の「設定 → 表示」で選択してください。
polish.UpdateModeWriteFailed=Nie można zapisać ustawienia aktualizacji. Wybierz je w LogGrokX w sekcji Ustawienia → Widok.
brazilianportuguese.UpdateModeWriteFailed=Não foi possível salvar o modo de atualização. Selecione-o no LogGrokX em Configurações → Exibição.

[Code]
function AppLanguage: String;
begin
  case ActiveLanguage of
    'russian': Result := 'ru';
    'german': Result := 'de';
    'french': Result := 'fr';
    'spanish': Result := 'es';
    'japanese': Result := 'ja';
    'polish': Result := 'pl';
    'brazilianportuguese': Result := 'pt-BR';
  else
    Result := 'en';
  end;
end;

function IsAutoUpdateRun: Boolean;
begin
  Result := ExpandConstant('{param:AUTOUPDATE|0}') = '1';
end;

procedure SetViewSetting(const FileName, Key, Value: String);
var
  S: AnsiString;
  P, E, LineStart: Integer;
  Indent: String;
begin
  if not LoadStringFromFile(FileName, S) then
    Exit;

  P := Pos(Key + ':', S);
  if P > 0 then
  begin
    E := P;
    while (E <= Length(S)) and (S[E] <> #13) and (S[E] <> #10) do
      E := E + 1;
    Delete(S, P, E - P);
    Insert(Key + ': ' + Value, S, P);
  end
  else
  begin
    P := Pos('ViewSettings:', S);
    if P = 0 then
      Exit;
    LineStart := P;
    while (LineStart > 1) and (S[LineStart - 1] = ' ') do
      LineStart := LineStart - 1;
    Indent := Copy(S, LineStart, P - LineStart);
    E := P;
    while (E <= Length(S)) and (S[E] <> #10) do
      E := E + 1;
    if E > Length(S) then
      S := S + #13#10;
    Insert(Indent + '  ' + Key + ': ' + Value + #13#10, S, E + 1);
  end;

  SaveStringToFile(FileName, S, False);
end;

procedure ApplyUpdateModeForSetupUser(const Mode: String);
var
  ResultCode: Integer;
  Started: Boolean;
begin
  ResultCode := -1;
  Started := False;
  try
    Started := ExecAsOriginalUser(ExpandConstant('{app}\{#MyAppExeName}'),
      '--apply-setup-update-mode ' + Mode, ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode);
  except
    Log(GetExceptionMessage);
  end;
  if Started and (ResultCode = 0) then
    Exit;

  Log(Format('Could not apply update mode for setup user (code %d)', [ResultCode]));
  if not WizardSilent then
    MsgBox(CustomMessage('UpdateModeWriteFailed'), mbError, MB_OK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Mode, Language, DefaultsFile, SetupDefaultsFile: String;
begin
  if CurStep <> ssPostInstall then
    Exit;

  SetupDefaultsFile := ExpandConstant('{app}\setup-defaults.ini');
  if IsAutoUpdateRun then
  begin
    Mode := GetIniString('ViewSettings', 'UpdateMode', '', SetupDefaultsFile);
    Language := GetIniString('ViewSettings', 'Language', '', SetupDefaultsFile);
  end
  else
  begin
    if WizardIsTaskSelected('autoinstallupdates') then
      Mode := 'install'
    else
      Mode := 'check';
    Language := AppLanguage;
    if not SetIniString('ViewSettings', 'UpdateMode', Mode, SetupDefaultsFile) then
      Log('Could not save setup default update mode');
    if not SetIniString('ViewSettings', 'Language', Language, SetupDefaultsFile) then
      Log('Could not save setup default language');
  end;

  DefaultsFile := ExpandConstant('{app}\appsettings.defaults.yaml');
  if (Mode = 'check') or (Mode = 'install') then
    SetViewSetting(DefaultsFile, 'UpdateMode', Mode);
  case Language of
    'en', 'ru', 'de', 'fr', 'es', 'ja', 'pl', 'pt-BR':
      SetViewSetting(DefaultsFile, 'Language', Language);
  end;
  if not IsAutoUpdateRun then
    ApplyUpdateModeForSetupUser(Mode);
end;
