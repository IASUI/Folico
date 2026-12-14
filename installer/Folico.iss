#define MyAppName "Folico"
#define MyAppPublisher "IASUI"
#define MyAppURL "https://github.com/IASUI/Folico"
#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif

[Setup]
AppId={{8D6B2A1E-9C4F-4E7A-B102-F011C0000001}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableDirPage=no
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
OutputBaseFilename=Folico-Setup-win-x64
SetupIconFile=..\src\Folico.App\Assets\Folico.ico
UninstallDisplayIcon={app}\Folico.exe
UninstallDisplayName={#MyAppName}
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
AppMutex=Global\Folico_SingleInstance_Mutex_v1
CloseApplications=force
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\dist\portable\Folico.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\portable\app\*"; DestDir: "{app}\app"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\Folico.exe"; IconFilename: "{app}\Folico.exe"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\Folico.exe"; IconFilename: "{app}\Folico.exe"; Tasks: desktopicon

[UninstallDelete]
Type: filesandordirs; Name: "{app}\app"
Type: filesandordirs; Name: "{app}\native"
Type: files; Name: "{app}\.portable"

[Run]
Filename: "{app}\Folico.exe"; Description: "{cm:LaunchProgram,Folico}"; Flags: nowait postinstall skipifsilent

[Code]
var
  DownloadPage: TDownloadWizardPage;
  NeedDotNet8: Boolean;
  NeedWinAppRuntime: Boolean;
  PrevInstallDir: String;

procedure CloseRunningFolico();
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /T /IM Folico.App.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /T /IM Folico.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(400);
end;

procedure CopyDirFilesIfMissing(const SrcDir, DstDir: String);
var
  FindRec: TFindRec;
  SrcPath, DstPath: String;
begin
  if not DirExists(SrcDir) then Exit;
  ForceDirectories(DstDir);
  if FindFirst(AddBackslash(SrcDir) + '*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Name <> '.') and (FindRec.Name <> '..') then
        begin
          SrcPath := AddBackslash(SrcDir) + FindRec.Name;
          DstPath := AddBackslash(DstDir) + FindRec.Name;
          if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
          begin
            CopyDirFilesIfMissing(SrcPath, DstPath);
          end
          else if not FileExists(DstPath) then
          begin
            FileCopy(SrcPath, DstPath, False);
          end;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

procedure MigrateLegacyDataFrom(const SourceRoot: String);
var
  RoamingDir, LocalCacheDir: String;
begin
  if (SourceRoot = '') or (not DirExists(SourceRoot)) then Exit;
  RoamingDir := ExpandConstant('{userappdata}\Folico');
  LocalCacheDir := ExpandConstant('{localappdata}\Folico\Cache');
  if DirExists(AddBackslash(SourceRoot) + 'data') then
    CopyDirFilesIfMissing(AddBackslash(SourceRoot) + 'data', RoamingDir);
  if DirExists(AddBackslash(SourceRoot) + 'icons') then
    CopyDirFilesIfMissing(AddBackslash(SourceRoot) + 'icons', AddBackslash(RoamingDir) + 'icons');
  if DirExists(AddBackslash(SourceRoot) + 'cache') then
    CopyDirFilesIfMissing(AddBackslash(SourceRoot) + 'cache', LocalCacheDir);
end;

function InitializeSetup(): Boolean;
var
  UninstallKey: String;
begin
  Result := True;
  PrevInstallDir := '';
  UninstallKey := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8D6B2A1E-9C4F-4E7A-B102-F011C0000001}_is1';
  if not RegQueryStringValue(HKCU, UninstallKey, 'InstallLocation', PrevInstallDir) then
    RegQueryStringValue(HKLM, UninstallKey, 'InstallLocation', PrevInstallDir);
  PrevInstallDir := RemoveBackslashUnlessRoot(Trim(PrevInstallDir));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseRunningFolico();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  CloseRunningFolico();
  Result := True;
end;

function DirHasPrefix(const BaseDir, Prefix: String): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if not DirExists(BaseDir) then Exit;
  if FindFirst(AddBackslash(BaseDir) + Prefix + '*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
        begin
          Result := True;
          Exit;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

function RegValuesHavePrefix(RootKey: Integer; const SubKey, Prefix: String): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := False;
  if RegGetValueNames(RootKey, SubKey, Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      if Pos(Prefix, Names[I]) = 1 then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function IsDotNet8DesktopInstalled(): Boolean;
var
  DotNetRoot: String;
  RegPath: String;
begin
  Result := False;
  DotNetRoot := GetEnv('DOTNET_ROOT');
  if (DotNetRoot <> '') and DirHasPrefix(AddBackslash(DotNetRoot) + 'shared\Microsoft.WindowsDesktop.App', '8.') then
  begin
    Result := True;
    Exit;
  end;
  if DirHasPrefix(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App'), '8.') then
  begin
    Result := True;
    Exit;
  end;
  RegPath := 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App';
  if RegValuesHavePrefix(HKLM32, RegPath, '8.') or RegValuesHavePrefix(HKLM64, RegPath, '8.') then
    Result := True;
end;

function IsWindowsAppRuntime17Installed(): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
  LowerName: String;
begin
  Result := False;
  if RegGetSubkeyNames(
    HKCU,
    'Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages',
    Names
  ) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      LowerName := Lowercase(Names[I]);
      if (Pos('microsoft.windowsappruntime.1.7_', LowerName) = 1) and (Pos('_x64__', LowerName) > 0) then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function OnDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  Result := True;
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(
    'Downloading Required Runtimes',
    'Downloading missing Microsoft runtime components (.NET 8 / Windows App Runtime 1.7)...',
    @OnDownloadProgress
  );
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  ResultCode: Integer;
  DotNetInstaller: String;
  WinAppInstaller: String;
begin
  Result := True;
  if CurPageID <> wpReady then Exit;

  NeedDotNet8 := not IsDotNet8DesktopInstalled();
  NeedWinAppRuntime := not IsWindowsAppRuntime17Installed();
  if (not NeedDotNet8) and (not NeedWinAppRuntime) then Exit;

  DownloadPage.Clear;
  if NeedDotNet8 then
    DownloadPage.Add('https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe', 'windowsdesktop-runtime-8-x64.exe', '');
  if NeedWinAppRuntime then
    DownloadPage.Add('https://aka.ms/windowsappsdk/1.7/latest/windowsappruntimeinstall-x64.exe', 'WindowsAppRuntimeInstall-x64.exe', '');

  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
    except
      if DownloadPage.AbortedByUser then
      begin
        Result := False;
        Exit;
      end;
      if MsgBox(
        '自动下载运行库失败：' + #13#10 + GetExceptionMessage + #13#10#13#10 +
        '是否仍继续安装 Folico？（可稍后手动安装 .NET 8 Desktop Runtime 与 Windows App Runtime 1.7）',
        mbConfirmation, MB_YESNO
      ) = IDYES then
        Exit
      else
      begin
        Result := False;
        Exit;
      end;
    end;

    if NeedDotNet8 then
    begin
      DotNetInstaller := ExpandConstant('{tmp}\windowsdesktop-runtime-8-x64.exe');
      if FileExists(DotNetInstaller) then
      begin
        DownloadPage.SetText('Installing .NET 8 Desktop Runtime (x64)...', 'Please wait...');
        ShellExec('', DotNetInstaller, '/install /passive /norestart', '', SW_SHOWNORMAL, ewWaitUntilTerminated, ResultCode);
      end;
    end;

    if NeedWinAppRuntime then
    begin
      WinAppInstaller := ExpandConstant('{tmp}\WindowsAppRuntimeInstall-x64.exe');
      if FileExists(WinAppInstaller) then
      begin
        DownloadPage.SetText('Installing Windows App Runtime 1.7 (x64)...', 'Please wait...');
        ShellExec('', WinAppInstaller, '--quiet', '', SW_SHOWNORMAL, ewWaitUntilTerminated, ResultCode);
      end;
    end;
  finally
    DownloadPage.Hide;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  AppDir: String;
begin
  if CurStep = ssPostInstall then
  begin
    AppDir := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
    if (PrevInstallDir <> '') and (CompareText(PrevInstallDir, AppDir) <> 0) then
      MigrateLegacyDataFrom(PrevInstallDir);
    MigrateLegacyDataFrom(AppDir);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RoamingDir: String;
  LocalDir: String;
  AppDir: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    CloseRunningFolico();
  end
  else if CurUninstallStep = usPostUninstall then
  begin
    AppDir := ExpandConstant('{app}');
    if DirExists(AddBackslash(AppDir) + 'app') then DelTree(AddBackslash(AppDir) + 'app', True, True, True);
    if DirExists(AddBackslash(AppDir) + 'native') then DelTree(AddBackslash(AppDir) + 'native', True, True, True);

    if not UninstallSilent then
    begin
      RoamingDir := ExpandConstant('{userappdata}\Folico');
      LocalDir := ExpandConstant('{localappdata}\Folico');
      if DirExists(RoamingDir) or DirExists(LocalDir) or DirExists(AddBackslash(AppDir) + 'data') or DirExists(AddBackslash(AppDir) + 'cache') then
      begin
        if MsgBox(
          '是否同时彻底删除 Folico 的全部用户配置、排除库、图标收藏库与本地缓存？' + #13#10#13#10 +
          '• 是(Y)：彻底清理全部数据与缓存（零残留）' + #13#10 +
          '• 否(N，默认)：保留用户配置与图标库，方便今后换目录重装自动延续',
          mbConfirmation,
          MB_YESNO or MB_DEFBUTTON2
        ) = IDYES then
        begin
          if DirExists(RoamingDir) then DelTree(RoamingDir, True, True, True);
          if DirExists(LocalDir) then DelTree(LocalDir, True, True, True);
          if DirExists(AddBackslash(AppDir) + 'data') then DelTree(AddBackslash(AppDir) + 'data', True, True, True);
          if DirExists(AddBackslash(AppDir) + 'cache') then DelTree(AddBackslash(AppDir) + 'cache', True, True, True);
        end;
      end;
    end;

    RemoveDir(AppDir);
  end;
end;