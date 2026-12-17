# 协议与密钥

[English](../en/protocol.md) | **简体中文**

协议名：`eso-sc/1`。ESO 2.0 保留下文经典 `.eso` 宿主协议，并增加供 ESO2/ESO3 容器使用的 `EsoXtsDisk` IOCTL 与授权协议。

本协议不替代 TLS，而是在 TLS 之上增加应用级身份绑定和加密帧，防止本机其他进程连接宿主端口、伪造请求或重放旧帧。

## 1. 启动与发现

`EsoSessionHost`：

1. 只将原始 `.eso` 的可执行宿主前缀复制到会话 `runtime` 目录。
2. 启动宿主副本，并通过 `--eso <原始 .eso>` 让宿主按偏移读取原容器数据。
3. 读取 stdout 第一行 JSON：

```json
{"port": 51234, "pin": "<base64>", "pid": 1234, "version": "1.0.0"}
```

4. 连接 `127.0.0.1:port`。`pin` 是宿主证书的 Base64 SHA-256 指纹；`pid` 用于退出清理；`version` 仅用于诊断。
5. 宿主启动失败时，将缓冲的 stderr 汇入异常信息。

宿主只绑定回环地址，每次使用随机端口。

## 2. 传输层

- TLS 1.2/1.3，自签名宿主证书，`TargetHost = esohost.local`。
- 客户端在证书校验回调中计算 `SHA256(GetRawCertData())`，与 `pin` 进行常量时间比较，不依赖系统根证书。
- 宿主创建带可导出用户密钥容器的自签证书，使 SChannel 接受服务端证书密钥。

## 3. 应用层握手

TLS 建立后在 TLS 内再进行 ECDH 交换：

```text
C → S  HelloDto {
         proto: "eso-sc/1",
         token: <ReadyDto.Pin>,
         clientNonce: base64(32 字节随机数),
         publicKey: base64(SubjectPublicKeyInfo, P-256),
         clientVersion: "Eso.Studio/1.0"
       }

S → C  ServerHelloDto {
         proto: "eso-sc/1",
         serverNonce: base64(32 字节随机数),
         publicKey: base64(SubjectPublicKeyInfo, P-256),
         hostVersion: "1.0.0",
         proof: base64(HMAC)
       }
```

派生：

```text
secret       = ECDH(P-256, clientPrivate, serverPublic)
salt         = SHA256(clientNonce || serverNonce)
sendKey      = HKDF-SHA256(secret, salt, "ESO-SC/1/c2s", 32)
receiveKey   = HKDF-SHA256(secret, salt, "ESO-SC/1/s2c", 32)
sendNonce    = HKDF-SHA256(secret, salt, "ESO-SC/1/c2s-nonce", 8)
receiveNonce = HKDF-SHA256(secret, salt, "ESO-SC/1/s2c-nonce", 8)
```

服务端证明：

```text
proofData = "server-proof|" + clientNonce + "|" + serverNonce + "|" + clientPublic + "|" + serverPublic
proof     = HMAC-SHA256(receiveKey, proofData)
```

客户端以常量时间比较 `proof`，不匹配立即断开。仅知道端口的进程没有 `pin` 无法完成 TLS，没有 ECDH 私钥也无法伪造服务端证明。

## 4. 加密帧

所有业务消息（包括解锁密钥）都使用 `ESOF` 帧：

```text
偏移  长度  内容
0     4     魔数 "ESOF"
4     1     版本 = 1
5     1     帧类型
6     2     flags（小端）
8     4     sequence（小端，单调递增）
12    4     length = payloadLength + 16（GCM tag）
16    N     AES-256-GCM 密文
16+N  16    GCM tag
```

- `nonce = nonceBase(8 B) || sequence(4 B)`，共 12 字节。
- `AAD` 为 16 字节帧头，帧头任意字段被修改都会导致认证失败。
- 序号从 1 开始严格递增；重复或跳号立即拒绝，防止重放。
- 单帧密文上限 48 MB；业务层读取限制 8 MB，写入限制 16 MB。
- 两个方向使用独立的密钥与 nonce 基值。

