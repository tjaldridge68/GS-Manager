using System.Text.Json;
namespace GameShark.Transport;
// First physical snapshot restore: permanent review hold, even after verified success.
// No clear/delete path. Historical known-hash gate retained only for old regression cases.
public sealed record PhysicalSnapshotRestoreResult(SnapshotRestoreSessionResult Result,string? Archive,string? Warning);
public static class SnapshotRestoreHold {
    public static string LegacyRoot=>Path.Combine(Path.GetDirectoryName(PhysicalSync.Root)!,"PhysicalSnapshotRestoreHold");
    public static string Root=>Path.Combine(Path.GetDirectoryName(PhysicalSync.Root)!,"PhysicalSnapshotRestoreHold_Phase182");
    public static string AttemptsRoot=>Path.Combine(Path.GetDirectoryName(PhysicalSync.Root)!,"SnapshotRestoreAttempts");
    // Private reviewed routes are unavailable in this candidate. Preserve legacy root names.
    public static bool CurrentAnchors(AdapterCandidate? adapter=null)=>false;
    public static bool CanRepeatRestore(AdapterCandidate? adapter=null)=>false;
    public static bool Held(string root){try{_ = File.GetAttributes(root);return true;}catch(FileNotFoundException){return false;}catch(DirectoryNotFoundException){return false;}catch{return true;}}
    // No preimage is fabricated or required. Verify the pinned native target before reserving.
    public static void ReserveDirect(string root,string folder,AdapterCandidate adapter,string newHash,byte[]? transferIdentity=null){
        var pinned=File.ReadAllBytes(Path.Combine(folder,"target.gbs"));SnapshotRestoreProtocol.ValidateTarget(pinned);
        if(ControlledUpload.Hash(pinned)!=newHash)throw new InvalidDataException("Pinned snapshot target hash mismatch");
        if(Held(root))throw new InvalidOperationException("Snapshot restore review hold already exists.");
        Directory.CreateDirectory(root);
        var path=Path.Combine(root,"reservation.json");var bytes=transferIdentity is null?JsonSerializer.SerializeToUtf8Bytes(new{physical=true,folder,adapter,oldHash=(string?)null,newHash,preRestoreBackup=false,utc=DateTimeOffset.UtcNow}):JsonSerializer.SerializeToUtf8Bytes(new{physical=true,folder,adapter,oldHash=(string?)null,newHash,preRestoreBackup=false,transferIdentity=Convert.ToHexString(TransferIdentity.Require(transferIdentity)),utc=DateTimeOffset.UtcNow});
        using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(bytes);f.Flush(true);}
        if(!File.ReadAllBytes(path).SequenceEqual(bytes))throw new IOException("Restore reservation disk mismatch");
    }
    static readonly HashSet<string> Controls=new(){"0F","0002","3F00","3F01","3F02","4E","4F","30A00F0001","01"};
    public static void ValidateUploadWire(byte[] frame){
        if(frame.Length<5||frame[0]!=0x47||frame[1]!=0x42||frame[4]!=0||frame[3]!=frame.Length-5||frame[3]>64)throw new InvalidDataException("Invalid restore CDC frame");
        if(frame[2]==1&&frame.Length==6)return; // payload values may be arbitrary; private protocol selects every byte.
        if(frame[2]==0&&Controls.Contains(Convert.ToHexString(frame.AsSpan(5))))return;
        throw new InvalidDataException("Restore CDC frame not allowed");
    }
}
