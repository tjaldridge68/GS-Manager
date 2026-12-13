using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
namespace GameShark.Transport;

// Offline, fail-closed recovery of a complete request-only timeout. No serial access.
public static partial class RepeatableSnapshotHistory {
    public sealed record SnapshotRequestCandidate(string Folder,AdapterCandidate Adapter,int Exchanges,string Reason,string WitnessSha256,string ManifestSha256);
    public sealed record SnapshotRequestRecord(string Classification,bool UserConfirmedPowerCycle,bool FlashReadbackVerified,SnapshotRequestCandidate Candidate,DateTimeOffset Utc);
    const string SnapshotRequestClass="SnapshotRequestOnlyTimeoutUserConfirmedPowerCycle";
    const string TimeoutReason="InvalidDataException: No exact restore ACK A9";
    static Dictionary<string,string> RequestManifest(string hold,string folder){
        Need(Plain(folder,true)&&Plain(hold,true),"Invalid snapshot request history");
        var result=new Dictionary<string,string>(StringComparer.Ordinal){{"@reservation",Hash(Path.Combine(hold,"reservation.json"))}};
        foreach(var entry in Directory.GetFileSystemEntries(folder)){Need(Plain(entry,false),"Unexpected snapshot request evidence entry");result.Add(Path.GetFileName(entry),Hash(entry));}
        return result;
    }
    static string RequestDigest(Dictionary<string,string> m)=>ControlledUpload.Hash(Encoding.UTF8.GetBytes(string.Concat(m.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>p.Key+"\t"+p.Value+"\n"))));
    public static SnapshotRequestCandidate InspectSnapshotRequestFailure(string hold,string folder,AdapterCandidate? adapter=null){
        Need(Id(Name(folder))&&Name(hold)==Name(folder),"Invalid snapshot request ID");
        var m=RequestManifest(hold,folder);Reservation(hold,folder,adapter);
        var required=new HashSet<string>(new[]{"@reservation","repeatable_reservation.json","physical_session.json","target.gbs","expected_readback.gbs","session_events.jsonl","session_result.json","gpio_trace.bin","exchange_timing.bin","exchange_timing_meta.json","upload_usb_trace.txt"},StringComparer.Ordinal);
        for(int i=0;i<225;i++)required.Add($"plan_{i:D3}.bin");
        Need(required.SetEquals(m.Keys),"Unexpected or missing snapshot request files");
        using var marker=Doc(Path.Combine(hold,"reservation.json"));var reservation=marker.RootElement;
        var bound=reservation.GetProperty("adapter").Deserialize<AdapterCandidate>()??throw new InvalidDataException("Missing reserved adapter");
        Need(reservation.GetProperty("utc").GetDateTimeOffset()!=default,"Missing reservation time");
        byte[] identity=TransferIdentity.Parse(reservation.GetProperty("transferIdentity").GetString());
        string hex=Convert.ToHexString(identity);var target=Read(Path.Combine(folder,"target.gbs"));string targetHash=ControlledUpload.Hash(target);
        var expected=SnapshotRestoreProtocol.ExpectedWithIdentity(target,identity);string expectedHash=ControlledUpload.Hash(expected);
        Need(Read(Path.Combine(folder,"expected_readback.gbs")).SequenceEqual(expected),"Expected snapshot differs");
        using var session=Doc(Path.Combine(folder,"physical_session.json"));var s=session.RootElement;
        Need(!s.GetProperty("replayOnly").GetBoolean()&&s.GetProperty("direct").GetBoolean()&&!s.GetProperty("preRestoreBackup").GetBoolean()&&s.GetProperty("buffered").GetBoolean()&&s.GetProperty("adapter").Deserialize<AdapterCandidate>()==bound&&s.GetProperty("transferIdentity").GetString()==hex&&s.GetProperty("utc").GetDateTimeOffset()!=default,"Session differs");
        var plan=SnapshotRestoreProtocol.PlanTarget(target,identity);for(int i=0;i<225;i++)Need(Read(Path.Combine(folder,$"plan_{i:D3}.bin")).SequenceEqual(plan[i]),"Snapshot plan differs");
        var result=JsonSerializer.Deserialize<SnapshotRestoreSessionResult>(Read(Path.Combine(folder,"session_result.json")))??throw new InvalidDataException("Missing snapshot result");
        var o=result.Upload??throw new InvalidDataException("Missing upload result");
        Need(Same(result.Folder,folder)&&result.Status=="Uncertain"&&!result.IdleConfirmed&&result.BeforeFolder is null&&result.AfterFolder is null&&o.Exchanges==32&&o.FramesAcknowledged==0&&o.PossibleGroups.Length==0&&o.AcknowledgedGroups.Length==0&&o.AckDiagnostic is null&&o.Error==TimeoutReason,"Not a complete request-only timeout");
        Need(result.Error?.StartsWith("System.IO.InvalidDataException: "+TimeoutReason+"\r\n",StringComparison.Ordinal)==true||result.Error?.StartsWith("System.IO.InvalidDataException: "+TimeoutReason+"\n",StringComparison.Ordinal)==true,"Outer snapshot failure differs");
        byte[] raw=Read(Path.Combine(folder,"gpio_trace.bin"));Need(raw.Length==32*14,"Incomplete request GPIO");
        for(int i=0;i<raw.Length;i+=14){Need(raw[i]==0x56&&(raw[i+1] is 0 or 0xff),"Non-request or ambiguous early response");byte rx=Wire.VerifyCapture(0x56,raw[i+1],raw[(i+2)..(i+14)]);Need(rx is 0 or 0xff,"Non-idle or ambiguous request response");}
        int pos=0;var events=new List<SnapshotRestoreEvent>();var outcome=SnapshotRestoreProtocol.ReplayTarget(target,identity,step=>{Need(pos+14<=raw.Length&&raw[pos]==step.Tx,"Request replay differs");var sample=new UploadSample(step.Tx,raw[pos+1],raw[(pos+2)..(pos+14)]);pos+=14;return sample;},_=>{},events.Add);
        Need(pos==raw.Length&&outcome.Exchanges==32&&outcome.FramesAcknowledged==0&&outcome.PossibleGroups.Length==0&&outcome.AcknowledgedGroups.Length==0&&outcome.Error==TimeoutReason&&events.Count==65,"Strict request replay differs");
        var lines=File.ReadAllLines(Path.Combine(folder,"session_events.jsonl"));Need(lines.Length==4+events.Count,"Snapshot journal differs");DateTimeOffset last=DateTimeOffset.MinValue;
        for(int i=0;i<lines.Length;i++){
            using var doc=JsonDocument.Parse(lines[i]);var e=doc.RootElement;var data=e.GetProperty("data");var utc=e.GetProperty("utc").GetDateTimeOffset();Need(e.GetProperty("sequence").GetInt32()==i+1&&utc>=last&&utc!=default,"Snapshot journal order differs");last=utc;
            string? name=e.GetProperty("name").GetString();
            if(i==0)Need(name=="NO_PRE_RESTORE_BACKUP"&&data.GetProperty("newHash").GetString()==targetHash&&data.GetProperty("previousSnapshotUnknown").GetBoolean()&&data.GetProperty("transferIdentity").GetString()==hex&&data.GetProperty("expectedHash").GetString()==expectedHash,"Direct session metadata differs");
            else if(i is 1 or 2)Need(name==(i==1?"APPROVED_PHYSICAL":"UPLOAD_ENTERED_PHYSICAL")&&data.GetProperty("oldHash").GetString()=="NOT_BACKED_UP"&&data.GetProperty("newHash").GetString()==targetHash,"Approval or entry differs");
            else if(i==3)Need(name=="PREFLIGHT_OK"&&!data.GetProperty("replayOnly").GetBoolean(),"Physical preflight differs");
            else{var actual=data.Deserialize<SnapshotRestoreEvent>()??throw new InvalidDataException("Missing request event");var ev=events[i-4];Need(name==ev.Kind&&(ev.Kind=="STOP_NO_RETRY"?actual.Kind==ev.Kind&&actual.Frame==ev.Frame&&actual.Exchange==ev.Exchange&&actual.Group==ev.Group&&actual.Detail?.StartsWith("System.IO.InvalidDataException: No exact restore ACK A9",StringComparison.Ordinal)==true:actual==ev),"Request event differs");}
        }
        using var timingDoc=Doc(Path.Combine(folder,"exchange_timing_meta.json"));var tm=timingDoc.RootElement;
        Need(!tm.GetProperty("replayOnly").GetBoolean()&&tm.GetProperty("recordBytes").GetInt32()==36&&tm.GetProperty("frequency").GetInt64()>0&&tm.GetProperty("layout").GetString()=="little endian int32 ordinal, int64 start, data reply, GPIO reply, end; ticks relative to start","Timing metadata differs");
        var timing=Read(Path.Combine(folder,"exchange_timing.bin"));Need(timing.Length==32*36,"Incomplete timing evidence");long end=0;
        for(int i=0;i<32;i++){var b=timing.AsSpan(i*36,36);long start=BinaryPrimitives.ReadInt64LittleEndian(b[4..]),reply=BinaryPrimitives.ReadInt64LittleEndian(b[12..]),gpio=BinaryPrimitives.ReadInt64LittleEndian(b[20..]),finish=BinaryPrimitives.ReadInt64LittleEndian(b[28..]);Need(BinaryPrimitives.ReadInt32LittleEndian(b)==i+1&&start>=end&&reply>=start&&gpio>=reply&&finish>=gpio,"Timing order differs");end=finish;}
        ValidateSnapshotRequestUsb(Path.Combine(folder,"upload_usb_trace.txt"),raw);
        return new(Full(folder),bound,32,TimeoutReason,m["@reservation"],RequestDigest(m));
    }
    static void ValidateSnapshotRequestUsb(string file,byte[] raw){
        var lines=File.ReadAllLines(file).Select(l=>l.Split(' ',3)).ToArray();int at=0;DateTimeOffset previous=DateTimeOffset.MinValue;
        (string kind,string value,DateTimeOffset utc) Next(){Need(at<lines.Length&&lines[at].Length==3,"truncated USB transcript");var l=lines[at++];var utc=DateTimeOffset.Parse(l[0],System.Globalization.CultureInfo.InvariantCulture);Need(utc>=previous,"non-monotonic USB timestamp");previous=utc;return(l[1],l[2],utc);}
        void Exact(string kind,string value){var x=Next();Need(x.kind==kind&&x.value==value,"USB transcript differs");}
        void Wait(int ms){var a=Next();var b=Next();string v=ms.ToString(System.Globalization.CultureInfo.InvariantCulture);Need(a.kind=="WAIT_BEGIN"&&b.kind=="WAIT_END"&&a.value==v&&b.value==v&&(b.utc-a.utc).TotalMilliseconds>=ms-1,"incomplete request wait");}
        Exact("TX","47420001000F");var fw=Next();Need(fw.kind=="RX"&&fw.value.Length==20&&fw.value.StartsWith("47420105000F030004",StringComparison.Ordinal),"firmware preflight differs");_=Convert.FromHexString(fw.value);
        Exact("TX","47420002000002");var mode=Next();Need(mode.kind=="RX"&&(mode.value is "474202020008FF47420202000AFF" or "47420202000CFF474202020008FF47420202000AFF"),"mode transition differs");
        Exact("TX","47420002003F00");Exact("RX","47420104003F010000");Exact("TX","47420001004E");Exact("RX","47420108004E01050000000000");Exact("TX","47420002003F01");Exact("RX","47420104003F010001");Exact("TX","47420001004E");Exact("RX","47420108004E01050000200000");Exact("TX","47420001004F");var invalid=Next();Need(invalid.kind=="RX"&&invalid.value.StartsWith("4742010C00",StringComparison.Ordinal),"missing invalidated capture");Wire.RequireInvalidated(Convert.FromHexString(invalid.value[10..]));Exact("TX","474200050030A00F0001");Wait(200);
        for(int i=0;i<raw.Length;i+=14){if(i!=0)Wait(i==14?350:1);Exact("TX","474201010056");Exact("RX","4742010100"+raw[i+1].ToString("X2"));Exact("TX","47420001004F");Exact("RX","4742010C00"+Convert.ToHexString(raw.AsSpan(i+2,12)));}
        Need(at==lines.Length,"extra or incomplete USB traffic");
    }
    static bool ValidSnapshotRequestRecovery(string hold,string folder){try{
        var r=JsonSerializer.Deserialize<SnapshotRequestRecord>(Read(Path.Combine(hold,"recovery.json")));
        return r is not null&&r.Classification==SnapshotRequestClass&&r.UserConfirmedPowerCycle&&!r.FlashReadbackVerified&&r.Utc!=default&&r.Candidate==InspectSnapshotRequestFailure(hold,folder);
    }catch{return false;}}
    public static SnapshotRequestCandidate? FindSnapshotRequestRecovery(string root,string attempts,AdapterCandidate adapter,bool reviewedInstallation=false){try{
        if(reviewedInstallation||!Plain(root,true)||!Plain(attempts,true))return null;SnapshotRequestCandidate? match=null;
        foreach(var hold in Directory.GetFileSystemEntries(root)){
            if(SnapshotRestoreHold.Held(Path.Combine(hold,"seal.json"))||SnapshotRestoreHold.Held(Path.Combine(hold,"recovery.json")))continue;
            Need(Plain(hold,true)&&Directory.GetFileSystemEntries(hold).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal).SetEquals(new[]{"reservation.json"}),"Unexpected hold entries");
            var c=InspectSnapshotRequestFailure(hold,Path.Combine(attempts,Name(hold)),adapter);if(match is not null)return null;match=c;
        }
        return match is not null&&(reviewedInstallation?ReviewedHeaderEvidence(root,attempts,adapter,true,Name(match.Folder)):AvailableCore(root,attempts,false,Name(match.Folder)))?match:null;
    }catch{return null;}}
    // Caller holds the shared lease; no device commands. Export and validate before writing recovery record.
    public static string RecoverSnapshotRequest(string root,string attempts,SnapshotRequestCandidate consent,bool powerCycleConfirmed,string destination,bool reviewedInstallation=false){
        Need(powerCycleConfirmed,"Power cycle not confirmed");Need(FindSnapshotRequestRecovery(root,attempts,consent.Adapter,reviewedInstallation)==consent,"Candidate or other history changed");
        string hold=Path.Combine(root,Name(consent.Folder));var record=new SnapshotRequestRecord(SnapshotRequestClass,true,false,consent,DateTimeOffset.UtcNow);byte[] marker=JsonSerializer.SerializeToUtf8Bytes(record);Directory.CreateDirectory(destination);
        string archive=Path.Combine(destination,"physical_snapshot_request_recovery_"+Guid.NewGuid().ToString("N")+".zip");
        ZipFile.CreateFromDirectory(consent.Folder,archive+".partial",CompressionLevel.Optimal,true);
        using(var zip=ZipFile.Open(archive+".partial",ZipArchiveMode.Update)){zip.CreateEntryFromFile(Path.Combine(hold,"reservation.json"),"physical_restore_reservation.json");using var entry=zip.CreateEntry("snapshot_request_recovery.json").Open();entry.Write(marker);}
        using(var zip=ZipFile.OpenRead(archive+".partial")){
            var expected=RequestManifest(hold,consent.Folder);string prefix=Name(consent.Folder)+"/";Need(zip.Entries.Count==expected.Count+1,"Recovery archive count differs");
            byte[] Bytes(string n){using var stream=(zip.GetEntry(n)??throw new InvalidDataException("Missing recovery entry")).Open();using var buffer=new MemoryStream();stream.CopyTo(buffer);return buffer.ToArray();}
            foreach(var pair in expected)Need(ControlledUpload.Hash(Bytes(pair.Key=="@reservation"?"physical_restore_reservation.json":prefix+pair.Key))==pair.Value,"Recovery archive evidence differs");
            Need(Bytes("snapshot_request_recovery.json").SequenceEqual(marker),"Recovery archive record differs");
        }
        File.Move(archive+".partial",archive);Need(FindSnapshotRequestRecovery(root,attempts,consent.Adapter,reviewedInstallation)==consent,"Candidate changed during archive export");
        Save(Path.Combine(hold,"recovery.json"),record);
        Need(ValidSnapshotRequestRecovery(hold,consent.Folder)&&(reviewedInstallation?AvailableAfterIdentityTrial(root,attempts,consent.Adapter):Available(root,attempts)),"Recovery record not accepted");return archive;
    }
}
