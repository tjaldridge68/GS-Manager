using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using GameShark.Transport;
using GameShark.Library;
using Avalonia.Threading;
using System.Security.Cryptography;
namespace GameShark.Desktop;

// Discovery never opens serial ports. The live operation is explicitly authorized and read-only.
public sealed class HardwarePane:UserControl {
    readonly ComboBox ports=new(){MinWidth=200};
    readonly Button detect=new(){Content="Detect devices"},verify=new(){Content="Check selected firmware (USB only)",IsEnabled=false};
    readonly TextBlock details=new(){TextWrapping=TextWrapping.Wrap},state=new(){TextWrapping=TextWrapping.Wrap,Text="Waiting for background USB discovery…"};
    readonly ProgressBar progress=new(){Minimum=0,Maximum=128,Value=0};
    readonly TextBlock readState=new(){TextWrapping=TextWrapping.Wrap};
    readonly Func<byte[],Task<string>> importSnapshot;
    readonly Action<string> report;readonly Func<Task<string?>> pickFolder;readonly Func<bool> canRead;readonly Action<bool> lockViews;readonly Action startRead;readonly Action<byte[],string,DateTimeOffset> acceptRead;AdapterCandidate? verified,baselineAdapter;SessionBaseline? sessionBaseline;bool busy,probing,scanning,monitoring;
    readonly DispatcherTimer monitor=new(){Interval=TimeSpan.FromSeconds(3)};
    AdapterCandidate[] candidates=[]; readonly Dictionary<AdapterCandidate,string> firmware=new();readonly Dictionary<AdapterCandidate,DateTimeOffset> lastCheck=new();
    readonly TextBlock writeState=new(){TextWrapping=TextWrapping.Wrap};
    // Last user-initiated transfer, captured so a cleared hold can re-attempt it. Set on entry to each operation.
    Func<Task>? pendingRetry;
    public bool RecoveryRequired=>!IndependentReadOnly.CanRead();
    public bool CanControlledSync=>!IsBusy&&candidates.Length==1&&sessionBaseline is not null&&verified is not null&&Equals(verified,baselineAdapter)&&Equals(ports.SelectedItem,verified)&&(PhysicalSync.CurrentState()==PhysicalGuardState.Available||IndependentDatabaseInstallation.CanAccess(verified));
    public event Action? SyncAvailabilityChanged;
    public event Action<string,int>? SyncProgressChanged;
    public event Action<string,int,int>? BackupProgressChanged;
    public bool CanRestore=>!IsBusy&&candidates.Length==1&&verified is not null&&Equals(ports.SelectedItem,verified)&&(SnapshotRestoreHold.CanRepeatRestore(verified)||IndependentSnapshotInstallation.CanAccess(verified));
    public bool CanSnapshot=>!IsBusy&&candidates.Length==1&&verified is not null&&Equals(ports.SelectedItem,verified)&&PhysicalSync.CurrentState()==PhysicalGuardState.Available;
    // Skin access requires the independent skin authorization. CanSnapshot (PhysicalSync Available) is NOT a
    // bypass: a held skin subsystem must route to the recovery/clear offer, not into a raw SkinTrial.Run throw.
    public bool CanApplySkin=>!IsBusy&&candidates.Length==1&&verified is not null&&Equals(ports.SelectedItem,verified)&&IndependentSkinInstallation.CanAccess(verified);
    public bool CanBackup=>!IsBusy&&candidates.Length==1&&verified is not null&&Equals(ports.SelectedItem,verified)&&IndependentReadOnly.CanRead();
    void ShowGuard(){if(IndependentSnapshotInstallation.HasMarker()){writeState.Text=IndependentSnapshotInstallation.CanAccess()?"Independent experimental full access: backups, database synchronization, original skins and snapshot restoration. Snapshot readback required. Evidence: "+IndependentSnapshotInstallation.EvidenceRoot:"Independent write recovery required or installation evidence invalid. Preserve records; a blocked transfer command can offer recovery review. No new link operations.";SyncAvailabilityChanged?.Invoke();return;}if(IndependentDatabaseInstallation.HasMarker()){writeState.Text=IndependentDatabaseInstallation.CanAccess()?"Independent experimental database and original-skin access: backups, database synchronization and original skins enabled. Snapshot restoration remains disabled. Evidence: "+IndependentDatabaseInstallation.EvidenceRoot:"Independent write recovery required or installation evidence invalid. Preserve records; a blocked transfer command can offer recovery review. No new link operations.";SyncAvailabilityChanged?.Invoke();return;}if(IndependentSkinInstallation.HasMarker()){writeState.Text=IndependentSkinInstallation.CanAccess()?"Independent experimental skin access: backups and six original skins enabled. Database synchronization and snapshot restoration remain disabled. Evidence: "+IndependentSkinInstallation.EvidenceRoot:"Independent skin recovery required or installation evidence invalid. Preserve records; a blocked transfer command can offer recovery review. No new link operations.";SyncAvailabilityChanged?.Invoke();return;}var profile=IndependentReadOnly.Current();if(profile==IndependentReadOnlyState.Enrolled){writeState.Text="Independent read-only installation. Database and snapshot backups enabled after firmware verification; all cartridge writes remain disabled. Evidence: "+Path.Combine(IndependentReadOnly.LibraryRoot,"Evidence");SyncAvailabilityChanged?.Invoke();return;}if(profile==IndependentReadOnlyState.Eligible){writeState.Text="New installation detected. Choose a backup in Cheats or Snapshots to set up access. Cartridge writes require separate authorization.";SyncAvailabilityChanged?.Invoke();return;}writeState.Text="Synchronization: "+PhysicalSync.CurrentState()+". Evidence: "+PhysicalSync.Root+"\nSnapshot restoration history: "+RepeatableSnapshotHistory.Root+(RecoveryRequired?"\nRecovery review required. Preserve all evidence; no new link operations. A blocked transfer command can offer a recovery review when the evidence qualifies.":"\nPrivate reviewed access is not available in this candidate. Use the private build for existing reviewed history.");SyncAvailabilityChanged?.Invoke();}
    public bool IsBusy=>busy||probing;
    public HardwarePane(Action<string> report,Func<Task<string?>> pickFolder,Func<bool> canRead,Action<bool> lockViews,Action startRead,Action<byte[],string,DateTimeOffset> acceptRead,Func<byte[],Task<string>> importSnapshot){
        this.report=report;this.pickFolder=pickFolder;this.canRead=canRead;this.lockViews=lockViews;this.startRead=startRead;this.acceptRead=acceptRead;this.importSnapshot=importSnapshot;
        Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(12),Spacing=12,Children={new TextBlock{Text="GB-LINK-USB",FontSize=18,FontWeight=FontWeight.Bold},new TextBlock{Text="Automatic USB discovery and firmware-only verification. GameShark transfers require a single compatible adapter.",TextWrapping=TextWrapping.Wrap},new WrapPanel{Children={detect}},new TextBlock{Text="Detected GB-Link-USB candidates"},ports,details,verify,state,new TextBlock{Text="Firmware checks run automatically in the background. Read cheats and snapshots in their respective tabs. Power cycle before each transfer. Existing development profiles retain their historical safeguards. A clean profile is guided through setup by the normal transfer commands.",TextWrapping=TextWrapping.Wrap},progress,readState,writeState}}};
        ports.SelectionChanged+=(_,_)=>ApplySelection();
        detect.Click+=async(_,_)=>await Scan(true);verify.Click+=async(_,_)=>await Scan(true);
        monitor.Tick+=async(_,_)=>await Scan(false);
    }
    public void StartMonitoring(){if(monitoring)return;monitoring=true;monitor.Start();_ = Scan(false);_ = InitialGuard();}
    async Task InitialGuard(){try{await Task.Run(PhysicalSync.CurrentState);if(monitoring&&!busy)ShowGuard();}catch(Exception e){if(monitoring)writeState.Text="History check failed: "+e.Message;}}
    public void StopMonitoring(){monitoring=false;monitor.Stop();}
    void ApplySelection(){var next=ports.SelectedItem is AdapterCandidate c&&firmware.TryGetValue(c,out var v)&&v=="3.0.4"?c:null;// Keep the last cheat read for the lifetime of this window. CanControlledSync still requires the exact verified adapter.
        verified=next;state.Text=candidates.Length==0?"No compatible GB-Link-USB detected.":string.Join("\n",candidates.Select(x=>x.Port+": "+(firmware.TryGetValue(x,out var version)?version:"Checking firmware…")))+(candidates.Length>1?"\nConnect only one adapter for GameShark operations.":"");SyncAvailabilityChanged?.Invoke();}
    void Busy(bool value){busy=value;detect.IsEnabled=!IsBusy;ports.IsEnabled=!IsBusy;verify.IsEnabled=!IsBusy;SyncAvailabilityChanged?.Invoke();}
    async Task Scan(bool force){
        if(IsBusy||scanning||!monitoring)return;scanning=true;bool changed=false;
        try{
            var inventory=await Task.Run(DeviceDiscovery.Scan);
            if(!monitoring||IsBusy)return;
            if(!candidates.SequenceEqual(inventory.Candidates)||details.Text is null){
                changed=true;var selected=ports.SelectedItem as AdapterCandidate;candidates=inventory.Candidates;
                foreach(var c in firmware.Keys.Where(c=>!candidates.Contains(c)).ToArray()){firmware.Remove(c);lastCheck.Remove(c);}
                ports.ItemsSource=candidates;ports.SelectedItem=selected is not null&&candidates.Contains(selected)?selected:inventory.Automatic;
                details.Text=inventory.Note;ApplySelection();
            }
            var todo=candidates.Where(c=>force||!firmware.ContainsKey(c)||firmware[c]!="3.0.4"&&DateTimeOffset.UtcNow-lastCheck.GetValueOrDefault(c)>TimeSpan.FromSeconds(15)).ToArray();if(todo.Length==0){if(changed)report(state.Text??"USB discovery status unavailable.");return;}
            probing=true;changed=true;SyncAvailabilityChanged?.Invoke();
            foreach(var c in todo){
                if(!monitoring)return;
                try{firmware[c]=await Task.Run(()=>{using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);using var io=new SerialReadTransport(c);return FirmwareProbe.Check(io);});}
                catch(Exception e){firmware[c]="Firmware check failed: "+e.Message;}finally{lastCheck[c]=DateTimeOffset.UtcNow;}
            }
            if(monitoring){ApplySelection();report(state.Text??"USB discovery status unavailable.");}
        }catch(Exception e){if(monitoring){details.Text="Detection failed: "+e.Message;report(details.Text);}}
        finally{scanning=false;probing=false;if(monitoring){detect.IsEnabled=!busy;verify.IsEnabled=!busy;if(changed)SyncAvailabilityChanged?.Invoke();}}
    }
    async Task InitializeReadOnly(Window owner){
        if(IsBusy||!canRead()){await ConflictDialog.Notice(owner,"Finish other operations and discard pending cartridge edits first.");return;}
        Busy(true);lockViews(true);
        try{
            var current=IndependentReadOnly.Current();
            if(current!=IndependentReadOnlyState.Eligible){await ConflictDialog.Notice(owner,current==IndependentReadOnlyState.Enrolled?"Independent read-only access is already initialized.":"This is not an empty new installation. Existing or ambiguous history cannot be replaced. No records were changed.");return;}
            if(!await ConflictDialog.Confirm(owner,"Initialize this new profile for database and snapshot backups only? All cartridge writes remain disabled. This is not a way to clear recovery holds. Do not initialize a profile to bypass an unresolved operation on another profile or PC.","Initialize read-only access","New installation"))return;
            await Task.Run(()=>{using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);IndependentReadOnly.Enroll(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,true);});
            baselineAdapter=null;sessionBaseline=null;startRead();report("Independent read-only installation initialized. No hardware access or write authorization.");
        }catch(Exception e){report("Initialization not completed: "+e.Message);await ConflictDialog.Notice(owner,"Initialization not completed: "+e.Message);}
        finally{lockViews(false);Busy(false);ShowGuard();}
    }
    async Task EnableIndependentSkin(Window owner){
        if(IsBusy||!canRead()||candidates.Length!=1||verified is not AdapterCandidate candidate||!Equals(ports.SelectedItem,candidate)){await ConflictDialog.Notice(owner,"Finish other operations and connect one verified firmware 3.0.4 adapter first.");return;}
        Busy(true);lockViews(true);
        try{
            if(!IndependentSkinInstallation.Eligible(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot)){await ConflictDialog.Notice(owner,"This option is only for a clean enrolled read-only installation. Existing history or authorization cannot be replaced. No records were changed.");return;}
            if(!await ConflictDialog.Confirm(owner,"Experimental community-test feature. Enable transfers of the six exact original skins on this independent profile? The installed skin will be overwritten on each authorized transfer, and there is no skin backup or flash readback. Confirm the cartridge is in a known good state and has no unresolved operation on another PC or profile. Database synchronization and snapshot restoration remain disabled. This does not write to the cartridge now.","Enable original-skin transfers","Independent skin access"))return;
            await Task.Run(()=>{using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);PhysicalSync.RequireSingle(candidate,DeviceDiscovery.Scan());IndependentSkinInstallation.Enable(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,candidate,true);});
            baselineAdapter=null;sessionBaseline=null;startRead();report("Independent experimental skin access initialized; no cartridge write performed.");
        }catch(Exception e){report("Independent skin authorization not completed: "+e.Message);await ConflictDialog.Notice(owner,"Independent skin authorization not completed: "+e.Message);}
        finally{lockViews(false);Busy(false);ShowGuard();}
    }
    async Task EnableIndependentDatabase(Window owner){
        if(IsBusy||!canRead()||candidates.Length!=1||verified is not AdapterCandidate candidate||!Equals(ports.SelectedItem,candidate)){await ConflictDialog.Notice(owner,"Finish other operations and connect one verified firmware 3.0.4 adapter first.");return;}
        Busy(true);lockViews(true);
        try{
            if(!IndependentDatabaseInstallation.Eligible(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,candidate)){await ConflictDialog.Notice(owner,"This option is only for a resolved independent original-skin profile. Existing development history or authorization cannot be replaced. No records were changed.");return;}
            if(!await ConflictDialog.Confirm(owner,"Experimental community-test feature. Enable full 32 KiB database synchronization on this independent installation? Each write needs a current physical database read, exact authorization, power cycle and independent readback. An interrupted write may corrupt the database. Confirm no unresolved operation exists on another PC or profile. Snapshot restoration remains disabled. This authorization performs no cartridge write.","Enable experimental database sync","Independent database access"))return;
            await Task.Run(()=>{using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);PhysicalSync.RequireSingle(candidate,DeviceDiscovery.Scan());IndependentDatabaseInstallation.Enable(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,candidate,true);});
            baselineAdapter=null;sessionBaseline=null;startRead();report("Independent experimental database synchronization initialized. Fresh database read required; no cartridge write performed.");
        }catch(Exception e){report("Independent database authorization not completed: "+e.Message);await ConflictDialog.Notice(owner,"Independent database authorization not completed: "+e.Message);}
        finally{lockViews(false);Busy(false);ShowGuard();}
    }
    async Task EnableIndependentSnapshot(Window owner){
        if(IsBusy||!canRead()||candidates.Length!=1||verified is not AdapterCandidate candidate||!Equals(ports.SelectedItem,candidate)){await ConflictDialog.Notice(owner,"Finish other operations and connect one verified firmware 3.0.4 adapter first.");return;}
        Busy(true);lockViews(true);
        try{
            if(!IndependentSnapshotInstallation.Eligible(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,candidate)){await ConflictDialog.Notice(owner,"This option is only for a resolved independent database profile. Existing development history or authorization cannot be replaced. No records were changed.");return;}
            if(!await ConflictDialog.Confirm(owner,"Experimental community-test feature. Enable snapshot restoration on this independent installation? Every restore requires a fresh complete snapshot backup, separate authorization, power cycle and mandatory independent readback. An interrupted write can corrupt the stored snapshot. Confirm no unresolved operation exists on another PC or profile. This authorization performs no cartridge write.","Enable experimental snapshot restore","Independent snapshot access"))return;
            await Task.Run(()=>{using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);PhysicalSync.RequireSingle(candidate,DeviceDiscovery.Scan());IndependentSnapshotInstallation.Enable(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,candidate,true);});
            baselineAdapter=null;sessionBaseline=null;startRead();report("Independent experimental snapshot restoration initialized. No cartridge write performed.");
        }catch(Exception e){report("Independent snapshot authorization not completed: "+e.Message);await ConflictDialog.Notice(owner,"Independent snapshot authorization not completed: "+e.Message);}
        finally{lockViews(false);Busy(false);ShowGuard();}
    }
    // Contextual access is UI orchestration only. It cannot grant an authorization
    // directly, clear a hold, open a port, or perform an automatic retry.
    bool HasReadyAdapter()=>!IsBusy&&candidates.Length==1&&verified is not null&&Equals(ports.SelectedItem,verified);
    bool SameReadyAdapter(AdapterCandidate candidate)=>HasReadyAdapter()&&Equals(verified,candidate);
    async Task<bool> PrepareRead(Window owner){
        if(!HasReadyAdapter()||verified is not AdapterCandidate candidate||!canRead()){await NotifyUnavailable(owner);return false;}
        if(CanBackup)return true;
        if(IndependentReadOnly.Current()==IndependentReadOnlyState.Eligible){
            await InitializeReadOnly(owner);
            return SameReadyAdapter(candidate)&&CanBackup&&canRead();
        }
        await NotifyUnavailable(owner);return false; // A recovery never resumes this command.
    }
    // The existing database enrollment invalidates the session receipt. Offer it
    // BEFORE a standard cheat read, not after the user has staged edits.
    async Task<bool> OfferDatabaseSetup(Window owner){
        if(!HasReadyAdapter()||verified is not AdapterCandidate candidate||!canRead())return false;
        if(PhysicalSync.CurrentState()==PhysicalGuardState.Available||IndependentDatabaseInstallation.CanAccess(candidate))return true;
        bool skinNeeded=IndependentSkinInstallation.Eligible(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot);
        if(!skinNeeded&&!IndependentDatabaseInstallation.Eligible(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,candidate))return true;
        bool setup;
        Busy(true);lockViews(true);
        try{setup=await ConflictDialog.Confirm(owner,"Would you like to enable cartridge editing and synchronization before this backup? Independent setup requires the original-skin authorization first, then database authorization. Neither authorization writes to the cartridge. Choose Keep existing / Cancel to perform a backup without enabling editing and synchronization.","Set up editing and sync","Cheat database access");}
        finally{lockViews(false);Busy(false);}
        if(!setup)return SameReadyAdapter(candidate)&&CanBackup&&canRead();
        if(!SameReadyAdapter(candidate)||!canRead())return false;
        if(skinNeeded){
            await EnableIndependentSkin(owner);
            if(!SameReadyAdapter(candidate)||!IndependentSkinInstallation.CanAccess(candidate))return false;
        }
        if(!SameReadyAdapter(candidate)||!IndependentDatabaseInstallation.Eligible(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,candidate))return false;
        await EnableIndependentDatabase(owner);
        return SameReadyAdapter(candidate)&&CanBackup&&canRead()&&IndependentDatabaseInstallation.CanAccess(candidate);
    }
    async Task PrepareWriteAccess(Window owner,bool snapshot){
        if(!HasReadyAdapter()||verified is not AdapterCandidate candidate||!canRead()){await NotifyUnavailable(owner);return;}
        if(IndependentReadOnly.Current()==IndependentReadOnlyState.Eligible){await InitializeReadOnly(owner);if(!SameReadyAdapter(candidate)||!CanBackup)return;}
        if(!SameReadyAdapter(candidate)||!CanBackup){await NotifyUnavailable(owner);return;}
        if(IndependentSkinInstallation.Eligible(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot)){
            await EnableIndependentSkin(owner);
            if(!SameReadyAdapter(candidate)||!IndependentSkinInstallation.CanAccess(candidate))return;
        }
        if(snapshot&&IndependentDatabaseInstallation.Eligible(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,candidate)){
            await EnableIndependentDatabase(owner);
            if(!SameReadyAdapter(candidate)||!IndependentDatabaseInstallation.CanAccess(candidate))return;
        }
        if(snapshot&&IndependentSnapshotInstallation.Eligible(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,candidate))await EnableIndependentSnapshot(owner);
        if(!SameReadyAdapter(candidate))return;
        if(snapshot?CanRestore:CanApplySkin)await ConflictDialog.Notice(owner,"Access setup is complete. No cartridge write was performed. Select the original transfer command again when ready.");
        else await NotifyUnavailable(owner);
    }
    async Task<bool> OfferRecovery(Window owner){
        if(!HasReadyAdapter()||!canRead()||!RecoveryRequired||IndependentReadOnly.Current()==IndependentReadOnlyState.Eligible||verified is not AdapterCandidate candidate)return false;
        bool snapshot=false,database=false,skin=false;
        Busy(true);lockViews(true);
        try{
            (snapshot,database,skin)=await Task.Run(()=>{
                using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);
                bool sr=IndependentSnapshotInstallation.HasMarker()?IndependentSnapshotInstallation.FindRecovery(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,candidate) is not null:SnapshotRestoreHold.CurrentAnchors(candidate)&&!SkinTrial.HasAttempt()&&RepeatableSnapshotHistory.FindSnapshotRequestRecovery(RepeatableSnapshotHistory.Root,SnapshotRestoreHold.AttemptsRoot,candidate,true) is not null;
                bool dr=IndependentDatabaseInstallation.HasMarker()?IndependentDatabaseInstallation.FindRecovery(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,candidate) is not null:ReviewedRecovery.MatchesAll(PhysicalSync.OriginalRoot,PhysicalSync.Phase166Root,PhysicalSync.Phase168Root)&&RepeatableHistory.ReviewedPhase204Present(PhysicalSync.Root)&&RepeatableHistory.FindDatabaseRequestRecovery(PhysicalSync.Root,candidate) is not null;
                bool independent=IndependentSkinInstallation.HasMarker();
                string history=independent?IndependentSkinInstallation.HistoryRoot:SkinTrial.RepeatableRoot;
                bool anchors=independent?IndependentSkinInstallation.ProfilePresent(candidate):SkinTrial.AllReviewed(SkinTrial.PreviousRoot,SkinTrial.VanilaRoot,SkinTrial.OrbRoot,SkinTrial.Root,candidate);
                bool sk=anchors&&SkinHistory.FindRequestRecovery(history,candidate) is not null;
                return (sr,dr,sk);
            });
        }catch(Exception e){report("Recovery review could not be offered: "+e.Message);return false;}
        finally{lockViews(false);Busy(false);}
        if(!SameReadyAdapter(candidate)||!canRead()||!RecoveryRequired||(snapshot?1:0)+(database?1:0)+(skin?1:0)!=1)return false;
        // Existing recovery methods revalidate the evidence, same adapter and
        // user's completed power cycle. Never continue the original operation.
        if(snapshot)await RecoverSnapshotHandshake(owner);
        else if(database)await RecoverDatabaseHandshake(owner);
        else await RecoverSkinHandshake(owner);
        return true;
    }
    // User-directed fallback when no strict request-only recovery matches: clear a pending hold, then re-attempt
    // the last initiated transfer. "Cancel" abandons the attempt; the user can start again later. No evidence archived.
    async Task<bool> OfferClearHold(Window owner){
        // Not gated on RecoveryRequired: holds are per-subsystem and CanRead() is an OR that stays open when any
        // other leg is healthy. This offer self-gates on HasPendingHold below, so it only fires on a real hold.
        if(!HasReadyAdapter()||!canRead())return false;
        bool snapshot=false,database=false,skin=false;
        Busy(true);lockViews(true);
        try{
            (snapshot,database,skin)=await Task.Run(()=>{
                using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);
                return (
                    IndependentSnapshotInstallation.HasMarker()&&IndependentSnapshotInstallation.HasPendingHold(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot),
                    IndependentDatabaseInstallation.HasMarker()&&IndependentDatabaseInstallation.HasPendingHold(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot),
                    IndependentSkinInstallation.HasMarker()&&IndependentSkinInstallation.HasPendingHold(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot)
                );
            });
            if(!snapshot&&!database&&!skin)return false;
            bool retry=await ConflictDialog.Confirm(owner,"An issue occurred during communication. Please check connections and try again.","Try again","Transfer interrupted","Cancel");
            if(!retry){report("Transfer attempt abandoned. No records were changed; you can try again later.");return true;}
            await Task.Run(()=>{
                using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);
                if(snapshot)IndependentSnapshotInstallation.ClearPendingHold(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot);
                if(database)IndependentDatabaseInstallation.ClearPendingHold(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot);
                if(skin)IndependentSkinInstallation.ClearPendingHold(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot);
            });
            baselineAdapter=null;sessionBaseline=null;startRead();
            report("Recovery hold cleared. Re-attempting the last transfer.");
            var action=pendingRetry;
            if(action is not null)Dispatcher.UIThread.Post(async()=>{try{await action();}catch(Exception e){report("Re-attempt could not start: "+e.Message);}});
            else await ConflictDialog.Notice(owner,"The hold is cleared. You can retry the transfer now. It will require fresh authorization like any other transfer.");
            return true;
        }catch(Exception e){report("Hold could not be cleared: "+e.Message);await ConflictDialog.Notice(owner,"Hold could not be cleared: "+e.Message);return true;}
        finally{lockViews(false);Busy(false);ShowGuard();}
    }
    // User-directed last resort when RecoveryRequired is true but no strict recovery matches and there is no pending
    // hold to clear: quarantine the inconsistent independent-profile state into a timestamped recovery folder
    // (reversible; never deletes), then let the user retry. This guarantees a failed process can never strand the
    // user behind an inescapable hold. "Cancel" abandons the attempt; nothing is changed.
    async Task<bool> OfferResetRecovery(Window owner){
        if(!HasReadyAdapter()||!canRead()||!RecoveryRequired)return false;
        bool confirmed=await ConflictDialog.Confirm(owner,"A previous transfer left the cartridge profile in an inconsistent state, which is blocking link operations. Reset the profile to a clean state and continue? The inconsistent records will be moved to a recovery folder, not deleted.","Reset and continue","Transfer blocked","Cancel");
        if(!confirmed){report("Reset declined. No records were changed; you can try again later.");return true;}
        Busy(true);lockViews(true);
        try{
            string quarantine=await Task.Run(QuarantineIndependentProfile);
            baselineAdapter=null;sessionBaseline=null;startRead();
            report("Profile reset to a clean state. Preserved records in "+quarantine+".");
            await ConflictDialog.Notice(owner,"The profile is reset. You can retry the transfer now. It will require fresh authorization like any other transfer.");
            return true;
        }catch(Exception e){report("Profile could not be reset: "+e.Message);await ConflictDialog.Notice(owner,"Profile could not be reset: "+e.Message);return true;}
        finally{lockViews(false);Busy(false);ShowGuard();}
    }
    // Moves the inconsistent independent-profile state to a timestamped recovery folder. Reversible; never deletes.
    // Returns the recovery folder path. Best effort: an item that cannot be moved is skipped, not fatal.
    string QuarantineIndependentProfile(){
        string local=IndependentReadOnly.LocalRoot,library=IndependentReadOnly.LibraryRoot;
        string root=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if(string.IsNullOrWhiteSpace(root)||!Path.IsPathFullyQualified(root))root=Path.GetDirectoryName(local)!;
        string quarantine=Path.Combine(root,"GameShark_ProfileReset_"+DateTimeOffset.UtcNow.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(quarantine);
        void Move(string from,string name){try{
            string path=Path.Combine(from,name);
            if(!File.Exists(path)&&!Directory.Exists(path))return;
            string dest=Path.Combine(quarantine,name);int i=1;
            while(File.Exists(dest)||Directory.Exists(dest))dest=Path.Combine(quarantine,name+"_"+i++);
            if(Directory.Exists(path))Directory.Move(path,dest);else File.Move(path,dest);
        }catch{ }}
        foreach(string name in new[]{IndependentReadOnly.MarkerName,IndependentSkinInstallation.MarkerName,IndependentDatabaseInstallation.MarkerName,IndependentSnapshotInstallation.MarkerName,
            IndependentSkinInstallation.HistoryName,IndependentSkinInstallation.HistoryName+".started.json",
            IndependentDatabaseInstallation.HistoryName,IndependentDatabaseInstallation.HistoryName+".started.json",
            IndependentSnapshotInstallation.HistoryName,IndependentSnapshotInstallation.AttemptsName,"window.json"})Move(local,name);
        foreach(string name in new[]{IndependentReadOnly.MarkerName,IndependentSkinInstallation.MarkerName,IndependentDatabaseInstallation.MarkerName,IndependentSnapshotInstallation.MarkerName})Move(library,name);
        return quarantine;
    }
    async Task NotifyUnavailable(Window owner){
        if(IsBusy||!canRead()){await ConflictDialog.Notice(owner,"Finish other operations and discard pending cartridge edits first. Preserve any failure evidence.");return;}
        if(candidates.Length==0){string missing="No compatible GB-Link-USB device is detected. Connect the adapter and wait for automatic firmware verification.";report(missing);await ConflictDialog.Notice(owner,missing);return;}
        if(!HasReadyAdapter()){await ConflictDialog.Notice(owner,"Connect only one compatible GB-Link-USB and wait for firmware v3.0.4 verification.");return;}
        if(await OfferRecovery(owner))return;
        if(await OfferClearHold(owner))return;
        if(RecoveryRequired&&await OfferResetRecovery(owner))return;
        string message=RecoveryRequired?"Recovery review required before another link operation. No uniquely eligible recovery was found. Preserve all evidence; do not retry or initialize a different profile to bypass the hold.":"The selected operation is not authorized for this installation. Existing history cannot be replaced. Read cartridge cheats to set up database access when eligible.";
        report(message);await ConflictDialog.Notice(owner,message);
    }
    async Task RecoverSnapshotHandshake(Window owner){
        if(IsBusy||!canRead()){await ConflictDialog.Notice(owner,"Finish other operations and discard pending cartridge edits first. The attempted target is preserved in the failure evidence.");return;}
        if(candidates.Length!=1||verified is not AdapterCandidate candidate||!Equals(ports.SelectedItem,candidate)){await ConflictDialog.Notice(owner,"Connect only the same compatible adapter and wait for firmware verification.");return;}
        Busy(true);lockViews(true);
        try{
            bool independent=IndependentSnapshotInstallation.HasMarker();
            var recovery=await Task.Run(()=>{using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);return independent?IndependentSnapshotInstallation.FindRecovery(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,candidate):SnapshotRestoreHold.CurrentAnchors(candidate)&&!SkinTrial.HasAttempt()?RepeatableSnapshotHistory.FindSnapshotRequestRecovery(RepeatableSnapshotHistory.Root,SnapshotRestoreHold.AttemptsRoot,candidate,true):null;});
            if(recovery is null){await ConflictDialog.Notice(owner,"No eligible request-only snapshot timeout. Ambiguous responses, incomplete evidence, any synchronization or frame traffic, or another unresolved attempt requires separate review. No hold was cleared.");return;}
            if(!await ConflictDialog.Confirm(owner,"The snapshot upload stopped after 32 idle request responses, before synchronization or frame transmission. "+recovery.Exchanges+" complete request exchanges were validated. Failure: "+recovery.Reason+". No flash readback was performed. Power off the Game Boy, disconnect the link and unplug GB-Link-USB for at least 10 seconds. Reconnect USB and link with Game Boy off, then power on and remain at the ordinary GameShark Main Menu. Confirm only after completing the reset. Any later restore requires a fresh snapshot backup and separate authorization; no automatic retry.","Power cycle completed","Review request-only snapshot timeout"))return;
            var folder=independent?IndependentSnapshotInstallation.EvidenceRoot:await pickFolder();if(folder is null)return;
            // Invalidate the receipt before the recovery marker can reopen access.
            baselineAdapter=null;sessionBaseline=null;startRead();
            var archive=await Task.Run(()=>{using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);PhysicalSync.RequireSingle(candidate,DeviceDiscovery.Scan());if(independent)return IndependentSnapshotInstallation.Recover(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,recovery,true);if(!SnapshotRestoreHold.CurrentAnchors(candidate)||SkinTrial.HasAttempt())throw new InvalidDataException("Reviewed physical anchors changed.");return RepeatableSnapshotHistory.RecoverSnapshotRequest(RepeatableSnapshotHistory.Root,SnapshotRestoreHold.AttemptsRoot,recovery,true,folder,true);});
            var message="Snapshot request-only timeout reviewed after user-confirmed power cycle. Original failure preserved; no upload or flash verification. Evidence: "+archive+". "+(RecoveryRequired?"Other recovery restrictions remain.":"Any subsequent restoration requires a fresh backup and new authorization.");report(message);await ConflictDialog.Notice(owner,message);
        }catch(Exception e){report("Snapshot recovery not completed: "+e.Message);await ConflictDialog.Notice(owner,"Snapshot recovery not completed: "+e.Message);}
        finally{lockViews(false);Busy(false);ShowGuard();}
    }
    async Task RecoverDatabaseHandshake(Window owner){
        if(IsBusy||!canRead()){await ConflictDialog.Notice(owner,"Finish other operations and discard pending cartridge edits first. The attempted target is preserved in the failure evidence.");return;}
        if(candidates.Length!=1||verified is not AdapterCandidate candidate||!Equals(ports.SelectedItem,candidate)){await ConflictDialog.Notice(owner,"Connect only the same compatible adapter and wait for firmware verification.");return;}
        Busy(true);lockViews(true);
        try{
            bool independent=IndependentDatabaseInstallation.HasMarker();
            var recovery=await Task.Run(()=>{using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);return independent?IndependentDatabaseInstallation.FindRecovery(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,candidate):ReviewedRecovery.MatchesAll(PhysicalSync.OriginalRoot,PhysicalSync.Phase166Root,PhysicalSync.Phase168Root)&&RepeatableHistory.ReviewedPhase204Present(PhysicalSync.Root)?RepeatableHistory.FindDatabaseRequestRecovery(PhysicalSync.Root,candidate):null;});
            if(recovery is null){await ConflictDialog.Notice(owner,"No eligible request-only database failure. Incomplete evidence, any synchronization or frame traffic, or another unresolved database attempt requires separate review. No hold was cleared.");return;}
            if(!await ConflictDialog.Confirm(owner,"The database upload stopped before synchronization or frame transmission. "+recovery.Exchanges+" complete request exchanges were validated. Failure: "+recovery.Reason+". No flash readback was performed. Power off the Game Boy, disconnect the link and unplug GB-Link-USB for at least 10 seconds. Reconnect USB and link with Game Boy off, then power on and remain at the ordinary GameShark Main Menu. Confirm only after completing the reset. A fresh database read is required before staging another write; no automatic retry.","Power cycle completed","Review request-only database failure"))return;
            var folder=independent?IndependentDatabaseInstallation.EvidenceRoot:await pickFolder();if(folder is null)return;
            // Invalidate the receipt before the recovery marker can reopen access.
            baselineAdapter=null;sessionBaseline=null;startRead();
            var archive=await Task.Run(()=>{using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);PhysicalSync.RequireSingle(candidate,DeviceDiscovery.Scan());if(independent)return IndependentDatabaseInstallation.Recover(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot,recovery,true);if(!ReviewedRecovery.MatchesAll(PhysicalSync.OriginalRoot,PhysicalSync.Phase166Root,PhysicalSync.Phase168Root)||!RepeatableHistory.ReviewedPhase204Present(PhysicalSync.Root))throw new InvalidDataException("Reviewed database anchors changed.");return RepeatableHistory.RecoverDatabaseRequest(PhysicalSync.Root,recovery,true,folder);});
            var message="Database request-only failure reviewed after user-confirmed power cycle. Original failure preserved; no upload or flash verification. Evidence: "+archive+". "+(RecoveryRequired?"Other recovery restrictions remain.":"Fresh database read required before another write.");report(message);await ConflictDialog.Notice(owner,message);
        }catch(Exception e){report("Database recovery not completed: "+e.Message);await ConflictDialog.Notice(owner,"Database recovery not completed: "+e.Message);}
        finally{lockViews(false);Busy(false);ShowGuard();}
    }
    async Task RecoverSkinHandshake(Window owner){
        if(IsBusy||!canRead()){await ConflictDialog.Notice(owner,"Finish other operations and discard pending cartridge edits first.");return;}
        if(candidates.Length!=1||verified is not AdapterCandidate candidate||!Equals(ports.SelectedItem,candidate)){await ConflictDialog.Notice(owner,"Connect only the same compatible adapter and wait for firmware verification.");return;}
        Busy(true);lockViews(true);
        try{
            bool independent=IndependentSkinInstallation.HasMarker();
            string history=independent?IndependentSkinInstallation.HistoryRoot:SkinTrial.RepeatableRoot;
            bool Anchors()=>independent?IndependentSkinInstallation.ProfilePresent(candidate):SkinTrial.AllReviewed(SkinTrial.PreviousRoot,SkinTrial.VanilaRoot,SkinTrial.OrbRoot,SkinTrial.Root,candidate);
            var recovery=await Task.Run(()=>{using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);return Anchors()?SkinHistory.FindRequestRecovery(history,candidate):null;});
            if(recovery is null){await ConflictDialog.Notice(owner,"No eligible request-only skin failure. Incomplete evidence, any frame traffic, or another unresolved skin attempt must be reviewed separately. No hold was cleared.");return;}
            if(!await ConflictDialog.Confirm(owner,"The recorded skin attempt stopped before synchronization or frame transmission. "+recovery.Exchanges+" complete request exchanges were validated; the failure was "+recovery.Reason+". No flash readback was performed. To reset the link, power off the Game Boy, disconnect the link and unplug GB-Link-USB for at least 10 seconds. Reconnect USB and link with Game Boy off, then power on and remain at the ordinary GameShark Main Menu. Confirm only after completing this reset. This records recovery of the failed request; it does not install a skin or retry a transfer.","Power cycle completed","Review request-only skin failure"))return;
            var folder=independent?IndependentSkinInstallation.EvidenceRoot:await pickFolder();if(folder is null)return;
            var archive=await Task.Run(()=>{using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);PhysicalSync.RequireSingle(candidate,DeviceDiscovery.Scan());if(!Anchors())throw new InvalidDataException("Reviewed skin anchors changed.");return SkinHistory.RecoverRequest(history,recovery,true,folder);});
            baselineAdapter=null;sessionBaseline=null;startRead();
            var message="Skin request-only failure reviewed after user-confirmed power cycle. Original failure preserved; no upload or flash verification. Evidence: "+archive+". "+(RecoveryRequired?"Other recovery restrictions remain.":"A new separately authorized operation is permitted.");report(message);await ConflictDialog.Notice(owner,message);
        }catch(Exception e){report("Skin recovery not completed: "+e.Message);await ConflictDialog.Notice(owner,"Skin recovery not completed: "+e.Message);}
        finally{lockViews(false);Busy(false);ShowGuard();}
    }
    public async Task<string> ApplySkin(Window owner,byte[] skin){
        pendingRetry=async()=>{await ApplySkin(owner,skin);};
        string name=SkinUpload.RequireOriginal(skin);
        int total=SkinUpload.Plan(skin).Length;
        if(!CanApplySkin||verified is not AdapterCandidate candidate){await PrepareWriteAccess(owner,false);return "No transfer started. Follow the access or recovery message.";}
        if(!canRead())return "Finish other operations and discard pending cartridge edits first.";
        Busy(true);lockViews(true);bool active=true;int confirmed=0;
        try{
            if(!await ConflictDialog.Confirm(owner,"Apply original "+name+" skin? This overwrites the installed skin; no skin backup or readback is available. Power off the Game Boy, disconnect the link and unplug GB-Link-USB for at least 10 seconds. Reconnect USB and link with Game Boy off, power on and remain at the ordinary GameShark Main Menu. Keep power and link connected during upload. Adapter: "+candidate.Port+". After upload, confirm the actual displayed skin. Uncertain or unconfirmed transfers block subsequent link operations.","Authorize skin transfer","Confirm skin transfer"))return "Cancelled — no hardware access.";
            var folder=IndependentSkinInstallation.HasMarker()?IndependentSkinInstallation.EvidenceRoot:await pickFolder();if(folder is null)return "Cancelled.";
            BackupProgressChanged?.Invoke("Skin transfer — 0/"+total+" packets",0,total);
            var result=await Task.Run(()=>SkinTrial.Run(folder,skin,candidate,SkinTrial.Consent(candidate,skin),n=>Dispatcher.UIThread.Post(()=>{if(!active)return;confirmed=n;BackupProgressChanged?.Invoke("Skin transfer — "+n+"/"+total+" packets acknowledged",n,total);} )));
            active=false;confirmed=result.Upload?.Acknowledged??0;
            var message="Skin transfer: "+result.Status+"\nEvidence: "+(result.Archive??result.Folder)+"\n"+result.Error;
            if(result.Status=="PhysicalAcknowledgedPendingVisualReview"&&result.Archive is not null){
                if(await ConflictDialog.Confirm(owner,"The "+name+" upload was acknowledged. Look at the GameShark menu now. Reboot to check persistence if desired (recommended before the next transfer). Does the correct skin display without corruption? Confirm only if you have actually inspected it.","Yes, skin displays correctly","Confirm displayed skin")){
                    var review=await Task.Run(()=>SkinTrial.ConfirmVisual(result,folder,candidate,skin));
                    message="Skin transfer: PhysicalAcknowledgedUserVisuallyConfirmed (not flash readback)\nEvidence: "+review;
                    BackupProgressChanged?.Invoke("Skin transfer — visually confirmed",confirmed,total);report(message);return message;
                }
            }
            message+="\nDo not retry or perform another link operation; preserve evidence. A blocked transfer command can offer a request-only recovery review when eligible. Do not attempt a transfer until the hold is resolved; preserve evidence for review.";
            BackupProgressChanged?.Invoke("Skin transfer — review required",confirmed,total);report(message);return message;
        }catch(Exception e){var message="Skin trial stopped: "+e.Message;report(message);return message;}
        finally{active=false;lockViews(false);Busy(false);ShowGuard();}
    }
    public async Task RunControlledSync(CartridgeWorkspace workspace,Window owner){
        pendingRetry=()=>RunControlledSync(workspace,owner);
        if(!CanControlledSync||verified is not AdapterCandidate candidate||sessionBaseline is not SessionBaseline session)throw new InvalidOperationException("Verify the adapter and perform a current session hardware read first.");
        var target=PhysicalSync.RequireEditableTarget(workspace);session.Require(workspace,candidate);
        Busy(true);lockViews(true);
        try{
            var a=new UploadAuthorization(candidate,ControlledUpload.Hash(workspace.Last),ControlledUpload.Hash(target),"");
            string consent=ControlledUpload.ConsentText(a);
            var dialog=new Window{Title="Confirm database synchronization",Width=580,SizeToContent=SizeToContent.Height,CanResize=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,RequestedThemeVariant=ThemeVariant.Dark,Background=new SolidColorBrush(Color.Parse("#172A63"))};
            var yes=new Button{Content="Authorize one write"};var no=new Button{Content="Cancel"};
            yes.Click+=(_,_)=>dialog.Close(true);no.Click+=(_,_)=>dialog.Close(false);
            dialog.Content=new StackPanel{Margin=new Thickness(18),Spacing=10,Children={new MainWindow.WarningIcon(),new TextBlock{Text="This experimental operation rewrites the entire 32 KiB cheat database. All pending changes will be written; all games will be inactive. A failure may corrupt the cartridge database. This uses the latest verified readback from this session without a duplicate pre-write read. Confirm the same cartridge is connected and no games or cheats have been changed on the handheld since that read. Keep the recovery adapter disconnected. Every attempt is recorded. Uncertain writes block further operations. No automatic retry.\n\nSelected adapter: "+candidate.Port+"\nProceed with synchronization?",TextWrapping=TextWrapping.Wrap},new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,HorizontalAlignment=HorizontalAlignment.Right,Children={yes,no}}}};
            if(!await dialog.ShowDialog<bool>(owner))return;
            // Bind consent to the exact adapter and target only after the user explicitly clicks Authorize.
            a=a with{Consent=consent};
            bool Ready(SyncStage stage){
                var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Dispatcher.UIThread.Post(async()=>{try{
                    string message=stage switch{SyncStage.BeforeFreshRead=>throw new InvalidOperationException("Unexpected duplicate read"),SyncStage.BeforeUpload=>"1 of 2 — WRITE. Verified session readback retained. Confirm the same cartridge and no handheld database changes. Turn the Game Boy off, disconnect the link, unplug the experimental adapter for at least 10 seconds, reconnect USB, reconnect link with Game Boy off, then power on and remain at the ordinary GameShark Main Menu. Do not reset or disconnect during upload.",_=>"2 of 2 — Independent verification. All upload acknowledgments and adapter idle confirmed. Game Boy off for at least 10 seconds, power on and remain at the ordinary GameShark Main Menu. Do not alter any game or cheat."};
                    bool approved=await ConflictDialog.Confirm(owner,message,"Reset completed / Continue");
                    if(approved){readState.Text=message;report(message);}completion.TrySetResult(approved);
                }catch(Exception e){completion.TrySetException(e);}});
                return completion.Task.GetAwaiter().GetResult();
            }
            readState.Text="Controlled synchronization running. Follow the separate readiness prompts.";
            int confirmed=0;bool progressActive=true;
            SyncProgressChanged?.Invoke("Preparing controlled synchronization…",0);
            void OnProgress(SyncProgress update){Dispatcher.UIThread.Post(()=>{
                if(!progressActive)return;
                confirmed=update.TotalPackets;
                string stage=update.Stage switch{SyncStage.BeforeFreshRead=>"Unexpected pre-write read",SyncStage.BeforeUpload=>"1/2 — Database upload",_=>"2/2 — Independent verification"};
                string text=stage+(update.WaitingForReset?" — waiting for power cycle / confirmation.":$" — {update.Packets}/128 packets confirmed.");
                if(!update.WaitingForReset&&update.Packets==128)text+=" Checking completion and evidence…";
                readState.Text=text;SyncProgressChanged?.Invoke(text,confirmed);
            });}
            PhysicalSyncResult result;
            sessionBaseline=null;baselineAdapter=null;
            try{result=await Task.Run(()=>PhysicalSync.Run(workspace,a,session,Ready,OnProgress));}
            catch{progressActive=false;sessionBaseline=session;baselineAdapter=candidate;IndependentDatabaseInstallation.ClearPendingHold(IndependentReadOnly.LocalRoot,IndependentReadOnly.LibraryRoot);SyncProgressChanged?.Invoke("Synchronization stopped before completing. The cartridge database was not fully rewritten; you can retry the sync.",confirmed);throw;}
            finally{progressActive=false;}
            if(!RecoveryRequired&&result.NextBaseline is not null){sessionBaseline=result.NextBaseline;baselineAdapter=candidate;}
            string final=result.Result.Status switch{SyncStatus.Verified when !RecoveryRequired=>"Synchronization verified — exact readback match.",SyncStatus.NotWritten when !RecoveryRequired=>"Synchronization stopped before write.",_=>"Recovery review required — do not retry."};
            SyncProgressChanged?.Invoke(final,result.Result.Status==SyncStatus.Verified?256:confirmed);
            readState.Text=$"Controlled sync: {result.Result.Status}\nEvidence: {result.Archive??(IndependentDatabaseInstallation.HasMarker()?IndependentDatabaseInstallation.HistoryRoot:PhysicalSync.Root)}\n{result.Result.Error}\n{result.Warning}";if(RecoveryRequired)readState.Text+="\nRecovery review required; no additional link operation.";report(readState.Text);
        }catch(Exception e){readState.Text="Controlled sync stopped: "+e.Message+"\nEvidence: "+(IndependentDatabaseInstallation.HasMarker()?IndependentDatabaseInstallation.HistoryRoot:PhysicalSync.Root);report(readState.Text);}finally{lockViews(false);Busy(false);ShowGuard();}
    }
    public async Task ReadDatabase(Window owner){
        pendingRetry=()=>ReadDatabase(owner);
        if(!CanBackup&&!await PrepareRead(owner))return;
        if(!canRead()){report("Finish open operations and discard pending cartridge changes before another readback.");return;}
        if(!await OfferDatabaseSetup(owner))return;
        if(!CanBackup||verified is not AdapterCandidate candidate){await NotifyUnavailable(owner);return;}
        Busy(true);try{
            lockViews(true);
            var folder=await pickFolder();if(folder is null)return;
            var dialog=new Window{Title="Confirm read-only database backup",Width=540,SizeToContent=SizeToContent.Height,CanResize=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,RequestedThemeVariant=ThemeVariant.Dark,Background=new SolidColorBrush(Color.Parse("#172A63"))};
            var yes=new Button{Content="Start one read-only backup",IsEnabled=false};var no=new Button{Content="Cancel"};
            var ready=new CheckBox{Content="I confirm the adapter and fresh Main Menu readiness."};
            ready.IsCheckedChanged+=(_,_)=>yes.IsEnabled=ready.IsChecked==true;
            yes.Click+=(_,_)=>dialog.Close(true);no.Click+=(_,_)=>dialog.Close(false);
            dialog.Content=new StackPanel{Margin=new Thickness(18),Spacing=12,Children={new MainWindow.WarningIcon(),new TextBlock{Text="Selected: "+candidate.Port+". Disconnect the protected recovery adapter from USB if possible. Start with Game Boy off for at least 10 seconds, then power on and remain at the ordinary GameShark Main Menu. Do not reset, disconnect or start another operation during this read. No database writes or automatic retries.",TextWrapping=TextWrapping.Wrap},ready,new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,HorizontalAlignment=HorizontalAlignment.Right,Children={yes,no}}}};
            if(!await dialog.ShowDialog<bool>(owner))return;
            baselineAdapter=null;sessionBaseline=null;startRead(); // Invalidate only after explicit readiness confirmation.
            progress.Maximum=128;progress.Value=0;BackupProgressChanged?.Invoke("Reading database — 0/128 packets",0,128);readState.Text="Reading database; do not disconnect or power off.";report("Starting one read-only backup on "+candidate.Port);
            bool progressActive=true;var elapsed=System.Diagnostics.Stopwatch.StartNew();
            var result=await Task.Run(()=>{using var lease=RepeatableHistory.Acquire(PhysicalSync.Root);if(!IndependentReadOnly.CanRead())throw new InvalidOperationException("Recovery review or new-installation initialization required.");PhysicalSync.RequireSingle(candidate,DeviceDiscovery.Scan());return ReadbackAttempt.Run(folder,candidate.Port+" | "+candidate.Identity,()=>{PhysicalSync.RequireSingle(candidate,DeviceDiscovery.Scan());return OperatingSystem.IsLinux()?SerialReadTransport.OpenBufferedBackup(candidate,false):new SerialReadTransport(candidate,firmwareOnly:false);},Thread.Sleep,n=>Dispatcher.UIThread.Post(()=>{if(progressActive){progress.Value=n;readState.Text=$"Reading database: {n}/128 packets confirmed.";BackupProgressChanged?.Invoke(readState.Text,n,128);}}));});
            progressActive=false;elapsed.Stop();
            string evidence=result.Archive??result.Folder;
            if(result.Success){
                var data=result.Database!;string sha=Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
                string parsed;try{var db=new NativeDatabase(data);var loadedAt=DateTimeOffset.UtcNow;var receipt=SessionBaseline.FromCompletedRead(result,candidate,loadedAt);acceptRead(data,candidate.Port,loadedAt);baselineAdapter=candidate;sessionBaseline=receipt;parsed=$"{db.Games.Count} games, {db.Cheats.Count} cheats. Cartridge workspace initialized from this physical read.";if(!IndependentDatabaseInstallation.CanAccess(candidate)&&PhysicalSync.CurrentState()!=PhysicalGuardState.Available)parsed+=" Synchronization is not authorized; discard pending edits before the next read to set up access.";}catch(InvalidDataException){// Corrupted cartridge cheat database. The read itself succeeded (evidence archived), so per spec treat the cartridge as having no games: install a valid empty 32768-byte image (0 games / 0 cheats) and let the user re-add games from the PC database. The session receipt still reflects the completed physical read, so a subsequent verified sync can overwrite the corrupt image.
                var loadedAt=DateTimeOffset.UtcNow;var receipt=SessionBaseline.FromCompletedRead(result,candidate,loadedAt);acceptRead(new byte[NativeDatabase.Size],candidate.Port,loadedAt);baselineAdapter=candidate;sessionBaseline=receipt;parsed="The GameShark does not contain a valid cheat database. Treating the cartridge as empty. Add the games you want from the PC database, then sync to rewrite it.";}catch(Exception e){parsed="Workspace initialization failed: "+e.Message+". Backup evidence retained.";}
                progress.Value=128;BackupProgressChanged?.Invoke("Database read complete — 128/128 packets",128,128);readState.Text="Read-only backup complete. "+parsed+"\nSHA-256: "+sha+"\nEvidence: "+evidence;report(readState.Text);
            }else{BackupProgressChanged?.Invoke("Database backup failed — no retry",(int)progress.Value,128);readState.Text="Backup failed; cartridge workspace unknown. No retry. Power cycle before another attempt.\n"+result.Error+"\nEvidence: "+evidence;report(readState.Text);}
            var duration=$"Database receiver: standard; elapsed including evidence archive: {elapsed.Elapsed.TotalSeconds:F2} s.";readState.Text+="\n"+duration;report(duration);
            if(result.ArchiveWarning is not null){readState.Text+="\n"+result.ArchiveWarning;report(result.ArchiveWarning);}
        }catch(Exception e){BackupProgressChanged?.Invoke("Database backup stopped",(int)progress.Value,128);readState.Text="Backup could not complete: "+e.Message;report(readState.Text);}finally{lockViews(false);Busy(false);ShowGuard();}
    }
    public async Task ReadSnapshot(Window? explicitOwner=null){
        var owner=explicitOwner??TopLevel.GetTopLevel(this) as Window;
        if(owner is null)return;
        pendingRetry=()=>ReadSnapshot(owner);
        if(!CanBackup&&!await PrepareRead(owner))return;
        if(!CanBackup||verified is not AdapterCandidate candidate){await NotifyUnavailable(owner);return;}
        if(!canRead()){report("Finish open operations and discard pending cartridge changes before backing up a snapshot.");return;}
        Busy(true);bool started=false,progressActive=false;int confirmed=0;
        try{
            lockViews(true);var folder=await pickFolder();if(folder is null)return;
            var dialog=new Window{Title="Back up stored snapshot",Width=540,SizeToContent=SizeToContent.Height,CanResize=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,RequestedThemeVariant=ThemeVariant.Dark,Background=new SolidColorBrush(Color.Parse("#172A63"))};
            var yes=new Button{Content="Start backup"};var no=new Button{Content="Cancel"};yes.Click+=(_,_)=>dialog.Close(true);no.Click+=(_,_)=>dialog.Close(false);
            dialog.Content=new StackPanel{Margin=new Thickness(18),Spacing=12,Children={new MainWindow.WarningIcon(),new TextBlock{Text="Selected: "+candidate.Port+". Confirm a snapshot has already been captured. Power off the Game Boy and disconnect the adapter for at least 10 seconds; then reconnect with Game Boy off. Start both devices fresh with only the experimental adapter connected, then enter normal GameShark snapshot backup/read readiness (not the cheat database transfer screen). Do not reset or disconnect during transfer. This is read only and does not capture a new game state. No automatic retry.",TextWrapping=TextWrapping.Wrap},new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,HorizontalAlignment=HorizontalAlignment.Right,Children={yes,no}}}};
            if(!await dialog.ShowDialog<bool>(owner))return;
            // Snapshot reads do not modify the cheat database or invalidate its session receipt.
            started=true;progressActive=true;
            progress.Maximum=225;progress.Value=0;readState.Text="Reading stored snapshot — 0/225 packets. Do not disconnect.";
            BackupProgressChanged?.Invoke(readState.Text,0,225);report(readState.Text);
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            var result=await Task.Run(()=>SnapshotBackupAttempt.RunPhysical(folder,candidate,n=>Dispatcher.UIThread.Post(()=>{if(!progressActive)return;confirmed=n;progress.Value=n;readState.Text=$"Snapshot backup — {n}/225 packets confirmed.";BackupProgressChanged?.Invoke(readState.Text,n,225);}),bufferedReceive:OperatingSystem.IsLinux()));
            elapsed.Stop();
            progressActive=false;string evidence=result.Archive??result.Folder;
            if(result.Success){
                confirmed=225;progress.Value=225;
                try{readState.Text=await importSnapshot(result.Native!);}
                catch(Exception e){readState.Text="Snapshot backup complete; library import failed: "+e.Message+". Import snapshot_complete.gbs manually from the evidence folder.";}
                readState.Text+="\nSHA-256: "+Convert.ToHexString(SHA256.HashData(result.Native!)).ToLowerInvariant();
            }else readState.Text="Snapshot backup failed; nothing imported. No retry.\n"+result.Error;
            readState.Text+="\nEvidence: "+evidence+"\n"+result.ArchiveWarning;
            BackupProgressChanged?.Invoke(result.Success?"Snapshot transfer verified — "+readState.Text.Split('\n')[0]:"Snapshot backup failed — no retry",confirmed,225);report(readState.Text);
            var duration=$"Snapshot receiver: standard; elapsed including evidence archive: {elapsed.Elapsed.TotalSeconds:F2} s.";readState.Text+="\n"+duration;report(duration);
        }catch(Exception e){if(started)BackupProgressChanged?.Invoke("Snapshot backup stopped — review evidence",confirmed,225);report("Snapshot backup stopped: "+e.Message);}
        finally{progressActive=false;lockViews(false);Busy(false);ShowGuard();}
    }


    public async Task RestoreSnapshot(Window owner,byte[] target,string title){
        pendingRetry=()=>RestoreSnapshot(owner,target,title);
        try{SnapshotRestoreProtocol.ValidateTarget(target);}catch(Exception e){report(e.Message);return;}
        if(!CanRestore||verified is not AdapterCandidate candidate){await PrepareWriteAccess(owner,true);return;}if(!canRead()){report("Finish or discard pending cartridge changes first.");return;}
        Busy(true);lockViews(true);bool active=false;int confirmed=0;
        try{
            async Task<bool> Ask(string caption,string message,string yesLabel,string noLabel="Cancel"){
                var dialog=new Window{Title=caption,Width=580,SizeToContent=SizeToContent.Height,CanResize=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,RequestedThemeVariant=ThemeVariant.Dark,Background=new SolidColorBrush(Color.Parse("#172A63"))};
                bool chosen=false;var yes=new Button{Content=yesLabel};var no=new Button{Content=noLabel};yes.Click+=(_,_)=>{chosen=true;dialog.Close(true);};no.Click+=(_,_)=>{chosen=true;dialog.Close(false);};if(noLabel=="No")dialog.Closing+=(_,e)=>{if(!chosen)e.Cancel=true;};
                dialog.Content=new StackPanel{Margin=new Thickness(18),Spacing=12,Children={new MainWindow.WarningIcon(),new TextBlock{Text=message,TextWrapping=TextWrapping.Wrap},new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,HorizontalAlignment=HorizontalAlignment.Right,Children={yes,no}}}};
                return await dialog.ShowDialog<bool>(owner);
            }
            bool independent=IndependentSnapshotInstallation.HasMarker();
            var destination=await pickFolder();if(destination is null)return;
            if(!await Ask("Detect cartridge and back up current snapshot","A fresh complete backup is required for every restoration. Power off the Game Boy, unplug the adapter for 10 seconds, reconnect both and prepare snapshot backup readiness. Keep the same cartridge inserted through the restore.","Start backup"))return;
            // Snapshot flash and cheat database are separate; retain the last cheat read.
            progress.Maximum=675;progress.Value=0;readState.Text="Pre-restore backup — reading current snapshot and cartridge identity";BackupProgressChanged?.Invoke(readState.Text,0,675);
            bool backupActive=true;
            var initial=await Task.Run(()=>SnapshotBackupAttempt.RunPhysical(destination,candidate,n=>Dispatcher.UIThread.Post(()=>{if(!backupActive)return;readState.Text=$"Pre-restore backup — {n}/225 acknowledged packets; total {n}/675.";progress.Value=n;BackupProgressChanged?.Invoke(readState.Text,n,675);}),bufferedReceive:OperatingSystem.IsLinux()));
            backupActive=false;
            if(!initial.Success||initial.ArchiveWarning is not null)throw new InvalidDataException("Mandatory detection backup failed; no restore attempted. "+initial.Error+" "+initial.ArchiveWarning);
            var identity=TransferIdentity.Require(initial.Native!.AsSpan(4,15).ToArray());string probeEvidence=initial.Archive??initial.Folder;
            report("Fresh pre-restore backup saved: "+probeEvidence);
            report(await importSnapshot(initial.Native!));
            var transferIdentity=TransferIdentity.Require(identity);var transferHex=Convert.ToHexString(transferIdentity);
            var expectedHash=ControlledUpload.Hash(SnapshotRestoreProtocol.ExpectedWithIdentity(target,transferIdentity));
            bool OnUi(Func<Task<bool>> action){var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);Dispatcher.UIThread.Post(async()=>{try{completion.TrySetResult(await action());}catch(Exception e){completion.TrySetException(e);}});return completion.Task.GetAwaiter().GetResult();}
            bool Ready(SnapshotRestoreStage stage)=>OnUi(()=>Ask("Snapshot restore — "+stage,stage switch{
                SnapshotRestoreStage.Backup=>throw new InvalidOperationException("Detection backup already completed."),
                SnapshotRestoreStage.Upload=>"WRITE. Keep the confirmed inserted game connected. "+" Turn the Game Boy off, disconnect the link, unplug the experimental adapter for at least 10 seconds, reconnect USB and reconnect link with the Game Boy off. Power on and prepare normal GameShark snapshot restore readiness. Keep the physically inserted game and GameShark connected throughout both stages. Do not disconnect during upload.",
                _=>"Independent readback. All upload frames acknowledged and adapter idle confirmed; flash is not yet verified. Power the Game Boy off and disconnect the adapter for at least 10 seconds, reconnect with Game Boy off, restart and prepare normal snapshot backup readiness. Do not load, capture or change the stored snapshot until verification completes."
            },"Ready"));
            bool Approve(string before,string after)=>OnUi(()=>Ask("Authorize one snapshot restoration","This write replaces the existing 56 KiB snapshot flash. The previous snapshot has been backed up in the evidence folder. Flash may be corrupted if interrupted. No retries. An incomplete or uncertain restoration blocks further operations. "+(independent?"Independent readback is mandatory.":"Readback is optional; declining it records an acknowledged but independently unverified upload.")+" Confirm the transfer identifier matches the physically inserted game, not the snapshot title.\nIdentity source: "+probeEvidence+"\n\nSelected: "+title+"\nAdapter: "+candidate.Port+"\nTransfer identifier: "+transferHex+"\nOriginal target SHA-256: "+after+"\nExpected readback SHA-256: "+expectedHash,"Authorize one restore"));
            active=true;confirmed=225;progress.Maximum=675;progress.Value=225;BackupProgressChanged?.Invoke("Snapshot restore — waiting for authorization",225,675);
            var result=await Task.Run(()=>SnapshotRestoreSession.RunPhysical(destination,target,transferIdentity,candidate,Ready,Approve,p=>Dispatcher.UIThread.Post(()=>{if(!active)return;confirmed=225+p.TotalPackets;progress.Value=confirmed;readState.Text=$"{p.Stage} — {p.Packets}/225 acknowledged packets; total {confirmed}/675.";BackupProgressChanged?.Invoke(readState.Text,confirmed,675);}),()=>OnUi(()=>Ask("Confirm restoration readback","Upload completed and adapter idle was confirmed. Perform an independent readback to verify every byte? If you choose No, the upload will be recorded as unverified.","Yes","No")),preRestoreBackup:initial));
            active=false;if(result.Result.PhysicalVerified){confirmed=675;progress.Value=675;}else if(result.Result.ReadbackDeclined){confirmed=450;progress.Maximum=450;progress.Value=450;}
            readState.Text=$"Snapshot restore: {result.Result.Status}\nEvidence: {result.Archive??result.Result.Folder}\n{result.Result.Error}\n{result.Warning}";
            if(result.Result.Upload?.AckDiagnostic is { } diagnostic)readState.Text+="\n"+diagnostic.Summary;
            if(result.Result.Status=="Uncertain")readState.Text+="\nPreserve evidence. A blocked transfer command can offer a request-only recovery review when eligible. Do not attempt a transfer until the hold is resolved.";
            BackupProgressChanged?.Invoke(result.Result.PhysicalVerified?"Snapshot restore verified — exact readback and sealed history.":result.Result.ReadbackDeclined?"Upload completed — independent readback declined; NOT verified.":"Snapshot restore stopped — review evidence",confirmed,result.Result.ReadbackDeclined?450:675);report(readState.Text);
        }catch(Exception e){BackupProgressChanged?.Invoke("Snapshot restore stopped — review evidence",confirmed,675);report("Snapshot restore stopped: "+e.Message+"\nEvidence: "+(IndependentSnapshotInstallation.HasMarker()?IndependentSnapshotInstallation.HistoryRoot:RepeatableSnapshotHistory.Root));}
        finally{active=false;lockViews(false);Busy(false);ShowGuard();}
    }

}
