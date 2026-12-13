import json, tempfile, unittest
from pathlib import Path
from unittest.mock import patch
import build_v1 as v
import release_common as b

class ReleaseTest(unittest.TestCase):
    def setUp(self):
        t=tempfile.TemporaryDirectory();self.addCleanup(t.cleanup);self.root=Path(t.name);self.pub=self.root/'publish';self.pub.mkdir();self.payload=self.root/'payload'
        for n in v.names()-set(v.DOCS):
            p=self.pub/n;p.parent.mkdir(parents=True,exist_ok=True);p.write_bytes(('synthetic '+n).encode())
        self.old=b.inventory(self.pub);self.old.update({n:b.sha(p) for n,p in v.DOCS.items()});self.old['README.txt']='0'*64
    def test_source_exact(self):self.assertEqual(len(v.check_source()),60)
    def test_seed_free_stage(self):
        m=v.stage(self.pub,self.payload,self.old);self.assertEqual(v.compare(m,self.old),['README.txt']);self.assertEqual(v.check_payload(self.payload,self.old)[0],m)
    def test_desktop_change_allowed(self):
        (self.pub/'GameShark.Desktop.dll').write_bytes(b'new metadata test');m=v.stage(self.pub,self.payload,self.old);self.assertEqual(v.compare(m,self.old),['GameShark.Desktop.dll','README.txt'])
    def test_transport_change_rejected(self):
        (self.pub/'GameShark.Transport.dll').write_bytes(b'drift');self.assertRaises(ValueError,v.stage,self.pub,self.payload,self.old)
    def test_dependency_change_rejected(self):
        (self.pub/'e_sqlite3.dll').write_bytes(b'drift');self.assertRaises(ValueError,v.stage,self.pub,self.payload,self.old)
    def test_config_change_rejected(self):
        (self.pub/'GameShark.Desktop.deps.json').write_bytes(b'drift');self.assertRaises(ValueError,v.stage,self.pub,self.payload,self.old)
    def test_seed_rejected(self):
        (self.pub/'Library.db').write_bytes(b'private');self.assertRaises(ValueError,v.stage,self.pub,self.payload,self.old)
    def test_skin_rejected(self):
        (self.pub/'orb.skn').write_bytes(b'private');self.assertRaises(ValueError,v.stage,self.pub,self.payload,self.old)
    def test_missing_rejected(self):
        (self.pub/'GSManager.exe').unlink();self.assertRaises(ValueError,v.stage,self.pub,self.payload,self.old)
    def test_resealed_drift_rejected(self):
        v.stage(self.pub,self.payload,self.old);(self.payload/'GameShark.Transport.dll').write_bytes(b'drift');m=b.inventory(self.payload);m.pop('SHA256.json');v.write_json(self.payload/'SHA256.json',m);self.assertRaises(ValueError,v.check_payload,self.payload,self.old)
    def test_notice_drift_rejected(self):
        v.stage(self.pub,self.payload,self.old);(self.payload/'LICENSE.txt').write_bytes(b'drift');m=b.inventory(self.payload);m.pop('SHA256.json');v.write_json(self.payload/'SHA256.json',m);self.assertRaises(ValueError,v.check_payload,self.payload,None)
    def test_uncompared_explicit(self):
        v.stage(self.pub,self.payload,None);a=self.root/b.SETUP;a.write_bytes(b'MZ synthetic');rec=v.receipt(self.payload,a,None,{});self.assertFalse(rec['comparison_performed']);self.assertIsNone(rec['non_desktop_binaries_match_baseline']);self.assertFalse(rec['rights_review_complete'])
    def test_local_bundle_and_installed_verification(self):
        v.stage(self.pub,self.payload,None);bundle=self.root/'bundle';bundle.mkdir()
        self.payload.rename(bundle/'runtime');artifact=bundle/b.SETUP;artifact.write_bytes(b'MZ synthetic')
        versions={'synthetic':True};rec=v.receipt(bundle/'runtime',artifact,None,versions)
        v.write_json(bundle/'RELEASE_BUILD_RECEIPT.json',rec)
        (bundle/'SHA256SUMS.txt').write_text(rec['sha256']+'  '+b.SETUP+'\n',encoding='ascii')
        import shutil
        installed=self.root/'installed';shutil.copytree(bundle/'runtime',installed)
        (installed/'unins000.exe').write_bytes(b'synthetic');(installed/'unins000.dat').write_bytes(b'synthetic')
        with patch.object(v,'version_check',return_value=versions):
            v.verify(None,bundle);v.verify(None,bundle,installed)
            (installed/'GameShark.Transport.dll').write_bytes(b'drift')
            self.assertRaises(ValueError,v.verify,None,bundle,installed)
            artifact.write_bytes(b'MZ changed');self.assertRaises(ValueError,v.verify,None,bundle)
    def test_local_payload_extra_data_rejected(self):
        v.stage(self.pub,self.payload,None);(self.payload/'private.skn').write_bytes(b'private')
        m=b.inventory(self.payload);m.pop('SHA256.json');v.write_json(self.payload/'SHA256.json',m)
        self.assertRaises(ValueError,v.check_payload,self.payload,None)
    def test_installer_guards(self):
        s=(v.PKG/'CommunityCandidate.iss').read_text();self.assertIn('AppVersion=1.0.0',s);self.assertIn('VersionInfoTextVersion=1.0.0.0',s);self.assertIn('VersionInfoProductVersion=1.0.0.0',s);self.assertIn('VersionInfoProductTextVersion=1.0.0',s);self.assertIn('AppId=GSManager.Community.ReleaseCandidate',s);self.assertIn('NoReparseParents',s);self.assertNotIn('[UninstallDelete]',s);self.assertNotIn('Library.db',s)
    def test_version_metadata(self):
        mock={'file':'1.0.0.0','product':'1.0.0','assembly':'1.0.0.0'}
        with patch.object(v,'metadata',return_value=mock):self.assertEqual(len(v.version_check(self.payload)),2)
        with patch.object(v,'metadata',return_value=dict(mock,file='0.239.0.0')):self.assertRaises(ValueError,v.version_check,self.payload)
    def installer_metadata(self,**changes):
        app={'file':'1.0.0.0','product':'1.0.0','assembly':'1.0.0.0'}
        installer={'file':'1.0.0.0','product':'1.0.0','assembly':None,'file_numeric':[1,0,0,0],'product_numeric':[1,0,0,0]}
        installer.update(changes)
        return patch.object(v,'metadata',side_effect=[app,app,installer])
    def test_installer_text_format_does_not_override_numeric(self):
        for text in ('1.0.0.0','1.0.0','1, 0, 0, 0','1.0.0.0 '):
            with self.installer_metadata(file=text):
                self.assertEqual(v.version_check(self.payload,self.root/b.SETUP)['installer']['file'],text)
    def test_installer_wrong_numeric_file_rejected(self):
        with self.installer_metadata(file_numeric=[0,239,0,0]):
            self.assertRaises(ValueError,v.version_check,self.payload,self.root/b.SETUP)
    def test_installer_wrong_numeric_product_rejected(self):
        with self.installer_metadata(product_numeric=[1,0,1,0]):
            self.assertRaises(ValueError,v.version_check,self.payload,self.root/b.SETUP)
    def test_installer_missing_numeric_rejected(self):
        with self.installer_metadata(file_numeric=None):
            self.assertRaises(ValueError,v.version_check,self.payload,self.root/b.SETUP)
    def test_file_include(self):
        self.assertRaises(ValueError,b.files_include,['../private.db']);self.assertRaises(ValueError,b.files_include,['A.dll','a.dll']);self.assertIn('DestDir: "{app}\\THIRD_PARTY_NOTICES"',b.files_include(['THIRD_PARTY_NOTICES/a.txt']))
    def test_pinned_baseline(self):
        v.stage(self.pub,self.payload,None)
        with patch.object(b,'PIN',b.sha(self.payload/'SHA256.json')):self.assertEqual(len(v.check_baseline(self.payload)),247)
        self.assertRaises(ValueError,v.check_baseline,self.payload)
