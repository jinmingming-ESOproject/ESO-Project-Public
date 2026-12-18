# User Guide

**English** | [简体中文](../zh/user-guide.md)

## 1. Requirements

- Windows 10/11 x64.
- .NET SDK 9 to build from source (the release installer is self-contained).
- Administrator rights only for installing drivers or file associations.
- WinFsp 2.x for classic `.eso` virtual-folder mounts; `qemu-img.exe` (bundled under `redist` in the unified package) for QCOW2 export.
- Test signing enabled and Secure Boot disabled only if you choose to install the self-signed `EsoXtsDisk` kernel driver.

## 2. Classic `.eso` containers

1. Click **New container**.
2. Choose an ISO source folder or a dynamic VHD/VHDX disk; set capacity if applicable.
3. Enter a read key and a different write key; optionally generate a mouse-path recovery key.
4. Open the container with a key:
   - Read key: browse, preview, export.
   - Write key: import, create, rename, delete, and **Save to ESO**.
5. Virtual folder: mount the read-only WinFsp directory `<container>.eso.files`; writes are rejected by design.
6. Save repacks the volume and atomically replaces the `.eso`; the running host is launched from a copied host prefix.

## 3. ESOX disks: ESO2 / ESO3

### 3.1 Create

1. Click **New ESOX disk**.
2. Choose format:
   - **ESO2** — 32-bit LBA, `.eso2`, practical capacity up to 2 TiB.
   - **ESO3** — 64-bit LBA, `.eso3`, for larger disks.
3. Set capacity, sector size (default 4096; 512/4096 recommended for Windows formatting), and block size (default 1 MiB).
4. A random 32-byte DEK is generated. Save it or export it as a `.esokey` key file or QR code; losing the DEK loses the disk.
5. The container is created sparse: only headers and allocation table are written; data blocks are allocated on demand.

### 3.2 Open, attach, and format

1. Click **Open container** or drag `.eso2` / `.eso3` / `.esox` into the window.
2. The dialog shows format, LBA width, capacity, sector size, block size, and sparse status.
3. Enter the 64-hex-character DEK, or load a `.esokey` file / QR image, then click **Mount disk**.
4. If the disk is new, open **Disk Management**, initialize it (GPT or MBR), create and format a volume.
5. The disk appears as an `ESOBUS\GenDisk` child device and is enumerated as a normal SCSI disk. Detach with **Unmount**; use **Unmount PDO** if the device node must be removed from the device tree.

### 3.3 Kernel driver installation

The installer copies the unsigned driver to `<install dir>\driver\xts\unsigned` only; it does **not** copy to `System32\drivers` or create a service. To enable mounting:

1. Back up important data. Prefer a test machine or VM.
2. Enable test signing (`bcdedit /set testsigning on`) and disable Secure Boot in UEFI if required; reboot.
3. In Studio open **ESO2 / ESO3 Disk → Enable driver manually**, or run `driver\xts\install-xts-driver.ps1` as administrator.
4. The script generates or reuses a local certificate `CN=ESO Studio Local Driver`, signs the driver, copies it to `System32\drivers`, creates the `EsoXtsDisk` service, and starts it.

Warnings:

- The driver is self-signed, not signed by Microsoft or a public CA. Signature presence does not prove absence of bugs or malicious code; the driver runs with kernel privileges.
- Test signing lowers boot integrity and allows other test-signed drivers to load.
- If the system fails to boot, use WinRE/Safe Mode to disable and delete the service (see the driver README recovery steps).
- To remove: `sc.exe stop EsoXtsDisk` may return 1052 (no hot stop); set the service to disabled, reboot, then delete.

### 3.4 Read protection levels and authorization

Studio exposes L1–L4 read protection for attached ESOX disks. Levels control how reads by other processes are handled: allowed, prompted, or denied. When a request is blocked, the driver queues an authorization request; Studio shows a prompt and records an allow/deny decision and optional whitelist entry. Closing the Studio window while the driver is running keeps the background authorization host in the tray.

The driverless export mode does not load the driver and therefore does not apply L1–L4 protection, whitelists, or authorization prompts.

### 3.5 Persistent mount after logon

