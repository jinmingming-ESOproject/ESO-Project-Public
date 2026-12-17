# Protocol and Keys

**English** | [简体中文](../zh/protocol.md)

Protocol name: `eso-sc/1`. ESO 2.0 keeps the classic `.eso` host protocol described below and adds the `EsoXtsDisk` IOCTL and authorization protocol used by ESO2/ESO3 containers.

The protocol is not a replacement for TLS. It adds application-level identity binding and encrypted framing on top of TLS so other local processes cannot connect to the host port, forge requests, or replay old frames.

## 1. Startup and discovery

`EsoSessionHost`:

1. Copies only the executable host prefix of the original `.eso` into a per-session runtime folder.
2. Starts the host copy and passes `--eso <original .eso>` so the host reads the container data by offset from the original file.
3. Reads the first stdout line as JSON:

```json
{"port": 51234, "pin": "<base64>", "pid": 1234, "version": "1.0.0"}
```

4. Connects to `127.0.0.1:port`. `pin` is the Base64 SHA-256 fingerprint of the host certificate; `pid` is used for cleanup; `version` is diagnostic.
5. If startup fails, buffered stderr is included in the exception message.

The host binds to loopback only and chooses a random port on each run.

## 2. Transport

- TLS 1.2/1.3 with a self-signed host certificate and `TargetHost = esohost.local`.
- The client validates the certificate by comparing `SHA256(GetRawCertData())` with `pin` in constant time. It does not rely on the system trust store.
- The host creates a self-signed certificate with an exportable user key container so SChannel accepts the ephemeral server key on supported Windows versions.

## 3. Application handshake

After TLS, both sides perform an ECDH exchange inside the TLS channel:

```text
C → S  HelloDto {
         proto: "eso-sc/1",
         token: <ReadyDto.Pin>,
         clientNonce: base64(32 random bytes),
         publicKey: base64(SubjectPublicKeyInfo, P-256),
         clientVersion: "Eso.Studio/1.0"
       }

S → C  ServerHelloDto {
         proto: "eso-sc/1",
         serverNonce: base64(32 random bytes),
         publicKey: base64(SubjectPublicKeyInfo, P-256),
         hostVersion: "1.0.0",
         proof: base64(HMAC)
       }
```

Key derivation:

```text
secret       = ECDH(P-256, clientPrivate, serverPublic)
salt         = SHA256(clientNonce || serverNonce)
sendKey      = HKDF-SHA256(secret, salt, "ESO-SC/1/c2s", 32)
receiveKey   = HKDF-SHA256(secret, salt, "ESO-SC/1/s2c", 32)
sendNonce    = HKDF-SHA256(secret, salt, "ESO-SC/1/c2s-nonce", 8)
receiveNonce = HKDF-SHA256(secret, salt, "ESO-SC/1/s2c-nonce", 8)
```

Server proof:

```text
proofData = "server-proof|" + clientNonce + "|" + serverNonce + "|" + clientPublic + "|" + serverPublic
proof     = HMAC-SHA256(receiveKey, proofData)
```

The client compares the proof in constant time and disconnects on mismatch. A local process that knows only the port cannot complete TLS without `pin`, and cannot forge the server proof without the ECDH private key.

## 4. Encrypted frames

All business messages, including unlock keys, use `ESOF` frames:

```text
Offset  Size  Content
0       4     magic "ESOF"
4       1     version = 1
5       1     frame type
6       2     flags (little-endian)
8       4     sequence (little-endian, monotonically increasing)
12      4     length = payloadLength + 16 (GCM tag)
16      N     AES-256-GCM ciphertext
16+N    16    GCM tag
```

- `nonce = nonceBase(8 B) || sequence(4 B)`, 12 bytes total.
- `AAD` is the 16-byte frame header, so any header modification fails authentication.
- Sequence starts at 1 and increases strictly; duplicate or skipped sequence numbers are rejected to prevent replay.
- Maximum frame ciphertext is 48 MB; business limits are 8 MB for reads and 16 MB for writes.
- Each direction uses its own key and nonce base.

## 5. Request types

| Value | Type | Direction | Request | Response |
| --- | --- | --- | --- | --- |
| 3 | Unlock | C→S | `UnlockRequest{key, values?}` | `Unlocked` + `UnlockResultDto` |
| 4 | Unlocked | S→C | — | role, volume ID, plaintext length, entry count, home path, container name |
| 10 | List | C→S | `PathRequest{path}` | `ListResultDto{entries}` |
| 12 | Stat | C→S | `PathRequest{path}` | `StatResultDto{entry}` |
| 14 | Read | C→S | `PathRequest{path}` | `ReadResultDto{content}` |
| 16 | Write | C→S | `WriteRequest{path,content,create,overwrite}` | `SimpleResultDto` |
| 18 | Create | C→S | `CreateRequest{path,isDirectory,content?,overwrite}` | `SimpleResultDto` |
| 20 | Delete | C→S | `DeleteRequest{path,recursive}` | `SimpleResultDto` |
| 22 | Rename | C→S | `RenameRequest{path,newPath}` | `SimpleResultDto` |
| 24 | Save | C→S | empty | `SaveResultDto{fileSize,plainLength,entryCount,message}` |
| 26 | Materialize | C→S | `PathRequest{path}` | `MaterializeResultDto{path,size,contentType}` |
| 28 | Ping | C→S | empty | `Pong` |
| 30 | Shutdown | C→S | empty | closes connection and host |
| 40 | UiDescribe | C→S | empty | `UiSpecResult` |
| 42 | UiSubmit | C→S | `UiSubmitRequest{windowId,buttonId,values}` | `UiSubmitResultDto` |
| 99 | Error | S→C | — | `ErrorDto{code,message}` |

