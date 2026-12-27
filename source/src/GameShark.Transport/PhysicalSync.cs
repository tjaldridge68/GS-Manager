using System.IO.Compression;
using System.Text.Json;
using GameShark.Library;
namespace GameShark.Transport;

// Phase169: repeatable per-attempt sync; historical target gates retained for replay.
public enum PhysicalGuardState { Available, ReservedOrUncertain, NotWritten, Verified }
public sealed record PhysicalSyncResult(SyncResult Result,string? Archive,string? Warning,SessionBaseline? NextBaseline=null);
public static class PhysicalSync {
    public static string OriginalRoot {get {var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);if(string.IsNullOrWhiteSpace(local)||!Path.IsPathFullyQualified(local))throw new InvalidDataException("Missing local evidence directory");return Path.Combine(local,"GameSharkOnline","PhysicalWriteGuard");}}
    public static string Phase166Root=>Path.Combine(Path.GetDirectoryName(OriginalRoot)!,"PhysicalWriteGuard_Phase166");
    public static string Phase168Root=>Path.Combine(Path.GetDirectoryName(OriginalRoot)!,"PhysicalWriteGuard_Phase168");
    public static string Root=>Path.Combine(Path.GetDirectoryName(OriginalRoot)!,"PhysicalWriteHistory");
    public static PhysicalGuardState State(string root,string expectedTarget){
        // No lock removal API. Unfinished or ambiguous evidence fails closed.
        if(!Directory.Exists(root))return PhysicalGuardState.Available;
        var names=Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool sync=names.Contains("sync_attempt.lock"),write=names.Contains("physical_write.lock"),ok=names.Contains("physical_sync_verified.json"),no=names.Contains("physical_sync_not_written.json");
        if(sync&&write&&ok&&!no&&ValidTerminal(root,true,expectedTarget))return PhysicalGuardState.Verified;
        if(sync&&!write&&no&&!ok&&ValidTerminal(root,false,expectedTarget))return PhysicalGuardState.NotWritten;
        if(sync||write||ok||no)return PhysicalGuardState.ReservedOrUncertain;
        return PhysicalGuardState.Available;
    }
    static bool ValidTerminal(string root,bool verified,string expectedTarget){
        try{
            var result=JsonSerializer.Deserialize<SyncResult>(File.ReadAllBytes(Path.Combine(root,verified?"physical_sync_verified.json":"physical_sync_not_written.json")));
            using var reservation=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root,"sync_attempt.lock")));
            if(result is null||reservation.RootElement.GetProperty("replayOnly").GetBoolean()||reservation.RootElement.GetProperty("folder").GetString()!=result.Folder)return false;
            var fullRoot=Path.GetFullPath(root);var folder=Path.GetFullPath(result.Folder);
            if(Path.GetDirectoryName(folder)!=fullRoot)return false;
            if(!verified)return result.Status==SyncStatus.NotWritten&&File.Exists(Path.Combine(folder,"sync_failed.json"))&&!File.Exists(Path.Combine(folder,"upload_entered.json"));
            if(result.Status!=SyncStatus.Verified||result.VerificationFolder is null)return false;
            var observed=Path.GetFullPath(result.VerificationFolder);if(Path.GetDirectoryName(observed)!=folder)return false;
            using var certificate=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder,"verified_readback.json")));
            return !certificate.RootElement.GetProperty("replayOnly").GetBoolean()&&certificate.RootElement.GetProperty("sha256").GetString()==expectedTarget&&File.Exists(Path.Combine(observed,"completed.json"))&&ControlledUpload.Hash(File.ReadAllBytes(Path.Combine(observed,"database_complete.bin")))==expectedTarget;
        }catch{return false;}
    }
    // Phase190 migration lock removed per user directive (2026-12-24): a permanent ReservedOrUncertain is a lock
    // that can never release and blocks normal use after any failed process. Compute the real guard state from
    // disk instead: clean or absent is Available; any unfinished or ambiguous reservation fails closed.
    public static PhysicalGuardState CurrentState(){try{
        if(!Directory.Exists(Root))return PhysicalGuardState.Available;
        var names=Directory.EnumerateFileSystemEntries(Root).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool sync=names.Contains("sync_attempt.lock"),write=names.Contains("physical_write.lock"),ok=names.Contains("physical_sync_verified.json"),no=names.Contains("physical_sync_not_written.json");
        if(sync||write||ok||no)return PhysicalGuardState.ReservedOrUncertain;
        return PhysicalGuardState.Available;
    }catch{return PhysicalGuardState.ReservedOrUncertain;}}
    public static void RequireSingle(AdapterCandidate selected,DeviceInventory inventory){DeviceDiscovery.RequirePresent(selected,inventory);if(inventory.Candidates.Length!=1)throw new InvalidOperationException("Connect only the experimental adapter before each session.");}
    public static byte[] RequireEditableTarget(CartridgeWorkspace workspace){
        if(!workspace.Ready||workspace.IsPreview||workspace.HasProvisionalMetadata||!workspace.Dirty)throw new InvalidDataException("A dirty live readback without preview metadata is required.");
        var target=workspace.SyncTarget();var db=new NativeDatabase(target);
        if(db.Games.Count>255||db.Cheats.Count>NativeDatabase.TableLimit||target.SequenceEqual(workspace.Last))throw new InvalidDataException("Invalid or unchanged native target.");return target;
    }
    public static PhysicalSyncResult Run(CartridgeWorkspace workspace,UploadAuthorization authorization,SessionBaseline session,Func<SyncStage,bool> resetConfirmed,Action<SyncProgress>? progress=null){
        var target=RequireEditableTarget(workspace);session.Require(workspace,authorization.Adapter);
        if(authorization.BaselineSha256!=ControlledUpload.Hash(workspace.Last)||authorization.TargetSha256!=ControlledUpload.Hash(target)||authorization.Consent!=ControlledUpload.ConsentText(authorization))throw new InvalidDataException("Exact write consent required.");
        using var lease=RepeatableHistory.Acquire(Root);
        bool independent=IndependentDatabaseInstallation.HasMarker();
        if(independent?!IndependentDatabaseInstallation.CanAccess(authorization.Adapter):CurrentState()!=PhysicalGuardState.Available)throw new InvalidOperationException("A previous physical attempt requires recovery review.");
        RequireSingle(authorization.Adapter,DeviceDiscovery.Scan());
        string root=independent?IndependentDatabaseInstallation.Reserve(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,authorization):RepeatableHistory.Reserve(Root);
        bool Ready(SyncStage stage){if(!resetConfirmed(stage))return false;if(independent?!IndependentDatabaseInstallation.ActiveReservation(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,root,authorization):!ReviewedRecovery.MatchesAll(OriginalRoot,Phase166Root,Phase168Root))throw new InvalidDataException("Reviewed prior evidence changed.");RequireSingle(authorization.Adapter,DeviceDiscovery.Scan());return true;}
        IByteTransport Open(SyncStage stage){if(stage==SyncStage.BeforeUpload)throw new InvalidOperationException("Upload uses the private serial path.");if(independent&&!IndependentDatabaseInstallation.ActiveReservation(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,root,authorization))throw new InvalidDataException("Independent database reservation changed before readback.");RequireSingle(authorization.Adapter,DeviceDiscovery.Scan());return OperatingSystem.IsLinux()?SerialReadTransport.OpenBufferedBackup(authorization.Adapter,false):new SerialReadTransport(authorization.Adapter,false);}
        var result=SyncCoordinator.Run(root,workspace,authorization,Ready,Open,Thread.Sleep,true,progress,session);
        string? archive=null,warning=null;SessionBaseline? next=null;
        try{
            string? terminal=result.Status==SyncStatus.Verified?"physical_sync_verified.json":result.Status==SyncStatus.NotWritten?"physical_sync_not_written.json":null;
            if(terminal is not null){var bytes=JsonSerializer.SerializeToUtf8Bytes(result);using(var f=new FileStream(Path.Combine(root,terminal),FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(bytes);f.Flush(true);}RepeatableHistory.Seal(root);
                if(result.Status==SyncStatus.Verified)next=SessionBaseline.FromCompletedRead(new ReadbackResult(result.VerificationFolder!,null,workspace.Last,null,null),authorization.Adapter,workspace.LoadedAt!.Value);
                else next=session;
            }
        }catch(Exception e){warning="Persistent terminal status or session receipt could not be saved: "+e.Message;}
        try{var path=Path.Combine(independent?IndependentDatabaseInstallation.EvidenceRoot:Path.GetDirectoryName(Root)!,"physical_sync_evidence_"+Guid.NewGuid().ToString("N")+".zip");ZipFile.CreateFromDirectory(root,path+".partial",CompressionLevel.Optimal,true);using(var zip=ZipFile.Open(path+".partial",ZipArchiveMode.Update)){foreach(var suffix in new[]{".reservation.json",".seal.json"})if(File.Exists(root+suffix))zip.CreateEntryFromFile(root+suffix,Path.GetFileName(root+suffix));}File.Move(path+".partial",path);archive=path;}
        catch(Exception e){warning=(warning is null?"":warning+"\n")+"Evidence ZIP failed; use folder "+root+": "+e.Message;}
        return new(result,archive,warning,next);
    }
}
