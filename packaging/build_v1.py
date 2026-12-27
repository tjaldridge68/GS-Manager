"""Build GS Manager 1.0.2 on Windows, without user data or hardware access.
Independent local builds are the default. The 1.0.0 historical runtime comparison
is not applicable to this functional hotfix. Local verification does not establish
equivalence to a published installer or release readiness.
"""
import argparse, json, os, re, shutil, subprocess, tempfile
from pathlib import Path
import release_common as b
ROOT=b.ROOT
PKG=ROOT/'packaging'
OUT='GSManager_1.0.2_Community_Preview'
LOCAL_OUT='GSManager_1.0.2_Local_Build'
VERSION='1.0.2'
DESKTOP='src/GameShark.Desktop/GameShark.Desktop.csproj'
ALLOWED={'GSManager.exe','GameShark.Desktop.dll','README.txt'}
DOCS={'README.txt':PKG/'RELEASE_README.txt','VERIFY_PUBLISHED.py':PKG/'runtime_docs/VERIFY_PUBLISHED.py','LICENSE.txt':ROOT/'LICENSE.txt','ACKNOWLEDGMENTS.txt':ROOT/'ACKNOWLEDGMENTS.txt'}
DOCS.update({'THIRD_PARTY_NOTICES/'+n:ROOT/'THIRD_PARTY_NOTICES'/n for n in b.inventory(ROOT/'THIRD_PARTY_NOTICES')})

def read_json(p):return json.loads(p.read_text(encoding='utf-8'))
def write_json(p,v):p.write_bytes((json.dumps(v,indent=2,sort_keys=True)+'\n').encode('utf-8'))
def names():
    a=read_json(PKG/'RUNTIME_FILES.json');b.req(len(a)==len(set(a))==247 and set(DOCS)<=set(a),'Bad runtime allowlist');return set(a)
def check_source():
    old=read_json(PKG/'BASELINE_SOURCE_MANIFEST.json');new=read_json(PKG/'SOURCE_MANIFEST.json')
    b.req(len(old)==60 and old.keys()==new.keys() and {k for k in old if old[k]!=new[k]}=={'src/GameShark.Desktop/HardwarePane.cs', 'src/GameShark.Transport/IndependentSkinInstallation.cs', 'src/GameShark.Transport/IndependentDatabaseInstallation.cs', 'src/GameShark.Transport/DeviceDiscovery.cs', 'src/GameShark.Desktop/GameShark.Desktop.csproj', 'src/GameShark.Transport/IndependentSnapshotInstallation.cs', 'src/GameShark.Transport/SnapshotBackupAttempt.cs', 'src/GameShark.Desktop/CheatPane.cs', 'src/GameShark.Desktop/MainWindow.cs', 'src/GameShark.Library/LibraryLocation.cs', 'src/GameShark.Desktop/ConflictDialog.cs', 'src/GameShark.Transport/ControlledUpload.cs', 'src/GameShark.Transport/IndependentReadOnly.cs', 'src/GameShark.Transport/PhysicalSync.cs', 'src/GameShark.Transport/SnapshotRestoreProtocol.cs', 'src/GameShark.Transport/SnapshotRestoreSession.cs', 'src/GameShark.Transport/UploadProtocol.cs'},'Unexpected source delta')
    b.req(b.inventory(ROOT/'source')==new,'Source tree differs from release inventory; use fresh checkout')
    return new

def check_baseline(runtime):
    m=b.baseline(runtime);b.req(set(m)==names(),'Baseline file list mismatch');return m

def compare(m,baseline):
    b.req(set(m)==names(),'Runtime inventory mismatch')
    if baseline is None:return None
    b.req(m.keys()==baseline.keys(),'Baseline inventory mismatch')
    diff=sorted(k for k in m if m[k]!=baseline[k]);b.req(set(diff)<=ALLOWED,'Unexpected runtime changes: '+', '.join(sorted(set(diff)-ALLOWED)))
    return diff

def stage(publish,payload,baseline):
    a=b.inventory(publish);b.req(set(a)==names()-set(DOCS),'Publish inventory mismatch: missing '+str(sorted((names()-set(DOCS))-set(a)))+'; extra '+str(sorted(set(a)-(names()-set(DOCS)))))
    b.req(not payload.exists(),'Payload already exists');payload.mkdir()
    for n in sorted(a):
        dest=payload/n;dest.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(publish/n,dest)
    for n,src in DOCS.items():
        dest=payload/n;dest.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(src,dest)
    m=b.inventory(payload);compare(m,baseline);write_json(payload/'SHA256.json',m);return m

def check_payload(payload,baseline):
    a=b.inventory(payload);mh=a.pop('SHA256.json',None);b.req(mh is not None and a==read_json(payload/'SHA256.json'),'Payload manifest mismatch')
    b.req(all(a.get(n)==b.sha(src) for n,src in DOCS.items()),'Packaged notices or documentation differ')
    return a,compare(a,baseline)

