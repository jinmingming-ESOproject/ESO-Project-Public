# ESO Drivers

**English** | [简体中文](#简体中文)

This directory contains two distinct driver-related items:

| Path | Role |
| --- | --- |
| `EsoDisk/` | Historical `EsoDisk` WDM filter driver skeleton (plaintext passthrough, reference only; not used for ESO2/ESO3 mounting) |
| `xts/` | `EsoXtsDisk` installation script and package layout for ESO2/ESO3 raw XTS disk mounting |

## EsoDisk (historical)

`EsoDisk` is an early WDM filter driver that counts and passes through read/write IRPs, with an optional read-only flag. It performs no encryption and is not part of the normal ESO 2.0 container or ESOX workflow. See `EsoDisk/EsoDisk.c` and the scripts in this directory for the reference build/install flow.

Build requirements: Visual Studio 2022 C++ toolchain and Windows SDK/WDK 10.0.26100.x. `build-driver.ps1` builds `EsoDisk/EsoDisk.vcxproj` and writes output under `out\x64\<Configuration>`.

## EsoXtsDisk (ESOX disk mounting)

`driver\xts\install-xts-driver.ps1` installs the `EsoXtsDisk` KMDF bus driver that attaches ESO2/ESO3 raw XTS containers as SCSI disks. The unsigned driver package (`EsoXtsDisk.sys`, `EsoXtsDisk.inf`) is **not stored in this repository**; the install script expects it under `driver\xts\unsigned\`. The repackaged installer places the unsigned package there.

The driver is self-signed on the local machine during installation and requires test signing and Secure Boot disabled. See [`xts/README.md`](xts/README.md) for prerequisites, installation, removal, and recovery.

## Safety

- Never install an unsigned or self-signed kernel driver on a production machine.
- Only use `EsoXtsDisk` in a recoverable test virtual machine.
- Verify the hash of any externally supplied `EsoXtsDisk.sys` before installation; the repository cannot vouch for binaries obtained from other sources.

---

## 简体中文

本目录包含两类不同的驱动相关文件：

| 路径 | 作用 |
| --- | --- |
| `EsoDisk/` | 历史 `EsoDisk` WDM 过滤驱动骨架（明文透传，仅作参考；不用于 ESO2/ESO3 挂载） |
| `xts/` | `EsoXtsDisk` 安装脚本与 ESO2/ESO3 裸 XTS 磁盘挂载包布局 |

### EsoDisk（历史）

`EsoDisk` 是早期 WDM 过滤驱动：对读写 IRP 计数并原样透传，可选只读标志；不执行加密，不属于 ESO 2.0 常规容器或 ESOX 工作流。参考构建与安装见 `EsoDisk/EsoDisk.c` 及本目录脚本。

构建需要 Visual Studio 2022 C++ 工具链与 Windows SDK/WDK 10.0.26100.x。`build-driver.ps1` 构建的是 `EsoDisk/EsoDisk.vcxproj`，输出位于 `out\x64\<Configuration>`。

### EsoXtsDisk（ESOX 磁盘挂载）

`driver\xts\install-xts-driver.ps1` 用于安装 `EsoXtsDisk` KMDF 总线驱动，将 ESO2/ESO3 裸 XTS 容器附加为 SCSI 磁盘。未签名驱动包（`EsoXtsDisk.sys`、`EsoXtsDisk.inf`）**不存放于本仓库**；安装脚本要求它们位于 `driver\xts\unsigned\`。重新打包的安装器会把未签名包放到该目录。

驱动在安装时于本机生成自签证书并签名，需要开启测试签名并关闭 Secure Boot。前提、安装、卸载与恢复步骤见 [`xts/README.md`](xts/README.md)。

### 安全

- 不要在主力生产机上安装未签名或自签名内核驱动。
- 仅可在可恢复的测试虚拟机中使用 `EsoXtsDisk`。
- 安装任何外部提供的 `EsoXtsDisk.sys` 前请核对哈希；仓库无法为其他渠道获得的二进制背书。