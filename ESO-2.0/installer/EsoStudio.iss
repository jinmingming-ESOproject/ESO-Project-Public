; ESO Studio 安装脚本（Inno Setup 6）
; 编译：ISCC.exe installer\EsoStudio.iss
; 输出：build\installer\ESO-Studio-Setup-2.0.0.exe

#define AppName "ESO Studio"
#define AppVersion "2.0.0"
#define AppPublisher "ESO Project"
#define AppExe "Eso.Studio.exe"
#define AppId "568244EB-0CBF-4AAF-BC11-F610B375EF75"
#define SourceDir "..\build\Eso.Studio"

[Setup]
AppId={{{#AppId}}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
VersionInfoVersion=2.0.0.0
DefaultDirName=D:\ESO Studio
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=..\build\installer
OutputBaseFilename=ESO-Studio-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; WinFsp 驱动需要管理员权限；应用本体仍安装到当前用户的 LocalAppData。
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
ChangesAssociations=yes
SetupIconFile=..\branding\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
UsePreviousAppDir=no

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务:"; Flags: unchecked
Name: "winfsp"; Description: "安装 WinFsp 虚拟目录驱动（推荐，需要管理员权限）"; GroupDescription: "虚拟目录:"; Flags: checkedonce

[Files]
; 客户端为自包含单文件夹发布，包含 Eso.Host.exe（新建容器的宿主模板）。
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; 示例容器，安装后可直接用示例密钥打开。
Source: "..\samples\示例.eso"; DestDir: "{app}\samples"; Flags: ignoreversion
; 宿主界面清单示例（供“新建容器 → 界面定义”参考）。
Source: "..\samples\ui-host.json"; DestDir: "{app}\samples"; Flags: ignoreversion
; 关联注册脚本（安装/卸载时由系统 PowerShell 执行）。
Source: "..\tools\register-association.ps1"; DestDir: "{app}\tools"; Flags: ignoreversion
; WinFsp 官方 MSI：仅在用户勾选且本机未安装时调用。
Source: "redist\WinFsp-2.1.25156.msi"; DestDir: "{tmp}"; Flags: deleteafterinstall
Source: "redist\README-WinFsp.md"; DestDir: "{app}\docs"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{group}\用户使用说明"; Filename: "{app}\docs\用户使用说明.md"
Name: "{group}\卸载 {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
; WinFsp 驱动（可选任务；已安装则跳过）。
Filename: "{sysnative}\msiexec.exe"; Parameters: "/i ""{tmp}\WinFsp-2.1.25156.msi"" /qn /norestart"; StatusMsg: "安装 WinFsp 虚拟目录驱动..."; Flags: waituntilterminated; Check: ShouldInstallWinFsp
; 用原生 64 位 PowerShell 调用关联脚本（32 位安装器的 SysWOW64 会写错注册表视图）。
; 脚本内部用临时 .reg 导入，避免 PowerShell 注册表提供器生成不可写 ACL、以及
; 原生参数丢失引号导致 shell\open\command 值损坏。
Filename: "{sysnative}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\tools\register-association.ps1"" -ExePath ""{app}\{#AppExe}"" -IconPath ""{app}\branding\eso-file.ico"""; Flags: runhidden waituntilterminated; StatusMsg: "注册 .eso 文件关联..."
Filename: "{app}\{#AppExe}"; Description: "启动 {#AppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sysnative}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\tools\register-association.ps1"" -Unregister"; Flags: runhidden waituntilterminated

[UninstallDelete]
; WebView2 在应用目录下创建的运行时缓存，卸载器不会自动清理。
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

