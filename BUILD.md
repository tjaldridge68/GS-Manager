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

## Installer build (maintainer, exact baseline comparison)

Use a separate fresh checkout (no `bin` or `obj` files in the source tree). Run `BUILD_GS_MANAGER_1.0.0.bat`; enter the original Phase239 compiled runtime directory containing `SHA256.json`, not the original source or the installed Phase257 directory. The script pins that original runtime manifest, checks all 60 production inputs against the versioned source inventory, runs the 23 guard checks, publishes in a temporary directory, checks the exact 247-file runtime allowlist, compares all files to the old runtime and checks Windows executable/managed assembly version metadata. Only the desktop executable, desktop DLL and README may differ; any other byte change (including .deps.json and native libraries) stops the build for review. The actual changed paths are reported; allowed desktop binary differences are not a binary-level proof that only version resources changed.

It compiles the installer with unchanged program-path safeguards and produces `GSManager_1.0.0_Community_Preview` beside the repository: installer, `SHA256SUMS.txt`, `RELEASE_BUILD_RECEIPT.json`, and `runtime/`. No install, hardware access, firmware download or user-library access occurs. Logs are local. Output must not already exist. Installer verification compares both fixed numeric Windows file and product versions to 1.0.0.0, and records the original textual fields for diagnosis. The installer script explicitly sets both numeric and text versions. If a check fails, inspect the logs and the printed private temporary folder (if present); never distribute failed build output or change a pinned hash to bypass a mismatch. Keep the current working installation until the build has been reviewed.

After approved installation, `VERIFY_GS_MANAGER_1.0.0.bat` with the original baseline checks the bundle and exact installed program inventory. It does not inspect the personal library. Uninstall normally before replacement and back up user data.

## Independent local installer build (without private baseline)

For a fresh source checkout and an appropriate toolchain, run `py -3 packaging\build_v1.py --local-uncompared`. This explicitly omits the historical binary comparison, but still requires the exact release source and expected output file names, smoke checks, version metadata, notices and seed-free packaging. It may refuse a differing SDK/dependency inventory. Verify the local bundle using `py -3 packaging\build_v1.py --local-uncompared --verify`. This is not the maintainer-verified installer; check dependencies, licenses and output before any distribution. The baseline comparison mode is required for maintainer release acceptance. Modified source requires an appropriately reviewed new release manifest and tests; do not replace hashes to conceal drift.

## Offline packaging tests

```powershell
py -3 -m unittest discover -s packaging -p "test_*.py" -v
```

These synthetic tests do not run Inno Setup, dotnet or physical hardware. The final source/package must still pass the Windows build and installation check. No firmware, database, snapshots or original skins are included. Keep private evidence and release receipts out of GitHub source control. Publish only reviewed files and check the release checksum.
