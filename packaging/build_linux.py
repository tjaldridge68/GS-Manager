"""Build GS Manager for Linux (Debian/Ubuntu x64) as a .deb package.

Linux counterpart of build_v1.py. It mirrors the Windows pipeline's discipline:
the strict source-integrity gate (build_v1.check_source), the offline guard
checks, a deterministic self-contained publish, and checksummed output with a
build receipt. It never accesses physical hardware and never bundles user data,
firmware, cartridge databases, snapshots, skins or third-party assets.

The dpkg-deb step requires Linux. The integrity, guard and publish steps are
portable. Validate the produced package on a Debian-based system before release.

Usage, from a fresh checkout on Debian-based x64 Linux:
    python3 packaging/build_linux.py            # build the .deb bundle
    python3 packaging/build_linux.py --verify   # verify an existing bundle
"""
import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

import release_common as b
import build_v1

ROOT = b.ROOT
PKG = ROOT / 'packaging'
LINUX_ASSETS = PKG / 'linux'

VERSION = build_v1.VERSION              # keep in lock-step with the Windows build
PACKAGE = 'gsmanager'
RID = 'linux-x64'
DEB_ARCH = 'amd64'
DESKTOP_CSPROJ = build_v1.DESKTOP
DEB_FILENAME = '%s_%s_%s.deb' % (PACKAGE, VERSION, DEB_ARCH)
OUT_DIRNAME = 'GSManager_%s_Linux_x64' % VERSION


def read_json(path):
    return json.loads(Path(path).read_text(encoding='utf-8'))


def write_json(path, value):
    Path(path).write_bytes((json.dumps(value, indent=2, sort_keys=True) + '\n').encode('utf-8'))


def check_source():
    """Strict source-integrity gate, reused unchanged from the Windows pipeline."""
    return build_v1.check_source()


def run_logged(args, cwd, log_name, env=None):
    log = ROOT / log_name
    with log.open('w', encoding='utf-8') as fh:
        proc = subprocess.run(args, cwd=str(cwd), env=env,
                              stdout=fh, stderr=subprocess.STDOUT)
    b.req(proc.returncode == 0, 'Command failed; inspect ' + log_name)


def prepare(workspace):
    """Copy the production source and smoke project into the workspace once.

    The smoke project references GameShark.Transport by relative path, so the
    source tree must already be present when the guards run. build_v1 performs
    this copy inside publish(); splitting it out lets the guards and the publish
    share one pristine copy.
    """
    shutil.copytree(ROOT / 'source', workspace / 'source')
    shutil.copytree(ROOT / 'smoke', workspace / 'smoke')


def run_guards(workspace):
    """Run the offline community guard checks (no hardware access)."""
    env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT='1', MSBUILDDISABLENODEREUSE='1')
    run_logged(['dotnet', 'run', '--project', str(workspace / 'smoke' / 'CommunitySmoke.csproj'),
                '-c', 'Release', '--disable-build-servers'],
               workspace, 'LOCAL_LINUX_SMOKE.log', env)
    lines = (ROOT / 'LOCAL_LINUX_SMOKE.log').read_text(encoding='utf-8', errors='replace').splitlines()
    # The smoke suite prints its own tally on the final line. Require exactly one
    # well-formed success line without pinning the count, which legitimately changes
    # as guards are added. A failed guard throws, so run_logged already fails the
    # build before this check runs.
    pattern = re.compile(r'PASS (\d+) community guard smoke checks; no hardware access')
    summaries = [m for m in (pattern.fullmatch(l) for l in lines) if m]
    b.req(len(summaries) == 1, 'Expected exactly one community guard smoke success line')
    print('PASS ' + summaries[0].group(1) + ' offline community guard checks.', flush=True)


