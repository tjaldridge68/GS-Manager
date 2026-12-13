using GameShark.Transport;
// All enrollment/history tests use disposable paths. No device discovery or serial calls.
int count=0;
void Check(bool ok,string name){if(!ok)throw new Exception(name);count++;Console.WriteLine("PASS community: "+name);}
bool Denied(Action action){try{action();return false;}catch(InvalidOperationException){return true;}catch(InvalidDataException){return true;}}
var root=Path.Combine(Path.GetTempPath(),"gs226_smoke_"+Guid.NewGuid().ToString("N"));
var local=Path.Combine(root,"local");var library=Path.Combine(root,"library");Directory.CreateDirectory(local);Directory.CreateDirectory(Path.Combine(library,"Evidence"));
var adapter=new AdapterCandidate("COM99","synthetic-offline-adapter");var other=new AdapterCandidate("COM98","different-offline-adapter");
try{
    Check(!ReviewedRecovery.MatchesAll(local,local,local),"private reviewed database gate closed");
    Check(PhysicalSync.CurrentState()==PhysicalGuardState.ReservedOrUncertain&&!SnapshotRestoreHold.CurrentAnchors(adapter)&&!SnapshotRestoreHold.CanRepeatRestore(adapter),"private snapshot and database access closed");
    Check(!SkinTrial.AllReviewed(local,local,local,local,adapter),"private skin gate closed");
    Check(!typeof(PhysicalSync).Assembly.GetManifestResourceNames().Any(x=>x.StartsWith("ReviewedPhase",StringComparison.Ordinal)),"historical guard resources absent");
    Check(typeof(PhysicalSync).Assembly.GetType("GameShark.Transport.ReviewedSnapshotRecovery")==null,"private recovery implementation absent");
    Check(IndependentReadOnly.Inspect(local,library)==IndependentReadOnlyState.Eligible,"empty profile eligible");
    var legacy=Path.Combine(local,"PhysicalSnapshotRestoreHold_Phase182");Directory.CreateDirectory(legacy);
    Check(IndependentReadOnly.Inspect(local,library)==IndependentReadOnlyState.Blocked&&Denied(()=>IndependentReadOnly.Enroll(local,library,true)),"legacy hold prevents enrollment");Directory.Delete(legacy);
    var legacyDb=Path.Combine(local,"PhysicalWriteHistory");Directory.CreateDirectory(legacyDb);var legacyAttempt=Path.Combine(legacyDb,"attempt_"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(legacyAttempt);
    Check(IndependentReadOnly.Inspect(local,library)==IndependentReadOnlyState.Blocked,"legacy database history prevents enrollment");Directory.Delete(legacyDb,true);
    var evidence=Path.Combine(library,"Evidence","physical_old.zip");File.WriteAllText(evidence,"synthetic");Check(IndependentReadOnly.Inspect(local,library)==IndependentReadOnlyState.Blocked,"legacy evidence prevents enrollment");File.Delete(evidence);
    Check(Denied(()=>IndependentReadOnly.Enroll(local,library,false)),"declined enrollment refused");
    Check(!IndependentDatabaseInstallation.Eligible(local,library,adapter)&&!IndependentSnapshotInstallation.Eligible(local,library,adapter),"no direct independent write enrollment");
    IndependentReadOnly.Enroll(local,library,true);Check(IndependentReadOnly.Inspect(local,library)==IndependentReadOnlyState.Enrolled,"read-only enrollment mirrored");
    Check(!IndependentDatabaseInstallation.Eligible(local,library,adapter)&&!IndependentSnapshotInstallation.Eligible(local,library,adapter),"read-only profile cannot enroll database or snapshot directly");
    IndependentSkinInstallation.Enable(local,library,adapter,true);Check(IndependentSkinInstallation.Available(local,library,adapter)&&!IndependentSkinInstallation.Available(local,library,other),"independent skin adapter binding");
    IndependentDatabaseInstallation.Enable(local,library,adapter,true);Check(IndependentDatabaseInstallation.Available(local,library,adapter),"independent database enrollment");
    IndependentSnapshotInstallation.Enable(local,library,adapter,true);Check(IndependentSnapshotInstallation.Available(local,library,adapter)&&IndependentDatabaseInstallation.Available(local,library,adapter)&&IndependentSkinInstallation.Available(local,library,adapter),"independent full enrollment");
    Check(!IndependentSnapshotInstallation.Available(local,library,other)&&!IndependentDatabaseInstallation.Available(local,library,other),"wrong adapter denied across modes");
    string mirror=Path.Combine(library,IndependentSnapshotInstallation.MarkerName);byte[] raw=File.ReadAllBytes(mirror);File.Delete(mirror);
    Check(!IndependentSnapshotInstallation.Available(local,library,adapter)&&!IndependentDatabaseInstallation.Available(local,library,adapter)&&!IndependentSkinInstallation.Available(local,library,adapter),"missing snapshot authorization mirror blocks all writes");File.WriteAllBytes(mirror,raw);
    var auth=new UploadAuthorization(adapter,ControlledUpload.Hash(new byte[]{1}),ControlledUpload.Hash(new byte[]{2}),"");auth=auth with{Consent=ControlledUpload.ConsentText(auth)};
    var attempt=IndependentDatabaseInstallation.Reserve(local,library,auth);
    Check(IndependentDatabaseInstallation.ActiveReservation(local,library,attempt,auth),"exact database reservation active");
    Check(!IndependentSnapshotInstallation.Available(local,library,adapter)&&!IndependentDatabaseInstallation.Available(local,library,adapter)&&!IndependentSkinInstallation.Available(local,library,adapter),"pending database attempt blocks all modes");
    var changed=auth with{TargetSha256=ControlledUpload.Hash(new byte[]{3})};changed=changed with{Consent=ControlledUpload.ConsentText(changed)};
    Check(!IndependentDatabaseInstallation.ActiveReservation(local,library,attempt,changed),"different target denied");
    Check(IndependentDatabaseInstallation.FindRecovery(local,library,adapter)==null,"reservation alone cannot authorize request recovery");
    Check(RepeatableSnapshotHistory.FindSnapshotRequestRecovery(local,library,adapter,true)==null,"private snapshot recovery route denied");
    Console.WriteLine($"PASS {count} community guard smoke checks; no hardware access");
}finally{Directory.Delete(root,true);}
