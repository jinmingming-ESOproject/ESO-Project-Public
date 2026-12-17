# Licensing

**English** | [简体中文](#简体中文)

This repository uses a two-license layout. Each file's license is determined by the path that contains it.

## MIT License (default)

All files not listed under the GPL-3.0 section below are licensed under the **MIT License** (see `LICENSE`). This includes documentation, README files, build and install scripts, tools, tests, the WPF Studio user interface code, command-line entry points, payload helpers, and the UltraZip Studio GUI and CLI.

Copyright (c) 2026 ESO Project contributors.

## GNU General Public License v3.0

The following core container, protocol, driver, XTS, and packing/crypto/extraction modules are licensed under the **GNU General Public License version 3.0 only** (`GPL-3.0-only`; see `LICENSE-GPL-3.0`):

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

Copyright (C) 2026 ESO Project contributors.

All other files remain under the MIT License unless a file contains its own license header.

## Third-party components

This repository does not bundle third-party binaries. If you place `WinFsp`, `qemu-img`, or other third-party components into a package or `redist` directory, you are responsible for complying with their respective licenses and including their notices.

## What these licenses do and do not require

- **MIT** allows use, modification, distribution, sublicensing, and sale, including in closed-source products, provided the copyright and permission notice are retained.
- **GPL-3.0-only** is a strong copyleft license. Anyone distributing the covered code, or a modified or combined derivative work based on it, must license that work under GPL-3.0 as required by the license, provide the complete corresponding source code, and keep the license and copyright notices intact. Recipients may not be given further restrictions that limit their GPL rights.
- GPL-3.0 permits commercial use and charging fees, but recipients of distributed copies still receive the same GPL rights and access to the corresponding source code.
- GPL-3.0 does not include the network-use clause found in AGPL-3.0: running the software as a network service without conveying copies does not by itself trigger the source-disclosure obligation.
- The MIT-licensed portions remain permissive and are compatible with GPL-3.0. They may be combined with GPL-covered modules; when distributed as a combined work, the GPL-3.0 obligations apply to the covered modules and to the combined distribution as required by GPL-3.0.

## Relicensing and prior versions

There is no separate commercial license offered by these files. Anyone who wants different terms for the GPL-licensed paths would need permission from the copyright holder. The earlier repository commit that shipped `LICENSE-APACHE` granted Apache-2.0 terms to recipients of that version, and those grants remain in effect. Subsequent versions in this repository use GPL-3.0-only for the paths listed above.

---

## 简体中文

本仓库采用双许可证布局，每个文件的许可证由其所在路径决定。

### MIT 许可证（默认）

未列入下方 GPL-3.0 范围的所有文件均使用 **MIT License**（见 `LICENSE`），包括文档、README、构建与安装脚本、工具、测试、WPF Studio 界面代码、命令行入口、载荷辅助代码，以及 UltraZip Studio GUI 与 CLI。

Copyright (c) 2026 ESO Project contributors。

### GNU General Public License v3.0

以下核心容器、协议、驱动、XTS 及打包/加密/解压模块使用 **GNU General Public License version 3.0 only**（`GPL-3.0-only`，仅 GPL 3.0 版；见 `LICENSE-GPL-3.0`）：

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

Copyright (C) 2026 ESO Project contributors。

除非文件内有单独的许可证头，其余文件默认使用 MIT。

### 第三方组件

本仓库不内置第三方二进制。若你把 `WinFsp`、`qemu-img` 或其他第三方组件放入安装包或 `redist` 目录，需自行遵守其许可证并附带相应声明。

### 这些许可证要求与不要求什么

- **MIT** 允许使用、修改、分发、再许可与销售，包括闭源产品，条件是保留版权与许可声明。
- **GPL-3.0-only** 是强 copyleft 许可证。任何分发受覆盖代码、修改版本或基于其形成的组合作品的主体，都必须按许可证要求以 GPL-3.0 授权该作品、提供完整的对应源码，并保留许可证与版权声明；不得对接收者施加额外限制来缩减其 GPL 权利。
- GPL-3.0 允许商业使用与收费，但收到分发副本的接收者仍享有同样的 GPL 权利，并可获取对应源码。
- GPL-3.0 不包含 AGPL-3.0 的网络使用条款：仅以网络服务形式运行软件而不向用户交付副本，本身不会触发源码提供义务。
- MIT 许可的部分仍保持宽松许可，且与 GPL-3.0 兼容，可以与 GPL 覆盖的模块组合使用；作为组合作品分发时，按 GPL-3.0 的要求对受覆盖模块及组合分发整体适用 GPL-3.0 义务。

### 再许可与旧版本

当前文件不提供单独的商业许可。若需对 GPL 覆盖路径采用不同条款，需要取得版权所有者许可。此前发布过 `LICENSE-APACHE` 的仓库提交已向该版本的接收者授予 Apache-2.0 条款，这些授权继续有效；本仓库之后的版本对上述路径使用 GPL-3.0-only。