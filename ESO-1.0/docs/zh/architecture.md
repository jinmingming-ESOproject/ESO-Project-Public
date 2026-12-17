# 架构与容器格式

[English](../en/architecture.md) | **简体中文**

## 1. 总体结构

ESO 由四个可分离的部分组成：

1. **容器文件（`.eso`）**：Windows 可执行宿主、预留对齐区、加密载荷以及尾部定位器。
2. **宿主（`Eso.Host.exe`）**：存放在 `.eso` 内，负责持有密钥、解锁载荷、在会话目录中生成工作卷，并通过本机加密协议提供文件操作。
3. **客户端（`Eso.Studio.exe`）**：WPF 图形界面，不直接解密载荷，而是通过协议访问宿主。
4. **命令行（`eso.exe`）**：用于自动化与回归测试的创建、检查、验证、提取和解密工具。

这种分层让可执行宿主能够独立启动，同时客户端只获得会话级访问能力。

## 2. `.eso` 文件布局

```text
+----------------------------------------------------------+ 0
|  完整可执行宿主 PE（Eso.Host.exe）                         |
+----------------------------------------------------------+ imageEnd
|  64 KB 对齐零填充预留区                                    |
+----------------------------------------------------------+ payloadOffset
|  320 字节载荷头（EsoHeader）                               |
|    魔数 "ESO1"、版本、分块大小、迭代次数、明文长度、卷 ID、 |
|    盐、DEK 包裹副本以及 HMAC 校验值                        |
+----------------------------------------------------------+
|  分块表：每块的明文偏移、密文偏移、长度、nonce/tag 等信息   |
+----------------------------------------------------------+ dataStart
|  AES-256-GCM 加密分块（默认 64 KB 一块）                   |
+----------------------------------------------------------+ payloadEnd
|  32 字节尾部定位器（EsoFooter，魔数 "ESOFTR01"）           |
|  可选明文界面清单（UiSpec JSON，不超过 64 KB）              |
+----------------------------------------------------------+ EOF
```

要点：

- 宿主 PE 必须是完整可执行文件。打包器先复制完整宿主，再从 PE 节表计算出的映像末尾之后开始预留区，不修改 PE 映像中间内容。
- 预留区按 64 KB 对齐，为兼容扩展留出空间。
- 载荷头中的 `DataOffset` 以载荷起点为基准，而不是文件绝对偏移；`EsoContainer` 读取分块时使用 `payloadOffset + chunk.Offset`。
- 分块表与数据区之间的空隙必须填零。
- `EsoFooter.TryRead` 在文件尾部扫描定位器魔数，并校验 `payloadOffset + payloadLength + 32 + uiLength == fileLength`，因此定位器后面可以追加界面清单。

### 2.1 宿主界面清单（UiSpec）

界面清单是位于定位器之后的明文 JSON，只描述窗体，不参与载荷解密。清单包含：

- `version`：`"eso-ui/1"`
- `mode`：`"safe"` 表示客户端固定安全壳，`"host"` 表示宿主描述窗体
- `riskNotice`：宿主模式中作为第二段不可信提示显示
- `windows[]`：字段与按钮的语义化窗口定义

字段类型为 `text`、`password`、`number`、`select`、`checkbox`、`readonly`。布局只接受字段/按钮数组顺序，不接受绝对坐标。上限为 8 个窗口、每窗 32 个字段、每窗 8 个按钮、总清单 64 KB。宿主模式至少需要一个可写 `password` 字段，否则回退到 `safe` 模式。

宿主模式下客户端始终显示固定安全提示，用户勾选确认后才启用非取消按钮。Studio 只负责渲染清单，无法验证宿主如何使用提交的数据，也无法沙箱化宿主进程。

## 3. 密钥与权限

```text
用户密钥（只读或写入）
  └─ PBKDF2-SHA256(salt, 120000 次) → KEK（32 B）
       ├─ HMAC-SHA256(KEK, "ESO/1/verify/read")  → 只读校验值
       └─ HMAC-SHA256(KEK, "ESO/1/verify/write") → 写入校验值

随机 DEK（32 B）
  ├─ AES-256-GCM(KEK_read,  DEK) → 包裹副本 A
  └─ AES-256-GCM(KEK_write, DEK) → 包裹副本 B
```

- 只读密钥解包副本 A，写入密钥解包副本 B；两个副本保存同一个 32 字节 DEK，因此同一卷不需要保存两份载荷。
- 解锁时先用常量时间比较对应角色的 HMAC，再用 AES-GCM 解包 DEK。
- 失败时返回统一的“密钥不正确或权限不足”错误，不暴露具体是哪一步失败。
- 可选的恢复密钥使用 `payloadOffset - 128` 处的 128 字节扩展块，不改变 320 字节头部布局。
- 密钥与解包后的 DEK 只存在于进程内存中，`.eso` 不保存明文密钥。

## 4. ISO 索引与类 NTFS 元数据

