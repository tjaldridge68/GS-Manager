using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
namespace GameShark.Transport;

// Read-only snapshot transport core. Real Phase86 packet bytes are replayed
// over a modeled v3.0.4 GPIO transport; this is not a physical trace replay.
public static class SnapshotReader {
    public const int PacketCount=225, NativeSize=57363;
    static ushort U16(ReadOnlySpan<byte> b)=>BinaryPrimitives.ReadUInt16LittleEndian(b);
    static ushort Sum(ReadOnlySpan<byte> b){int s=0;foreach(byte x in b)s+=x;return (ushort)s;}
    static void Need(bool condition,string error){if(!condition)throw new InvalidDataException(error);}
    public static void CheckHeader(byte[] header,int index){
        Need(index>=0&&index<PacketCount&&header.Length==8,"Snapshot header index/size");
        int count=index==0?32:256;int page=index==0?1:((index-1)%16)*256+0x10;
        bool final=index==0||(index-1)%16==15;
        Need(U16(header)==page&&U16(header.AsSpan(2))==(count|(final?0x8000:0)),"Snapshot page/length/final mismatch");
        Need(Sum(header.AsSpan(0,6))==U16(header.AsSpan(6)),"Snapshot header checksum");
    }
    public static void CheckPacket(byte[] packet,int index){
        Need(packet.Length==(index==0?40:264),"Snapshot packet size");CheckHeader(packet[..8],index);
        Need((ushort)(Sum(packet.AsSpan(0,4))+Sum(packet.AsSpan(8)))==U16(packet.AsSpan(4)),"Snapshot payload checksum");
        if(index==0)Need(BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(8))==14,"Snapshot header group count");
    }
    public static byte[] Reconstruct(IReadOnlyList<byte[]> packets){
        Need(packets.Count==PacketCount,"Incomplete snapshot");var result=new byte[NativeSize];"ARSN"u8.CopyTo(result);
        for(int i=0;i<PacketCount;i++){var p=packets[i];CheckPacket(p,i);if(i==0)p.AsSpan(12,15).CopyTo(result.AsSpan(4));else p.AsSpan(8).CopyTo(result.AsSpan(19+(i-1)*256));}return result;
    }
    internal static bool SplitClue(IReadOnlyList<byte> replies){
        // Matches historical Python: last three preceding samples only, never
        // interprets a lone 71 as A5; packet zero must independently validate.
        for(int i=Math.Max(1,replies.Count-3);i<replies.Count;i++)for(int shift=1;shift<8;shift++)if((((replies[i-1]<<8|replies[i])>>shift)&255)==0xA5)return true;
        return false;
    }
    public static byte[] Read(IByteTransport io,Action<int> wait,Action<int,byte[]> saveBeforeCe,Action<int,byte[]> recordAck){
        var link=new ReadLink(io,wait,true);var packets=new List<byte[]>(PacketCount);
        try{
            link.Prepare();var replies=new List<byte>();bool accepted=false,preSynced=false;
            for(int i=0;i<24;i++){
                if(i>0)wait(i==1?350:1);byte rx=link.Exchange(0x5A);
                if(rx==0xA5){accepted=true;break;}Need(rx!=0xA9,"Unexpected restore ACK in snapshot read");
                if(rx==0x71){Need(SplitClue(replies),"Unsupported 71 during snapshot handshake");accepted=true;preSynced=true;break;}replies.Add(rx);
            }
            Need(accepted,"Snapshot read ACK absent within 24 requests");
            for(int i=0;i<PacketCount;i++){
                wait(250);bool synced=i==0&&preSynced;
                if(!synced)for(int k=0;k<4;k++){byte rx=link.Exchange(0);if(rx==0x71){synced=true;break;}Need(rx is 0 or 0xFF,"Unexpected snapshot sync response");if(k<3)wait(1);}
                Need(synced,"Snapshot packet sync absent");Need(link.Exchange(0xAD)==0x71,"Snapshot AD response");
                byte[] packet=new byte[i==0?40:264];for(int k=0;k<8;k++)packet[k]=link.Exchange(0);CheckHeader(packet[..8],i);
                for(int k=8;k<packet.Length;k++)packet[k]=link.Exchange(0);CheckPacket(packet,i);
                saveBeforeCe(i,(byte[])packet.Clone());Need(link.Exchange(0xCE)==0,"Snapshot CE response");recordAck(i,(byte[])link.LastCapture.Clone());packets.Add(packet);
            }
            link.Close();Need(link.IdleConfirmed,"Snapshot idle not confirmed");return Reconstruct(packets);
        }catch{try{link.Close();}catch{}throw;}
    }
}

// Durable read-only evidence. Completed marker exists only after every saved
// packet and ACK revalidates, complete native bytes match, and idle is confirmed.
public sealed class SnapshotBackupJournal {
    public string Folder{get;}
    bool used;int saved,acked;
    public SnapshotBackupJournal(string root){Folder=Path.Combine(Path.GetFullPath(root),"snapshot_"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Folder);Save("started.json",JsonSerializer.SerializeToUtf8Bytes(new{utc=DateTimeOffset.UtcNow,readOnly=true}));}
    void Save(string name,byte[] bytes){var path=Path.Combine(Folder,name);using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(bytes);f.Flush(true);}if(!File.ReadAllBytes(path).SequenceEqual(bytes))throw new IOException("Snapshot disk readback mismatch");}
    byte[] Load(string name)=>File.ReadAllBytes(Path.Combine(Folder,name));
    public byte[] Run(IByteTransport io,Action<int> wait,Action<int>? progress=null){
        if(used)throw new InvalidOperationException("Snapshot journal single use");used=true;
        try{
            var native=SnapshotReader.Read(io,wait,(i,p)=>{if(i!=saved||saved!=acked)throw new InvalidDataException("Snapshot save sequence");SnapshotReader.CheckPacket(p,i);Save($"packet_{i:D3}.bin",p);saved++;},(i,c)=>{if(i!=acked||saved!=acked+1||c.Length!=12||Wire.VerifyCapture(0xCE,c[5],c)!=0)throw new InvalidDataException("Snapshot ACK sequence");Save($"ack_{i:D3}.bin",c);acked++;try{progress?.Invoke(acked);}catch{/* observer must not break transfer */}});
            if(saved!=SnapshotReader.PacketCount||acked!=saved)throw new InvalidDataException("Incomplete snapshot evidence");
            var packets=new List<byte[]>();for(int i=0;i<saved;i++){packets.Add(Load($"packet_{i:D3}.bin"));var c=Load($"ack_{i:D3}.bin");if(c.Length!=12||Wire.VerifyCapture(0xCE,c[5],c)!=0)throw new InvalidDataException("Invalid snapshot ACK evidence");}
            var rebuilt=SnapshotReader.Reconstruct(packets);if(!rebuilt.SequenceEqual(native))throw new InvalidDataException("Snapshot reconstruction mismatch");
            Save("snapshot_complete.gbs",native);Save("completed.json",JsonSerializer.SerializeToUtf8Bytes(new{utc=DateTimeOffset.UtcNow,packets=saved,acks=acked,idleConfirmed=true,readOnly=true,sha256=Convert.ToHexString(SHA256.HashData(native)).ToLowerInvariant()}));return native;
        }catch(Exception e){try{Save("failed.json",JsonSerializer.SerializeToUtf8Bytes(new{utc=DateTimeOffset.UtcNow,saved,acked,error=e.ToString()}));}catch{}throw;}
    }
}
