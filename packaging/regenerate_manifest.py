"""Deterministic review aid for packaging/SOURCE_MANIFEST.json.

GS Manager's release pipeline pins the exact SHA-256 of every production source
input in SOURCE_MANIFEST.json, and build_v1.check_source() requires the live
source tree to match that inventory byte-for-byte before anything is packaged.
When application source changes legitimately, that manifest has to be
regenerated. This tool makes the update safe and reviewable:

  * Default (no arguments) is READ-ONLY. It reports files added, removed or
    modified relative to SOURCE_MANIFEST.json, with hashes, and writes nothing.
  * Writing requires the explicit --write flag. Only SOURCE_MANIFEST.json is
    ever written, and only after the WHOLE inventory is checked: if any file
    looks like generated build output (bin/obj), the write is refused with a
    non-zero exit code and the existing manifest is left byte-for-byte unchanged.
  * The manifest is replaced atomically (temp file + rename).
  * The historical BASELINE_SOURCE_MANIFEST.json is never written, and a write
    is refused if the manifest destination resolves to the baseline.
  * It never commits, pushes, or auto-accepts changes. Review the report first,
    then decide.

The baseline delta is computed over the UNION of the baseline and live-tree key
sets, so historical additions and removals are visible, not only modifications.

Important: the strict release check also pins *which* files may differ from the
historical baseline (a fixed set hardcoded in build_v1.check_source) and
requires the baseline and release manifests to have identical key sets.
Regenerating SOURCE_MANIFEST.json alone is NOT sufficient when a change adds,
removes or touches files outside that set. See BUILD.md, "Manifest maintenance",
for the full procedure. This tool surfaces the baseline delta so the gap is
visible before packaging, but reconciling it is your responsibility.
"""
import argparse, json, os, tempfile
from pathlib import Path
import release_common as b

ROOT = b.ROOT
PKG = ROOT / 'packaging'
SOURCE = ROOT / 'source'
MANIFEST = PKG / 'SOURCE_MANIFEST.json'
BASELINE = PKG / 'BASELINE_SOURCE_MANIFEST.json'

_GENERATED_PREFIXES = ('bin/', 'obj/')


def read_json(path):
    return json.loads(path.read_text(encoding='utf-8')) if path.exists() else {}


def is_generated(key):
    """True if a source-tree path looks like generated build output (bin/obj)."""
    return '/bin/' in key or '/obj/' in key or key.startswith(_GENERATED_PREFIXES)


def analyze(current, manifest):
    """Classify the live tree against the release manifest.

    Returns (added, removed, modified):
      added    - files on disk but not in the manifest
      removed  - files in the manifest but not on disk
      modified - files in both whose hash differs
    """
    added = sorted(set(current) - set(manifest))
    removed = sorted(set(manifest) - set(current))
    modified = sorted(k for k in manifest if k in current and current[k] != manifest[k])
    return added, removed, modified


def baseline_delta(current, baseline):
    """Compare the baseline to the live tree over the UNION of both key sets.

    Returns {path: 'added'|'removed'|'modified'}, or None when no baseline
    manifest is present:
      'added'    - in the live tree but not the baseline
      'removed'  - in the baseline but not the live tree
      'modified' - in both, hashes differ
    """
    if baseline is None:
        return None
    detail = {}
    for k in set(baseline) | set(current):
        bh = baseline.get(k)
        ch = current.get(k)
        if bh == ch:
            continue
        detail[k] = 'added' if bh is None else ('removed' if ch is None else 'modified')
    return detail