1. In the ESO2/ESO3 window, check **Auto-mount after restart**.
2. The DEK and mount options are stored for the current user with DPAPI.
3. A per-user scheduled task runs `Eso.Studio.exe --persist-mount` at logon with highest privileges, starts the driver, and re-attaches registered containers without a window.
4. Unchecking removes the persistent entry and task; **Unmount** detaches only the current session.
5. This restores volumes after user logon, not before logon or during lock screen.

### 3.6 `.esokey` key files and QR codes

- Export from the new-disk dialog or key management: the envelope is protected by a user-supplied password and contains the DEK and key ID.
- Import by file or QR image; Studio decrypts the envelope and validates the DEK against the container key check.
- Store key files separately from containers and never place them together in backups accessible to others.

### 3.7 Driverless emergency export

When the driver is missing or cannot load, **Driverless read-only decrypt** decrypts sectors in user mode:

- Whole-volume export: ESO2 with 512-byte sectors defaults to dynamic VHD; ESO2 with 4096-byte sectors and ESO3 default to VHDX; IMG and QCOW2 are also available. Unsupported sector sizes export only to IMG/QCOW2.
- IMG/QCOW2 export creates a `.meta.json` sidecar recording virtual size, logical/physical sector size, block size, source container, and creation time. QCOW2 uses bundled `qemu-img.exe` in two stages (RAW, then conversion) and does not preserve ESOX sector semantics without the sidecar.
- Export requires extra space (~2× allocated blocks for QCOW2 plus 64 MiB); FAT32 is rejected, and IMG requires NTFS/ReFS.
- Exported plaintext is no longer protected by ESO and is not subject to L1–L4 policy.

## 4. Local API

Studio runs a loopback-only HTTP API on `127.0.0.1:45800` (falling back to `45801–45811`) while a classic container is unlocked. Requests need `X-ESO-Api-Key` (from `<app dir>\data\api-key.txt`) and `X-ESO-User-Key`. Endpoints: `GET /health`, `/v1/volume`, `/v1/list`, `/v1/read`, `PUT /v1/write`, `POST /v1/mkdir`, `/v1/delete`, `/v1/save`.

## 5. Command-line interface

```text
eso create  --source <dir> --out <file.eso> --read-key <key> --write-key <key>
            [--recovery-key <key>] [--stub <Eso.Host.exe>] [--label <label>]
            [--iterations <n>] [--ui <ui.json>] [--write-layer] [--stream-iso]
eso create-image --out <file.eso> --size-mb <64-2048> --read-key <key> --write-key <key>
            [--vhdx] [--recovery-key <key>] [--stub <Eso.Host.exe>] [--label <label>]
            [--ui <ui.json>]
eso info <file.eso> | verify <file.eso> --key <key> | extract <file.eso> --key <key> --out <dir>
eso decrypt <file.eso> --key <key> --out <file.iso|file.vhd|file.vhdx>
```

The CLI addresses classic `.eso` containers. ESO2/ESO3 disks are created through Studio (or its XTS libraries); driverless export is available from the Studio dialog.

## 6. Editions and data locations

- Unified edition includes ISO/VHD/VHDX/ESO2/ESO3 and ESOX mounting in one client.
- Older A/B/C edition installers exist in `installer` for image, writable, and read-only builds; see [Unified Edition](unified-edition.md) for differences.
- `data\` inside the application directory stores recent container path, API key, authorization whitelist, persistent mount entries, and driver risk acknowledgment. Remove it before handing over a machine.

## 7. Troubleshooting

| Symptom | Action |
| --- | --- |
| Driver not installed / limited | Install manually as in section 3.3; confirm test signing reboot took effect. |
| `0xC0000428` on driver load | Signature/test signing not ready; do not force load. |
| Driver window reports service marked for deletion | Reboot, then repair/install. |
| Disk attached but no disk in Disk Management | Check bus state; Studio tries to recover a disabled bus device with `pnputil /restart-device`. If still missing, unmount PDO, reboot, retry. |
| `sc stop` returns 1052 | No hot stop control; disable start type, reboot, then delete/reinstall. |
| Wrong `.esokey` or QR | Verify password, QR image quality, and that the key belongs to this container. |
| Export fails with insufficient space | Free space (QCOW2 needs roughly twice allocated blocks plus 64 MiB) and use NTFS/ReFS for IMG. |