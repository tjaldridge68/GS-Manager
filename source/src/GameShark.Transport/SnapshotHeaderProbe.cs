using System.IO.Compression;
using System.Text.Json;
namespace GameShark.Transport;

// Read-only identity probe: no CE, no payload packets, no library changes, no write reservation.
public sealed record SnapshotHeaderProbeResult(string Archive, byte[] Identity);
public static class SnapshotHeaderProbe {
    public const int MaxExchanges=69; // 24 requests + 4 sync + AD + 40 header bytes
    public static void ValidateWire(byte[] frame){
        SnapshotWireGuard.Validate(frame);
        if(frame[2]==1 && frame[5] is not (0x5A or 0x00 or 0xAD))throw new InvalidDataException("Header probe forbids CE and other data commands");
    }
    sealed class Guard(IByteTransport inner):IByteTransport {
        int exchanges;
        public void Write(byte[] frame){ValidateWire(frame);if(frame[2]==1 && ++exchanges>MaxExchanges)throw new InvalidDataException("Header-only exchange limit");inner.Write(frame);}
        public byte ReadByte(TimeSpan remaining)=>inner.ReadByte(remaining);
    }
    public static byte[] Read(IByteTransport io,Action<int> wait,Action<byte[]> saveHeader){
        var link=new ReadLink(new Guard(io),wait,true);
        static void Need(bool ok,string reason){if(!ok)throw new InvalidDataException(reason);}
        try{
            link.Prepare();var replies=new List<byte>();bool accepted=false,preSynced=false;
            for(int i=0;i<24;i++){
                if(i>0)wait(i==1?350:1);byte rx=link.Exchange(0x5A);
                if(rx==0xA5){accepted=true;break;}Need(rx!=0xA9,"Unexpected restore ACK in header probe");
                if(rx==0x71){Need(SnapshotReader.SplitClue(replies),"Unsupported 71 during snapshot handshake");accepted=true;preSynced=true;break;}replies.Add(rx);
            }
            Need(accepted,"Snapshot read ACK absent within 24 requests");
            wait(250);bool synced=preSynced;
            if(!synced)for(int k=0;k<4;k++){byte rx=link.Exchange(0);if(rx==0x71){synced=true;break;}Need(rx is 0 or 0xFF,"Unexpected snapshot sync response");if(k<3)wait(1);}
            Need(synced,"Snapshot packet sync absent");Need(link.Exchange(0xAD)==0x71,"Snapshot AD response");
            var packet=new byte[40];for(int k=0;k<8;k++)packet[k]=link.Exchange(0);SnapshotReader.CheckHeader(packet[..8],0);
            for(int k=8;k<40;k++)packet[k]=link.Exchange(0);SnapshotReader.CheckPacket(packet,0);
            var id=TransferIdentity.Require(packet[12..27]);saveHeader((byte[])packet.Clone());
            // No CE, no more Game Boy clocks. USB cancel confirms adapter idle only.
            link.Close();Need(link.IdleConfirmed,"Adapter idle not confirmed");return id;
        }catch{try{link.Close();}catch{}throw;}
    }
    public static string RunPhysical(string root,AdapterCandidate adapter)=>CapturePhysical(root,adapter).Archive;
    public static SnapshotHeaderProbeResult CapturePhysical(string root,AdapterCandidate adapter){
        using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);
        if(PhysicalSync.CurrentState()!=PhysicalGuardState.Available)throw new InvalidOperationException("Recovery review required before header diagnostic.");
        PhysicalSync.RequireSingle(adapter,DeviceDiscovery.Scan());
        var folder=Path.Combine(Path.GetFullPath(root),"identity_probe_"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        void Save(string name,byte[] b){var path=Path.Combine(folder,name);using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(b);f.Flush(true);}if(!File.ReadAllBytes(path).SequenceEqual(b))throw new IOException("Evidence readback mismatch");}
        string? error=null;byte[]? id=null;
        try{
            Save("session.json",JsonSerializer.SerializeToUtf8Bytes(new{adapter.Port,adapter.Identity,utc=DateTimeOffset.UtcNow,operation="header-only read diagnostic",maxExchanges=MaxExchanges}));
            using(var serial=new SerialReadTransport(adapter,false,true))using(var audit=new ReadbackAttempt.AuditWire(serial,Path.Combine(folder,"usb_trace.txt")))id=Read(audit,Thread.Sleep,p=>Save("packet_000.bin",p));
            if(File.Exists(Path.Combine(folder,"usb_trace.txt.incomplete")))throw new IOException("USB trace incomplete");
            Save("result.json",JsonSerializer.SerializeToUtf8Bytes(new{status="HeaderCapturedAdapterIdle",identityHex=Convert.ToHexString(id!),adapterIdleConfirmed=true,gameSharkIdleConfirmed=false,requiresPowerCycle=true,ceSent=false,payloadBytesRead=0}));
        }catch(Exception e){error=e.ToString();Save("failure.txt",System.Text.Encoding.UTF8.GetBytes(error));}
        var archive=folder+".zip";ZipFile.CreateFromDirectory(folder,archive+".partial",CompressionLevel.Optimal,true);File.Move(archive+".partial",archive);
        Console.WriteLine("Evidence: "+archive);Console.WriteLine("Power off Game Boy and disconnect adapter for 10 seconds before any further operation.");
        if(error!=null)throw new InvalidOperationException(error);Console.WriteLine("Header identity: "+Convert.ToHexString(id!));return new SnapshotHeaderProbeResult(archive,TransferIdentity.Require(id!));
    }
}
