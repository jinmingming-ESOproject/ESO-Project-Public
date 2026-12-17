; ESO Studio 统一版安装脚本（Inno Setup 6）
; 一个程序内选择 VHD / VHDX / ISO；VHD/VHDX 需要管理员权限，ISO 虚拟目录需要 WinFsp。
; 编译：tools\InnoSetup\ISCC.exe installer\EsoStudio.Unified.iss
; 输出：build\installer\ESO-Studio-Setup-2.0.1.exe

#define AppName "ESO Studio"
#define AppVersion "2.0.1"
#define AppPublisher "ESO Project"
#define AppExe "Eso.Studio.exe"
#define AppId "568244EB-0CBF-4AAF-BC11-F610B375EF75"
#define SourceDir "..\build\Unified"

[Setup]
AppId={{{#AppId}}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
VersionInfoVersion=2.0.1.0
DefaultDirName={code:DefaultInstallDir}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=..\build\installer
OutputBaseFilename=ESO-Studio-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; 统一版的主程序带 requireAdministrator 清单；安装器本身也需要管理员权限写 WinFsp 与关联。
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
ChangesAssociations=yes
SetupIconFile=..\branding\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
UsePreviousAppDir=no
CloseApplications=yes
ShowLanguageDialog=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "chinesesimplified"; MessagesFile: "compiler:Default.isl,Languages\ChineseSimplified.isl"

[CustomMessages]
english.TaskDesktop=Create a desktop shortcut
chinesesimplified.TaskDesktop=创建桌面快捷方式
english.TaskDesktopGroup=Additional tasks:
chinesesimplified.TaskDesktopGroup=附加任务：
english.TaskWinFsp=Install the WinFsp virtual directory driver (recommended for ISO mounting)
chinesesimplified.TaskWinFsp=安装 WinFsp 虚拟目录驱动（ISO 挂载需要，推荐）
english.TaskWinFspGroup=Virtual folder:
chinesesimplified.TaskWinFspGroup=虚拟目录：
english.UserGuide=User Guide
chinesesimplified.UserGuide=用户使用说明
english.UserGuideFile=docs\User-Guide-en.md
chinesesimplified.UserGuideFile=docs\用户使用说明.md
english.KernelGuide=Kernel Driver Guide
chinesesimplified.KernelGuide=内核驱动安装说明
english.KernelGuideFile=docs\User-Guide-en.md
chinesesimplified.KernelGuideFile=driver\xts\README.md
english.Uninstall=Uninstall {#AppName}
chinesesimplified.Uninstall=卸载 {#AppName}
english.WinFspStatus=Installing the WinFsp virtual directory driver...
chinesesimplified.WinFspStatus=正在安装 WinFsp 虚拟目录驱动...
english.RegisterStatus=Registering ESO file associations (.eso/.eso2/.eso3/.esox/.esokey)...
chinesesimplified.RegisterStatus=正在注册 ESO 文件关联（.eso/.eso2/.eso3/.esox/.esokey）...
english.LaunchApp=Launch {#AppName} (administrator permission required)
chinesesimplified.LaunchApp=启动 {#AppName}（会请求管理员权限）
english.DriverPageTitle=Driver installation
chinesesimplified.DriverPageTitle=驱动安装方式
english.DriverPageSubtitle=The ESO kernel driver is not written to the system directory during setup
chinesesimplified.DriverPageSubtitle=ESO 内核驱动不会在安装过程中自动写入系统目录
english.DriverPageText=Setup only copies the unsigned EsoXtsDisk driver to driver\xts\unsigned under the application folder. It does not copy the driver to System32\drivers, and it does not create or start a kernel service.%n%nAfter setup, if you need ESO2/ESO3 disk mounting, open the "ESO2 / ESO3 Disk" window in Studio and click "Enable driver manually", or run driver\xts\install-xts-driver.ps1 manually.%n%nThe script checks test signing and Secure Boot first and stops if the machine is not ready. When ready, it creates a local self-signed certificate, embeds the signature into the driver, copies it to the system directory, and starts the service. Installing without test signing may cause a blue screen or 0xC0000428.
chinesesimplified.DriverPageText=安装包只把未签名的 EsoXtsDisk 驱动复制到应用目录下的 driver\xts\unsigned，不会复制到 System32\drivers，也不会创建或启动内核服务。%n%n安装完成后，如需 ESO2/ESO3 磁盘挂载功能，请在 Studio 的“ESO2 / ESO3 磁盘”窗口点击“手动启用驱动”，或手动运行 driver\xts\install-xts-driver.ps1。%n%n脚本会先检查测试签名和 Secure Boot；条件不满足时不会继续。满足后会在你的电脑上生成自签证书、对驱动做嵌入式签名，再写入系统目录并启动。未开启测试模式就安装可能蓝屏或出现 0xC0000428。

[Tasks]
Name: "desktopicon"; Description: "{cm:TaskDesktop}"; GroupDescription: "{cm:TaskDesktopGroup}"; Flags: unchecked
Name: "winfsp"; Description: "{cm:TaskWinFsp}"; GroupDescription: "{cm:TaskWinFspGroup}"; Flags: checkedonce

[Files]
; 统一版自包含发布目录，含 Eso.Studio.exe、Eso.Host.exe、Core/Protocol/Payload/Runtime 模块 DLL、README 与顶层文档。
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

; 示例与关联脚本不在发布目录内，单独打包；旧 A/B/C 历史文档不进入安装包。
Source: "..\samples\示例.eso"; DestDir: "{app}\samples"; Flags: ignoreversion
Source: "..\samples\ui-host.json"; DestDir: "{app}\samples"; Flags: ignoreversion
Source: "..\tools\register-association.ps1"; DestDir: "{app}\tools"; Flags: ignoreversion
Source: "..\tools\persistent-mount.ps1"; DestDir: "{app}\tools"; Flags: ignoreversion

; 第三方运行时由构建脚本统一放入发布目录的 redist（qemu-img 与 WinFsp MSI 同目录），
; 上面的 SourceDir 通配会一并安装，安装后保留在 {app}\redist，不再 deleteafterinstall。

; ESO 内核驱动由 SourceDir 下的 driver\xts\unsigned 随包复制（构建脚本已剔除 signed），
; 安装器不会自动写入系统目录；由用户手动运行脚本并在 UAC 中确认，脚本在用户本机生成自签证书并做嵌入式签名。

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{group}\{cm:UserGuide}"; Filename: "{app}\{cm:UserGuideFile}"
Name: "{group}\{cm:KernelGuide}"; Filename: "{app}\{cm:KernelGuideFile}"
Name: "{group}\{cm:Uninstall}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{sysnative}\msiexec.exe"; Parameters: "/i ""{app}\redist\WinFsp-2.1.25156.msi"" /qn /norestart"; StatusMsg: "{cm:WinFspStatus}"; Flags: waituntilterminated; Check: ShouldInstallWinFsp
Filename: "{sysnative}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\tools\register-association.ps1"" -ExePath ""{app}\{#AppExe}"" -IconPath ""{app}\branding\eso-file.ico"""; Flags: runhidden waituntilterminated; StatusMsg: "{cm:RegisterStatus}"
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sysnative}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\tools\register-association.ps1"" -Unregister"; Flags: runhidden waituntilterminated; RunOnceId: "UnregisterEsoAssociation"
Filename: "{sysnative}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\tools\persistent-mount.ps1"" -Action Uninstall"; Flags: runhidden waituntilterminated; RunOnceId: "UnregisterEsoPersistentMount"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\Eso.Studio.exe.WebView2"

[Code]
var
  DriverInfoPage: TWizardPage;
  DriverInfoText: TNewStaticText;

function DefaultInstallDir(Param: String): String;
var
  I: Integer;
  Root: String;
  FreeBytes, TotalBytes: Int64;
begin
  { 默认不落 C 盘：选择第一个可写、非空的 D–Z 盘；跳过光驱/只读盘。找不到时回退 D:\ESO Studio。 }
  for I := Ord('D') to Ord('Z') do
  begin
    Root := Chr(I) + ':\';
    if DirExists(Root) and GetSpaceOnDisk64(Root, FreeBytes, TotalBytes) and (FreeBytes > 0) then
    begin
      Result := Root + 'ESO Studio';
      Exit;
    end;
  end;
  Result := 'D:\ESO Studio';
end;

procedure InitializeWizard();
begin
  DriverInfoPage := CreateCustomPage(wpSelectTasks,
    ExpandConstant('{cm:DriverPageTitle}'), ExpandConstant('{cm:DriverPageSubtitle}'));
  DriverInfoText := TNewStaticText.Create(DriverInfoPage);
  DriverInfoText.Parent := DriverInfoPage.Surface;
  DriverInfoText.Left := 0;
  DriverInfoText.Top := 0;
  DriverInfoText.Width := DriverInfoPage.SurfaceWidth;
  DriverInfoText.Height := 230;
  DriverInfoText.WordWrap := True;
  DriverInfoText.Caption := ExpandConstant('{cm:DriverPageText}');
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (DriverInfoPage <> nil) and (CurPageID = DriverInfoPage.ID) then
  begin
    DriverInfoPage.Caption := ExpandConstant('{cm:DriverPageTitle}');
    DriverInfoPage.Description := ExpandConstant('{cm:DriverPageSubtitle}');
    DriverInfoText.Caption := ExpandConstant('{cm:DriverPageText}');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    if ExpandConstant('{language}') = 'chinesesimplified' then
      SaveStringToFile(ExpandConstant('{app}\language.txt'), 'zh', False)
    else
      SaveStringToFile(ExpandConstant('{app}\language.txt'), 'en', False);
  end;
end;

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
