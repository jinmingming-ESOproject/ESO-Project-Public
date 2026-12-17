# UltraZip/1 格式

[English](../en/format.md) | **简体中文**

UltraZip/1 模仿经典 `.eso` 容器布局：PE 可执行前缀加尾部追加的加密 overlay。所有整数均为小端。

## 1. 解压器可执行文件（`专用解压器.exe`）

```text
+----------------------------------+ 0
| PE 映像（模板可执行文件）        |
+----------------------------------+ imageEnd = 最后节/证书表末尾
| 零填充到 64 KiB 边界            |
+----------------------------------+ payloadOffset（0x10000 的倍数）
| 320 字节载荷头                   |
+----------------------------------+ dataOffset = payloadOffset + 320
| 加密分块记录 ...                 |
+----------------------------------+ dataEnd
| 32 字节尾部定位器                |
+----------------------------------+ EOF
```

`PeImage.GetImageEnd` 解析 DOS/PE 头、节表与证书表得到真实 PE 映像末尾；载荷从其后下一个 64 KiB 边界开始，不会落进任何被映射的节。

### 1.1 载荷头（320 字节）

| 偏移 | 长度 | 字段 |
| --- | --- | --- |
| 0 | 8 | 魔数 `UZIPHDR1` |
| 8 | 4 | 版本 = 1 |
| 12 | 4 | HeaderSize = 320 |
| 16 | 4 | ChunkSize（默认 1 MiB） |
| 20 | 8 | PlainLength |
| 28 | 8 | ChunkCount = ceil(PlainLength / ChunkSize) |
| 36 | 8 | DataOffset（文件绝对偏移） |
| 44 | 8 | CreatedTicks（源文件修改时间 UTC ticks） |
| 52 | 32 | 原始明文 SHA-256 |
| 84 | 16 | KeyId = HMAC-SHA256(DEK, "UZIP/1/keyid") 前 16 字节 |
| 100 | 4 | 原始文件名 UTF-8 字节数（最大 128） |
| 104 | 4 | Flags（保留） |
| 108 | 4 | 加密算法 = 1（AES-256-CBC + HMAC-SHA256） |
| 112 | 128 | 原始文件名 UTF-8，零填充 |
| 240 | 80 | 保留零字节 |

### 1.2 分块记录

每个分块记录：

| 偏移 | 长度 | 字段 |
| --- | --- | --- |
| 0 | 4 | 密文长度（PKCS7 填充，16 的倍数） |
| 4 | 4 | 本块明文长度 |
| 8 | 16 | 随机 IV |
| 24 | N | AES-256-CBC 密文 |
| 24+N | 32 | HMAC-SHA256 |

HMAC 采用 encrypt-then-MAC，覆盖 `"UZIPCHNK" || index || plainLen || cipherLen || IV || ciphertext`。

由 32 字节 DEK 派生的子密钥：

```text
encKey = HMAC-SHA256(DEK, "UZIP/1/data/enc")
macKey = HMAC-SHA256(DEK, "UZIP/1/data/mac")
```

### 1.3 尾部定位器（32 字节）

| 偏移 | 长度 | 字段 |
| --- | --- | --- |
| 0 | 8 | 魔数 `UZIPFTR1` |
| 8 | 8 | PayloadOffset |
| 16 | 8 | PayloadLength（从载荷头起点到最后一个分块记录末尾） |
| 24 | 8 | 保留零字节 |

## 2. 密钥包（`*.zip`，恒为 1024 字节）

ZIP 内包含：

- `key.json`：格式 `UltraZip-Key/1`，原始文件名与大小、SHA-256、分块大小、`keyid`、明文主密钥、salt、KEK 校验值、Base64 包裹的 DEK。
- `说明.txt`：一句梗说明，提示真正的数据在 `专用解压器.exe` 中。

通过填充 ZIP 注释使最终文件恰好 1024 字节。密钥包按设计明文保存主密钥；包裹 DEK 只防随手查看，不构成有意义的保密边界。

## 3. 密钥层级

```text
masterKey（32 字节随机数，存于密钥包）
  └─ KEK = PBKDF2-HMAC-SHA256(masterKey, salt, 120000, 32)
       ├─ check = HMAC-SHA256(KEK, "UZIP/1/verify")
       └─ wrap encKey/macKey = HMAC(KEK, "UZIP/1/wrap/enc|mac")
            └─ DEK（32 字节随机数），使用 AES-256-CBC + HMAC-SHA256 加密
                 ├─ keyId = HMAC(DEK, "UZIP/1/keyid") 前 16 字节
                 └─ 数据分块 encKey/macKey
```

## 4. 解压校验顺序

1. 读取末 32 字节，要求 `UZIPFTR1`、载荷偏移按 64 KiB 对齐、偏移不早于 PE 映像末尾，且 `payloadOffset + payloadLength + 32 == fileLength`。
2. 读取并校验 320 字节载荷头（`UZIPHDR1`、版本 1、分块大小、分块数）。
3. 在解压器同目录寻找匹配密钥包（或接受 `--key`/显式 ZIP），比较 `keyId`、大小与 SHA-256 元数据。
4. 解包 DEK，常量时间校验 KEK check。
5. 逐块解密、校验 HMAC、更新增量 SHA-256，将明文写入临时文件。
6. 校验最终 SHA-256 与头部一致后替换输出路径。

任意一项不匹配都会中止，不产生有效输出文件。

## 5. 体积特征

- ZIP：恒为 1024 字节。
- 解压器：`payloadOffset + 320 + sum(56 + ciphertextLen) + 32`。
- 每 1 MiB 分块额外开销为 56 + 16（PKCS7 填充）字节，另加对齐填充。
- 没有任何压缩步骤，总输出大于源文件。
- 解压器超过 4 GiB 时 Windows 无法将其作为可执行文件加载；CLI/Studio 直接读取 overlay，仍可解压。