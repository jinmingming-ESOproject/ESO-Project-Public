# EsoDisk 架构 — 冻结的初始 WDK 驱动

本文档描述 `wdk-driver` 分支上冻结的初始 WDK 驱动 `EsoDisk`。该分支从 `v2`（ESO 2.0）分出，`v2` 从 `main`（ESO 1.0）分出。ESO 2.0 维护中的驱动是 `EsoXtsDisk`，其脱敏文档位于公开纯文档分支 `v2-driver`；本分支仅作为历史参考。

> **⚠️ 旧驱动与安全警告：** 该旧 WDK `EsoDisk` 驱动路线存在严重安全隐患和问题：它是不做任何加解密的明文透传原型骨架，仅依赖本机测试签名而非微软签名，配置不当可能导致蓝屏或无法启动。**禁止在生产机安装，仅限可恢复的测试虚拟机使用。**

## 1. 状态与冻结策略

- **已冻结（非弃置）。** 本分支为冻结快照，不接受功能开发、缺陷修复或兼容性更新。
- **不承担容器访问。** ESO 1.0 与 ESO 2.0 的常规容器访问均不使用 `EsoDisk`：经典 `.eso` 由用户态读取或复制宿主可执行文件访问；ESO 2.0 裸容器使用 `EsoXtsDisk`（脱敏文档位于公开纯文档分支 `v2-driver`）。
- **不做加密。** `EsoDisk` 是明文过滤/透传骨架，不是 XTS 或 AES 实现。

## 2. 设备对象与 I/O 路径

| 对象 | 作用 |
| --- | --- |
| 控制设备 `\Device\EsoDiskCtl`（用户态路径 `\\.\EsoDiskCtl`） | 接收挂载/分离/查询 IOCTL |
| 过滤设备对象 | 附加到目标卷设备上方，观察其 I/O |
| 目标卷 | 按 `ESO_ATTACH_REQUEST` 中的路径打开 |

挂载时，驱动打开目标卷设备，创建过滤设备并附加到目标设备栈，同时在控制设备扩展中记录状态。经过过滤器的读/写 IRP 被计数（次数与字节数）后转发给下层设备。挂载标志包含 `ESO_ATTACH_FLAG_READ_ONLY`（`0x1`）时，写 IRP 返回 `STATUS_ACCESS_DENIED`。驱动不变换任何数据。

控制设备上的 `IRP_MJ_DEVICE_CONTROL` 处理三个命令：

| IOCTL | 值 | 作用 |
| --- | --- | --- |
| `IOCTL_ESO_ATTACH` | `0x0007E000` | 将过滤器附加到 `ESO_ATTACH_REQUEST` 指定的卷路径 |
| `IOCTL_ESO_DETACH` | `0x0007E004` | 分离过滤器并清除挂载状态 |
| `IOCTL_ESO_QUERY` | `0x00076008` | 返回 `ESO_STATUS` 结构（状态、计数、最后状态、路径） |

## 3. 安装模型

- `build-driver.ps1` 使用 MSBuild（`PlatformToolset=WindowsKernelModeDriver10.0`、`WindowsTargetPlatformVersion=10.0.26100.0`）构建，再用本地测试证书运行 `inf2cat` 与 `signtool`。输出位于 `out\` 与 `dist\`（均被 git 忽略）。
- `install-driver.ps1` 把测试证书导入 `LocalMachine\Root` 与 `LocalMachine\TrustedPublisher`，将已签名的 `EsoDisk.sys` 复制到 `System32\drivers`，并注册引导启动内核服务 `EsoDisk`。INF 是非 PnP 的旧式服务 INF。
- 必须开启测试签名并关闭 Secure Boot。只应在一次性测试虚拟机中使用；错误的引导启动驱动可能导致蓝屏或无法启动。

分支根目录布局下，辅助路径解析在本分支内部（`.tmp\driver-signing`、`out\`、`dist\`），而不是上级仓库。

## 4. 冻结与验收说明

- **验收环境（原冻结基线）：** VMware Workstation 17.5.1（虚拟硬件版本 21），客户机 Windows 10 x64。
- 本轮未重新构建或重新验收本冻结分支。原始构建链需要 Visual Studio 2022 与 WDK 10.0.26100.x；运行时检查仅在开启测试签名的虚拟机中人工进行。
- 驱动运行时行为没有自动化 CI。

## 5. 许可证

`EsoDisk/**`、`build-driver.ps1`、`install-driver.ps1` 采用 GPL-3.0-only。`docs/**` 与 README 文档采用 MIT。详见 [LICENSING.md](../../LICENSING.md)。