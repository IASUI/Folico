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
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "..\dist\portable\Folico.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\portable\app\*"; DestDir: "{app}\app"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\Folico.exe"; IconFilename: "{app}\Folico.exe"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\Folico.exe"; IconFilename: "{app}\Folico.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional icons:"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\cache"
Type: filesandordirs; Name: "{app}\data"

[Run]
Filename: "{app}\Folico.exe"; Description: "Launch Folico"; Flags: nowait postinstall skipifsilent

[Code]
var
  DownloadPage: TDownloadWizardPage;
  NeedDotNet8: Boolean;
  NeedWinAppRuntime: Boolean;

function HasDotNet8Desktop(): Boolean;
var
  FindRec: TFindRec;
  BasePath: String;
begin
  Result := False;
  BasePath := ExpandConstant('{pf64}\dotnet\shared\Microsoft.WindowsDesktop.App\8.*');
  if FindFirst(BasePath, FindRec) then
  begin
    Result := True;
    FindClose(FindRec);
  end;
end;

function HasWinAppRuntime17(): Boolean;
var
  OutCode: Integer;
begin
  Result := Exec('powershell.exe',
    '-NoProfile -Command "if (Get-AppxPackage -Name ''Microsoft.WindowsAppRuntime.1.7*'') { exit 0 } else { exit 1 }"',
    '', SW_HIDE, ewWaitUntilTerminated, OutCode) and (OutCode = 0);
end;

procedure InitializeWizard;
begin
  NeedDotNet8 := not HasDotNet8Desktop();
  NeedWinAppRuntime := not HasWinAppRuntime17();
  DownloadPage := CreateDownloadPage('Installing Required Runtimes',
    'Downloading missing Windows Desktop runtime components...', nil);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  OutCode: Integer;
begin
  Result := True;
  if (CurPageID = wpReady) and (NeedDotNet8 or NeedWinAppRuntime) then
  begin
    DownloadPage.Clear;
    if NeedDotNet8 then
      DownloadPage.Add('https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe', 'dotnet8-desktop.exe', '');
    if NeedWinAppRuntime then
      DownloadPage.Add('https://aka.ms/windowsappsdk/1.7/latest/windowsappruntimeinstall-x64.exe', 'winappruntime17.exe', '');
    DownloadPage.Show;
    try
      try
        DownloadPage.Download;
        if NeedDotNet8 then
          Exec(ExpandConstant('{tmp}\dotnet8-desktop.exe'), '/install /quiet /norestart', '', SW_HIDE, ewWaitUntilTerminated, OutCode);
        if NeedWinAppRuntime then
          Exec(ExpandConstant('{tmp}\winappruntime17.exe'), '--quiet', '', SW_HIDE, ewWaitUntilTerminated, OutCode);
      except
        MsgBox('Runtime download failed. You may install .NET 8 Desktop Runtime and Windows App Runtime 1.7 manually.', mbInformation, MB_OK);
      end;
    finally
      DownloadPage.Hide;
    end;
  end;
end;
