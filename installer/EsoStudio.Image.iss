; ESO Studio 镜像版（A 版：VHD 可写镜像）安装脚本
; 编译：ISCC.exe installer\EsoStudio.Image.iss
; 输出：build\installer\ESO-Studio-Image-Setup-2.0.0.exe

#define AppName "ESO Studio 镜像版"
#define AppVersion "2.0.0"
#define AppPublisher "ESO Project"
#define AppExe "Eso.Studio.exe"
#define AppId "B47A6F2E-8C51-4D90-A3E7-5F2B9C1D6A04"
#define InstallDirName "ESO Studio Image"
#define SourceDir "..\build\A"
#define DocsDir "..\docs\A-镜像版"
#define OutputBaseFilename "ESO-Studio-Image-Setup-2.0.0"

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

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#DocsDir}\*"; DestDir: "{app}\docs"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\samples\示例.eso"; DestDir: "{app}\samples"; Flags: ignoreversion
Source: "..\samples\ui-host.json"; DestDir: "{app}\samples"; Flags: ignoreversion
Source: "..\tools\register-association.ps1"; DestDir: "{app}\tools"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{group}\用户使用说明"; Filename: "{app}\docs\用户使用说明.md"
Name: "{group}\卸载 {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{sysnative}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\tools\register-association.ps1"" -ExePath ""{app}\{#AppExe}"" -IconPath ""{app}\branding\eso-file.ico"""; Flags: runhidden waituntilterminated; StatusMsg: "注册 .eso 文件关联..."
Filename: "{app}\{#AppExe}"; Description: "启动 {#AppName}（会请求管理员权限）"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sysnative}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\tools\register-association.ps1"" -Unregister"; Flags: runhidden waituntilterminated; RunOnceId: "UnregisterEsoAssociation"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\Eso.Studio.exe.WebView2"
