# Licensing

**English** | [简体中文](#简体中文)

This repository uses a two-license layout. Each file's license is determined by the path that contains it.

## MIT License (default)

All files not listed under the Apache section below are licensed under the **MIT License** (see `LICENSE`). This includes documentation, README files, build and install scripts, tools, tests, the WPF Studio user interface code, command-line entry points, payload helpers, and the UltraZip Studio GUI and CLI.

Copyright (c) 2026 ESO Project contributors.

## Apache License 2.0

The following core container, protocol, driver, XTS, and packing/crypto/extraction modules are licensed under the **Apache License, Version 2.0** (see `LICENSE-APACHE`):

| Path | Scope |
| --- | --- |
| `ESO-1.0/src/Eso.Core/**` | Classic ESO format, key derivation, AES-GCM chunk encryption, container reader/writer, VFS index |
| `ESO-1.0/src/Eso.Protocol/**` | Host/client handshake and encrypted frames |
| `ESO-1.0/driver/**` | Historical kernel driver source |
| `ESO-2.0/src/Eso.Core/**` | Classic ESO format, key derivation, AES-GCM chunk encryption, container reader/writer, VFS index |
| `ESO-2.0/src/Eso.Protocol/**` | Host/client handshake and encrypted frames |
| `ESO-2.0/src/Eso.Studio/Xts/**` | ESO2/ESO3 raw XTS formats, AES-XTS block devices, key derivation, `.esokey` envelope and QR decoding |
| `ESO-2.0/driver/**` | Driver integration scripts and historical kernel driver source |
| `UltraZip/src/UltraZip.Core/**` | UltraZip format, crypto, packer, extractor, key package |
| `UltraZip/src/UltraZip.Stub/**` | UltraZip extractor stub source |

All other files remain under the MIT License unless a file contains its own license header.

## Third-party components

This repository does not bundle third-party binaries. If you place `WinFsp`, `qemu-img`, or other third-party components into a package or `redist` directory, you are responsible for complying with their respective licenses and including their notices.

## What these licenses do and do not require

- **MIT** allows use, modification, distribution, sublicensing, and sale, including in closed-source products, provided the copyright and permission notice are retained.
- **Apache License 2.0** allows use, modification, and distribution, including in closed-source products, provided the license, attribution/notice requirements, and change notices are respected.
- **Neither license requires derivative works to be open sourced.** Both are permissive licenses. They do not prevent a third party from using the covered code in a closed-source product.
- If the project owner wishes to require that modifications or derivative distributions be released as open source, a copyleft license such as GPL-3.0 or AGPL-3.0 — or a separate written license agreement — would be needed. That policy change is not implemented by the current MIT/Apache files and would require updating the affected paths.

## Relicensing and commercial use

There is no separate commercial license offered by these files. Anyone who wants different terms for the Apache-licensed paths would need to obtain permission from the copyright holder; the Apache-2.0 grant to the current code remains in effect for recipients who already received it.

---

## 简体中文

本仓库采用双许可证布局，每个文件的许可证由其所在路径决定。

### MIT 许可证（默认）

未列入下方 Apache 范围的所有文件均使用 **MIT License**（见 `LICENSE`），包括文档、README、构建与安装脚本、工具、测试、WPF Studio 界面代码、命令行入口、载荷辅助代码，以及 UltraZip Studio GUI 与 CLI。

Copyright (c) 2026 ESO Project contributors。

### Apache License 2.0

以下核心容器、协议、驱动、XTS 及打包/加密/解压模块使用 **Apache License, Version 2.0**（见 `LICENSE-APACHE`）：

| 路径 | 范围 |
| --- | --- |
| `ESO-1.0/src/Eso.Core/**` | 经典 ESO 格式、密钥派生、AES-GCM 分块加密、容器读写、VFS 索引 |
| `ESO-1.0/src/Eso.Protocol/**` | 宿主/客户端握手与加密帧 |
| `ESO-1.0/driver/**` | 历史内核驱动源码 |
| `ESO-2.0/src/Eso.Core/**` | 经典 ESO 格式、密钥派生、AES-GCM 分块加密、容器读写、VFS 索引 |
| `ESO-2.0/src/Eso.Protocol/**` | 宿主/客户端握手与加密帧 |
| `ESO-2.0/src/Eso.Studio/Xts/**` | ESO2/ESO3 裸 XTS 格式、AES-XTS 块设备、密钥派生、`.esokey` 信封与二维码解码 |
| `ESO-2.0/driver/**` | 驱动接入脚本与历史内核驱动源码 |
| `UltraZip/src/UltraZip.Core/**` | UltraZip 格式、加密、打包、解压、密钥包 |
| `UltraZip/src/UltraZip.Stub/**` | UltraZip 解压器模板源码 |

除非文件内有单独的许可证头，其余文件默认使用 MIT。

### 第三方组件

本仓库不内置第三方二进制。若你把 `WinFsp`、`qemu-img` 或其他第三方组件放入安装包或 `redist` 目录，需自行遵守其许可证并附带相应声明。

### 这些许可证要求与不要求什么

- **MIT** 允许使用、修改、分发、再许可与销售，包括闭源产品，条件是保留版权与许可声明。
- **Apache License 2.0** 允许使用、修改与分发，包括闭源产品，条件是遵守许可证、署名/声明及变更标注要求。
- **两者都不要求衍生作品开源。** 两者都是宽松许可证，不能阻止第三方把受覆盖代码用于闭源产品。
- 如果项目所有者希望强制修改或衍生分发开源，需要改用 GPL-3.0、AGPL-3.0 等 copyleft 许可证，或另订书面许可协议。当前 MIT/Apache 文件并未实现这一政策；若要调整需同步更新对应路径。

### 再许可与商业使用

当前文件不提供单独的商业许可。若需对 Apache 路径采用不同条款，需要取得版权所有者许可；对于已收到代码的接收者，Apache-2.0 授权继续有效。