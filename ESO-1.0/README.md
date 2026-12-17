# ESO 1.0 — Classic `.eso` Encrypted Container

**English** | [简体中文](README.zh-CN.md)

Version: **1.0.0**

This edition contains the classic `.eso` container features after removing the ESOX container implementation that belongs to ESO 2.0. It is derived from the 2.0.1 source tree by removing ESOX-specific modules and entry points.

## What is included

- Container layout: executable host + 64 KB reserved area + 320-byte payload header + AES-256-GCM chunks + 32-byte footer locator.
- Payloads: ISO9660/Joliet images with an optional copy-on-write layer, and dynamic VHD/VHDX images.
- Modules: `Eso.Core`, `Eso.Host`, `Eso.Protocol`, `Eso.Runtime`, `Eso.Payload.Iso`, `Eso.Payload.Vhd`, `Eso.Cli`, and the classic `Eso.Studio` WPF client.
- Classic client features: open/create `.eso`, unlock with read or write keys, folder tree, preview, import/export/rename/delete, save back to `.eso`, WinFsp read-only virtual folder, VHD/VHDX preview, and the local read-only API (`EsoApiServer`).
- Tests: `tests/Eso.Tests` (18 tests).
- Driver: early classic `driver/EsoDisk` source and build/install scripts (kept for historical reference; not installed automatically by Studio).

## What is not included

ESOX raw-disk containers (`.eso2`, `.eso3`, `.esox`, `.esokey`), the `EsoXtsDisk` kernel driver and bus/PDO client, driver manager, read-protection authorization, persistent mounts, and driverless read-only export belong to ESO 2.0 and are not part of this edition.

## Build and test

Requirements: Windows 10/11 x64 and .NET SDK 9.

```powershell
dotnet build src\Eso.Studio\Eso.Studio.csproj -c Release -p:Platform=x64
dotnet test  tests\Eso.Tests\Eso.Tests.csproj -c Release
```

Validation environment: VMware Workstation 17.5.1 (virtual hardware version 21), guest Windows 10 x64. Studio release build: 0 warnings, 0 errors. `Eso.Tests`: 18/18 passed.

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
driver/                Historical EsoDisk driver sources and scripts
docs/                  Bilingual documentation (en/ and zh/)
branding/              Application icon
```

## Documentation

- [Architecture and format](docs/en/architecture.md)
- [Protocol and keys](docs/en/protocol.md)
- [User guide](docs/en/user-guide.md)
- [Validation](docs/en/validation.md)
- [License scope](../LICENSING.md)