# Licensing — EsoXtsDisk documentation and New Path M1 source (`v2-driver`)

This branch contains documentation for `EsoXtsDisk` and the frozen New Path Storport M1 proof-of-concept source under `StorportC-M1/`. It does not contain the `EsoXtsDisk` driver implementation, later New Path milestones (M2+), binaries, certificates, or build outputs.

## Documentation scope (MIT)

All documentation on this branch — `README.md`, `README.zh-CN.md`, `StorportC-M1/README.md`, `StorportC-M1/README.zh-CN.md`, `LICENSE.md`, `LICENSING.md`, and `docs/**` — is licensed under the **MIT License**. The full license text is in [LICENSE.md](LICENSE.md).

## New Path M1 driver source scope (GPL-3.0-only)

All files under `StorportC-M1/` — `EsoXtsStorM1/EsoXtsStorM1.c`, `EsoXtsStorM1/EsoXtsStorM1.h`, `EsoXtsStorM1/EsoXtsStorM1.inf`, `EsoXtsStorM1/EsoXtsStorM1.vcxproj`, and `build-m1.ps1` — are licensed under **GNU GPL v3.0 only** (`GPL-3.0-only`; full license text in [LICENSE-GPL-3.0](LICENSE-GPL-3.0)).

Recipients may copy, modify, and redistribute the M1 driver source under GPL-3.0-only; distributing the driver or a modified version requires providing the complete corresponding source under GPL-3.0-only and preserving the license terms. Closed-source redistribution of the M1 driver source is not allowed.

The MIT license on this branch's documentation does not change the license of the M1 driver source.

## EsoXtsDisk driver implementation scope (GPL-3.0-only)

The `EsoXtsDisk` driver implementation is not present on this branch. When the driver source or a build made from it is distributed, it is licensed under **GNU GPL v3.0 only** (`GPL-3.0-only`). Recipients may copy, modify, and redistribute the driver under GPL-3.0-only; distributing the driver or a modified version requires providing the complete corresponding source under GPL-3.0-only and preserving the license terms. Closed-source redistribution of the driver implementation is not allowed.

The MIT license on this branch's documentation does not change the license of the `EsoXtsDisk` driver implementation.

## Notes

- GPL-3.0 is a copyleft license, not an AGPL-style network license. Operating a driver privately does not by itself trigger source disclosure; distributing the driver or a modified version does.
- The New Path M1 snapshot is a proof-of-concept baseline. Later milestones (M2–M6) are not published on this branch and are not covered by this branch's source layout.
- The frozen WDK `EsoDisk` skeleton on `wdk-driver` and `main` is a separate historical component and is not covered by this branch's scope.
- Versions of ESO components previously released under Apache-2.0 remain under Apache-2.0 for existing recipients; that grant cannot be revoked retroactively. Current driver implementation and future commits use GPL-3.0-only for core driver code.