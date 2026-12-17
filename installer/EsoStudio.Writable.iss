; ESO Studio 可写虚拟目录版（B 版）安装脚本
; 编译：ISCC.exe installer\EsoStudio.Writable.iss
; 输出：build\installer\ESO-Studio-Writable-Setup-2.0.0.exe

#define AppName "ESO Studio 可写版"
#define AppVersion "2.0.0"
#define AppPublisher "ESO Project"
#define AppExe "Eso.Studio.exe"
#define AppId "9C4E8B72-5D63-4F18-AE90-2B7C6D1F4A83"
#define InstallDirName "ESO Studio Writable"
#define SourceDir "..\build\B"
#define DocsDir "..\docs\B-可写版"
#define OutputBaseFilename "ESO-Studio-Writable-Setup-2.0.0"

[Setup]
AppId={{{#AppId}}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
VersionInfoVersion=2.0.0.0
DefaultDirName=D:\{#InstallDirName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=..\build\installer
OutputBaseFilename={#OutputBaseFilename}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
ChangesAssociations=yes
SetupIconFile=..\branding\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
UsePreviousAppDir=no
CloseApplications=yes

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务:"; Flags: unchecked
Name: "winfsp"; Description: "安装 WinFsp 虚拟目录驱动（推荐，需要管理员权限）"; GroupDescription: "虚拟目录:"; Flags: checkedonce

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#DocsDir}\*"; DestDir: "{app}\docs"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\samples\示例.eso"; DestDir: "{app}\samples"; Flags: ignoreversion
Source: "..\samples\ui-host.json"; DestDir: "{app}\samples"; Flags: ignoreversion
Source: "..\tools\register-association.ps1"; DestDir: "{app}\tools"; Flags: ignoreversion
Source: "redist\WinFsp-2.1.25156.msi"; DestDir: "{tmp}"; Flags: deleteafterinstall
Source: "redist\README-WinFsp.md"; DestDir: "{app}\docs"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{group}\用户使用说明"; Filename: "{app}\docs\用户使用说明.md"
Name: "{group}\卸载 {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{sysnative}\msiexec.exe"; Parameters: "/i ""{tmp}\WinFsp-2.1.25156.msi"" /qn /norestart"; StatusMsg: "安装 WinFsp 虚拟目录驱动..."; Flags: waituntilterminated; Check: ShouldInstallWinFsp
Filename: "{sysnative}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\tools\register-association.ps1"" -ExePath ""{app}\{#AppExe}"" -IconPath ""{app}\branding\eso-file.ico"""; Flags: runhidden waituntilterminated; StatusMsg: "注册 .eso 文件关联..."
Filename: "{app}\{#AppExe}"; Description: "启动 {#AppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sysnative}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\tools\register-association.ps1"" -Unregister"; Flags: runhidden waituntilterminated; RunOnceId: "UnregisterEsoAssociation"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\Eso.Studio.exe.WebView2"

[Code]
function WinFspInstalled(): Boolean;
var
  InstallDir: String;
begin
  Result := RegQueryStringValue(HKLM32, 'SOFTWARE\WinFsp', 'InstallDir', InstallDir);
end;

function ShouldInstallWinFsp(): Boolean;
begin
  Result := WizardIsTaskSelected('winfsp') and not WinFspInstalled();
end;
