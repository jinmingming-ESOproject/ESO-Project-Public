# EsoDisk — 冻结的初始 WDK 驱动（历史参考）

[English](README.md) | **简体中文**

> **已冻结（非弃置）。** `EsoDisk` 是早期 ESO 工作留下的初始 WDK 内核驱动，当前为冻结快照：本分支不进行功能开发或兼容性修复，但并未弃置。它作为参考快照保留，ESO 1.0 与 ESO 2.0 的常规容器访问均不使用它。

> **⚠️ 旧驱动与安全警告：** 该旧 WDK `EsoDisk` 驱动路线存在严重安全隐患和问题：它是不做任何加解密的明文透传原型骨架，仅依赖本机测试签名而非微软签名，配置不当可能导致蓝屏或无法启动。**禁止在生产机安装，仅限可恢复的测试虚拟机使用。**

**分支关系**

```text
main (ESO 1.0)
├── ultrazip (UltraZip 娱乐项目)
└── v2 (ESO 2.0)
    ├── v2-driver (EsoXtsDisk — 公开纯文档分支)
    └── wdk-driver (本分支 — 冻结的初始 WDK EsoDisk 驱动)
```

本分支从 `v2` 分出。ESO 2.0 在 `v2` 下有两个驱动版本分支：公开的 `v2-driver` 分支保存当前维护的 `EsoXtsDisk` WDM 内核总线驱动的脱敏文档（不发布源码），`wdk-driver` 保存冻结的初始 WDK `EsoDisk` 参考驱动。维护中的驱动实现另行分发；ESO 2.0 不依赖本分支构建。

## EsoDisk 的功能

- 创建控制设备 `\\.\EsoDiskCtl`，提供 `IOCTL_ESO_ATTACH`、`IOCTL_ESO_DETACH`、`IOCTL_ESO_QUERY`。
- 作为过滤驱动附加到目标卷设备，对 `IRP_MJ_READ`/`IRP_MJ_WRITE` 计数并原样透传。
- 带只读标志附加时，写 IRP 返回 `STATUS_ACCESS_DENIED`。
- 不做任何加解密，只是明文透传骨架。

设备对象、IOCTL 码与冻结策略见 [docs/zh/architecture.md](docs/zh/architecture.md)。

## 包内容

| 路径 | 用途 |
| --- | --- |
| `EsoDisk/EsoDisk.c`、`EsoDisk/EsoDisk.h` | 驱动源码与接口 |
| `EsoDisk/EsoDisk.inf` | 驱动安装 INF |
| `EsoDisk/EsoDisk.vcxproj` | WDK 工程 |
| `EsoDisk/test-driver.ps1` | 手动测试辅助脚本 |
| `build-driver.ps1` | 构建、INF/catalog 生成与测试签名辅助脚本 |
| `install-driver.ps1` | 驱动安装辅助脚本 |
| `docs/en/architecture.md`、`docs/zh/architecture.md` | 双语架构说明 |
| `LICENSING.md` | 本分支许可证范围说明 |

## 构建

冻结源码保留原始 WDK 构建链。需要 Visual Studio 2022 C++ 驱动工具链与 Windows SDK/WDK 10.0.26100.x。在分支根目录执行：

```powershell
powershell -ExecutionPolicy Bypass -File .\build-driver.ps1 -Configuration Release
```

输出写入 `out\x64\<Configuration>` 与 `dist\`（均被 git 忽略）。构建与签名脚本按原样提供；本冻结分支不再主动维护。

## 安装与安全

- 必须开启测试签名；驱动为本机测试签名，不是微软签名。
- 仅建议在一次性测试虚拟机中安装。配置错误或未签名的内核驱动可能导致蓝屏或无法启动。
- 阅读脚本并确认前提后，以管理员身份运行 `install-driver.ps1`。
- 移除：将服务启动类型设为禁用，重启后删除服务与驱动文件。

该骨架为参考原型，不提供兼容性保证。

## 验收说明

- 验收环境（原冻结基线）：VMware Workstation 17.5.1（虚拟硬件版本 21），客户机 Windows 10 x64。
- 本分支为冻结参考：本轮未重新构建或重新验收，驱动也没有自动化 CI。
- 原始 WDK 构建链使用 Visual Studio 2022 与 WDK 10.0.26100.x；运行时检查仅在开启测试签名的虚拟机中人工进行。

## 许可证

- **GPL-3.0-only：** `EsoDisk/**`、`build-driver.ps1`、`install-driver.ps1`。
- **MIT：** 文档（`README.md`、`README.zh-CN.md`、`docs/**`）及许可证参考文本。

详细范围见 [LICENSING.md](LICENSING.md)。