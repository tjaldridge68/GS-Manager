using System.Buffers.Binary;
namespace GameShark.Transport;

// Offline upload protocol only. No serial object, port opening, or hardware cleanup.
// A future physical sender must implement durable attempt reservation, deadlines,
// preflight, and independently verified readback before committing the workspace.
public sealed record UploadStep(string Stage,int Sequence,byte Tx,int DelayMs,bool MayCommit);
public sealed record UploadSample(byte Tx,byte Early,byte[] Capture);
public sealed record UploadEvent(string Kind,int Sequence,int Exchange);
public sealed record UploadOutcome(int Exchanges,int FramesAcknowledged,int[] PossibleGroups,int[] AcknowledgedGroups,string? Error) {
    public bool AllFramesAcknowledged=>Error is null&&FramesAcknowledged==128;
    public bool ReadbackVerified=>false;
    public int[] AmbiguousGroups=>PossibleGroups.Except(AcknowledgedGroups).ToArray();
}
public static class UploadProtocol {
    public static byte[] Frame(int sequence,ReadOnlySpan<byte> payload){
        if(sequence<0||sequence>=128||payload.Length!=256)throw new InvalidDataException("Upload frame geometry");
        byte[] frame=new byte[264];frame[1]=(byte)sequence;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(2),(ushort)(sequence==127?0x8100:0x0100));payload.CopyTo(frame.AsSpan(8));
        int checksum=0;for(int i=0;i<4;i++)checksum+=frame[i];for(int i=8;i<264;i++)checksum+=frame[i];
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(4),(ushort)checksum);
        checksum=0;for(int i=0;i<6;i++)checksum+=frame[i];BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(6),(ushort)checksum);return frame;
    }
    // Replay callback receives the exact planned byte; only recorded/model samples
    // are supplied by the replay executable. No physical transport is wired here.
    public static UploadOutcome Replay(byte[] source,Func<UploadStep,UploadSample> sample,Action<int> wait,Action<UploadEvent> journal){
        if(source.Length!=32768)throw new InvalidDataException("Upload requires 32 KiB");
        byte[] data=(byte[])source.Clone();int exchanges=0,frames=0;var possible=new List<int>();var acknowledged=new List<int>();
        byte Exchange(UploadStep step,byte? expected=null){
            if(exchanges>=34178)throw new InvalidDataException("Upload exchange budget");
            if(step.DelayMs>0)wait(step.DelayMs);
            if(step.Stage=="request"||step.Stage=="request_second")journal(new("UPLOAD_REQUEST_MAY_BE_SENT",-1,exchanges+1));
            if(step.MayCommit){journal(new("FLASH_GROUP_MAY_COMMIT",step.Sequence,exchanges+1));possible.Add(step.Sequence);}
            exchanges++;var s=sample(step);if(s.Tx!=step.Tx)throw new InvalidDataException("Upload trace TX differs from plan");
            byte rx=Wire.VerifyCapture(step.Tx,s.Early,s.Capture);
            if(expected.HasValue&&rx!=expected.Value)throw new InvalidDataException($"{step.Stage}: expected {expected.Value:X2}, received {rx:X2}");return rx;
        }
        try{
            byte first=Exchange(new("request",-1,0x65,0,false));
            if(first is 0 or 0xff)Exchange(new("request_second",-1,0x65,1000,false),0x9a);
            else if(first!=0x9a)throw new InvalidDataException("Unexpected first upload reply");
            for(int seq=0;seq<128;seq++){
                // Both real captures show first 01, then AF. Conservative tightening
                // of earlier sender, which accepted any verified sync response.
                Exchange(new("sync",seq,0x71,4,false),(byte)(seq==0?1:0xaf));
                Exchange(new("ready",seq,0,4,false),0xad);
                byte[] frame=Frame(seq,data.AsSpan(seq*256,256));
                for(int j=0;j<264;j++)Exchange(new(j<8?"header":"payload",seq,frame[j],j is 0 or 8?4:0,seq%16==15&&j==263));
                Exchange(new("ack",seq,0,seq%16==15?2000:4,false),0xaf);
                frames++;if(seq%16==15)acknowledged.Add(seq);journal(new("FRAME_AF",seq,exchanges));
            }
            if(exchanges is not (34177 or 34178))throw new InvalidDataException("Incomplete upload plan");
            journal(new("ALL_AF_RECEIVED_NOT_READBACK_VERIFIED",127,exchanges));
            return new(exchanges,frames,possible.ToArray(),acknowledged.ToArray(),null);
        }catch(Exception ex){return new(exchanges,frames,possible.ToArray(),acknowledged.ToArray(),ex.GetType().Name+": "+ex.Message);}
    }
}
