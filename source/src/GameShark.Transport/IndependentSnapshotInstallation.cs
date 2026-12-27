using System.Text.Json;
using System.Text.RegularExpressions;
namespace GameShark.Transport;

// Experimental independent snapshot restore: separate opt-in and mirrored witnesses.
// The caller holds the common hardware lease; this class never opens a port.
public static class IndependentSnapshotInstallation {
    public const string MarkerName="independent_snapshot_Phase220.json",HistoryName="IndependentSnapshotHistory_Phase220",AttemptsName="IndependentSnapshotAttempts_Phase220",EvidenceName="IndependentSnapshot";
    public static string HistoryRoot=>History(IndependentReadOnly.LocalRoot);
    public static string AttemptsRoot=>Attempts(IndependentReadOnly.LocalRoot);
    public static string EvidenceRoot=>Evidence(IndependentReadOnly.LibraryRoot);
    public sealed record Enrollment(string Mode,string DatabaseEnrollmentSha256,AdapterCandidate Adapter,DateTimeOffset Utc);
    static string History(string local)=>Path.Combine(local,HistoryName);
    static string Attempts(string local)=>Path.Combine(local,AttemptsName);
    static string Evidence(string library)=>Path.Combine(library,"Evidence",EvidenceName);
    static string Mirrors(string library)=>Path.Combine(Evidence(library),"Witnesses");
    static bool Held(string path)=>SnapshotRestoreHold.Held(path);
    static bool Plain(string path,bool dir){var a=File.GetAttributes(path);return (a&FileAttributes.ReparsePoint)==0&&((a&FileAttributes.Directory)!=0)==dir;}
    static void Save(string path,byte[] data){using var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);f.Write(data);f.Flush(true);}
    static bool Id(string n)=>Regex.IsMatch(n,@"^restore_session_physical_[0-9a-f]{32}$",RegexOptions.CultureInvariant);
    public static bool HasMarker(string local,string library)=>Held(Path.Combine(local,MarkerName))||Held(Path.Combine(library,MarkerName));
    public static bool HasMarker(){try{return HasMarker(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot);}catch{return true;}}
    public static bool Eligible(string local,string library,AdapterCandidate adapter){try{return !HasMarker(local,library)&&!Held(Evidence(library))&&!Held(History(local))&&!Held(Attempts(local))&&IndependentDatabaseInstallation.Available(local,library,adapter);}catch{return false;}}
    public static void Enable(string local,string library,AdapterCandidate adapter,bool confirmed){
        if(!confirmed||!AdapterCandidate.WellFormed(adapter)||!Eligible(local,library,adapter))throw new InvalidOperationException("A resolved independent database profile and explicit snapshot authorization are required.");
        var data=JsonSerializer.SerializeToUtf8Bytes(new Enrollment("SnapshotExperimental",ControlledUpload.Hash(File.ReadAllBytes(Path.Combine(local,IndependentDatabaseInstallation.MarkerName))),adapter,DateTimeOffset.UtcNow));
        Save(Path.Combine(local,MarkerName),data);Save(Path.Combine(library,MarkerName),data);Directory.CreateDirectory(Mirrors(library));Directory.CreateDirectory(History(local));Directory.CreateDirectory(Attempts(local));
        if(!Available(local,library,adapter))throw new InvalidDataException("Independent snapshot authorization incomplete; preserve records.");
    }
    // Does not require other histories to be sealed: their own operations may be active.
    static bool ValidProfile(string local,string library,AdapterCandidate? adapter=null){try{
        if(!IndependentDatabaseInstallation.ValidProfileCore(local,library,adapter,true))return false;
        string a=Path.Combine(local,MarkerName),b=Path.Combine(library,MarkerName);
        if(!Plain(a,false)||!Plain(b,false))return false;var raw=File.ReadAllBytes(a);if(!raw.SequenceEqual(File.ReadAllBytes(b)))return false;
        var record=JsonSerializer.Deserialize<Enrollment>(raw);
        if(record is null||record.Mode!="SnapshotExperimental"||record.Utc==default||!AdapterCandidate.WellFormed(record.Adapter)||(adapter is not null&&!AdapterCandidate.WellFormed(adapter))||record.DatabaseEnrollmentSha256!=ControlledUpload.Hash(File.ReadAllBytes(Path.Combine(local,IndependentDatabaseInstallation.MarkerName))))return false;
        string history=History(local),attempts=Attempts(local),evidence=Evidence(library),mirrors=Mirrors(library);
        if(!Plain(history,true)||!Plain(attempts,true)||!Plain(evidence,true)||!Plain(mirrors,true))return false;
        var expected=new Dictionary<string,byte[]>(StringComparer.Ordinal);
        foreach(var hold in Directory.EnumerateFileSystemEntries(history)){
            string id=Path.GetFileName(hold);if(!Id(id)||!Plain(hold,true))return false;
            string marker=Path.Combine(hold,"reservation.json"),folder=Path.Combine(attempts,id),witness=Path.Combine(folder,"repeatable_reservation.json");
            if(!Plain(folder,true)||!Plain(marker,false)||!Plain(witness,false))return false;
            var bytes=File.ReadAllBytes(marker);if(!bytes.SequenceEqual(File.ReadAllBytes(witness)))return false;
            using var doc=JsonDocument.Parse(bytes);var w=doc.RootElement;
            if(!AdapterCandidate.WellFormed(w.GetProperty("adapter").Deserialize<AdapterCandidate>())||!w.GetProperty("physical").GetBoolean()||Path.GetFullPath(w.GetProperty("folder").GetString()!)!=Path.GetFullPath(folder)||w.GetProperty("utc").GetDateTimeOffset()==default)return false;
            _=TransferIdentity.Parse(w.GetProperty("transferIdentity").GetString());
            if(Held(Path.Combine(hold,"seal.json"))){var terminal=JsonSerializer.Deserialize<SnapshotRestoreSessionResult>(File.ReadAllBytes(Path.Combine(folder,"session_result.json")));if(terminal is null||!terminal.PhysicalVerified)return false;}
            expected.Add(id+".reservation.json",bytes);
        }
        foreach(var folder in Directory.EnumerateFileSystemEntries(attempts)){
            string id=Path.GetFileName(folder);if(!Id(id)||!Plain(folder,true))return false;
            if(!expected.ContainsKey(id+".reservation.json")&&(Held(Path.Combine(folder,"repeatable_reservation.json"))||Held(Path.Combine(folder,"upload_usb_trace.txt"))||Held(Path.Combine(folder,"gpio_trace.bin"))))return false;
        }
        var witnesses=Directory.GetFileSystemEntries(mirrors);if(witnesses.Length!=expected.Count)return false;
        foreach(var path in witnesses)if(!Plain(path,false)||!expected.TryGetValue(Path.GetFileName(path),out var mirror)||!File.ReadAllBytes(path).SequenceEqual(mirror))return false;
        foreach(var path in Directory.EnumerateFileSystemEntries(evidence)){
            if(path==mirrors)continue;
            if(!Plain(path,false)||!Regex.IsMatch(Path.GetFileName(path),@"^physical_snapshot_(restore|request_recovery)_[0-9a-f]{32}\.zip(\.partial)?$",RegexOptions.CultureInvariant))return false;
        }
        return true;
    }catch{return false;}}
    // Used by the existing database/skin gates, without recursively evaluating them.
    internal static bool AllowsDatabase(string local,string library,AdapterCandidate? adapter)=>ValidProfile(local,library,adapter)&&RepeatableSnapshotHistory.Available(History(local),Attempts(local));
    static bool OtherHistories(string local)=>RepeatableHistory.State(Path.Combine(local,IndependentDatabaseInstallation.HistoryName))==PhysicalGuardState.Available&&SkinHistory.Available(Path.Combine(local,IndependentSkinInstallation.HistoryName));
    public static bool Available(string local,string library,AdapterCandidate? adapter=null)=>AllowsDatabase(local,library,adapter)&&OtherHistories(local);
    public static bool CanAccess(AdapterCandidate? adapter=null){try{return Available(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,adapter);}catch{return false;}}
    public static string Reserve(string local,string library,string folder,AdapterCandidate adapter,string targetHash,byte[] identity){
        if(!Available(local,library,adapter))throw new InvalidOperationException("Independent snapshot history unavailable.");
        string hold=RepeatableSnapshotHistory.ReserveIndependent(History(local),Attempts(local),folder,adapter,targetHash,identity);
        Save(Path.Combine(Mirrors(library),Path.GetFileName(hold)+".reservation.json"),File.ReadAllBytes(Path.Combine(hold,"reservation.json")));
        if(!ActiveReservation(local,library,hold,folder,adapter,targetHash))throw new InvalidDataException("Independent snapshot reservation or mirror incomplete; no link access.");return hold;
    }
    public static bool ActiveReservation(string local,string library,string hold,string folder,AdapterCandidate adapter,string targetHash){try{
        if(Path.GetFullPath(Path.GetDirectoryName(hold)!)!=Path.GetFullPath(History(local))||Path.GetFullPath(Path.GetDirectoryName(folder)!)!=Path.GetFullPath(Attempts(local))||Path.GetFileName(hold)!=Path.GetFileName(folder))return false;
        return ValidProfile(local,library,adapter)&&OtherHistories(local)&&RepeatableSnapshotHistory.OnlyPendingIndependent(History(local),Attempts(local),folder)&&RepeatableSnapshotHistory.PendingMatches(hold,folder,adapter,targetHash);
    }catch{return false;}}
    public static RepeatableSnapshotHistory.SnapshotRequestCandidate? FindRecovery(string local,string library,AdapterCandidate adapter){try{
        if(!ValidProfile(local,library,adapter)||!OtherHistories(local))return null;
        return RepeatableSnapshotHistory.FindSnapshotRequestRecovery(History(local),Attempts(local),adapter);
    }catch{return null;}}
    public static string Recover(string local,string library,RepeatableSnapshotHistory.SnapshotRequestCandidate consent,bool reset){
        if(!reset||FindRecovery(local,library,consent.Adapter)!=consent)throw new InvalidOperationException("Independent snapshot recovery candidate changed or reset declined.");
        string archive=RepeatableSnapshotHistory.RecoverSnapshotRequest(History(local),Attempts(local),consent,true,Evidence(library));if(!Available(local,library,consent.Adapter))throw new InvalidDataException("Independent recovery evidence incomplete.");return archive;
    }
    // User-directed clear of a pending (unresolved) independent snapshot hold after a confirmed device reset.
    // Removes only the pending reservation, its attempt evidence and the mirrored witness. Sealed or recovered
    // records, enrollment markers and the database are never touched, and no failure evidence is archived.
    public static bool HasPendingHold(string local,string library){try{
        string history=History(local);if(!Directory.Exists(history))return false;
        foreach(var hold in Directory.EnumerateDirectories(history)){
            string id=Path.GetFileName(hold);if(!Id(id)||!Plain(hold,true))continue;
            var names=Directory.GetFileSystemEntries(hold).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
            if(names.SetEquals(new[]{"reservation.json"}))return true;
        }
        return false;
    }catch{return false;}}
    public static bool ClearPendingHold(string local,string library){try{
        string history=History(local),attempts=Attempts(local),mirrors=Mirrors(library);if(!Directory.Exists(history))return false;
        bool cleared=false;
        foreach(var hold in Directory.EnumerateDirectories(history).ToArray()){
            string id=Path.GetFileName(hold);if(!Id(id)||!Plain(hold,true))continue;
            var names=Directory.GetFileSystemEntries(hold).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
            if(!names.SetEquals(new[]{"reservation.json"}))continue;
            string attempt=Path.Combine(attempts,id),witness=Path.Combine(mirrors,id+".reservation.json");
            Directory.Delete(hold,true);
            if(Directory.Exists(attempt))Directory.Delete(attempt,true);
            if(File.Exists(witness))File.Delete(witness);
            cleared=true;
        }
        return cleared;
    }catch{return false;}}
    // Independent uploads require a completed backup from this invocation, with exact identity and packets.
    public static void RequireBackup(SnapshotBackupResult? backup,AdapterCandidate adapter,byte[] identity){
        if(backup is null||!backup.Success||backup.ArchiveWarning is not null||backup.Archive is null||!Plain(backup.Archive,false)||!Plain(backup.Folder,true))throw new InvalidDataException("Fresh complete snapshot backup and archive required.");
        byte[] native=backup.Native!;SnapshotRestoreProtocol.ValidateTarget(native);
        if(Held(Path.Combine(backup.Folder,"session_failed.txt"))||Held(Path.Combine(backup.Folder,"failed.json"))||Directory.GetDirectories(backup.Folder).Length!=0||!File.ReadLines(Path.Combine(backup.Folder,"usb_trace.txt")).Last().Equals("RX 47420202000CFF",StringComparison.Ordinal))throw new InvalidDataException("Incomplete snapshot backup evidence.");
        using var session=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(backup.Folder,"session.json")));using var completed=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(backup.Folder,"completed.json")));var c=completed.RootElement;
        if(session.RootElement.GetProperty("identity").GetString()!=adapter.Port+" | "+adapter.Identity||!c.GetProperty("readOnly").GetBoolean()||!c.GetProperty("idleConfirmed").GetBoolean()||c.GetProperty("packets").GetInt32()!=225||c.GetProperty("acks").GetInt32()!=225||c.GetProperty("sha256").GetString()!=ControlledUpload.Hash(native)||!native.AsSpan(4,15).SequenceEqual(identity)||!File.ReadAllBytes(Path.Combine(backup.Folder,"snapshot_complete.gbs")).SequenceEqual(native))throw new InvalidDataException("Snapshot backup identity or result differs.");
        var packets=new List<byte[]>();for(int i=0;i<225;i++){packets.Add(File.ReadAllBytes(Path.Combine(backup.Folder,$"packet_{i:D3}.bin")));var ack=File.ReadAllBytes(Path.Combine(backup.Folder,$"ack_{i:D3}.bin"));if(ack.Length!=12||Wire.VerifyCapture(0xce,ack[5],ack)!=0)throw new InvalidDataException("Snapshot backup ACK differs.");}
        if(!SnapshotReader.Reconstruct(packets).SequenceEqual(native))throw new InvalidDataException("Snapshot backup reconstruction differs.");
        using var zip=System.IO.Compression.ZipFile.OpenRead(backup.Archive);string prefix=Path.GetFileName(backup.Folder)+"/";var files=Directory.GetFiles(backup.Folder);if(zip.Entries.Count!=files.Length||zip.Entries.Select(e=>e.FullName).Distinct(StringComparer.Ordinal).Count()!=files.Length)throw new InvalidDataException("Backup archive entries differ.");foreach(var file in files){var entry=zip.GetEntry(prefix+Path.GetFileName(file))??throw new InvalidDataException("Missing archived backup evidence.");using var stream=entry.Open();using var ms=new MemoryStream();stream.CopyTo(ms);if(!ms.ToArray().SequenceEqual(File.ReadAllBytes(file)))throw new InvalidDataException("Archived backup evidence differs.");}
    }
}
