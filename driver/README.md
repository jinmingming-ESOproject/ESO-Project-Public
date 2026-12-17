# EsoDisk — Historical Kernel Driver Skeleton

**English** | [简体中文](#简体中文)

> **Frozen / 已冻结（非弃置）:** This legacy WDK driver is a frozen snapshot: no further updates are made, but it is not deprecated. The source is kept as a historical reference; it is not required to build or use ESO 1.0. The same frozen package is also kept on the `wdk-driver` branch (branched from `v2`).

> **⚠️ Legacy driver / security warning:** This old WDK `EsoDisk` driver line has serious security risks and known problems: it is an incomplete plaintext passthrough prototype with no encryption/decryption, relies on local test signing instead of Microsoft signing, and can cause a blue screen or boot failure if misconfigured. **Do not install it on production machines; use it only in a recoverable test VM.**

`EsoDisk` is an early WDM filter driver skeleton kept for reference. It is not used by the ESO 1.0 Studio client for normal container access: classic `.eso` files are read in user mode by `EsoRandomAccessVolume`, or through the copied host executable and local protocol. The driver exists to document the historical build/sign/load path for kernel-side sector handling.

## What it does

- Creates control device `\\.\EsoDiskCtl` with `IOCTL_ESO_ATTACH`, `IOCTL_ESO_DETACH`, and `IOCTL_ESO_QUERY`.
- Attaches as a filter to a target volume device and counts/passes through `IRP_MJ_READ` and `IRP_MJ_WRITE`.
- When attached with the read-only flag, write IRPs return `STATUS_ACCESS_DENIED`.
- Performs no encryption or decryption; it is a plaintext passthrough skeleton.

## Repository contents

| File | Purpose |
| --- | --- |
| `EsoDisk/EsoDisk.c`, `EsoDisk.h` | Driver source |
| `EsoDisk/EsoDisk.inf` | Driver installation INF |
| `EsoDisk/EsoDisk.vcxproj` | WDK project |
| `EsoDisk/test-driver.ps1` | Manual test helper |
| `build-driver.ps1` | Build, INF/catalog generation, and test-signing helper |
| `install-driver.ps1` | Driver installation helper |

## Build

Requirements: Visual Studio 2022 with the C++ toolchain and Windows SDK/WDK 10.0.26100.x. From the `driver` directory:

```powershell
powershell -ExecutionPolicy Bypass -File .\build-driver.ps1 -Configuration Release
```

Output is written under `out\x64\<Configuration>`. The script locates Visual Studio with `vswhere.exe` and Windows Kits from the registry or standard installation paths.

## Installation and safety

- Test signing must be enabled; the driver is test-signed, not Microsoft-signed.
- Install only in a disposable test VM. A misconfigured or unsigned kernel driver can cause a blue screen or boot failure.
- Install with `install-driver.ps1` as administrator after reading the script and confirming prerequisites.
- To remove: disable the service start type, reboot, then delete the service and driver file.

This skeleton is a reference prototype and comes with no compatibility guarantees.

---

## 简体中文

> **已冻结（非弃置）：** 旧 WDK 驱动为冻结快照：不再更新，但并未弃置；源码仅作历史参考，构建或使用 ESO 1.0 不需要它。同一冻结包也保留在 `wdk-driver` 分支（从 `v2` 分出）。

> **⚠️ 旧驱动与安全警告：** 该旧 WDK `EsoDisk` 驱动路线存在严重安全隐患和问题：它是不做任何加解密的明文透传原型骨架，仅依赖本机测试签名而非微软签名，配置不当可能导致蓝屏或无法启动。**禁止在生产机安装，仅限可恢复的测试虚拟机使用。**

`EsoDisk` 是早期 WDM 过滤驱动骨架，仅作历史参考。ESO 1.0 Studio 的常规容器访问不使用该驱动：经典 `.eso` 由 `EsoRandomAccessVolume` 在用户态读取，或通过复制的宿主可执行文件与本地协议访问。保留它是为了记录内核侧扇区处理的历史编译/签名/加载链。

### 功能

- 创建控制设备 `\\.\EsoDiskCtl`，提供 `IOCTL_ESO_ATTACH`、`IOCTL_ESO_DETACH`、`IOCTL_ESO_QUERY`。
- 作为过滤设备附加到目标卷，对 `IRP_MJ_READ`/`IRP_MJ_WRITE` 计数并原样透传。
- 带只读标志附加时，写 IRP 返回 `STATUS_ACCESS_DENIED`。
- 不做任何加解密，只是明文透传骨架。

### 构建

需要 Visual Studio 2022 C++ 工具链与 Windows SDK/WDK 10.0.26100.x。在 `driver` 目录执行：

```powershell
powershell -ExecutionPolicy Bypass -File .\build-driver.ps1 -Configuration Release
```

输出位于 `out\x64\<Configuration>`。脚本通过 `vswhere.exe` 查找 Visual Studio，从注册表或标准安装路径查找 Windows Kits。

### 安装与安全

- 必须开启测试签名；驱动为本机测试签名，不是微软签名。
- 仅建议在一次性测试虚拟机中安装。配置错误或未签名的内核驱动可能导致蓝屏或无法启动。
- 阅读脚本并确认前提后，以管理员身份运行 `install-driver.ps1`。
- 移除：将服务启动类型设为禁用，重启后删除服务与驱动文件。

该骨架为参考原型，不提供兼容性保证。