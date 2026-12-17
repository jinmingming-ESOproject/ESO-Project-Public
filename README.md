# EsoDisk — Frozen Initial WDK Driver (Historical Reference)

**English** | [简体中文](README.zh-CN.md)

> **Frozen (not deprecated).** `EsoDisk` is the initial WDK kernel driver from the early ESO work. This branch is a frozen snapshot: no feature work or compatibility fixes are made, but the driver is not deprecated. It is kept as a reference snapshot and is not used by ESO 1.0 or ESO 2.0 for normal container access.

> **⚠️ Legacy driver / security warning:** This old WDK `EsoDisk` driver line has serious security risks and known problems: it is an incomplete plaintext passthrough prototype with no encryption/decryption, relies on local test signing instead of Microsoft signing, and can cause a blue screen or boot failure if misconfigured. **Do not install it on production machines; use it only in a recoverable test VM.**

**Branch lineage**

```text
main (ESO 1.0)
├── ultrazip (UltraZip entertainment project)
└── v2 (ESO 2.0)
    ├── v2-driver (EsoXtsDisk — public documentation-only branch)
    └── wdk-driver (this branch — frozen initial WDK EsoDisk driver)
```

This branch is branched from `v2`. ESO 2.0 has two driver branches under `v2`: the public `v2-driver` branch contains redacted documentation for the maintained `EsoXtsDisk` WDM kernel bus driver (no source code is published there), and `wdk-driver` holds this frozen initial WDK `EsoDisk` reference. The maintained driver implementation is distributed separately; ESO 2.0 does not build with this branch.

## What EsoDisk does

- Creates control device `\\.\EsoDiskCtl` with `IOCTL_ESO_ATTACH`, `IOCTL_ESO_DETACH`, and `IOCTL_ESO_QUERY`.
- Attaches as a filter to a target volume device and counts or passes through `IRP_MJ_READ` and `IRP_MJ_WRITE`.
- When attached with the read-only flag, write IRPs return `STATUS_ACCESS_DENIED`.
- Performs no encryption or decryption; it is a plaintext passthrough skeleton.

See [docs/en/architecture.md](docs/en/architecture.md) for the device objects, IOCTL codes, and freeze policy.

## Package contents

| Path | Purpose |
| --- | --- |
| `EsoDisk/EsoDisk.c`, `EsoDisk/EsoDisk.h` | Driver source and interfaces |
| `EsoDisk/EsoDisk.inf` | Driver installation INF |
| `EsoDisk/EsoDisk.vcxproj` | WDK project |
| `EsoDisk/test-driver.ps1` | Manual test helper |
| `build-driver.ps1` | Build, INF/catalog generation, and test-signing helper |
| `install-driver.ps1` | Driver installation helper |
| `docs/en/architecture.md`, `docs/zh/architecture.md` | Bilingual architecture notes |
| `LICENSING.md` | License scope for this branch |

## Build

The frozen source keeps its original WDK build chain. Requirements: Visual Studio 2022 with the C++ driver toolchain and Windows SDK/WDK 10.0.26100.x. From the branch root:

```powershell
powershell -ExecutionPolicy Bypass -File .\build-driver.ps1 -Configuration Release
```

Outputs are written under `out\x64\<Configuration>` and `dist\` (both ignored by git). Build and sign helpers are provided as-is; this frozen branch is not actively maintained.

## Installation and safety

- Test signing must be enabled; the driver is locally test-signed, not Microsoft-signed.
- Install only in a disposable test VM. A misconfigured or unsigned kernel driver can cause a blue screen or boot failure.
- Install with `install-driver.ps1` as administrator after reading the script and confirming prerequisites.
- To remove: disable the service start type, reboot, then delete the service and driver file.

This skeleton is a reference prototype and comes with no compatibility guarantees.

## Validation

- Validation environment (original frozen baseline): VMware Workstation 17.5.1 (virtual hardware version 21), guest Windows 10 x64.
- This branch is a frozen reference: it is not rebuilt or revalidated in the current pass, and there is no automated CI for the driver.
- The original WDK build path uses Visual Studio 2022 and WDK 10.0.26100.x; runtime checks are manual test-signing VM checks only.

## License

- **GPL-3.0-only:** `EsoDisk/**`, `build-driver.ps1`, and `install-driver.ps1`.
- **MIT:** documentation (`README.md`, `README.zh-CN.md`, `docs/**`) and reference license texts.

See [LICENSING.md](LICENSING.md) for details.