## 5. 请求类型

| 值 | 类型 | 方向 | 请求 | 响应 |
| --- | --- | --- | --- | --- |
| 3 | Unlock | C→S | `UnlockRequest{key, values?}` | `Unlocked` + `UnlockResultDto` |
| 4 | Unlocked | S→C | — | 角色、卷 ID、明文长度、条目数、主页路径、容器名 |
| 10 | List | C→S | `PathRequest{path}` | `ListResultDto{entries}` |
| 12 | Stat | C→S | `PathRequest{path}` | `StatResultDto{entry}` |
| 14 | Read | C→S | `PathRequest{path}` | `ReadResultDto{content}` |
| 16 | Write | C→S | `WriteRequest{path,content,create,overwrite}` | `SimpleResultDto` |
| 18 | Create | C→S | `CreateRequest{path,isDirectory,content?,overwrite}` | `SimpleResultDto` |
| 20 | Delete | C→S | `DeleteRequest{path,recursive}` | `SimpleResultDto` |
| 22 | Rename | C→S | `RenameRequest{path,newPath}` | `SimpleResultDto` |
| 24 | Save | C→S | 空 | `SaveResultDto{fileSize,plainLength,entryCount,message}` |
| 26 | Materialize | C→S | `PathRequest{path}` | `MaterializeResultDto{path,size,contentType}` |
| 28 | Ping | C→S | 空 | `Pong` |
| 30 | Shutdown | C→S | 空 | 关闭连接与宿主 |
| 40 | UiDescribe | C→S | 空 | `UiSpecResult` |
| 42 | UiSubmit | C→S | `UiSubmitRequest{windowId,buttonId,values}` | `UiSubmitResultDto` |
| 99 | Error | S→C | — | `ErrorDto{code,message}` |

`UiSpec` 使用语义化字段/按钮顺序，支持 `text`、`password`、`number`、`select`、`checkbox` 与 `readonly`。

错误码包括 `read_only`、`locked`、`not_found`、`exists`、`is_directory`、`too_large`、`denied`、`identity`、`state`、`token`、`proto`、`handshake`。

权限规则：

- 除 `Ping`、`Shutdown` 外，所有操作必须先成功 `Unlock`。
- 只读角色执行 Write/Create/Delete/Rename/Save 返回 `read_only`。ISO 容器未启用写入层时，即使使用写入密钥也会拒绝写操作。
- 只读角色仍可调用 List/Stat/Read/Materialize/Ping/Shutdown。
- 解锁失败不会改变当前角色。

## 6. 解锁语义

`UnlockRequest.Key` 只在加密帧中传输。宿主执行：

1. 对密钥进行 NFC 归一化，使用 PBKDF2-SHA256 派生 KEK。
2. 计算 `HMAC-SHA256(KEK, "ESO/1/verify/read")`、写入校验值；若设置 `FlagHasRecovery`，再计算恢复校验值。比较均为常量时间。
3. 命中只读校验值时用副本 A 解包 DEK 并赋予 Read 角色；命中写入校验值时用副本 B 解包 DEK 并赋予 Write 角色；命中恢复校验值时解包恢复槽并赋予 Recovery 角色。
4. 均不匹配时返回 `identity` 错误（“密钥不正确或权限不足”）。
5. 解密并挂载载荷到会话目录，返回 `UnlockResultDto`。

只读、写入、恢复密钥包裹的是**同一个** 32 字节 DEK；角色隔离由宿主与 Studio 在软件层执行，不是密码学隔离。

### 6.1 双模式界面

- **safe**：没有界面清单或清单声明 `safe`。客户端只显示固定密钥输入框，不显示宿主文案，这是默认模式。
- **host**：清单声明 `host` 且包含至少一个可写 `password` 字段。客户端按顺序渲染窗口，并将密钥与 `values` 一并在 `UnlockRequest` 中发送。首个窗口显示固定的 Studio 安全提示以及不可信的宿主提示；勾选确认前非取消按钮不可用。

