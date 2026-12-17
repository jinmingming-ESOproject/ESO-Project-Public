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
| PowerShell | Windows PowerShell 5.1-compatible scripts |

## Release build

| Project | Configuration | Result |
| --- | --- | --- |
| `src\Eso.Studio\Eso.Studio.csproj` | Release, x64 | 0 warnings, 0 errors |

## Automated tests

Run from the repository root:

```powershell
dotnet test tests\Eso.Tests\Eso.Tests.csproj -c Release --nologo
```

| Test project | Result |
| --- | --- |
| `tests\Eso.Tests` | 18 passed, 0 failed |

Coverage summary: read/write key roles and wrong-key rejection, UiSpec manifest stored outside payload, ISO roundtrip and streaming ISO pack/write, VHD/VHDX header/BAT/atomic-replace behavior, random-access virtual index, and host-protocol roundtrip including host-defined UI fields.

## Functional checks

| Area | Method | Result |
| --- | --- | --- |
| Studio release build | `dotnet build -c Release -p:Platform=x64` | Passed |
| Classic container, ISO and VHD/VHDX tests | `Eso.Tests` | Passed |
| VHD dynamic container | `Eso.Tests` | Passed |
| ISO container, COW write layer, stream-iso mode | `Eso.Tests` | Passed |
| Random-access virtual index and host protocol | `Eso.Tests` | Passed |
| Manager key and recovery key UI | Manual Studio check | Not part of automated tests |

## Notes

- Validation covers the ESO 1.0 source tree on the `main` branch only. ESO 2.0, the frozen WDK driver reference, and UltraZip are validated separately on the `v2`, `wdk-driver`, and `ultrazip` branches. The public `v2-driver` branch is documentation-only and contains no driver build.
- GUI interaction, WinFsp installation, and real disk-mount operations depend on the host configuration and are listed as manual checks where not covered by unit tests.