using System.IO.Compression;
using System.Text;
using System.Text.Json;
using GameShark.Library;
namespace GameShark.Transport;

// Offline review only. A request rejection is not an upload success or proof of flash contents.
public static partial class RepeatableHistory {
    public sealed record DatabaseRequestCandidate(string Folder,AdapterCandidate Adapter,int Exchanges,string Reason,string BaselineSha256,string TargetSha256,string WitnessSha256,string ManifestSha256);
    public sealed record DatabaseRequestRecord(string Classification,bool UserConfirmedPowerCycle,bool FlashReadbackVerified,DatabaseRequestCandidate Candidate,DateTimeOffset Utc);
    const string DatabaseRequestClass="DatabaseRequestOnlyFailureUserConfirmedPowerCycle";
    static void NeedDb(bool ok,string why){if(!ok)throw new InvalidDataException("Database request recovery: "+why);}
    static bool PlainDb(string p,bool directory){var a=File.GetAttributes(p);return (a&FileAttributes.ReparsePoint)==0&&((a&FileAttributes.Directory)!=0)==directory;}
    static bool IdDb(string id,string prefix)=>id.StartsWith(prefix,StringComparison.Ordinal)&&Guid.TryParseExact(id[prefix.Length..],"N",out _);
    static JsonDocument ReadDb(string path)=>JsonDocument.Parse(File.ReadAllBytes(path));
    static string DigestDb(Dictionary<string,string> files)=>ControlledUpload.Hash(Encoding.UTF8.GetBytes(string.Concat(files.OrderBy(k=>k.Key,StringComparer.Ordinal).Select(k=>k.Key+"\t"+k.Value+"\n"))));
    public static DatabaseRequestCandidate InspectDatabaseRequestFailure(string folder,AdapterCandidate? adapter=null){
        folder=Path.GetFullPath(folder);string id=Path.GetFileName(folder);NeedDb(IdDb(id,"attempt_"),"invalid attempt ID");
        var manifest=Manifest(folder);string witness=folder+".reservation.json";NeedDb(PlainDb(witness,false),"missing reservation witness");
        using var wdoc=ReadDb(witness);var w=wdoc.RootElement;NeedDb(w.GetProperty("attempt").GetString()==id&&w.GetProperty("utc").GetDateTimeOffset()!=default,"reservation witness differs");
        using var syncdoc=ReadDb(Path.Combine(folder,"sync_attempt.lock"));var s=syncdoc.RootElement;
        using var writedoc=ReadDb(Path.Combine(folder,"physical_write.lock"));var wr=writedoc.RootElement;
        var a=s.GetProperty("authorization").Deserialize<UploadAuthorization>()??throw new InvalidDataException("Missing database authorization");
        NeedDb(!s.GetProperty("replayOnly").GetBoolean()&&wr.GetProperty("physical").GetBoolean()&&a.Consent==ControlledUpload.ConsentText(a)&&(adapter is null||a.Adapter==adapter),"physical authorization or adapter differs");
        string sy=s.GetProperty("folder").GetString()!,up=wr.GetProperty("folder").GetString()!;
        string sn=Path.GetFileName(sy),un=Path.GetFileName(up);NeedDb(IdDb(sn,"sync_")&&IdDb(un,"upload_")&&sy==Path.Combine(folder,sn)&&up==Path.Combine(folder,un),"attempt paths differ");
        string initial=Path.Combine(sy,"initial_readback");
        var dirs=Directory.GetDirectories(folder,"*",SearchOption.AllDirectories).Select(p=>Path.GetRelativePath(folder,p).Replace('\\','/')).ToHashSet(StringComparer.Ordinal);
        NeedDb(dirs.SetEquals(new[]{sn,un,sn+"/initial_readback"}),"unexpected or missing evidence directories");
        var required=new HashSet<string>(new[]{"sync_attempt.lock","physical_write.lock"},StringComparer.Ordinal);
        foreach(string n in new[]{"last.bin","pending.bin","target.bin","session_baseline.json","reset_BeforeUpload.json","upload_entered.json","sync_failed.json"})required.Add(sn+"/"+n);
        foreach(string n in new[]{"started.json","session.json","completed.json","database_complete.bin"}.Concat(Enumerable.Range(0,128).SelectMany(i=>new[]{$"packet_{i:D3}.bin",$"ack_{i:D3}.bin"})))required.Add(sn+"/initial_readback/"+n);
        foreach(string n in new[]{"authorization.json","baseline.bin","target.bin","gpio_trace.bin","usb_trace.txt","result.json"})required.Add(un+"/"+n);
        byte[] baseline=File.ReadAllBytes(Path.Combine(sy,"last.bin")),target=File.ReadAllBytes(Path.Combine(sy,"target.bin")),draft=File.ReadAllBytes(Path.Combine(sy,"pending.bin"));
        _=new NativeDatabase(baseline);_=new NativeDatabase(target);_=new NativeDatabase(draft);
        NeedDb(baseline.Length==32768&&target.Length==32768&&!baseline.SequenceEqual(target)&&NativeFlags.ClearActiveGames(draft).SequenceEqual(target)&&ControlledUpload.Hash(baseline)==a.BaselineSha256&&ControlledUpload.Hash(target)==a.TargetSha256&&wr.GetProperty("baseline").GetString()==a.BaselineSha256&&wr.GetProperty("target").GetString()==a.TargetSha256&&wr.GetProperty("Adapter").Deserialize<AdapterCandidate>()==a.Adapter,"approved images differ");
        NeedDb(File.ReadAllBytes(Path.Combine(up,"baseline.bin")).SequenceEqual(baseline)&&File.ReadAllBytes(Path.Combine(up,"target.bin")).SequenceEqual(target),"upload image differs");
        using var auth=ReadDb(Path.Combine(up,"authorization.json"));NeedDb(auth.RootElement.GetProperty("physical").GetBoolean()&&auth.RootElement.GetProperty("a").Deserialize<UploadAuthorization>()==a,"upload authorization differs");
        using var session=ReadDb(Path.Combine(sy,"session_baseline.json"));var sb=session.RootElement;
        NeedDb(!sb.GetProperty("replayOnly").GetBoolean()&&!sb.GetProperty("duplicateRead").GetBoolean()&&sb.GetProperty("freshFolder").GetString()==initial&&sb.GetProperty("sha256").GetString()==a.BaselineSha256,"initial receipt differs");
        _=SessionBaseline.FromCompletedRead(new ReadbackResult(initial,null,baseline,null,null),a.Adapter,sb.GetProperty("loadedAt").GetDateTimeOffset());
        using var reset=ReadDb(Path.Combine(sy,"reset_BeforeUpload.json"));NeedDb(!reset.RootElement.GetProperty("replayOnly").GetBoolean()&&reset.RootElement.GetProperty("stage").GetInt32()==(int)SyncStage.BeforeUpload,"upload readiness differs");
        using var entered=ReadDb(Path.Combine(sy,"upload_entered.json"));NeedDb(entered.RootElement.GetProperty("TargetSha256").GetString()==a.TargetSha256,"entered target differs");
        var result=JsonSerializer.Deserialize<ControlledUploadResult>(File.ReadAllBytes(Path.Combine(up,"result.json")))??throw new InvalidDataException("Missing upload result");
        var o=result.Outcome??throw new InvalidDataException("Missing upload outcome");
        NeedDb(result.Folder==up&&!result.IdleConfirmed&&result.RequestMayHaveBeenSent&&!result.AcceptedRequiresReadback&&(o.Exchanges is 1 or 2)&&o.FramesAcknowledged==0&&o.PossibleGroups.Length==0&&o.AcknowledgedGroups.Length==0&&o.Error is not null&&result.Error is not null,"not a terminal request rejection");
        NeedDb(result.Error!.StartsWith("System.IO.InvalidDataException: "+o.Error+"\r\n",StringComparison.Ordinal)||result.Error!.StartsWith("System.IO.InvalidDataException: "+o.Error+"\n",StringComparison.Ordinal),"outer upload error differs");
        using var failure=ReadDb(Path.Combine(sy,"sync_failed.json"));var f=failure.RootElement;
        NeedDb(f.GetProperty("status").GetInt32()==(int)SyncStatus.RecoveryRequired&&!f.GetProperty("replayOnly").GetBoolean()&&f.GetProperty("freshFolder").GetString()==initial&&f.GetProperty("uploadFolder").GetString()==up&&f.GetProperty("verificationFolder").ValueKind==JsonValueKind.Null&&f.GetProperty("error").GetString()?.StartsWith("System.IO.InvalidDataException: Upload not confirmed; recovery review required: "+result.Error,StringComparison.Ordinal)==true,"sync failure differs");
        byte[] raw=File.ReadAllBytes(Path.Combine(up,"gpio_trace.bin"));NeedDb(raw.Length==14*o.Exchanges,"incomplete GPIO trace");
        for(int i=0;i<raw.Length;i+=14){NeedDb(raw[i]==0x65&&raw[i+1]!=0x9a&&Wire.VerifyCapture(0x65,raw[i+1],raw[(i+2)..(i+14)])!=0x9a,"accepted or non-request byte");}
        int pos=0;var events=new List<UploadEvent>();var replay=UploadProtocol.Replay(target,step=>{if(pos+14>raw.Length||raw[pos]!=step.Tx)throw new InvalidDataException("Unexpected database request replay byte");var sample=new UploadSample(step.Tx,raw[pos+1],raw[(pos+2)..(pos+14)]);pos+=14;return sample;},_=>{},events.Add);
        NeedDb(pos==raw.Length&&replay.Exchanges==o.Exchanges&&replay.FramesAcknowledged==0&&replay.PossibleGroups.Length==0&&replay.AcknowledgedGroups.Length==0&&replay.Error==o.Error&&(o.Error=="InvalidDataException: Unexpected first upload reply"||o.Error!.StartsWith("InvalidDataException: request_second: expected 9A, received ",StringComparison.Ordinal))&&events.SequenceEqual(Enumerable.Range(1,o.Exchanges).Select(i=>new UploadEvent("UPLOAD_REQUEST_MAY_BE_SENT",-1,i))),"strict request replay differs");
        for(int i=0;i<=events.Count;i++){
            string name=$"event_{i+1:D4}.json";required.Add(un+"/"+name);using var ed=ReadDb(Path.Combine(up,name));var e=ed.RootElement;
            if(i==0)NeedDb(e.GetProperty("kind").GetString()=="PREFLIGHT_OK"&&e.GetProperty("data").GetProperty("physical").GetBoolean(),"preflight event differs");
            else NeedDb(e.GetProperty("kind").GetString()==events[i-1].Kind&&e.GetProperty("data").Deserialize<UploadEvent>()==events[i-1],"request event differs");
        }
        NeedDb(required.SetEquals(manifest.Keys),"incomplete or unexpected evidence");
        ValidateDatabaseRequestUsb(Path.Combine(up,"usb_trace.txt"),raw);
        return new(folder,a.Adapter,o.Exchanges,o.Error!,a.BaselineSha256,a.TargetSha256,ControlledUpload.Hash(File.ReadAllBytes(witness)),DigestDb(manifest));
    }
    static void ValidateDatabaseRequestUsb(string file,byte[] raw){
        var lines=File.ReadAllLines(file).Select(l=>l.Split(' ',3)).ToArray();int at=0;DateTimeOffset previous=DateTimeOffset.MinValue;
        (string kind,string value,DateTimeOffset utc) Next(){NeedDb(at<lines.Length&&lines[at].Length==3,"truncated USB transcript");var l=lines[at++];var utc=DateTimeOffset.Parse(l[0],System.Globalization.CultureInfo.InvariantCulture);NeedDb(utc>=previous,"non-monotonic USB timestamp");previous=utc;return(l[1],l[2],utc);}
        void Exact(string kind,string value){var x=Next();NeedDb(x.kind==kind&&x.value==value,"USB transcript differs");}
        void Wait(int ms){var a=Next();var b=Next();string v=ms.ToString(System.Globalization.CultureInfo.InvariantCulture);NeedDb(a.kind=="WAIT_BEGIN"&&b.kind=="WAIT_END"&&a.value==v&&b.value==v&&(b.utc-a.utc).TotalMilliseconds>=ms-1,"incomplete request wait");}
        Exact("TX","47420001000F");var fw=Next();NeedDb(fw.kind=="RX"&&fw.value.Length==20&&fw.value.StartsWith("47420105000F030004",StringComparison.Ordinal),"firmware preflight differs");_=Convert.FromHexString(fw.value);
        Exact("TX","47420002000002");var mode=Next();NeedDb(mode.kind=="RX"&&(mode.value is "474202020008FF47420202000AFF" or "47420202000CFF474202020008FF47420202000AFF"),"mode transition differs");
        Exact("TX","47420002003F00");Exact("RX","47420104003F010000");Exact("TX","47420001004E");Exact("RX","47420108004E01050000000000");Exact("TX","47420002003F01");Exact("RX","47420104003F010001");Exact("TX","47420001004E");Exact("RX","47420108004E01050000200000");Exact("TX","47420001004F");var invalid=Next();NeedDb(invalid.kind=="RX"&&invalid.value.StartsWith("4742010C00",StringComparison.Ordinal),"missing invalidated capture");Wire.RequireInvalidated(Convert.FromHexString(invalid.value[10..]));Exact("TX","474200050030A00F0001");Wait(200);
        for(int i=0;i<raw.Length;i+=14){if(i!=0)Wait(1000);Exact("TX","474201010065");Exact("RX","4742010100"+raw[i+1].ToString("X2"));Exact("TX","47420001004F");Exact("RX","4742010C00"+Convert.ToHexString(raw.AsSpan(i+2,12)));}
        NeedDb(at==lines.Length,"extra or incomplete USB traffic");
    }
    static bool ValidDatabaseRequestRecovery(string folder){try{
        if(!PlainDb(folder+".recovery.json",false))return false;
        var r=JsonSerializer.Deserialize<DatabaseRequestRecord>(File.ReadAllBytes(folder+".recovery.json"));return r is not null&&r.Classification==DatabaseRequestClass&&r.UserConfirmedPowerCycle&&!r.FlashReadbackVerified&&r.Utc!=default&&r.Candidate==InspectDatabaseRequestFailure(folder);
    }catch{return false;}}
    public static DatabaseRequestCandidate? FindDatabaseRequestRecovery(string root,AdapterCandidate adapter){try{
        if(!Directory.Exists(root)||!PlainDb(root,true))return null;DatabaseRequestCandidate? match=null;
        foreach(var folder in Directory.GetDirectories(root)){
            if(SnapshotRestoreHold.Held(folder+".seal.json")||SnapshotRestoreHold.Held(folder+".recovery.json"))continue;
            var candidate=InspectDatabaseRequestFailure(folder,adapter);if(match is not null)return null;match=candidate;
        }
        return match is not null&&StateCore(root,Path.GetFileName(match.Folder))==PhysicalGuardState.Available?match:null;
    }catch{return null;}}
    // Caller holds the global lease, rechecks the device identity, and confirms the physical reset.
    public static string RecoverDatabaseRequest(string root,DatabaseRequestCandidate consent,bool powerCycleConfirmed,string destination){
        NeedDb(powerCycleConfirmed,"power cycle not confirmed");NeedDb(FindDatabaseRequestRecovery(root,consent.Adapter)==consent,"candidate or other history changed");
        var record=new DatabaseRequestRecord(DatabaseRequestClass,true,false,consent,DateTimeOffset.UtcNow);byte[] marker=JsonSerializer.SerializeToUtf8Bytes(record);Directory.CreateDirectory(destination);
        string archive=Path.Combine(destination,"physical_database_request_recovery_"+Guid.NewGuid().ToString("N")+".zip");
        ZipFile.CreateFromDirectory(consent.Folder,archive+".partial",CompressionLevel.Optimal,true);
        using(var zip=ZipFile.Open(archive+".partial",ZipArchiveMode.Update)){zip.CreateEntryFromFile(consent.Folder+".reservation.json","database_attempt_reservation.json");using var entry=zip.CreateEntry("database_request_recovery.json").Open();entry.Write(marker);}
        using(var zip=ZipFile.OpenRead(archive+".partial")){
            var expected=Manifest(consent.Folder);string prefix=Path.GetFileName(consent.Folder)+"/";NeedDb(zip.Entries.Count==expected.Count+2,"archive entry count differs");
            byte[] Bytes(string n){using var stream=(zip.GetEntry(n)??throw new InvalidDataException("Missing archive entry")).Open();using var buffer=new MemoryStream();stream.CopyTo(buffer);return buffer.ToArray();}
            foreach(var pair in expected)NeedDb(ControlledUpload.Hash(Bytes(prefix+pair.Key))==pair.Value,"archive evidence differs");
            NeedDb(ControlledUpload.Hash(Bytes("database_attempt_reservation.json"))==consent.WitnessSha256&&Bytes("database_request_recovery.json").SequenceEqual(marker),"archive witness or record differs");
        }
        File.Move(archive+".partial",archive);NeedDb(FindDatabaseRequestRecovery(root,consent.Adapter)==consent,"candidate changed during archive export");
        using(var stream=new FileStream(consent.Folder+".recovery.json",FileMode.CreateNew,FileAccess.Write,FileShare.None)){stream.Write(marker);stream.Flush(true);}
        NeedDb(ValidDatabaseRequestRecovery(consent.Folder)&&State(root)==PhysicalGuardState.Available,"recovery record not accepted");return archive;
    }
}
