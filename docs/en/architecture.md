# Architecture and Formats

**English** | [简体中文](../zh/architecture.md)

## 1. Scope

ESO 2.0 is the current evolution of ESO Studio. It keeps the classic `.eso` container and adds the ESOX family — raw XTS block containers (`.eso2` and `.eso3`, collectively referred to by the associated `.esox` extension), the `EsoXtsDisk` Windows kernel disk driver, `.esokey` key files, driverless export, and persistent login-time mounting.

## 2. Solutions and projects

| Project | Responsibility |
| --- | --- |
| `Eso.Core` | Classic ESO header/footer, key derivation, AES-256-GCM chunk encryption, container read/write, VFS index, random-access volume |
| `Eso.Protocol` | Host handshake, encrypted frames, request/response DTOs |
| `Eso.Payload.Iso` | ISO image generation and read/write layer |
| `Eso.Payload.Vhd` | Dynamic VHD/VHDX handling |
| `Eso.Runtime` | Host process launch, runtime copy, session lifecycle |
| `Eso.Host` | Local host executable embedded as the classic container prefix |
| `Eso.Cli` | Command-line create/info/verify/extract/decrypt |
| `Eso.Studio` | WPF graphical client, XTS block device layer, mounts, local API, export, authorization UI |
| `driver` | `EsoXtsDisk` install script and package layout; the public `v2-driver` branch contains redacted documentation only; the frozen legacy WDK/EsoDisk reference is on `wdk-driver` |
| `installer` | Inno Setup scripts for unified and specialized editions |
| `tools` | Release build, file association, and persistent-mount scripts |

## 3. Container families

| Family | Extension | Disguise / host | Read path | Write path |
| --- | --- | --- | --- | --- |
| Classic ESO | `.eso` | PE host prefix + encrypted overlay | Host protocol or `EsoRandomAccessVolume` | Studio / CLI repack and atomic save |
| ESO2 | `.eso2` | Raw XTS block file, 32-bit LBA | `XtsBlockDevice` or `EsoXtsDisk` | `XtsBlockDevice` / driver |
| ESO3 | `.eso3` | Raw XTS block file, 64-bit LBA | `Eso3BlockDevice` or `EsoXtsDisk` | `Eso3BlockDevice` / driver |

`.esox` is the associated extension name for the ESOX disk family; the actual container header identifies whether the layout is ESO2 or ESO3. `.eso2` and `.eso3` are raw encrypted block containers without a VHD, VHDX, or ISO payload inside.

### 3.1 Classic `.eso` layout

```text
0           Complete executable host PE (Eso.Host.exe)
imageEnd    End of PE image
+64 KiB     Aligned zero-filled reserved area
payload    320-byte EsoHeader (magic "ESO1", chunk table metadata,
            salts, wrapped DEK slots, HMAC verifiers, flags)
           Chunk table (16 bytes per chunk) and aligned data area
           AES-256-GCM encrypted chunks (64 KiB default)
payloadEnd 32-byte EsoFooter locator (magic "ESOFTR01")
optional    Plaintext UiSpec manifest (JSON, <= 64 KiB)
```

Key derivation and verifier logic follow the ESO 1.0 classic design: PBKDF2-SHA256 over a normalized passphrase, independently wrapped copies of the same 32-byte DEK for read, write, and optional recovery roles, and HMAC-based key verification. Chunk nonces combine an 8-byte nonce base with the chunk index; associated data binds chunk index and plaintext length.

### 3.2 ESO2 (`.eso2`)

- 32-bit LBA; practical logical capacity up to 2 TiB.
- 128-byte header beginning with ASCII `ESO2`, version field `2`.
- Header records sector size, flags, Volume ID, key check, BAT entry count, block size, and first data offset.
- Flag bit 0 marks XTS block payload; flag bit 1 marks a dynamic block-allocation table (thin provisioned). BAT entries are 4-byte physical block numbers, 0 means unallocated.
- Fixed-layout ESO2 has no BAT; dynamic ESO2 allocates 1 MiB data blocks on demand and creates a sparse file.

