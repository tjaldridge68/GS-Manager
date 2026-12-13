# Validation record — GS Manager 1.0.1 hotfix

1.0.1 addresses a maintainer-reported 1.0.0 defect: a second compatible GB-Link-USB on COM7 could read but not write because enrollment was associated with COM14. Existing enrollment fields remain historical provenance; the mirrored records and chained hashes are unchanged. Active writes and recovery still require exact attempt identity. New offline regression coverage checks different adapters, port reassignment, mixed enrollment endpoints, unchanged marker bytes, and cross-adapter pending-operation holds. Windows build, installation and targeted physical testing of 1.0.1 are pending until maintainer results are recorded.

## Historical 1.0.0 validation (not evidence of 1.0.1 testing)

Maintainer testing completed December 12, 2026 on the pre-1.0.0 development runtime. Hardware: GameShark v3.1 baseline, unofficial GB-Link-USB firmware 3.0.4 with experimental GameShark support. These are maintainer-reported results on the same setup after reviewed legacy profile migration, not independent certification.

| Operation | Result |
| --- | --- |
| Database backup | Two completed 128-packet reads, same reported digest |
| Database synchronization | Application reported exact readback match |
| Original skin installation | Acknowledged and visually confirmed; no flash readback |
| Snapshot backup | Application reported verified transfer, duplicate discarded and raw evidence retained |
| Snapshot restore | Application reported PhysicalVerified, exact readback and sealed history; maintainer confirmed restored Pokemon Red snapshot worked on hardware |

The original 60 production inputs compiled on Windows and matched the Phase239 runtime binaries; 23 offline guard checks passed. The seed-free Phase257 installer preserved the runtime binaries, with updated documentation; installed program integrity and application launch were confirmed. Existing cheat library and authorization were visible; post-install snapshot library accessibility was not separately confirmed.

Version 1.0.0 changes only explicit version properties in the Desktop project, plus packaging and documentation. Transport, Library, Graphics, all C# files and original guard tests are unchanged. The maintainer completed the 1.0.0 Windows build (Phase261) and installed program integrity verification (Phase262). The build receipt reports 247 runtime files, all non-Desktop binaries matching the original baseline, and only README.txt changed in the runtime comparison. Both installer numeric version resources are 1.0.0.0. The installed-file verifier returned PASS and exit code 0; it did not inspect the personal library. The installer SHA-256 recorded by the build is `c9c9b96f7ea21c3e24a247436084fd62be4e01e9c0925a97dc43e021843f88a4`. Results are based on maintainer-returned logs and receipts, not an independent examination of the Windows executable or a fresh hardware transfer using the final installation. Post-installation cheat, snapshot and skin library accessibility in 1.0.0 has not been separately confirmed. Fresh-profile and independent hardware testing remain outstanding. Raw hardware archives were not independently audited. The installer is unsigned; writes remain experimental. Stop on failures and preserve evidence. No GBA or N64 support. Rights review is separate from technical verification.

After installer acceptance, the repository build entry points were corrected to default to independent local builds without the historical runtime. Production source, packaged runtime documents, notices and installer configuration remain unchanged. These build entry points use the existing independent mode; their revised dispatch is covered by synthetic offline tests, not a new Windows independent-build run. The original maintainer-built installer and its checksum remain unchanged. Local builds are not claimed to reproduce that installer.
