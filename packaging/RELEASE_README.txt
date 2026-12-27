GS Manager — Game Boy Pocket / Game Boy Color
Version 1.0.2 | Community preview | Windows x64

Independent cartridge management software for compatible GameShark hardware.
Launch GSManager.exe. Keep all program files together.
No cheat database, snapshots, original skins, firmware or drivers are bundled.
New libraries start empty; read or import your own cartridge data.
Existing libraries and recovery history are retained. Back up your data first.

1.0.2 adds Linux support (separate .deb release asset), a user-clearable recovery
hold after interrupted transfers, window geometry memory with screen-adaptive
scaling, and short-window list visibility fixes.
Prior enrollment and recovery records are retained; unresolved holds still block writes.

Maintainer hardware testing on GameShark v3.1 and unofficial GB-Link-USB firmware
3.0.4 (Ubuntu laptop, December 2026): cartridge read, database synchronization,
snapshot backup and restoration (PhysicalVerified with sealed history), and the
hold-clear/recovery paths were exercised end-to-end. Fresh profiles, second-adapter
and COM-reassignment scenarios remain untested.
No GBA or N64 support. Other revisions are not guaranteed.
Writes are experimental and may corrupt cartridge contents if interrupted.
Follow authorization and power-cycle prompts. Stop on errors and preserve
evidence; do not remove history or bypass a recovery hold.

Install only after closing related applications and disconnecting the adapter.
Uninstall normally before replacing an existing program installation.
Uninstall is intended to preserve the Documents library and AppData history.
The installer is unsigned. Verify the published checksum before running it.
See LICENSE.txt, ACKNOWLEDGMENTS.txt and THIRD_PARTY_NOTICES/INDEX.txt.
