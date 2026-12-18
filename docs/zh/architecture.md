# 架构与格式

[English](../en/architecture.md) | **简体中文**

## 1. 范围

ESO 2.0 是 ESO Studio 的当前演进版本。它在经典 `.eso` 容器之上增加了 ESOX 家族：裸 XTS 块容器（`.eso2` 与 `.eso3`，文件关联使用 `.esox` 扩展名）、`EsoXtsDisk` Windows 内核磁盘驱动、`.esokey` 密钥文件、无驱动导出以及登录后常驻挂载。

## 2. 解决方案与工程

| 工程 | 职责 |
| --- | --- |
| `Eso.Core` | 经典 ESO 头/尾、密钥派生、AES-256-GCM 分块加密、容器读写、VFS 索引、随机访问卷 |
| `Eso.Protocol` | 宿主握手、加密帧、请求/响应 DTO |
| `Eso.Payload.Iso` | ISO 镜像生成与读写层 |
| `Eso.Payload.Vhd` | 动态 VHD/VHDX 处理 |
| `Eso.Runtime` | 启动宿主、复制运行时前缀、会话生命周期 |
| `Eso.Host` | 嵌入经典容器前缀的本地宿主可执行文件 |
| `Eso.Cli` | 命令行 create/info/verify/extract/decrypt |
| `Eso.Studio` | WPF 图形客户端、XTS 块设备层、挂载、本地 API、导出、授权界面 |
| `driver` | `EsoXtsDisk` 安装脚本与包布局；公开的 `v2-driver` 分支只包含脱敏文档；冻结的旧 WDK/EsoDisk 参考位于 `wdk-driver` |
| `installer` | Inno Setup 统一版与专用版安装脚本 |
| `tools` | 发布构建、文件关联、常驻挂载脚本 |

## 3. 容器家族

| 家族 | 扩展名 | 载体 | 读取路径 | 写入路径 |
| --- | --- | --- | --- | --- |
| 经典 ESO | `.eso` | PE 宿主前缀 + 加密 overlay | 宿主协议或 `EsoRandomAccessVolume` | Studio/CLI 重打包与原子保存 |
| ESO2 | `.eso2` | 裸 XTS 块文件，32 位 LBA | `XtsBlockDevice` 或 `EsoXtsDisk` | `XtsBlockDevice`/驱动 |
| ESO3 | `.eso3` | 裸 XTS 块文件，64 位 LBA | `Eso3BlockDevice` 或 `EsoXtsDisk` | `Eso3BlockDevice`/驱动 |

`.esox` 是 ESOX 磁盘家族的文件关联扩展名，实际格式由文件头判定为 ESO2 或 ESO3。`.eso2`/`.eso3` 是裸加密块容器，内部没有 VHD、VHDX 或 ISO 载荷。

### 3.1 经典 `.eso` 布局

```text
0           完整可执行宿主 PE（Eso.Host.exe）
imageEnd    PE 映像末尾
+64 KiB     对齐零填充预留区
payload     320 字节 EsoHeader（魔数 "ESO1"、分块表元数据、
            盐、包裹的 DEK 槽、HMAC 校验值、标志）
            分块表（每块 16 字节）与对齐数据区
            AES-256-GCM 加密分块（默认 64 KiB）
payloadEnd  32 字节 EsoFooter 定位器（魔数 "ESOFTR01"）
可选        明文 UiSpec 界面清单（JSON，不超过 64 KiB）
```

密钥派生与校验沿用 ESO 1.0 经典设计：对归一化口令做 PBKDF2-SHA256，为只读、写入和可选恢复角色分别包裹同一个 32 字节 DEK，并使用 HMAC 校验密钥。分块 nonce 由 8 字节 nonce 基值与分块序号组合；附加数据绑定分块序号与明文长度。

### 3.2 ESO2（`.eso2`）

- 32 位 LBA，实际逻辑容量上限约 2 TiB。
- 128 字节头，以 ASCII `ESO2` 开头，版本值为 `2`。
- 头中记录扇区大小、标志、Volume ID、密钥校验值、BAT 表项数、块大小与首个数据块偏移。
- 标志 bit0 表示 XTS 块载荷；bit1 表示动态块分配表（精简配置）。BAT 表项为 4 字节物理块号，0 表示未分配。
- 固定布局 ESO2 没有 BAT；动态 ESO2 按 1 MiB 数据块按需分配，文件保持稀疏。

