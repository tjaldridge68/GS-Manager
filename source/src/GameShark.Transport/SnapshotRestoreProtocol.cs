using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
namespace GameShark.Transport;

public sealed record SnapshotRestoreStep(int Ordinal,string Stage,int Frame,byte Tx);
public sealed record SnapshotRestoreEvent(string Kind,int Frame,int Exchange,int? Group=null,string? Detail=null);
public sealed record SnapshotRestoreAckDiagnostic(int Frame,bool FlashBoundary,int UnexpectedPolls,int ShiftPatternPolls,int? FirstShiftExchange,int? LastShiftExchange,int LastExchange,byte Early,byte Middle,byte Late){
    public string Classification=>ShiftPatternPolls>1?"Repeated AF/5F/5F phase pattern":ShiftPatternPolls==1?"AF/5F/5F phase pattern observed":"Unexpected acknowledgment";
    public string Summary=>$"Packet index {Frame}, {UnexpectedPolls} non-AF polls; {ShiftPatternPolls} AF/5F/5F observations. Last validated samples {Early:X2}/{Middle:X2}/{Late:X2}. {Classification}. This does not establish acknowledgment or cause.";
}
public sealed record SnapshotRestoreOutcome(int Exchanges,int FramesAcknowledged,int[] PossibleGroups,int[] AcknowledgedGroups,string? Error){
    public SnapshotRestoreAckDiagnostic? AckDiagnostic{get;init;}
    public bool AllFramesAcknowledged=>Error is null&&FramesAcknowledged==225&&AcknowledgedGroups.Length==14;
    public bool ReadbackVerified=>false;
}
// Offline protocol core only. No IByteTransport, serial opener, USB mode or
// cleanup path. The historical Phase102B write used the current snapshot's
// wrapper ID and the target payload. ACK acceptance is NOT flash verification.
public static class SnapshotRestoreProtocol {
    public const int Frames=225,Groups=14,ExchangeLimit=62000;
    static void Need(bool ok,string message){if(!ok)throw new InvalidDataException(message);}
    static ushort Sum(ReadOnlySpan<byte> bytes){int sum=0;foreach(byte b in bytes)sum+=b;return (ushort)sum;}
    static void Native(byte[] data)=>Need(data.Length==SnapshotReader.NativeSize&&data.AsSpan(0,4).SequenceEqual("ARSN"u8),"Native snapshot geometry/magic");
    static byte[] Frame(int page,ReadOnlySpan<byte> data,bool final){
        byte[] frame=new byte[8+data.Length];BinaryPrimitives.WriteUInt16LittleEndian(frame,(ushort)page);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(2),(ushort)(data.Length|(final?0x8000:0)));
        data.CopyTo(frame.AsSpan(8));BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(4),(ushort)(Sum(frame.AsSpan(0,4))+Sum(data)));
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(6),Sum(frame.AsSpan(0,6)));return frame;
    }
    public static byte[][] Plan(byte[] current,byte[] target){
        Native(current);Native(target);Need(!current.AsSpan(19).SequenceEqual(target.AsSpan(19)),"Snapshot payload already matches");
        return BuildPlan(current,target);
    }
    // Direct restore uses the selected native snapshot's own wrapper identity.
    public static void ValidateTarget(byte[] target)=>Native(target);
    public static byte[][] PlanTarget(byte[] target){Native(target);return BuildPlan(target,target);}
    // Transfer identity is independent from the native target payload.
    public static byte[] ExpectedWithIdentity(byte[] target,byte[] identity){
        Native(target);Need(identity.Length==15,"Transfer identity must contain exactly 15 bytes");
        var expected=(byte[])target.Clone();identity.CopyTo(expected,4);return expected;
    }
    public static byte[][] PlanTarget(byte[] target,byte[] identity)=>BuildPlan(ExpectedWithIdentity(target,identity),target);
    public static SnapshotRestoreOutcome ReplayTarget(byte[] target,byte[] identity,Func<SnapshotRestoreStep,UploadSample> sample,Action<int> wait,Action<SnapshotRestoreEvent> journal,Action<int>? progress=null)=>Execute(PlanTarget(target,identity),sample,wait,journal,progress);
    static byte[][] BuildPlan(byte[] identity,byte[] target){
        byte[] header=new byte[32];BinaryPrimitives.WriteUInt32LittleEndian(header,14);identity.AsSpan(4,15).CopyTo(header.AsSpan(4));header.AsSpan(19).Fill(0xA5);
        var frames=new byte[Frames][];frames[0]=Frame(0,header,true);
        for(int i=0;i<224;i++)frames[i+1]=Frame(i%16*256,target.AsSpan(19+i*256,256),i%16==15);return frames;
    }
    public static SnapshotRestoreOutcome Replay(byte[] current,byte[] target,Func<SnapshotRestoreStep,UploadSample> sample,Action<int> wait,Action<SnapshotRestoreEvent> journal,Action<int>? progress=null){
        return Execute(Plan(current,target),sample,wait,journal,progress);
    }
    public static SnapshotRestoreOutcome ReplayTarget(byte[] target,Func<SnapshotRestoreStep,UploadSample> sample,Action<int> wait,Action<SnapshotRestoreEvent> journal,Action<int>? progress=null)=>Execute(PlanTarget(target),sample,wait,journal,progress);
    static SnapshotRestoreOutcome Execute(byte[][] plan,Func<SnapshotRestoreStep,UploadSample> sample,Action<int> wait,Action<SnapshotRestoreEvent> journal,Action<int>? progress){
        int exchanges=0,acked=0;var possible=new List<int>();var groups=new List<int>();var timer=Stopwatch.StartNew();SnapshotRestoreAckDiagnostic? ackDiagnostic=null;UploadSample? lastSample=null;
        void Emit(string kind,int frame,int? group=null,string? detail=null)=>journal(new(kind,frame,exchanges,group,detail));
        byte X(string stage,int frame,byte tx){
            Need(exchanges<ExchangeLimit&&timer.Elapsed<TimeSpan.FromMinutes(20),"Snapshot restore budget exhausted");
            exchanges++;var s=sample(new(exchanges,stage,frame,tx));Need(s.Tx==tx,"Snapshot restore TX mismatch");byte rx=Wire.VerifyCapture(tx,s.Early,s.Capture);lastSample=s;return rx;
        }
        void Poll(string stage,int frame,byte expect,bool boundary){
            int shifted=0;int? firstShift=null,lastShift=null;
            if(stage=="ack")ackDiagnostic=null;
            for(int i=0;i<32;i++){
                byte rx=X(stage,frame,0);if(rx==expect){if(stage=="ack")ackDiagnostic=null;return;}
                if(stage=="ack"){
                    var observed=lastSample!;
                    // This is diagnostic evidence ONLY. Never promote early AF to a valid ACK.
                    if(observed.Early==0xAF&&rx==0x5F&&observed.Capture[7]==0x5F){shifted++;firstShift??=exchanges;lastShift=exchanges;}
                    ackDiagnostic=new(frame,boundary,i+1,shifted,firstShift,lastShift,exchanges,observed.Early,rx,observed.Capture[7]);
                }
                Need(stage!="ack"||rx!=0x55,"Snapshot restore rejected (55)");
                Need(!boundary||rx==0,"Unexpected flash boundary response");
            }throw new InvalidDataException("Snapshot restore poll limit: "+stage);
        }
        try{
            byte prior=0;bool accepted=false;
            for(int i=0;i<32;i++){
                if(i>0)wait(i==1?350:1);
                Emit("RESTORE_REQUEST_MAY_BE_SENT",-1,detail:(exchanges+1).ToString());
                byte rx=X("request",-1,0x56);Emit("COMMAND_RESPONSE",-1,detail:rx.ToString("X2"));
                if(rx==0xA9){accepted=true;break;}Need(!(prior==0xEA&&rx==0x40),"Ambiguous EA40 restore handshake");prior=rx;
            }
            Need(accepted,"No exact restore ACK A9");
            for(int i=0;i<Frames;i++){
                int? group=i==0?null:(i-1)/16;bool boundary=i>0&&(i-1)%16==15;
                // Phase102B returned 71; actual v3.0.4 Phase181 returned 01 after A9.
                // Only the first frame may use either; still require AD before any header.
                byte sync=X("sync",i,0x71);Emit("SYNC_RESPONSE",i,detail:sync.ToString("X2"));
                Need(i==0?(sync==0x71||sync==0x01):sync==0xAF,"Unexpected restore sync response "+sync.ToString("X2"));
                Poll("ready",i,0xAD,false);
                if(boundary){Emit("FLASH_GROUP_MAY_COMMIT",i,group);possible.Add(group!.Value);}
                for(int j=0;j<plan[i].Length;j++)X(j<8?"header":"payload",i,plan[i][j]);
                if(boundary){int before=exchanges;wait(2000);Need(exchanges==before,"Clock during flash wait");}
                Poll("ack",i,0xAF,boundary);acked++;if(boundary)groups.Add(group!.Value);
                Emit("FRAME_AF",i,group);try{progress?.Invoke(acked);}catch{/* observer cannot interrupt protocol */}
            }
            Emit("ALL_AF_NOT_READBACK_VERIFIED",224);return new(exchanges,acked,possible.ToArray(),groups.ToArray(),null);
        }catch(Exception e){try{Emit("STOP_NO_RETRY",acked,detail:e.ToString());}catch{}return new(exchanges,acked,possible.ToArray(),groups.ToArray(),e.GetType().Name+": "+e.Message){AckDiagnostic=ackDiagnostic};}
    }
}
// Replay-only durable evidence. No live authorization or physical reservation.
public sealed class SnapshotRestoreReplayJournal {
    public string Folder{get;}
    bool used;int ordinal;
    public SnapshotRestoreReplayJournal(string root){Folder=Path.Combine(Path.GetFullPath(root),"restore_replay_"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Folder);}
    void Save(string name,byte[] bytes){string path=Path.Combine(Folder,name);using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(bytes);f.Flush(true);}if(!File.ReadAllBytes(path).SequenceEqual(bytes))throw new IOException("Restore journal disk mismatch");}
    public SnapshotRestoreOutcome Run(byte[] current,byte[] target,Func<SnapshotRestoreStep,UploadSample> sample,Action<int> wait,Action<int>? progress=null){
        if(used)throw new InvalidOperationException("Restore replay journal single use");used=true;
        current=(byte[])current.Clone();target=(byte[])target.Clone();var plan=SnapshotRestoreProtocol.Plan(current,target);
        Save("current.gbs",current);Save("target.gbs",target);
        Save("replay_only.json",JsonSerializer.SerializeToUtf8Bytes(new{replayOnly=true,utc=DateTimeOffset.UtcNow}));
        for(int i=0;i<plan.Length;i++)Save($"plan_{i:D3}.bin",plan[i]);
        var outcome=SnapshotRestoreProtocol.Replay(current,target,sample,wait,e=>Save($"event_{++ordinal:D4}.json",JsonSerializer.SerializeToUtf8Bytes(e)),progress);
        Save("outcome.json",JsonSerializer.SerializeToUtf8Bytes(outcome));return outcome;
    }
}
