using System.Security.Cryptography;
using System.Text.Json;
namespace GameShark.Transport;

// Each operation has a new folder. No resume, overwrite or retry. Incomplete
// folders are evidence only; only a verified completed.json certifies success.
public sealed class BackupJournal {
    public string Folder{get;}
    int saved,acked;bool used;
    public BackupJournal(string root){Folder=Path.Combine(Path.GetFullPath(root),"readback_"+DateTime.UtcNow.ToString("yyyyMMdd_HHmmss")+"_"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Folder);Save("started.json",JsonSerializer.SerializeToUtf8Bytes(new{utc=DateTimeOffset.UtcNow,readOnly=true}));}
    void Save(string name,byte[] data){var path=Path.Combine(Folder,name);using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(data);f.Flush(true);}if(!File.ReadAllBytes(path).SequenceEqual(data))throw new IOException("Disk readback mismatch: "+name);}
    byte[] Load(string name)=>File.ReadAllBytes(Path.Combine(Folder,name));
    public byte[] Run(ReadLink link,Action<int> wait,Action<int>? progress=null){
        if(used)throw new InvalidOperationException("Journal is single use");used=true;
        try{
            var data=DatabaseReader.Read(link,wait,(seq,packet)=>{
                if(seq!=saved||saved!=acked)throw new InvalidDataException("Packet journal sequence");DatabaseReader.CheckPacket(packet,seq);Save($"packet_{seq:D3}.bin",packet);saved++;
            },(seq,cap)=>{
                if(seq!=acked||saved!=acked+1||cap.Length!=12||Wire.VerifyCapture(0xCE,cap[5],cap)!=0)throw new InvalidDataException("CE journal evidence");Save($"ack_{seq:D3}.bin",cap);acked++;progress?.Invoke(acked);
            });
            if(saved!=128||acked!=128||!link.IdleConfirmed)throw new InvalidDataException("Incomplete readback journal");
            var rebuilt=new byte[32768];for(int i=0;i<128;i++){var packet=Load($"packet_{i:D3}.bin");DatabaseReader.CheckPacket(packet,i);var cap=Load($"ack_{i:D3}.bin");if(cap.Length!=12||Wire.VerifyCapture(0xCE,cap[5],cap)!=0)throw new InvalidDataException("Invalid saved ACK");packet.AsSpan(8).CopyTo(rebuilt.AsSpan(i*256));}
            if(!data.SequenceEqual(rebuilt))throw new InvalidDataException("Reconstruction mismatch");
            Save("database_complete.bin",rebuilt);Save("completed.json",JsonSerializer.SerializeToUtf8Bytes(new{utc=DateTimeOffset.UtcNow,readOnly=true,packets=saved,acks=acked,exchanges=link.Exchanges,idleConfirmed=true,sha256=Convert.ToHexString(SHA256.HashData(rebuilt)).ToLowerInvariant()}));return rebuilt;
        }catch(Exception e){try{Save("failed.json",JsonSerializer.SerializeToUtf8Bytes(new{utc=DateTimeOffset.UtcNow,saved,acked,idleConfirmed=link.IdleConfirmed,error=e.ToString()}));}catch{/* Preserve original failure even if disk is unavailable. */}throw;}
    }
}
