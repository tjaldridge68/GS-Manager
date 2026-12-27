# GS Manager — Game Boy Pocket / Game Boy Color

**Version 1.0.2 · Community Preview · Windows x64 · Linux x64**

GS Manager is an independent desktop companion for compatible GameShark cartridges. Manage a PC cheat library, back up and restore snapshots, preview and install supported original skins supplied by the user, and communicate with the cartridge using GB-Link-USB.

## Hardware requirements and limitations

- Game Boy Pocket / Game Boy Color and a compatible GameShark cartridge. Maintainer testing focused on GameShark v3.1; other cartridge revisions are not guaranteed. GBA and N64 are not supported.
- For physical cartridge operations, use a GB-Link-USB adapter with the separately distributed **unofficial experimental 3.0.4 firmware with GameShark support**. Do not assume an official firmware release with the same version number implements this protocol. The firmware is not bundled in the installers; it is distributed as a separate release asset (GPLv3-derived; see DISTRIBUTION_COMPLIANCE.md). Follow the firmware maintainer's installation and recovery instructions; preserve applicable upstream licenses and corresponding source when redistributing firmware.
- Official upstream integration is not assumed; a future GS Manager update may be needed if the official GB-Link-USB project accepts GameShark support.
- Physical writes are experimental and may corrupt cartridge contents if interrupted. Make backups, follow on-screen authorization and reset instructions, stop on errors, and preserve evidence. Never delete recovery history to bypass a hold.

## Installation and use

The installer is unsigned. Obtain it from the project's approved release and compare its SHA-256 with the release checksum before running it. Back up your existing library and history, close related software and disconnect hardware before installing. Uninstall an existing GS Manager program normally before replacing it. Setup installs only program files and license notices. It does not install drivers or firmware or intentionally delete user data. Existing libraries use Documents `GameShark Manager` and the legacy AppData `GameSharkOnline` path.

New libraries start empty. Read or import your own cartridge cheat data. Supply your own original `.skn` files; only the supported original skin fingerprints are accepted for physical skin installation. Snapshot backup and restore require appropriate hardware and a matching game. Do not share personal snapshots, raw cartridge images or private evidence without permission. See [VALIDATION.md](VALIDATION.md) for test scope and remaining limitations.

## Source and build

Four .NET projects under `source/src`: Desktop (Avalonia UI), Library (SQLite and cartridge data), Graphics (snapshot rendering), Transport (device communication, authorization and recovery). `smoke/` contains offline guard checks (the count is not pinned). Run `BUILD.bat` from a fresh checkout to compile and package a local Windows installer; on Debian-based x64, `python3 packaging/build_linux.py` produces the `.deb` bundle; `VERIFY.bat` checks the local build and `VERIFY_INSTALLED.bat` checks that exact build after installation. None requires any historical development folder. See [BUILD.md](BUILD.md) for prerequisites, independent compilation, packaging. Users of the published installer do not need the source or batch files. Version 1.0.1 fixes permanent adapter/COM-port binding in independent write authorization. Existing enrollment and mirrored history remain unchanged; transfer-specific identity checks and recovery holds remain enforced. See VALIDATION.md for scope and limitations.

## License and attribution

Copyright (c) 2026 TJ Aldridge. MIT applies to original code the copyright holder owns or is authorized to license; third-party materials retain their own terms. See [LICENSE.txt](LICENSE.txt), [ACKNOWLEDGMENTS.txt](ACKNOWLEDGMENTS.txt) and [THIRD_PARTY_NOTICES/INDEX.txt](THIRD_PARTY_NOTICES/INDEX.txt). GS Manager is independent and unofficial, not affiliated with or endorsed by Nintendo or the GameShark rights holders. Original software and ROMs were used for communication-protocol research, not copied as application source. No original proprietary software, database, skins, personal snapshots, ROMs, raw cartridge images, firmware or compiled runtime are included in this source repository. Review applicable notices and rights before redistributing binaries.
