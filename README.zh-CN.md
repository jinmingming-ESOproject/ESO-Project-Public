# UltraZip 极限压缩（娱乐项目）

[English](README.md) | **简体中文**

> **分支：** `ultrazip` 从 `main`（ESO 1.0）分出，并将独立的 UltraZip 项目放在仓库根目录。

UltraZip 是一个独立娱乐项目，灵感来自经典网络段子：“无损压缩做到极限，多大文件都能压到 1 KB，再配一个恰好和原文件一样大的专用解压器。”

它**不是压缩格式**，不会减少总存储字节，而是用真实文件复刻这个梗：

- 一个 `1 KB` 的 ZIP 密钥包（恒为 1024 字节）。
- 一个 `专用解压器.exe`，其 PE 尾部以 overlay 形式携带完整加密源文件。
- 总输出体积略大于输入。“压缩率”只统计 ZIP 那部分。

本项目独立于 ESO，拥有自己的源码树、构建产物、文档与日志；只在概念上沿用经典 `.eso` 布局：PE 宿主前缀、对齐预留区、载荷头、加密分块记录与尾部定位器。

> **⚠️ 注意：存在问题：** 本项目是实验性娱乐项目，存在已知问题和限制，并非真正的压缩格式；不会减少总存储体积，不适合重要数据或生产用途。当专用解压器超过 4 GiB 的 PE 大小限制后，Windows 可能将其判定为“不是有效的 Win32 应用程序”（仍可用 CLI/Studio 从 overlay 解出文件）。使用风险自负。

## 梗图引用

<img src="docs/memes/ultrazip-1kb-chat.webp" alt="UltraZip 梗图引用：1 KB 压缩包与 4.86 GB 专用解压器" width="420">

## 仓库结构

```text
src/
├─ UltraZip.Core/      格式、加密、打包、解压、密钥包
├─ UltraZip.Stub/      C# 5 / .NET Framework 4.8 解压器源码
├─ UltraZip.Cli/       uzip 命令行工具
└─ UltraZip.Studio/    WPF 桌面 GUI
docs/
├─ en/format.md
└─ zh/format.md
tools/                 构建、UI 端到端与截图脚本
README.zh-CN.md
```

## 工作原理

1. `pack` 读取源文件与已编译的解压器模板 `专用解压器.exe`。
2. 复制解压器 PE，在最后一个节末尾之后零填充到 64 KiB 对齐，再追加 320 字节载荷头、加密分块记录与 32 字节尾部定位器。
3. 源文件按 1 MiB 分块；每块使用由随机 DEK 派生的子密钥做 AES-256-CBC 加密与 HMAC-SHA256 认证。
4. 随机 32 字节主密钥使用 PBKDF2-SHA256（120000 次迭代）派生 KEK，再用 AES-256-CBC + HMAC 包裹 DEK。
5. 1 KiB ZIP（`key.json` + `说明.txt` + ZIP 注释填充）保存主密钥、包裹后的 DEK、key ID、原始文件名与大小、SHA-256。
6. 运行解压器时会在自身可执行文件中寻找尾部定位器，读取旁边的密钥包（或要求输入密钥），逐块解密、校验 SHA-256 并写出原文件。

由于完整载荷放在可执行文件 overlay 中，解压器一旦超过 4 GiB 的 EXE 体积上限，双击会被 Windows 报“不是有效的 Win32 应用程序”。此时仍可用 CLI `unpack` 或 Studio 的“验证解压”从 overlay 还原文件。

## 构建

环境：Windows 10/11 x64、.NET SDK 9、.NET Framework 4.8 自带的 `csc.exe`。

```powershell
powershell -ExecutionPolicy Bypass -File tools\build.ps1
```

输出：

- `build\stub\专用解压器.exe`：解压器模板
- `build\cli\uzip.exe`：命令行工具
- `build\studio\UltraZip.Studio.exe`：单文件自包含 WPF Studio（约 126 MB）

## 命令行

```text
uzip pack   <源文件> --out <目录> [--stub <专用解压器模板.exe>]
uzip info   <密钥包.zip>
uzip unpack <密钥包.zip> [--exe <专用解压器.exe>] [--out <输出文件>] [--key <64位hex>]
uzip verify <专用解压器.exe>
uzip selftest <源文件>   （打包 → 解压 → SHA-256 对比 → 错误密钥必须失败）
```

## Studio 界面

UltraZip Studio 是沿用 ESO Studio 视觉风格的 WPF 应用：

- 选择源文件和输出目录，生成 `毕业视频.zip`（1 KiB）与 `专用解压器.exe`。
- 同时显示“对外口径压缩率”和“诚实口径净增字节”。
- 使用密钥包与配对解压器验证或解压。
- 打包与解压过程显示进度和日志。

## 验收

| 项目 | 值 |
| --- | --- |
| 虚拟机软件 | VMware Workstation 17.5.1 |
| 虚拟硬件版本 | 21 |
| 客户机系统 | Windows 10 x64 |
| 框架 | `net9.0` / `net9.0-windows`，解压器模板由 .NET Framework 4.8 `csc.exe` 编译 |
| 复现构建使用的 SDK | .NET SDK 10.0.101 |

测试虚拟机中的验证：

- 解压器模板、CLI 与 Studio Release 构建成功。
- `uzip selftest` 对样例文件完成往返：SHA-256 一致，错误密钥失败。
- 4.86 GB 样例的打包 → 解压 → SHA-256 对比在测试虚拟机通过；生成的解压器超过 4 GiB，无法直接作为程序启动，但密钥包/overlay 解压仍能还原样例。

## 安全与诚实说明

- 这是娱乐项目：**不压缩**、不节省空间、也不提供有意义的机密性。密钥包按设计在 `key.json` 中明文包含主密钥，以便解压器自动打开。
- 不要将 UltraZip 用于备份、敏感数据或任何需要保密的内容。
- 该“专用解压器”是梗的一部分，不应作为真实工具再分发。
- 超过 4 GiB 的源文件生成的解压器无法被 Windows 直接启动，请使用 CLI 或 Studio 解压。

## 许可证

文档、构建脚本、界面、CLI 与测试使用仓库默认的 **MIT** 许可证（见 `LICENSE`）；`src/UltraZip.Core/**` 与 `src/UltraZip.Stub/**` 中的核心打包/加密/解压代码使用 **GPL-3.0-only**（见 `LICENSE-GPL-3.0`）。具体路径范围见 `LICENSING.md`。