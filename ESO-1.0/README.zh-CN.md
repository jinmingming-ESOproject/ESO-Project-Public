# ESO 1.0 — 经典 `.eso` 加密容器

[English](README.md) | **简体中文**

版本：**1.0.0**

本版本包含剥离属于 ESO 2.0 的 ESOX 容器实现后保留的经典 `.eso` 容器能力。源码树由 2.0.1 源码移除 ESOX 专属模块与入口得到。

## 包含内容

- 容器布局：可执行宿主 + 64 KB 预留区 + 320 字节载荷头 + AES-256-GCM 加密分块 + 32 字节尾部定位器。
- 载荷：ISO9660/Joliet 镜像（可选写时复制写入层）以及动态 VHD/VHDX 镜像。
- 模块：`Eso.Core`、`Eso.Host`、`Eso.Protocol`、`Eso.Runtime`、`Eso.Payload.Iso`、`Eso.Payload.Vhd`、`Eso.Cli`，以及经典 `Eso.Studio` WPF 客户端。
- 客户端功能：打开/新建 `.eso`、只读或写入密钥解锁、目录树、预览、导入/导出/重命名/删除、保存回 `.eso`、WinFsp 只读虚拟目录、VHD/VHDX 预览，以及本地只读 API（`EsoApiServer`）。
- 测试：`tests/Eso.Tests`（18 项）。
- 驱动：早期经典 `driver/EsoDisk` 源码与构建/安装脚本（作为历史资料保留，Studio 不会自动安装）。

## 不包含内容

ESOX 裸磁盘容器（`.eso2`、`.eso3`、`.esox`、`.esokey`）、`EsoXtsDisk` 内核驱动与总线/PDO 客户端、驱动管理、读取保护授权、常驻挂载及无驱动只读导出属于 ESO 2.0，不在本版本内。

## 构建与测试

环境要求：Windows 10/11 x64，.NET SDK 9。

```powershell
dotnet build src\Eso.Studio\Eso.Studio.csproj -c Release -p:Platform=x64
dotnet test  tests\Eso.Tests\Eso.Tests.csproj -c Release
```

验收环境：VMware Workstation 17.5.1（虚拟硬件版本 21），客户机系统 Windows 10 x64。Studio Release 构建 0 警告、0 错误；`Eso.Tests` 共 18/18 项通过。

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
driver/                历史 EsoDisk 驱动源码与脚本
docs/                  中英文双语文档（en/ 与 zh/）
branding/              应用图标
```

## 文档

- [架构与格式](docs/zh/architecture.md)
- [协议与密钥](docs/zh/protocol.md)
- [用户使用说明](docs/zh/user-guide.md)
- [验收说明](docs/zh/validation.md)
- [许可证范围](../LICENSING.md)