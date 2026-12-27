# Building GS Manager 1.0.1

## Prerequisites and independent compilation

Windows x64, .NET 10 SDK, NuGet access; Python 3 and appropriately licensed Inno Setup 7 for packaging. The validated development runtime used .NET 10.0.15; exact original SDK and transitive restore environment are not pinned. Use a fresh checkout. The project references specify direct dependencies. Build output from a different SDK or runtime may differ; do not represent it as the verified release.

From the repository root in PowerShell:

```powershell
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:MSBUILDDISABLENODEREUSE = '1'
dotnet run --project .\smoke\CommunitySmoke.csproj -c Release --disable-build-servers
if ($LASTEXITCODE -ne 0) { throw 'Smoke checks failed' }
$src = (Resolve-Path .\source).Path
dotnet publish .\source\src\GameShark.Desktop\GameShark.Desktop.csproj -c Release -r win-x64 --self-contained true --disable-build-servers -p:DebugType=None -p:DebugSymbols=false -p:CopyOutputSymbolsToPublishDirectory=false -p:Deterministic=true "-p:PathMap=$src=/_/gsmanager" -o .\local-build
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
Rename-Item .\local-build\GameShark.Desktop.exe GSManager.exe
```

Expect `PASS <count> community guard smoke checks; no hardware access` (the guard count is not pinned; it grows as guards are added). Keep all published files together; keep managed assembly and config names unchanged. Do not commit logs, binaries or user data. The published directory is suitable for local development, not evidence of a reviewed release.

## Build a local Windows installer — no private development files needed

Use a fresh checkout or extracted GitHub source archive (without `bin` or `obj` files in `source/`). Install the prerequisites above, including the Python launcher (`py -3`) and Inno Setup 7 in a standard installation location. Run the batch files from this repository:

| Script | Purpose |
| --- | --- |
| `BUILD.bat` | Run the offline guard checks, publish and package a local installer, then verify the build bundle. |
| `VERIFY.bat` | Verify the local build bundle again without installing or compiling anything. |
| `VERIFY_INSTALLED.bat` | After installing that exact local build, check its installed program files. |
| `BUILD_GS_MANAGER_1.0.0.bat` | Compatibility alias for `BUILD.bat`. |
| `VERIFY_GS_MANAGER_1.0.0.bat` | Compatibility alias for `VERIFY_INSTALLED.bat`. |

None of these scripts requests or needs historical development folders. The equivalent Python commands are:

```powershell
py -3 packaging\build_v1.py
py -3 packaging\build_v1.py --verify
py -3 packaging\build_v1.py --installed
```

The default output is `GSManager_1.0.1_Local_Build` beside the repository, containing the installer, `SHA256SUMS.txt`, `RELEASE_BUILD_RECEIPT.json` and `runtime/`. The output folder must not already exist when building. To build again, use a fresh checkout or move the old bundle elsewhere (keep it if needed for verification); alternatively pass `--output` with a new absolute directory to the Python command and use that same option for verification. Do not overwrite the published release assets with local build output.

The independent build checks the 60 production source inputs, runs the offline guard checks, publishes in a temporary folder, enforces the 247-file runtime allowlist, includes the existing notices, validates version metadata and compiles the seed-free installer. It performs no historical binary comparison. The receipt explicitly records that no baseline comparison was performed. Local verification checks the bundle against its locally generated receipt and manifest; it is not an independent authenticity check or proof of equivalence to the published installer. A different SDK, runtime or transitive dependency environment may change the output or cause the strict inventory checks to refuse packaging. Inspect `LOCAL_V1_SMOKE.log`, `LOCAL_V1_PUBLISH.log`, `LOCAL_V1_INSTALLER.log` and any retained temporary folder on failure. Do not bypass integrity checks. Modified application source needs reviewed manifests and tests before using this release packaging pipeline; the independent compilation instructions above are available for development.

For installed verification, back up user data, close GS Manager, disconnect hardware and uninstall an existing installation normally before installing the exact local build. `VERIFY_INSTALLED.bat` checks `%LOCALAPPDATA%\Programs\GSManager` against the local bundle, not personal library or hardware history. It will correctly fail if the installed files differ. The scripts do not install, uninstall, launch the application or access hardware automatically.

## Building on Linux (Debian/Ubuntu)

Linux packaging is an additive track. It reuses the same strict source-integrity gate (`build_v1.check_source`), the same offline guard checks and the same self-contained .NET publish discipline as the Windows build, but produces a `.deb` instead of an Inno Setup installer. Nothing under `source/` is modified by the Linux track, so the pinned 60-file release inventory is untouched.

Prerequisites on a Debian-based x64 system (Ubuntu 22.04 / 24.04 / 26.04 LTS or equivalent):

- .NET 10 SDK.
- Python 3.
- `dpkg-deb`, provided by `dpkg` and present on any Debian/Ubuntu system.

