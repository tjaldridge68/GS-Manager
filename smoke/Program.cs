using GameShark.Transport;
using GameShark.Library;
// All enrollment/history tests use disposable paths. No device discovery or serial calls.
int count=0;
void Check(bool ok,string name){if(!ok)throw new Exception(name);count++;Console.WriteLine("PASS community: "+name);}
bool Denied(Action action){try{action();return false;}catch(InvalidOperationException){return true;}catch(InvalidDataException){return true;}}
// Directory link for the skin-storage regression below: a real symlink on Unix, a junction
// on Windows (mklink /J needs no admin rights and is still a reparse point that
// ResolveLinkTarget resolves). Returns false only if the platform cannot make a link.
bool TryCreateDirLink(string link,string target){
    try{
        if(Environment.OSVersion.Platform==PlatformID.Win32NT){
            var psi=new System.Diagnostics.ProcessStartInfo("cmd.exe","/c mklink /J \""+link+"\" \""+target+"\""){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true};
            using var p=System.Diagnostics.Process.Start(psi);
            p?.WaitForExit();
            return Directory.Exists(link);
        }
        Directory.CreateSymbolicLink(link,target);
        return true;
    }catch{return false;}
}
var root=Path.Combine(Path.GetTempPath(),"gs226_smoke_"+Guid.NewGuid().ToString("N"));
var local=Path.Combine(root,"local");var library=Path.Combine(root,"library");Directory.CreateDirectory(local);Directory.CreateDirectory(Path.Combine(library,"Evidence"));
var adapter=new AdapterCandidate("COM99","synthetic-offline-adapter");var other=new AdapterCandidate("COM98","different-offline-adapter");var moved=adapter with{Port="COM97"};var invalid=new AdapterCandidate("",adapter.Identity);
try{
    Check(!ReviewedRecovery.MatchesAll(local,local,local),"private reviewed database gate closed");
    // Phase190 permanent CurrentState lock removed per user directive (2026-12-24): CurrentState now computes from
    // disk (clean/absent => Available, unfinished reservation => ReservedOrUncertain). Snapshot/database access
    // control is still verified here via SnapshotRestoreHold, which is environment-independent.
    Check(!SnapshotRestoreHold.CurrentAnchors(adapter)&&!SnapshotRestoreHold.CanRepeatRestore(adapter),"private snapshot and database access closed");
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
    IndependentSkinInstallation.Enable(local,library,adapter,true);Check(IndependentSkinInstallation.Available(local,library,adapter)&&IndependentSkinInstallation.Available(local,library,other)&&IndependentSkinInstallation.Available(local,library,moved),"skin enrollment survives adapter and port changes");
    IndependentDatabaseInstallation.Enable(local,library,other,true);Check(IndependentDatabaseInstallation.Available(local,library,adapter),"independent database enrollment");
    IndependentSnapshotInstallation.Enable(local,library,moved,true);Check(IndependentSnapshotInstallation.Available(local,library,adapter)&&IndependentDatabaseInstallation.Available(local,library,adapter)&&IndependentSkinInstallation.Available(local,library,adapter),"independent full enrollment");
    Check(new[]{adapter,other,moved}.All(c=>IndependentSnapshotInstallation.Available(local,library,c)&&IndependentDatabaseInstallation.Available(local,library,c)&&IndependentSkinInstallation.Available(local,library,c)),"mixed historical enrollment endpoints permit all resolved modes");
    Check(!IndependentSnapshotInstallation.Available(local,library,invalid)&&!IndependentDatabaseInstallation.Available(local,library,invalid)&&!IndependentSkinInstallation.Available(local,library,invalid),"malformed current endpoint denied");
    var markerNames=new[]{IndependentReadOnly.MarkerName,IndependentSkinInstallation.MarkerName,IndependentDatabaseInstallation.MarkerName,IndependentSnapshotInstallation.MarkerName};
    var enrolledBytes=markerNames.Select(n=>File.ReadAllBytes(Path.Combine(local,n))).ToArray();
    Check(markerNames.Select((n,i)=>File.ReadAllBytes(Path.Combine(library,n)).SequenceEqual(enrolledBytes[i])).All(x=>x),"original enrollment mirrors remain byte-identical");
    var legacyLocal=Path.Combine(root,"legacy-local");var legacyLibrary=Path.Combine(root,"legacy-library");Directory.CreateDirectory(legacyLocal);Directory.CreateDirectory(Path.Combine(legacyLibrary,"Evidence"));
    IndependentReadOnly.Enroll(legacyLocal,legacyLibrary,true);IndependentSkinInstallation.Enable(legacyLocal,legacyLibrary,adapter,true);IndependentDatabaseInstallation.Enable(legacyLocal,legacyLibrary,adapter,true);IndependentSnapshotInstallation.Enable(legacyLocal,legacyLibrary,adapter,true);
    var legacyBytes=markerNames.Select(n=>File.ReadAllBytes(Path.Combine(legacyLocal,n))).ToArray();
    Check(new[]{other,moved}.All(c=>IndependentSnapshotInstallation.Available(legacyLocal,legacyLibrary,c)&&IndependentDatabaseInstallation.Available(legacyLocal,legacyLibrary,c)&&IndependentSkinInstallation.Available(legacyLocal,legacyLibrary,c)),"legacy same-adapter enrollment usable without migration");
    Check(markerNames.Select((n,i)=>File.ReadAllBytes(Path.Combine(legacyLocal,n)).SequenceEqual(legacyBytes[i])&&File.ReadAllBytes(Path.Combine(legacyLibrary,n)).SequenceEqual(legacyBytes[i])).All(x=>x),"legacy marker bytes preserved");
    // Reserve and abandon a synthetic snapshot on a replacement adapter: no hardware access.
    string snapshotFolder=Path.Combine(local,IndependentSnapshotInstallation.AttemptsName,"restore_session_physical_"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(snapshotFolder);
    byte[] syntheticTarget=new byte[SnapshotReader.NativeSize];"ARSN"u8.CopyTo(syntheticTarget);byte[] transferIdentity=Enumerable.Repeat((byte)1,15).ToArray();transferIdentity.CopyTo(syntheticTarget,4);
    File.WriteAllBytes(Path.Combine(snapshotFolder,"target.gbs"),syntheticTarget);
    File.WriteAllBytes(Path.Combine(snapshotFolder,"physical_session.json"),System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new{transferIdentity=Convert.ToHexString(transferIdentity)}));
    string targetHash=ControlledUpload.Hash(syntheticTarget);
    var hold=IndependentSnapshotInstallation.Reserve(local,library,snapshotFolder,other,targetHash,transferIdentity);
    Check(IndependentSnapshotInstallation.ActiveReservation(local,library,hold,snapshotFolder,other,targetHash),"snapshot reservation on replacement adapter valid");
    Check(!IndependentSnapshotInstallation.ActiveReservation(local,library,hold,snapshotFolder,adapter,targetHash)&&!IndependentSnapshotInstallation.ActiveReservation(local,library,hold,snapshotFolder,moved,targetHash),"snapshot active reservation requires exact endpoint");
    Check(new[]{adapter,other,moved}.All(c=>!IndependentSnapshotInstallation.Available(local,library,c)&&!IndependentDatabaseInstallation.Available(local,library,c)&&!IndependentSkinInstallation.Available(local,library,c)),"pending snapshot blocks all adapters and write modes");
    // User-directed clear of the pending snapshot hold (transient-failure recovery) restores access.
    Check(IndependentSnapshotInstallation.HasPendingHold(local,library),"pending snapshot hold detected");
    Check(IndependentSnapshotInstallation.ClearPendingHold(local,library),"pending snapshot hold cleared");
    Check(!IndependentSnapshotInstallation.HasPendingHold(local,library),"snapshot hold no longer pending");
    Check(new[]{adapter,other,moved}.All(c=>IndependentSnapshotInstallation.Available(local,library,c)&&IndependentDatabaseInstallation.Available(local,library,c)&&IndependentSkinInstallation.Available(local,library,c)),"cleared snapshot hold restores all write modes");
    // A mirrored synthetic skin reservation is provenance, not a completed skin write.
    string skinHistory=Path.Combine(local,IndependentSkinInstallation.HistoryName);Directory.CreateDirectory(skinHistory);
    string skinId="attempt_"+Guid.NewGuid().ToString("N");string skinFolder=Path.Combine(skinHistory,skinId);Directory.CreateDirectory(skinFolder);
    File.WriteAllText(skinHistory+".started.json","Phase210 physical skin history");
    byte[] skinReservation=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new{attempt=skinId,adapter=other,sha256=targetHash,physical=true,utc=DateTimeOffset.UtcNow});
    string skinWitness=Path.Combine(library,"Evidence",IndependentSkinInstallation.EvidenceName,"Witnesses",skinId+".reservation.json");
    File.WriteAllBytes(skinFolder+".reservation.json",skinReservation);File.WriteAllBytes(Path.Combine(skinFolder,"reservation.json"),skinReservation);File.WriteAllBytes(skinWitness,skinReservation);
    Check(IndependentSkinInstallation.ValidProfile(local,library,adapter),"skin reservation provenance may differ from enrollment");
    Check(new[]{adapter,other,moved}.All(c=>!IndependentSnapshotInstallation.Available(local,library,c)&&!IndependentDatabaseInstallation.Available(local,library,c)&&!IndependentSkinInstallation.Available(local,library,c)),"pending skin blocks all adapters and write modes");
    File.Delete(skinWitness);Check(!IndependentSkinInstallation.ValidProfile(local,library,other),"missing skin witness fails closed");
    Directory.Delete(skinHistory,true);File.Delete(skinHistory+".started.json");
    // User-directed clear of a pending skin hold restores the skin gate.
    {
        string skinHistory2=Path.Combine(local,IndependentSkinInstallation.HistoryName);Directory.CreateDirectory(skinHistory2);
        string skinId2="attempt_"+Guid.NewGuid().ToString("N");string skinFolder2=Path.Combine(skinHistory2,skinId2);Directory.CreateDirectory(skinFolder2);
        File.WriteAllText(skinHistory2+".started.json","Phase210 physical skin history");
        byte[] skinRes2=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new{attempt=skinId2,adapter=other,sha256=targetHash,physical=true,utc=DateTimeOffset.UtcNow});
        string skinWit2=Path.Combine(library,"Evidence",IndependentSkinInstallation.EvidenceName,"Witnesses",skinId2+".reservation.json");
        File.WriteAllBytes(skinFolder2+".reservation.json",skinRes2);File.WriteAllBytes(Path.Combine(skinFolder2,"reservation.json"),skinRes2);File.WriteAllBytes(skinWit2,skinRes2);
        Check(!IndependentSkinInstallation.Available(local,library,adapter),"pending skin hold blocks");
        Check(IndependentSkinInstallation.HasPendingHold(local,library),"pending skin hold detected");
        Check(IndependentSkinInstallation.ClearPendingHold(local,library),"pending skin hold cleared");
        Check(!IndependentSkinInstallation.HasPendingHold(local,library),"skin hold no longer pending");
        Check(IndependentSkinInstallation.Available(local,library,adapter),"cleared skin hold restores access");
    }
    string mirror=Path.Combine(library,IndependentSnapshotInstallation.MarkerName);byte[] raw=File.ReadAllBytes(mirror);File.Delete(mirror);
    Check(!IndependentSnapshotInstallation.Available(local,library,adapter)&&!IndependentDatabaseInstallation.Available(local,library,adapter)&&!IndependentSkinInstallation.Available(local,library,adapter),"missing snapshot authorization mirror blocks all writes");File.WriteAllBytes(mirror,raw);
    var auth=new UploadAuthorization(moved,ControlledUpload.Hash(new byte[]{1}),ControlledUpload.Hash(new byte[]{2}),"");auth=auth with{Consent=ControlledUpload.ConsentText(auth)};
    var attempt=IndependentDatabaseInstallation.Reserve(local,library,auth);
    Check(IndependentDatabaseInstallation.ActiveReservation(local,library,attempt,auth),"exact database reservation active");
    Check(!IndependentSnapshotInstallation.Available(local,library,adapter)&&!IndependentDatabaseInstallation.Available(local,library,adapter)&&!IndependentSkinInstallation.Available(local,library,adapter),"pending database attempt blocks all modes");
    Check(new[]{adapter,other,moved}.All(c=>!IndependentSnapshotInstallation.Available(local,library,c)&&!IndependentDatabaseInstallation.Available(local,library,c)&&!IndependentSkinInstallation.Available(local,library,c)),"pending database blocks replacement adapters too");
    var wrong=auth with{Adapter=other};wrong=wrong with{Consent=ControlledUpload.ConsentText(wrong)};
    Check(!IndependentDatabaseInstallation.ActiveReservation(local,library,attempt,wrong),"database active reservation requires exact endpoint");
    Check(markerNames.Select((n,i)=>File.ReadAllBytes(Path.Combine(local,n)).SequenceEqual(enrolledBytes[i])&&File.ReadAllBytes(Path.Combine(library,n)).SequenceEqual(enrolledBytes[i])).All(x=>x),"adapter changes never rewrite enrollment records");
    var changed=auth with{TargetSha256=ControlledUpload.Hash(new byte[]{3})};changed=changed with{Consent=ControlledUpload.ConsentText(changed)};
    Check(!IndependentDatabaseInstallation.ActiveReservation(local,library,attempt,changed),"different target denied");
    Check(IndependentDatabaseInstallation.FindRecovery(local,library,moved)==null,"reservation alone cannot authorize request recovery");
    // User-directed clear of the pending database hold restores access.
    Check(IndependentDatabaseInstallation.HasPendingHold(local,library),"pending database hold detected");
    Check(IndependentDatabaseInstallation.ClearPendingHold(local,library),"pending database hold cleared");
    Check(!IndependentDatabaseInstallation.HasPendingHold(local,library),"database hold no longer pending");
    Check(IndependentDatabaseInstallation.Available(local,library,adapter),"cleared database hold restores access");
    Check(RepeatableSnapshotHistory.FindSnapshotRequestRecovery(local,library,adapter,true)==null,"private snapshot recovery route denied");
    // The read-only database receive buffers on Linux: SerialPort.ReadByte() carries
    // heavy per-byte overhead there, so the wire refills in blocks and one refill must
    // serve a whole frame instead of one syscall per byte. Synthetic fixture; no hardware.
    {
        byte[] frame={0x47,0x42,0x01,0x02,0x00,0xAA,0xBB,0xCC,0xDD,0xEE};
        int cursor=0;int refills=0;
        var wire=new BufferedReadOnlyWire(_=>{},(buf,remaining)=>{refills++;int n=Math.Min(frame.Length-cursor,buf.Length);Array.Copy(frame,cursor,buf,0,n);cursor+=n;return n;},false);
        var got=new byte[frame.Length];
        for(int i=0;i<frame.Length;i++)got[i]=wire.ReadByte(TimeSpan.FromSeconds(1));
        Check(got.SequenceEqual(frame)&&refills==1&&wire.ReadCalls==1,"buffered read-only receive serves a full frame from one refill");
    }
    // Snapshot receive on Linux now rides the same buffered wire (HardwarePane passes
    // bufferedReceive on Linux). Lock in the snapshot allowlist and the buffered refill:
    // the snapshot request must pass, a database request must be refused, and one refill
    // must still serve a whole frame. Synthetic fixture; no hardware.
    {
        var snapWire=new BufferedReadOnlyWire(_=>{},(buf,remaining)=>0,true);
        bool snapFrameAccepted=true;
        try{snapWire.Write(Wire.Encode(1,new byte[]{0x5A}));}catch{snapFrameAccepted=false;}
        Check(snapFrameAccepted,"buffered snapshot wire accepts the snapshot request frame");
        Check(Denied(()=>snapWire.Write(Wire.Encode(1,new byte[]{0x64}))),"buffered snapshot wire rejects a database request frame");
        byte[] snapReply={0x47,0x42,0x01,0x02,0x00,0xAA,0xBB,0xCC,0xDD,0xEE};
        int snapCursor=0;int snapRefills=0;
        var snapReadWire=new BufferedReadOnlyWire(_=>{},(buf,remaining)=>{snapRefills++;int n=Math.Min(snapReply.Length-snapCursor,buf.Length);Array.Copy(snapReply,snapCursor,buf,0,n);snapCursor+=n;return n;},true);
        var snapGot=new byte[snapReply.Length];
        for(int i=0;i<snapReply.Length;i++)snapGot[i]=snapReadWire.ReadByte(TimeSpan.FromSeconds(1));
        Check(snapGot.SequenceEqual(snapReply)&&snapRefills==1&&snapReadWire.ReadCalls==1,"buffered snapshot receive serves a full frame from one refill");
    }
    // Regression (Linux port, W3): linked skin storage must be rejected on every platform.
    // The previous guard tested FileAttributes.ReparsePoint, which is never set on Unix, so
    // a symlinked Skins folder was silently followed on Linux. The cross-platform IsLink guard
    // (ResolveLinkTarget) must reject symlinks (Unix) and junctions (Windows) alike.
    var w3docs=Path.Combine(root,"w3-docs");Directory.CreateDirectory(w3docs);
    var w3mgr=Path.Combine(w3docs,"GameShark Manager");Directory.CreateDirectory(w3mgr);
    var w3target=Path.Combine(w3mgr,"real-target");Directory.CreateDirectory(w3target);
    var w3skins=Path.Combine(w3mgr,LibraryLocation.SkinFolderName);
    bool w3linked=TryCreateDirLink(w3skins,w3target);
    bool w3rejected=false;
    if(w3linked){try{LibraryLocation.Prepare(w3docs,Path.Combine(root,"w3-legacy"));}catch(IOException){w3rejected=true;}}
    Check(!w3linked||w3rejected,"linked skin storage rejected on this platform");
    if(w3linked){try{Directory.Delete(w3skins);}catch{ }}
    Console.WriteLine($"PASS {count} community guard smoke checks; no hardware access");
}finally{Directory.Delete(root,true);}
