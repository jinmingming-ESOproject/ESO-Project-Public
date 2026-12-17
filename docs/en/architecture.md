# Architecture and Container Format

**English** | [简体中文](../zh/architecture.md)

## 1. Overview

ESO is organized into four separable parts:

1. **Container file (`.eso`)** — a Windows executable host, a reserved alignment area, an encrypted payload, and a footer locator.
2. **Host (`Eso.Host.exe`)** — embedded in the `.eso` container. It holds the key, unlocks the payload, materializes a working volume in a session directory, and serves file operations over a local encrypted protocol.
3. **Client (`Eso.Studio.exe`)** — the WPF interface. It does not decrypt the payload directly; it talks to the host through the protocol.
4. **CLI (`eso.exe`)** — creates, inspects, verifies, extracts, and decrypts containers for automation and regression checks.

This separation keeps the executable host independently runnable while the client receives only session-level access.

## 2. `.eso` file layout

```text
+----------------------------------------------------------+ 0
|  Complete executable host PE (Eso.Host.exe)               |
+----------------------------------------------------------+ imageEnd
|  64 KB aligned zero-filled reserved area                  |
+----------------------------------------------------------+ payloadOffset
|  320-byte payload header (EsoHeader)                      |
|    magic "ESO1", version, chunk size, iteration count,    |
|    plaintext length, volume ID, salts, wrapped DEK slots, |
|    and HMAC verifiers                                     |
+----------------------------------------------------------+
|  Chunk table: plaintext offset, ciphertext offset, length,|
|  nonce/tag metadata per chunk                             |
+----------------------------------------------------------+ dataStart
|  AES-256-GCM encrypted chunks (64 KB default)             |
+----------------------------------------------------------+ payloadEnd
|  32-byte footer locator (EsoFooter, magic "ESOFTR01")     |
|  Optional plaintext UI manifest (UiSpec JSON, <= 64 KB)   |
+----------------------------------------------------------+ EOF
```

Key points:

- The host PE must be a complete executable file. The packer copies the entire host first and starts the reserved area after the image end computed from the PE section table; the PE image is never split or modified in the middle.
- The reserved area is aligned to 64 KB to leave room for compatible extensions.
- `DataOffset` in the payload header is relative to the payload start, not the absolute file offset. `EsoContainer` reads chunks at `payloadOffset + chunk.Offset`.
- The gap between the chunk table and data area is zero-filled.
- `EsoFooter.TryRead` scans the tail for the footer magic and verifies `payloadOffset + payloadLength + 32 + uiLength == fileLength`, so the footer need not be the final 32 bytes when a UI manifest follows it.

### 2.1 Host UI manifest (UiSpec)

The UI manifest is plaintext JSON placed after the footer. It describes host-defined forms and does not participate in payload decryption. The manifest contains:

- `version`: `"eso-ui/1"`
- `mode`: `"safe"` for the fixed client shell, or `"host"` for host-described windows
- `riskNotice`: text displayed as a secondary, untrusted host notice in host mode
- `windows[]`: semantic window definitions with fields and buttons

Field types are `text`, `password`, `number`, `select`, `checkbox`, and `readonly`. Layout is semantic (array order); absolute coordinates are not accepted. Limits: 8 windows, 32 fields per window, 8 buttons per window, and a 64 KB manifest. Host mode requires at least one writable `password` field; otherwise the host falls back to `safe` mode.

In host mode the client always displays a fixed security notice and requires acknowledgment before non-cancel actions are enabled. Studio renders the manifest but cannot verify or sandbox what the host does with submitted values.

## 3. Keys and permissions

```text
User key (read or write)
  └─ PBKDF2-SHA256(salt, 120000 iterations) → KEK (32 B)
       ├─ HMAC-SHA256(KEK, "ESO/1/verify/read")  → read verifier
       └─ HMAC-SHA256(KEK, "ESO/1/verify/write") → write verifier

Random DEK (32 B)
  ├─ AES-256-GCM(KEK_read,  DEK) → wrapped copy A
  └─ AES-256-GCM(KEK_write, DEK) → wrapped copy B
```

- The read key can unwrap copy A; the write key unwraps copy B. Both copies contain the same 32-byte DEK, so one volume can have two roles without storing two copies of the payload.
- Unlock first checks the role HMAC in constant time, then unwraps the DEK with AES-GCM.
- Failures return the same "incorrect key or insufficient permission" style of error to avoid revealing which verification step failed.
- Optional recovery credentials use a 128-byte extension block at `payloadOffset - 128` and do not change the 320-byte header.
- Keys and the unwrapped DEK exist only in host/client process memory; `.eso` never stores a plaintext key.

