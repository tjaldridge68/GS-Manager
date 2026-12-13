using System.Text.Json;
namespace GameShark.Transport;

// Phase190: a separate, permanent reservation for every entered upload.
// Only a validated physical result can seal it. Caller holds the shared lease.
public static partial class RepeatableSnapshotHistory {
    public static string Root=>Path.Combine(Path.GetDirectoryName(PhysicalSync.Root)!,"RepeatableSnapshotRestoreHistory");
    static void Need(bool value,string why){if(!value)throw new InvalidDataException(why);}
    static bool Plain(string path,bool dir){var a=File.GetAttributes(path);return (a&FileAttributes.ReparsePoint)==0&&((a&FileAttributes.Directory)!=0)==dir;}
    static bool Id(string name)=>name.StartsWith("restore_session_physical_",StringComparison.Ordinal)&&Guid.TryParseExact(name[25..],"N",out _);
    static string Full(string path)=>Path.GetFullPath(path);
    static string Name(string folder)=>Path.GetFileName(Path.TrimEndingDirectorySeparator(Full(folder)));
    static bool Same(string? a,string b)=>a is not null&&string.Equals(Full(a),Full(b),OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal);
    static JsonDocument Doc(string p)=>JsonDocument.Parse(File.ReadAllBytes(p));
    static byte[] Read(string p){Need(Plain(p,false),"Unexpected evidence file");return File.ReadAllBytes(p);}
    static string Hash(string p)=>ControlledUpload.Hash(Read(p));
    static void Save(string path,object value){var bytes=JsonSerializer.SerializeToUtf8Bytes(value);using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(bytes);f.Flush(true);}Need(Read(path).SequenceEqual(bytes),"Seal disk mismatch");}
    static Dictionary<string,string> Manifest(string folder,string hold){
        var result=new Dictionary<string,string>(StringComparer.Ordinal){{"@reservation",Hash(Path.Combine(hold,"reservation.json"))}};
        var dirs=new Stack<string>();dirs.Push(folder);int nested=0;
        while(dirs.Count>0){string dir=dirs.Pop();Need(Plain(dir,true),"Evidence directory invalid");foreach(string p in Directory.EnumerateFileSystemEntries(dir)){
            var a=File.GetAttributes(p);Need((a&FileAttributes.ReparsePoint)==0,"Evidence reparse point");
            if((a&FileAttributes.Directory)!=0){Need(++nested<=1,"Unexpected nested evidence directory");dirs.Push(p);}else result.Add(Path.GetRelativePath(folder,p).Replace('\\','/'),Hash(p));
        }}
        Need((nested==1&&result.Count==692)||(nested==0&&result.Count==237&&result.ContainsKey("readback_declined.json")),"Incomplete physical evidence set");return result;
    }
    static void Reservation(string hold,string folder,AdapterCandidate? adapter=null,string? targetHash=null){
        Need(Plain(hold,true)&&Plain(folder,true),"Invalid reservation directories");
        var marker=Read(Path.Combine(hold,"reservation.json"));Need(Read(Path.Combine(folder,"repeatable_reservation.json")).SequenceEqual(marker),"Attempt reservation witness missing or changed");
        using var d=JsonDocument.Parse(marker);var m=d.RootElement;
        Need(m.GetProperty("physical").GetBoolean()&&!m.GetProperty("preRestoreBackup").GetBoolean()&&m.GetProperty("oldHash").ValueKind==JsonValueKind.Null&&Same(m.GetProperty("folder").GetString(),folder),"Invalid physical reservation");
        var actualAdapter=m.GetProperty("adapter").Deserialize<AdapterCandidate>();Need(actualAdapter is not null&&(adapter is null||actualAdapter==adapter),"Reservation adapter mismatch");
        if(m.TryGetProperty("transferIdentity",out var identity)){
            using var s=Doc(Path.Combine(folder,"physical_session.json"));
            Need(s.RootElement.GetProperty("transferIdentity").GetString()==Convert.ToHexString(TransferIdentity.Parse(identity.GetString())),"Reserved transfer identity changed");
        }
        var t=Read(Path.Combine(folder,"target.gbs"));SnapshotRestoreProtocol.ValidateTarget(t);var hash=ControlledUpload.Hash(t);Need(hash==m.GetProperty("newHash").GetString()&&(targetHash is null||targetHash==hash),"Reservation target mismatch");
    }
    static void VerifyTerminal(string hold,string folder){
        Reservation(hold,folder);
        var r=JsonSerializer.Deserialize<SnapshotRestoreSessionResult>(Read(Path.Combine(folder,"session_result.json")))??throw new InvalidDataException("Missing restore result");var upload=r.Upload??throw new InvalidDataException("Missing upload result");
        Need((r.PhysicalVerified&&!r.ReadbackDeclined)&&r.Error is null&&r.IdleConfirmed&&r.BeforeFolder is null&&Same(r.Folder,folder)&&upload is {AllFramesAcknowledged:true,AckDiagnostic:null}&&upload.PossibleGroups.SequenceEqual(Enumerable.Range(0,14))&&upload.AcknowledgedGroups.SequenceEqual(Enumerable.Range(0,14)),"Restore not physically verified");
        using var session=Doc(Path.Combine(folder,"physical_session.json"));using var marker=Doc(Path.Combine(hold,"reservation.json"));var s=session.RootElement;
        Need(!s.GetProperty("replayOnly").GetBoolean()&&s.GetProperty("direct").GetBoolean()&&!s.GetProperty("preRestoreBackup").GetBoolean()&&s.GetProperty("buffered").GetBoolean()&&s.GetProperty("adapter").Deserialize<AdapterCandidate>()==marker.RootElement.GetProperty("adapter").Deserialize<AdapterCandidate>(),"Physical session mismatch");
        var target=Read(Path.Combine(folder,"target.gbs"));
        byte[]? identity=s.TryGetProperty("transferIdentity",out var ti)&&ti.ValueKind!=JsonValueKind.Null?Convert.FromHexString(ti.GetString()!):null;
        if(marker.RootElement.TryGetProperty("transferIdentity",out var bound)){
            Need(identity is not null&&identity.SequenceEqual(TransferIdentity.Parse(bound.GetString())),"Reserved transfer identity mismatch");
        }else throw new InvalidDataException("Community restoration requires a reserved transfer identity");
        var expected=identity is null?target:SnapshotRestoreProtocol.ExpectedWithIdentity(target,identity);
        Need(Read(Path.Combine(folder,"expected_readback.gbs")).SequenceEqual(expected),"Expected snapshot mismatch");
        var plan=identity is null?SnapshotRestoreProtocol.PlanTarget(target):SnapshotRestoreProtocol.PlanTarget(target,identity);for(int i=0;i<225;i++)Need(Read(Path.Combine(folder,$"plan_{i:D3}.bin")).SequenceEqual(plan[i]),"Restore plan mismatch");
        var gpio=Read(Path.Combine(folder,"gpio_trace.bin"));Need(gpio.Length==upload.Exchanges*14,"Upload trace length mismatch");int position=0;
        UploadSample Sample(SnapshotRestoreStep step){Need(position+14<=gpio.Length&&gpio[position]==step.Tx,"Upload trace divergence");var sample=new UploadSample(gpio[position],gpio[position+1],gpio[(position+2)..(position+14)]);position+=14;return sample;}
        var outcome=identity is null?SnapshotRestoreProtocol.ReplayTarget(target,Sample,_=>{},_=>{}):SnapshotRestoreProtocol.ReplayTarget(target,identity,Sample,_=>{},_=>{});
        Need(outcome.AllFramesAcknowledged&&position==gpio.Length&&outcome.Exchanges==upload.Exchanges,"Upload trace not fully acknowledged");
        Need(File.ReadLines(Path.Combine(folder,"upload_usb_trace.txt")).Last().EndsWith("RX 47420202000CFF",StringComparison.Ordinal)&&!File.Exists(Path.Combine(folder,"upload_usb_trace.txt.incomplete")),"USB idle evidence missing");
        if(r.ReadbackDeclined){
            Need(r.AfterFolder is null&&Directory.GetDirectories(folder).Length==0&&identity is not null,"Invalid unverified completion");
            string declinePath=Path.Combine(folder,"readback_declined.json");
            // Missing evidence is an explicit invalid terminal result, not a successful seal.
            Need(File.Exists(declinePath),"Missing readback decline record");
            using var decline=JsonDocument.Parse(Read(declinePath));
            Need(decline.RootElement.GetProperty("declined").GetBoolean()&&decline.RootElement.GetProperty("expectedHash").GetString()==ControlledUpload.Hash(expected),"Invalid readback decline record");
            Need(File.ReadLines(Path.Combine(folder,"session_events.jsonl")).Any(line=>{using var ev=JsonDocument.Parse(line);return ev.RootElement.GetProperty("name").GetString()=="USER_DECLINED_READBACK"&&!ev.RootElement.GetProperty("data").GetProperty("replayOnly").GetBoolean();}),"Missing physical decline event");return;
        }
        var post=Directory.GetDirectories(folder).Single();Need(Same(r.AfterFolder,post)&&Plain(post,true),"Independent readback folder mismatch");
        using var complete=Doc(Path.Combine(post,"completed.json"));var c=complete.RootElement;
        Need(c.GetProperty("readOnly").GetBoolean()&&c.GetProperty("idleConfirmed").GetBoolean()&&c.GetProperty("packets").GetInt32()==225&&c.GetProperty("acks").GetInt32()==225&&c.GetProperty("sha256").GetString()==ControlledUpload.Hash(expected),"Independent readback completion mismatch");
        var packets=new List<byte[]>();for(int i=0;i<225;i++){packets.Add(Read(Path.Combine(post,$"packet_{i:D3}.bin")));var ack=Read(Path.Combine(post,$"ack_{i:D3}.bin"));Need(ack.Length==12&&Wire.VerifyCapture(0xCE,ack[5],ack)==0,"Independent readback ACK invalid");}
        Need(SnapshotReader.Reconstruct(packets).SequenceEqual(expected)&&Read(Path.Combine(post,"snapshot_complete.gbs")).SequenceEqual(expected),"Independent native snapshot mismatch");
        Need(File.ReadLines(Path.Combine(folder,"upload_usb_trace.txt")).Last().EndsWith("RX 47420202000CFF",StringComparison.Ordinal)&&File.ReadLines(Path.Combine(post,"usb_trace.txt")).Last()=="RX 47420202000CFF","USB idle evidence missing");
    }
    // No private header exception or reviewed installation path.
    public static bool AvailableAfterIdentityTrial(string root,string attemptsRoot,AdapterCandidate? adapter=null)=>false;
    static bool ReviewedHeaderEvidence(string root,string attemptsRoot,AdapterCandidate? adapter,bool afterTrial,string? excludedRequest=null)=>false;
    public static bool Available(string root,string attemptsRoot)=>AvailableCore(root,attemptsRoot,false,null);
    static bool AvailableCore(string root,string attemptsRoot,bool reviewedHeaderAbort,string? excludedRequest){try{
        // A second copy in the attempt folder prevents a missing history directory
        // or missing individual hold from silently reopening hardware access.
        if(!Plain(attemptsRoot,true))return false;
        foreach(string folder in Directory.EnumerateDirectories(attemptsRoot,"restore_session_physical_*")){
            if(SnapshotRestoreHold.Held(Path.Combine(folder,"repeatable_reservation.json"))&&!SnapshotRestoreHold.Held(Path.Combine(root,Name(folder))))return false;
        }
        if(!SnapshotRestoreHold.Held(root))return true;
        if(!Plain(root,true))return false;
        foreach(var hold in Directory.EnumerateFileSystemEntries(root)){
            string id=Name(hold);if(!Id(id)||!Plain(hold,true))return false;
            var names=Directory.GetFileSystemEntries(hold).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
            string folder=Path.Combine(attemptsRoot,id);
            if(id==excludedRequest){if(!names.SetEquals(new[]{"reservation.json"}))return false;continue;}
            if(names.SetEquals(new[]{"reservation.json","recovery.json"})){if(!ValidSnapshotRequestRecovery(hold,folder))return false;continue;}
            if(!names.SetEquals(new[]{"reservation.json","seal.json"}))return false;
            var saved=JsonSerializer.Deserialize<Dictionary<string,string>>(Read(Path.Combine(hold,"seal.json")));var actual=Manifest(folder,hold);
            if(saved is null||saved.Count!=actual.Count||actual.Any(k=>!saved.TryGetValue(k.Key,out var h)||h!=k.Value))return false;
            VerifyTerminal(hold,folder);
        }return true;
    }catch{return false;}}
    public static string Reserve(string root,string attemptsRoot,string folder,AdapterCandidate adapter,string targetHash,bool reviewedHeaderRetry=false,byte[]? transferIdentity=null)=>ReserveCore(root,attemptsRoot,folder,adapter,targetHash,reviewedHeaderRetry,transferIdentity,false);
    internal static string ReserveIndependent(string root,string attemptsRoot,string folder,AdapterCandidate adapter,string targetHash,byte[] transferIdentity)=>ReserveCore(root,attemptsRoot,folder,adapter,targetHash,false,TransferIdentity.Require(transferIdentity),true);
    internal static bool OnlyPendingIndependent(string root,string attemptsRoot,string folder)=>AvailableCore(root,attemptsRoot,false,Name(folder));
    static string ReserveCore(string root,string attemptsRoot,string folder,AdapterCandidate adapter,string targetHash,bool reviewedHeaderRetry,byte[]? transferIdentity,bool independent){
        Need(Id(Name(folder))&&Same(Path.GetDirectoryName(Full(folder)),attemptsRoot)&&Plain(attemptsRoot,true)&&Plain(folder,true),"Invalid attempt folder");
        if(transferIdentity is not null)transferIdentity=TransferIdentity.Require(transferIdentity);
        Need(independent&&!reviewedHeaderRetry&&transferIdentity is not null&&Available(root,attemptsRoot),"Independent snapshot authorization required");
        Directory.CreateDirectory(root);Need(Plain(root,true),"Invalid history root");string hold=Path.Combine(root,Name(folder));SnapshotRestoreHold.ReserveDirect(hold,folder,adapter,targetHash,transferIdentity);
        var marker=Read(Path.Combine(hold,"reservation.json"));string witness=Path.Combine(folder,"repeatable_reservation.json");
        using(var f=new FileStream(witness,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(marker);f.Flush(true);}Need(Read(witness).SequenceEqual(marker),"Reservation witness disk mismatch");return hold;
    }
    public static bool PendingMatches(string hold,string folder,AdapterCandidate adapter,string targetHash){try{Reservation(hold,folder,adapter,targetHash);return Directory.GetFileSystemEntries(hold).Select(Path.GetFileName).SequenceEqual(new[]{"reservation.json"});}catch{return false;}}
    public static void Seal(string hold,string folder){
        Need(Directory.GetFileSystemEntries(hold).Select(Path.GetFileName).SequenceEqual(new[]{"reservation.json"}),"Unexpected or already sealed reservation");
        VerifyTerminal(hold,folder);Save(Path.Combine(hold,"seal.json"),Manifest(folder,hold));
    }
}
