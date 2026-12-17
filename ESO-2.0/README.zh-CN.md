# ESO 2.0 — 优化版

[English](README.md) | **简体中文**

ESO 2.0（版本 `2.0.1`，统一版）是 ESO 加密容器系统的当前源码版本。它保留经典 `.eso` 容器，并新增 ESOX 磁盘家族、Windows 内核磁盘驱动、密钥信封、无驱动导出与登录后常驻挂载。

## 目录结构

| 路径 | 内容 |
| --- | --- |
| `src/Eso.Core` | 经典 ESO 格式、密钥角色、AES-256-GCM 分块、VFS 索引、随机访问卷 |
| `src/Eso.Protocol` | 宿主/客户端 TLS + ECDH 握手与 AES-GCM 帧 |
| `src/Eso.Payload.Iso` | ISO9660 + Joliet 载荷支持 |
| `src/Eso.Payload.Vhd` | 动态 VHD/VHDX 载荷支持 |
| `src/Eso.Runtime` | 宿主会话启动与可执行前缀运行时复制 |
| `src/Eso.Host` | 嵌入经典 `.eso` 的本地宿主可执行文件 |
| `src/Eso.Cli` | 经典容器命令行工具 |
| `src/Eso.Studio` | WPF Studio 客户端、XTS 块设备、EsoXtsDisk 客户端、导出、本地 API |
| `driver/` | 历史 `EsoDisk` WDM 骨架源码与 `EsoXtsDisk` 安装脚本/包布局（未签名 EsoXtsDisk 二进制不在本仓库内） |
| `installer/` | 统一版与 A/B/C 版的 Inno Setup 脚本 |
| `tools/` | 构建、文件关联与常驻挂载脚本 |
| `tests/` | `Eso.Tests`（18 项）与 `Eso.Studio.Tests`（26 项） |
| `docs/en`、`docs/zh` | 双语技术文档 |

## 2.0 相对 1.0 的新增能力

- **ESOX 磁盘：** 裸 XTS 块容器——ESO2（`.eso2`，32 位 LBA）与 ESO3（`.eso3`，64 位 LBA），关联扩展名 `.esox`。支持稀疏与精简配置，由 `XtsBlockDevice` / `Eso3BlockDevice` 或内核驱动解密。
- **`EsoXtsDisk` 驱动接入：** KMDF 总线驱动，将附加容器暴露为 SCSI 磁盘，支持 L1–L4 读保护及由 Studio 应答的授权队列。未签名驱动包需另行放到 `driver\xts\unsigned` 供安装使用。
- **`.esokey`：** 受密码保护的密钥信封（文件或二维码），携带 DEK 与 key ID。
- **无驱动导出：** 用户态只读解密导出 VHD、VHDX、稀疏 IMG 或 QCOW2，并生成 `.meta.json` sidecar。
- **常驻挂载：** DPAPI 保护的每用户条目，由登录任务（`Eso.Studio.exe --persist-mount`）恢复。
- **宿主前缀启动优化：** `EsoSessionHost` 只把可执行宿主前缀复制到每会话 runtime 目录，并通过 `--eso` 传入原始 `.eso`，使 4.86 GB 级数据文件作为普通数据按偏移读取，并可在保存时原子替换；Windows 从不把 overlay 当作可执行映像映射。

## 构建与测试

需要 Windows 10/11 x64 与 .NET SDK 9。在本目录执行：

```powershell
dotnet build src\Eso.Studio\Eso.Studio.csproj -c Release -p:Platform=x64
dotnet test tests\Eso.Tests\Eso.Tests.csproj -c Release --nologo
$env:ESO_QEMU_IMG = "<qemu-img.exe 路径>"
dotnet test tests\Eso.Studio.Tests\Eso.Studio.Tests.csproj -c Release --nologo
```

驱动构建、安装器制作与第三方运行时要求见 `docs/zh/build-and-install.md`。

## 验收

验收环境：**VMware Workstation 17.5.1**（虚拟硬件版本 **21**），客户机 **Windows 10 x64**，使用 .NET SDK **10.0.101** 构建 `net9.0` / `net9.0-windows` 工程。

- Studio Release x64 构建：0 警告，0 错误（警告视为错误）。
- `Eso.Tests`：18/18 通过。
- `Eso.Studio.Tests`：配置 `ESO_QEMU_IMG` 后 26/26 通过。
- 详细范围与虚拟机手工检查见 `docs/zh/validation.md` 与 `docs/en/validation.md`。

## 安全提示

- ESO2/ESO3 挂载依赖自签名内核驱动与测试签名，会降低系统信任边界，仅建议用于测试机或虚拟机。
- 解锁期间容器密钥位于进程内存。经典容器的只读/写入角色隔离建立在同一个 DEK 之上，由软件层强制执行。
- 带 `mode=host` 界面清单的容器可在可信解锁窗口中显示宿主自定义字段；请只打开可信来源的容器。

## 许可证

通用界面、CLI、文档、工具与测试：MIT。核心加密/整合算法、协议、驱动及 XTS 代码：Apache License 2.0。逐路径范围见仓库根目录 `LICENSING.md`。