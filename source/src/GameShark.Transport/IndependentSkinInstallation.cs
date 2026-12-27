using System.Text.Json;
using System.Text.RegularExpressions;
namespace GameShark.Transport;

// Phase218 experimental opt-in: only original skins; never a database or snapshot write gate.
// A clean profile is not evidence of the cartridge's history on another PC.
public static class IndependentSkinInstallation {
    public const string MarkerName="independent_skin_Phase218.json";
    public const string HistoryName="IndependentSkinHistory_Phase218";
    public const string EvidenceName="IndependentSkin";
    public static string HistoryRoot=>Path.Combine(IndependentReadOnly.LocalRoot,HistoryName);
    public static string EvidenceRoot=>Evidence(IndependentReadOnly.LibraryRoot);
    public sealed record Enrollment(string Mode,string ReadEnrollmentSha256,AdapterCandidate Adapter,DateTimeOffset Utc);
    static string Evidence(string library)=>Path.Combine(library,"Evidence",EvidenceName);
    static string Witnesses(string library)=>Path.Combine(Evidence(library),"Witnesses");
    static bool Held(string path)=>SnapshotRestoreHold.Held(path);
    static bool Plain(string path,bool directory){var a=File.GetAttributes(path);return (a&FileAttributes.ReparsePoint)==0&&((a&FileAttributes.Directory)!=0)==directory;}
    static void Save(string path,byte[] bytes){using var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);f.Write(bytes);f.Flush(true);}
    public static bool HasMarker(){try{return Held(Path.Combine(IndependentReadOnly.LocalRoot,MarkerName))||Held(Path.Combine(IndependentReadOnly.LibraryRoot,MarkerName));}catch{return true;}}
    public static bool Eligible(string local,string library){try{return IndependentReadOnly.Inspect(local,library)==IndependentReadOnlyState.Enrolled&&!Held(Path.Combine(local,MarkerName))&&!Held(Path.Combine(library,MarkerName))&&!Held(Evidence(library));}catch{return false;}}
    // Enrollment adapter is historical provenance. Current adapter identity is checked
    // at the actual transfer and recovery boundaries, not against initial enrollment.
    // Base records and witness mirrors must agree even while a transfer is unresolved.
    public static bool ValidProfile(string local,string library,AdapterCandidate? adapter=null)=>IndependentDatabaseInstallation.HasMarker(local,library)?IndependentDatabaseInstallation.AllowsSkin(local,library,adapter):ValidProfileCore(local,library,adapter,false);
    internal static bool ValidProfileCore(string local,string library,AdapterCandidate? adapter,bool database,bool snapshot=false){try{
        if(IndependentReadOnly.InspectCore(local,library,true,database,snapshot)!=IndependentReadOnlyState.Enrolled)return false;
        var a=Path.Combine(local,MarkerName);var b=Path.Combine(library,MarkerName);
        if(!Plain(a,false)||!Plain(b,false))return false;
        var bytes=File.ReadAllBytes(a);if(!bytes.SequenceEqual(File.ReadAllBytes(b)))return false;
        var record=JsonSerializer.Deserialize<Enrollment>(bytes);
        if(record is null||record.Mode!="OriginalSkinExperimental"||record.Utc==default||!AdapterCandidate.WellFormed(record.Adapter)||(adapter is not null&&!AdapterCandidate.WellFormed(adapter))||record.ReadEnrollmentSha256!=ControlledUpload.Hash(File.ReadAllBytes(Path.Combine(local,IndependentReadOnly.MarkerName))))return false;
        var evidence=Evidence(library);var mirrors=Witnesses(library);if(!Plain(evidence,true)||!Plain(mirrors,true))return false;
        var history=Path.Combine(local,HistoryName);var started=history+".started.json";
        var expected=new Dictionary<string,byte[]>(StringComparer.Ordinal);
        if(Held(history)||Held(started)){
            if(!Plain(history,true)||!Plain(started,false))return false;
            foreach(var path in Directory.EnumerateFileSystemEntries(history)){
                string name=Path.GetFileName(path);if(!name.EndsWith(".reservation.json",StringComparison.Ordinal))continue;
                if(!Plain(path,false)||!Regex.IsMatch(name,@"^attempt_[0-9a-f]{32}\.reservation\.json$",RegexOptions.CultureInvariant))return false;
                var raw=File.ReadAllBytes(path);using var doc=JsonDocument.Parse(raw);if(!AdapterCandidate.WellFormed(doc.RootElement.GetProperty("adapter").Deserialize<AdapterCandidate>()))return false;expected.Add(name,raw);
            }
            if(expected.Count==0)return false;
        }
        var witnesses=Directory.GetFileSystemEntries(mirrors);if(witnesses.Length!=expected.Count)return false;
        foreach(var path in witnesses)if(!Plain(path,false)||!expected.TryGetValue(Path.GetFileName(path),out var mirrored)||!File.ReadAllBytes(path).SequenceEqual(mirrored))return false;
        foreach(var path in Directory.EnumerateFileSystemEntries(evidence)){
            if(path==mirrors)continue;
            if(expected.Count==0||!Plain(path,false)||!Regex.IsMatch(Path.GetFileName(path),@"^physical_skin_(trial|review|request_recovery)_[0-9a-f]{32}\.zip(\.partial)?$",RegexOptions.CultureInvariant))return false;
        }
        return true;
    }catch{return false;}}
    public static bool Available(string local,string library,AdapterCandidate? adapter=null)=>ValidProfile(local,library,adapter)&&SkinHistory.Available(Path.Combine(local,HistoryName));
    public static bool CanAccess(AdapterCandidate? adapter=null){try{return Available(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,adapter);}catch{return false;}}
    public static bool ProfilePresent(AdapterCandidate? adapter=null){try{return ValidProfile(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,adapter);}catch{return false;}}
    // The common hardware lease is held by the caller; no link I/O occurs here.
    public static void Enable(string local,string library,AdapterCandidate adapter,bool confirmed){
        if(!confirmed||!Eligible(local,library)||string.IsNullOrWhiteSpace(adapter.Port)||string.IsNullOrWhiteSpace(adapter.Identity))throw new InvalidOperationException("A clean enrolled backup profile and explicit original-skin authorization are required.");
        var record=JsonSerializer.SerializeToUtf8Bytes(new Enrollment("OriginalSkinExperimental",ControlledUpload.Hash(File.ReadAllBytes(Path.Combine(local,IndependentReadOnly.MarkerName))),adapter,DateTimeOffset.UtcNow));
        Save(Path.Combine(local,MarkerName),record);Save(Path.Combine(library,MarkerName),record);Directory.CreateDirectory(Witnesses(library));
        if(!Available(local,library,adapter))throw new InvalidDataException("Independent skin enrollment incomplete; preserve both records.");
    }
    public static string Reserve(string local,string library,byte[] skin,AdapterCandidate adapter){
        if(!Available(local,library,adapter))throw new InvalidOperationException("Independent skin history is not available.");
        string folder=SkinHistory.Reserve(Path.Combine(local,HistoryName),skin,adapter);
        Save(Path.Combine(Witnesses(library),Path.GetFileName(folder)+".reservation.json"),File.ReadAllBytes(folder+".reservation.json"));
        if(!ValidProfile(local,library,adapter))throw new InvalidDataException("Independent witness mirror incomplete; no link access.");
        return folder;
    }
    // User-directed clear of a pending (unresolved) independent skin hold after a confirmed device reset.
    // Removes only the pending attempt reservation, its evidence folder and the mirrored witness. Sealed or
    // recovered records, enrollment markers and the database are never touched, and no failure evidence is archived.
    public static bool HasPendingHold(string local,string library){try{
        string history=Path.Combine(local,HistoryName);if(!Directory.Exists(history))return false;
        var names=Directory.GetFileSystemEntries(history).Select(Path.GetFileName).Where(n=>n is not null).Select(n=>n!).ToHashSet(StringComparer.Ordinal);
        foreach(var name in names){
            if(!name.EndsWith(".reservation.json",StringComparison.Ordinal))continue;
            string id=name[..^".reservation.json".Length];
            if(!Regex.IsMatch(id,@"^attempt_[0-9a-f]{32}$",RegexOptions.CultureInvariant))continue;
            if(!names.Contains(id)||names.Contains(id+".seal.json")||names.Contains(id+".recovery.json"))continue;
            return true;
        }
        return false;
    }catch{return false;}}
    public static bool ClearPendingHold(string local,string library){try{
        string history=Path.Combine(local,HistoryName),mirrors=Witnesses(library);if(!Directory.Exists(history))return false;
        bool cleared=false;
        foreach(var path in Directory.EnumerateFileSystemEntries(history).ToArray()){
            string name=Path.GetFileName(path);
            if(!name.EndsWith(".reservation.json",StringComparison.Ordinal))continue;
            string id=name[..^".reservation.json".Length];
            if(!Regex.IsMatch(id,@"^attempt_[0-9a-f]{32}$",RegexOptions.CultureInvariant))continue;
            if(File.Exists(Path.Combine(history,id+".seal.json"))||File.Exists(Path.Combine(history,id+".recovery.json")))continue;
            string folder=Path.Combine(history,id),witness=Path.Combine(mirrors,id+".reservation.json");
            if(Directory.Exists(folder))Directory.Delete(folder,true);
            File.Delete(path);
            if(File.Exists(witness))File.Delete(witness);
            cleared=true;
        }
        // An empty-but-started root is blocked by SkinHistory; return the profile to a clean, retryable state.
        if(cleared&&Directory.EnumerateFileSystemEntries(history).ToArray().Length==0){
            Directory.Delete(history);
            string started=history+".started.json";if(File.Exists(started))File.Delete(started);
        }
        return cleared;
    }catch{return false;}}
}
