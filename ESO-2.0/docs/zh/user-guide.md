# 用户使用说明

[English](../en/user-guide.md) | **简体中文**

## 1. 环境要求

- Windows 10/11 x64。
- 从源码构建需要 .NET SDK 9；发布安装包自带运行时。
- 仅在安装驱动或文件关联时需要管理员权限。
- 经典 `.eso` 虚拟目录挂载需要 WinFsp 2.x；QCOW2 导出需要 `qemu-img.exe`（统一版包内位于 `redist`）。
- 只有选择安装自签名 `EsoXtsDisk` 内核驱动时，才需要开启测试签名并关闭 Secure Boot。

## 2. 经典 `.eso` 容器

1. 点击“新建容器”。
2. 选择 ISO 源目录或动态 VHD/VHDX 磁盘；磁盘可设置容量。
3. 输入只读密钥与不同的写入密钥；可选生成鼠标轨迹恢复密钥。
4. 使用密钥打开：
   - 只读密钥：浏览、预览、导出。
   - 写入密钥：导入、新建、重命名、删除并“保存到 ESO”。
5. 虚拟目录：挂载只读 WinFsp 目录 `<容器>.eso.files`，写入操作会被拒绝。
6. 保存时重打包卷并原子替换 `.eso`；运行中的宿主来自复制的宿主前缀。

## 3. ESOX 磁盘：ESO2 / ESO3

### 3.1 新建

1. 点击“新建 ESOX 盘”。
2. 选择格式：
   - **ESO2**：32 位 LBA，`.eso2`，实际容量上限约 2 TiB。
   - **ESO3**：64 位 LBA，`.eso3`，适合更大容量。
3. 设置容量、扇区大小（默认 4096；Windows 格式化推荐 512/4096）与块大小（默认 1 MiB）。
4. 生成随机 32 字节 DEK。请保存好，或导出为 `.esokey` 密钥文件/二维码；DEK 丢失后磁盘无法恢复。
5. 容器以稀疏方式创建：只写入头与分配表，数据块按需分配。

### 3.2 打开、附加与格式化

1. 点击“打开容器”，或将 `.eso2`、`.eso3`、`.esox` 拖入窗口。
2. 窗口显示格式、LBA 位宽、容量、扇区大小、块大小与稀疏属性。
3. 输入 64 个十六进制字符的 DEK，或载入 `.esokey` 文件/二维码图片，再点击“挂载磁盘”。
4. 新磁盘需打开“磁盘管理”初始化（GPT 或 MBR），新建卷并格式化。
5. 磁盘会作为普通 SCSI 磁盘出现在 `ROOT\SYSTEM\0001` 下。点击“卸载”执行 detach；若需从设备树移除设备节点，使用“卸载 PDO”。

### 3.3 内核驱动安装

安装包只把未签名驱动复制到 `<安装目录>\driver\xts\unsigned`，**不会**写入 `System32\drivers`，也不会创建服务。启用挂载：

1. 先备份重要数据，优先在测试机或虚拟机操作。
2. 开启测试签名（`bcdedit /set testsigning on`），必要时在 UEFI 中关闭 Secure Boot，然后重启。
3. 在 Studio 打开“ESO2 / ESO3 磁盘 → 手动启用驱动”，或以管理员身份运行 `driver\xts\install-xts-driver.ps1`。
4. 脚本生成或复用本机证书 `CN=ESO Studio Local Driver`，签名驱动，复制到 `System32\drivers`，创建并启动 `EsoXtsDisk` 服务。

警告：

- 驱动为本机自签名，不是微软或公共 CA 签名；有签名不代表没有漏洞或恶意代码，驱动以内核权限运行。
- 测试签名会降低启动完整性，并允许其他测试签名驱动加载。
- 若系统无法启动，请通过 WinRE/安全模式禁用并删除服务（恢复步骤见驱动 README）。
- 删除驱动：`sc.exe stop EsoXtsDisk` 可能返回 1052（无热停止控制）；请把启动类型改为禁用，重启后再删除。

### 3.4 读保护级别与授权

Studio 为已附加的 ESOX 磁盘提供 L1–L4 读保护级别，用于控制其他进程读取时的处理方式（允许、询问或拒绝）。访问被拦截时，驱动将授权请求入队，Studio 弹出提示并记录允许/拒绝决定及可选白名单。驱动运行期间关闭 Studio 主窗口，后台授权宿主仍驻留托盘应答请求。

无驱动导出模式不加载驱动，因此不启用 L1–L4 保护、白名单与授权弹窗。

### 3.5 登录后常驻挂载