### 3.3 ESO3 (`.eso3`)

- 64-bit LBA, larger capacity range, 4096-byte default logical sectors (512/4096 supported by tooling where applicable).
- Header begins with ASCII `ESO3`; supports thin provisioning, dynamically allocated blocks (default 1 MiB), block allocation table, and key check bound to Volume ID.
- Data blocks are encrypted with AES-XTS using a key derived from the DEK and Volume ID (`XtsKey.DeriveXtsKeyV3` for ESO3; `DeriveXtsKey` for ESO2).
- Unallocated blocks read as zeros and are not stored; all writes go through `Eso3BlockDevice` or the driver.

### 3.4 `.esokey` key envelope

An `.esokey` file is a password-protected envelope containing the DEK (32 bytes) and a key ID. It can be exported with a QR code and imported by file or QR image. The envelope password is independent of the container; wrong passwords or keys fail validation against the container key check.

## 4. `EsoXtsDisk` driver

`EsoXtsDisk` is a WDM bus driver: its bus FDO is `\Device\EsoXtsPdoBus` (the INF declares the root-enumerated device hardware ID `Root\EsoXtsPdo`). Attaching a container creates a disk PDO (`FILE_DEVICE_DISK`, device ID `ESOBUS\GenDisk`, reporting `BusTypeScsi` to the storage stack) that `disk.sys` takes over as a disk. Studio communicates through `\\.\EsoXtsDisk` IOCTLs:

- attach/detach by container path and DEK, format, read-only flag, and slot
- protection level and policy configuration
- authorization query/response queue for L1–L4 read protection
- state query: magic valid, attached, key set, detach pending

The driver performs real XTS sector I/O in kernel mode and enforces protection policy; Studio manages dialogs, whitelists, and user decisions. The public `v2-driver` branch contains redacted documentation only; driver source, the Visual Studio project, and build script are distributed separately. This branch consumes the unsigned package placed under `driver\xts\unsigned\`. The driver is not Microsoft- or public-CA-signed; installation uses a locally generated self-signed certificate and test signing, which lowers system trust boundaries. Use only on test machines or VMs.

> **Do not confuse this with the New Path:** a separate private Storport research line exists (`EsoXtsBus` KMDF virtual bus + `EsoXtsStorM1` Storport miniport, milestones M1/M2/M3; later M4–M6 stages are planned, not implemented). It is not in this repository, is not shipped, and has no `\\.\EsoXtsDisk*` control devices or `0x0022xxxx` IOCTLs; its control plane is the miniport `SRB_IO_CONTROL` plus the bus MOUNT/UNMOUNT. This section describes the released `EsoXtsDisk` line only.

## 5. Studio subsystems

- **Mounts:** WinFsp virtual folder for classic `.eso`; `EsoXtsDisk` disk attachment for ESO2/ESO3; COW directory overlay.
- **Authorization:** `AuthCoordinator`, `AuthPolicyStore`, `EsoAuthService` manage white lists and allow/deny decisions for protected reads.
- **Driverless export:** user-mode decryption of ESO2/ESO3 sectors to VHD/VHDX/IMG/QCOW2 without loading the kernel driver.
- **Persistent mounts:** DPAPI-protected entries plus a per-user AtLogOn task run `Eso.Studio.exe --persist-mount` headlessly.
- **Localization:** Chinese and English UI text; installer registers `.eso`, `.eso2`, `.eso3`, `.esox`, `.esokey` associations.

## 6. Trust boundaries

- Container cryptography protects data at rest; keys exist in process memory while unlocked.
- Read/write/recovery roles for classic containers are software-enforced over one shared DEK.
- ESO2/ESO3 mounting moves decryption into the kernel driver; the driver has full kernel privilege.
- The local host protocol is protected by TLS pinning, ECDH, and AES-GCM frames, but any process with the container key can read the data.
- A container with a `mode=host` UI manifest can render host-defined fields inside the trusted unlock window; treat untrusted containers with caution.