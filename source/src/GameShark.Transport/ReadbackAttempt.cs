using System.IO.Compression;
using System.Text;
using System.Text.Json;
namespace GameShark.Transport;

// One explicitly requested read-only operation. Archives contain evidence, not
// authority to establish a live workspace. Only the UI supplies real serial I/O.
public sealed record ReadbackResult(string Folder,string? Archive,byte[]? Database,string? Error,string? ArchiveWarning) {
    public bool Success=>Database is not null&&Error is null;
}
public static class ReadbackAttempt {
    public static ReadbackResult Run(string root,string identity,Func<IByteTransport> open,Action<int> wait,Action<int>? progress=null){
        var journal=new BackupJournal(root);byte[]? bytes=null;string? error=null,archive=null,warning=null;
        try{
            File.WriteAllText(Path.Combine(journal.Folder,"session.json"),JsonSerializer.Serialize(new{identity,utc=DateTimeOffset.UtcNow,operation="read-only database backup"}));
            var io=open();
            try{
                using var audit=new AuditWire(io,Path.Combine(journal.Folder,"usb_trace.txt"));
                bytes=journal.Run(new ReadLink(audit,wait),wait,progress);
            }finally{(io as IDisposable)?.Dispose();}
        }catch(Exception e){bytes=null;error=e.ToString();try{File.WriteAllText(Path.Combine(journal.Folder,"session_failed.txt"),error);}catch{/* journal remains evidence */}}
        try{
            string path=journal.Folder+".zip";
            ZipFile.CreateFromDirectory(journal.Folder,path+".partial",CompressionLevel.Optimal,true);
            File.Move(path+".partial",path);archive=path;
        }catch(Exception e){warning="Evidence archive could not be created: "+e.Message;}
        return new(journal.Folder,archive,bytes,error,warning);
    }
    // Diagnostic stream, not the durability gate. Flush at session end, while
    // the journal independently flushes packet and CE evidence before proceeding.
    internal sealed class AuditWire:IByteTransport,IDisposable {
        readonly IByteTransport inner;readonly string file;readonly StreamWriter writer;readonly StringBuilder rx=new();bool failed;
        public AuditWire(IByteTransport inner,string file){this.inner=inner;this.file=file;writer=new StreamWriter(new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.Read));}
        void Log(string value){if(failed)return;try{writer.WriteLine(value);}catch(IOException){failed=true;}}
        void FlushRx(){if(rx.Length==0)return;Log("RX "+rx);rx.Clear();}
        public void Write(byte[] frame){FlushRx();Log("TX "+Convert.ToHexString(frame));inner.Write(frame);}
        public byte ReadByte(TimeSpan remaining){byte b=inner.ReadByte(remaining);rx.Append(b.ToString("X2"));if(rx.Length>=512)FlushRx();return b;}
        public void Dispose(){FlushRx();try{writer.Dispose();}catch(IOException){failed=true;}if(failed)try{File.WriteAllText(file+".incomplete","Diagnostic trace incomplete.");}catch{/* packet journal is authoritative */}}
    }
}
