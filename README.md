# EsoXtsDisk — ESO 2.0 Raw XTS Disk Driver (Driver Documentation and New Path M1 Source)

**English** | [简体中文](README.zh-CN.md)

`EsoXtsDisk` is the maintained Windows kernel driver component for ESO 2.0 raw XTS containers (`.eso2` / `.eso3`). It exposes an attached encrypted container as a disk device under the Windows storage stack, while ESO 2.0 Studio manages attach/detach operations and access-protection policy.

> **Branch contents.** This public `v2-driver` branch contains documentation for `EsoXtsDisk` plus the frozen New Path Storport M1 driver source under [`StorportC-M1/`](StorportC-M1/README.md) (version 0.2.3.13, GPL-3.0-only). It does not contain the `EsoXtsDisk` driver source, later New Path milestones (M2+), binaries, certificates, or build outputs.

> **The `EsoXtsDisk` line and the New Path line are separate.** The documents below cover the released `EsoXtsDisk` line only. ESO 2.0 also has a New Path Storport research line (`EsoXtsBus` KMDF virtual bus + `EsoXtsStorM1` Storport miniport, milestones M1/M2/M3; M4 authorization and read protection, M5 install/signing/rollback, and M6 acceptance are planned, not implemented). The frozen M1 proof-of-concept source is published on this branch under [`StorportC-M1/`](StorportC-M1/README.md); M2–M6 source is not published. It has no `\\.\EsoXtsDisk*` control devices, no `0x0022xxxx` IOCTLs and no L1–L4 protection or authorization queue; the M1 control plane is the miniport `SRB_IO_CONTROL` diagnostic interface (`ControlCode = 1`), and later milestones add the bus MOUNT/UNMOUNT. It is not shipped in any release; none of the device names, IOCTLs or protection model described here apply to it.

## Branch lineage

```text
main (ESO 1.0)
├── ultrazip (UltraZip entertainment project)
└── v2 (ESO 2.0)
    ├── v2-driver (this branch — EsoXtsDisk documentation + public New Path M1 driver source)
    └── wdk-driver (frozen initial WDK EsoDisk driver, not deprecated)
```

This branch is a child of `v2`. `wdk-driver` is a sibling branch from `v2` holding the frozen initial WDK `EsoDisk` reference; it is frozen, not deprecated. ESO 2.0 Studio, the container libraries, and the CLI live on `v2`.

## Role in ESO 2.0

ESO 2.0 raw containers are XTS-encrypted block containers. Unlike ESO 1.0 `.eso` containers, they are not mounted through a user-mode PE loader. ESO 2.0 Studio attaches a container to `EsoXtsDisk`, and the driver presents the decrypted view as a disk in the Windows storage stack.

The driver is a WDM bus driver. Its public design model is:

- a control interface used by ESO 2.0 Studio for attach/detach and protection commands;
- a PnP bus object that owns child disk devices;
- child disk PDOs consumed by the Windows storage stack when a container is attached.

The driver does not create a volume by itself, and it never displays UI. Pending authorization requests are surfaced by ESO 2.0 Studio.

## Runtime model

- **Attach:** Studio supplies the container path and XTS key over the control interface. The driver validates the container header, opens the backing file, and applies a read-only attachment by default.
- **Storage exposure:** Attaching creates a child disk device and reports a bus-relations change so the Windows storage stack enumerates it as a disk. Detach is a hard-removal path; offline is a soft logical detach that keeps the child device and backing handle alive.
- **Read/write path:** Sector reads are decrypted in the kernel with AES-XTS. Full-sector writes are encrypted and written directly; partial-sector writes use read-modify-write. Writes on a read-only attachment fail with access denied, and a read-only policy entry reports write protection.
- **Keys:** Key material stays in kernel memory only while an attachment is active and is cleared on detach, offline, and unload.
- **Flush:** Flush requests reach the backing file so cached writes can be committed.
- **Protection:** Each control device keeps its own protection level (L1-L4), a process policy allowlist, denied-access counters, and a pending authorization queue. Studio polls the queue, presents its own prompt, and submits the decision.

Protection checks apply to the direct control-device path. Reads and writes through a mounted volume pass through `disk.sys` in the System context and require a separate minifilter or volume-level mechanism to attribute them to an originating user process. L1-L4 should therefore be understood as a direct-access guard, not a complete volume-level access-control system.

## Validation environment

- **Virtualization:** VMware Workstation 17.5.1, virtual hardware version 21.
- **Guest OS:** Windows 10 x64.
- **Build validation:** Visual Studio 2022 with WDK 10.0.26100.0 completed an x64 build with 0 warnings and 0 errors.
- **Runtime checks:** Manual checks in a test-signing VM cover service start/stop, container attach/detach, sector reads and writes, protection levels, and the authorization queue.
- **Automation:** Kernel-mode runtime behavior currently has no automated CI.

## Security boundaries

- The driver is intended for isolated test VMs with test signing enabled. It does not have a production attestation signature.
- The current prototype uses a permissive control-device security descriptor. Tighten it before any multi-user or production use.
- The raw XTS key is supplied by a trusted ESO 2.0 Studio process. The control interface must not be exposed to untrusted processes.
- Protection levels and the authorization queue cover the direct control-device path; mounted-volume I/O arrives from the System context.
- Crash-consistency and power-loss behavior have not been validated. Partial-sector writes use read-modify-write and may be sensitive to interrupted writes.

## New Path Storport M1 source

The frozen M1 snapshot of the New Path Storport miniport is included under [`StorportC-M1/`](StorportC-M1/README.md). M1 is a RAM-backed 16 MiB proof-of-concept with no XTS encryption and no container support; see its README for capabilities, source hashes, build notes, and test-VM-only warnings. It is a different driver line from `EsoXtsDisk`.

## Documentation and license

- [Architecture overview (English)](docs/en/architecture.md)
- [架构说明（中文）](docs/zh/architecture.md)
- [New Path M1 driver (English)](StorportC-M1/README.md)
- [新路径 M1 驱动（中文）](StorportC-M1/README.zh-CN.md)
- [Licensing scope](LICENSING.md)
- [MIT License text](LICENSE.md)
- [GPL-3.0-only License text](LICENSE-GPL-3.0)

Documentation in this branch is licensed under the MIT License. The New Path M1 driver source and build script under `StorportC-M1/` are licensed under GPL-3.0-only. The `EsoXtsDisk` driver implementation is not present on this branch; when distributed separately, it is licensed under GPL-3.0-only.