From a fresh checkout, at the repository root:

```bash
python3 packaging/build_linux.py
```

The script runs, in order: the strict source-integrity gate (the live `source/` tree must match `packaging/SOURCE_MANIFEST.json` byte-for-byte — 60 files), the offline guard checks (no hardware access), a deterministic self-contained `linux-x64` publish, staging of the payload, and `dpkg-deb` packaging. The default bundle is `GSManager_1.0.1_Linux_x64` beside the repository and must not already exist; it contains `gsmanager_1.0.1_amd64.deb`, `SHA256SUMS.txt`, `LINUX_RUNTIME_SHA256.json` and `LINUX_BUILD_RECEIPT.json`. To verify an existing bundle without rebuilding:

```bash
python3 packaging/build_linux.py --verify
```

The `.deb` installs the self-contained application to `/opt/gsmanager/`, a `.desktop` launcher to `/usr/share/applications/`, and a `udev` rule to `/lib/udev/rules.d/99-gsmanager.rules`. The rule matches the GB-Link-USB adapter (USB VID `1209`, PID `b011`) and uses `TAG+="uaccess"`, so the locally-logged-in console user gets access through logind. It deliberately does **not** make the serial device world-writable and does **not** require adding the user to the `dialout` group. The post-install step reloads udev so an attached adapter works without a reboot.

The build never accesses physical hardware and never bundles user data, firmware, cartridge databases, snapshots, skins or third-party assets. Like the Windows local build, this produces a development build; it is not evidence of a reviewed release.

Before any public Linux release, resolve the items flagged `TODO(linux)` in `packaging/build_linux.py`: confirm the `Depends:` line against the target Ubuntu releases (ICU's soname differs per release — either depend on the matching `libicu` or publish with `InvariantGlobalization`), supply the `Maintainer:` email, and install an application icon (the `.desktop` entry's `Icon=` reference is a placeholder until one is added).

## Users downloading the published installer

No SDK, Python, Inno Setup, source checkout or build scripts are needed to install the published Windows executable. Download `GSManager_Setup_win-x64.exe` and `SHA256SUMS.txt` from the same official project release and compare the installer hash before running it:

```powershell
Get-FileHash .\GSManager_Setup_win-x64.exe -Algorithm SHA256
Get-Content .\SHA256SUMS.txt
```

For historical reference, the maintainer-verified 1.0.0 installer SHA-256 is `c9c9b96f7ea21c3e24a247436084fd62be4e01e9c0925a97dc43e021843f88a4`. For 1.0.1 use the checksum supplied with the 1.0.1 release, not this historical checksum. The installer is unsigned; a checksum is an integrity check, not a digital signature. The local build verification scripts require their matching local build bundle and are not the way to verify a downloaded installer.

## Historical comparison

The 1.0.0 runtime comparison applies only to the 1.0.0 source tag. This functional hotfix uses independent builds; the old `--baseline` option intentionally refuses use. No private folders are necessary. The reviewed source manifest records the exact authorized changes against the previous source inventory.

## Offline packaging tests

```powershell
py -3 -m unittest discover -s packaging -p "test_*.py" -v
```

These synthetic tests do not run Inno Setup, dotnet or physical hardware. The final source/package must still pass the Windows build and installation check. No firmware, database, snapshots or original skins are included. Keep private evidence and release receipts out of GitHub source control. Publish only reviewed files and check the release checksum.

## Manifest maintenance

The strict packaging pipeline pins the SHA-256 of every production source input in `packaging/SOURCE_MANIFEST.json` (60 files) and requires the live `source/` tree to match it byte-for-byte (`build_v1.check_source`). It also pins *which* files may differ from the historical `packaging/BASELINE_SOURCE_MANIFEST.json`: a fixed set hardcoded in `check_source`. Regenerating `SOURCE_MANIFEST.json` alone is therefore not sufficient when a change touches files outside that set.

To update the manifest after a legitimate source change:

1. Start from a fresh checkout. Generated `bin`/`obj` under `source/` will fail the inventory check, so remove them or re-clone.
2. Preview changes read-only: `py -3 packaging\regenerate_manifest.py`. It reports added, removed and modified files with hashes, shows the delta against the baseline, and writes nothing.
3. If the preview is what you intend, re-run with `--write` to update `SOURCE_MANIFEST.json`. The baseline manifest is never modified, and nothing is committed or pushed.
4. Check the baseline delta the preview printed. If your change added files outside the set pinned in `check_source`, the release build will still reject it. Reconciling that set (or the baseline for a new release) is a deliberate, reviewed change to `packaging/build_v1.py` and the manifests — do not bypass it.

In CI, integrity verification and the packaging tests run before any .NET compile, because compiling writes `bin`/`obj` under `source/` and the inventory check walks the filesystem, not the git index. Preserve that ordering.
