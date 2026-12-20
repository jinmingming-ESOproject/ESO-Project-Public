# ESO XTS Storport M1 — 冻结公开基线

[English](README.md) | **简体中文**

本目录保存新路径 Storport miniport 的冻结 M1 源码快照，版本 **0.2.3.13**。它是新路径存储线的概念验证基线，与仓库根目录文档描述的 `EsoXtsDisk` WDM 总线驱动分属两条独立驱动线。

本目录下的驱动源码、工程文件与构建脚本采用 **GPL-3.0-only**（全文见 [LICENSE-GPL-3.0](../LICENSE-GPL-3.0)）。本 README 采用 MIT 许可证。

## 快照摘要

- **版本：** 0.2.3.13（INF `DriverVer` 为 12/04/2026, 0.2.3.13）
- **驱动类型：** Storport 虚拟 miniport（`VirtualDevice = TRUE`）
- **源码文件：** `EsoXtsStorM1/EsoXtsStorM1.c`、`EsoXtsStorM1/EsoXtsStorM1.h`、`EsoXtsStorM1/EsoXtsStorM1.inf`、`EsoXtsStorM1/EsoXtsStorM1.vcxproj`、`build-m1.ps1`
- **归档内容：** 仅源码、INF、Visual Studio 工程与构建脚本。不提交编译产物、证书、签名密码或构建输出。

## 能力范围

| 方面 | M1 行为 |
| --- | --- |
| 驱动模型 | 单文件 Storport 虚拟 miniport，root 枚举设备 `Root\EsoXtsStorM1`。 |
| 存储 | 单个 LUN；16 MiB 内存盘（32,768 × 512 字节扇区），由非分页池分配；直接内存拷贝；无后端文件。 |
| 扇区格式 | 512 字节逻辑扇区（512e）；`AlignmentMask = 0`。 |
| 支持的 SCSI 命令 | TEST UNIT READY、INQUIRY、READ CAPACITY (10/16)、MODE SENSE (6/10)、REQUEST SENSE、REPORT LUNS (`0xA0`)、READ (6/10/16)、WRITE (6/10/16)、WRITE SAME (10/16)、UNMAP、SYNCHRONIZE CACHE、FLUSH。 |
| 控制面 | 仅私有诊断 `SRB_IO_CONTROL`：`ControlCode = 1`（`ESO_DIAG_CONTROL_GET`）返回 `ESO_DIAG_DUMP`（16 条环形记录加序号）。没有 ATTACH/DETACH 命令，也没有独立控制设备。 |
| 执行模型 | SRB 在 `HwStorStartIo` 内联处理并立即通过 `RequestComplete` 完成。不编译被动 worker 线程，旧 worker 代码由 `#if 0` 关闭。 |
| 加密 / 容器 | 无。M1 不实现 AES-XTS，不挂载 `.eso` / `.eso2` / `.eso3` 容器，无文件后端、无多 LUN 支持、无掉电或崩溃一致性保证。 |
| 发布状态 | 新路径线的概念验证基线，不属于任何发行版。 |

## 验收基线

2026-12-05 在开启测试签名的 Windows x64 测试虚拟机中，32,130 / 32,768 / 40,000 扇区三种几何均通过 `Initialize-Disk` 与 `convert mbr`。

M1 未实现或未验证：XTS 加密、容器绑定、文件后端、多 LUN、授权/读取保护策略、生产签名、崩溃与掉电一致性。

## 文件清单与 SHA-256

| 文件 | 字节 | SHA-256 |
| --- | ---: | --- |
| `EsoXtsStorM1/EsoXtsStorM1.c` | 53,089 | `AD7AB4EE66D464BD2BB2D7954B65AAD6ADDF38DFBA4BDA51760E0948B9CE939D` |
| `EsoXtsStorM1/EsoXtsStorM1.h` | 3,502 | `57864E5DFBE167A79D3B58020FF9953BFA6158454057A38A52071BA0D4540619` |
| `EsoXtsStorM1/EsoXtsStorM1.inf` | 1,504 | `E899BE8A5C304808CF1B12B4503B0D996F7AA3859FED924EE092CF8AAAAA22BE` |
| `EsoXtsStorM1/EsoXtsStorM1.vcxproj` | 6,010 | `6CD5C5BAB040D2DD7D5D77F1C1E330C5E9AE493105A3A0124AD8940DC99453A1` |
| `build-m1.ps1` | 6,629 | `FABAF1BC8AAF25D013F9FB77A70556D64939A3BF03863CFF3972FD12637B92C1` |

## 构建说明

- 构建需要 Windows x64、Visual Studio 2022 与 WDK 10.0.26100.x。
- `build-m1.ps1` 为公开构建脚本，通过 `vswhere.exe` 查找 MSBuild、通过 `WindowsSdkDir` 或已安装 WDK 注册表根查找 WDK 工具，也支持显式传入 `-MsBuildPath`、`-Inf2CatPath` 与 `-SignToolPath`。
- 签名通过 `-Sign` 显式启用，需自行提供 `-PfxPath` 与 `-PfxPasswordFile`。仓库不包含证书、密码或预编译 `.sys` / `.cat`。
- 调试开关 `ESO_M1_TRACE` 与 `ESO_M1_PROBE` 默认都是 `0`。开启 `ESO_M1_TRACE` 会编译写入 `\\??\\C:\ESO-M1-*.txt` 的诊断代码；除非在隔离实验虚拟机中调试，否则请保持关闭（尤其是 PnP 启动路径）。

## 安全边界

- M1 是面向开启测试签名的隔离测试虚拟机的实验性概念验证，不具备生产签名，未达到生产可用状态。
- 内存盘是易失的，卸载或重启后数据全部丢失。
- 没有认证、访问保护或加密层；诊断用 `SRB_IO_CONTROL` 路径不是生产管理接口。
- 本目录是冻结的 M1 快照。新路径 M2–M6 属于后续工作，不包含在此处。