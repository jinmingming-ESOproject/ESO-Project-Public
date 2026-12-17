# Licensing — EsoDisk (`wdk-driver`)

This branch contains two license scopes. Both reference texts are included at the repository root: `LICENSE` (MIT) and `LICENSE-GPL-3.0` (GNU General Public License v3.0).

## GPL-3.0-only scope

The following files are licensed under **GNU GPL v3.0 only** (`GPL-3.0-only`):

| Path | Contents |
| --- | --- |
| `EsoDisk/**` | Frozen driver source, header, INF, Visual Studio project, test helper |
| `build-driver.ps1` | Driver build and test-signing script |
| `install-driver.ps1` | Test-signing and installation script |

You may copy, modify, and distribute these files under GPL-3.0-only. If you distribute them, or a modified driver built from them, you must provide the complete corresponding source code under GPL-3.0-only and keep the same license for the covered work. Commercial redistribution and paid distribution are allowed under GPL-3.0, but the source and license terms must be preserved; closed-source redistribution is not allowed.

## MIT scope

The following files are licensed under the **MIT License**:

| Path | Contents |
| --- | --- |
| `README.md`, `README.zh-CN.md` | Branch documentation |
| `docs/**` | Architecture documentation (English and Chinese) |
| `LICENSING.md` | This license scope description |
| `LICENSE`, `LICENSE-GPL-3.0` | License reference texts |

The MIT-licensed documentation may quote or describe GPL-covered interfaces, but the documentation itself remains under MIT.

## Notes

- Combining or linking the GPL-3.0-only driver code with other code is governed by GPL-3.0. The MIT notice on documentation does not change the license of the driver code.
- This branch is a frozen snapshot (not deprecated) of the initial WDK `EsoDisk` driver. It is not part of `v2`; the maintained ESO 2.0 driver (`EsoXtsDisk`) is documented on the public documentation-only `v2-driver` branch and distributed separately under GPL-3.0-only.
- Versions previously distributed under Apache-2.0 remain under Apache-2.0 for recipients of those versions; that grant cannot be revoked retroactively. This branch and future commits use GPL-3.0-only for the core driver code.
- GPL-3.0 does not include an AGPL-style network clause. Operating the driver privately, including in a hosted service, does not by itself trigger source disclosure; distributing the driver or a modified version does.