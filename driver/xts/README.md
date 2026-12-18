# EsoXtsDisk — ESOX Raw Disk Driver Package

**English** | [简体中文](#简体中文)

`EsoXtsDisk` is the WDM kernel bus driver used by ESO 2.0 to wrap ESO2/ESO3 raw XTS block containers as disk PDOs (`FILE_DEVICE_DISK`, reported to the storage stack as `BusTypeScsi`), exposed as `ESOBUS\GenDisk` child devices; the INF declares the root-enumerated bus device hardware ID `Root\EsoXtsPdo` and the bus FDO is `\Device\EsoXtsPdoBus`. Studio talks to it through `\\.\EsoXtsDisk` IOCTLs. This is the released WDM line; the private C-route Storport prototype (`EsoXtsBus` + `EsoXtsStorM1`) is a different implementation with its own control plane and is not described here.

> The driver source, Visual Studio project, and `build-driver.ps1` are maintained on the **`v2-driver`** branch. This branch only contains the installer script and package layout.

> **⚠️ Legacy driver / security warning:** The 2.0.1 installer bundles the old `EsoXtsDisk` build `0.1.0.194` (2026-11-22), older than the current maintained driver line. This old driver has serious security risks and known problems (test-signing/self-signed only, overly permissive control-device DACL, incomplete volume-level access control, no crash-consistency guarantees). **Do not install it on production machines; use it only in a recoverable test VM.**

## Package layout

The install script expects this layout:

```text
driver\xts\
├─ install-xts-driver.ps1
├─ README.md
└─ unsigned\
   ├─ EsoXtsDisk.sys
   └─ EsoXtsDisk.inf
```

The unsigned driver package is **not included in this branch**. Build it from the `v2-driver` branch (its build script copies the unsigned outputs into `unsigned\`) or use a release package, then place `EsoXtsDisk.sys` and `EsoXtsDisk.inf` under `unsigned\`. The script refuses to install binaries that are already signed or missing.

## What the install script does

1. Requires an elevated PowerShell session. Studio launches it through UAC.
2. Checks test signing and Secure Boot state; stops if the machine is not ready.
3. Creates or reuses a local code-signing certificate `CN=ESO Studio Local Driver` (private key non-exportable), places the public certificate in `LocalMachine\Root` and `TrustedPublisher`.
4. Signs the unsigned `.sys` with an embedded signature.
5. Copies `EsoXtsDisk.sys` to `System32\drivers`, installs the driver package, creates the `EsoXtsDisk` service, and starts it (unless `-NoStart` is passed).

Logs default to `<application root>\logs\EsoStudioDriverInstall.log`; use `-LogPath` to override.

## Prerequisites

- Windows 10/11 x64 test VM or disposable test machine.
- Administrator session.
- Test signing enabled: `bcdedit /set testsigning on`, reboot.
- Secure Boot disabled in firmware if the machine enforces it.
- The unsigned `EsoXtsDisk.sys` / `.inf` files placed under `unsigned\`.

Without test signing, Windows rejects the driver at load time (commonly `0xC0000428`) or the system may fail to boot normally.

## Usage

```powershell
powershell -ExecutionPolicy Bypass -File .\install-xts-driver.ps1
# or from Studio: ESO2 / ESO3 Disk -> Enable driver manually
```

After installation, attach an ESO2/ESO3 container in Studio, open Disk Management, initialize the disk, and format a volume.

## Removing or recovering

Normal removal:

```text
sc.exe stop EsoXtsDisk
sc.exe config EsoXtsDisk start= disabled
```

`sc stop` may return 1052 because the driver does not implement a hot-stop control. In that case set the start type to disabled, reboot, then delete the service and driver file:

```text
sc.exe delete EsoXtsDisk
del C:\Windows\System32\drivers\EsoXtsDisk.sys
```

If boot fails after installation:

1. Force power off three times to enter Windows Recovery Environment (WinRE).
2. Try **Troubleshoot → Advanced options → Startup Settings → Safe Mode**. The driver normally does not load in Safe Mode.
3. In Safe Mode run `sc.exe config EsoXtsDisk start= disabled` and `sc.exe delete EsoXtsDisk`, then reboot.
4. If neither Safe Mode nor WinRE boots, use WinRE offline registry editing to set the `EsoXtsDisk` service `Start` value to `4`, or delete the service key.

## Safety notice

The driver is self-signed, not signed by Microsoft or a public CA, and runs with kernel privileges. Signature presence proves only which key signed the file, not the absence of bugs or malicious code. Installing test-signed drivers lowers system integrity and allows other test-signed drivers to load. Use only in a test VM and remove the driver and test-signing state when finished.

---

## 简体中文

`EsoXtsDisk` 是 ESO 2.0 使用的 WDM 内核总线驱动：把 ESO2/ESO3 裸 XTS 块容器封装为磁盘 PDO（`FILE_DEVICE_DISK`，向存储栈上报 `BusTypeScsi`），以 `ESOBUS\GenDisk` 子设备出现；INF 声明的根枚举总线设备硬件 ID 为 `Root\EsoXtsPdo`，总线 FDO 为 `\Device\EsoXtsPdoBus`。Studio 通过 `\\.\EsoXtsDisk` 的 IOCTL 与其通信。本文描述的是发布线；私有的 C 方案 Storport 原型（`EsoXtsBus` + `EsoXtsStorM1`）是另一套实现，控制面不同，不在本文范围内。

> 驱动源码、Visual Studio 工程与 `build-driver.ps1` 位于 **`v2-driver`** 分支。本分支只包含安装脚本与包布局。

> **⚠️ 旧驱动与安全警告：** 2.0.1 安装包内置的是旧版 `EsoXtsDisk` 构建（`0.1.0.194`，2026-11-22 构建），早于当前维护的驱动版本。该旧驱动存在严重安全隐患和问题（仅支持测试签名与本机自签、控制设备权限过宽、缺少完整的卷级访问控制、没有崩溃一致性保证）。**禁止在生产机安装，仅限可恢复的测试虚拟机使用。**

### 包布局

安装脚本要求如下目录结构：

```text
driver\xts\
├─ install-xts-driver.ps1
├─ README.md
└─ unsigned\
   ├─ EsoXtsDisk.sys
   └─ EsoXtsDisk.inf
```

未签名驱动包**不包含在本分支中**。请从 `v2-driver` 分支构建（其构建脚本会把未签名产物复制到 `unsigned\`）或使用发布包，再把 `EsoXtsDisk.sys` 与 `EsoXtsDisk.inf` 放入 `unsigned\`；脚本会拒绝安装已签名或缺失的文件。

### 安装脚本流程

1. 要求管理员 PowerShell，Studio 通过 UAC 启动。
2. 检查测试签名与 Secure Boot 状态，条件不满足则停止。
3. 创建或复用本机代码签名证书 `CN=ESO Studio Local Driver`（私钥不可导出），把公钥证书放入 `LocalMachine\Root` 与 `TrustedPublisher`。
4. 对未签名 `.sys` 做嵌入式签名。
5. 复制 `EsoXtsDisk.sys` 到 `System32\drivers`，安装驱动包，创建 `EsoXtsDisk` 服务并启动（传入 `-NoStart` 时只创建不启动）。

日志默认写入 `<应用根目录>\logs\EsoStudioDriverInstall.log`，可用 `-LogPath` 覆盖。

### 前提条件

- Windows 10/11 x64 测试虚拟机或可丢弃的测试机。
- 管理员会话。
- 开启测试签名：`bcdedit /set testsigning on`，重启。
- 若固件强制 Secure Boot，需在 UEFI 中关闭。
- 把未签名 `EsoXtsDisk.sys` / `.inf` 放到 `unsigned\`。

未开启测试签名时，Windows 会在加载时拒绝驱动（常见 `0xC0000428`），或导致系统无法正常启动。

### 使用

```powershell
powershell -ExecutionPolicy Bypass -File .\install-xts-driver.ps1
# 或在 Studio：ESO2 / ESO3 磁盘 -> 手动启用驱动
```

安装后在 Studio 附加 ESO2/ESO3 容器，打开磁盘管理，初始化磁盘并格式化卷。

### 移除与恢复

常规移除：

```text
sc.exe stop EsoXtsDisk
sc.exe config EsoXtsDisk start= disabled
```

驱动没有实现热停止控制，`sc stop` 可能返回 1052。此时把启动类型设为禁用，重启后再删除服务与驱动文件：

```text
sc.exe delete EsoXtsDisk
del C:\Windows\System32\drivers\EsoXtsDisk.sys
```

安装后无法启动时：

1. 连续强制关机三次进入 Windows 恢复环境（WinRE）。
2. 尝试“疑难解答 → 高级选项 → 启动设置 → 安全模式”。安全模式下驱动通常不会加载。
3. 在安全模式执行 `sc.exe config EsoXtsDisk start= disabled` 与 `sc.exe delete EsoXtsDisk`，然后重启。
4. 若安全模式与 WinRE 都无法进入，可在 WinRE 中离线编辑注册表，把 `EsoXtsDisk` 服务的 `Start` 改为 `4`，或删除服务键。

### 安全提示

驱动为本机自签名，不是微软或公共 CA 签名，并以内核权限运行。签名只证明由对应密钥签名，不代表没有漏洞或恶意代码。安装测试签名驱动会降低系统完整性，并允许其他测试签名驱动加载。仅建议在测试虚拟机中使用，完成后移除驱动与测试签名状态。