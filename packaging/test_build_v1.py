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
if __name__=='__main__':unittest.main()
