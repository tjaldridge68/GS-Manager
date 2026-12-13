using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using GameShark.Library;
namespace GameShark.Transport;

public sealed record SkinUploadResult(int Exchanges,int Acknowledged,int PossibleSectorWrites,string? Error);
public static class SkinUpload {
    public const string TrialHash="661900e50868069935dbb390db7541c5a9ffd92880b376a0abeeeef734cd4ca3";
    public static byte[][] Plan(byte[] skin){
        _=ThemeSkin.Render(skin);
        var frames=new List<byte[]>();
        for(int off=0;off<skin.Length;off+=256){
            int n=Math.Min(256,skin.Length-off);var f=new byte[8+n];
            BinaryPrimitives.WriteUInt16LittleEndian(f,(ushort)off);
            BinaryPrimitives.WriteUInt16LittleEndian(f.AsSpan(2),(ushort)(n|(off+n==skin.Length?0x8000:0)));
            skin.AsSpan(off,n).CopyTo(f.AsSpan(8));
            BinaryPrimitives.WriteUInt16LittleEndian(f.AsSpan(4),(ushort)(f.Take(4).Sum(b=>(int)b)+f.Skip(8).Sum(b=>(int)b)));
            BinaryPrimitives.WriteUInt16LittleEndian(f.AsSpan(6),(ushort)f.Take(6).Sum(b=>(int)b));frames.Add(f);
        }return frames.ToArray();
    }
    public static void RequireTrial(byte[] skin){_=Plan(skin);if(ControlledUpload.Hash(skin)!=TrialHash)throw new InvalidDataException("First live skin trial permits only the unmodified original vanila.skn.");}
    public const string OrbHash="9027ae3ad3b4ed63f7b88ae3e2be3df44cd6025e15522975842b061ef1a432b1";
    public static void RequireOrb(byte[] skin){_=Plan(skin);if(ControlledUpload.Hash(skin)!=OrbHash)throw new InvalidDataException("This live trial permits only the unmodified original orb.skn.");}
    public const string DolphinHash="bb2ccbe87b39897b16a715dc4240a70cd36bb463b945557e3e6be93a78c0a29d";
    public static void RequireDolphin(byte[] skin){_=Plan(skin);if(ControlledUpload.Hash(skin)!=DolphinHash)throw new InvalidDataException("This live trial permits only the unmodified original dolphin.skn.");}
    // Physical selection remains pinned to the six unmodified original disc files.
    static readonly Dictionary<string,string> Originals=new(StringComparer.Ordinal){
        ["6b7b4ac0c1cb41cee085def647c4f5db8fbbc4cffbcfb0f13939ab3d2dbd9f8d"]="coal",
        ["bb2ccbe87b39897b16a715dc4240a70cd36bb463b945557e3e6be93a78c0a29d"]="dolphin",
        ["9027ae3ad3b4ed63f7b88ae3e2be3df44cd6025e15522975842b061ef1a432b1"]="orb",
        ["28fbedd30439b97bc6be1105f23edd15aee756ff2bed21ee929b52fe6fec4d2d"]="sea",
        ["672b177b951a6777222a2f318912e9654d5bb168ef1f2903665dc20be4826af4"]="vain",
        ["661900e50868069935dbb390db7541c5a9ffd92880b376a0abeeeef734cd4ca3"]="vanila",
    };
    public static string RequireOriginal(byte[] skin){_=Plan(skin);if(!Originals.TryGetValue(ControlledUpload.Hash(skin),out var name))throw new InvalidDataException("Live upload supports only the six unmodified original GameShark skins.");return name;}
    // Original command and frame structure; deliberately bounded, no retransmission.
    // Callback samples must include validated GB-Link-USB capture, not just DATA early byte.
    public const int OriginalRequestLimit=1025;
    public static SkinUploadResult Execute(byte[] skin,Func<byte,UploadSample> exchange,Action<int> wait,Action<string,int,int> journal,Action<int>? progress=null,int requestLimit=OriginalRequestLimit){
        if(requestLimit is not (16 or OriginalRequestLimit))throw new ArgumentOutOfRangeException(nameof(requestLimit));
        var frames=Plan(skin);int count=0,acked=0,possible=0;var timer=Stopwatch.StartNew();
        byte X(byte tx){if(count>=6000||timer.Elapsed>TimeSpan.FromMinutes(3))throw new TimeoutException("Skin exchange budget");count++;var s=exchange(tx);if(s.Tx!=tx)throw new InvalidDataException("Skin TX mismatch");return Wire.VerifyCapture(tx,s.Early,s.Capture);}
        void Need(bool ok,string reason){if(!ok)throw new InvalidDataException(reason);}
        void Poll(byte expected){for(int i=0;i<32;i++){wait(i==0?4:1);byte rx=X(0);if(rx==expected)return;Need(rx==0,$"Skin expected {expected:X2}, got {rx:X2}");}throw new TimeoutException("Skin poll limit "+expected.ToString("X2"));}
        try{
            journal("REQUEST_MAY_BE_SENT",-1,count+1);bool accepted=false;
            for(int i=0;i<requestLimit;i++){wait(i==0?350:1);byte rx=X(0x66);if(rx==0x99){accepted=true;break;}Need(rx is 0 or 0xff,"Unexpected skin request reply "+rx.ToString("X2"));}
            Need(accepted,"Skin request not accepted");
            for(int i=0;i<frames.Length;i++){
                wait(4);byte sync=X(0x71);Need(i==0?sync is 0 or 1 or 0x71 or 0x99 or 0xaf:sync==0xaf,"Unexpected skin sync response "+sync.ToString("X2"));Poll(0xad);
                var f=frames[i];bool final=i==frames.Length-1,boundary=i%16==15;
                // A full sector writes before AF; a short final sector writes AFTER AF.
                // Record possible write before the last byte, even if the final AF never arrives.
                if(final||boundary){journal("SECTOR_MAY_WRITE",i,count+f.Length);possible++;}
                for(int j=0;j<f.Length;j++){if(j==0||j==8)wait(4);_=X(f[j]);}
                if(boundary)wait(2000);
                Poll(0xaf);acked++;journal("FRAME_AF",i,count);progress?.Invoke(acked);
                if(final){journal("FINAL_AF_BEFORE_POSSIBLE_FLASH_COMPLETION",i,count);wait(4000);}
            }
            journal("ALL_AF_NOT_VISUALLY_VERIFIED",frames.Length-1,count);return new(count,acked,possible,null);
        }catch(Exception e){return new(count,acked,possible,e.GetType().Name+": "+e.Message);}
    }
}
public sealed record SkinTrialResult(string Folder,string? Archive,string Status,string? Error,SkinUploadResult? Upload);
public static class SkinTrial {
    public static string PreviousRoot=>Path.Combine(Path.GetDirectoryName(PhysicalSync.Root)!,"PhysicalSkinTrial_Phase205");
    public static string VanilaRoot=>Path.Combine(Path.GetDirectoryName(PhysicalSync.Root)!,"PhysicalSkinTrial_Phase207");
    public static string OrbRoot=>Path.Combine(Path.GetDirectoryName(PhysicalSync.Root)!,"PhysicalSkinTrial_Phase208");
    public static string Root=>Path.Combine(Path.GetDirectoryName(PhysicalSync.Root)!,"PhysicalSkinTrial_Phase209");
    public static string RepeatableRoot=>Path.Combine(Path.GetDirectoryName(PhysicalSync.Root)!,"PhysicalSkinHistory_Phase210");
    public static bool AllReviewed(string failed,string vanila,string orb,string dolphin,AdapterCandidate? adapter=null)=>false;
    public static bool HasAttempt()=>!AllReviewed(PreviousRoot,VanilaRoot,OrbRoot,Root)||!SkinHistory.Available(RepeatableRoot);
    public static string Consent(AdapterCandidate adapter,byte[] skin)=>"PHASE210 ONE ORIGINAL SKIN WRITE | "+adapter.Port+" | "+adapter.Identity+" | "+ControlledUpload.Hash(skin);
    public static string ConfirmVisual(SkinTrialResult result,string destination,AdapterCandidate adapter,byte[] skin){
        if(result.Status!="PhysicalAcknowledgedPendingVisualReview"||result.Archive is null||result.Upload is null||result.Upload.Error is not null)throw new InvalidDataException("Only an acknowledged physical upload with archived evidence may be visually confirmed.");
        using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);
        bool independent=Path.GetDirectoryName(Path.GetFullPath(result.Folder))==IndependentSkinInstallation.HistoryRoot;
        if(independent){if(!IndependentSkinInstallation.ProfilePresent(adapter)||Path.GetFullPath(destination)!=IndependentSkinInstallation.EvidenceRoot)throw new InvalidDataException("Independent skin profile or evidence path changed.");}
        else if(!AllReviewed(PreviousRoot,VanilaRoot,OrbRoot,Root,adapter))throw new InvalidDataException("Reviewed skin history changed.");
        SkinHistory.Seal(independent?IndependentSkinInstallation.HistoryRoot:RepeatableRoot,result.Folder,adapter,skin);
        try{
            string path=Path.Combine(destination,"physical_skin_review_"+Guid.NewGuid().ToString("N")+".zip");
            ZipFile.CreateFromDirectory(result.Folder,path+".partial",CompressionLevel.Optimal,true);
            using(var zip=ZipFile.Open(path+".partial",ZipArchiveMode.Update)){zip.CreateEntryFromFile(result.Folder+".reservation.json","skin_trial_reservation.json");zip.CreateEntryFromFile(result.Folder+".seal.json","skin_visual_seal.json");}
            File.Move(path+".partial",path);return path;
        }catch(Exception e){return result.Folder+" (visual seal preserved; review ZIP export failed: "+e.Message+"; initial evidence ZIP: "+result.Archive+")";}
    }
    static void Save(string file,byte[] bytes){using var f=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);f.Write(bytes);f.Flush(true);}
    static void Json(string file,object obj)=>Save(file,JsonSerializer.SerializeToUtf8Bytes(obj));
    static byte[] Expect(IByteTransport io,byte channel){var r=Wire.Read(io,TimeSpan.FromSeconds(3));if(r.Channel!=channel)throw new InvalidDataException("Skin CDC channel");return r.Payload;}
    static byte[] Query(IByteTransport io,string hex){io.Write(Wire.Encode(0,Convert.FromHexString(hex)));return Expect(io,1);}
    static void Equal(byte[] bytes,string hex){if(!bytes.SequenceEqual(Convert.FromHexString(hex)))throw new InvalidDataException("Skin cleanup response");}
    public static SkinTrialResult Run(string destination,byte[] skin,AdapterCandidate adapter,string consent,Action<int>? progress=null){
        skin=(byte[])skin.Clone();_=SkinUpload.RequireOriginal(skin);if(consent!=Consent(adapter,skin))throw new InvalidDataException("Exact skin trial authorization required.");
        using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);
        bool independent=IndependentSkinInstallation.HasMarker();
        if(independent){if(!IndependentSkinInstallation.CanAccess(adapter)||Path.GetFullPath(destination)!=IndependentSkinInstallation.EvidenceRoot)throw new InvalidOperationException("Independent skin authorization or history is unavailable.");}
        else if(!AllReviewed(PreviousRoot,VanilaRoot,OrbRoot,Root,adapter)||!SnapshotRestoreHold.CanRepeatRestore(adapter))throw new InvalidOperationException("Reviewed skin history and resolved prior transfers are required.");
        PhysicalSync.RequireSingle(adapter,DeviceDiscovery.Scan());Directory.CreateDirectory(destination);
        string folder=independent?IndependentSkinInstallation.Reserve(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,skin,adapter):SkinHistory.Reserve(RepeatableRoot,skin,adapter);SkinUploadResult? result=null;string status="Uncertain",error="";string? archive=null;
        try{
            Save(Path.Combine(folder,"target.skn"),skin);var frames=SkinUpload.Plan(skin);for(int i=0;i<frames.Length;i++)Save(Path.Combine(folder,$"plan_{i:D3}.bin"),frames[i]);
            using(var journal=new RestoreAppendJournal(Path.Combine(folder,"events.jsonl"))) {
                using var trace=new FileStream(Path.Combine(folder,"gpio_trace.bin"),FileMode.CreateNew,FileAccess.Write,FileShare.Read);
                using var raw=SnapshotRestoreSession.OpenBufferedPort(adapter);
                using(var wire=new UploadAuditWire(raw,Path.Combine(folder,"upload_usb_trace.txt"))){
                    void Wait(int ms){wire.Note("WAIT_BEGIN "+ms);Thread.Sleep(ms);wire.Note("WAIT_END "+ms);}
                    new ReadLink(wire,Wait).Prepare();journal.Append("PREFLIGHT_OK",new{physical=true},true);
                    UploadSample Exchange(byte tx){wire.Write(Wire.Encode(1,[tx]));var early=Expect(wire,1);if(early.Length!=1)throw new InvalidDataException("Expected singleton DATA");var cap=Query(wire,"4F");trace.WriteByte(tx);trace.WriteByte(early[0]);trace.Write(cap);return new(tx,early[0],cap);}
                    result=SkinUpload.Execute(skin,Exchange,Wait,(kind,seq,ordinal)=>{trace.Flush(true);journal.Append(kind,new{seq,ordinal},true);},progress);
                    trace.Flush(true);if(result.Error is not null||result.Acknowledged!=frames.Length)throw new InvalidDataException(result.Error??"Incomplete skin upload");
                    Equal(Query(wire,"3F02"),"3F010000");Equal(Query(wire,"3F00"),"3F010000");Equal(Query(wire,"4E"),"4E01050000000000");Wire.RequireInvalidated(Query(wire,"4F"));wire.Write(Wire.Encode(0,[1]));Equal(Expect(wire,2),"0CFF");journal.Append("ADAPTER_IDLE_NOT_FLASH_VERIFIED",new{physical=true},true);
                }
                if(File.Exists(Path.Combine(folder,"upload_usb_trace.txt.incomplete")))throw new IOException("Incomplete USB audit");
            }
            status="PhysicalAcknowledgedPendingVisualReview";
        }catch(Exception e){error=e.ToString();}
        try{Json(Path.Combine(folder,"result.json"),new{status,error,result,physical=true});string path=Path.Combine(destination,"physical_skin_trial_"+Guid.NewGuid().ToString("N")+".zip");ZipFile.CreateFromDirectory(folder,path+".partial",CompressionLevel.Optimal,true);using(var zip=ZipFile.Open(path+".partial",ZipArchiveMode.Update))zip.CreateEntryFromFile(folder+".reservation.json","skin_trial_reservation.json");File.Move(path+".partial",path);archive=path;}catch(Exception e){error+="\nEvidence archive: "+e.Message;status="Uncertain";}
        return new(folder,archive,status,error,result);
    }
}
