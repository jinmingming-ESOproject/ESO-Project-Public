# UltraZip — Extreme Compression (Entertainment Project)

**English** | [简体中文](README.zh-CN.md)

> **Branch:** `ultrazip` is branched from `main` (ESO 1.0) and keeps the standalone UltraZip project at the repository root.

UltraZip is a standalone entertainment project inspired by a classic internet joke: "lossless compression pushed to the limit — any file down to 1 KB, plus a dedicated extractor that happens to be the original file's size."

It is **not a compression format**. It does not reduce the total bytes stored. It reproduces the joke with real files:

- A `1 KB` ZIP key package (always exactly 1024 bytes).
- A `专用解压器.exe` ("dedicated extractor") whose PE tail carries the entire encrypted source file as an overlay.
- Total output size is slightly larger than the input. The "compression ratio" only counts the ZIP.

This project is independent of ESO. It has its own source tree, build outputs, documentation, and logs. It reuses only concepts from the classic `.eso` layout: a PE host prefix, an aligned reserved region, a payload header, encrypted records, and a footer locator.

> **⚠️ Notice — known issues:** This is an experimental entertainment project with known problems and limitations, not a real compression format. It does not reduce total storage, is unsuitable for important data or production use, and once the dedicated extractor exceeds the 4 GiB PE limit Windows may reject it as "not a valid Win32 application" (the CLI/Studio can still extract the file from the overlay). Use at your own risk.

## Meme reference

<img src="docs/memes/ultrazip-1kb-chat.webp" alt="UltraZip meme reference: a 1 KB ZIP and a 4.86 GB dedicated extractor" width="420">

## Repository layout

```text
src/
├─ UltraZip.Core/      format, crypto, packer, extractor, key package
├─ UltraZip.Stub/      C# 5 / .NET Framework 4.8 extractor stub source
├─ UltraZip.Cli/       uzip command-line tool
└─ UltraZip.Studio/    WPF desktop GUI
docs/
├─ en/format.md
└─ zh/format.md
tools/                 build, UI e2e and screenshot scripts
README.zh-CN.md
```

## How it works

1. `pack` reads the source file and a compiled extractor template (`专用解压器.exe`).
2. The extractor PE is copied, zero-padded to a 64 KiB boundary after the last PE section, then a 320-byte payload header, encrypted chunk records, and a 32-byte footer are appended.
3. The source is split into 1 MiB chunks; each chunk is encrypted with AES-256-CBC and authenticated with HMAC-SHA256 using keys derived from a random DEK.
4. A random 32-byte master key wraps the DEK using PBKDF2-SHA256 (120,000 iterations) and AES-256-CBC + HMAC.
5. A 1 KiB ZIP (`key.json` + `说明.txt` + ZIP comment padding) stores the master key, wrapped DEK, key ID, original name and size, and SHA-256.
6. Running the extractor finds the footer in its own executable, reads the key package next to it (or asks for the key), decrypts chunk by chunk, verifies SHA-256, and writes the original file.

Because the whole payload lives inside the executable overlay, Windows returns "not a valid Win32 application" once the extractor exceeds the 4 GiB executable size limit. The CLI `unpack` and Studio "verify/extract" can still restore the file from the overlay.

## Build

Requirements: Windows 10/11 x64, .NET SDK 9, .NET Framework 4.8 `csc.exe` (included with Windows).

```powershell
powershell -ExecutionPolicy Bypass -File tools\build.ps1
```

Outputs:

- `build\stub\专用解压器.exe` — extractor template
- `build\cli\uzip.exe` — command-line tool
- `build\studio\UltraZip.Studio.exe` — single-file self-contained WPF Studio (about 126 MB)

## CLI

```text
uzip pack   <source> --out <dir> [--stub <专用解压器模板.exe>]
uzip info   <密钥包.zip>
uzip unpack <密钥包.zip> [--exe <专用解压器.exe>] [--out <输出文件>] [--key <64位hex>]
uzip verify <专用解压器.exe>
uzip selftest <source>
```

`selftest` packs, unpacks, compares SHA-256, and checks that a wrong key fails.

## Studio GUI

UltraZip Studio is a WPF application following the visual style of ESO Studio:

- Pick a source file, choose an output folder, generate `毕业视频.zip` (1 KiB) and `专用解压器.exe`.
- Display the claimed ratio and the honest overhead side by side.
- Verify or extract from a key package plus its matching extractor.
- Progress and log panel during packing and extraction.

## Validation

| Item | Value |
| --- | --- |
| Hypervisor | VMware Workstation 17.5.1 |
| Virtual hardware version | 21 |
| Guest OS | Windows 10 x64 |
| Framework | `net9.0` / `net9.0-windows`, extractor stub compiled with .NET Framework 4.8 `csc.exe` |
| SDK used for reproduction | .NET SDK 10.0.101 |

Verified in the test VM:

- Stub, CLI, and Studio release builds succeed.
- `uzip selftest` round-trips a sample file: SHA-256 matches, wrong key fails.
- Pack → unpack → SHA-256 comparison on a 4.86 GB sample passed in the project's test VM; the generated extractor exceeds 4 GiB and is not directly runnable as an EXE, while key-package/overlay extraction still restores the sample.

## Security and honesty notes

- This is a joke project. It does **not** compress anything, does **not** save space, and does **not** provide meaningful confidentiality: the key package contains the master key in plaintext in `key.json` by design so the extractor can open it automatically.
- Do not use UltraZip for backups, sensitive data, or anything you need to keep secret.
- Do not name the extractor `专用解压器.exe` if you redistribute it as a real tool; it is intentionally part of the meme.
- Files larger than 4 GiB produce an extractor that Windows cannot start directly. Use the CLI or Studio for extraction in that case.

## License

Documentation, build scripts, UI, CLI, and tests are licensed under the repository's default **MIT** license (`LICENSE`). Core packing/crypto/extractor code under `src/UltraZip.Core/**` and `src/UltraZip.Stub/**` is licensed under **GPL-3.0-only** (`LICENSE-GPL-3.0`). See `LICENSING.md` for the exact path scope.