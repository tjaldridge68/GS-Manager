# Building GS Manager 1.0.0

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

Expect `PASS 23 community guard smoke checks; no hardware access`. Keep all published files together; keep managed assembly and config names unchanged. Do not commit logs, binaries or user data. The published directory is suitable for local development, not evidence of a reviewed release.

## Build a local Windows installer — no private development files needed

Use a fresh checkout or extracted GitHub source archive (without `bin` or `obj` files in `source/`). Install the prerequisites above, including the Python launcher (`py -3`) and Inno Setup 7 in a standard installation location. Run the batch files from this repository:

| Script | Purpose |
| --- | --- |
| `BUILD.bat` | Run the 23 offline guard checks, publish and package a local installer, then verify the build bundle. |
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

The default output is `GSManager_1.0.0_Local_Build` beside the repository, containing the installer, `SHA256SUMS.txt`, `RELEASE_BUILD_RECEIPT.json` and `runtime/`. The output folder must not already exist when building. To build again, use a fresh checkout or move the old bundle elsewhere (keep it if needed for verification); alternatively pass `--output` with a new absolute directory to the Python command and use that same option for verification. Do not overwrite the published release assets with local build output.

The independent build checks the 60 production source inputs, runs the offline guard checks, publishes in a temporary folder, enforces the 247-file runtime allowlist, includes the existing notices, validates version metadata and compiles the seed-free installer. It performs no historical binary comparison. The receipt explicitly records that no baseline comparison was performed. Local verification checks the bundle against its locally generated receipt and manifest; it is not an independent authenticity check or proof of equivalence to the published installer. A different SDK, runtime or transitive dependency environment may change the output or cause the strict inventory checks to refuse packaging. Inspect `LOCAL_V1_SMOKE.log`, `LOCAL_V1_PUBLISH.log`, `LOCAL_V1_INSTALLER.log` and any retained temporary folder on failure. Do not bypass integrity checks. Modified application source needs reviewed manifests and tests before using this release packaging pipeline; the independent compilation instructions above are available for development.

For installed verification, back up user data, close GS Manager, disconnect hardware and uninstall an existing installation normally before installing the exact local build. `VERIFY_INSTALLED.bat` checks `%LOCALAPPDATA%\Programs\GSManager` against the local bundle, not personal library or hardware history. It will correctly fail if the installed files differ. The scripts do not install, uninstall, launch the application or access hardware automatically.

## Users downloading the published installer

No SDK, Python, Inno Setup, source checkout or build scripts are needed to install the published Windows executable. Download `GSManager_Setup_win-x64.exe` and `SHA256SUMS.txt` from the same official project release and compare the installer hash before running it:

```powershell
Get-FileHash .\GSManager_Setup_win-x64.exe -Algorithm SHA256
Get-Content .\SHA256SUMS.txt
```

The maintainer-verified 1.0.0 installer SHA-256 is `c9c9b96f7ea21c3e24a247436084fd62be4e01e9c0925a97dc43e021843f88a4`. The installer is unsigned; a checksum is an integrity check, not a digital signature. The local build verification scripts require their matching local build bundle and are not the way to verify a downloaded installer.

## Optional maintainer-only historical comparison

The original maintainer comparison is retained for reproducibility of the release review. It is not part of the community build workflow. Only maintainers who already possess the exact original runtime may explicitly select it using `--baseline`:

```powershell
py -3 packaging\build_v1.py --baseline "D:\path\to\reviewed-runtime"
py -3 packaging\build_v1.py --baseline "D:\path\to\reviewed-runtime" --verify
py -3 packaging\build_v1.py --baseline "D:\path\to\reviewed-runtime" --installed
```

The historical runtime must contain the pinned `SHA256.json`. This mode checks every historical runtime file, allowing changes only to the Desktop executable, Desktop DLL and README, and uses the separate `GSManager_1.0.0_Community_Preview` output by default. Other changes stop the build. Allowed Desktop changes are not in themselves proof of metadata-only differences. The original verified installer was produced in this mode, and its receipt reported only the runtime README changed. Never replace a baseline hash to conceal drift. The private baseline is not distributed or necessary for local builds.

## Offline packaging tests

```powershell
py -3 -m unittest discover -s packaging -p "test_*.py" -v
```

These synthetic tests do not run Inno Setup, dotnet or physical hardware. The final source/package must still pass the Windows build and installation check. No firmware, database, snapshots or original skins are included. Keep private evidence and release receipts out of GitHub source control. Publish only reviewed files and check the release checksum.