def publish(workspace):
    """Deterministic self-contained linux-x64 publish; returns the publish dir."""
    env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT='1', MSBUILDDISABLENODEREUSE='1')
    src = workspace / 'source'  # already copied by prepare()
    out = workspace / 'publish'
    run_logged(['dotnet', 'publish', str(src / DESKTOP_CSPROJ),
                '-c', 'Release', '-r', RID, '--self-contained', 'true',
                '--disable-build-servers',
                '-p:DebugType=None', '-p:DebugSymbols=false',
                '-p:CopyOutputSymbolsToPublishDirectory=false',
                '-p:Deterministic=true',
                '-p:PathMap=' + str(src) + '=/_/gsmanager',
                '-o', str(out)],
               src, 'LOCAL_LINUX_PUBLISH.log', env)
    # The linux-x64 apphost carries no .exe suffix; give it the product name.
    apphost = out / 'GameShark.Desktop'
    b.req(apphost.is_file(), 'Expected a linux-x64 apphost named GameShark.Desktop')
    apphost.rename(out / PACKAGE)
    # The staged source must still match the pinned release inventory exactly.
    pins = read_json(PKG / 'SOURCE_MANIFEST.json')
    b.req(all(b.sha(src / name) == digest for name, digest in pins.items()),
          'Staged source changed during publish')
    return out


def stage(published, data_root):
    """Lay out the .deb data tree (paths relative to /) under data_root."""
    appdir = data_root / 'opt' / 'gsmanager'
    appdir.mkdir(parents=True)
    for path in sorted(published.rglob('*')):
        if path.is_file():
            dest = appdir / path.relative_to(published)
            dest.parent.mkdir(parents=True, exist_ok=True)
            # copy2, not copyfile: copyfile drops the mode bits (the destination
            # gets the umask default), which would leave the apphost non-executable.
            shutil.copy2(path, dest)

    # Desktop entry so the app appears in the launcher.
    apps = data_root / 'usr' / 'share' / 'applications'
    apps.mkdir(parents=True)
    shutil.copyfile(LINUX_ASSETS / 'gsmanager.desktop', apps / 'gsmanager.desktop')

    # udev rule for the GB-Link-USB adapter. TAG+="uaccess" grants the
    # locally-logged-in user access via logind — no world-writable 0666 and no
    # fixed dialout-group membership required.
    udev = data_root / 'lib' / 'udev' / 'rules.d'
    udev.mkdir(parents=True)
    shutil.copyfile(LINUX_ASSETS / 'gsmanager.udev', udev / '99-gsmanager.rules')

    # TODO(linux): install an application icon. The repo only carries
    # GSManager.ico; add a .png/.svg under usr/share/icons/hicolor and keep the
    # Icon= reference in gsmanager.desktop once an icon exists.
    return b.inventory(data_root)


def control_text():
    # TODO(linux): confirm Depends against the target Ubuntu releases (22.04 /
    # 24.04 / 26.04). ICU's soname version differs per release; either depend on
    # the matching libicu or publish with InvariantGlobalization. The Maintainer
    # email must be supplied by the maintainer before release.
    return '\n'.join([
        'Package: ' + PACKAGE,
        'Version: ' + VERSION,
        'Section: utils',
        'Priority: optional',
        'Architecture: ' + DEB_ARCH,
        'Depends: libc6',
        'Maintainer: GS Manager maintainer <REPLACE-WITH-MAINTAINER-EMAIL>',
        'Description: GS Manager - GameShark cartridge management',
        ' GS Manager manages GameShark cartridges for Game Boy Pocket and Game Boy',
        ' Color using a GB-Link-USB adapter. Self-contained; no .NET runtime needed.',
        ' Requires a GB-Link-USB adapter and separately-distributed firmware.',
        '',
    ])


def postinst_text():
    return '\n'.join([
        '#!/bin/sh',
        'set -e',
        '# Reload udev so the adapter rule applies without a reboot.',
        'if command -v udevadm >/dev/null 2>&1; then',
        '    udevadm control --reload-rules || true',
        '    udevadm trigger --subsystem-match=tty || true',
        'fi',
        'exit 0',
        '',
    ])