加密载荷可以包含 ISO9660 + Joliet 映像：

- 主卷使用 8.3 文件名保证兼容，Joliet 保存长文件名和 Unicode 名称。
- 文件内容按 2048 字节扇区对齐。
- 卷内的 `/.eso/index.json` 记录时间戳和属性，用于呈现类似文件夹的视图。

挂载流程（`EsoVolume.Mount`）：

1. 用 DEK 将 ISO 解密到会话工作目录。
2. 用 `Iso9660Reader` 解包。
3. 读取 `/.eso/index.json` 并应用到时间戳与属性。
4. 从用户可见副本中删除 `/.eso`。

保存流程（`EsoVolume.Save`）：

1. 从工作副本重新采集 `/.eso/index.json`。
2. 用 `Iso9660Writer` 重新生成 ISO。
3. 使用 AES-256-GCM 重新分块加密。
4. 写入临时文件后原子替换目标 `.eso`，不会覆盖正在运行的宿主副本。

### 4.1 只读虚拟目录与按需解密（WinFsp）

虚拟目录直接对 `.eso` 进行随机读，而不是再解压一份完整副本：

1. `EsoRandomAccessVolume.Open` 解析头部/分块表并解包 DEK；`ReadInto` 只解密读取范围覆盖的分块，最多缓存 64 个 4 MB 块。
2. `Iso9660Index.Build` 只读取 ISO 卷描述符和目录记录，构建 `IsoEntry` 树，不读取文件内容。
3. `EsoWinFspFileSystem` 将条目映射为 WinFsp 只读回调；`ReadFile` 在 `entry.ExtentOffset + offset` 处调用 `ReadInto`，写相关回调返回 `MediaWriteProtected`。
4. `EsoWinFspMount` 将卷挂载到 `<容器>.eso.files` 的文件夹重解析点，不占用盘符。

数据路径：

```text
资源管理器或应用程序
  → WinFsp 回调
  → EsoWinFspFileSystem.ReadFile
  → EsoRandomAccessVolume.ReadInto（只解密所需分块）
  → EsoContainer.ReadChunk / AES-GCM
```

虚拟目录是只读的；写入仍在 Studio 内完成，并通过整卷重打包保存。

## 5. 进程与数据流

```text
双击 .eso
  → Eso.Studio 启动
  → EsoSessionHost 只复制可执行宿主前缀（到载荷头之前）到 runtime 目录
  → 启动宿主副本，并通过 --eso <原始 .eso> 让宿主把原始 .eso 当作数据文件按偏移读取
  → 宿主监听 127.0.0.1:<随机端口>，stdout 输出 ReadyDto(port,pin,pid,version)
  → 客户端进行 TLS 连接、证书指纹校验，随后完成 ECDH + HKDF
  → UiDescribe 返回 safe 或 host 模式的 UiSpec
  → Unlock(key[, values]) 解密并生成工作卷
  → Studio 同时打开 EsoRandomAccessVolume，挂载只读 WinFsp 虚拟目录
  → List/Stat/Read/... 由宿主在工作卷上执行
  → “保存到 ESO” 卸载虚拟目录，整卷重打包，原子替换原 .eso 后重新挂载
```

只复制宿主前缀可以让原始 `.eso` 在保存时被原子替换，同时运行中的宿主可执行文件与数据文件隔离。本仓库不包含编译产物；宿主由 `src/Eso.Host` 构建。

## 6. 边界与限制

| 项目 | 限制 |
| --- | --- |
| 通过宿主协议 / Studio 预览读取单文件 | 8 MB；超过时改用 `Materialize` |
| 通过 WinFsp 虚拟目录读取 | 不受 8 MB 协议帧限制，按需随机读取 |
| 单文件写入 | 16 MB |
| ISO 卷 | 1.5 GB |
| 单文件 | 2 GB |
| 虚拟目录写入 | 只读视图；修改通过 Studio 并保存 |
| 支持平台 | Windows 10/11 x64；虚拟目录需要 WinFsp 2.x |
| 文件系统语义 | 大小写不敏感；按 Windows 规则清洗文件名；不支持符号链接、ACL、ADS |
| 并发 | 每个宿主只服务一个客户端会话 |

## 7. 设计取舍

- **C# 与 .NET 9**：支持单文件发布、WPF 和 WebView2，无需额外部署运行时。
- **客户端不直接解密**：密钥与解密逻辑集中在宿主，客户端通过本机协议获得短期会话权限。
- **ISO9660 + Joliet**：标准只读镜像格式，Joliet 解决长文件名和 Unicode 问题，索引文件补充时间与属性。
- **保存时重打包**：ISO 不适合原地修改；重建并原子替换可以在失败时保护原文件。
- **WinFsp 而非盘符**：用户态文件系统可挂载到空目录并按需随机读取，无需把完整明文镜像写入磁盘；只读挂载不改变写入权限模型。