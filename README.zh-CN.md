# ESO 2.0 — 优化版

[English](README.md) | **简体中文**

> **分支：** `v2` 从 `main`（ESO 1.0）分出，并将 ESO 2.0 放在仓库根目录。两个驱动分支为 `v2-driver`（`EsoXtsDisk` 公开纯文档分支）与 `wdk-driver`（冻结的旧版 `EsoDisk` 参考）。

ESO 2.0（版本 `2.0.1`，统一版）是 ESO 加密容器系统的当前源码版本。它保留经典 `.eso` 容器，并新增 ESOX 磁盘家族、Windows 内核磁盘驱动接入、密钥信封、无驱动导出与登录后常驻挂载。

> **⚠️ 旧驱动与安全警告：** ESO 2.0（V2）仍使用旧版 WDM 驱动路线（`EsoXtsDisk`）。2.0.1 安装包内置的是较旧的 `EsoXtsDisk.sys` 构建（`0.1.0.194`，2026-11-22 构建），早于当前维护的驱动版本。该旧驱动存在严重安全隐患和问题：依赖本机自签证书与测试签名、需要关闭 Secure Boot、控制设备权限过宽（`D:(A;;GA;;;WD)`），且不具备完整的卷级访问控制与崩溃一致性保证。**禁止在生产机安装，仅限可恢复的测试虚拟机使用。**

## 分支布局

| 分支 | 作用 |
| --- | --- |
| `main`（默认） | **ESO 1.0** 经典 `.eso` 容器 |
| `ultrazip` | **UltraZip** 娱乐项目，从 `main` 分出 |
| `v2` | **ESO 2.0** 优化版（本分支），从 `main` 分出 |
| `v2-driver` | **EsoXtsDisk** 公开纯文档分支（仅 Markdown），从 `v2` 分出 |
| `wdk-driver` | **EsoDisk** 冻结的初始 WDK 驱动参考包，从 `v2` 分出（冻结，非弃置） |

> **WDK 状态：已冻结（非弃置）。** 旧 WDK/EsoDisk 驱动为冻结快照：不再更新，但并未弃置；它已从本分支移除，作为冻结参考保留在 `wdk-driver` 分支（从 `v2` 分出）以及 `main` 的 `driver/` 目录。构建或使用 ESO 2.0 不需要 WDK 工具链；维护中的 `EsoXtsDisk` 驱动文档位于公开的 `v2-driver` 分支，驱动实现另行分发。

> **驱动路线说明（避免混淆）：** ESO 2.0 发行版使用的是上表的 WDM `EsoXtsDisk`——控制设备 `\\.\EsoXtsDisk*` + PnP 总线 FDO `\Device\EsoXtsPdoBus` + 磁盘 PDO，INF 根设备为 `Root\EsoXtsPdo`。另有一条**私有实验线**：新路径 Storport 驱动（`EsoXtsBus` KMDF 虚拟总线 + `EsoXtsStorM1` Storport miniport，按 M1/M2/M3 里程碑推进；M3 之后还有 M4 授权与读取保护、M5 安装/签名/回滚、M6 验收收尾的规划，尚未实现）。它不在本仓库、不随任何发行版发布、没有公开源码，也没有 `\\.\EsoXtsDisk*` 控制设备或 `0x0022xxxx` IOCTL；两套 ABI 不能混用。

## 目录说明

| 路径 | 内容 |
| --- | --- |
| `src/Eso.Core` | 经典 ESO 格式、密钥角色、AES-256-GCM 分块、VFS 索引、随机访问卷 |
| `src/Eso.Protocol` | 宿主/客户端 TLS + ECDH 握手与 AES-GCM 帧 |
| `src/Eso.Payload.Iso` | ISO9660 + Joliet 载荷支持 |
| `src/Eso.Payload.Vhd` | 动态 VHD/VHDX 载荷支持 |
| `src/Eso.Runtime` | 宿主会话启动与可执行前缀运行时复制 |
| `src/Eso.Host` | 嵌入经典 `.eso` 文件的本地宿主可执行程序 |
| `src/Eso.Cli` | 经典容器命令行工具 |
| `src/Eso.Studio` | WPF Studio 客户端、XTS 块设备、EsoXtsDisk 客户端、导出与本地 API |
| `driver/` | `EsoXtsDisk` 安装脚本与包布局；公开的 `v2-driver` 分支只包含脱敏文档（本分支不保存未签名二进制） |
| `installer/` | 统一版与专用版的 Inno Setup 脚本 |
| `tools/` | 构建、文件关联与常驻挂载脚本 |
| `tests/` | `Eso.Tests`（18 项）与 `Eso.Studio.Tests`（26 项） |
| `docs/en`、`docs/zh` | 双语技术文档 |

