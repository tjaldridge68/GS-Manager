"""Regression tests for packaging/regenerate_manifest.py.

These use isolated temporary fixtures only; they never read or write the real
repository source tree, manifests, or baseline. They verify the guarantees the
Phase271 approval and the independent acceptance review require:

  * preview mode makes no changes;
  * the historical baseline manifest is never modified;
  * writing requires the explicit --write flag;
  * generated build output (bin/obj) is detected across the WHOLE inventory and
    a write is refused (non-zero exit) with the manifest preserved byte-for-byte;
  * the baseline delta is computed over the union of keys, so historical
    additions and removals are surfaced, not only modifications;
  * the manifest destination cannot resolve to the baseline;
  * the manifest is replaced atomically (no partial/temp leftovers).

The tests call the parameterized run() function directly; the production CLI
exposes no path overrides.
"""
import contextlib, io, json, tempfile, unittest
from pathlib import Path
import regenerate_manifest as rm
import release_common as b


class ManifestHelperTest(unittest.TestCase):
    def setUp(self):
        t = tempfile.TemporaryDirectory()
        self.addCleanup(t.cleanup)
        self.root = Path(t.name)
        self.source = self.root / 'source'; self.source.mkdir()
        self.pkg = self.root / 'packaging'; self.pkg.mkdir()
        self.manifest = self.pkg / 'SOURCE_MANIFEST.json'
        self.baseline = self.pkg / 'BASELINE_SOURCE_MANIFEST.json'
        (self.source / 'a.cs').write_bytes(b'alpha')
        (self.source / 'b.cs').write_bytes(b'beta')
        self._dump(self.manifest, b.inventory(self.source))
        base = b.inventory(self.source); base['a.cs'] = 'f' * 64
        self._dump(self.baseline, base)

    @staticmethod
    def _dump(path, obj):
        path.write_bytes((json.dumps(obj, indent=2, sort_keys=True) + '\n').encode('utf-8'))

    def _run(self, write=False, source=None, manifest=None, baseline=None):
        buf = io.StringIO()
        with contextlib.redirect_stdout(buf):
            rc = rm.run(source or self.source, manifest or self.manifest,
                        baseline or self.baseline, write=write)
        return rc, buf.getvalue()

    # --- preview is read-only -------------------------------------------------
    def test_preview_changes_nothing(self):
        before = self.manifest.read_bytes()
        rc, out = self._run()
        self.assertEqual(rc, 0)
        self.assertEqual(self.manifest.read_bytes(), before)
        self.assertIn('Preview only', out)
        self.assertEqual(sorted(p.name for p in self.pkg.iterdir()),
                         ['BASELINE_SOURCE_MANIFEST.json', 'SOURCE_MANIFEST.json'])

    def test_preview_reports_no_drift_on_matching_tree(self):
        _, out = self._run()
        self.assertIn('Added (on disk, not in manifest): 0', out)
        self.assertIn('Modified (hash differs): 0', out)
        self.assertIn('Removed (in manifest, not on disk): 0', out)

    def test_preview_detects_modified_added_removed(self):
        (self.source / 'a.cs').write_bytes(b'ALPHA-CHANGED')   # modified
        (self.source / 'c.cs').write_bytes(b'gamma')           # added
        (self.source / 'b.cs').unlink()                        # removed
        _, out = self._run()
        self.assertIn('Modified (hash differs): 1', out); self.assertIn('~ a.cs', out)
        self.assertIn('Added (on disk, not in manifest): 1', out); self.assertIn('+ c.cs', out)
        self.assertIn('Removed (in manifest, not on disk): 1', out); self.assertIn('- b.cs', out)
        self.assertIn('Preview only', out)

    # --- writing is explicit and safe ----------------------------------------
    def test_write_requires_explicit_flag(self):
        (self.source / 'a.cs').write_bytes(b'ALPHA-CHANGED')
        before = self.manifest.read_bytes()
        self._run()                                            # preview
        self.assertEqual(self.manifest.read_bytes(), before)   # untouched
        rc, out = self._run(write=True)                        # explicit write
        self.assertEqual(rc, 0)
        self.assertIn('WROTE SOURCE_MANIFEST.json', out)
        self.assertEqual(json.loads(self.manifest.read_text())['a.cs'],
                         b.sha(self.source / 'a.cs'))

    def test_write_never_touches_baseline(self):
        before = self.baseline.read_bytes()
        (self.source / 'a.cs').write_bytes(b'ALPHA-CHANGED')
        _, out = self._run(write=True)
        self.assertEqual(self.baseline.read_bytes(), before)
        self.assertIn('was NOT modified', out)

    def test_write_is_idempotent_on_matching_tree(self):
        before = self.manifest.read_bytes()
        self._run(write=True)
        self.assertEqual(self.manifest.read_bytes(), before)   # same deterministic format

    # --- generated build output refuses the write (correction #1) -------------
    def test_generated_build_files_refuse_write(self):
        (self.source / 'bin').mkdir(); (self.source / 'bin' / 'x.dll').write_bytes(b'MZ')
        (self.source / 'obj').mkdir(); (self.source / 'obj' / 'y.txt').write_bytes(b'obj')
        before = self.manifest.read_bytes()
        _, out = self._run()                                   # preview surfaces them
        self.assertIn('bin/x.dll', out); self.assertIn('obj/y.txt', out)
        rc, out = self._run(write=True)                        # write is REFUSED
        self.assertNotEqual(rc, 0)
        self.assertEqual(self.manifest.read_bytes(), before)   # preserved byte-for-byte
        self.assertIn('REFUSED', out)
        self.assertIn('! bin/x.dll', out); self.assertIn('! obj/y.txt', out)
        self.assertEqual(sorted(p.name for p in self.pkg.iterdir()),
                         ['BASELINE_SOURCE_MANIFEST.json', 'SOURCE_MANIFEST.json'])

    def test_generated_detection_scans_whole_inventory(self):
        # A generated file already present in the manifest must still block the write.
        (self.source / 'obj').mkdir()
        (self.source / 'obj' / 'leaked.txt').write_bytes(b'leaked')
        self._dump(self.manifest, b.inventory(self.source))    # manifest includes it
        before = self.manifest.read_bytes()
        rc, out = self._run(write=True)
        self.assertNotEqual(rc, 0)
        self.assertEqual(self.manifest.read_bytes(), before)
        self.assertIn('obj/leaked.txt', out)

    # --- baseline delta over the union of keys (correction #2) ----------------
    def test_baseline_delta_surfaces_added_and_removed(self):
        base = b.inventory(self.source)
        base['a.cs'] = 'f' * 64      # modified vs disk
        base['old.cs'] = 'c' * 64    # historical file, no longer on disk -> removed
        del base['b.cs']             # baseline lacks b.cs, which is on disk -> added
        self._dump(self.baseline, base)
        (self.source / 'new.cs').write_bytes(b'new')           # another added file
        _, out = self._run()
        self.assertIn('[modified] a.cs', out)
        self.assertIn('[added] b.cs', out)
        self.assertIn('[added] new.cs', out)
        self.assertIn('[removed] old.cs', out)

    def test_baseline_delta_note_present(self):
        _, out = self._run()
        self.assertIn('build_v1.check_source()', out)
        self.assertIn('Manifest maintenance', out)

    def test_baseline_delta_none_without_baseline(self):
        self.baseline.unlink()
        _, out = self._run()
        self.assertIn('No baseline manifest found', out)

    # --- destination safeguards (correction #3) -------------------------------
    def test_manifest_destination_cannot_be_baseline(self):
        before = self.baseline.read_bytes()
        rc, out = self._run(write=True, manifest=self.baseline)
        self.assertNotEqual(rc, 0)
        self.assertIn('REFUSED', out)
        self.assertEqual(self.baseline.read_bytes(), before)

    def test_atomic_write_leaves_no_temp_files(self):
        (self.source / 'a.cs').write_bytes(b'ALPHA-CHANGED')
        self._run(write=True)
        self.assertEqual(sorted(p.name for p in self.pkg.iterdir()),
                         ['BASELINE_SOURCE_MANIFEST.json', 'SOURCE_MANIFEST.json'])

    # --- pure classification logic -------------------------------------------
    def test_analyze_classification(self):
        current = {'x': '1', 'y': '2', 'z': '3'}
        manifest = {'x': '1', 'y': 'CHANGED', 'w': '4'}
        added, removed, modified = rm.analyze(current, manifest)
        self.assertEqual(added, ['z'])
        self.assertEqual(removed, ['w'])
        self.assertEqual(modified, ['y'])

    def test_baseline_delta_classification(self):
        current = {'x': '1', 'y': '2', 'new': '9'}
        baseline = {'x': 'OLD', 'y': '2', 'old': '8'}
        self.assertEqual(rm.baseline_delta(current, baseline),
                         {'x': 'modified', 'new': 'added', 'old': 'removed'})

    def test_baseline_delta_none(self):
        self.assertIsNone(rm.baseline_delta({'x': '1'}, None))

    def test_is_generated(self):
        self.assertTrue(rm.is_generated('bin/x.dll'))
        self.assertTrue(rm.is_generated('obj/y.txt'))
        self.assertTrue(rm.is_generated('src/App/bin/Debug/z.pdb'))
        self.assertFalse(rm.is_generated('src/App/MainWindow.cs'))


if __name__ == '__main__':
    unittest.main()