class EntryPointTest(unittest.TestCase):
    def test_default_local(self):
        a,r,out=v.options([]);self.assertIsNone(r);self.assertFalse(a.verify);self.assertEqual(out,v.ROOT.parent/v.LOCAL_OUT)
    def test_verify_local(self):
        for flag in ('--verify','--installed'):
            a,r,out=v.options([flag]);self.assertIsNone(r);self.assertEqual(out,v.ROOT.parent/v.LOCAL_OUT)
            self.assertTrue(a.verify if flag=='--verify' else a.installed)
    def test_explicit_local_alias(self):
        self.assertEqual(v.options(['--local-uncompared'])[1:],v.options([])[1:])
    def test_maintainer_explicit_only(self):
        with tempfile.TemporaryDirectory() as d:
            a,r,out=v.options(['--baseline',d]);self.assertEqual(r,Path(d).resolve());self.assertEqual(out,v.ROOT.parent/v.OUT)
    def test_modes_exclusive(self):
        with self.assertRaises(SystemExit):v.options(['--baseline','unused','--local-uncompared'])
    def test_actions_exclusive(self):
        with self.assertRaises(SystemExit):v.options(['--verify','--installed'])
    def test_explicit_output(self):
        with tempfile.TemporaryDirectory() as d:
            out=Path(d)/'bundle';self.assertEqual(v.options(['--output',str(out)])[2],out.resolve())
    def test_public_wrappers(self):
        for name,args in {'BUILD.bat':'--local-uncompared','VERIFY.bat':'--local-uncompared --verify','VERIFY_INSTALLED.bat':'--local-uncompared --installed','BUILD_GS_MANAGER_1.0.0.bat':'--local-uncompared','VERIFY_GS_MANAGER_1.0.0.bat':'--local-uncompared --installed'}.items():
            s=(v.ROOT/name).read_text();self.assertIn('py -3 -u packaging\\build_v1.py '+args+'\n',s);self.assertNotIn('--baseline',s)
    def test_no_implicit_prompt(self):
        with patch('builtins.input',side_effect=AssertionError('unexpected input')):
            self.assertIsNone(v.options([])[1]);self.assertIsNone(v.options(['--verify'])[1]);self.assertIsNone(v.options(['--installed'])[1])
if __name__=='__main__':unittest.main()
