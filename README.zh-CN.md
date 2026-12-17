# ESO 1.0 — 经典 `.eso` 加密容器

[English](README.md) | **简体中文**

版本：**1.0.0**

ESO 是一个面向 Windows 的自包含加密磁盘容器研究项目。`main` 分支是根版本 ESO 1.0：包含剥离属于 ESO 2.0 的 ESOX 容器实现后保留的经典 `.eso` 容器能力，源码树由 2.0.1 源码移除 ESOX 专属模块与入口得到。

> **⚠️ 旧驱动与安全警告：** ESO 1.0（`main`）在 `driver/` 下保留了冻结的初始 WDK `EsoDisk` 驱动参考（同样镜像在 `wdk-driver` 分支）。该旧驱动路线存在严重安全隐患和问题：它是不做任何加解密的明文透传原型骨架，仅依赖本机测试签名而非微软签名，配置不当可能导致蓝屏或无法启动。Studio 的常规 `.eso` 访问不会安装或使用它。**禁止在生产机安装，仅限可恢复的测试虚拟机使用。**

## 分支布局

| 分支 | 作用 |
| --- | --- |
| `main`（默认） | **ESO 1.0** 经典 `.eso` 容器（本分支） |
| `ultrazip` | **UltraZip** 娱乐项目，从 `main` 分出 |
| `v2` | **ESO 2.0** 优化版，从 `main` 分出 |
| `v2-driver` | **EsoXtsDisk** 公开纯文档分支（仅 Markdown），从 `v2` 分出 |
| `wdk-driver` | **EsoDisk** 冻结的初始 WDK 驱动参考包，从 `v2` 分出（冻结，非弃置） |

每个分支都把各自项目放在仓库根目录。此前单分支三目录的布局保留在标签 `archive/pre-branch-split`。

> **WDK 状态：已冻结（非弃置）。** 旧 WDK/EsoDisk 驱动为冻结快照：不再更新，但并未弃置；其源码保留在 `driver/`，并在 `wdk-driver` 分支（从 `v2` 分出）作为冻结参考保留；构建或使用 ESO 1.0 不需要 WDK 工具链。

## 包含内容

- 容器布局：可执行宿主 + 64 KB 预留区 + 320 字节载荷头 + AES-256-GCM 加密分块 + 32 字节尾部定位器。
- 载荷：ISO9660/Joliet 镜像（可选写时复制写入层）以及动态 VHD/VHDX 镜像。
- 模块：`Eso.Core`、`Eso.Host`、`Eso.Protocol`、`Eso.Runtime`、`Eso.Payload.Iso`、`Eso.Payload.Vhd`、`Eso.Cli`，以及经典 `Eso.Studio` WPF 客户端。
- 客户端功能：打开/新建 `.eso`、只读或写入密钥解锁、目录树、预览、导入/导出/重命名/删除、保存回 `.eso`、WinFsp 只读虚拟目录、VHD/VHDX 预览，以及本地只读 API（`EsoApiServer`）。
- 测试：`tests/Eso.Tests`（18 项）。
- 驱动参考：早期经典 `driver/EsoDisk` 源码与脚本（历史冻结快照，非弃置；Studio 不会自动安装）。

## 不包含内容

ESOX 裸磁盘容器（`.eso2`、`.eso3`、`.esox`、`.esokey`）、驱动管理、读取保护授权、常驻挂载及无驱动只读导出属于 ESO 2.0，位于 `v2` 分支。公开的 `v2-driver` 分支只包含 `EsoXtsDisk` 的脱敏文档；冻结的旧版 `EsoDisk` 参考位于 `wdk-driver` 分支。

## 构建与测试

环境要求：Windows 10/11 x64，.NET SDK 9。在仓库根目录执行：

```powershell
dotnet build src\Eso.Studio\Eso.Studio.csproj -c Release -p:Platform=x64
dotnet test  tests\Eso.Tests\Eso.Tests.csproj -c Release
```

验收环境：**VMware Workstation 17.5.1**（虚拟硬件版本 **21**），客户机系统 **Windows 10 x64**。Studio Release 构建 0 警告、0 错误；`Eso.Tests` 共 18/18 项通过。检查范围与限制见 `docs/zh/validation.md`。

## 目录说明

```text
src/Eso.Core           格式、加密、VFS、容器读取与写入
src/Eso.Protocol       宿主协议、TLS、ECDH、加密帧与宿主前缀启动器
src/Eso.Payload.Iso    ISO9660/Joliet 读写与索引
src/Eso.Payload.Vhd    动态 VHD/VHDX 创建与附加
src/Eso.Runtime        新建、挂载与保存编排
src/Eso.Host           `.eso` 内嵌宿主
src/Eso.Cli            命令行工具
src/Eso.Studio         经典 WPF 客户端（无 ESOX 入口）
tests/Eso.Tests        经典容器、协议、索引与 VHDX 测试
driver/                已冻结的历史 EsoDisk WDK 驱动源码与脚本
docs/                  中英文双语文档（en/ 与 zh/）
branding/              应用图标
```

## 文档

- [架构与格式](docs/zh/architecture.md)
- [协议与密钥](docs/zh/protocol.md)
- [用户使用说明](docs/zh/user-guide.md)
- [验收说明](docs/zh/validation.md)
- [许可证范围](LICENSING.md)

## 许可证

- 常规项目内容、文档、用户界面、工具与测试：**MIT**（见 `LICENSE`）。
- 核心自研容器加密与整合算法及相关协议/驱动模块：**GPL-3.0-only**（见 `LICENSE-GPL-3.0`）。
- 具体路径范围与声明说明见 `LICENSING.md`。