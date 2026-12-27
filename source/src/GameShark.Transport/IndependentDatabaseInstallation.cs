using System.Text.Json;
using System.Text.RegularExpressions;
namespace GameShark.Transport;

// Phase219 staged experimental opt-in after independent skin enrollment. Shared global lease.
// The database sender and coordinator are unchanged; only the guarded entry is generalized.
public static class IndependentDatabaseInstallation {
    public const string MarkerName="independent_database_Phase219.json";
    public const string HistoryName="IndependentDatabaseHistory_Phase219";
    public const string EvidenceName="IndependentDatabase";
    public static string HistoryRoot=>History(IndependentReadOnly.LocalRoot);
    public static string EvidenceRoot=>Evidence(IndependentReadOnly.LibraryRoot);
    public sealed record Enrollment(string Mode,string SkinEnrollmentSha256,AdapterCandidate Adapter,DateTimeOffset Utc);
    static string History(string local)=>Path.Combine(local,HistoryName);
    static string Evidence(string library)=>Path.Combine(library,"Evidence",EvidenceName);
    static string Mirrors(string library)=>Path.Combine(Evidence(library),"Witnesses");
    static bool Held(string path)=>SnapshotRestoreHold.Held(path);
    static bool Plain(string path,bool dir){var a=File.GetAttributes(path);return (a&FileAttributes.ReparsePoint)==0&&((a&FileAttributes.Directory)!=0)==dir;}
    static void Save(string path,byte[] data){using var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);f.Write(data);f.Flush(true);}
    public static bool HasMarker(string local,string library)=>Held(Path.Combine(local,MarkerName))||Held(Path.Combine(library,MarkerName));
    public static bool HasMarker(){try{return HasMarker(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot);}catch{return true;}}
    public static bool Eligible(string local,string library,AdapterCandidate adapter){try{return !HasMarker(local,library)&&!Held(Evidence(library))&&IndependentSkinInstallation.Available(local,library,adapter);}catch{return false;}}
    public static void Enable(string local,string library,AdapterCandidate adapter,bool confirmed){
        if(!confirmed||!AdapterCandidate.WellFormed(adapter)||!Eligible(local,library,adapter))throw new InvalidOperationException("A resolved independent original-skin profile and explicit database authorization are required.");
        var data=JsonSerializer.SerializeToUtf8Bytes(new Enrollment("DatabaseExperimental",ControlledUpload.Hash(File.ReadAllBytes(Path.Combine(local,IndependentSkinInstallation.MarkerName))),adapter,DateTimeOffset.UtcNow));
        Save(Path.Combine(local,MarkerName),data);Save(Path.Combine(library,MarkerName),data);Directory.CreateDirectory(Mirrors(library));
        if(!Available(local,library,adapter))throw new InvalidDataException("Independent database authorization incomplete; preserve records.");
    }
    // Base profile can be validated while its single active reservation is held. No I/O.
    public static bool ValidProfile(string local,string library,AdapterCandidate? adapter=null)=>IndependentSnapshotInstallation.HasMarker(local,library)?IndependentSnapshotInstallation.AllowsDatabase(local,library,adapter):ValidProfileCore(local,library,adapter,false);
    internal static bool ValidProfileCore(string local,string library,AdapterCandidate? adapter,bool snapshot){try{
        if(!IndependentSkinInstallation.ValidProfileCore(local,library,adapter,true,snapshot))return false;
        string a=Path.Combine(local,MarkerName),b=Path.Combine(library,MarkerName);
        if(!Plain(a,false)||!Plain(b,false))return false;
        var raw=File.ReadAllBytes(a);if(!raw.SequenceEqual(File.ReadAllBytes(b)))return false;
        var record=JsonSerializer.Deserialize<Enrollment>(raw);
        if(record is null||record.Mode!="DatabaseExperimental"||record.Utc==default||!AdapterCandidate.WellFormed(record.Adapter)||(adapter is not null&&!AdapterCandidate.WellFormed(adapter))||record.SkinEnrollmentSha256!=ControlledUpload.Hash(File.ReadAllBytes(Path.Combine(local,IndependentSkinInstallation.MarkerName))))return false;
        // The validated skin enrollment hash links the profiles; enrollment endpoints may differ.
        string history=History(local),started=history+".started.json",evidence=Evidence(library),mirrors=Mirrors(library);
        if(!Plain(evidence,true)||!Plain(mirrors,true))return false;
        var expected=new Dictionary<string,byte[]>(StringComparer.Ordinal);
        if(Held(history)||Held(started)){
            if(!Plain(history,true)||!Plain(started,false)||File.ReadAllText(started)!="Phase219 independent database history")return false;
            foreach(var path in Directory.EnumerateFileSystemEntries(history)){
                string name=Path.GetFileName(path);if(!name.EndsWith(".reservation.json",StringComparison.Ordinal))continue;
                if(!Plain(path,false)||!Regex.IsMatch(name,@"^attempt_[0-9a-f]{32}\.reservation\.json$",RegexOptions.CultureInvariant))return false;
                var bytes=File.ReadAllBytes(path);using var doc=JsonDocument.Parse(bytes);var w=doc.RootElement;string id=name[..^17];
                if(w.GetProperty("attempt").GetString()!=id||w.GetProperty("utc").GetDateTimeOffset()==default)return false;
                var auth=w.GetProperty("authorization").Deserialize<UploadAuthorization>();if(auth is null||!AdapterCandidate.WellFormed(auth.Adapter)||auth.Consent!=ControlledUpload.ConsentText(auth))return false;
                string attempt=Path.Combine(history,id),sync=Path.Combine(attempt,"sync_attempt.lock");
                if(!Plain(attempt,true))return false;
                if(Held(sync)){if(!Plain(sync,false))return false;using var s=JsonDocument.Parse(File.ReadAllBytes(sync));if(s.RootElement.GetProperty("authorization").Deserialize<UploadAuthorization>()!=auth||s.RootElement.GetProperty("replayOnly").GetBoolean())return false;}
                expected.Add(name,bytes);
            }
            if(expected.Count==0)return false;
        }
        var witnesses=Directory.GetFileSystemEntries(mirrors);if(witnesses.Length!=expected.Count)return false;
        foreach(var path in witnesses)if(!Plain(path,false)||!expected.TryGetValue(Path.GetFileName(path),out var mirror)||!File.ReadAllBytes(path).SequenceEqual(mirror))return false;
        foreach(var path in Directory.EnumerateFileSystemEntries(evidence)){
            if(path==mirrors)continue;
            if(expected.Count==0||!Plain(path,false)||!Regex.IsMatch(Path.GetFileName(path),@"^physical_(sync_evidence|database_request_recovery)_[0-9a-f]{32}\.zip(\.partial)?$",RegexOptions.CultureInvariant))return false;
        }
        return true;
    }catch{return false;}}
    // Skin completion/recovery may proceed only if all database attempts are resolved.
    internal static bool AllowsSkin(string local,string library,AdapterCandidate? adapter)=>ValidProfile(local,library,adapter)&&RepeatableHistory.State(History(local))==PhysicalGuardState.Available;
    public static bool Available(string local,string library,AdapterCandidate? adapter=null)=>AllowsSkin(local,library,adapter)&&SkinHistory.Available(Path.Combine(local,IndependentSkinInstallation.HistoryName));
    public static bool CanAccess(AdapterCandidate? adapter=null){try{return Available(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,adapter);}catch{return false;}}
    public static string Reserve(string local,string library,UploadAuthorization authorization){
        if(!Available(local,library,authorization.Adapter)||authorization.Consent!=ControlledUpload.ConsentText(authorization))throw new InvalidOperationException("Independent database history or exact authorization unavailable.");
        var history=History(local);if(!Directory.Exists(history)){Save(history+".started.json",System.Text.Encoding.UTF8.GetBytes("Phase219 independent database history"));Directory.CreateDirectory(history);}
        var folder=RepeatableHistory.Reserve(history,authorization);string mirror=Path.Combine(Mirrors(library),Path.GetFileName(folder)+".reservation.json");Save(mirror,File.ReadAllBytes(folder+".reservation.json"));
        if(!ActiveReservation(local,library,folder,authorization))throw new InvalidDataException("Independent database reservation or mirror incomplete; no link access.");return folder;
    }
    public static bool ActiveReservation(string local,string library,string folder,UploadAuthorization authorization){try{
        var history=History(local);if(Path.GetDirectoryName(Path.GetFullPath(folder))!=Path.GetFullPath(history)||!ValidProfile(local,library,authorization.Adapter)||!SkinHistory.Available(Path.Combine(local,IndependentSkinInstallation.HistoryName))||!RepeatableHistory.OnlyPending(history,Path.GetFileName(folder)))return false;
        using var d=JsonDocument.Parse(File.ReadAllBytes(folder+".reservation.json"));return d.RootElement.GetProperty("authorization").Deserialize<UploadAuthorization>()==authorization;
    }catch{return false;}}
    public static RepeatableHistory.DatabaseRequestCandidate? FindRecovery(string local,string library,AdapterCandidate adapter){try{
        if(!ValidProfile(local,library,adapter)||!SkinHistory.Available(Path.Combine(local,IndependentSkinInstallation.HistoryName)))return null;
        return RepeatableHistory.FindDatabaseRequestRecovery(History(local),adapter);
    }catch{return null;}}
    public static string Recover(string local,string library,RepeatableHistory.DatabaseRequestCandidate consent,bool reset){
        if(!reset||FindRecovery(local,library,consent.Adapter)!=consent)throw new InvalidOperationException("Independent database recovery candidate changed or reset declined.");
        string archive=RepeatableHistory.RecoverDatabaseRequest(History(local),consent,true,Evidence(library));if(!Available(local,library,consent.Adapter))throw new InvalidDataException("Independent recovery evidence incomplete.");return archive;
    }
    // User-directed clear of a pending (unresolved) independent database hold after a confirmed device reset.
    // Removes only the pending attempt reservation, its evidence folder and the mirrored witness. Sealed or
    // recovered records, enrollment markers and the database are never touched, and no failure evidence is archived.
    public static bool HasPendingHold(string local,string library){try{
        string history=History(local);if(!Directory.Exists(history))return false;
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
        string history=History(local),mirrors=Mirrors(library);if(!Directory.Exists(history))return false;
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
        // An empty-but-started root is blocked by the profile gate; return it to a clean, retryable state.
        if(cleared&&Directory.EnumerateFileSystemEntries(history).ToArray().Length==0){
            Directory.Delete(history);
            string started=history+".started.json";if(File.Exists(started))File.Delete(started);
        }
        return cleared;
    }catch{return false;}}
}
