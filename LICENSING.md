# Licensing — EsoXtsDisk public documentation branch (`v2-driver`)

This branch is a documentation-only branch. It contains no driver source code, headers, INF files, project files, build scripts, installation scripts, binaries, or certificates.

## Documentation scope (MIT)

All documentation on this branch — `README.md`, `README.zh-CN.md`, `LICENSE.md`, `LICENSING.md`, and `docs/**` — is licensed under the **MIT License**. The full license text is in [LICENSE.md](LICENSE.md).

## Driver implementation scope (GPL-3.0-only)

The `EsoXtsDisk` driver implementation is not present on this branch. When the driver source or a build made from it is distributed, it is licensed under **GNU GPL v3.0 only** (`GPL-3.0-only`). Recipients may copy, modify, and redistribute the driver under GPL-3.0-only; distributing the driver or a modified version requires providing the complete corresponding source under GPL-3.0-only and preserving the license terms. Closed-source redistribution of the driver implementation is not allowed.

The MIT license on this branch's documentation does not change the license of the driver implementation.

## Notes

- GPL-3.0 is a copyleft license, not an AGPL-style network license. Operating the driver privately does not by itself trigger source disclosure; distributing the driver or a modified version does.
- The frozen WDK `EsoDisk` skeleton on `wdk-driver` and `main` is a separate historical component and is not covered by this branch's scope.
- Versions of ESO components previously released under Apache-2.0 remain under Apache-2.0 for existing recipients; that grant cannot be revoked retroactively. Current driver implementation and future commits use GPL-3.0-only for core driver code.