using System.Text;
namespace GameShark.Transport;
// Timestamped raw CDC audit including preflight and waits. Best effort after
// opening; the independent durable flash journal is still authoritative.
internal sealed class UploadAuditWire:IByteTransport,IDisposable {
    readonly IByteTransport inner;readonly string file;readonly StreamWriter writer;
    readonly StringBuilder rx=new();bool failed;
    public UploadAuditWire(IByteTransport inner,string file){this.inner=inner;this.file=file;writer=new StreamWriter(new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.Read));}
    void Log(string value){if(failed)return;try{writer.WriteLine(DateTimeOffset.UtcNow.ToString("O")+" "+value);}catch(IOException){failed=true;}catch(ObjectDisposedException){failed=true;}}
    void FlushRx(){if(rx.Length==0)return;Log("RX "+rx);rx.Clear();}
    public void Note(string value){FlushRx();Log(value);}
    public void Write(byte[] frame){FlushRx();Log("TX "+Convert.ToHexString(frame));inner.Write(frame);}
    public byte ReadByte(TimeSpan remaining){byte b=inner.ReadByte(remaining);rx.Append(b.ToString("X2"));if(rx.Length>=512)FlushRx();return b;}
    public void Dispose(){try{FlushRx();try{writer.Dispose();}catch(IOException){failed=true;}if(failed)try{File.WriteAllText(file+".incomplete","Diagnostic USB trace incomplete.");}catch{/* journal remains authoritative */}}finally{(inner as IDisposable)?.Dispose();}}
}
