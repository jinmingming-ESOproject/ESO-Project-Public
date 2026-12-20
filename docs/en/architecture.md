# EsoXtsDisk Architecture Overview

[简体中文](../zh/architecture.md) | **English**

This is the public, redacted architecture summary for `EsoXtsDisk` on the `v2-driver` branch. It intentionally omits implementation details, internal command codes, binary layouts, device-security descriptors, and build or installation procedures. **This document covers `EsoXtsDisk` documentation only; the `EsoXtsDisk` driver source is not present on this branch. The frozen New Path M1 source is included separately under [`StorportC-M1/`](../../StorportC-M1/README.md).**

> This document covers the released `EsoXtsDisk` line only. The separate New Path Storport research line (`EsoXtsBus` + `EsoXtsStorM1`, M1/M2/M3; later M4–M6 stages are planned, not implemented) is not shipped. Its frozen M1 proof-of-concept source is published under [`StorportC-M1/`](../../StorportC-M1/README.md); M2–M6 source is not published. The M1 control plane is `SRB_IO_CONTROL`, and later milestones add the bus MOUNT/UNMOUNT; it is not the same implementation as the control devices and protection model described here.

## 1. Role in ESO 2.0

ESO 2.0 raw containers (`.eso2` / `.eso3`) are XTS-encrypted block containers. Unlike ESO 1.0 `.eso` containers, they are not mounted through a user-mode PE loader. ESO 2.0 Studio on `v2` attaches a container to `EsoXtsDisk`, and the kernel driver exposes the decrypted view as a disk under the Windows storage stack.

`EsoXtsDisk` is a WDM bus driver. It creates a control interface for Studio, a PnP bus function object, and child disk PDOs that `disk.sys` enumerates as disks when a container is attached. The driver does not create a volume by itself and does not display UI.

The legacy WDK `EsoDisk` skeleton is a frozen snapshot (not deprecated) on the `wdk-driver` branch (a sibling branch from `v2`) and on `main`. It is not part of `v2-driver`.

## 2. Branch context

```text
main (ESO 1.0)
├── ultrazip (UltraZip entertainment project)
└── v2 (ESO 2.0)
    ├── v2-driver (this branch — EsoXtsDisk documentation + public New Path M1 driver source)
    └── wdk-driver (frozen initial WDK EsoDisk driver, not deprecated)
```

The `EsoXtsDisk` driver implementation, build tooling, and test-signing package are maintained separately and are not distributed from this public branch. The published New Path M1 source is documented under `StorportC-M1/`.

## 3. High-level attach and I/O model

1. **Attach.** Studio opens a control device and issues attach, query, and protection commands. The driver validates the container header, opens the backing file, and applies a read-only attachment by default. A writable attachment must be requested explicitly.
2. **Key handling.** The XTS key is supplied by Studio and held in kernel memory only while the attachment is active. Key material is cleared on detach, soft offline, and driver unload.
3. **Disk exposure.** Attaching creates a child disk PDO and reports a bus-relations change; the Windows storage stack enumerates the child as a disk. Detach is the PnP hard-removal path. Offline is a soft logical detach that keeps the child device and backing handle alive.
4. **Read path.** Disk read requests are mapped to container sectors. Ciphertext is read from the container payload and decrypted per sector with AES-XTS before plaintext is returned through the storage path.
5. **Write path.** Attach defaults to read-only. A writable attachment allows full-sector writes to be encrypted and written directly. Partial-sector writes use read-modify-write: read the old sector, decrypt it, apply the modified byte range, re-encrypt, and write it back. Writes on a read-only attachment fail with access denied; a read-only policy entry returns write protection.
6. **Flush and detach.** Flush requests reach the backing file. Detach closes the backing handle, clears key state, and restores the read-only default.

## 4. Protection levels and authorization

Each control device maintains its own protection state: a protection level from L1 to L4, a bounded process policy allowlist, denied read/write counters, and a pending authorization queue.

Processes are identified by their full image path. If the image path cannot be resolved, higher protection levels treat the access as denied by default. A policy entry can carry a read-only flag.

When a request misses the allowlist at L2 or L3, it is queued for a bounded wait. The driver never displays UI. ESO 2.0 Studio polls the queue, presents its own prompt, and submits an allow, deny, or read-only decision. Detach and offline cancel queued requests and wake waiters. Policy operations use a separate lock from disk I/O so a blocked authorization wait does not stall policy commands.

### Enforcement scope

Protection checks run on direct control-device read/write requests. Reads and writes through a mounted volume pass through `disk.sys` in the System context and require a separate minifilter or volume-level mechanism to attribute them to an originating user process. L1-L4 are therefore a direct-access guard for the control-device path, not a complete volume-level access-control system.

## 5. Security boundaries and known limitations

- **Test signing only.** The driver is intended for isolated test VMs. Production deployment would require proper signing and a privilege review.
- **Permissive control-device security descriptor.** The current prototype does not enforce a production-grade access policy on its control interface. Tighten it before multi-user or production use.
- **Trusted caller.** The XTS key is supplied by a trusted user-mode Studio process. The control interface must not be exposed to untrusted users.
- **Volume I/O attribution.** Mounted-volume I/O arrives from the System context; process allowlists are meaningful only on the direct control-device path unless a minifilter is added.
- **No crash-consistency guarantee.** Power-loss and crash-consistency testing has not been performed. Partial-sector writes perform read-modify-write and are sensitive to interrupted writes.
- **No automated runtime CI.** Build verification is scripted, but runtime checks are manual in the validation VM.

## 6. Validation environment

- **Virtualization:** VMware Workstation 17.5.1, virtual hardware version 21.
- **Guest OS:** Windows 10 x64.
- **Build validation:** Visual Studio 2022 with WDK 10.0.26100.0 completed an x64 build with 0 warnings and 0 errors.
- **Runtime checks:** Manual checks in a test-signing VM cover service start/stop, container attach/detach, sector reads and writes, protection levels, and the authorization queue.

## 7. Documentation and license

This architecture summary and all documentation on this branch are licensed under the MIT License. The New Path M1 driver source under `StorportC-M1/` is licensed under GPL-3.0-only (see [LICENSE-GPL-3.0](../../LICENSE-GPL-3.0)); the `EsoXtsDisk` driver implementation is not present on this branch and is GPL-3.0-only when distributed separately. See [LICENSING.md](../../LICENSING.md).