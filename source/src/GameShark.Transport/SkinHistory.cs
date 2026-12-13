using System.Text.Json;
namespace GameShark.Transport;

// Each physical attempt has an independent witness and evidence folder. No auto-retry.
// Acknowledgment + user visual confirmation is explicitly not flash readback.
public static partial class SkinHistory {
    const string Started="Phase210 physical skin history";
    public sealed record SealRecord(string WitnessSha256,Dictionary<string,string> Files);
    static void Save(string path,byte[] data){using var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);f.Write(data);f.Flush(true);}
    static void Json(string path,object obj)=>Save(path,JsonSerializer.SerializeToUtf8Bytes(obj));
    static bool Plain(string path,bool directory){var a=File.GetAttributes(path);return (a&FileAttributes.ReparsePoint)==0&&((a&FileAttributes.Directory)!=0)==directory;}
    static bool ValidId(string id)=>id.StartsWith("attempt_",StringComparison.Ordinal)&&Guid.TryParseExact(id[8..],"N",out _);
    static Dictionary<string,string> Manifest(string folder){
        if(!Plain(folder,true))throw new InvalidDataException("Invalid skin history folder");
        var files=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var p in Directory.EnumerateFileSystemEntries(folder)){
            if(!Plain(p,false))throw new InvalidDataException("Unexpected skin evidence entry");
            files.Add(Path.GetFileName(p),ControlledUpload.Hash(File.ReadAllBytes(p)));
        }return files;
    }
    static JsonDocument Read(string path)=>JsonDocument.Parse(File.ReadAllBytes(path));
    static SkinUploadResult Terminal(string folder,byte[] skin,AdapterCandidate? adapter=null){
        _=SkinUpload.RequireOriginal(skin);string hash=ControlledUpload.Hash(skin),id=Path.GetFileName(folder);
        if(!Plain(folder+".reservation.json",false)||!File.ReadAllBytes(folder+".reservation.json").SequenceEqual(File.ReadAllBytes(Path.Combine(folder,"reservation.json"))))throw new InvalidDataException("Skin reservation witness differs");
        using var res=Read(Path.Combine(folder,"reservation.json"));var r=res.RootElement;
        if(r.GetProperty("attempt").GetString()!=id||!r.GetProperty("physical").GetBoolean()||r.GetProperty("sha256").GetString()!=hash||r.GetProperty("adapter").Deserialize<AdapterCandidate>() is not AdapterCandidate reserved||(adapter is not null&&reserved!=adapter))throw new InvalidDataException("Skin reservation differs");
        if(!skin.SequenceEqual(File.ReadAllBytes(Path.Combine(folder,"target.skn"))))throw new InvalidDataException("Skin target differs");
        using var outcome=Read(Path.Combine(folder,"result.json"));var o=outcome.RootElement;
        var result=o.GetProperty("result").Deserialize<SkinUploadResult>();
        if(!o.GetProperty("physical").GetBoolean()||o.GetProperty("status").GetString()!="PhysicalAcknowledgedPendingVisualReview"||o.GetProperty("error").GetString()!=""||result is null||result.Error is not null||result.Acknowledged!=SkinUpload.Plan(skin).Length||result.PossibleSectorWrites!=(skin.Length+4095)/4096)throw new InvalidDataException("Skin upload is not acknowledged");
        return result;
    }
    // Reconstruct the exact captured host/handheld sequence before a visual seal.
    public static void ValidatePhysicalTrace(string folder,byte[] skin,SkinUploadResult recorded){
        var frames=SkinUpload.Plan(skin);for(int i=0;i<frames.Length;i++)if(!frames[i].SequenceEqual(File.ReadAllBytes(Path.Combine(folder,$"plan_{i:D3}.bin"))))throw new InvalidDataException("Skin frame differs");
        var raw=File.ReadAllBytes(Path.Combine(folder,"gpio_trace.bin"));if(raw.Length!=14*recorded.Exchanges)throw new InvalidDataException("Skin GPIO length differs");
        int pos=0;var passive=new List<(int ms,int ordinal)>();
        var replay=SkinUpload.Execute(skin,tx=>{if(pos+14>raw.Length||raw[pos]!=tx)throw new InvalidDataException("Skin GPIO TX differs");var sample=new UploadSample(tx,raw[pos+1],raw[(pos+2)..(pos+14)]);pos+=14;return sample;},ms=>{if(ms>=2000)passive.Add((ms,pos/14));},(_,_,_)=>{});
        if(replay!=recorded||pos!=raw.Length)throw new InvalidDataException("Skin GPIO replay differs");
        var lines=File.ReadAllLines(Path.Combine(folder,"upload_usb_trace.txt")).Select(l=>l.Split(' ',3)).ToArray();
        var traffic=lines.Where(l=>l[1] is "TX" or "RX").Select(l=>l[1]+" "+l[2]).ToArray();int at=Array.IndexOf(traffic,"TX 474201010066");if(at<0)throw new InvalidDataException("Missing skin request");
        void Next(string value){if(at>=traffic.Length||traffic[at++]!=value)throw new InvalidDataException("Skin USB and GPIO differ");}
        for(int i=0;i<raw.Length;i+=14){Next("TX 4742010100"+raw[i].ToString("X2"));Next("RX 4742010100"+raw[i+1].ToString("X2"));Next("TX 47420001004F");Next("RX 4742010C00"+Convert.ToHexString(raw.AsSpan(i+2,12)));}
        Next("TX 47420002003F02");Next("RX 47420104003F010000");Next("TX 47420002003F00");Next("RX 47420104003F010000");Next("TX 47420001004E");Next("RX 47420108004E01050000000000");Next("TX 47420001004F");
        if(at>=traffic.Length||!traffic[at].StartsWith("RX 4742010C00",StringComparison.Ordinal))throw new InvalidDataException("Missing invalidated skin capture");
        Wire.RequireInvalidated(Convert.FromHexString(traffic[at++][13..]));Next("TX 474200010001");Next("RX 47420202000CFF");if(at!=traffic.Length)throw new InvalidDataException("Extra skin exchanges");
        int ordinal=0;var observed=new List<(int ms,int ordinal)>();(int ms,int ordinal,DateTimeOffset time)? pending=null;
        foreach(var l in lines){if(l[1]=="TX"&&l[2].StartsWith("4742010100",StringComparison.Ordinal))ordinal++;
            if(l[1]=="WAIT_BEGIN"){if(pending is not null)throw new InvalidDataException("Overlapping skin wait");pending=(int.Parse(l[2]),ordinal,DateTimeOffset.Parse(l[0]));}
            if(l[1]=="WAIT_END"){if(pending is not { } w||w.ms!=int.Parse(l[2])||w.ordinal!=ordinal)throw new InvalidDataException("Skin wait mismatch");if(w.ms>=2000){if((DateTimeOffset.Parse(l[0])-w.time).TotalMilliseconds<w.ms-50)throw new InvalidDataException("Short skin passive wait");observed.Add((w.ms,ordinal));}pending=null;}}
        if(pending is not null||!observed.SequenceEqual(passive)||ordinal!=recorded.Exchanges)throw new InvalidDataException("Skin passive wait sequence differs");
        var names=File.ReadAllLines(Path.Combine(folder,"events.jsonl")).Select(l=>{using var d=JsonDocument.Parse(l);return d.RootElement.GetProperty("name").GetString();}).ToArray();
        if(names.FirstOrDefault()!="PREFLIGHT_OK"||names.LastOrDefault()!="ADAPTER_IDLE_NOT_FLASH_VERIFIED"||names.Count(n=>n=="FRAME_AF")!=recorded.Acknowledged||names.Count(n=>n=="SECTOR_MAY_WRITE")!=recorded.PossibleSectorWrites||!names.Contains("ALL_AF_NOT_VISUALLY_VERIFIED"))throw new InvalidDataException("Incomplete skin journal");
    }
    static bool ValidSeal(string folder){
        if(!Plain(folder+".seal.json",false))return false;
        var seal=JsonSerializer.Deserialize<SealRecord>(File.ReadAllBytes(folder+".seal.json"));var actual=Manifest(folder);
        if(seal is null||seal.WitnessSha256!=ControlledUpload.Hash(File.ReadAllBytes(folder+".reservation.json"))||seal.Files.Count!=actual.Count||actual.Any(k=>!seal.Files.TryGetValue(k.Key,out var hash)||hash!=k.Value))return false;
        var skin=File.ReadAllBytes(Path.Combine(folder,"target.skn"));_=Terminal(folder,skin);
        using var visual=Read(Path.Combine(folder,"visual_confirmation.json"));var v=visual.RootElement;
        return v.GetProperty("userConfirmed").GetBoolean()&&!v.GetProperty("flashReadbackVerified").GetBoolean()&&v.GetProperty("sha256").GetString()==ControlledUpload.Hash(skin)&&v.GetProperty("status").GetString()=="PhysicalAcknowledgedUserVisuallyConfirmed";
    }
    public static bool Available(string root)=>AvailableCore(root,null);
    static bool AvailableCore(string root,string? proposed){try{
        string marker=root+".started.json";
        if(!Directory.Exists(root))return !File.Exists(root)&&!File.Exists(marker)&&!Directory.Exists(marker);
        if(!Plain(root,true)||!Plain(marker,false)||File.ReadAllText(marker)!=Started)return false;
        var entries=Directory.GetFileSystemEntries(root);if(entries.Length==0)return false;
        var names=entries.Select(p=>Path.GetFileName(p)).ToHashSet(StringComparer.Ordinal);
        foreach(var p in entries){string n=Path.GetFileName(p),id=n.Split('.')[0];if(!ValidId(id)||!names.Contains(id)||!names.Contains(id+".reservation.json"))return false;
            if(id==proposed){
                if(n!=id&&n!=id+".reservation.json")return false;
                if(!Plain(p,n==id))return false;continue;
            }
            if(names.Contains(id+".recovery.json")){
                if(n!=id&&n!=id+".reservation.json"&&n!=id+".recovery.json")return false;
                if(n==id){if(!Plain(p,true)||!ValidRequestRecovery(p))return false;}
                else if(!Plain(p,false))return false;
                continue;
            }
            if(!names.Contains(id+".seal.json"))return false;
            if(n==id){if(!Plain(p,true)||!ValidSeal(p))return false;}
            else if((n!=id+".reservation.json"&&n!=id+".seal.json")||!Plain(p,false))return false;
        }return true;
    }catch{return false;}}
    // Caller holds the global hardware lease. The witness precedes directory creation.
    public static string Reserve(string root,byte[] skin,AdapterCandidate adapter){
        _=SkinUpload.RequireOriginal(skin);if(!Available(root))throw new InvalidOperationException("Prior skin attempt is unresolved");
        if(!Directory.Exists(root)){Save(root+".started.json",System.Text.Encoding.UTF8.GetBytes(Started));Directory.CreateDirectory(root);}
        string id="attempt_"+Guid.NewGuid().ToString("N"),folder=Path.Combine(root,id);
        byte[] reservation=JsonSerializer.SerializeToUtf8Bytes(new{attempt=id,adapter,sha256=ControlledUpload.Hash(skin),physical=true,utc=DateTimeOffset.UtcNow});
        Save(folder+".reservation.json",reservation);Directory.CreateDirectory(folder);Save(Path.Combine(folder,"reservation.json"),reservation);return folder;
    }
    // Only called after explicit visual confirmation; no independent flash readback is claimed.
    public static void Seal(string root,string folder,AdapterCandidate adapter,byte[] skin){
        if(Path.GetDirectoryName(Path.GetFullPath(folder))!=Path.GetFullPath(root)||!ValidId(Path.GetFileName(folder))||!Plain(folder,true)||File.Exists(folder+".seal.json")||Directory.Exists(folder+".seal.json"))throw new InvalidDataException("Invalid skin attempt for confirmation");
        var actual=Manifest(folder);int count=SkinUpload.Plan(skin).Length;
        var required=new HashSet<string>(new[]{"reservation.json","target.skn","gpio_trace.bin","events.jsonl","upload_usb_trace.txt","result.json"},StringComparer.Ordinal);for(int i=0;i<count;i++)required.Add($"plan_{i:D3}.bin");
        if(!required.SetEquals(actual.Keys))throw new InvalidDataException("Unexpected or missing skin evidence");
        var result=Terminal(folder,skin,adapter);ValidatePhysicalTrace(folder,skin,result);
        Json(Path.Combine(folder,"visual_confirmation.json"),new{userConfirmed=true,flashReadbackVerified=false,sha256=ControlledUpload.Hash(skin),status="PhysicalAcknowledgedUserVisuallyConfirmed",utc=DateTimeOffset.UtcNow});
        Json(folder+".seal.json",new SealRecord(ControlledUpload.Hash(File.ReadAllBytes(folder+".reservation.json")),Manifest(folder)));
        if(!ValidSeal(folder))throw new InvalidDataException("Skin visual seal failed validation");
    }
}
