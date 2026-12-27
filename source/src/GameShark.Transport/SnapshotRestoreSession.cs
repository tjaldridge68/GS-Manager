using System.Text.Json;
using System.IO.Compression;
using System.IO.Ports;
using System.Diagnostics;
namespace GameShark.Transport;

public enum SnapshotRestoreStage { Backup, Upload, Verify }
public sealed record SnapshotRestoreProgress(SnapshotRestoreStage Stage,int Packets,int TotalPackets);
public sealed record SnapshotRestoreSessionResult(string Folder,string Status,string? Error,SnapshotRestoreOutcome? Upload,bool IdleConfirmed,string? BeforeFolder,string? AfterFolder){
    public bool ReplayVerified=>Status=="ReplayVerified";
    public bool PhysicalVerified=>Status=="PhysicalVerified";
    [System.Text.Json.Serialization.JsonIgnore] public bool ReadbackDeclined=>Status=="PhysicalUploadAcknowledgedReadbackDeclined";
}
// Shared fixed protocol; the physical entry alone owns the serial opener and persistent hold.
public static class SnapshotRestoreSession {
    static void Need(bool ok,string why){if(!ok)throw new InvalidDataException(why);}
    static void Save(string path,byte[] bytes){using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(bytes);f.Flush(true);}Need(File.ReadAllBytes(path).SequenceEqual(bytes),"Evidence disk mismatch");}
    static void Json(string path,object data)=>Save(path,JsonSerializer.SerializeToUtf8Bytes(data));
    public static byte[] ExpectedReadback(byte[] current,byte[] target){
        _=SnapshotRestoreProtocol.Plan(current,target);var expected=(byte[])target.Clone();current.AsSpan(4,15).CopyTo(expected.AsSpan(4));return expected;
    }
    public static SnapshotRestoreSessionResult RunReplay(string root,byte[] target,Func<SnapshotRestoreStage,IByteTransport> open,Func<SnapshotRestoreStage,bool> ready,Func<string,string,bool> approve,Action<int> wait,Action<SnapshotRestoreProgress>? progress=null)=>Run(root,target,open,ready,approve,wait,progress,null,null);
    public static SnapshotRestoreSessionResult RunDirectReplay(string root,byte[] target,Func<SnapshotRestoreStage,IByteTransport> open,Func<SnapshotRestoreStage,bool> ready,Func<string,string,bool> approve,Action<int> wait,Action<SnapshotRestoreProgress>? progress=null)=>Run(root,target,open,ready,approve,wait,progress,null,null,true);
    public static SnapshotRestoreSessionResult RunBufferedReplay(string root,byte[] target,Func<SnapshotRestoreStage,IByteTransport> open,Func<SnapshotRestoreStage,bool> ready,Func<string,string,bool> approve,Action<int> wait,Action<SnapshotRestoreProgress>? progress=null)=>Run(root,target,open,ready,approve,wait,progress,null,null,true,true);
    public static SnapshotRestoreSessionResult RunIdentityReplay(string root,byte[] target,byte[] identity,Func<SnapshotRestoreStage,IByteTransport> open,Func<SnapshotRestoreStage,bool> ready,Func<string,string,bool> approve,Action<int> wait,Action<SnapshotRestoreProgress>? progress=null,Func<bool>? confirmReadback=null)=>Run(root,target,open,ready,approve,wait,progress,null,null,true,true,identity,confirmReadback);
    public static PhysicalSnapshotRestoreResult RunPhysical(string destination,byte[] target,byte[] transferIdentity,AdapterCandidate adapter,Func<SnapshotRestoreStage,bool> ready,Func<string,string,bool> approve,Action<SnapshotRestoreProgress>? progress=null,Func<bool>? confirmReadback=null,SnapshotBackupResult? preRestoreBackup=null){
        target=(byte[])target.Clone();SnapshotRestoreProtocol.ValidateTarget(target);
        using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);
        byte[] identity=TransferIdentity.Require(transferIdentity);
        bool independent=IndependentSnapshotInstallation.HasMarker();
        bool Available()=>independent?IndependentSnapshotInstallation.CanAccess(adapter):SnapshotRestoreHold.CanRepeatRestore(adapter);
        if(independent){IndependentSnapshotInstallation.RequireBackup(preRestoreBackup,adapter,identity);destination=IndependentSnapshotInstallation.EvidenceRoot;}
        if(!Available())throw new InvalidOperationException("Reviewed historical evidence and sealed snapshot history required.");
        if(independent)SnapshotBackupAttempt.ConsumePhysicalBackup(preRestoreBackup!,adapter);
        PhysicalSync.RequireSingle(adapter,DeviceDiscovery.Scan());
        var root=independent?IndependentSnapshotInstallation.AttemptsRoot:SnapshotRestoreHold.AttemptsRoot;string? hold=null,attemptFolder=null;string targetHash=ControlledUpload.Hash(target);
        bool Ready(SnapshotRestoreStage stage){
            if(!ready(stage))return false;PhysicalSync.RequireSingle(adapter,DeviceDiscovery.Scan());
            if(!independent&&!SnapshotRestoreHold.CurrentAnchors(adapter))throw new InvalidDataException("Reviewed physical evidence changed.");
            if(stage==SnapshotRestoreStage.Upload&&!Available())throw new InvalidDataException("Earlier restore requires review.");
            if(stage==SnapshotRestoreStage.Verify&&(hold is null||attemptFolder is null||!Active()))throw new InvalidDataException("Current restore reservation changed.");
            return true;
        }
        bool Active()=>hold is not null&&attemptFolder is not null&&(independent?IndependentSnapshotInstallation.ActiveReservation(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,hold,attemptFolder,adapter,targetHash):RepeatableSnapshotHistory.PendingMatches(hold,attemptFolder,adapter,targetHash));
        IByteTransport Open(SnapshotRestoreStage stage){PhysicalSync.RequireSingle(adapter,DeviceDiscovery.Scan());if(independent&&!Active())throw new InvalidDataException("Independent snapshot reservation changed before link access.");return stage==SnapshotRestoreStage.Upload?OpenBufferedPort(adapter):(OperatingSystem.IsLinux()?SerialReadTransport.OpenBufferedBackup(adapter,true):new SerialReadTransport(adapter,false,true));}
        var result=Run(root,target,Open,Ready,approve,Thread.Sleep,progress,adapter,(folder,oldHash,newHash)=>{
            if(!Available())throw new InvalidDataException("Reviewed evidence changed before reservation.");
            attemptFolder=folder;
            if(independent){IndependentSnapshotInstallation.RequireBackup(preRestoreBackup,adapter,identity);hold=IndependentSnapshotInstallation.Reserve(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,folder,adapter,newHash,identity);}
            else{hold=Path.Combine(RepeatableSnapshotHistory.Root,Path.GetFileName(folder));_=RepeatableSnapshotHistory.Reserve(RepeatableSnapshotHistory.Root,root,folder,adapter,newHash,transferIdentity:identity);}
        },true,true,identity,independent?null:confirmReadback);
        string? archive=null,warning=null;
        if(result.PhysicalVerified||result.ReadbackDeclined){try{
            Need(hold is not null&&attemptFolder is not null,"Missing physical reservation");
            if(independent)Need(result.PhysicalVerified&&Active(),"Independent snapshot verification or reservation incomplete");
            RepeatableSnapshotHistory.Seal(hold!,attemptFolder!);
        }catch(Exception e){warning="Upload completed but history could not be sealed; further hardware access blocked: "+e.Message;result=result with{Status="Uncertain",Error=warning};}}
        try{var path=Path.Combine(Path.GetFullPath(destination),"physical_snapshot_restore_"+Guid.NewGuid().ToString("N")+".zip");ZipFile.CreateFromDirectory(result.Folder,path+".partial",CompressionLevel.Optimal,true);if(hold is not null&&SnapshotRestoreHold.Held(hold)){using var zip=ZipFile.Open(path+".partial",ZipArchiveMode.Update);var marker=Path.Combine(hold,"reservation.json");var seal=Path.Combine(hold,"seal.json");if(File.Exists(marker))zip.CreateEntryFromFile(marker,"physical_restore_reservation.json");if(File.Exists(seal))zip.CreateEntryFromFile(seal,"physical_restore_seal.json");}File.Move(path+".partial",path);archive=path;}
        catch(Exception e){warning=(warning is null?"":warning+Environment.NewLine)+"Evidence ZIP failed; retain folder "+result.Folder+": "+e.Message;}
        return new(result,archive,warning);
    }
    static SnapshotRestoreSessionResult Run(string root,byte[] target,Func<SnapshotRestoreStage,IByteTransport> open,Func<SnapshotRestoreStage,bool> ready,Func<string,string,bool> approve,Action<int> wait,Action<SnapshotRestoreProgress>? progress,AdapterCandidate? adapter,Action<string,string,string>? reserve,bool direct=false,bool buffered=false,byte[]? identity=null,Func<bool>? confirmReadback=null){
        bool physical=adapter is not null;bool replayOnly=!physical;
        identity=identity is null?null:(byte[])identity.Clone();
        target=(byte[])target.Clone();Need(target.Length==SnapshotReader.NativeSize&&target.AsSpan(0,4).SequenceEqual("ARSN"u8),"Invalid native target");
        string folder=Path.Combine(Path.GetFullPath(root),(physical?"restore_session_physical_":"restore_session_replay_")+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        Json(Path.Combine(folder,physical?"physical_session.json":"replay_only.json"),new{replayOnly,adapter,direct,preRestoreBackup=!direct,buffered,transferIdentity=identity is null?null:Convert.ToHexString(identity),utc=DateTimeOffset.UtcNow});Save(Path.Combine(folder,"target.gbs"),target);
        SnapshotRestoreOutcome? upload=null;bool idle=false,entered=false;string? before=null,after=null,error=null;string status="NotWritten";int sequence=0;
        void Progress(SnapshotRestoreStage stage,int n){try{progress?.Invoke(new(stage,n,((int)stage-(direct?1:0))*225+n));}catch{/* observer only */}}
        RestoreAppendJournal? append=buffered?new RestoreAppendJournal(Path.Combine(folder,"session_events.jsonl")):null;
        void Event(string name,object data){if(append is not null)append.Append(name,data,name!="SYNC_RESPONSE");else Json(Path.Combine(folder,$"session_{++sequence:D4}.json"),new{name,data,utc=DateTimeOffset.UtcNow});}
        SnapshotBackupResult Read(SnapshotRestoreStage stage){
            Progress(stage,0);Need(ready(stage),"Read readiness not confirmed");
            return SnapshotBackupAttempt.Run(folder,physical?adapter!.Port+" | "+adapter.Identity+" | "+stage:"REPLAY "+stage,()=>open(stage),wait,n=>Progress(stage,n));
        }
        try{
            byte[]? current=null;byte[] expected;string oldHash="NOT_BACKED_UP",newHash=ControlledUpload.Hash(target);
            if(direct){expected=identity is null?(byte[])target.Clone():SnapshotRestoreProtocol.ExpectedWithIdentity(target,identity);Event("NO_PRE_RESTORE_BACKUP",new{newHash,previousSnapshotUnknown=true,transferIdentity=identity is null?null:Convert.ToHexString(identity),expectedHash=ControlledUpload.Hash(expected)}); }
            else{
                var initial=Read(SnapshotRestoreStage.Backup);before=initial.Folder;Need(initial.Success&&initial.ArchiveWarning is null,"Initial snapshot backup failed: "+initial.Error);
                current=initial.Native!;expected=ExpectedReadback(current,target);Save(Path.Combine(folder,"current.gbs"),current);
                Need(current.AsSpan(4,15).SequenceEqual(target.AsSpan(4,15)),"Different native wrapper identity; same-game test required");
                oldHash=ControlledUpload.Hash(current);
            }
            Save(Path.Combine(folder,"expected_readback.gbs"),expected);
            Need(approve(oldHash,newHash),"Restore not authorized");Event(physical?"APPROVED_PHYSICAL":"APPROVED_REPLAY",new{oldHash,newHash});
            Progress(SnapshotRestoreStage.Upload,0);Need(ready(SnapshotRestoreStage.Upload),"Upload readiness not confirmed");
            var plan=direct?(identity is null?SnapshotRestoreProtocol.PlanTarget(target):SnapshotRestoreProtocol.PlanTarget(target,identity)):SnapshotRestoreProtocol.Plan(current!,target);for(int i=0;i<plan.Length;i++)Save(Path.Combine(folder,$"plan_{i:D3}.bin"),plan[i]);
            entered=true;status="Uncertain";reserve?.Invoke(folder,oldHash,newHash);Event(physical?"UPLOAD_ENTERED_PHYSICAL":"UPLOAD_ENTERED_REPLAY",new{oldHash,newHash});
            var raw=open(SnapshotRestoreStage.Upload);UploadAuditWire? audit=null;
            try{
                var wire=new UploadAuditWire(raw,Path.Combine(folder,"upload_usb_trace.txt"));audit=wire;
                void WaitLogged(int ms){wire.Note("WAIT_BEGIN "+ms);wait(ms);wire.Note("WAIT_END "+ms);}
                new ReadLink(wire,WaitLogged).Prepare();Event("PREFLIGHT_OK",new{replayOnly});
                long epoch=Stopwatch.GetTimestamp();
                if(buffered)Json(Path.Combine(folder,"exchange_timing_meta.json"),new{frequency=Stopwatch.Frequency,recordBytes=36,layout="little endian int32 ordinal, int64 start, data reply, GPIO reply, end; ticks relative to start",replayOnly});
                using var timing=buffered?new BinaryWriter(new FileStream(Path.Combine(folder,"exchange_timing.bin"),FileMode.CreateNew,FileAccess.Write,FileShare.Read)):null;
                using(var trace=new FileStream(Path.Combine(folder,"gpio_trace.bin"),FileMode.CreateNew,FileAccess.Write,FileShare.Read)){
                    UploadSample Exchange(SnapshotRestoreStep step){
                        // Only one CDC data byte per fixed protocol step; all control
                        // commands below are exact, no general-purpose send method.
                        long start=Stopwatch.GetTimestamp()-epoch;
                        wire.Write(Wire.Encode(1,[step.Tx]));var early=Expect(wire,1);long dataReply=Stopwatch.GetTimestamp()-epoch;Need(early.Length==1,"Expected one early byte");
                        var cap=Query(wire,"4F");long gpioReply=Stopwatch.GetTimestamp()-epoch;trace.WriteByte(step.Tx);trace.WriteByte(early[0]);trace.Write(cap);long end=Stopwatch.GetTimestamp()-epoch;
                        if(timing is not null){timing.Write(step.Ordinal);timing.Write(start);timing.Write(dataReply);timing.Write(gpioReply);timing.Write(end);}
                        Wire.VerifyCapture(step.Tx,early[0],cap);return new(step.Tx,early[0],cap);
                    }
                    void Journal(SnapshotRestoreEvent e){if(!buffered||e.Kind is "RESTORE_REQUEST_MAY_BE_SENT" or "FLASH_GROUP_MAY_COMMIT" or "STOP_NO_RETRY" or "ALL_AF_NOT_READBACK_VERIFIED"){trace.Flush(true);timing?.Flush();}Event(e.Kind,e);}
                    void Report(int n)=>Progress(SnapshotRestoreStage.Upload,n);
                    upload=direct?(identity is null?SnapshotRestoreProtocol.ReplayTarget(target,Exchange,WaitLogged,Journal,Report):SnapshotRestoreProtocol.ReplayTarget(target,identity,Exchange,WaitLogged,Journal,Report)):SnapshotRestoreProtocol.Replay(current!,target,Exchange,WaitLogged,Journal,Report);trace.Flush(true);
                }
                Need(upload.AllFramesAcknowledged,upload.Error??"Restore incomplete");
                Equal(Query(wire,"3F02"),"3F010000");Equal(Query(wire,"3F00"),"3F010000");Equal(Query(wire,"4E"),"4E01050000000000");Wire.RequireInvalidated(Query(wire,"4F"));
                wire.Write(Wire.Encode(0,[1]));Equal(Expect(wire,2),"0CFF");idle=true;Event("ALL_AF_IDLE_NOT_VERIFIED",new{replayOnly});
            }finally{if(audit is not null)audit.Dispose();else (raw as IDisposable)?.Dispose();}
            if(physical)Need(!File.Exists(Path.Combine(folder,"upload_usb_trace.txt.incomplete")),"Upload audit incomplete; retain recovery hold and do not retry");
            if(confirmReadback is not null&&!confirmReadback()){
                Need(direct&&buffered,"Readback decline requires direct buffered upload");
                Json(Path.Combine(folder,"readback_declined.json"),new{declined=true,expectedHash=ControlledUpload.Hash(expected),utc=DateTimeOffset.UtcNow});
                Event("USER_DECLINED_READBACK",new{replayOnly});status=physical?"PhysicalUploadAcknowledgedReadbackDeclined":"ReplayUploadAcknowledgedReadbackDeclined";
            }else{
                var verification=Read(SnapshotRestoreStage.Verify);after=verification.Folder;Need(verification.Success&&verification.ArchiveWarning is null,"Independent readback failed: "+verification.Error);
                Need(verification.Native!.SequenceEqual(expected),"Independent readback mismatch");
                Event(physical?"EXACT_PHYSICAL_READBACK":"EXACT_REPLAY_READBACK",new{sha256=ControlledUpload.Hash(expected),replayOnly});status=physical?"PhysicalVerified":"ReplayVerified";
            }
        }catch(Exception e){error=e.ToString();status=entered?"Uncertain":"NotWritten";}
        if(append is not null)try{append.Dispose();}catch(Exception e){error=(error is null?"":error+Environment.NewLine)+e;status=entered?"Uncertain":"NotWritten";}
        var result=new SnapshotRestoreSessionResult(folder,status,error,upload,idle,before,after);Json(Path.Combine(folder,"session_result.json"),result);return result;
    }

    internal static RestoreBufferedWire OpenBufferedPort(AdapterCandidate adapter){
        PhysicalSync.RequireSingle(adapter,DeviceDiscovery.Scan());
        var serial=new SerialPort(adapter.Port,115200,Parity.None,8,StopBits.One){Handshake=Handshake.None,DtrEnable=true,RtsEnable=true,ReadTimeout=150,WriteTimeout=1000};
        try{serial.Open();}catch{serial.Dispose();throw;}
        int Read(byte[] bytes,TimeSpan remaining){serial.ReadTimeout=Math.Clamp((int)Math.Ceiling(remaining.TotalMilliseconds),1,150);try{return serial.Read(bytes,0,Math.Clamp(serial.BytesToRead,1,bytes.Length));}catch(TimeoutException){return 0;}}
        void Drain(TimeSpan timeout){var timer=Stopwatch.StartNew();while(serial.BytesToWrite!=0){if(timer.Elapsed>=timeout)throw new TimeoutException("Restore serial output queue drain deadline");Thread.Sleep(1);}}
        return new RestoreBufferedWire(frame=>serial.Write(frame,0,frame.Length),Read,Drain,serial.Dispose);
    }
    static byte[] Expect(IByteTransport io,byte channel){var reply=Wire.Read(io,TimeSpan.FromSeconds(3));Need(reply.Channel==channel,"Unexpected CDC reply channel");return reply.Payload;}
    static byte[] Query(IByteTransport io,string hex){io.Write(Wire.Encode(0,Convert.FromHexString(hex)));return Expect(io,1);}
    static void Equal(byte[] bytes,string hex)=>Need(bytes.SequenceEqual(Convert.FromHexString(hex)),"Unexpected restore cleanup response");
}