宿主可执行文件以当前用户权限运行。打开不可信来源的容器时，宿主定义字段可能收集用户输入的任何内容。请只打开可信来源的容器。

### 6.2 虚拟目录密钥路径

WinFsp 虚拟目录是 Studio 进程内的第二条读取路径，不经过宿主协议：

- `EsoRandomAccessVolume.Open` 通过 `EsoCrypto.Unlock` 校验密钥并解包 DEK，按需解密分块。
- 只读与写入密钥都可以打开只读虚拟目录；写入相关回调返回 `MediaWriteProtected`。
- 最多缓存 64 个 4 MB 明文块；容器关闭时释放 DEK 与缓存。

## 7. 威胁模型

| 威胁 | 防护 |
| --- | --- |
| 本机端口扫描 | 随机端口 + 一次性 `pin` + TLS 证书固定 |
| 证书替换 | 客户端固定证书 SHA-256，不信任系统根证书 |
| 重放旧请求 | 严格序号 + GCM AAD 绑定帧头 |
| 冒充宿主 | 基于 ECDH 派生密钥的 `server-proof` HMAC |
| 请求/响应篡改 | AES-256-GCM 认证加密 |
| 长期密钥窃取 | 密钥不落盘；DEK 只存在于解锁后的进程内存 |
| 只读用户越权写入 | 宿主强制校验写入角色；只读密钥不能通过写入校验 |
| 保存失败损坏原文件 | 临时文件 + 原子替换 |

不在防护范围：拥有写入密钥的人可以导出完整卷；能读取进程内存的管理员可以捕获会话密钥；同机内核级恶意软件不在防护范围。ESO 是容器加密与进程间通信方案，不是 DRM。

## 8. 兼容性

- 协议版本固定为 `eso-sc/1`；`proto` 不匹配立即断开。
- 客户端与宿主版本字段仅用于诊断，不参与协议协商。
- 新增帧类型应使用未占用数值，未知类型应返回不支持错误。
## 9. EsoXtsDisk IOCTL 与授权协议

ESO2/ESO3 容器通过 EsoXtsDisk WDM 内核总线驱动挂载，不使用 PE 宿主协议。Studio 打开 `\\.\EsoXtsDisk` 并交换固定布局缓冲区：

| IOCTL | 用途 |
| --- | --- |
|  0x00226410 Protection Get | 查询保护级别、白名单数量、拒绝读写计数 |
|  0x0022E414 Protection Set | 为已附加槽位设置保护级别 |
|  0x0022E418 Policy Add | 添加进程策略条目（映像路径、访问掩码、可选只读标志） |
|  0x0022A41C Policy Clear | 清空策略列表 |
|  0x00226420 Auth Query | 获取下一个待处理授权请求 |
|  0x0022E424 Auth Respond | 提交指定请求 ID 的允许/拒绝决定 |

授权请求字段：设备路径、请求 ID、进程 ID、访问掩码、保护级别、标志、待处理数量、映像名。响应为 16 字节固定结构，含请求 ID 与决定。保护状态结构 40 字节，策略条目 528 字节，授权信息 552 字节。

驱动本身不弹窗。当 L1–L4 读保护拦截访问时，请求进入队列，Studio 的 AuthCoordinator 显示提示、应用白名单决策并写回响应。驱动运行期间关闭 Studio 主窗口时，后台授权宿主继续驻留托盘以应答挂起请求。

### 9.1 .esokey 密钥信封

- 信封内含 32 字节 DEK、key ID 与基于密码的保护，不包含容器数据。
- 导入时使用目标容器的 key check 校验解密后的 DEK（ValidateKey）。
- 二维码导出对信封编码；EsokeyQrDecoder 从二维码图片中提取。

### 9.2 无驱动导出路径

DriverlessExportWindow 使用 XtsBlockDevice.OpenReadOnly（ESO2）或 Eso3BlockDevice.OpenReadOnly（ESO3）在用户态直接解密扇区。该模式不启用内核驱动的保护级别、白名单与授权队列；导出的明文不再受容器保护。