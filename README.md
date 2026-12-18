# ESO 2.0 — Optimized Edition

**English** | [简体中文](README.zh-CN.md)

> **Branch:** `v2` is branched from `main` (ESO 1.0) and keeps ESO 2.0 at the repository root. Its two driver branches are `v2-driver` (public documentation-only branch for `EsoXtsDisk`) and `wdk-driver` (frozen legacy `EsoDisk` reference).

ESO 2.0 (version `2.0.1`, unified edition) is the current source edition of the ESO encrypted container system. It keeps the classic `.eso` container and adds the ESOX disk family, Windows kernel disk driver integration, key envelopes, driverless export, and logon-time persistent mounts.

> **⚠️ Legacy driver / security warning:** ESO 2.0 (V2) still uses the old WDM driver line (`EsoXtsDisk`). The 2.0.1 installer bundles the older `EsoXtsDisk.sys` build `0.1.0.194` (2026-11-22), which predates the current maintained driver line. This old driver has serious security risks and known problems: it relies on a locally self-signed certificate and test signing, requires Secure Boot to be disabled, exposes overly permissive control-device permissions (`D:(A;;GA;;;WD)`), and does not provide complete volume-level access control or crash-consistency guarantees. **Do not install it on production machines; use it only in a recoverable test VM.**

## Branch layout

| Branch | Role |
| --- | --- |
| `main` (default) | **ESO 1.0** classic `.eso` container |
| `ultrazip` | **UltraZip** entertainment project, branched from `main` |
| `v2` | **ESO 2.0** optimized edition (this branch), branched from `main` |
| `v2-driver` | **EsoXtsDisk** public documentation branch (Markdown only), branched from `v2` |
| `wdk-driver` | **EsoDisk** frozen initial WDK driver reference package, branched from `v2` (frozen, not deprecated) |

> **WDK status: frozen (not deprecated).** The legacy WDK/EsoDisk driver is a frozen snapshot: no further updates are made, but it is not deprecated. It has been removed from this branch and is kept as a frozen reference on the `wdk-driver` branch (branched from `v2`) and in `main`'s `driver/` directory. Building or using ESO 2.0 does not require a WDK toolchain; the maintained `EsoXtsDisk` driver is documented on the public `v2-driver` branch and distributed separately.

> **Driver line note (do not conflate):** ESO 2.0 releases use the WDM `EsoXtsDisk` listed above — control devices `\\.\EsoXtsDisk*`, PnP bus FDO `\Device\EsoXtsPdoBus` and disk PDOs, with `Root\EsoXtsPdo` as the INF root device. A separate **private research line** exists: the New Path Storport driver (`EsoXtsBus` KMDF virtual bus + `EsoXtsStorM1` Storport miniport, developed as milestones M1/M2/M3; M4 authorization and read protection, M5 install/signing/rollback and M6 acceptance are planned, not implemented). It is not in this repository, is not shipped in any release, has no public source, and has no `\\.\EsoXtsDisk*` control devices or `0x0022xxxx` IOCTLs. The two ABIs must not be mixed.

## Directory layout

| Path | Contents |
| --- | --- |
| `src/Eso.Core` | Classic ESO format, key roles, AES-256-GCM chunks, VFS index, random-access volume |
| `src/Eso.Protocol` | Host/client TLS + ECDH handshake and AES-GCM frames |
| `src/Eso.Payload.Iso` | ISO9660 + Joliet payload support |
| `src/Eso.Payload.Vhd` | Dynamic VHD/VHDX payload support |
| `src/Eso.Runtime` | Host session launch and executable-prefix runtime copy |
| `src/Eso.Host` | Local host executable embedded in classic `.eso` files |
| `src/Eso.Cli` | Classic container command-line tool |
| `src/Eso.Studio` | WPF Studio client, XTS block devices, EsoXtsDisk client, exports, local API |
| `driver/` | `EsoXtsDisk` installer script and package layout; the public `v2-driver` branch contains redacted documentation only (unsigned binaries are not stored in this branch) |
| `installer/` | Inno Setup scripts for unified and specialized editions |
| `tools/` | Build, file association and persistent-mount scripts |
| `tests/` | `Eso.Tests` (18 tests) and `Eso.Studio.Tests` (26 tests) |
| `docs/en`, `docs/zh` | Bilingual technical documentation |

