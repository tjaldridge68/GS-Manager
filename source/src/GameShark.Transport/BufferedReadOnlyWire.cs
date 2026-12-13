using System.Diagnostics;
namespace GameShark.Transport;

// Experimental read-only receiver. Only the host receive API is buffered;
// commands, framing, GPIO validation, packet journals and waits are unchanged.
// This type does not open hardware. A refill may contain several CDC frames
// (e.g. mode-ready and active); all bytes must be consumed before a new write.
public sealed class BufferedReadOnlyWire : IByteTransport {
    readonly Action<byte[]> write;
    readonly Func<byte[],TimeSpan,int> read;
    readonly bool snapshot;
    readonly byte[] buffer=new byte[128];
    int position,length;
    public int ReadCalls{get;private set;}
    public long ReceivedBytes{get;private set;}
    public BufferedReadOnlyWire(Action<byte[]> write,Func<byte[],TimeSpan,int> read,bool snapshot){this.write=write;this.read=read;this.snapshot=snapshot;}
    public void Write(byte[] frame){
        if(snapshot)SnapshotWireGuard.Validate(frame);else ReadOnlyWireGuard.Validate(frame,false);
        if(position!=length)throw new InvalidDataException("Unread buffered CDC bytes before read-only write");
        write(frame);
    }
    public byte ReadByte(TimeSpan remaining){
        if(remaining<=TimeSpan.Zero)throw new TimeoutException("Buffered read-only receive deadline");
        if(position!=length)return buffer[position++];
        var timer=Stopwatch.StartNew();
        while(true){
            var left=remaining-timer.Elapsed;
            if(left<=TimeSpan.Zero)throw new TimeoutException("Buffered read-only receive deadline");
            ReadCalls++;
            int n=read(buffer,left);
            if(n<0||n>buffer.Length)throw new InvalidDataException("Invalid buffered read-only receive length");
            position=0;length=n;ReceivedBytes+=n;
            if(timer.Elapsed>=remaining)throw new TimeoutException("Buffered read-only receive deadline");
            if(n>0)return buffer[position++];
        }
    }
}
