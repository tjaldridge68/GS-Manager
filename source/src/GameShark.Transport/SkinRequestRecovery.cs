using System.IO.Compression;
using System.Text;
using System.Text.Json;
namespace GameShark.Transport;

// Offline only. This verifier never opens a device, clocks a byte, or modifies
// the failed evidence. Only complete, validated request-only failures qualify.
public static partial class SkinHistory {
    public sealed record RequestRecoveryCandidate(string Folder,AdapterCandidate Adapter,int Exchanges,string Reason,string WitnessSha256,string ManifestSha256);
    public sealed record RequestRecoveryRecord(string Classification,bool UserConfirmedPowerCycle,bool FlashReadbackVerified,string WitnessSha256,string ManifestSha256,AdapterCandidate Adapter,int Exchanges,string Reason,DateTimeOffset Utc);
    const string RequestOnlyClass="RequestOnlyFailureUserConfirmedPowerCycle";
    static string ManifestDigest(Dictionary<string,string> files)=>ControlledUpload.Hash(Encoding.UTF8.GetBytes(string.Concat(files.OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>x.Key+"\t"+x.Value+"\n"))));
    static void NeedRequest(bool ok,string reason){if(!ok)throw new InvalidDataException("Skin request recovery: "+reason);}
    public static RequestRecoveryCandidate InspectRequestFailure(string folder,AdapterCandidate? adapter=null){
        NeedRequest(ValidId(Path.GetFileName(folder)),"invalid attempt ID");
        var files=Manifest(folder);var skin=File.ReadAllBytes(Path.Combine(folder,"target.skn"));_=SkinUpload.RequireOriginal(skin);
        var frames=SkinUpload.Plan(skin);var required=new HashSet<string>(new[]{"reservation.json","target.skn","gpio_trace.bin","events.jsonl","upload_usb_trace.txt","result.json"},StringComparer.Ordinal);
        for(int i=0;i<frames.Length;i++){string name=$"plan_{i:D3}.bin";required.Add(name);NeedRequest(frames[i].SequenceEqual(File.ReadAllBytes(Path.Combine(folder,name))),"planned frame differs");}
        NeedRequest(required.SetEquals(files.Keys),"incomplete or unexpected evidence");
        string witness=folder+".reservation.json";NeedRequest(Plain(witness,false)&&File.ReadAllBytes(witness).SequenceEqual(File.ReadAllBytes(Path.Combine(folder,"reservation.json"))),"reservation mismatch");
        using var reservation=Read(Path.Combine(folder,"reservation.json"));var r=reservation.RootElement;
        var reserved=r.GetProperty("adapter").Deserialize<AdapterCandidate>()??throw new InvalidDataException("Missing reserved adapter");
        NeedRequest(r.GetProperty("attempt").GetString()==Path.GetFileName(folder)&&r.GetProperty("physical").GetBoolean()&&r.GetProperty("sha256").GetString()==ControlledUpload.Hash(skin)&&(adapter is null||reserved==adapter),"identity or target mismatch");
        using var terminal=Read(Path.Combine(folder,"result.json"));var o=terminal.RootElement;
        var recorded=o.GetProperty("result").Deserialize<SkinUploadResult>()??throw new InvalidDataException("Missing terminal result");
        NeedRequest(o.GetProperty("physical").GetBoolean()&&o.GetProperty("status").GetString()=="Uncertain"&&recorded.Acknowledged==0&&recorded.PossibleSectorWrites==0&&(recorded.Exchanges is >=1 and <=SkinUpload.OriginalRequestLimit)&&recorded.Error is not null,"not a completed request failure");
        NeedRequest(o.GetProperty("error").GetString()?.StartsWith("System.IO.InvalidDataException: "+recorded.Error+"\r\n",StringComparison.Ordinal)==true||o.GetProperty("error").GetString()?.StartsWith("System.IO.InvalidDataException: "+recorded.Error+"\n",StringComparison.Ordinal)==true,"outer failure differs");
        var raw=File.ReadAllBytes(Path.Combine(folder,"gpio_trace.bin"));NeedRequest(raw.Length==14*recorded.Exchanges,"incomplete GPIO trace");
        for(int i=0;i<raw.Length;i+=14){NeedRequest(raw[i]==0x66&&raw[i+1]!=0x99&&Wire.VerifyCapture(0x66,raw[i+1],raw[(i+2)..(i+14)])!=0x99,"request acceptance or non-request byte observed");}
        int pos=0;var replayEvents=new List<(string,int,int)>();var replay=SkinUpload.Execute(skin,tx=>{if(pos+14>raw.Length||raw[pos]!=tx)throw new InvalidDataException("Unexpected request replay byte");var sample=new UploadSample(tx,raw[pos+1],raw[(pos+2)..(pos+14)]);pos+=14;return sample;},_=>{},(name,seq,ordinal)=>replayEvents.Add((name,seq,ordinal)));
        NeedRequest(replay==recorded&&pos==raw.Length&&replayEvents.SequenceEqual(new[]{("REQUEST_MAY_BE_SENT",-1,1)})&&(recorded.Error=="InvalidDataException: Skin request not accepted"||recorded.Error!.StartsWith("InvalidDataException: Unexpected skin request reply ",StringComparison.Ordinal)),"strict request replay differs");
        // Require the entire transcript, not just the substring after the first request.
        // Permit the documented optional prior-idle status and variable invalidated capture bytes.
        var lines=File.ReadAllLines(Path.Combine(folder,"upload_usb_trace.txt")).Select(l=>l.Split(' ',3)).ToArray();int at=0;DateTimeOffset previous=DateTimeOffset.MinValue;
        (string kind,string value,DateTimeOffset utc) Next(){NeedRequest(at<lines.Length&&lines[at].Length==3,"truncated USB transcript");var l=lines[at++];var utc=DateTimeOffset.Parse(l[0],System.Globalization.CultureInfo.InvariantCulture);NeedRequest(utc>=previous,"non-monotonic USB timestamp");previous=utc;return(l[1],l[2],utc);}
        void Exact(string kind,string value){var x=Next();NeedRequest(x.kind==kind&&x.value==value,"USB transcript differs");}
        void Wait(int ms){var a=Next();var b=Next();string v=ms.ToString(System.Globalization.CultureInfo.InvariantCulture);NeedRequest(a.kind=="WAIT_BEGIN"&&b.kind=="WAIT_END"&&a.value==v&&b.value==v&&(b.utc-a.utc).TotalMilliseconds>=ms-1,"incomplete request wait");}
        Exact("TX","47420001000F");var fw=Next();NeedRequest(fw.kind=="RX"&&fw.value.Length==20&&fw.value.StartsWith("47420105000F030004",StringComparison.Ordinal),"firmware preflight differs");_=Convert.FromHexString(fw.value);
        Exact("TX","47420002000002");var mode=Next();NeedRequest(mode.kind=="RX"&&(mode.value is "474202020008FF47420202000AFF" or "47420202000CFF474202020008FF47420202000AFF"),"mode transition differs");
        Exact("TX","47420002003F00");Exact("RX","47420104003F010000");Exact("TX","47420001004E");Exact("RX","47420108004E01050000000000");Exact("TX","47420002003F01");Exact("RX","47420104003F010001");Exact("TX","47420001004E");Exact("RX","47420108004E01050000200000");Exact("TX","47420001004F");var invalid=Next();NeedRequest(invalid.kind=="RX"&&invalid.value.StartsWith("4742010C00",StringComparison.Ordinal),"missing invalidated capture");Wire.RequireInvalidated(Convert.FromHexString(invalid.value[10..]));Exact("TX","474200050030A00F0001");Wait(200);
        for(int i=0;i<raw.Length;i+=14){Wait(i==0?350:1);Exact("TX","474201010066");Exact("RX","4742010100"+raw[i+1].ToString("X2"));Exact("TX","47420001004F");Exact("RX","4742010C00"+Convert.ToHexString(raw.AsSpan(i+2,12)));}
        NeedRequest(at==lines.Length,"additional or incomplete USB traffic");
        var events=File.ReadAllLines(Path.Combine(folder,"events.jsonl"));NeedRequest(events.Length==2,"additional or missing journal events");
        using var first=JsonDocument.Parse(events[0]);using var second=JsonDocument.Parse(events[1]);var e=first.RootElement;var f=second.RootElement;
        NeedRequest(e.GetProperty("sequence").GetInt32()==1&&e.GetProperty("name").GetString()=="PREFLIGHT_OK"&&e.GetProperty("data").GetProperty("physical").GetBoolean()&&f.GetProperty("sequence").GetInt32()==2&&f.GetProperty("name").GetString()=="REQUEST_MAY_BE_SENT"&&f.GetProperty("data").GetProperty("seq").GetInt32()==-1&&f.GetProperty("data").GetProperty("ordinal").GetInt32()==1,"journal differs");
        return new(Path.GetFullPath(folder),reserved,recorded.Exchanges,recorded.Error!,ControlledUpload.Hash(File.ReadAllBytes(witness)),ManifestDigest(files));
    }
    static bool ValidRequestRecovery(string folder){try{
        if(!Plain(folder+".recovery.json",false))return false;
        var seal=JsonSerializer.Deserialize<RequestRecoveryRecord>(File.ReadAllBytes(folder+".recovery.json"));var c=InspectRequestFailure(folder);
        return seal is not null&&seal.Classification==RequestOnlyClass&&seal.UserConfirmedPowerCycle&&!seal.FlashReadbackVerified&&seal.Adapter==c.Adapter&&seal.Exchanges==c.Exchanges&&seal.Reason==c.Reason&&seal.WitnessSha256==c.WitnessSha256&&seal.ManifestSha256==c.ManifestSha256&&seal.Utc!=default;
    }catch{return false;}}
    public static RequestRecoveryCandidate? FindRequestRecovery(string root,AdapterCandidate adapter){try{
        if(!Directory.Exists(root)||!Plain(root,true))return null;
        RequestRecoveryCandidate? match=null;
        foreach(var folder in Directory.GetDirectories(root)){
            if(File.Exists(folder+".seal.json")||Directory.Exists(folder+".seal.json")||File.Exists(folder+".recovery.json")||Directory.Exists(folder+".recovery.json"))continue;
            var candidate=InspectRequestFailure(folder,adapter);if(match is not null)return null;match=candidate;
        }
        return match is not null&&AvailableCore(root,Path.GetFileName(match.Folder))?match:null;
    }catch{return null;}}
    // Caller must hold the global hardware lease, re-check adapter identity and obtain
    // explicit power-cycle confirmation. No I/O to the adapter is performed here.
    public static string RecoverRequest(string root,RequestRecoveryCandidate consent,bool powerCycleConfirmed,string destination){
        NeedRequest(powerCycleConfirmed,"power cycle not confirmed");var current=FindRequestRecovery(root,consent.Adapter);
        NeedRequest(current==consent,"candidate or other history changed");
        var record=new RequestRecoveryRecord(RequestOnlyClass,true,false,consent.WitnessSha256,consent.ManifestSha256,consent.Adapter,consent.Exchanges,consent.Reason,DateTimeOffset.UtcNow);
        byte[] marker=JsonSerializer.SerializeToUtf8Bytes(record);Directory.CreateDirectory(destination);
        string archive=Path.Combine(destination,"physical_skin_request_recovery_"+Guid.NewGuid().ToString("N")+".zip");
        ZipFile.CreateFromDirectory(consent.Folder,archive+".partial",CompressionLevel.Optimal,true);
        using(var zip=ZipFile.Open(archive+".partial",ZipArchiveMode.Update)){
            zip.CreateEntryFromFile(consent.Folder+".reservation.json","skin_trial_reservation.json");using var entry=zip.CreateEntry("skin_request_recovery.json").Open();entry.Write(marker);
        }
        using(var zip=ZipFile.OpenRead(archive+".partial")){
            var expected=Manifest(consent.Folder);string prefix=Path.GetFileName(consent.Folder)+"/";
            NeedRequest(zip.Entries.Count==expected.Count+2,"recovery archive entry count differs");
            foreach(var pair in expected){var entry=zip.GetEntry(prefix+pair.Key)??throw new InvalidDataException("Missing recovery archive evidence");using var stream=entry.Open();using var buffer=new MemoryStream();stream.CopyTo(buffer);NeedRequest(ControlledUpload.Hash(buffer.ToArray())==pair.Value,"recovery archive evidence differs");}
            var witnessEntry=zip.GetEntry("skin_trial_reservation.json")??throw new InvalidDataException("Missing recovery archive witness");using(var stream=witnessEntry.Open()){using var buffer=new MemoryStream();stream.CopyTo(buffer);NeedRequest(ControlledUpload.Hash(buffer.ToArray())==consent.WitnessSha256,"recovery archive witness differs");}
            var recordEntry=zip.GetEntry("skin_request_recovery.json")??throw new InvalidDataException("Missing recovery archive record");using(var stream=recordEntry.Open()){using var buffer=new MemoryStream();stream.CopyTo(buffer);NeedRequest(buffer.ToArray().SequenceEqual(marker),"recovery archive record differs");}
        }
        File.Move(archive+".partial",archive);
        // No seal if export or any revalidation fails; the evidence remains held.
        NeedRequest(FindRequestRecovery(root,consent.Adapter)==consent,"candidate changed during archive export");
        Save(consent.Folder+".recovery.json",marker);NeedRequest(ValidRequestRecovery(consent.Folder)&&Available(root),"recovery record not accepted");return archive;
    }
}
