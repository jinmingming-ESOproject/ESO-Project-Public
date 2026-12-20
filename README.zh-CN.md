# EsoXtsDisk — ESO 2.0 裸 XTS 磁盘驱动（驱动文档与 New Path M1 源码）

[English](README.md) | **简体中文**

`EsoXtsDisk` 是 ESO 2.0 裸 XTS 容器（`.eso2` / `.eso3`）所使用、持续维护的 Windows 内核驱动组件。它把已挂载的加密容器作为磁盘设备暴露给 Windows 存储栈，由 ESO 2.0 Studio 管理挂载/分离操作以及访问保护策略。

> **分支内容。** 公开的 `v2-driver` 分支包含 `EsoXtsDisk` 文档，以及 [`StorportC-M1/`](StorportC-M1/README.zh-CN.md) 下冻结的新路径 Storport M1 驱动源码（版本 0.2.3.13，GPL-3.0-only）。本分支不包含 `EsoXtsDisk` 驱动源码、M2 及后续里程碑源码、二进制、证书或构建产物。

> **`EsoXtsDisk` 与 New Path 是两条独立的驱动线。** 下文只描述已发布的 `EsoXtsDisk` 发布线。ESO 2.0 另有一条新路径 Storport 实验线（`EsoXtsBus` KMDF 虚拟总线 + `EsoXtsStorM1` Storport miniport，M1/M2/M3 里程碑；M4 授权与读取保护、M5 安装/签名/回滚、M6 验收为规划项，尚未实现）。冻结的 M1 概念验证源码已公开在本分支 [`StorportC-M1/`](StorportC-M1/README.zh-CN.md)；M2–M6 源码未公开。新路径没有 `\\.\EsoXtsDisk*` 控制设备、没有 `0x0022xxxx` IOCTL、也没有 L1–L4 保护与授权队列；M1 控制面只有 miniport 的 `SRB_IO_CONTROL` 诊断接口（`ControlCode = 1`），后续里程碑再引入总线的 MOUNT/UNMOUNT。它不随任何发行版发布；本文档中的 `EsoXtsDisk` 设备名、IOCTL 与保护模型都不适用于它。

## 分支关系

```text
main (ESO 1.0)
├── ultrazip (UltraZip 娱乐项目)
└── v2 (ESO 2.0)
    ├── v2-driver (本分支 — EsoXtsDisk 文档 + 公开的新路径 M1 驱动源码)
    └── wdk-driver (冻结的初始 WDK EsoDisk 驱动，非弃置)
```

本分支是 `v2` 的子分支。`wdk-driver` 是从 `v2` 分出的同级分支，保存冻结的初始 WDK `EsoDisk` 参考驱动（冻结快照，非弃置）。ESO 2.0 的 Studio、容器库和 CLI 位于 `v2` 分支。

## 在 ESO 2.0 中的角色

ESO 2.0 裸容器是 XTS 加密的块容器。与 ESO 1.0 的 `.eso` 容器不同，它们不通过用户态 PE 加载器挂载。ESO 2.0 Studio 将容器挂载到 `EsoXtsDisk`，由驱动在 Windows 存储栈中把解密后的视图呈现为一块磁盘。

该驱动是 WDM 总线驱动，其公开设计模型包括：

- 供 ESO 2.0 Studio 发送挂载/分离与保护命令的控制接口；
- 管理子磁盘设备的 PnP 总线对象；
- 容器挂载后由 Windows 存储栈使用的子磁盘 PDO。

驱动本身不创建卷，也不显示任何界面。待处理的授权请求由 ESO 2.0 Studio 负责呈现。

## 运行模型

- **挂载：** Studio 通过控制接口提供容器路径与 XTS 密钥。驱动校验容器头部、打开后端文件，并默认以只读方式挂载。
- **磁盘暴露：** 挂载时创建子磁盘设备并上报总线关系变化，使 Windows 存储栈将其枚举为磁盘。分离（detach）是硬移除路径；软下线（offline）是逻辑分离，保留子设备和后端句柄。
- **读写路径：** 扇区读取在内核中通过 AES-XTS 解密。整扇区写入直接加密写入；部分扇区写入采用读-改-写。只读挂载上的写入返回访问拒绝，命中只读策略项时返回写保护。
- **密钥：** 密钥材料仅在挂载期间驻留内核内存，并在分离、软下线和卸载时清除。
- **刷新：** 刷新请求传递到后端文件，以便提交缓存写入。
- **保护机制：** 每个控制设备独立维护保护级别（L1–L4）、进程策略白名单、拒绝计数和待授权队列。Studio 轮询队列、显示自己的提示，并提交授权决策。

保护检查作用于控制设备的直接访问路径。通过已挂载卷进行的读写会经 `disk.sys` 以 System 上下文到达，要归属到发起进程需要额外的 minifilter 或卷级机制。因此 L1–L4 应理解为控制设备直接访问路径的防护，而不是完整的卷级访问控制系统。

## 验收环境

- **虚拟化：** VMware Workstation 17.5.1，虚拟硬件版本 21。
- **客户机系统：** Windows 10 x64。
- **构建验证：** 使用 Visual Studio 2022 与 WDK 10.0.26100.0 完成 x64 构建，0 警告、0 错误。
- **运行时检查：** 在开启测试签名的虚拟机中人工检查服务启停、容器挂载/分离、扇区读写、保护级别与授权队列。
- **自动化：** 内核态运行时行为目前没有自动化 CI。

## 安全边界

- 驱动面向开启测试签名的隔离测试虚拟机，不具备生产级证明签名。
- 当前原型的控制设备安全描述符较为宽松，在多用户或生产场景使用前必须收紧。
- 原始 XTS 密钥由受信任的 ESO 2.0 Studio 进程提供；控制接口不应暴露给不受信任的进程。
- 保护级别与授权队列只覆盖控制设备的直接访问路径；已挂载卷的 I/O 来自 System 上下文。
- 尚未验证崩溃一致性与掉电行为。部分扇区写入采用读-改-写，可能对中断写入敏感。

## 新路径 Storport M1 源码

新路径 Storport miniport 的冻结 M1 快照位于 [`StorportC-M1/`](StorportC-M1/README.zh-CN.md)。M1 是 16 MiB 内存盘概念验证，没有 XTS 加密，也没有容器支持；能力、源码哈希、构建说明与测试虚拟机警告见该目录 README。它与 `EsoXtsDisk` 属于不同的驱动线。

## 文档与许可证

- [Architecture overview (English)](docs/en/architecture.md)
- [架构说明（中文）](docs/zh/architecture.md)
- [New Path M1 driver (English)](StorportC-M1/README.md)
- [新路径 M1 驱动（中文）](StorportC-M1/README.zh-CN.md)
- [许可证范围说明](LICENSING.md)
- [MIT 许可证文本](LICENSE.md)
- [GPL-3.0-only 许可证文本](LICENSE-GPL-3.0)

本分支中的文档采用 MIT 许可证。`StorportC-M1/` 下的新路径 M1 驱动源码与构建脚本采用 GPL-3.0-only。`EsoXtsDisk` 驱动源码不在本分支；另行分发时采用 GPL-3.0-only。