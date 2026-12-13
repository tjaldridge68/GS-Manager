using System.IO.Compression;
using System.Text.Json;
namespace GameShark.Transport;

// Separate allowlist: database read and all write/restore requests remain blocked.
public static class SnapshotWireGuard {
    public static void Validate(byte[] frame){
        if(frame.Length==6&&frame[2]==1&&frame[5]==0x5A){
            if(!frame.SequenceEqual(Wire.Encode(1,[0x5A])))throw new InvalidDataException("Invalid snapshot request frame");return;
        }
        ReadOnlyWireGuard.Validate(frame,false);
        if(frame[2]==1&&frame[5]==0x64)throw new InvalidDataException("Database request not allowed in snapshot session");
    }
}
public sealed record SnapshotBackupResult(string Folder,string? Archive,byte[]? Native,string? Error,string? ArchiveWarning){
    public bool Success=>Native is not null&&Error is null;
}
public static class SnapshotBackupAttempt {
    // Runtime-only provenance. Replay outputs and deserialized records cannot authorize an independent write.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SnapshotBackupResult,AdapterCandidate> PhysicalReceipts=new();
    public static bool HasPhysicalReceipt(SnapshotBackupResult result,AdapterCandidate adapter)=>PhysicalReceipts.TryGetValue(result,out var observed)&&observed==adapter;
    internal static void ConsumePhysicalBackup(SnapshotBackupResult result,AdapterCandidate adapter){
        if(!HasPhysicalReceipt(result,adapter)||!PhysicalReceipts.Remove(result))throw new InvalidDataException("A new physical snapshot backup from this application invocation is required.");
    }
    // Physical entry: same exclusive lease as database writes; never reserve a write.
    public static SnapshotBackupResult RunPhysical(string root,AdapterCandidate adapter,Action<int>? progress=null,bool bufferedReceive=false){
        using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);
        if(!IndependentReadOnly.CanRead())throw new InvalidOperationException("Recovery review or new-installation initialization required before snapshot backup.");
        PhysicalSync.RequireSingle(adapter,DeviceDiscovery.Scan());
        var result=Run(root,adapter.Port+" | "+adapter.Identity,()=>{
            PhysicalSync.RequireSingle(adapter,DeviceDiscovery.Scan());return bufferedReceive?SerialReadTransport.OpenBufferedBackup(adapter,true):new SerialReadTransport(adapter,false,true);
        },Thread.Sleep,progress);
        if(!bufferedReceive&&result.Success&&result.ArchiveWarning is null&&result.Archive is not null)PhysicalReceipts.Add(result,adapter);return result;
    }
    // Replay entry accepts a modeled transport. Only RunPhysical opens hardware.
    public static SnapshotBackupResult Run(string root,string identity,Func<IByteTransport> open,Action<int> wait,Action<int>? progress=null){
        var journal=new SnapshotBackupJournal(root);byte[]? native=null;string? error=null,archive=null,warning=null;
        try{
            File.WriteAllText(Path.Combine(journal.Folder,"session.json"),JsonSerializer.Serialize(new{identity,utc=DateTimeOffset.UtcNow,operation="read-only snapshot backup"}));
            var io=open();try{
                using var audit=new ReadbackAttempt.AuditWire(io,Path.Combine(journal.Folder,"usb_trace.txt"));
                native=journal.Run(new GuardedWire(audit),wait,progress);
            }finally{(io as IDisposable)?.Dispose();}
            if(!File.Exists(Path.Combine(journal.Folder,"completed.json"))||!File.ReadAllBytes(Path.Combine(journal.Folder,"snapshot_complete.gbs")).SequenceEqual(native))throw new InvalidDataException("Snapshot durable output mismatch");
        }catch(Exception e){native=null;error=e.ToString();try{File.WriteAllText(Path.Combine(journal.Folder,"session_failed.txt"),error);}catch{}}
        try{string path=journal.Folder+".zip";ZipFile.CreateFromDirectory(journal.Folder,path+".partial",CompressionLevel.Optimal,true);File.Move(path+".partial",path);archive=path;}
        catch(Exception e){warning="Evidence ZIP failed; use folder "+journal.Folder+": "+e.Message;}
        return new(journal.Folder,archive,native,error,warning);
    }
    sealed class GuardedWire(IByteTransport inner):IByteTransport {
        public void Write(byte[] frame){SnapshotWireGuard.Validate(frame);inner.Write(frame);}
        public byte ReadByte(TimeSpan remaining)=>inner.ReadByte(remaining);
    }
}
