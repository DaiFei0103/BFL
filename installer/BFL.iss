; BFL Windows 安装向导脚本（Inno Setup 6）
; 构建：先发布单文件 BFL.exe 到仓库根目录，再用 ISCC.exe 编译本脚本。

#define MyAppName "BFL"
#define MyAppVersion "0.4.0"
#define MyAppPublisher "DaiFei"
#define MyAppURL "https://github.com/DaiFei0103/BFL"
#define MyAppExeName "BFL.exe"

[Setup]
AppId={{8D9C3B7A-5E4F-4A1B-9C2D-6E7F8A0B1C2D}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}/releases
DefaultDirName={autopf}\BFL
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
LicenseFile={#SourcePath}..\LICENSE
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir={#SourcePath}Output
OutputBaseFilename=BFL-Setup-{#MyAppVersion}
SetupIconFile={#SourcePath}..\src\BFL\Assets\app.ico
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName} {#MyAppVersion}
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Default.isl,{#SourcePath}languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "在桌面创建快捷方式"; GroupDescription: "附加任务："; Flags: checkedonce

[Dirs]
; BFL 会在程序根目录读写以下目录，安装时预创建并确保普通用户可写
Name: "{app}\BF1"; Permissions: users-full
Name: "{app}\BF5"; Permissions: users-full
Name: "{app}\BF5\OfflineCompany"; Permissions: users-full
Name: "{app}\BF5\Loadout"; Permissions: users-full
Name: "{app}\BF5\Loadout\Backups"; Permissions: users-full
Name: "{app}\BF2042"; Permissions: users-full
Name: "{app}\Logs"; Permissions: users-full

[Files]
Source: "{#SourcePath}..\BFL.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourcePath}..\README.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\BFL"; Filename: "{app}\BFL.exe"
Name: "{group}\卸载 BFL"; Filename: "{uninstallexe}"
Name: "{autodesktop}\BFL"; Filename: "{app}\BFL.exe"; Tasks: desktopicon

[Run]
Filename: "https://dotnet.microsoft.com/zh-cn/download/dotnet/9.0/runtime?runtime=desktop"; Description: "下载安装 .NET 9 桌面运行时（当前系统未检测到，BFL 运行必需）"; Flags: shellexec postinstall skipifsilent; Check: NeedsDotNetRuntime
Filename: "{app}\BFL.exe"; Description: "立即启动 BFL"; Flags: nowait postinstall skipifsilent

[Code]
function HasDotNet9DesktopInRoot(Base: string): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if DirExists(Base) and FindFirst(Base + '\9.*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and 16) <> 0 then
        begin
          Result := True;
          exit;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

function NeedsDotNetRuntime: Boolean;
begin
  Result := not (HasDotNet9DesktopInRoot(GetEnv('ProgramFiles') + '\dotnet\shared\Microsoft.WindowsDesktop.App')
              or HasDotNet9DesktopInRoot(GetEnv('LocalAppData') + '\Microsoft\dotnet\shared\Microsoft.WindowsDesktop.App'));
end;
