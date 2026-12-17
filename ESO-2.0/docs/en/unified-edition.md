# Unified Edition

**English** | [简体中文](../zh/unified-edition.md)

## 1. What the unified edition is

The unified edition (`EsoEdition=Unified`, installed by `installer\EsoStudio.Unified.iss`) merges the former image (A), writable (B), and read-only (C) feature sets into one `Eso.Studio.exe`. Instead of installing three separate clients, the unified client opens classic `.eso` containers and ESOX disks (`.eso2` / `.eso3` / `.esox`) in the same window.

## 2. Capability overview

| Area | Unified edition behavior |
| --- | --- |
| Classic `.eso` payloads | ISO, VHD, VHDX in one client |
| Key roles | Read key, write key, mouse-path recovery key; `.esokey` envelopes and QR codes for ESOX |
| ESOX disks | Create/open ESO2 (32-bit LBA) and ESO3 (64-bit LBA); attach through `EsoXtsDisk`; format in Windows Disk Management |
| Virtual mounts | WinFsp read-only virtual folder for classic containers; kernel disk attach for ESOX |
| Online save | VHD/VHDX save back to `.eso` with atomic replacement |
| Read protection | L1–L4 levels, whitelist, authorization queue; background authorization host stays in tray |
| Driver management | Start/stop/start-type/test-signing/kernel-debug actions, manual driver installation and repair, persistent self-signed risk banners |
| Driverless export | User-mode read-only decryption to VHD/VHDX/IMG/QCOW2 with `.meta.json` sidecar |
| Persistent mounts | Per-user DPAPI entries and AtLogOn task for ESO2/ESO3; classic `.eso` reopens last container on next start |
| Local API | Loopback HTTP API on ports 45800–45811 with two-factor headers |
| Localization | Chinese and English UI and installer |
| File associations | `.eso`, `.eso2`, `.eso3`, `.esox`, `.esokey` |

## 3. Bundled third-party runtime

The unified package places third-party tools in `<install dir>\redist`:

- `qemu-img.exe` and its DLLs for QCOW2 export.
- WinFsp MSI (`WinFsp-2.1.25156.msi`) and `README-WinFsp.md`.

The installer keeps the `redist` folder during upgrades and uninstall so user-installed runtime dependencies are not silently lost.

## 4. Behavior after reboot

- The last opened classic container path is saved in `data\last-container.txt`; if present, the next launch automatically opens that path (an unprotected shell; the key is not saved unless a persistent mount entry exists).
- ESO2/ESO3 volumes registered for persistent mount are re-attached after user logon by `Eso.Studio.exe --persist-mount`. Already-mounted containers with a drive letter are reported rather than prompted again; attached-but-unformatted volumes still open the ESOX window.
- Restoring before logon or during lock screen is not implemented.

## 5. Relationship to specialized edition scripts

`installer` keeps legacy `EsoStudio.Image.iss`, `EsoStudio.Writable.iss`, and `EsoStudio.ReadOnly.iss` scripts for building A/B/C variants from their own output directories. They share the same core code but different default feature gates and install directories. New deployments should use the unified edition.

## 6. Upgrade and uninstall notes

- Upgrading keeps `data\` (API key, authorization whitelist, persistent entries, driver risk acknowledgment) and `redist`.
- The installer does not install the kernel driver automatically; manual enablement is required and remains the user's responsibility.
- Uninstalling does not stop or delete a manually installed `EsoXtsDisk` service. Disable the service, reboot, and delete it manually if it is no longer needed.