## 4. ISO index and NTFS-like metadata

The encrypted payload can contain an ISO9660 + Joliet image:

- Primary volume uses 8.3 names for compatibility; Joliet carries long and Unicode names.
- File content is aligned to 2048-byte sectors.
- A metadata file `/.eso/index.json` inside the volume records timestamps and attributes for a folder-like view.

Mount flow (`EsoVolume.Mount`):

1. Decrypt the ISO into a per-session working directory.
2. Extract the ISO with `Iso9660Reader`.
3. Apply timestamps and attributes from `/.eso/index.json`.
4. Remove `/.eso` from the user-visible working copy.

Save flow (`EsoVolume.Save`):

1. Rebuild `/.eso/index.json` from the working copy.
2. Rebuild the ISO with `Iso9660Writer`.
3. Re-encrypt chunks with AES-256-GCM into a new payload.
4. Write a temporary file and atomically replace the target `.eso` (never the running host copy).

### 4.1 Read-only virtual folder and on-demand decryption (WinFsp)

The virtual folder reads directly from `.eso` through random access instead of extracting a second copy:

1. `EsoRandomAccessVolume.Open` parses the header/chunk table and unwraps the DEK. `ReadInto` decrypts only the chunks covering the requested plaintext range, with a cache of up to 64 × 4 MB blocks.
2. `Iso9660Index.Build` reads ISO volume descriptors and directory records to construct an `IsoEntry` tree without reading file contents.
3. `EsoWinFspFileSystem` maps entries to WinFsp read-only callbacks. `ReadFile` calls `ReadInto` at `entry.ExtentOffset + offset`; write-related callbacks return `MediaWriteProtected`.
4. `EsoWinFspMount` mounts under `<container>.eso.files` as a reparse-point folder (no drive letter).

Data path:

```text
Explorer / application
  → WinFsp callbacks
  → EsoWinFspFileSystem.ReadFile
  → EsoRandomAccessVolume.ReadInto (only required chunks)
  → EsoContainer.ReadChunk / AES-GCM
```

The virtual folder is read-only; writes are done in Studio and persisted by a full repack.

## 5. Process and data flow

```text
Double-click .eso
  → Eso.Studio starts
  → EsoSessionHost copies only the executable host prefix (up to the payload header) into a runtime folder
  → launch the host copy and pass --eso <original .eso> so the host reads the original file as data by offset
  → host listens on 127.0.0.1:<random port> and prints ReadyDto(port,pin,pid,version) on stdout
  → client connects with TLS, validates the certificate fingerprint, then ECDH + HKDF
  → UiDescribe returns safe or host UiSpec
  → Unlock(key[, values]) decrypts and materializes the payload
  → Studio also opens EsoRandomAccessVolume and mounts the read-only WinFsp folder
  → List/Stat/Read/... operations go to the host working volume
  → "Save to ESO" stops the virtual folder, repacks, atomically replaces the original .eso, and remounts
```

Copying only the host prefix lets the original `.eso` remain replaceable during save while the running host executable is isolated from the data file. The repository does not include compiled binaries; the host is built from `src/Eso.Host`.

## 6. Boundaries and limits

| Item | Limit |
| --- | --- |
| Single-file read through host protocol / Studio preview | 8 MB; larger reads use `Materialize` |
| Virtual folder reads through WinFsp | No 8 MB protocol frame limit; on-demand random access |
| Single-file write | 16 MB |
| ISO volume | 1.5 GB |
| Single file | 2 GB |
| Virtual folder writes | Read-only view; edits go through Studio and save |
| Supported platform | Windows 10/11 x64; WinFsp 2.x for virtual folder |
| Filesystem semantics | Case-insensitive; names sanitized by Windows rules; no symlinks, ACLs, or ADS |
| Concurrency | One client session per host |

## 7. Design choices

- **C# and .NET 9:** single-file publishing, WPF, and WebView2 are available without external runtime dependencies.
- **Client does not decrypt directly:** the host owns keys and decryption; the client gets short-lived session access over the local protocol.
- **ISO9660 + Joliet:** a standard read-only image format with Unicode long-name support; a sidecar index supplies timestamps and attributes.
- **Repack on save:** ISO images are not edited in place; rebuilding and atomic replacement protects the original file on failure.
- **WinFsp instead of a drive letter:** a user-mode filesystem can mount into an empty folder and serve random reads without writing a plaintext image to disk. The read-only mount keeps the write-permission model unchanged.