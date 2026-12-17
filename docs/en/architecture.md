# EsoDisk Architecture — Frozen Initial WDK Driver

This document describes the frozen initial WDK driver `EsoDisk` on the `wdk-driver` branch. The branch is branched from `v2` (ESO 2.0), which is branched from `main` (ESO 1.0). ESO 2.0's maintained driver is `EsoXtsDisk`, documented on the public documentation-only `v2-driver` branch; this branch is a historical reference only.

> **⚠️ Legacy driver / security warning:** This old WDK `EsoDisk` driver line has serious security risks and known problems: it is an incomplete plaintext passthrough prototype with no encryption/decryption, relies on local test signing instead of Microsoft signing, and can cause a blue screen or boot failure if misconfigured. **Do not install it on production machines; use it only in a recoverable test VM.**

## 1. Status and freeze policy

- **Frozen (not deprecated).** This branch is a fixed snapshot; no feature work, bug fixes, or compatibility updates are accepted while it is frozen.
- **No container access role.** Neither ESO 1.0 nor ESO 2.0 uses `EsoDisk` for normal container access. Classic `.eso` containers are read in user mode or through the copied host executable; ESO 2.0 raw containers use `EsoXtsDisk` (documented on the public documentation-only `v2-driver` branch).
- **No encryption.** `EsoDisk` is a plaintext filter/passthrough skeleton, not an XTS or AES implementation.

## 2. Device objects and I/O path

| Object | Role |
| --- | --- |
| Control device `\Device\EsoDiskCtl` (`\\.\EsoDiskCtl` from user mode) | Receives attach/detach/query IOCTLs |
| Filter device objects | Attach above a target volume device and observe its I/O |
| Target volume | Opened by path supplied in `ESO_ATTACH_REQUEST` |

On attach, the driver opens the target volume device, creates a filter device, attaches it to the target stack, and records the attachment state in the control device extension. Read and write IRPs passing through the filter are counted (counts and byte totals) and forwarded to the lower device. When the attach flags include `ESO_ATTACH_FLAG_READ_ONLY` (`0x1`), write IRPs complete with `STATUS_ACCESS_DENIED`. No data is transformed.

`IRP_MJ_DEVICE_CONTROL` on the control device handles three commands:

| IOCTL | Value | Purpose |
| --- | --- | --- |
| `IOCTL_ESO_ATTACH` | `0x0007E000` | Attach the filter to the volume path in `ESO_ATTACH_REQUEST` |
| `IOCTL_ESO_DETACH` | `0x0007E004` | Detach the filter and clear attachment state |
| `IOCTL_ESO_QUERY` | `0x00076008` | Return the `ESO_STATUS` structure (state, counters, last status, path) |

## 3. Installation model

- `build-driver.ps1` uses MSBuild with `PlatformToolset=WindowsKernelModeDriver10.0` and `WindowsTargetPlatformVersion=10.0.26100.0`, then runs `inf2cat` and `signtool` with a locally created test certificate. Outputs go to `out\` and `dist\` (both ignored by git).
- `install-driver.ps1` imports the test certificate into `LocalMachine\Root` and `LocalMachine\TrustedPublisher`, copies the signed `EsoDisk.sys` to `System32\drivers`, and registers a boot-start kernel service `EsoDisk`. The INF is a non-PnP legacy service INF.
- Test signing must be enabled and Secure Boot disabled. Use only a disposable test VM; a bad boot-start driver can cause a blue screen or boot failure.

The branch-root layout means helper paths resolve inside this branch (`.tmp\driver-signing`, `out\`, `dist\`) rather than the parent repository.

## 4. Freeze and validation

- **Validation environment (original frozen baseline):** VMware Workstation 17.5.1 (virtual hardware version 21), guest Windows 10 x64.
- This frozen branch is not rebuilt or revalidated in the current pass. The original build chain requires Visual Studio 2022 and WDK 10.0.26100.x; runtime checks are manual test-signing VM checks only.
- There is no automated CI for driver runtime behavior.

## 5. License

`EsoDisk/**`, `build-driver.ps1`, and `install-driver.ps1` are licensed under GPL-3.0-only. Documentation under `docs/**` and the README files are MIT. See [LICENSING.md](../../LICENSING.md).