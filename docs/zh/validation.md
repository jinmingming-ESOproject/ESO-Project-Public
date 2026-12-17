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
| PowerShell | 兼容 Windows PowerShell 5.1 的脚本 |

## Release 构建

| 工程 | 配置 | 结果 |
| --- | --- | --- |
| `src\Eso.Studio\Eso.Studio.csproj` | Release, x64 | 0 警告，0 错误 |

## 自动化测试

在仓库根目录运行：

```powershell
dotnet test tests\Eso.Tests\Eso.Tests.csproj -c Release --nologo
```

| 测试工程 | 结果 |
| --- | --- |
| `tests\Eso.Tests` | 18 通过，0 失败 |

覆盖范围：只读/写入密钥角色与错误密钥拒绝、UiSpec 清单存于载荷之外、ISO 往返与流式 ISO 打包/写入、VHD/VHDX 头/BAT/原子替换行为、随机访问虚拟索引、宿主协议往返及宿主自定义界面字段。

## 功能检查

| 项目 | 方法 | 结果 |
| --- | --- | --- |
| Studio Release 构建 | `dotnet build -c Release -p:Platform=x64` | 通过 |
| 经典容器、ISO 与 VHD/VHDX 测试 | `Eso.Tests` | 通过 |
| VHD 动态容器 | `Eso.Tests` | 通过 |
| ISO 容器、COW 写入层、流式 ISO | `Eso.Tests` | 通过 |
| 随机访问虚拟索引与宿主协议 | `Eso.Tests` | 通过 |
| 管理者密钥与恢复密钥界面 | Studio 手工检查 | 不在自动化测试范围 |

## 说明

- 本验收只针对 `main` 分支上的 ESO 1.0 源码树。ESO 2.0、冻结的 WDK 驱动参考与 UltraZip 在 `v2`、`wdk-driver`、`ultrazip` 分支分别验收。公开的 `v2-driver` 分支仅为文档分支，不包含驱动构建。
- 图形界面交互、WinFsp 安装与真实挂载依赖宿主配置；单元测试未覆盖的部分以手工检查为准。