### 3.3 ESO3（`.eso3`）

- 64 位 LBA，更大容量范围，默认 4096 字节逻辑扇区（工具在适用场景支持 512/4096）。
- 文件头以 ASCII `ESO3` 开头；支持精简配置、动态分配块（默认 1 MiB）、块分配表，以及绑定 Volume ID 的密钥校验。
- 数据块使用 AES-XTS 加密，密钥由 DEK 与 Volume ID 派生（ESO2 使用 `DeriveXtsKey`，ESO3 使用 `DeriveXtsKeyV3`）。
- 未分配块读取为零且不占存储；写入全部经由 `Eso3BlockDevice` 或驱动完成。

### 3.4 `.esokey` 密钥信封

`.esokey` 是受密码保护的密钥信封，内含 DEK（32 字节）与 key ID。可导出为二维码，并支持从文件或二维码图片导入。信封密码独立于容器密钥；密码错误或密钥不匹配时会通过容器 key check 校验失败。

## 4. `EsoXtsDisk` 驱动

`EsoXtsDisk` 是 WDM 总线驱动：总线 FDO 为 `\Device\EsoXtsPdoBus`（INF 声明的根枚举设备硬件 ID 是 `Root\EsoXtsPdo`）；容器附加后生成磁盘 PDO（`FILE_DEVICE_DISK`，设备 ID `ESOBUS\GenDisk`，向存储栈上报 `BusTypeScsi`），由 `disk.sys` 接管为磁盘。Studio 通过 `\\.\EsoXtsDisk` 的 IOCTL 通信：

- 按容器路径与 DEK 执行 attach/detach，携带格式、只读标志与槽位
- 保护级别与策略配置
- L1–L4 读保护的授权查询/响应队列
- 状态查询：magic 有效、已附加、密钥已设置、等待 detach

驱动在内核态完成真实 XTS 扇区 I/O 并执行保护策略；弹窗、白名单与用户决策由 Studio 管理。公开的 `v2-driver` 分支只包含脱敏文档，驱动源码、Visual Studio 工程与构建脚本另行分发；本分支使用放到 `driver\xts\unsigned\` 下的未签名包。驱动未经微软或公共 CA 签名，安装依赖本机自签证书与测试签名，会降低系统信任边界。仅建议在测试机或虚拟机使用。

> **不要与新路径混淆：** 另有一条私有的 Storport 实验线（`EsoXtsBus` KMDF 虚拟总线 + `EsoXtsStorM1` Storport miniport，M1/M2/M3 里程碑；后续 M4–M6 规划尚未实现）。它不在本仓库、不随发行版发布，也没有 `\\.\EsoXtsDisk*` 控制设备与 `0x0022xxxx` IOCTL；其控制面是 miniport 的 `SRB_IO_CONTROL` 和总线的 MOUNT/UNMOUNT。本节只描述发布线 `EsoXtsDisk`。

## 5. Studio 子系统

- **挂载：** 经典 `.eso` 使用 WinFsp 虚拟目录；ESO2/ESO3 使用 `EsoXtsDisk` 磁盘附加；另有 COW 目录覆盖层。
- **授权：** `AuthCoordinator`、`AuthPolicyStore`、`EsoAuthService` 管理白名单与受保护读取的允许/拒绝决策。
- **无驱动导出：** 在用户态直接解密 ESO2/ESO3 扇区，导出 VHD/VHDX/IMG/QCOW2，不加载内核驱动。
- **常驻挂载：** DPAPI 保护的条目与每用户登录任务，以无窗口方式运行 `Eso.Studio.exe --persist-mount`。
- **本地化：** 中英文界面；安装器注册 `.eso`、`.eso2`、`.eso3`、`.esox`、`.esokey` 文件关联。

## 6. 信任边界

- 容器密码学保护静态数据；解锁期间密钥存在于进程内存。
- 经典容器的只读/写入/恢复角色由软件在同一个 DEK 上隔离。
- ESO2/ESO3 挂载把解密放入内核驱动，驱动拥有完整内核权限。
- 本地宿主协议通过 TLS 固定、ECDH 与 AES-GCM 帧保护，但任何拿到容器密钥的进程都能读取数据。
- 带 `mode=host` 界面清单的容器可在可信解锁窗口中渲染宿主自定义字段；对不可信来源容器需保持警惕。