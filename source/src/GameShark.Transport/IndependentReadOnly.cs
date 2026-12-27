using System.Text.Json;
using System.Text.RegularExpressions;
namespace GameShark.Transport;

public enum IndependentReadOnlyState { Blocked, Eligible, Enrolled }
// Phase215 separates new-installation read access from the legacy write gate.
// No enrollment authorizes writes, creates a historical seal, or clears a hold.
public static class IndependentReadOnly {
    public const string MarkerName="independent_read_only_Phase215.json";
    public static string LocalRoot=>Path.GetDirectoryName(PhysicalSync.Root)!;
    public static string LibraryRoot {get{string docs=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);if(string.IsNullOrWhiteSpace(docs)||!Path.IsPathFullyQualified(docs))throw new InvalidDataException("Documents unavailable");return Path.Combine(docs,"GameShark Manager");}}
    public sealed record Enrollment(string Mode,string Id,string Local,string Library,DateTimeOffset Utc);
    static bool Held(string p)=>SnapshotRestoreHold.Held(p);
    static bool Plain(string p,bool directory){var a=File.GetAttributes(p);return (a&FileAttributes.ReparsePoint)==0&&((a&FileAttributes.Directory)!=0)==directory;}
    static bool IsGuid(string s)=>Guid.TryParseExact(s,"N",out _);
    static bool CleanLocal(string local,bool skin=false,bool database=false,bool snapshot=false){
        if(!Plain(local,true))return false;
        foreach(var p in Directory.EnumerateFileSystemEntries(local)){
            string n=Path.GetFileName(p);
            // manager_session.lock and window.json are ordinary app-managed state (session lock; persisted
            // window geometry from MainWindow.SaveWindowState, rewritten on every close). Both are benign and
            // must not fail the independent-enrollment cleanliness gate, or every launch would re-block sync.
            if(n==MarkerName||n=="manager_session.lock"||n=="window.json"){if(!Plain(p,false))return false;continue;}
            if(skin&&(n==IndependentSkinInstallation.MarkerName||n==IndependentSkinInstallation.HistoryName+".started.json")){if(!Plain(p,false))return false;continue;}
            if(skin&&n==IndependentSkinInstallation.HistoryName){if(!Plain(p,true))return false;continue;}
            if(database&&(n==IndependentDatabaseInstallation.MarkerName||n==IndependentDatabaseInstallation.HistoryName+".started.json")){if(!Plain(p,false))return false;continue;}
            if(database&&n==IndependentDatabaseInstallation.HistoryName){if(!Plain(p,true))return false;continue;}
            if(snapshot&&n==IndependentSnapshotInstallation.MarkerName){if(!Plain(p,false))return false;continue;}
            if(snapshot&&(n==IndependentSnapshotInstallation.HistoryName||n==IndependentSnapshotInstallation.AttemptsName)){if(!Plain(p,true))return false;continue;}
            if(n!="PhysicalWriteHistory"||!Plain(p,true))return false;
            foreach(var entry in Directory.EnumerateFileSystemEntries(p))if(Path.GetFileName(entry)!="operation.lock"||!Plain(entry,false))return false;
        }
        return true;
    }
    static bool ReadEvidence(string evidence,bool enrolled,bool skin=false,bool database=false,bool snapshot=false){
        if(!Plain(evidence,true))return false;
        foreach(var p in Directory.EnumerateFileSystemEntries(evidence)){
            if(!enrolled)return false;
            string n=Path.GetFileName(p);bool dir=Directory.Exists(p);
            if(!Plain(p,dir))return false;
            if(skin&&dir&&n==IndependentSkinInstallation.EvidenceName)continue;
            if(database&&dir&&n==IndependentDatabaseInstallation.EvidenceName)continue;
            if(snapshot&&dir&&n==IndependentSnapshotInstallation.EvidenceName)continue;
            if(!dir){if(n.EndsWith(".zip.partial",StringComparison.Ordinal))n=n[..^12];else if(n.EndsWith(".zip",StringComparison.Ordinal))n=n[..^4];else return false;}
            if(n.StartsWith("snapshot_",StringComparison.Ordinal)&&IsGuid(n[9..]))continue;
            if(!Regex.IsMatch(n,@"^readback_[0-9]{8}_[0-9]{6}_[0-9a-f]{32}$",RegexOptions.CultureInvariant))return false;
        }
        return true;
    }
    public static IndependentReadOnlyState Inspect(string local,string library)=>InspectCore(local,library,false);
    internal static IndependentReadOnlyState InspectCore(string local,string library,bool skin,bool database=false,bool snapshot=false){try{
        local=Path.GetFullPath(local);library=Path.GetFullPath(library);
        if(local.Equals(library,StringComparison.OrdinalIgnoreCase)||!CleanLocal(local,skin,database,snapshot)||!Plain(library,true))return IndependentReadOnlyState.Blocked;
        if(!snapshot&&Held(Path.Combine(library,IndependentSnapshotInstallation.MarkerName)))return IndependentReadOnlyState.Blocked;
        if(!database&&Held(Path.Combine(library,IndependentDatabaseInstallation.MarkerName)))return IndependentReadOnlyState.Blocked;
        if(!skin&&Held(Path.Combine(library,IndependentSkinInstallation.MarkerName)))return IndependentReadOnlyState.Blocked;
        var first=Path.Combine(local,MarkerName);var second=Path.Combine(library,MarkerName);
        bool a=Held(first),b=Held(second);if(a!=b)return IndependentReadOnlyState.Blocked;
        if(!ReadEvidence(Path.Combine(library,"Evidence"),a,skin,database,snapshot))return IndependentReadOnlyState.Blocked;
        if(!a)return IndependentReadOnlyState.Eligible;
        if(!Plain(first,false)||!Plain(second,false))return IndependentReadOnlyState.Blocked;
        var bytes=File.ReadAllBytes(first);if(!bytes.SequenceEqual(File.ReadAllBytes(second)))return IndependentReadOnlyState.Blocked;
        var record=JsonSerializer.Deserialize<Enrollment>(bytes);
        return record is not null&&record.Mode=="ReadOnlyIndependent"&&IsGuid(record.Id)&&record.Local==local&&record.Library==library&&record.Utc!=default?IndependentReadOnlyState.Enrolled:IndependentReadOnlyState.Blocked;
    }catch{return IndependentReadOnlyState.Blocked;}}
    public static IndependentReadOnlyState Current(){try{return Inspect(LocalRoot,LibraryRoot);}catch{return IndependentReadOnlyState.Blocked;}}
    public static bool HasMarker(){try{return Held(Path.Combine(LocalRoot,MarkerName))||Held(Path.Combine(LibraryRoot,MarkerName));}catch{return true;}}
    public static bool CanRead()=>Current()==IndependentReadOnlyState.Enrolled||IndependentSkinInstallation.CanAccess()||PhysicalSync.CurrentState()==PhysicalGuardState.Available;
    // Caller holds the common hardware lease; no port opening is involved.
    public static void Enroll(string local,string library,bool confirmed){
        if(!confirmed||Inspect(local,library)!=IndependentReadOnlyState.Eligible)throw new InvalidOperationException("Only an explicitly confirmed, empty physical history may be initialized.");
        local=Path.GetFullPath(local);library=Path.GetFullPath(library);
        var data=JsonSerializer.SerializeToUtf8Bytes(new Enrollment("ReadOnlyIndependent",Guid.NewGuid().ToString("N"),local,library,DateTimeOffset.UtcNow));
        void Save(string p){using var f=new FileStream(p,FileMode.CreateNew,FileAccess.Write,FileShare.None);f.Write(data);f.Flush(true);}
        Save(Path.Combine(local,MarkerName));Save(Path.Combine(library,MarkerName));
        if(Inspect(local,library)!=IndependentReadOnlyState.Enrolled)throw new InvalidDataException("Independent enrollment incomplete; preserve both records.");
    }
}
