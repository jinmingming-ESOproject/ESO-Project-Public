# ESO Drivers

**English** | [简体中文](#简体中文)

> **WDK status: frozen (not deprecated).** The legacy WDK/EsoDisk driver skeleton is a frozen snapshot: no further updates are made, but it is not deprecated. It has been moved out of this branch and is kept as a frozen reference on the `wdk-driver` branch (branched from `v2`) and in `main`'s `driver/` directory. ESO 2.0 builds and runs without a WDK toolchain.

The driver source, project files, and build script for `EsoXtsDisk` are maintained on the **`v2-driver`** branch. This branch keeps only the installer script and the package layout expected by ESO 2.0.

| Path | Role |
| --- | --- |
| `xts/` | `EsoXtsDisk` installation script and package layout for ESO2/ESO3 raw XTS disk mounting |

## EsoXtsDisk (ESOX disk mounting)

`driver\xts\install-xts-driver.ps1` installs the `EsoXtsDisk` WDM kernel bus driver that attaches ESO2/ESO3 raw XTS containers as SCSI disks. The unsigned driver package (`EsoXtsDisk.sys`, `EsoXtsDisk.inf`) is **not stored in this branch**; the install script expects it under `driver\xts\unsigned\`. Build the unsigned package from the `v2-driver` branch (`build-driver.ps1`) or use a release package, then place it there.

The driver is self-signed on the local machine during installation and requires test signing and Secure Boot disabled. See [`xts/README.md`](xts/README.md) for prerequisites, installation, removal, and recovery.

## Safety

- Never install an unsigned or self-signed kernel driver on a production machine.
- Only use `EsoXtsDisk` in a recoverable test virtual machine.
- Verify the hash of any externally supplied `EsoXtsDisk.sys` before installation; the repository cannot vouch for binaries obtained from other sources.

---

## 简体中文

> **WDK 状态：已冻结（非弃置）。** 旧 WDK/EsoDisk 驱动骨架为冻结快照：不再更新，但并未弃置；它已从本分支移除，作为冻结参考保留在 `wdk-driver` 分支（从 `v2` 分出）以及 `main` 的 `driver/` 目录。构建或运行 ESO 2.0 不需要 WDK 工具链。

`EsoXtsDisk` 的驱动源码、工程文件与构建脚本位于 **`v2-driver`** 分支。本分支只保留 ESO 2.0 所需的安装脚本与包布局。

| 路径 | 作用 |
| --- | --- |
| `xts/` | `EsoXtsDisk` 安装脚本与 ESO2/ESO3 裸 XTS 磁盘挂载包布局 |

### EsoXtsDisk（ESOX 磁盘挂载）

`driver\xts\install-xts-driver.ps1` 用于安装 `EsoXtsDisk` WDM 内核总线驱动，将 ESO2/ESO3 裸 XTS 容器附加为 SCSI 磁盘。未签名驱动包（`EsoXtsDisk.sys`、`EsoXtsDisk.inf`）**不存放于本分支**；安装脚本要求它们位于 `driver\xts\unsigned\`。可从 `v2-driver` 分支构建未签名包（`build-driver.ps1`）或使用发布包，然后放到该目录。

驱动在安装时于本机生成自签证书并签名，需要开启测试签名并关闭 Secure Boot。前提、安装、卸载与恢复步骤见 [`xts/README.md`](xts/README.md)。

### 安全

- 不要在主力生产机上安装未签名或自签名内核驱动。
- 仅可在可恢复的测试虚拟机中使用 `EsoXtsDisk`。
- 安装任何外部提供的 `EsoXtsDisk.sys` 前请核对哈希；仓库无法为其他渠道获得的二进制背书。