#!/usr/bin/env python3
"""Offline published directory integrity check; no external dependencies."""
import hashlib
import json
from pathlib import Path, PurePosixPath

root = Path(__file__).resolve().parent
expected = json.loads((root / 'SHA256.json').read_text(encoding='utf-8'))
actual = {}
for path in root.rglob('*'):
    if path.is_symlink() or getattr(path.lstat(), 'st_file_attributes', 0) & 0x400:
        raise SystemExit(f'Unexpected link: {path}')
    if path.is_file() and path != root / 'SHA256.json':
        actual[path.relative_to(root).as_posix()] = hashlib.sha256(path.read_bytes()).hexdigest()
if actual != expected:
    raise SystemExit('Published file verification FAILED (missing, extra or changed files).')
print(f'PASS: {len(actual)} published files match SHA-256 manifest.')
