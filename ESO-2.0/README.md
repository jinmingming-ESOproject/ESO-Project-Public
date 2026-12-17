# ESO 2.0 — Optimized Edition

**English** | [简体中文](README.zh-CN.md)

ESO 2.0 (version `2.0.1`, unified edition) is the current source edition of the ESO encrypted container system. It keeps the classic `.eso` container and adds the ESOX disk family, a Windows kernel disk driver, key envelopes, driverless export, and logon-time persistent mounts.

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
| `driver/` | Historical `EsoDisk` WDM skeleton source and `EsoXtsDisk` install script/package layout (unsigned EsoXtsDisk binary is not stored in this repo) |
| `installer/` | Inno Setup scripts for unified and A/B/C editions |
| `tools/` | Build, file association and persistent-mount scripts |
| `tests/` | `Eso.Tests` (18 tests) and `Eso.Studio.Tests` (26 tests) |
| `docs/en`, `docs/zh` | Bilingual technical documentation |

## What 2.0 adds over 1.0

- **ESOX disks:** raw XTS block containers — ESO2 (`.eso2`, 32-bit LBA) and ESO3 (`.eso3`, 64-bit LBA), associated as `.esox`. They are sparse, thin-provisioned, and decrypted by `XtsBlockDevice` / `Eso3BlockDevice` or the kernel driver.
- **`EsoXtsDisk` driver integration:** KMDF bus driver exposing attached containers as SCSI disks, with L1–L4 read protection and an authorization queue answered by Studio. The unsigned driver package is supplied separately under `driver\xts\unsigned` for installation.
- **`.esokey`:** password-protected key envelopes (file or QR code) carrying the DEK and key ID.
- **Driverless export:** user-mode read-only decryption to VHD, VHDX, sparse IMG, or QCOW2 with `.meta.json` sidecar.
- **Persistent mounts:** DPAPI-protected per-user entries restored by an AtLogOn task (`Eso.Studio.exe --persist-mount`).
- **Host-prefix launch optimization:** `EsoSessionHost` copies only the executable host prefix into a per-session runtime directory and passes the original `.eso` as `--eso`, so the 4.86 GB-scale data file is read by offset as ordinary data and can be atomically replaced on save. Windows never maps the overlay as executable image.

## Build and tests

Requires Windows 10/11 x64 and .NET SDK 9. From this directory:

```powershell
dotnet build src\Eso.Studio\Eso.Studio.csproj -c Release -p:Platform=x64
dotnet test tests\Eso.Tests\Eso.Tests.csproj -c Release --nologo
$env:ESO_QEMU_IMG = "<path to qemu-img.exe>"
dotnet test tests\Eso.Studio.Tests\Eso.Studio.Tests.csproj -c Release --nologo
```

See `docs/en/build-and-install.md` for driver build, installer creation, and third-party runtime requirements.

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

General UI, CLI, docs, tools, and tests: MIT. Core encryption/integration algorithms, protocol, driver, and XTS code: Apache License 2.0. See the repository root `LICENSING.md` for the path-by-path scope.