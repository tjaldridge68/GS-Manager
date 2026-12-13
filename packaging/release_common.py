"""Offline inventory, pinned baseline and installer path helpers."""
import argparse, hashlib, json, os, re, shutil, subprocess, tempfile
from pathlib import Path, PurePosixPath
ROOT=Path(__file__).resolve().parent.parent
PIN='391cca7991a5de37d15736f55f6460d2d325f9b61289429d1e6b4707c80437ce'
SETUP='GSManager_Setup_win-x64.exe'
UNINSTALL={'unins000.exe','unins000.dat','unins000.msg'}
def req(ok,msg):
    if not ok: raise ValueError(msg)
def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest()
def plain(p):return not p.is_symlink() and not getattr(p.lstat(),'st_file_attributes',0)&0x400
def inventory(root):
    req(root.is_dir() and plain(root),'Ordinary folder required')
    out={}
    for p in root.rglob('*'):
        req(plain(p),'Unexpected link/reparse point')
        if p.is_file():out[p.relative_to(root).as_posix()]=sha(p)
        else:req(p.is_dir(),'Unexpected filesystem entry')
    return out
def baseline(root):
    a=inventory(root);req(a.pop('SHA256.json',None)==PIN,'Wrong Phase239 manifest')
    m=json.loads((root/'SHA256.json').read_text(encoding='utf-8'))
    req(len(m)==247 and a==m,'Baseline inventory/hash mismatch')
    return m
def stage(root,payload):
    m=baseline(root);payload.mkdir()
    for n in m:
        dst=payload/n;dst.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(root/n,dst)
    req(inventory(payload)==m,'Staged bytes mismatch')
    shutil.copyfile(root/'SHA256.json',payload/'SHA256.json')
    baseline(payload)
    return m

def files_include(names):
    lines=[]; seen=set()
    for n in sorted(names):
        p=PurePosixPath(n);req(not p.is_absolute() and all(re.fullmatch(r'[A-Za-z0-9_. -]+',s) and s not in ('.','..') and not s.endswith(('.',' ')) for s in p.parts),'Unsafe file name')
        req(n.casefold() not in seen,'Case collision');seen.add(n.casefold())
        dest='{app}'+('\\'+str(p.parent).replace('/','\\') if p.parent.as_posix()!='.' else '')
        lines.append('Source: "payload\\'+n.replace('/','\\')+'"; DestDir: "'+dest+'"; Flags: ignoreversion')
    return '\n'.join(lines)+'\n'
def compiler():
    for var in ('ProgramFiles','ProgramFiles(x86)','LOCALAPPDATA'):
        for rel in ('Inno Setup 7/ISCC.exe','Programs/Inno Setup 7/ISCC.exe'):
            if os.environ.get(var):
                p=Path(os.environ[var])/rel
                if p.is_file():return p
    raise ValueError('Inno Setup 7 ISCC.exe not found')
def ask(label):return Path(input(label).strip().strip('"')).resolve(strict=True)