## What 2.0 adds over 1.0

- **ESOX disks:** raw XTS block containers — ESO2 (`.eso2`, 32-bit LBA) and ESO3 (`.eso3`, 64-bit LBA), associated as `.esox`. They are sparse, thin-provisioned, and decrypted by `XtsBlockDevice` / `Eso3BlockDevice` or the kernel driver.
- **`EsoXtsDisk` driver integration:** WDM kernel bus driver that wraps attached containers as disk PDOs (`FILE_DEVICE_DISK`, reporting `BusTypeScsi`), presented as `ESOBUS\GenDisk` child devices for `disk.sys` to take over, with L1–L4 read protection and an authorization queue answered by Studio. The public `v2-driver` branch contains redacted documentation only; driver source and build scripts are distributed separately. The unsigned package is supplied separately under `driver\xts\unsigned` for installation. The New Path Storport prototype is a different line; see the driver line note above.
- **`.esokey`:** password-protected key envelopes (file or QR code) carrying the DEK and key ID.
- **Driverless export:** user-mode read-only decryption to VHD, VHDX, sparse IMG, or QCOW2 with `.meta.json` sidecar.
- **Persistent mounts:** DPAPI-protected per-user entries restored by an AtLogOn task (`Eso.Studio.exe --persist-mount`).
- **Host-prefix launch optimization:** `EsoSessionHost` copies only the executable host prefix into a per-session runtime directory and passes the original `.eso` as `--eso`, so the 4.86 GB-scale data file is read by offset as ordinary data and can be atomically replaced on save. Windows never maps the overlay as executable image.

## Build and tests

Requires Windows 10/11 x64 and .NET SDK 9. From the repository root:

```powershell
dotnet build src\Eso.Studio\Eso.Studio.csproj -c Release -p:Platform=x64
dotnet test tests\Eso.Tests\Eso.Tests.csproj -c Release --nologo
$env:ESO_QEMU_IMG = "<path to qemu-img.exe>"
dotnet test tests\Eso.Studio.Tests\Eso.Studio.Tests.csproj -c Release --nologo
```

See `docs/en/build-and-install.md` for build, installer creation, driver package placement, and third-party runtime requirements.

## Documentation

- [Architecture and formats](docs/en/architecture.md)
- [Protocol and keys](docs/en/protocol.md)
- [Build and install](docs/en/build-and-install.md)
- [User guide](docs/en/user-guide.md)
- [Validation](docs/en/validation.md)
- [Unified edition](docs/en/unified-edition.md)
- [License scope](LICENSING.md)

## Validation

Validation environment: **VMware Workstation 17.5.1** (virtual hardware version **21**), guest **Windows 10 x64**, .NET SDK **10.0.101** building `net9.0` / `net9.0-windows` projects.

- Studio Release x64 build: 0 warnings, 0 errors (warnings as errors).
- `Eso.Tests`: 18/18 passed.
- `Eso.Studio.Tests`: 26/26 passed with `ESO_QEMU_IMG` configured.
- Detailed scope and manual VM checks: `docs/en/validation.md` and `docs/zh/validation.md`.

## Security notes

- ESO2/ESO3 mounting relies on a self-signed kernel driver requiring test signing; it lowers system trust and is intended for test machines or VMs only.
- Container keys are held in memory while unlocked. Read/write role separation in classic containers is software-enforced over a shared DEK.
- Containers with a `mode=host` UI manifest can display host-defined fields in the trusted unlock window; only open containers from sources you trust.

## License

General UI, CLI, docs, tools, and tests: **MIT** (`LICENSE`). Core encryption/integration algorithms, protocol, driver install glue, and XTS code: **GPL-3.0-only** (`LICENSE-GPL-3.0`). See `LICENSING.md` for the path-by-path scope.