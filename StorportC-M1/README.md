# ESO XTS Storport M1 — Frozen Public Baseline

**English** | [简体中文](README.zh-CN.md)

This directory contains the frozen M1 source snapshot of the New Path Storport miniport, version **0.2.3.13**. It is a proof-of-concept baseline for the New Path storage line and is separate from the `EsoXtsDisk` WDM bus driver documented in the repository root.

The driver source, project files, and build script under this directory are licensed under **GPL-3.0-only** (full text: [LICENSE-GPL-3.0](../LICENSE-GPL-3.0)). This README is licensed under the MIT License.

## Snapshot summary

- **Version:** 0.2.3.13 (INF `DriverVer` 12/04/2026, 0.2.3.13)
- **Driver type:** Storport virtual miniport (`VirtualDevice = TRUE`)
- **Source files:** `EsoXtsStorM1/EsoXtsStorM1.c`, `EsoXtsStorM1/EsoXtsStorM1.h`, `EsoXtsStorM1/EsoXtsStorM1.inf`, `EsoXtsStorM1/EsoXtsStorM1.vcxproj`, and `build-m1.ps1`
- **Archived contents:** source, INF, Visual Studio project, and build script only. No compiled binaries, certificates, signing passwords, or build outputs are committed.

## Capabilities

| Area | M1 behavior |
| --- | --- |
| Driver model | Single-file Storport virtual miniport, root-enumerated device `Root\EsoXtsStorM1`. |
| Storage | One LUN; 16 MiB RAM disk (32,768 × 512-byte sectors) allocated from nonpaged pool; direct memory copy; no backing file. |
| Sector format | 512-byte logical sectors (512e); `AlignmentMask = 0`. |
| SCSI commands | TEST UNIT READY, INQUIRY, READ CAPACITY (10/16), MODE SENSE (6/10), REQUEST SENSE, REPORT LUNS (`0xA0`), READ (6/10/16), WRITE (6/10/16), WRITE SAME (10/16), UNMAP, SYNCHRONIZE CACHE, and FLUSH. |
| Control plane | Diagnostic `SRB_IO_CONTROL` only: `ControlCode = 1` (`ESO_DIAG_CONTROL_GET`) returns `ESO_DIAG_DUMP` (a 16-entry ring plus sequence number). There is no ATTACH/DETACH command and no separate control device. |
| Execution model | SRBs are processed inline in `HwStorStartIo` and completed immediately with `RequestComplete`. No passive worker thread is compiled; the legacy worker code is disabled under `#if 0`. |
| Encryption / containers | None. M1 does not implement AES-XTS, does not attach `.eso` / `.eso2` / `.eso3` containers, has no file backend, no multi-LUN support, and no power-loss or crash-consistency guarantee. |
| Release status | Proof-of-concept baseline for the New Path line; it is not part of any release. |

## Validation baseline

In a test-signing Windows x64 test VM on 2026-12-05, the 32,130 / 32,768 / 40,000-sector geometries passed `Initialize-Disk` and `convert mbr`.

Not implemented or not validated in M1: XTS encryption, container binding, file-backed storage, multiple LUNs, authorization/read-protection policy, production signing, and crash/power-loss consistency.

## File inventory and SHA-256

| File | Bytes | SHA-256 |
| --- | ---: | --- |
| `EsoXtsStorM1/EsoXtsStorM1.c` | 53,089 | `AD7AB4EE66D464BD2BB2D7954B65AAD6ADDF38DFBA4BDA51760E0948B9CE939D` |
| `EsoXtsStorM1/EsoXtsStorM1.h` | 3,502 | `57864E5DFBE167A79D3B58020FF9953BFA6158454057A38A52071BA0D4540619` |
| `EsoXtsStorM1/EsoXtsStorM1.inf` | 1,504 | `E899BE8A5C304808CF1B12B4503B0D996F7AA3859FED924EE092CF8AAAAA22BE` |
| `EsoXtsStorM1/EsoXtsStorM1.vcxproj` | 6,010 | `6CD5C5BAB040D2DD7D5D77F1C1E330C5E9AE493105A3A0124AD8940DC99453A1` |
| `build-m1.ps1` | 6,629 | `FABAF1BC8AAF25D013F9FB77A70556D64939A3BF03863CFF3972FD12637B92C1` |

## Build notes

- The build requires Windows x64, Visual Studio 2022, and WDK 10.0.26100.x.
- `build-m1.ps1` is the public build helper. It locates MSBuild via `vswhere.exe` and WDK tools via `WindowsSdkDir` or the installed WDK registry root, and also accepts explicit `-MsBuildPath`, `-Inf2CatPath`, and `-SignToolPath` values.
- Signing is opt-in with `-Sign`; supply your own `-PfxPath` and `-PfxPasswordFile`. No certificate, password, or prebuilt `.sys` / `.cat` file is included in this repository.
- Debug switches `ESO_M1_TRACE` and `ESO_M1_PROBE` default to `0`. Enabling `ESO_M1_TRACE` compiles diagnostic file writes to `\\??\\C:\ESO-M1-*.txt`; keep it disabled, especially on PnP start paths, unless debugging in an isolated lab VM.

## Security boundaries

- M1 is an experimental proof-of-concept for isolated test VMs with test signing enabled. It has no production signature and is not production-ready.
- The RAM disk is volatile and loses all data on unload or reboot.
- There is no authentication, access protection, or encryption layer. The diagnostic `SRB_IO_CONTROL` path is not a production management interface.
- This directory is a frozen M1 snapshot. Later New Path milestones (M2–M6) are separate work and are not included here.