def cmd(args,cwd,log,env=None):
    with log.open('w',encoding='utf-8') as f:
        p=subprocess.run(args,cwd=cwd,env=env,stdout=f,stderr=subprocess.STDOUT)
    b.req(p.returncode==0,'Command failed; inspect '+log.name)

def publish(w):
    src=w/'source';shutil.copytree(ROOT/'source',src);shutil.copytree(ROOT/'smoke',w/'smoke')
    env=dict(os.environ,DOTNET_CLI_TELEMETRY_OPTOUT='1',MSBUILDDISABLENODEREUSE='1')
    cmd(['dotnet','run','--project',str(w/'smoke/CommunitySmoke.csproj'),'-c','Release','--disable-build-servers'],w,ROOT/'LOCAL_V1_SMOKE.log',env)
    lines=(ROOT/'LOCAL_V1_SMOKE.log').read_text(encoding='utf-8',errors='replace').splitlines()
    # The smoke suite prints its own tally on the final line. Require exactly one
    # well-formed success line without pinning the count, which legitimately changes
    # as guards are added. A failed guard throws, so cmd() already fails the build
    # before this check runs.
    pattern=re.compile(r'PASS (\d+) community guard smoke checks; no hardware access')
    summaries=[m for m in (pattern.fullmatch(l) for l in lines) if m]
    b.req(len(summaries)==1,'Expected exactly one community guard smoke success line')
    print('PASS '+summaries[0].group(1)+' offline community guard checks.',flush=True)
    out=w/'publish'
    cmd(['dotnet','publish',str(src/DESKTOP),'-c','Release','-r','win-x64','--self-contained','true','--disable-build-servers','-p:DebugType=None','-p:DebugSymbols=false','-p:CopyOutputSymbolsToPublishDirectory=false','-p:Deterministic=true','-p:PathMap='+str(src)+'=/_/gsmanager','-o',str(out)],src,ROOT/'LOCAL_V1_PUBLISH.log',env)
    b.req(not (out/'GSManager.exe').exists(),'Unexpected apphost');(out/'GameShark.Desktop.exe').rename(out/'GSManager.exe')
    pins=read_json(PKG/'SOURCE_MANIFEST.json');b.req(all(b.sha(src/n)==h for n,h in pins.items()),'Staged source changed')
    return out

def metadata(path,managed=False):
    env=dict(os.environ,GS_VERSION_FILE=str(path.resolve(strict=True)))
    ps="$p=$env:GS_VERSION_FILE; $v=[Diagnostics.FileVersionInfo]::GetVersionInfo($p); $a=$null;"
    if managed:ps+="$a=[Reflection.AssemblyName]::GetAssemblyName($p).Version.ToString();"
    ps+="[pscustomobject]@{file=$v.FileVersion;product=$v.ProductVersion;assembly=$a;file_numeric=@($v.FileMajorPart,$v.FileMinorPart,$v.FileBuildPart,$v.FilePrivatePart);product_numeric=@($v.ProductMajorPart,$v.ProductMinorPart,$v.ProductBuildPart,$v.ProductPrivatePart)}|ConvertTo-Json -Compress"
    result=subprocess.run(['powershell','-NoProfile','-NonInteractive','-Command',ps],env=env,capture_output=True,text=True,check=True)
    return json.loads(result.stdout)

def version_check(payload,artifact=None):
    # Expected versions derive from VERSION (single source of truth): the .iss and
    # csproj literals must agree with it, or this check fails the build.
    v={'GSManager.exe':metadata(payload/'GSManager.exe'),'GameShark.Desktop.dll':metadata(payload/'GameShark.Desktop.dll',True)}
    file_version=VERSION+'.0'
    numeric=[int(p) for p in VERSION.split('.')]+[0]
    for n,x in v.items():
        b.req(x['file']==file_version and x['product'] in (VERSION,VERSION+'.0'),'Unexpected product/file version: '+n+' '+str(x))
    b.req(v['GameShark.Desktop.dll']['assembly']==file_version,'Unexpected assembly version')
    if artifact:
        v['installer']=metadata(artifact)
        observed=v['installer']
        print('Installer version resource: '+json.dumps(observed,sort_keys=True),flush=True)
        b.req(observed.get('file_numeric')==numeric and observed.get('product_numeric')==numeric,
              'Unexpected installer numeric file/product version: '+str(observed))
    return v

def receipt(payload,artifact,baseline,versions):
    m,diff=check_payload(payload,baseline)
    return {'version':VERSION,'designation':'Community Preview','installer':b.SETUP,'sha256':b.sha(artifact),'size_bytes':artifact.stat().st_size,'runtime_files':len(m),'runtime_manifest_sha256':b.sha(payload/'SHA256.json'),'source_manifest_sha256':b.sha(PKG/'SOURCE_MANIFEST.json'),'baseline_manifest_sha256':b.PIN if baseline is not None else None,'comparison_performed':baseline is not None,'changed_runtime_files':diff,'non_desktop_binaries_match_baseline':True if baseline is not None else None,'smoke_passed':True,'metadata':versions,'bundled_cheat_database':False,'bundled_snapshots':False,'bundled_original_skins':False,'bundled_firmware':False,'signed':False,'rights_review_complete':False,'installation_verified':False}

