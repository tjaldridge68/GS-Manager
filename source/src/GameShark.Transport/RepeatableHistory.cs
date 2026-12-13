using System.Text.Json;
namespace GameShark.Transport;

// Each attempt has its own immutable reservation and evidence. A later attempt
// is permitted only when every earlier attempt has a valid terminal seal.
public static partial class RepeatableHistory {
    static void Save(string path,object value){using var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);f.Write(JsonSerializer.SerializeToUtf8Bytes(value));f.Flush(true);}
    public static FileStream Acquire(string root){Directory.CreateDirectory(root);return new FileStream(Path.Combine(root,"operation.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
    static Dictionary<string,string> Manifest(string root){
        var result=new Dictionary<string,string>(StringComparer.Ordinal);var todo=new Stack<string>();todo.Push(root);
        while(todo.Count>0){var dir=todo.Pop();if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Evidence reparse point");foreach(var path in Directory.EnumerateFileSystemEntries(dir)){
            var a=File.GetAttributes(path);if((a&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Evidence reparse point");if((a&FileAttributes.Directory)!=0)todo.Push(path);else result.Add(Path.GetRelativePath(root,path).Replace('\\','/'),ControlledUpload.Hash(File.ReadAllBytes(path)));}}
        return result;
    }
    public static bool ReviewedPhase204Present(string root)=>false;
    static bool Terminal(string folder){
        using var reservation=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder,"sync_attempt.lock")));
        var target=reservation.RootElement.GetProperty("authorization").GetProperty("TargetSha256").GetString()??throw new InvalidDataException("No target");
        var status=PhysicalSync.State(folder,target);
        if(status==PhysicalGuardState.NotWritten){
            var cancelled=JsonSerializer.Deserialize<SyncResult>(File.ReadAllBytes(Path.Combine(folder,"physical_sync_not_written.json")))!;
            using var failure=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(cancelled.Folder,"sync_failed.json")));
            return !failure.RootElement.GetProperty("replayOnly").GetBoolean()&&failure.RootElement.GetProperty("status").GetInt32()==(int)SyncStatus.NotWritten;
        }
        if(status!=PhysicalGuardState.Verified)return false;
        var result=JsonSerializer.Deserialize<SyncResult>(File.ReadAllBytes(Path.Combine(folder,"physical_sync_verified.json")))??throw new InvalidDataException("No result");
        var authorization=reservation.RootElement.GetProperty("authorization").Deserialize<UploadAuthorization>()??throw new InvalidDataException("No authorization");
        if(result.UploadFolder is null||Path.GetDirectoryName(Path.GetFullPath(result.UploadFolder))!=Path.GetFullPath(folder))return false;
        using var write=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder,"physical_write.lock")));
        var w=write.RootElement;
        if(!w.GetProperty("physical").GetBoolean()||w.GetProperty("folder").GetString()!=result.UploadFolder||w.GetProperty("baseline").GetString()!=authorization.BaselineSha256||w.GetProperty("target").GetString()!=target||w.GetProperty("Adapter").Deserialize<AdapterCandidate>()!=authorization.Adapter||authorization.Consent!=ControlledUpload.ConsentText(authorization))return false;
        if(ControlledUpload.Hash(File.ReadAllBytes(Path.Combine(result.Folder,"last.bin")))!=authorization.BaselineSha256||ControlledUpload.Hash(File.ReadAllBytes(Path.Combine(result.UploadFolder,"baseline.bin")))!=authorization.BaselineSha256||ControlledUpload.Hash(File.ReadAllBytes(Path.Combine(result.UploadFolder,"target.bin")))!=target)return false;
        var observed=File.ReadAllBytes(Path.Combine(result.VerificationFolder!,"database_complete.bin"));
        _=SessionBaseline.FromCompletedRead(new ReadbackResult(result.VerificationFolder!,null,observed,null,null),authorization.Adapter,DateTimeOffset.UtcNow);
        var upload=JsonSerializer.Deserialize<ControlledUploadResult>(File.ReadAllBytes(Path.Combine(result.UploadFolder!,"result.json")));
        return upload is {AcceptedRequiresReadback:true}&&upload.Outcome is {Exchanges:34177 or 34178}&&upload.Outcome.AcknowledgedGroups.SequenceEqual(new[]{15,31,47,63,79,95,111,127})&&Path.GetDirectoryName(Path.GetFullPath(result.UploadFolder!))==Path.GetFullPath(folder)&&ControlledUpload.Hash(observed)==target&&File.ReadAllBytes(Path.Combine(result.Folder,"target.bin")).SequenceEqual(observed);
    }
    public static PhysicalGuardState State(string root)=>StateCore(root,null);
    static PhysicalGuardState StateCore(string root,string? proposed){try{
        if(!Directory.Exists(root))return PhysicalGuardState.Available;
        if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)return PhysicalGuardState.ReservedOrUncertain;
        var entries=Directory.EnumerateFileSystemEntries(root).ToArray();var names=entries.Select(p=>Path.GetFileName(p)!).ToHashSet(StringComparer.Ordinal);
        foreach(var entry in entries){var a=File.GetAttributes(entry);if((a&FileAttributes.ReparsePoint)!=0)return PhysicalGuardState.ReservedOrUncertain;string n=Path.GetFileName(entry);if(n=="operation.lock"&&(a&FileAttributes.Directory)==0)continue;
            string id=n.Split('.')[0];if(!id.StartsWith("attempt_")||!Guid.TryParseExact(id[8..],"N",out _))return PhysicalGuardState.ReservedOrUncertain;
            if(id==proposed||names.Contains(id+".recovery.json")){
                bool pending=id==proposed;
                if(!names.Contains(id)||!names.Contains(id+".reservation.json")||names.Contains(id+".seal.json")||(pending&&names.Contains(id+".recovery.json")))return PhysicalGuardState.ReservedOrUncertain;
                if(n!=id&&n!=id+".reservation.json"&&(pending||n!=id+".recovery.json"))return PhysicalGuardState.ReservedOrUncertain;
                if(!PlainDb(entry,n==id))return PhysicalGuardState.ReservedOrUncertain;
                if(n==id&&!pending&&!ValidDatabaseRequestRecovery(entry))return PhysicalGuardState.ReservedOrUncertain;
                continue;
            }
            if(!names.Contains(id)||!names.Contains(id+".reservation.json")||!names.Contains(id+".seal.json"))return PhysicalGuardState.ReservedOrUncertain;
            if(n!=id&&n!=id+".reservation.json"&&n!=id+".seal.json")return PhysicalGuardState.ReservedOrUncertain;
            if(n!=id)continue;
            if((a&FileAttributes.Directory)==0)return PhysicalGuardState.ReservedOrUncertain;
            using var reserved=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root,id+".reservation.json")));if(reserved.RootElement.GetProperty("attempt").GetString()!=id)return PhysicalGuardState.ReservedOrUncertain;
            var saved=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(Path.Combine(root,id+".seal.json")));var actual=Manifest(entry);
            if(saved is null||saved.Count!=actual.Count||actual.Any(k=>!saved.TryGetValue(k.Key,out var hash)||hash!=k.Value)||!Terminal(entry))return PhysicalGuardState.ReservedOrUncertain;
        }return PhysicalGuardState.Available;
    }catch{return PhysicalGuardState.ReservedOrUncertain;}}
    // Caller must hold Acquire for the entire reservation/operation/seal lifecycle.
    internal static bool OnlyPending(string root,string id)=>StateCore(root,id)==PhysicalGuardState.Available&&Directory.Exists(Path.Combine(root,id))&&File.Exists(Path.Combine(root,id)+".reservation.json")&&!SnapshotRestoreHold.Held(Path.Combine(root,id)+".seal.json")&&!SnapshotRestoreHold.Held(Path.Combine(root,id)+".recovery.json");
    public static string Reserve(string root,UploadAuthorization? authorization=null){if(State(root)!=PhysicalGuardState.Available)throw new InvalidOperationException("An earlier synchronization requires recovery review.");string id="attempt_"+Guid.NewGuid().ToString("N");if(authorization is null)Save(Path.Combine(root,id+".reservation.json"),new{attempt=id,utc=DateTimeOffset.UtcNow});else Save(Path.Combine(root,id+".reservation.json"),new{attempt=id,utc=DateTimeOffset.UtcNow,authorization});string folder=Path.Combine(root,id);Directory.CreateDirectory(folder);return folder;}
    public static void Seal(string folder){if(!Terminal(folder))throw new InvalidDataException("Cannot seal an uncertain attempt.");Save(folder+".seal.json",Manifest(folder));}
}
