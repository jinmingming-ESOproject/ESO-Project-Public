# 构建与安装

[English](../en/build-and-install.md) | **简体中文**

## 1. 工具链

| 组件 | 要求 |
| --- | --- |
| 操作系统 | Windows 10/11 x64 |
| .NET | .NET SDK 9（`net9.0`、`net9.0-windows`） |
| 驱动构建 | ESO 2.0 本体不需要；公开的 `v2-driver` 分支只包含文档，驱动源码与构建脚本另行分发 |
| 安装包 | Inno Setup 6（`ISCC.exe`） |
| 运行时附加 | WinFsp 2.x MSI，`qemu-img.exe` 位于 `installer\redist\qemu` |

## 2. 构建解决方案

在仓库根目录执行：

```powershell
dotnet build src\Eso.Studio\Eso.Studio.csproj -c Release -p:Platform=x64
dotnet build src\Eso.Host\Eso.Host.csproj -c Release
dotnet build src\Eso.Cli\Eso.Cli.csproj -c Release
```

运行测试：

```powershell
dotnet test tests\Eso.Tests\Eso.Tests.csproj -c Release --nologo
$env:ESO_QEMU_IMG = "<qemu-img.exe 路径>"
dotnet test tests\Eso.Studio.Tests\Eso.Studio.Tests.csproj -c Release --nologo
```

`Eso.Studio.Tests` 含 QCOW2 导出测试，需要 `qemu-img.exe`；未设置环境变量时会在应用 `redist` 目录与 PATH 中查找。

## 3. 内核驱动（可选）

> **⚠️ 旧驱动与安全警告：** 已发布的 2.0.1 安装包及 V2 驱动方案内置的是旧版 `EsoXtsDisk` WDM 驱动构建 `0.1.0.194`（2026-11-22 构建），早于当前维护的驱动版本。该旧驱动存在严重安全隐患和问题：仅支持测试签名与本机自签安装、控制设备权限过宽（`D:(A;;GA;;;WD)`）、缺少完整的卷级访问控制，且没有崩溃一致性保证。**禁止在生产机安装，仅限可恢复的测试虚拟机使用。**

> **WDK 状态：已冻结（非弃置）。** 历史 WDK/EsoDisk 驱动为冻结快照（不再更新，并非弃置），已从本分支移除，冻结保留在 `wdk-driver` 分支（从 `v2` 分出）以及 `main` 的 `driver/` 目录。ESO 2.0 不需要 WDK 工具链。

公开的 **`v2-driver`** 分支只包含脱敏架构文档；驱动源码、Visual Studio 工程与 `build-driver.ps1` 另行分发。ESO 2.0 使用未签名二进制包（`EsoXtsDisk.sys` + `EsoXtsDisk.inf`），该包**不存放于本分支**。如需构建支持启用驱动的安装包，请使用发布包（或从另行分发的驱动源码构建），再把这两个文件放到 `driver\xts\unsigned\`。`install-xts-driver.ps1` 会在本机签名并安装它们，详见 `driver\xts\README.md`。
## 4. 构建统一版安装包

1. 将 `qemu-img.exe` 及所需 DLL 放到 `installer\redist\qemu`，将 `WinFsp-2.1.25156.msi` 与 `README-WinFsp.md` 放到 `installer\redist`。如希望安装包支持启用驱动，把未签名 `EsoXtsDisk.sys` 与 `EsoXtsDisk.inf` 放到 `driver\xts\unsigned`。
2. 发布宿主与自包含 Studio 客户端：

```powershell
dotnet publish src\Eso.Host\Eso.Host.csproj -c Release -r win-x64 -o build\host
dotnet publish src\Eso.Studio\Eso.Studio.csproj -c Release -r win-x64 --self-contained true `
  -o build\Unified -p:EsoEdition=Unified
Copy-Item build\host\Eso.Host.exe build\Unified\
```

3. 按需复制 `redist`、`branding`、`docs`、`tools`（`tools\build-editions.ps1` 已包含这些组装步骤）。
4. 编译安装器：

```powershell
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" installer\EsoStudio.Unified.iss
```

输出：`build\installer\ESO-Studio-Setup-2.0.1.exe`。脚本还会生成 ZIP 与 `SHA256SUMS.txt`。`tools\build-editions.ps1` 自动执行同样流程；若存在 `.tmp\nuget.config` 则传给 `dotnet restore` 作为离线 NuGet 源，否则使用常规 NuGet 还原。

## 5. 安装行为

- 安装到标准 Program Files 目录，需要管理员权限。
- 统一版安装器注册 `.eso`、`.eso2`、`.eso3`、`.esox`、`.esokey` 文件关联。
- 只把未签名驱动复制到 `<安装目录>\driver\xts\unsigned`，**不会**写入 `System32\drivers`、不创建服务、不开启测试签名。
- 安装包内置 WinFsp，并在 `redist` 中保留内置 `qemu-img`。
- 卸载应用不会自动删除手动安装的 `EsoXtsDisk` 服务与 `System32\drivers` 下的驱动文件；不再需要时请手动清理。

## 6. 手动启用驱动

安装完成后，可在 Studio 点击“手动启用驱动”，或以管理员身份运行：

```powershell
powershell -ExecutionPolicy Bypass -File "<安装目录>\driver\xts\install-xts-driver.ps1"
```

前提是已开启测试签名并关闭 Secure Boot。条件不满足时脚本会拒绝继续，因为加载签名不正确的内核驱动可能导致蓝屏或开机报 `0xC0000428`。

## 7. 可复现性说明

- Studio 自包含发布包含 .NET 运行时与 WPF 依赖；脚本中的宿主发布为框架依赖，生成 `Eso.Host.exe`。
- `bin`/`obj` 下的测试产物和 `build` 下的构建输出均在本地生成，不应提交。
- 第三方二进制（`qemu-img`、WinFsp MSI）除非显式放入 `installer\redist`，否则不在源码仓库内；再分发时请随附其许可证。