def render(current, manifest, added, removed, modified, bdelta):
    lines = []
    lines.append('SOURCE_MANIFEST.json review')
    lines.append('')
    lines.append('Manifest entries: %d    Source files on disk: %d' % (len(manifest), len(current)))
    lines.append('')
    lines.append('Added (on disk, not in manifest): %d' % len(added))
    for k in added:
        lines.append('  + %s  %s' % (k, current[k]))
    lines.append('')
    lines.append('Removed (in manifest, not on disk): %d' % len(removed))
    for k in removed:
        lines.append('  - %s  (manifest %s)' % (k, manifest[k]))
    lines.append('')
    lines.append('Modified (hash differs): %d' % len(modified))
    for k in modified:
        lines.append('  ~ %s' % k)
        lines.append('      manifest: %s' % manifest[k])
        lines.append('      disk:     %s' % current[k])
    lines.append('')
    if bdelta is not None:
        n_add = sum(1 for v in bdelta.values() if v == 'added')
        n_rem = sum(1 for v in bdelta.values() if v == 'removed')
        n_mod = sum(1 for v in bdelta.values() if v == 'modified')
        lines.append('Delta vs BASELINE_SOURCE_MANIFEST.json (union of keys): %d '
                     '[%d added, %d removed, %d modified]' % (len(bdelta), n_add, n_rem, n_mod))
        for k in sorted(bdelta):
            lines.append('  * [%s] %s' % (bdelta[k], k))
        lines.append('')
        lines.append('NOTE: build_v1.check_source() requires the baseline-to-release delta to equal')
        lines.append('the fixed set pinned in packaging/build_v1.py, and requires the baseline and')
        lines.append('release manifests to have identical key sets. Additions or removals relative to')
        lines.append('the baseline (above) are therefore rejected by the strict release build even')
        lines.append('after this manifest is updated. See BUILD.md, "Manifest maintenance".')
    else:
        lines.append('No baseline manifest found; baseline delta report skipped.')
    return '\n'.join(lines)


def write_manifest_atomic(path, current):
    """Write the manifest deterministically via temp file + atomic rename."""
    data = (json.dumps(current, indent=2, sort_keys=True) + '\n').encode('utf-8')
    path = Path(path)
    fd, tmp = tempfile.mkstemp(dir=str(path.parent), prefix=path.name + '.', suffix='.tmp')
    try:
        with os.fdopen(fd, 'wb') as f:
            f.write(data)
        os.replace(tmp, str(path))
    except BaseException:
        try:
            os.unlink(tmp)
        except OSError:
            pass
        raise


def run(source, manifest_path, baseline_path, write=False):
    """Core logic, parameterized so tests can run against isolated fixtures.

    Returns a process exit code (0 = ok, non-zero = refused). Never commits or
    pushes. The baseline manifest is never written.
    """
    source = Path(source)
    manifest_path = Path(manifest_path)
    baseline_path = Path(baseline_path)

    current = b.inventory(source)
    manifest = read_json(manifest_path) if manifest_path.exists() else {}
    baseline = read_json(baseline_path) if baseline_path.exists() else None
    added, removed, modified = analyze(current, manifest)
    bdelta = baseline_delta(current, baseline)
    print(render(current, manifest, added, removed, modified, bdelta))

    if not write:
        print('')
        print('Preview only - no files were written. Re-run with --write to update the manifest.')
        return 0

    # --write: verify every safety condition before touching any file ---------
    if manifest_path.resolve() == baseline_path.resolve():
        print('')
        print('REFUSED: the manifest destination resolves to the historical baseline manifest.')
        print('BASELINE_SOURCE_MANIFEST.json must not be overwritten. Nothing was written.')
        return 1
    generated = sorted(k for k in current if is_generated(k))
    if generated:
        print('')
        print('REFUSED: %d file(s) in the source tree look like generated build output (bin/obj):'
              % len(generated))
        for k in generated:
            print('  ! %s' % k)
        print('The manifest must contain production source inputs only. Remove build output')
        print('(use a fresh checkout) and re-run. The existing manifest was left unchanged.')
        return 1

    write_manifest_atomic(manifest_path, current)
    print('')
    print('WROTE %s (%d entries).' % (manifest_path.name, len(current)))
    print('BASELINE_SOURCE_MANIFEST.json was NOT modified. Nothing was committed or pushed.')
    if bdelta:
        print('If the baseline delta above changed, reconcile it per BUILD.md "Manifest maintenance".')
    return 0


def main(argv=None):
    p = argparse.ArgumentParser(
        prog='regenerate_manifest.py',
        description='Review and (explicitly) regenerate packaging/SOURCE_MANIFEST.json.',
        formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog='Default is a read-only preview. Use --write to update SOURCE_MANIFEST.json. '
               'The baseline manifest is never modified; nothing is committed or pushed.')
    p.add_argument('--write', action='store_true',
                   help='write SOURCE_MANIFEST.json to match the current source tree '
                        '(default is a read-only preview)')
    a = p.parse_args(argv)
    return run(SOURCE, MANIFEST, BASELINE, write=a.write)


if __name__ == '__main__':
    raise SystemExit(main())