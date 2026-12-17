# ESO 1.0 — Classic `.eso` Encrypted Container

**English** | [简体中文](README.zh-CN.md)

Version: **1.0.0**

ESO is a Windows research project for self-contained encrypted disk containers. The `main` branch is the root version, ESO 1.0: the classic `.eso` container features that remain after removing the ESOX container implementation that belongs to ESO 2.0. It is derived from the 2.0.1 source tree by removing ESOX-specific modules and entry points.

> **⚠️ Legacy driver / security warning:** ESO 1.0 (`main`) retains the frozen initial WDK `EsoDisk` driver reference under `driver/` (also mirrored on `wdk-driver`). This old driver line has serious security risks and known problems: it is an incomplete plaintext passthrough prototype with no encryption/decryption, relies on local test signing instead of Microsoft signing, and can cause a blue screen or boot failure if misconfigured. Studio does not install or use it for normal `.eso` access. **Do not install it on production machines; use it only in a recoverable test VM.**

## Branch layout

| Branch | Role |
| --- | --- |
| `main` (default) | **ESO 1.0** classic `.eso` container (this branch) |
| `ultrazip` | **UltraZip** entertainment project, branched from `main` |
| `v2` | **ESO 2.0** optimized edition, branched from `main` |
| `v2-driver` | **EsoXtsDisk** public documentation branch (Markdown only), branched from `v2` |
| `wdk-driver` | **EsoDisk** frozen initial WDK driver reference package, branched from `v2` (frozen, not deprecated) |

Each branch keeps its own project at the repository root. The earlier single-branch tree is preserved at tag `archive/pre-branch-split`.

> **WDK status: frozen (not deprecated).** The legacy WDK/EsoDisk driver is a frozen snapshot: no further updates are made, but it is not deprecated. Its source is retained under `driver/` and as a frozen reference on the `wdk-driver` branch (branched from `v2`); no WDK toolchain is required to build or use ESO 1.0.

## What is included

- Container layout: executable host + 64 KB reserved area + 320-byte payload header + AES-256-GCM chunks + 32-byte footer locator.
- Payloads: ISO9660/Joliet images with an optional copy-on-write layer, and dynamic VHD/VHDX images.
- Modules: `Eso.Core`, `Eso.Host`, `Eso.Protocol`, `Eso.Runtime`, `Eso.Payload.Iso`, `Eso.Payload.Vhd`, `Eso.Cli`, and the classic `Eso.Studio` WPF client.
- Classic client features: open/create `.eso`, unlock with read or write keys, folder tree, preview, import/export/rename/delete, save back to `.eso`, WinFsp read-only virtual folder, VHD/VHDX preview, and the local read-only API (`EsoApiServer`).
- Tests: `tests/Eso.Tests` (18 tests).
- Driver reference: early classic `driver/EsoDisk` source and scripts (frozen historical snapshot, not deprecated; not installed automatically by Studio).

## What is not included

ESOX raw-disk containers (`.eso2`, `.eso3`, `.esox`, `.esokey`), driver management, read-protection authorization, persistent mounts, and driverless read-only export belong to ESO 2.0 on the `v2` branch. The public `v2-driver` branch contains redacted documentation for `EsoXtsDisk` only; the frozen legacy `EsoDisk` reference is on `wdk-driver`.

## Build and test

Requirements: Windows 10/11 x64 and .NET SDK 9. From the repository root:

```powershell
dotnet build src\Eso.Studio\Eso.Studio.csproj -c Release -p:Platform=x64
dotnet test  tests\Eso.Tests\Eso.Tests.csproj -c Release
```

Validation environment: **VMware Workstation 17.5.1** (virtual hardware version **21**), guest **Windows 10 x64**. Studio release build: 0 warnings, 0 errors. `Eso.Tests`: 18/18 passed. See `docs/en/validation.md` for scope and limitations.

## Directory map

```text
src/Eso.Core           Format, encryption, VFS, container reader, writer
src/Eso.Protocol       Host protocol, TLS, ECDH, encrypted frames, host-prefix launcher
src/Eso.Payload.Iso    ISO9660/Joliet reader/writer and index
src/Eso.Payload.Vhd    Dynamic VHD/VHDX creation and attachment
src/Eso.Runtime        Create, mount, and save orchestration
src/Eso.Host           Embedded container host
src/Eso.Cli            Command-line tool
src/Eso.Studio         Classic WPF client (no ESOX entry points)
tests/Eso.Tests        Classic container, protocol, index, and VHDX tests
driver/                Frozen historical EsoDisk WDK driver sources and scripts
docs/                  Bilingual documentation (en/ and zh/)
branding/              Application icon
```

## Documentation

- [Architecture and format](docs/en/architecture.md)
- [Protocol and keys](docs/en/protocol.md)
- [User guide](docs/en/user-guide.md)
- [Validation](docs/en/validation.md)
- [License scope](LICENSING.md)

## License

- General project content, documentation, user interfaces, tools, and tests: **MIT** (see `LICENSE`).
- Core self-developed container encryption/integration algorithms and related protocol/driver modules: **GPL-3.0-only** (see `LICENSE-GPL-3.0`).
- See `LICENSING.md` for path-by-path scope and notice notes.