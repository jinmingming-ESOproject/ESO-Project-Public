# Build and Installation

**English** | [简体中文](../zh/build-and-install.md)

## 1. Toolchain

| Component | Requirement |
| --- | --- |
| OS | Windows 10/11 x64 |
| .NET | .NET SDK 9 (`net9.0`, `net9.0-windows`) |
| Driver build | Not required for ESO 2.0; the public `v2-driver` branch contains documentation only, and driver source/build scripts are distributed separately |
| Installer | Inno Setup 6 (`ISCC.exe`) |
| Runtime extras | WinFsp 2.x MSI, `qemu-img.exe` under `installer\redist\qemu` |

## 2. Build the solution

From the repository root:

```powershell
dotnet build src\Eso.Studio\Eso.Studio.csproj -c Release -p:Platform=x64
dotnet build src\Eso.Host\Eso.Host.csproj -c Release
dotnet build src\Eso.Cli\Eso.Cli.csproj -c Release
```

Run tests:

```powershell
dotnet test tests\Eso.Tests\Eso.Tests.csproj -c Release --nologo
$env:ESO_QEMU_IMG = "<path to qemu-img.exe>"
dotnet test tests\Eso.Studio.Tests\Eso.Studio.Tests.csproj -c Release --nologo
```

`Eso.Studio.Tests` includes QCOW2 export tests that require `qemu-img.exe`; when the environment variable is unset the locator searches the app `redist` folder and PATH.

## 3. Kernel drivers (optional)

> **⚠️ Legacy driver / security warning:** The released 2.0.1 installer and the V2 driver path bundle the old `EsoXtsDisk` WDM driver build `0.1.0.194` (2026-11-22), older than the current maintained driver line. This old driver has serious security risks and known problems: test-signing/self-signed installation only, overly permissive control-device permissions (`D:(A;;GA;;;WD)`), incomplete volume-level access control, and no crash-consistency guarantees. **Do not install it on production machines; use it only in a recoverable test VM.**

> **WDK status: frozen (not deprecated).** The historical WDK/EsoDisk driver is a frozen snapshot (no further updates, not deprecated). It has been moved out of this branch and is kept frozen on the `wdk-driver` branch (branched from `v2`) and in `main`'s `driver/` directory. ESO 2.0 does not require a WDK toolchain.

The public **`v2-driver`** branch contains redacted architecture documentation only; driver source, the Visual Studio project, and `build-driver.ps1` are distributed separately. ESO 2.0 consumes the unsigned binary package (`EsoXtsDisk.sys` + `EsoXtsDisk.inf`), which is **not stored on this branch**. To build an installer that supports driver enablement, use a release package (or build from the separately distributed driver source) and place those two files under `driver\xts\unsigned\`. The `install-xts-driver.ps1` script signs and installs them locally; see `driver\xts\README.md`.
## 4. Build the unified package

1. Place `qemu-img.exe` and its DLLs under `installer\redist\qemu`, and `WinFsp-2.1.25156.msi` plus `README-WinFsp.md` under `installer\redist`. If driver enablement is wanted in the package, place the unsigned `EsoXtsDisk.sys` and `EsoXtsDisk.inf` under `driver\xts\unsigned`.
2. Publish the host and the self-contained Studio client:

```powershell
dotnet publish src\Eso.Host\Eso.Host.csproj -c Release -r win-x64 -o build\host
dotnet publish src\Eso.Studio\Eso.Studio.csproj -c Release -r win-x64 --self-contained true `
  -o build\Unified -p:EsoEdition=Unified
Copy-Item build\host\Eso.Host.exe build\Unified\
```

3. Optionally copy `redist`, `branding`, `docs`, and `tools` as arranged by `tools\build-editions.ps1`.
4. Compile the installer:

```powershell
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" installer\EsoStudio.Unified.iss
```

Output: `build\installer\ESO-Studio-Setup-2.0.1.exe`. The unified script also produces a ZIP and `SHA256SUMS.txt`. `tools\build-editions.ps1` automates the same steps; if `.tmp\nuget.config` exists it is passed to `dotnet restore` for offline package sources, otherwise normal NuGet restore is used.

## 5. Installation behavior

- Installs to the standard Program Files location; requires administrator rights.
- Registers `.eso`, `.eso2`, `.eso3`, `.esox`, `.esokey` associations (in the unified installer).
- Copies the unsigned driver only to `<install dir>\driver\xts\unsigned`. It does **not** write to `System32\drivers`, creates no service, and does not enable test signing.
- Installs bundled WinFsp and keeps bundled `qemu-img` under `redist`.
- Uninstalling the application does not automatically remove a manually installed `EsoXtsDisk` service or driver files in `System32\drivers`; remove them explicitly if no longer needed.

## 6. Manual driver enablement

After installation, either use **Enable driver manually** in Studio or run as administrator:

```powershell
powershell -ExecutionPolicy Bypass -File "<install dir>\driver\xts\install-xts-driver.ps1"
```

Prerequisites: test signing enabled and Secure Boot disabled. The script refuses to continue when prerequisites are not met because loading an improperly signed kernel driver can cause a blue screen or `0xC0000428` at boot.

## 7. Reproducibility notes

- The Studio self-contained publish includes the .NET runtime and WPF dependencies; host publish is framework-dependent in scripts and produces `Eso.Host.exe`.
- Test artifacts under `bin`/`obj` and build outputs under `build` are generated locally and should not be committed.
- Third-party binaries (`qemu-img`, WinFsp MSI) are not part of the source repository unless explicitly added under `installer\redist`; keep their licenses with the redistribution.