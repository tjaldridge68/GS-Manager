using System.Diagnostics;
using System.IO.Ports;
using System.Security.Cryptography;
using System.Text.Json;
namespace GameShark.Transport;

// Physical entry is internal, reached only through the restricted sync coordinator.
public sealed record UploadAuthorization(AdapterCandidate Adapter,string BaselineSha256,string TargetSha256,string Consent);
public sealed record ControlledUploadResult(string Folder,UploadOutcome? Outcome,bool IdleConfirmed,bool RequestMayHaveBeenSent,string? Error){
    public bool AcceptedRequiresReadback=>Error is null&&IdleConfirmed&&Outcome?.AllFramesAcknowledged==true;
}
public static class ControlledUpload {
    public static string Hash(byte[] data)=>Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    public static string ConsentText(UploadAuthorization a)=>$"AUTHORIZE ONE DATABASE WRITE {a.Adapter.Port} {a.TargetSha256}";
    public static ControlledUploadResult RunReplay(string root,UploadAuthorization authorization,byte[] baseline,byte[] fresh,byte[] target,Func<IByteTransport> open,Action<int> wait,Action<int>? progress=null)=>Run(root,authorization,baseline,fresh,target,open,wait,false,progress);
    // One permanent lock per attempt; completed attempts remain sealed in history.
    internal static ControlledUploadResult RunPhysical(string root,UploadAuthorization authorization,byte[] baseline,byte[] fresh,byte[] target,Action<int>? progress=null){
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(string.IsNullOrWhiteSpace(local)||!Path.IsPathFullyQualified(local))throw new InvalidDataException("Missing local evidence directory");
        bool independent=IndependentDatabaseInstallation.HasMarker();
        if(independent){if(!IndependentDatabaseInstallation.ActiveReservation(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,root,authorization))throw new InvalidDataException("Independent database reservation invalid.");}
        else {if(!ReviewedRecovery.MatchesAll(PhysicalSync.OriginalRoot,PhysicalSync.Phase166Root,PhysicalSync.Phase168Root))throw new InvalidDataException("Prior reviewed evidence missing or changed.");
        if(Path.GetDirectoryName(Path.GetFullPath(root))!=Path.GetFullPath(PhysicalSync.Root))throw new InvalidDataException("Missing per-attempt reservation.");}
        if(!File.Exists(Path.Combine(root,"sync_attempt.lock")))throw new InvalidDataException("Missing per-attempt sync lock.");
        return Run(root,authorization,baseline,fresh,target,()=>new PhysicalPort(authorization.Adapter),Thread.Sleep,true,progress);
    }
    static void Save(string path,byte[] bytes){using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){file.Write(bytes);file.Flush(true);}if(!File.ReadAllBytes(path).SequenceEqual(bytes))throw new IOException("Evidence disk mismatch");}
    static void Json(string path,object value)=>Save(path,JsonSerializer.SerializeToUtf8Bytes(value));
    static ControlledUploadResult Run(string root,UploadAuthorization a,byte[] baseline,byte[] fresh,byte[] target,Func<IByteTransport> open,Action<int> wait,bool physical,Action<int>? progress){
        baseline=(byte[])baseline.Clone();fresh=(byte[])fresh.Clone();target=(byte[])target.Clone();
        if(baseline.Length!=32768||fresh.Length!=32768||target.Length!=32768)throw new InvalidDataException("Requires complete 32 KiB images");
        if(!baseline.SequenceEqual(fresh)||Hash(baseline)!=a.BaselineSha256||Hash(target)!=a.TargetSha256)throw new InvalidDataException("Baseline changed or approved hash mismatch; no port opened");
        if(baseline.SequenceEqual(target))throw new InvalidDataException("No changes to write");
        if(a.Consent!=ConsentText(a))throw new InvalidDataException("Explicit exact target authorization required");
        root=Path.GetFullPath(root);Directory.CreateDirectory(root);
        string folder=Path.Combine(root,"upload_"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        // Never remove lock on failure or success. Reserve before opening port.
        Json(Path.Combine(root,"physical_write.lock"),new{folder,a.Adapter,baseline=a.BaselineSha256,target=a.TargetSha256,physical,utc=DateTimeOffset.UtcNow});
        Save(Path.Combine(folder,"baseline.bin"),baseline);Save(Path.Combine(folder,"target.bin"),target);
        Json(Path.Combine(folder,"authorization.json"),new{a,physical,utc=DateTimeOffset.UtcNow});
        IByteTransport? io=null;UploadAuditWire? audit=null;UploadOutcome? outcome=null;bool idle=false,request=false;string? error=null;int eventIndex=0;
        void Event(string kind,object data)=>Json(Path.Combine(folder,$"event_{++eventIndex:D4}.json"),new{kind,data,utc=DateTimeOffset.UtcNow});
        try{
            var port=open();io=port;audit=new UploadAuditWire(port,Path.Combine(folder,"usb_trace.txt"));io=audit;
            void WaitLogged(int ms){audit.Note("WAIT_BEGIN "+ms);wait(ms);audit.Note("WAIT_END "+ms);}
            var preflight=new ReadLink(io,WaitLogged);preflight.Prepare();Event("PREFLIGHT_OK",new{physical});
            var timer=Stopwatch.StartNew();int samples=0;
            using(var trace=new FileStream(Path.Combine(folder,"gpio_trace.bin"),FileMode.CreateNew,FileAccess.Write,FileShare.Read)){
                UploadSample Exchange(UploadStep step){
                    if(timer.Elapsed>TimeSpan.FromMinutes(20)||samples>=34178)throw new TimeoutException("Upload budget exhausted");
                    io.Write(Wire.Encode(1,[step.Tx]));var early=Expect(io,1);if(early.Length!=1)throw new InvalidDataException("Expected one early byte");
                    var capture=Query(io,"4F");trace.WriteByte(step.Tx);trace.WriteByte(early[0]);trace.Write(capture);samples++;
                    Wire.VerifyCapture(step.Tx,early[0],capture);return new(step.Tx,early[0],capture);
                }
                outcome=UploadProtocol.Replay(target,Exchange,WaitLogged,e=>{
                    trace.Flush(true);Event(e.Kind,e);
                    if(e.Kind=="UPLOAD_REQUEST_MAY_BE_SENT")request=true;
                    // Presentation is observational; it cannot interrupt a flash transfer.
                    if(e.Kind=="FRAME_AF")try{progress?.Invoke(e.Sequence+1);}catch{/* progress observer failure */}
                });trace.Flush(true);
            }
            if(!outcome.AllFramesAcknowledged)throw new InvalidDataException(outcome.Error??"Upload incomplete");
            // Normal cleanup only after every AF; no additional link clocks.
            Equal(Query(io,"3F02"),"3F010000");Equal(Query(io,"3F00"),"3F010000");Equal(Query(io,"4E"),"4E01050000000000");Wire.RequireInvalidated(Query(io,"4F"));
            io.Write(Wire.Encode(0,[1]));Equal(Expect(io,2),"0CFF");idle=true;
            Event("ALL_AF_IDLE_READBACK_REQUIRED",new{physical});
        }catch(Exception ex){error=ex.ToString();/* No USB cleanup or retry on ANY fault. */}
        finally{try{if(audit is not null)audit.Dispose();else (io as IDisposable)?.Dispose();}catch(Exception ex){error??=ex.ToString();}}
        var result=new ControlledUploadResult(folder,outcome,idle,request,error);
        Json(Path.Combine(folder,"result.json"),result);return result;
    }
    static byte[] Expect(IByteTransport io,byte channel){var f=Wire.Read(io,TimeSpan.FromSeconds(3));if(f.Channel!=channel)throw new InvalidDataException("Unexpected upload CDC channel");return f.Payload;}
    static byte[] Query(IByteTransport io,string hex){io.Write(Wire.Encode(0,Convert.FromHexString(hex)));return Expect(io,1);}
    static void Equal(byte[] got,string hex){if(!got.SequenceEqual(Convert.FromHexString(hex)))throw new InvalidDataException("Unexpected upload cleanup response");}
    // This raw serial handle is private, never returned, and receives only frames
    // from the fixed preflight, authorized upload plan and successful cleanup above.
    sealed class PhysicalPort:IByteTransport,IDisposable{
        readonly SerialPort serial;
        // Linux charges ~0.8 ms per ReadByte (syscall + ReadTimeout re-set on every byte);
        // the read path already batches through BufferedReadOnlyWire. Mirror that batching
        // here so the full 32 KiB write stops paying it per response byte. Commands, framing,
        // GPIO validation, waits and the budget are unchanged; Windows keeps byte-at-a-time.
        readonly byte[] buffer=new byte[128];int position,length;
        readonly bool bufferedReceive=OperatingSystem.IsLinux();
        public PhysicalPort(AdapterCandidate selected){
            var inventory=DeviceDiscovery.Scan();DeviceDiscovery.RequirePresent(selected,inventory);
            if(inventory.Candidates.Length!=1)throw new InvalidDataException("Connect only the experimental adapter");
            serial=new SerialPort(selected.Port,115200,Parity.None,8,StopBits.One){Handshake=Handshake.None,DtrEnable=true,RtsEnable=true,ReadTimeout=150,WriteTimeout=1000};
            try{serial.Open();}catch{serial.Dispose();throw;}
        }
        public void Write(byte[] frame){if(bufferedReceive&&position!=length)throw new InvalidDataException("Unread buffered CDC bytes before write");serial.Write(frame,0,frame.Length);}
        public byte ReadByte(TimeSpan remaining)=>bufferedReceive?ReadBuffered(remaining):ReadDirect(remaining);
        byte ReadDirect(TimeSpan remaining){var timer=Stopwatch.StartNew();while(true){var left=remaining-timer.Elapsed;if(left<=TimeSpan.Zero)throw new TimeoutException("Serial receive deadline");serial.ReadTimeout=Math.Clamp((int)Math.Ceiling(left.TotalMilliseconds),1,150);try{int b=serial.ReadByte();if(b<0)throw new EndOfStreamException();return (byte)b;}catch(TimeoutException){if(timer.Elapsed>=remaining)throw;}}}
        byte ReadBuffered(TimeSpan remaining){
            if(remaining<=TimeSpan.Zero)throw new TimeoutException("Serial receive deadline");
            if(position!=length)return buffer[position++];
            var timer=Stopwatch.StartNew();
            while(true){
                var left=remaining-timer.Elapsed;
                if(left<=TimeSpan.Zero)throw new TimeoutException("Serial receive deadline");
                serial.ReadTimeout=Math.Clamp((int)Math.Ceiling(left.TotalMilliseconds),1,150);
                int n;try{n=serial.Read(buffer,0,Math.Clamp(serial.BytesToRead,1,buffer.Length));}catch(TimeoutException){n=0;}
                if(n<0||n>buffer.Length)throw new InvalidDataException("Invalid buffered receive length");
                position=0;length=n;
                if(timer.Elapsed>=remaining)throw new TimeoutException("Serial receive deadline");
                if(n>0)return buffer[position++];
            }
        }
        public void Dispose()=>serial.Dispose();
    }
}
