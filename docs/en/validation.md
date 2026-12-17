# Validation

**English** | [简体中文](../zh/validation.md)

## Environment

| Item | Value |
| --- | --- |
| Hypervisor | VMware Workstation 17.5.1 |
| Virtual hardware version | 21 |
| Guest OS | Windows 10 x64 |
| Target frameworks | `net9.0`, `net9.0-windows` |
| SDK used for reproduction | .NET SDK 10.0.101 |
| Kernel driver | `EsoXtsDisk` WDM kernel bus driver (documentation on public `v2-driver`; implementation distributed separately), test-signed locally when enabled |
| QCOW2 tool | `qemu-img.exe`, passed through `ESO_QEMU_IMG` for tests |

## Release build

| Project | Configuration | Result |
| --- | --- | --- |
| `src\Eso.Studio\Eso.Studio.csproj` | Release, x64, warnings as errors | 0 warnings, 0 errors |

## Automated tests

Run from the repository root:

```powershell
dotnet test tests\Eso.Tests\Eso.Tests.csproj -c Release --nologo
$env:ESO_QEMU_IMG = "<path to qemu-img.exe>"
dotnet test tests\Eso.Studio.Tests\Eso.Studio.Tests.csproj -c Release --nologo
```

| Test project | Result | Notes |
| --- | --- | --- |
| `tests\Eso.Tests` | 18 passed, 0 failed | Classic container, ISO/VHD/VHDX, virtual index, host protocol tests |
| `tests\Eso.Studio.Tests` | 26 passed, 0 failed | Driverless export, export target policy, esokey layout, qemu-img locator/runner; QCOW2 tests need `ESO_QEMU_IMG` |

Coverage summary: classic key roles, ISO/VHD/VHDX payloads and host protocol (`Eso.Tests`); Studio driverless export layout, export target policy, VHD/VHDX/sparse RAW/QCOW2 export planners and runners, `.esokey` dialog layout, and `qemu-img` locator/runner (`Eso.Studio.Tests`).

## Functional checks

| Area | Method | Result |
| --- | --- | --- |
| Studio Release build | `dotnet build -c Release -p:Platform=x64 -warnaserror` | Passed |
| Classic container create/open/save | `Eso.Tests` + manual Studio | Passed |
| ESO2/ESO3 create, header parse, XTS read/write | Manual VM check with Studio | Not covered by current automated suite |
| Driverless export: VHD/VHDX/IMG/QCOW2 planning and QCOW2 conversion | `Eso.Studio.Tests` | Passed |
| `.esokey` export/import dialog layout | `Eso.Studio.Tests` | Passed |
| Kernel driver attach/detach and real SCSI I/O | Manual VM check with `EsoXtsDisk` | Depends on test signing and secure boot state |
| L1–L4 protection prompts and authorization queue | Manual VM check | Feature-level verification in VM |
| Persistent mount after logon | Manual VM check with scheduled task | Confirmed restore after user logon |
| GUI rendering and DPI/layout | Manual Studio check | Not fully automated |

## Notes

- Kernel driver verification requires a disposable test VM with test signing enabled. Do not install a self-signed kernel driver on production machines.
- GUI automation is limited to layout/XAML and helper tests; interactive dialogs, UAC prompts, disk management, and real reboot flows are manual checks.
- Validation covers the ESO 2.0 source tree on the `v2` branch only; classic 1.0, UltraZip, and the frozen WDK driver reference are validated separately on the `main`, `ultrazip`, and `wdk-driver` branches. The public `v2-driver` branch is documentation-only and contains no driver build.