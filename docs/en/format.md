# UltraZip/1 Format

**English** | [简体中文](../zh/format.md)

UltraZip/1 mimics the classic `.eso` container layout with a PE executable prefix plus an appended encrypted overlay. All integers are little-endian.

## 1. Extractor executable (`专用解压器.exe`)

```text
+----------------------------------+ 0
| PE image (template executable)   |
+----------------------------------+ imageEnd = end of last section / certificate
| zero padding to 64 KiB boundary  |
+----------------------------------+ payloadOffset (multiple of 0x10000)
| 320-byte payload header          |
+----------------------------------+ dataOffset = payloadOffset + 320
| encrypted chunk records ...      |
+----------------------------------+ dataEnd
| 32-byte footer locator           |
+----------------------------------+ EOF
```

`PeImage.GetImageEnd` parses DOS/PE headers, sections, and the certificate table to find the end of the real PE image; the payload starts at the next 64 KiB boundary after that, never inside a mapped section.

### 1.1 Payload header (320 bytes)

| Offset | Size | Field |
| --- | --- | --- |
| 0 | 8 | Magic `UZIPHDR1` |
| 8 | 4 | Version = 1 |
| 12 | 4 | HeaderSize = 320 |
| 16 | 4 | ChunkSize (default 1 MiB) |
| 20 | 8 | PlainLength |
| 28 | 8 | ChunkCount = ceil(PlainLength / ChunkSize) |
| 36 | 8 | DataOffset (absolute file offset) |
| 44 | 8 | CreatedTicks (UTC ticks of source modification time) |
| 52 | 32 | SHA-256 of original plaintext |
| 84 | 16 | KeyId = first 16 bytes of HMAC-SHA256(DEK, "UZIP/1/keyid") |
| 100 | 4 | Original file name UTF-8 byte length (max 128) |
| 104 | 4 | Flags (reserved) |
| 108 | 4 | Encryption algorithm = 1 (AES-256-CBC + HMAC-SHA256) |
| 112 | 128 | Original file name UTF-8, zero-padded |
| 240 | 80 | Reserved zero bytes |

### 1.2 Chunk records

Each chunk record is:

| Offset | Size | Field |
| --- | --- | --- |
| 0 | 4 | Ciphertext length (PKCS7 padded, multiple of 16) |
| 4 | 4 | Plaintext length of this chunk |
| 8 | 16 | Random IV |
| 24 | N | AES-256-CBC ciphertext |
| 24+N | 32 | HMAC-SHA256 |

HMAC is encrypt-then-MAC over `"UZIPCHNK" || index || plainLen || cipherLen || IV || ciphertext`.

Keys derived from the 32-byte DEK:

```text
encKey = HMAC-SHA256(DEK, "UZIP/1/data/enc")
macKey = HMAC-SHA256(DEK, "UZIP/1/data/mac")
```

### 1.3 Footer locator (32 bytes)

| Offset | Size | Field |
| --- | --- | --- |
| 0 | 8 | Magic `UZIPFTR1` |
| 8 | 8 | PayloadOffset |
| 16 | 8 | PayloadLength (from payload header start through end of last chunk record) |
| 24 | 8 | Reserved zeros |

## 2. Key package (`*.zip`, exactly 1024 bytes)

The ZIP contains:

- `key.json` — JSON object with format `UltraZip-Key/1`, original name and size, SHA-256, chunk size, `keyid`, plaintext master key, salt, KEK check, and Base64 wrapped DEK.
- `说明.txt` — a short joke note explaining that the data is inside `专用解压器.exe`.

The ZIP comment is padded so the final file is exactly 1024 bytes. The key package stores the master key in plaintext by design; the wrapped DEK protects only against casual inspection and is not a meaningful secret boundary.

## 3. Key hierarchy

```text
masterKey (32 random bytes, stored in key package)
  └─ KEK = PBKDF2-HMAC-SHA256(masterKey, salt, 120000, 32)
       ├─ check = HMAC-SHA256(KEK, "UZIP/1/verify")
       └─ wrap encKey/macKey = HMAC(KEK, "UZIP/1/wrap/enc|mac")
            └─ DEK (32 random bytes) encrypted with AES-256-CBC + HMAC-SHA256
                 ├─ keyId = first 16 bytes of HMAC(DEK, "UZIP/1/keyid")
                 └─ data encKey/macKey for chunk records
```

## 4. Extraction validation sequence

1. Read final 32 bytes; require `UZIPFTR1`, payload offset aligned to 64 KiB, offset not before PE image end, and `payloadOffset + payloadLength + 32 == fileLength`.
2. Read and validate the 320-byte header (`UZIPHDR1`, version 1, chunk size, chunk count).
3. Locate the matching key package beside the extractor (or accept `--key` / an explicit ZIP). Compare `keyId`, size, and SHA-256 metadata.
4. Unwrap DEK and verify KEK check in constant time.
5. Decrypt each chunk, verify its HMAC, update incremental SHA-256, and write plaintext to a temporary file.
6. Verify final SHA-256 matches header; replace the output path.

Any mismatch aborts without producing a valid output file.

## 5. Size characteristics

- ZIP: always 1024 bytes.
- Extractor: `payloadOffset + 320 + sum(56 + ciphertextLen) + 32`.
- Overhead per 1 MiB chunk is 56 + 16 (PKCS7 padding) bytes, plus alignment padding.
- There is no compression step. Total output is larger than the source.
- If the extractor exceeds 4 GiB, Windows cannot load it as an executable; extraction still works through the CLI/Studio because they read the overlay directly.