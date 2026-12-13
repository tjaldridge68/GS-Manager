using System.Text.Json;
using GameShark.Library;
namespace GameShark.Transport;

public enum SyncStage { BeforeFreshRead, BeforeUpload, BeforeVerification }
public sealed record SyncProgress(SyncStage Stage,int Packets,bool WaitingForReset,bool UsesSessionBaseline=false){
    public int TotalPackets=>128*((int)Stage-(UsesSessionBaseline?1:0))+Packets;
}
public enum SyncStatus { NotWritten, RecoveryRequired, Verified }
public sealed record SyncResult(SyncStatus Status,string Folder,string? FreshFolder,string? UploadFolder,string? VerificationFolder,string? Error);

// Shared coordinator. Physical access is only through the per-attempt guarded wrapper.
public static class SyncCoordinator {
    public static SyncResult RunReplay(string root,CartridgeWorkspace workspace,UploadAuthorization authorization,
        Func<SyncStage,bool> resetConfirmed,Func<SyncStage,IByteTransport> open,Action<int> wait,Action<SyncProgress>? progress=null)=>Run(root,workspace,authorization,resetConfirmed,open,wait,false,progress);
    public static SyncResult RunReplayFromSession(string root,CartridgeWorkspace workspace,UploadAuthorization authorization,SessionBaseline session,
        Func<SyncStage,bool> resetConfirmed,Func<SyncStage,IByteTransport> open,Action<int> wait,Action<SyncProgress>? progress=null)=>Run(root,workspace,authorization,resetConfirmed,open,wait,false,progress,session);
    internal static SyncResult Run(string root,CartridgeWorkspace workspace,UploadAuthorization authorization,
        Func<SyncStage,bool> resetConfirmed,Func<SyncStage,IByteTransport> open,Action<int> wait,bool physical,Action<SyncProgress>? progress=null,SessionBaseline? session=null){
        if(!workspace.Ready||workspace.IsPreview||workspace.HasProvisionalMetadata||!workspace.Dirty)
            throw new InvalidDataException("A dirty live workspace with verified metadata is required.");
        var baseline=workspace.Last;var draft=workspace.Pending;var target=workspace.SyncTarget();var loadedAt=workspace.LoadedAt;
        if(ControlledUpload.Hash(baseline)!=authorization.BaselineSha256||ControlledUpload.Hash(target)!=authorization.TargetSha256||
            authorization.Consent!=ControlledUpload.ConsentText(authorization)||baseline.SequenceEqual(target))
            throw new InvalidDataException("Sync authorization does not match the current baseline and target.");
        if(physical&&session is null)throw new InvalidDataException("Current session baseline required.");
        session?.Require(workspace,authorization.Adapter);
        root=Path.GetFullPath(root);Directory.CreateDirectory(root);
        string folder=Path.Combine(root,"sync_"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        void Save(string path,byte[] bytes){using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(bytes);f.Flush(true);}if(!File.ReadAllBytes(path).SequenceEqual(bytes))throw new IOException("Sync evidence disk mismatch");}
        void Record(string name,object data)=>Save(Path.Combine(folder,name),JsonSerializer.SerializeToUtf8Bytes(data));
        Save(Path.Combine(root,"sync_attempt.lock"),JsonSerializer.SerializeToUtf8Bytes(new{folder,authorization,replayOnly=!physical,utc=DateTimeOffset.UtcNow}));
        Save(Path.Combine(folder,"last.bin"),baseline);Save(Path.Combine(folder,"pending.bin"),draft);Save(Path.Combine(folder,"target.bin"),target);
        string? freshFolder=null,uploadFolder=null,verificationFolder=null;bool uploadEntered=false;
        void RequireUnchanged(){if(!workspace.Ready||workspace.IsPreview||workspace.HasProvisionalMetadata||!workspace.Dirty||workspace.LoadedAt!=loadedAt||!workspace.Last.SequenceEqual(baseline)||!workspace.Pending.SequenceEqual(draft)||!workspace.SyncTarget().SequenceEqual(target))throw new InvalidDataException("Workspace changed during synchronization; review required.");}
        void Notify(SyncStage stage,int packets,bool waiting=false){try{progress?.Invoke(new(stage,packets,waiting,session is not null));}catch{/* observer never controls protocol */}}
        void Reset(SyncStage stage){Notify(stage,0,true);if(!resetConfirmed(stage))throw new InvalidOperationException("Reset/readiness not confirmed: "+stage);Record("reset_"+stage+".json",new{stage,replayOnly=!physical,utc=DateTimeOffset.UtcNow});Notify(stage,0);}
        byte[] Read(SyncStage stage,out string evidence){var result=ReadbackAttempt.Run(folder,authorization.Adapter.Port+" | "+authorization.Adapter.Identity,()=>open(stage),wait,n=>Notify(stage,n));evidence=result.Folder;
            if(!result.Success||result.Database is null)throw new InvalidDataException("Independent read failed: "+result.Error);
            if(!File.Exists(Path.Combine(evidence,"completed.json"))||!File.ReadAllBytes(Path.Combine(evidence,"database_complete.bin")).SequenceEqual(result.Database))throw new InvalidDataException("Independent read evidence incomplete");
            _=new NativeDatabase(result.Database);return result.Database;}
        try{
            byte[] fresh;
            if(session is null){
                Reset(SyncStage.BeforeFreshRead);RequireUnchanged();
                fresh=Read(SyncStage.BeforeFreshRead,out freshFolder);
                if(!fresh.SequenceEqual(baseline))throw new InvalidDataException("Fresh readback differs from Last Readback; no upload attempted.");
                Record("fresh_matches.json",new{freshFolder,sha256=ControlledUpload.Hash(fresh)});
            }else{
                session.Require(workspace,authorization.Adapter);
                freshFolder=session.Preserve(Path.Combine(folder,"initial_readback"));
                fresh=File.ReadAllBytes(Path.Combine(freshFolder,"database_complete.bin"));
                Record("session_baseline.json",new{freshFolder,loadedAt,sha256=ControlledUpload.Hash(fresh),duplicateRead=false,assumption="No cartridge changes since initial read",replayOnly=!physical});
            }
            Reset(SyncStage.BeforeUpload);RequireUnchanged();session?.Require(workspace,authorization.Adapter);
            // Once entering the controlled sender, treat any exception as uncertain.
            Record("upload_entered.json",new{authorization.TargetSha256});uploadEntered=true;
            var upload=physical?ControlledUpload.RunPhysical(root,authorization,baseline,fresh,target,n=>Notify(SyncStage.BeforeUpload,n)):ControlledUpload.RunReplay(Path.Combine(folder,"write"),authorization,baseline,fresh,target,()=>open(SyncStage.BeforeUpload),wait,n=>Notify(SyncStage.BeforeUpload,n));
            uploadFolder=upload.Folder;
            if(!upload.AcceptedRequiresReadback)throw new InvalidDataException("Upload not confirmed; recovery review required: "+upload.Error);
            Reset(SyncStage.BeforeVerification);
            var observed=Read(SyncStage.BeforeVerification,out verificationFolder);
            if(!observed.SequenceEqual(target))throw new InvalidDataException("Independent post-write readback differs from target; recovery review required.");
            RequireUnchanged();
            // Durable evidence precedes the in-memory baseline commit. This is a
            // replay result only when physical is false.
            Record("verified_readback.json",new{freshFolder,uploadFolder,verificationFolder,sha256=ControlledUpload.Hash(observed),replayOnly=!physical,utc=DateTimeOffset.UtcNow});
            workspace.AcceptVerifiedReadback(observed,DateTimeOffset.UtcNow);
            return new(SyncStatus.Verified,folder,freshFolder,uploadFolder,verificationFolder,null);
        }catch(Exception ex){var status=uploadEntered?SyncStatus.RecoveryRequired:SyncStatus.NotWritten;
            try{Record("sync_failed.json",new{status,error=ex.ToString(),freshFolder,uploadFolder,verificationFolder,replayOnly=!physical});}catch{/* original failure and lock retained */}
            return new(status,folder,freshFolder,uploadFolder,verificationFolder,ex.ToString());}
    }
}