`UiSpec` uses semantic field/button order and supports `text`, `password`, `number`, `select`, `checkbox`, and `readonly` fields.

Error codes include `read_only`, `locked`, `not_found`, `exists`, `is_directory`, `too_large`, `denied`, `identity`, `state`, `token`, `proto`, and `handshake`.

Permission rules:

- Except for `Ping` and `Shutdown`, every operation requires a successful `Unlock`.
- Write/Create/Delete/Rename/Save return `read_only` for a read-only role. If an ISO container has no write layer enabled, write operations are also rejected even with a write key.
- Read-only roles can still call List/Stat/Read/Materialize/Ping/Shutdown.
- A failed unlock never changes the role.

## 6. Unlock semantics

`UnlockRequest.Key` carries the user key only inside an encrypted frame. The host:

1. Normalizes the key with NFC and derives the KEK using PBKDF2-SHA256.
2. Computes `HMAC-SHA256(KEK, "ESO/1/verify/read")`, the corresponding write verifier, and the recovery verifier when `FlagHasRecovery` is set. Comparisons are constant-time.
3. A read verifier match unwraps copy A and assigns the Read role; a write match unwraps copy B and assigns Write; a recovery match unwraps the recovery slot and assigns Recovery.
4. If none match, returns an `identity` error (“incorrect key or insufficient permission”).
5. Decrypts and mounts the payload into the session directory, then returns `UnlockResultDto`.

Read, write, and recovery keys wrap the **same** 32-byte DEK. Software roles are enforced by the host and Studio; this is not cryptographic separation between read and write keys.

### 6.1 Dual-mode interface

- **safe**: no UI manifest, or the manifest declares `safe`. The client shows the fixed key prompt and no host text. This is the default.
- **host**: the manifest declares `host` and includes at least one writable `password` field. The client renders the windows in order and sends the key plus `values` in `UnlockRequest`. The first window shows the fixed Studio security notice plus the untrusted host notice. Non-cancel actions are disabled until the acknowledgment box is checked.

The host executable runs with the current user's privileges. Creating a container from an untrusted source can collect any value typed into host-defined fields. Only open containers from sources you trust.

### 6.2 Virtual-folder key path

The WinFsp virtual folder is a second read path inside Studio and does not traverse the host protocol:

- `EsoRandomAccessVolume.Open` verifies the key via `EsoCrypto.Unlock`, unwraps the DEK, and decrypts chunks on demand.
- Read and write keys can both open the read-only virtual folder; write-like callbacks return `MediaWriteProtected`.
- Only up to 64 × 4 MB plaintext blocks are cached; the DEK and cache are released when the container closes.

## 7. Threat model

| Threat | Mitigation |
| --- | --- |
| Local port scanning | Random port + one-time `pin` + TLS certificate pinning |
| Certificate substitution | Client pins certificate SHA-256 and rejects the system trust store |
| Replay of old requests | Strict sequence numbers + GCM AAD binding the header |
| Host impersonation | `server-proof` HMAC over ECDH-derived keys |
| Request/response tampering | AES-256-GCM authenticated encryption |
| Long-term key theft | Keys are not stored on disk; DEK exists only in unlocked process memory |
| Read-only privilege escalation | Host enforces write role; read key cannot satisfy the write verifier |
| Save failure corruption | Temporary file + atomic replacement |

Out of scope: someone with the write key can export the whole volume; an administrator who can read process memory can capture session keys; kernel-level malware on the same machine is not mitigated. ESO is a container encryption and IPC design, not DRM.

## 8. Compatibility

- Protocol version is fixed at `eso-sc/1`; mismatched `proto` fields cause immediate disconnect.
- Client and host version fields are diagnostic and do not negotiate the protocol.
- New frame types should use unused numeric values; unknown types should be rejected as unsupported.
## 9. EsoXtsDisk IOCTL and authorization protocol

ESO2/ESO3 containers are mounted through the EsoXtsDisk WDM kernel bus driver rather than the PE host protocol. Studio opens `\\.\EsoXtsDisk` and exchanges fixed-layout buffers:

| IOCTL | Purpose |
| --- | --- |
|  0x00226410 Protection Get | Query protection level, whitelist count, denied read/write counters |
|  0x0022E414 Protection Set | Set protection level for an attached slot |
|  0x0022E418 Policy Add | Add a process policy entry (image path, access mask, optional read-only flag) |
|  0x0022A41C Policy Clear | Clear the policy list |
|  0x00226420 Auth Query | Fetch the next pending authorization request |
|  0x0022E424 Auth Respond | Submit allow/deny for a request ID |

Authorization request fields: device path, request ID, process ID, access mask, protection level, flags, pending count, and image name. Responses are a 16-byte fixed structure containing request ID and decision. Protection state is a 40-byte structure; policy entries are 528 bytes; authorization info is 552 bytes.

The driver does not pop up UI. When L1–L4 read protection blocks an access, the request is queued and Studio's AuthCoordinator displays a prompt, applies white-list decisions, and writes the response. Studio closing while the driver is running keeps the background authorization host alive in the tray so pending requests can still be answered.

### 9.1 Key envelope .esokey

- Envelope contains the 32-byte DEK, key ID, and password-based protection; no container data is stored inside.
- Import validates the decrypted DEK against the target container's key check (ValidateKey).
- QR export encodes the envelope; EsokeyQrDecoder extracts it from a QR image.

### 9.2 Driverless export path

DriverlessExportWindow decrypts sectors entirely in user mode using XtsBlockDevice.OpenReadOnly (ESO2) or Eso3BlockDevice.OpenReadOnly (ESO3). In this mode the kernel driver's protection levels, white lists, and authorization queue are not active. Exported plaintext is no longer protected by the container.