1. 在 ESO2/ESO3 窗口勾选“重启后自动挂载”。
2. DEK 与挂载选项使用 DPAPI 为当前用户加密保存。
3. 每用户登录计划任务以最高权限运行 `Eso.Studio.exe --persist-mount`，启动驱动并无窗口恢复登记的容器。
4. 取消勾选会删除常驻条目与任务；“卸载”只断开当前会话。
5. 该功能在用户登录后恢复卷，不覆盖登录前或锁屏阶段。

### 3.6 `.esokey` 密钥文件与二维码

- 可在新建磁盘窗口或密钥管理导出：信封使用用户设置的密码保护，内含 DEK 与 key ID。
- 支持从文件或二维码图片导入；Studio 解密信封并用容器 key check 校验 DEK。
- 密钥文件应与容器分开保存，不要与容器放在同一易被他人访问的备份中。

### 3.7 无驱动应急导出

驱动缺失或无法加载时，“无驱动只读解密”在用户态完成解密：

- 整卷导出：ESO2 的 512 字节扇区默认导出动态 VHD；ESO2 的 4096 扇区与 ESO3 默认导出 VHDX；也可选 IMG、QCOW2。其他扇区大小只支持 IMG/QCOW2。
- IMG/QCOW2 会生成 `.meta.json` sidecar，记录虚拟大小、逻辑/物理扇区大小、块大小、源容器与创建时间。QCOW2 使用包内 `qemu-img.exe` 两阶段转换（先 RAW 再转换），脱离 sidecar 无法保留 ESOX 扇区语义。
- 导出需要额外空间（QCOW2 约为已分配块的 2 倍再加 64 MiB）；拒绝 FAT32，IMG 要求 NTFS/ReFS。
- 导出的明文不再受 ESO 保护，也不再受 L1–L4 策略约束。

## 4. 本地 API

Studio 在经典容器解锁期间于 `127.0.0.1:45800`（被占用时尝试 `45801–45811`）提供仅回环可访问的 HTTP API。请求需要 `X-ESO-Api-Key`（`<应用目录>\data\api-key.txt`）与 `X-ESO-User-Key`。接口：`GET /health`、`/v1/volume`、`/v1/list`、`/v1/read`、`PUT /v1/write`、`POST /v1/mkdir`、`/v1/delete`、`/v1/save`。

## 5. 命令行接口

```text
eso create  --source <目录> --out <文件.eso> --read-key <密钥> --write-key <密钥>
            [--recovery-key <密钥>] [--stub <Eso.Host.exe>] [--label <卷标>]
            [--iterations <次数>] [--ui <界面.json>] [--write-layer] [--stream-iso]
eso create-image --out <文件.eso> --size-mb <64-2048> --read-key <密钥> --write-key <密钥>
            [--vhdx] [--recovery-key <密钥>] [--stub <Eso.Host.exe>] [--label <卷标>]
            [--ui <界面.json>]
eso info <文件.eso> | verify <文件.eso> --key <密钥> | extract <文件.eso> --key <密钥> --out <目录>
eso decrypt <文件.eso> --key <密钥> --out <文件.iso|文件.vhd|文件.vhdx>
```

命令行面向经典 `.eso` 容器。ESO2/ESO3 磁盘通过 Studio（或其 XTS 库）创建，无驱动导出在 Studio 对话框中使用。

## 6. 版本与数据位置

- 统一版在同一个客户端中集成 ISO/VHD/VHDX/ESO2/ESO3 与 ESOX 挂载。
- `installer` 中还保留 A/B/C 旧版脚本（镜像版、可写版、只读版）；差异见[统一版说明](unified-edition.md)。
- 应用目录下的 `data\` 保存最近容器路径、API 密钥、授权白名单、常驻挂载条目与驱动风险确认记录；移交机器前请清理。

## 7. 故障排查

| 现象 | 处理 |
| --- | --- |
| 驱动未安装/功能受限 | 按 3.3 节手动启用；确认测试签名设置已重启生效。 |
| 驱动加载报 `0xC0000428` | 签名/测试签名条件不满足，不要强行加载。 |
| 驱动窗口提示服务已标记删除 | 重启系统后再修复/安装。 |
| 已附加但磁盘管理里没有盘 | 检查根总线状态；Studio 会在 `ROOT\SYSTEM\0001` 被禁用时用 `pnputil /restart-device` 修复。仍无效则卸载 PDO、重启后重试。 |
| `sc stop` 返回 1052 | 无热停止控制；禁用启动类型，重启后再删除/重装。 |
| `.esokey` 或二维码无法打开 | 核对密码、二维码图片清晰度以及密钥是否属于该容器。 |
| 导出提示空间不足 | 释放空间（QCOW2 约需已分配块的 2 倍加 64 MiB），IMG 使用 NTFS/ReFS。 |