# ESO Project

**English** | [简体中文](README.zh-CN.md)

ESO is a Windows research project for self-contained encrypted disk containers and a companion set of tools. A container combines an executable host, an encrypted payload, and a footer that locates the payload. The repository contains two source editions of the ESO container system and an independent entertainment project inspired by the container layout.

## Repository layout

| Directory | Description |
| --- | --- |
| `ESO-1.0/` | **Classic `.eso` 1.0 (version 1.0.0).** The classic container path after removing ESOX container features: executable host + 64 KB reserved area + 320-byte payload header + AES-256-GCM chunks + 32-byte footer, with ISO/VHD/VHDX payloads, CLI, WPF Studio client, tests, and the historical `EsoDisk` driver sources. |
| `ESO-2.0/` | **Optimized 2.0 (version 2.0.1).** The unified edition, including the classic `.eso` path plus ESOX raw-disk containers (`.eso2`, `.eso3`, `.esox`, `.esokey`), `EsoXtsDisk` driver integration and management, read-protection authorization, persistent mounts, driverless read-only export, and the large-container host-prefix optimization. |
| `UltraZip/` | **UltraZip (entertainment project).** A joke-inspired compression-format demo that emits a 1 KB key package `.zip` and a self-decrypting `专用解压器.exe` host. It is not real lossless compression; see its README for details. |

Each directory has its own README and bilingual documentation under `docs/en/` and `docs/zh/`.

## Version boundary

- **ESO 1.0** covers the classic `.eso` container features that remain after removing the ESOX container implementation.
- **ESO 2.0** adds ESOX: ESO2/ESO3 raw XTS disks, `.esokey` key envelopes, the `EsoXtsDisk` driver client and management flow, protection authorization, persistent mounts, driverless export, and the host-prefix startup optimization for large containers.
- The 1.0 tree is derived from the 2.0.1 source by removing ESOX-specific modules and entry points; it is not a recovered historical commit.

## Scope

The repository contains source code, project files, documentation, and build scripts. It does not include compiled binaries, installers, redistributed third-party binaries, large sample containers, or machine-specific logs and configuration.

## Build requirements

- Windows 10/11 x64
- .NET SDK 9
- WinFsp 2.x for the virtual-folder feature (optional for building)
- Visual Studio 2022 with the Windows Driver Kit for the historical kernel-driver projects (optional)

## Validation

Validation environment: **VMware Workstation 17.5.1** (virtual hardware version **21**), guest **Windows 10 x64**.

- ESO 1.0: Studio release build completed with 0 warnings and 0 errors; `ESO-1.0/tests/Eso.Tests` passed **18/18** tests.
- ESO 2.0: `ESO-2.0/tests/Eso.Tests` passed **18/18** tests; `ESO-2.0/tests/Eso.Studio.Tests` passed **26/26** tests with `ESO_QEMU_IMG` configured for the QCOW2 conversion check. Detailed notes are in `ESO-2.0/docs/en/validation.md`.
- See each edition's validation document for the scope and limitations of the checks.

## License

- General project content, documentation, user interfaces, tools, and tests: **MIT** (see `LICENSE`).
- Core self-developed container encryption/integration algorithms and related protocol/driver modules: **Apache License 2.0** (see `LICENSE-APACHE`).
- See `LICENSING.md` for path-by-path scope and third-party notice notes.

## Safety notice

ESO is a learning and research project for custom encrypted containers. The ESO2/ESO3 kernel driver is an unsigned test driver; enabling test signing or loading unsigned kernel drivers can cause a blue screen or boot failure. Use it only in a recoverable test machine or virtual machine. UltraZip's 1 KB `.zip` stores only key material and integrity metadata; the encrypted data is carried by the `专用解压器.exe` payload, so it is not a real compression algorithm.