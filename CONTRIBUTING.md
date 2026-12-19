# Contributing

For future community development, work on separate branches and document changes, test results, hardware revision and adapter firmware. Keep read-only tests separate from operations that write cartridge data; use recoverable hardware and backups for write tests. Do not weaken authorization, recovery, device identity or hold checks. Add offline regression tests when changing transport or library behavior. Do not publish personal snapshots, raw cartridge data, firmware binaries, hardware identifiers, private logs or third-party assets without permission. Use synthetic fixtures for tests. The current supported scope is Game Boy Pocket / Game Boy Color; GBA and N64 require separate research, hardware and validation before support can be claimed.

## Building and testing locally

Work from a fresh checkout. Run the offline guard checks and the independent compilation steps described in BUILD.md. Never commit bin, obj, logs, binaries or user data.

## Source integrity and manifests

The packaging pipeline pins the SHA-256 of every production source input in `packaging/SOURCE_MANIFEST.json` and requires the live `source/` tree to match it byte-for-byte (`build_v1.check_source`). Reflect any legitimate source change there before packaging:

1. Use a fresh checkout; generated `bin`/`obj` under `source/` fail the inventory check, so remove them or re-clone.
2. Preview read-only with `py -3 packaging\regenerate_manifest.py`. It reports added, removed and modified files with hashes, shows the baseline delta, and writes nothing by default.
3. Review the report, then re-run with `--write` to update `SOURCE_MANIFEST.json`. The baseline manifest is never modified, and nothing is committed or pushed.
4. Regenerating the manifest alone is not sufficient when a change touches files outside the fixed baseline delta pinned in `check_source`. Reconcile that per BUILD.md, "Manifest maintenance", before packaging.

In CI the integrity check and the packaging tests run before any .NET compile, because compiling writes `bin`/`obj` under `source/` and the inventory check walks the filesystem rather than the git index. Keep that ordering.

## Automated checks

`.github/workflows/ci.yml` runs source-integrity verification, the offline packaging tests, a Release compile, the 36 guard checks and a transitive dependency vulnerability assessment on every push and pull request. It never accesses hardware, builds an installer, or publishes a release.