## 2.0 相对于 1.0 新增

- **ESOX 磁盘：** 裸 XTS 块容器 — ESO2（`.eso2`，32 位 LBA）与 ESO3（`.eso3`，64 位 LBA），统一使用关联扩展名 `.esox`；支持稀疏与精简分配，由 `XtsBlockDevice` / `Eso3BlockDevice` 或内核驱动解密。
- **`EsoXtsDisk` 驱动接入：** WDM 内核总线驱动，把附加容器封装为磁盘 PDO（`FILE_DEVICE_DISK`，上报 `BusTypeScsi`），以 `ESOBUS\GenDisk` 子设备形式交给 `disk.sys` 接管，支持 L1–L4 读保护及由 Studio 应答的授权队列。公开的 `v2-driver` 分支只包含脱敏文档，驱动源码与构建脚本另行分发；未签名驱动包需另行放到 `driver\xts\unsigned` 供安装使用。新路径 Storport 原型不在此列，见上文的驱动路线说明。
- **`.esokey`：** 受密码保护的密钥信封（文件或二维码），携带 DEK 与 key ID。
- **无驱动导出：** 用户态只读解密为 VHD、VHDX、稀疏 IMG 或 QCOW2，并附 `.meta.json` 边车文件。
- **常驻挂载：** DPAPI 保护的每用户条目，由登录任务（`Eso.Studio.exe --persist-mount`）恢复。
- **宿主前缀启动优化：** `EsoSessionHost` 只把可执行宿主前缀复制到每会话运行时目录，并通过 `--eso` 传入原 `.eso`；4.86 GB 级数据文件按偏移作为普通数据读取，保存时可原子替换，Windows 不会把 overlay 当作可执行映像映射。

## 构建与测试

环境要求：Windows 10/11 x64，.NET SDK 9。在仓库根目录执行：

```powershell
dotnet build src\Eso.Studio\Eso.Studio.csproj -c Release -p:Platform=x64
dotnet test tests\Eso.Tests\Eso.Tests.csproj -c Release --nologo
$env:ESO_QEMU_IMG = "<qemu-img.exe 路径>"
dotnet test tests\Eso.Studio.Tests\Eso.Studio.Tests.csproj -c Release --nologo
```

构建、安装包制作、驱动包放置与第三方运行时要求见 `docs/zh/build-and-install.md`。

## 文档

- [架构与格式](docs/zh/architecture.md)
- [协议与密钥](docs/zh/protocol.md)
- [构建与安装](docs/zh/build-and-install.md)
- [用户使用说明](docs/zh/user-guide.md)
- [验收说明](docs/zh/validation.md)
- [统一版说明](docs/zh/unified-edition.md)
- [许可证范围](LICENSING.md)

## 验收

验收环境：**VMware Workstation 17.5.1**（虚拟硬件版本 **21**），客户机系统 **Windows 10 x64**，使用 .NET SDK **10.0.101** 构建 `net9.0` / `net9.0-windows` 工程。

- Studio Release x64 构建：0 警告、0 错误（警告视为错误）。
- `Eso.Tests`：18/18 通过。
- `Eso.Studio.Tests`：配置 `ESO_QEMU_IMG` 后 26/26 通过。
- 检查范围与手动虚拟机检查见 `docs/zh/validation.md` 和 `docs/en/validation.md`。

## 安全说明

- ESO2/ESO3 挂载依赖本机自签内核驱动，需要测试签名；这会降低系统信任度，仅适用于测试机或虚拟机。
- 解锁期间容器密钥保存在内存中。经典容器的只读/写入角色区分基于共享 DEK 的软件约束。
- 带 `mode=host` UI 清单的容器可在受信任解锁窗口中显示宿主定义字段；只打开可信来源的容器。

## 许可证

通用界面、CLI、文档、工具与测试：**MIT**（`LICENSE`）。核心加密/整合算法、协议、驱动安装胶水与 XTS 代码：**GPL-3.0-only**（`LICENSE-GPL-3.0`）。逐路径范围见 `LICENSING.md`。