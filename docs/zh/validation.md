# 验收记录

[English](../en/validation.md) | **简体中文**

## 环境

| 项目 | 值 |
| --- | --- |
| 虚拟机软件 | VMware Workstation 17.5.1 |
| 虚拟硬件版本 | 21 |
| 客户机系统 | Windows 10 x64 |
| 目标框架 | `net9.0`、`net9.0-windows` |
| 复现构建使用的 SDK | .NET SDK 10.0.101 |
| 内核驱动 | `EsoXtsDisk` WDM 内核总线驱动（公开 `v2-driver` 分支仅含文档，实现另行分发），启用时在本机测试签名 |
| QCOW2 工具 | `qemu-img.exe`，测试时通过 `ESO_QEMU_IMG` 指定 |

## Release 构建

| 工程 | 配置 | 结果 |
| --- | --- | --- |
| `src\Eso.Studio\Eso.Studio.csproj` | Release, x64, 警告视为错误 | 0 警告，0 错误 |

## 自动化测试

在仓库根目录运行：

```powershell
dotnet test tests\Eso.Tests\Eso.Tests.csproj -c Release --nologo
$env:ESO_QEMU_IMG = "<qemu-img.exe 路径>"
dotnet test tests\Eso.Studio.Tests\Eso.Studio.Tests.csproj -c Release --nologo
```

| 测试工程 | 结果 | 说明 |
| --- | --- | --- |
| `tests\Eso.Tests` | 18 通过，0 失败 | 经典容器、ISO/VHD/VHDX、虚拟索引、宿主协议测试 |
| `tests\Eso.Studio.Tests` | 26 通过，0 失败 | 无驱动导出、导出目标策略、esokey 布局、qemu-img 定位/运行；QCOW2 测试需要 `ESO_QEMU_IMG` |

覆盖范围：经典密钥角色、ISO/VHD/VHDX 载荷与宿主协议（`Eso.Tests`）；Studio 无驱动导出布局、导出目标策略、VHD/VHDX/稀疏 RAW/QCOW2 导出规划与运行器、`.esokey` 对话框布局、`qemu-img` 定位/运行（`Eso.Studio.Tests`）。

## 功能检查

| 项目 | 方法 | 结果 |
| --- | --- | --- |
| Studio Release 构建 | `dotnet build -c Release -p:Platform=x64 -warnaserror` | 通过 |
| 经典容器新建/打开/保存 | `Eso.Tests` + Studio 手工操作 | 通过 |
| ESO2/ESO3 新建、头解析、XTS 读写 | Studio 虚拟机手工检查 | 不在当前自动化测试范围 |
| 无驱动导出：VHD/VHDX/IMG/QCOW2 规划与 QCOW2 转换 | `Eso.Studio.Tests` | 通过 |
| `.esokey` 导出/导入对话框布局 | `Eso.Studio.Tests` | 通过 |
| 内核驱动 attach/detach 与真实 SCSI I/O | 带 `EsoXtsDisk` 的虚拟机手工检查 | 取决于测试签名与安全启动状态 |
| L1–L4 保护弹窗与授权队列 | 虚拟机手工检查 | 已在虚拟机做功能级验证 |
| 登录后常驻挂载 | 带计划任务的虚拟机手工检查 | 已确认用户登录后恢复 |
| 界面渲染与 DPI/布局 | Studio 手工检查 | 未完全自动化 |

## 说明

- 内核驱动验收需要开启测试签名的一次性测试虚拟机；不要在主力生产机上安装自签名内核驱动。
- 界面自动化仅覆盖布局/XAML 与辅助测试；交互对话框、UAC 提示、磁盘管理和真实重启流程为手工检查。
- 本验收只覆盖 `v2` 分支上的 ESO 2.0 源码树；经典 1.0、UltraZip 与冻结的 WDK 驱动参考在 `main`、`ultrazip`、`wdk-driver` 分支分别验收。公开的 `v2-driver` 分支仅为文档分支，不包含驱动构建。