def build_deb(data_root, work):
    b.req(shutil.which('dpkg-deb') is not None,
          'dpkg-deb not found; build the .deb on a Debian-based system')
    debian = data_root / 'DEBIAN'
    debian.mkdir()
    (debian / 'control').write_text(control_text(), encoding='utf-8')
    postinst = debian / 'postinst'
    postinst.write_text(postinst_text(), encoding='utf-8')
    postinst.chmod(0o755)
    deb = work / DEB_FILENAME
    run_logged(['dpkg-deb', '--build', str(data_root), str(deb)],
               data_root, 'LOCAL_LINUX_DEB.log')
    b.req(deb.is_file(), 'dpkg-deb produced no .deb')
    return deb


def build(outdir):
    b.req(not outdir.exists() and outdir.parent.is_dir() and ROOT not in outdir.parents,
          'Use a new output folder outside the inputs that does not already exist')
    check_source()
    b.req(sys.platform.startswith('linux'),
          'The .deb step requires Linux (dpkg-deb); integrity/guard/publish are portable')
    work = Path(tempfile.mkdtemp(prefix='gs-linux-', dir=str(outdir.parent)))
    completed = False
    try:
        prepare(work)
        run_guards(work)
        published = publish(work)
        data_root = work / 'data'
        data_root.mkdir()
        inventory = stage(published, data_root)
        deb = build_deb(data_root, work)

        bundle = work / 'bundle'
        bundle.mkdir()
        shutil.move(str(deb), str(bundle / DEB_FILENAME))
        artifact = bundle / DEB_FILENAME
        write_json(bundle / 'LINUX_RUNTIME_SHA256.json', inventory)
        rec = {
            'version': VERSION,
            'designation': 'Community Preview',
            'package': DEB_FILENAME,
            'rid': RID,
            'sha256': b.sha(artifact),
            'size_bytes': artifact.stat().st_size,
            'runtime_files': len(inventory),
            'runtime_manifest_sha256': b.sha(bundle / 'LINUX_RUNTIME_SHA256.json'),
            'source_manifest_sha256': b.sha(PKG / 'SOURCE_MANIFEST.json'),
            'smoke_passed': True,
            'bundled_cheat_database': False,
            'bundled_snapshots': False,
            'bundled_original_skins': False,
            'bundled_firmware': False,
            'signed': False,
        }
        write_json(bundle / 'LINUX_BUILD_RECEIPT.json', rec)
        (bundle / 'SHA256SUMS.txt').write_text(
            rec['sha256'] + '  ' + DEB_FILENAME + '\n', encoding='ascii')
        shutil.move(str(bundle), str(outdir))
        completed = True
        print('PASS Linux .deb build: ' + str(outdir / DEB_FILENAME), flush=True)
    finally:
        if completed:
            shutil.rmtree(work, ignore_errors=True)
        else:
            print('FAILED BUILD: temporary folder retained for inspection: ' + str(work), flush=True)


def verify(outdir):
    check_source()
    artifact = outdir / DEB_FILENAME
    b.req(artifact.is_file(), 'Missing ' + DEB_FILENAME)
    rec = read_json(outdir / 'LINUX_BUILD_RECEIPT.json')
    b.req(rec['sha256'] == b.sha(artifact), 'Receipt checksum mismatch')
    sums = (outdir / 'SHA256SUMS.txt').read_text(encoding='ascii').strip()
    b.req(sums == rec['sha256'] + '  ' + DEB_FILENAME, 'SHA256SUMS mismatch')
    print('PASS Linux build bundle verification. Installation not tested.', flush=True)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--verify', action='store_true',
                        help='Verify an existing build bundle')
    parser.add_argument('--output', type=Path,
                        help='Override the build bundle directory')
    args = parser.parse_args(argv)
    outdir = (args.output if args.output else ROOT.parent / OUT_DIRNAME).resolve()
    if args.verify:
        b.req(outdir.is_dir(), 'Build bundle not found. Run build_linux.py first or pass --output.')
        verify(outdir)
    else:
        build(outdir)
        verify(outdir)


if __name__ == '__main__':
    main()