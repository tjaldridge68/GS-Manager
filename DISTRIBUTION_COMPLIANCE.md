# Distribution compliance tracking

Living record of the requirements that must hold before and when distributing a
GS Manager build, and their current status. This tracks distribution hygiene and
**open** compliance questions — it does **not** assert that formal compliance has
been established. See `VALIDATION.md` for the technical/hardware record and
`BUILD.md` for the build/integrity pipeline.

## Installer contents vs. separately distributed assets

**Bundled in the installer** (assembled from the pinned runtime inventory):

- Application binaries: `GSManager.exe`, `GameShark.Desktop.dll`.
- The .NET runtime and third-party libraries (the 247-file runtime inventory in
  `RUNTIME_FILES.json`): Avalonia, SkiaSharp/HarfBuzzSharp, Microsoft.Data.Sqlite,
  SQLitePCLRaw, `System.*`, MicroCom.Runtime, Tmds.DBus.Protocol, and related.
- Documentation: `README.txt`, `LICENSE.txt`, `THIRD_PARTY_NOTICES/`,
  `VERIFY_PUBLISHED.py`.
- **Not** bundled (build-receipt `bundled_*` fields are false): firmware, cheat
  database, snapshots, original skins, ROMs, or any personal data.

**Distributed separately (not part of the installer):**

- The **unofficial GB-Link-USB adapter firmware 3.0.4** (experimental GameShark
  support), shipped as the release asset
  `unofficial_gblink-v3.0.4-GAMESHARK-EXPERIMENTAL.uf2` in the **v1.0.0, v1.0.1 and v1.0.2
  GitHub releases**. It is **not bundled inside the installer**
  (`GSManager_Setup_*.exe`), but it **is distributed by this project** as a separate
  release asset. The firmware is **GPLv3-derived**, which is distinct from the
  **MIT** GS Manager application. Known modified-source provenance: **GBLink-Firmware**,
  branch `gameshark-phase109`, commit `6cdaff72e0e8a91f02893fec94a2f1989b0db086`.
  GPLv3 corresponding-source and notice compliance for this asset is **outstanding**.
- The release installer checksum, published alongside a release for integrity
  comparison. The installer is unsigned; a checksum is an integrity check, not a
  digital signature.

## License and notice obligations (tracked, not asserted)

| Item | Current status | Tracking action |
| --- | --- | --- |
| Application license | MIT (`LICENSE.txt`, © 2026 TJ Aldridge) | Preserve the notice in all distributions. |
| Third-party component licenses | All MIT or Apache-2.0 per `THIRD_PARTY_NOTICES/INDEX.txt` | Re-verify the inventory each release. |
| GPL corresponding-source obligations (distributed firmware) | The GPLv3-derived GB-Link-USB 3.0.4 firmware is distributed as a release asset; the MIT application and its bundled dependencies have no GPL component | **Outstanding:** fulfill GPLv3 corresponding-source and notice requirements for the `.uf2` (provide/verify corresponding source for GBLink-Firmware `gameshark-phase109` @ commit `6cdaff72e0e8a91f02893fec94a2f1989b0db086`; preserve its license and notices) before treating the release as compliant. |
| Apache-2.0 notices (SQLitePCLRaw) | NOTICE files present | Preserve copyright/license/NOTICE text; note any modifications. |
| Third-party notice completeness / provenance | `INDEX.txt` flags several entries as "candidates" and "NOT exact package commit" | **Open:** resolve notice provenance to exact package commits; confirm every distributed runtime file has a matching notice. |
| Trademark review | Not performed | **Open:** review use of "GameShark", "GB-Link-USB", "Game Boy" and "Nintendo" marks in the name, UI and docs; do not imply affiliation or endorsement. |

## Current release posture (1.0.2)

- Designation: Community Preview, Windows x64 and Linux x64 (.deb).
- Signed: no. Verify the release checksum before running.
- Bundled cheat database / snapshots / original skins / firmware: none.
- Unofficial 3.0.4 firmware (GPLv3-derived): distributed as a separate release asset
  (`.uf2`) in the v1.0.0, v1.0.1 and v1.0.2 GitHub releases; not bundled inside the
  installer or the .deb. Corresponding-source/notice compliance is outstanding.
- Rights review: separate from technical verification; not asserted complete by
  the build.
- Installation verified: maintainer-verified for 1.0.0, the 1.0.1 local build, and
  the 1.0.2 Linux build on the maintainer's Ubuntu laptop; see `VALIDATION.md` for
  the exact tested and untested physical scope.

## Rules

- Publish only reviewed files, and verify the release checksum before distribution.
- Keep private evidence and release receipts out of GitHub source control.
- Do not represent a local build as the verified release.
- Stop on integrity-check failures and preserve evidence; do not bypass checks.
- Do not claim formal license or trademark compliance until the open items above
  are resolved and reviewed.