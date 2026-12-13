using System.Diagnostics;
namespace GameShark.Transport;

// Restore-only transport. Preserve strict Wire.Read framing and per-byte GPIO checks.
// Read callback fills up to 128 bytes; write and drain are separate ordered operations.
public sealed class RestoreBufferedWire : IByteTransport, IDisposable {
    readonly Action<byte[]> write; readonly Func<byte[],TimeSpan,int> read; readonly Action<TimeSpan> drain; readonly Action close;
    readonly byte[] buffer=new byte[128]; int position,length; bool faulted,disposed;
    public RestoreBufferedWire(Action<byte[]> write,Func<byte[],TimeSpan,int> read,Action<TimeSpan> drain,Action close){this.write=write;this.read=read;this.drain=drain;this.close=close;}
    void Require(){if(disposed||faulted)throw new InvalidOperationException("Restore transport closed or faulted");}
    public void Write(byte[] frame){Require();try{SnapshotRestoreHold.ValidateUploadWire(frame);if(position!=length)throw new InvalidDataException("Unread buffered CDC bytes before write");write(frame);drain(TimeSpan.FromSeconds(1));}catch{faulted=true;throw;}}
    public byte ReadByte(TimeSpan remaining){Require();try{
        var timer=Stopwatch.StartNew();while(position==length){var left=remaining-timer.Elapsed;if(left<=TimeSpan.Zero)throw new TimeoutException("Restore serial deadline");int n=read(buffer,left);if(n<0||n>buffer.Length)throw new InvalidDataException("Invalid buffered read length");position=0;length=n;}
        if(timer.Elapsed>=remaining)throw new TimeoutException("Restore serial deadline");return buffer[position++];
    }catch{faulted=true;throw;}}
    public void Dispose(){if(disposed)return;disposed=true;close();}
}

// Append-only, ordered evidence. Critical events are forced to disk before proceeding.
// A crash may lose noncritical observations; persistent reservation remains authoritative.
public sealed class RestoreAppendJournal : IDisposable {
    readonly FileStream stream; readonly System.Security.Cryptography.IncrementalHash hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256); readonly string path;
    int sequence;bool disposed,failed;
    public RestoreAppendJournal(string path){this.path=path;stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read);}
    public void Append(string name,object data,bool durable){if(disposed||failed)throw new IOException("Restore journal unavailable");try{
        var bytes=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new{sequence=++sequence,name,data,utc=DateTimeOffset.UtcNow});stream.Write(bytes);stream.WriteByte(10);hash.AppendData(bytes);hash.AppendData(new byte[]{10});if(durable)stream.Flush(true);
    }catch{failed=true;throw;}}
    public void Dispose(){if(disposed)return;disposed=true;try{stream.Flush(true);}finally{stream.Dispose();}
        try{if(failed||!hash.GetHashAndReset().SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))))throw new IOException("Restore journal incomplete or disk mismatch");}finally{hash.Dispose();}}
}