def build(runtime,out):
    b.req(os.name=='nt','Windows required');b.req(runtime is None,'Historical comparison disabled for hotfix');check_source();baseline=None
    b.req(not out.exists() and out.parent.is_dir() and ROOT not in out.parents and (runtime is None or runtime not in out.parents),'Use new output folder outside inputs')
    w=Path(tempfile.mkdtemp(prefix='gs-v1-',dir=out.parent))
    completed=False
    try:
        published=publish(w);stage(published,w/'payload',baseline);before=b.inventory(w/'payload');version_check(w/'payload')
        print('PASS runtime inventory and version checks; compiling installer.',flush=True)
        shutil.copyfile(PKG/'CommunityCandidate.iss',w/'CommunityCandidate.iss');shutil.copyfile(PKG/'RELEASE_INSTALL_INFO.txt',w/'INSTALL_INFO.txt')
        (w/'RuntimeFiles.iss').write_text(b.files_include(before),encoding='ascii')
        cmd([str(b.compiler()),str(w/'CommunityCandidate.iss')],w,ROOT/'LOCAL_V1_INSTALLER.log')
        result=w/'output';artifact=result/b.SETUP
        b.req(artifact.is_file() and artifact.read_bytes()[:2]==b'MZ' and set(b.inventory(result))=={b.SETUP},'Unexpected compiler output')
        b.req(b.inventory(w/'payload')==before,'Payload changed during compilation');check_source()
        if runtime:b.req(check_baseline(runtime)==baseline,'Baseline changed')
        (w/'payload').rename(result/'runtime');v=version_check(result/'runtime',artifact);rec=receipt(result/'runtime',artifact,baseline,v)
        write_json(result/'RELEASE_BUILD_RECEIPT.json',rec);(result/'SHA256SUMS.txt').write_text(rec['sha256']+'  '+b.SETUP+'\n',encoding='ascii')
        b.req(not out.exists(),'Output already exists');result.rename(out);completed=True
        print('PASS '+VERSION+' installer build. Changed runtime files: '+str(rec['changed_runtime_files']),flush=True)
    finally:
        if completed:
            try:shutil.rmtree(w)
            except OSError:print('WARNING: temporary build folder retained: '+str(w),flush=True)
        else:
            print('FAILED BUILD: temporary folder retained for private inspection (do not distribute): '+str(w),flush=True)

def verify(runtime,out,installed=None):
    b.req(runtime is None,'Historical comparison disabled for hotfix');check_source();baseline=None
    artifact=out/b.SETUP;payload=out/'runtime';v=version_check(payload,artifact)
    rec=receipt(payload,artifact,baseline,v);b.req(read_json(out/'RELEASE_BUILD_RECEIPT.json')==rec,'Receipt mismatch')
    b.req((out/'SHA256SUMS.txt').read_text(encoding='ascii')==rec['sha256']+'  '+b.SETUP+'\n','Installer checksum mismatch')
    if installed is not None:
        actual=b.inventory(installed);exp=b.inventory(payload);extra=actual.keys()-exp.keys()
        b.req({'unins000.exe','unins000.dat'}<=extra<=b.UNINSTALL and all(actual.get(n)==h for n,h in exp.items()),'Installed files mismatch')
        print('PASS installed '+VERSION+' program files. Personal library not inspected.')
    else:print('PASS '+VERSION+' build bundle verification. Installation not tested.')

def options(argv=None):
    p=argparse.ArgumentParser(description=__doc__)
    mode=p.add_mutually_exclusive_group()
    mode.add_argument('--baseline',type=Path,help=argparse.SUPPRESS)
    mode.add_argument('--local-uncompared',action='store_true',help='Explicit local mode (also the default)')
    action=p.add_mutually_exclusive_group()
    action.add_argument('--verify',action='store_true',help='Verify an existing local build bundle')
    action.add_argument('--installed',action='store_true',help='Verify bundle and installed program files')
    p.add_argument('--output',type=Path,help='Override the build bundle directory')
    a=p.parse_args(argv)
    if a.baseline: p.error('Historical runtime comparison is not applicable to the 1.0.1 hotfix; use the 1.0.0 source tag for that comparison')
    runtime=None
    out=(a.output if a.output else ROOT.parent/(OUT if runtime else LOCAL_OUT)).resolve()
    return a,runtime,out

def main(argv=None):
    a,runtime,out=options(argv)
    b.req(os.name=='nt','Windows required')
    print('Mode: '+('maintainer historical comparison' if runtime else 'independent local build / verification (no historical comparison)'),flush=True)
    print('Build bundle: '+str(out),flush=True)
    if a.verify or a.installed:
        b.req(out.is_dir(),'Build bundle not found. Run BUILD.bat first, or pass --output for an existing bundle.')
        verify(runtime,out,Path(os.environ['LOCALAPPDATA'])/'Programs/GSManager' if a.installed else None)
    else:
        build(runtime,out);verify(runtime,out)
if __name__=='__main__':main()
