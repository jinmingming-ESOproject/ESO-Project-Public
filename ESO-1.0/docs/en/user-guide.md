# User Guide

**English** | [简体中文](../zh/user-guide.md)

## 1. Build and launch

ESO 1.0 is a source edition for Windows 10/11 x64. Build it with .NET SDK 9:

```powershell
dotnet build src\Eso.Studio\Eso.Studio.csproj -c Release -p:Platform=x64
dotnet build src\Eso.Cli\Eso.Cli.csproj -c Release
```

Run `Eso.Studio.exe` to open the graphical client, or use the built `eso` CLI for scripted operations. The container host template is built from `src\Eso.Host\Eso.Host.csproj`.

## 2. Create or open a container

1. Click **New container**.
2. Choose the payload type:
   - **VHD / VHDX** — dynamic virtual disk; set capacity and create.
   - **ISO** — select a source folder and optionally enable the COW write layer and low-memory streaming ISO mode.
3. Provide a read key and a write key (they must differ). A recovery key is optional; it can be generated from mouse-path sampling and is read-only.
4. Keep the `Eso.Host.exe` host template available. For CLI creation, pass `--stub <Eso.Host.exe>` if the template is not next to the tool.
5. After creation, the client opens the container. For VHD/VHDX, initialize and format the disk in Windows Disk Management if needed, then refresh.

## 3. Keys and roles

| Key | Capabilities |
| --- | --- |
| Read key | List, preview, export files; write actions are rejected |
| Write key | Import, create, rename, delete, and save back to `.eso` |
| Recovery key | Read-only recovery if read/write keys are lost |

All keys unwrap the same data encryption key; role separation is enforced by the host and Studio software layer. Store recovery files separately from the container.

## 4. Main window

- Folder tree on the left, content preview and editor on the right.
- Preview supports Markdown, text, CSV, images, audio/video, and HTML according to the client preview handlers.
- Import/export, rename, delete, and **Save to ESO** require a write key.
- Saving repacks the volume and atomically replaces the original `.eso`; the running host is launched from a copied host prefix, so replacement is safe.

## 5. Virtual folder (WinFsp)

- A read-only virtual directory can be mounted under `<container>.eso.files` without assigning a drive letter.
- Reads are served through `EsoRandomAccessVolume` with on-demand AES-GCM decryption and a bounded block cache; the full plaintext image is not materialized.
- Write operations on the virtual folder are rejected with a write-protected error. To edit, use Studio and save back to `.eso`.
- WinFsp 2.x must be installed for this feature.

## 6. Local API

Studio exposes a loopback-only local HTTP API on `127.0.0.1:45800` (falling back to `45801–45811`) while a container is unlocked. Requests require both `X-ESO-Api-Key` (installation API key stored in `data\api-key.txt` inside the application directory) and `X-ESO-User-Key` (the container key).

Endpoints: `GET /health`, `GET /v1/volume`, `GET /v1/list`, `GET /v1/read`, `PUT /v1/write`, `POST /v1/mkdir`, `POST /v1/delete`, and `POST /v1/save`. Write endpoints require a write role.

## 7. Command-line interface

```text
eso create  --source <directory> --out <file.eso> --read-key <key> --write-key <key>
            [--recovery-key <key>] [--stub <Eso.Host.exe>] [--label <label>]
            [--iterations <count>] [--ui <ui.json>] [--write-layer] [--stream-iso]
eso create-image --out <file.eso> --size-mb <64-2048> --read-key <key> --write-key <key>
            [--vhdx] [--recovery-key <key>] [--stub <Eso.Host.exe>] [--label <label>]
            [--ui <ui.json>]
eso info    <file.eso>
eso verify  <file.eso> --key <key>
eso extract <file.eso> --key <key> --out <directory>
eso decrypt <file.eso> --key <key> --out <file.iso|file.vhd|file.vhdx>
```

`extract` expects an ISO payload; for VHD/VHDX containers use `decrypt` to obtain the disk image.

## 8. Known limits

- Host protocol reads are limited to 8 MB per file; larger Studio reads use `Materialize`.
- ISO volume limit is 1.5 GB; single file limit is 2 GB; single write limit is 16 MB.
- ISO without a write layer stays read-only even with a write key.
- Virtual folders are read-only.
- Unlock roles are software-enforced; read and write keys unwrap the same DEK.
- Only open containers from trusted sources, especially if a container defines a `mode=host` UI manifest.