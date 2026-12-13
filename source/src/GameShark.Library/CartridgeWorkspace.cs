using System.Buffers.Binary;
namespace GameShark.Library;

// Session-scoped cartridge draft. No file import is a verified live readback.
// Only a transport coordinator may establish a production baseline after a fresh read.
public sealed class CartridgeWorkspace
{
    private byte[]? last,pending;
    private bool baselineProvisional,pendingProvisional,pendingAuthored;
    public CartridgeWorkspace(bool allowAuthoredTransfer=false){AllowsAuthoredTransfer=allowAuthoredTransfer;}
    public bool AllowsAuthoredTransfer {get;}
    public bool HasPendingAuthoredMetadata=>pendingAuthored;
    internal void MarkAuthored(){if(IsPreview||!AllowsAuthoredTransfer)throw new InvalidOperationException("Live authored transfer is not enabled.");if(Dirty)pendingAuthored=true;}
    public bool IsPreview {get;private set;}
    public bool HasProvisionalMetadata=>pendingProvisional;
    internal void MarkProvisional(){if(!IsPreview)throw new InvalidOperationException("Preview metadata cannot enter a live workspace.");if(Dirty)pendingProvisional=true;}
    public bool Ready=>last is not null;
    public bool Dirty=>Ready&&!last!.AsSpan().SequenceEqual(pending!);
    public DateTimeOffset? LoadedAt {get;private set;}
    public byte[] Last=> (byte[])(last??throw new InvalidOperationException("Read the cartridge first.")).Clone();
    public byte[] Pending=> (byte[])(pending??throw new InvalidOperationException("Read the cartridge first.")).Clone();
    public CartridgeReadback? Comparison=>Ready?new(Pending,LoadedAt!.Value.ToUniversalTime().ToString("O")):null;
    public void Begin(byte[] bytes,DateTimeOffset time)=>BeginCore(bytes,time,false);
    public void BeginPreview(byte[] bytes,DateTimeOffset time)=>BeginCore(bytes,time,true);
    private void BeginCore(byte[] bytes,DateTimeOffset time,bool preview){if(Dirty)throw new InvalidOperationException("Sync or discard pending changes before another readback.");_=new NativeDatabase(bytes);last=(byte[])bytes.Clone();pending=(byte[])bytes.Clone();LoadedAt=time;IsPreview=preview;baselineProvisional=pendingProvisional=pendingAuthored=false;}
    // A confirmed fresh read attempt invalidates the previous clean session baseline.
    public void InvalidateReadback(){if(Dirty)throw new InvalidOperationException("Discard pending changes before another readback.");last=null;pending=null;LoadedAt=null;IsPreview=false;baselineProvisional=pendingProvisional=pendingAuthored=false;}
    public void Discard(){if(Ready){pending=Last;pendingProvisional=baselineProvisional;pendingAuthored=false;}}
    public byte[] SyncTarget(){if(IsPreview)throw new InvalidOperationException("Test readback is not a live cartridge baseline.");return PrepareSyncTarget();}
    public byte[] SimulationTarget(){if(!IsPreview)throw new InvalidOperationException("Simulation requires a preview workspace.");return PrepareSyncTarget();}
    // Do not rewrite a clean baseline; normalize only a modified synchronization target.
    private byte[] PrepareSyncTarget(){var bytes=ValidateComplete();return Dirty?NativeFlags.ClearActiveGames(bytes):bytes;}
    public byte[] ExportTarget(){if(pendingAuthored)throw new InvalidOperationException("Verify the authored records on the cartridge before exporting the native image.");if(pendingProvisional)throw new InvalidOperationException("Preview contains unverified metadata. Native export is blocked; discard or load a clean test baseline.");return ValidateComplete();}
    public byte[] PendingForImport(){if(pendingAuthored)throw new InvalidOperationException("Verify the authored records on the cartridge before copying native metadata to the PC Database.");if(pendingProvisional)throw new InvalidOperationException("Preview contains unverified metadata. Copying back to the PC Database is blocked to preserve metadata provenance; discard or load a clean test baseline.");return Pending;}
    public void AcceptSimulatedReadback(byte[] observed,DateTimeOffset time){var target=SimulationTarget();if(!target.AsSpan().SequenceEqual(observed))throw new InvalidDataException("Simulated readback mismatch; changes retained.");last=(byte[])observed.Clone();pending=(byte[])observed.Clone();LoadedAt=time;baselineProvisional=pendingProvisional;}
    private byte[] ValidateComplete(){var b=Pending;var d=new NativeDatabase(b);if(d.Games.Count==0)throw new InvalidDataException("Add at least one game before syncing.");var empty=d.Games.FirstOrDefault(g=>!d.Cheats.Any(c=>c.GameId==g.Id));if(empty is not null)throw new InvalidDataException($"{empty.Name} has no cheats in the pending cartridge. Add a cheat or remove the game before syncing.");return b;}
    // Must only be called with an independent post-write read, not the transmitted buffer.
    public void AcceptVerifiedReadback(byte[] observed,DateTimeOffset time){var target=SyncTarget();if(!target.AsSpan().SequenceEqual(observed))throw new InvalidDataException("Readback mismatch; pending changes retained. Recovery review required.");last=(byte[])observed.Clone();pending=(byte[])observed.Clone();LoadedAt=time;pendingAuthored=false;}
    internal static void EnsureCapacity(NativeDatabase db,int extraGames,int extraCheats)
    {
        if(db.Games.Count+extraGames>255)throw new InvalidDataException($"Game capacity: {db.Games.Count}/255 used; this transfer needs {extraGames} more game slot(s). Remove a game from the pending cartridge first.");
        if(db.Cheats.Count+extraCheats>NativeDatabase.TableLimit)throw new InvalidDataException($"Cheat capacity: {db.Cheats.Count}/{NativeDatabase.TableLimit} used; this transfer needs {extraCheats} more cheat slot(s), but only {NativeDatabase.TableLimit-db.Cheats.Count} remain. Remove cheats or transfer fewer codes.");
    }
    private static byte[] Record(byte[] b,bool cheat,int index)=>b.AsSpan((cheat?NativeDatabase.Region:0)+2+index*18,18).ToArray();
    private static List<byte[]> Records(byte[] b,bool cheat,int count)=>Enumerable.Range(0,count).Select(i=>Record(b,cheat,i)).ToList();
    private void Modify(Action<NativeDatabase,List<byte[]>,List<byte[]>> action){var b=Pending;var db=new NativeDatabase(b);var games=Records(b,false,db.Games.Count);var cheats=Records(b,true,db.Cheats.Count);action(db,games,cheats);
        if(games.Count>255||cheats.Count>NativeDatabase.TableLimit)throw new InvalidDataException("Cartridge capacity exceeded.");
        void Write(int offset,int oldCount,List<byte[]> rows){int used=2+oldCount*18;if(rows.Count!=oldCount&&b.AsSpan(offset+used,NativeDatabase.Region-used).ToArray().Any(x=>x!=0))throw new InvalidDataException("Unknown nonzero unused table bytes: structural editing blocked.");if(rows.Count!=oldCount)Array.Clear(b,offset+2,NativeDatabase.Region-2);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(offset,2),(ushort)rows.Count);for(int i=0;i<rows.Count;i++)rows[i].CopyTo(b,offset+2+i*18);}
        Write(0,db.Games.Count,games);Write(NativeDatabase.Region,db.Cheats.Count,cheats);_=new NativeDatabase(b);
        // If inverse edits restore precisely the original record multiset, restore original ordering too.
        var baseline=Last;var original=new NativeDatabase(baseline);
        bool SameRows(List<byte[]> rows,bool cheat,int count)=>rows.Select(x=>Convert.ToHexString(x)).Order(StringComparer.Ordinal).SequenceEqual(Records(baseline,cheat,count).Select(x=>Convert.ToHexString(x)).Order(StringComparer.Ordinal));
        if(SameRows(games,false,original.Games.Count)&&SameRows(cheats,true,original.Cheats.Count))b=baseline;
        pending=b;if(!Dirty){pendingProvisional=baselineProvisional;pendingAuthored=false;}
    }
    public void RemoveGame(int index)=>Modify((db,g,c)=>{var id=db.Games[index].Id;g.RemoveAt(index);c.RemoveAll(r=>r[0]==id);});
    public bool CanRemoveCheat(int index){if(!Ready)return false;var db=new NativeDatabase(Pending);return index>=0&&index<db.Cheats.Count&&db.Cheats.Count(c=>c.GameId==db.Cheats[index].GameId)>1;}
    public void RemoveCheat(int index)=>Modify((db,g,c)=>{var selected=db.Cheats[index];if(db.Cheats.Count(x=>x.GameId==selected.GameId)<=1)throw new InvalidDataException("A cartridge game must have at least one cheat. Remove the game instead, or add another cheat first.");c.RemoveAt(index);});
    public void SetCheatEnabled(int index,bool enabled)=>Modify((db,g,c)=>{
        // Only modifies the in-memory pending image. No transport call or baseline update.
        var cheat=db.Cheats[index];
        if(cheat.Enabled is null)throw new InvalidOperationException("Cheat flag state is not yet validated for this record type.");
        c[index][1]=(byte)(enabled?cheat.Flags|NativeFlags.EnabledCheatBit:cheat.Flags&~NativeFlags.EnabledCheatBit);
    });
    public void AddGame(CheatCollection source,int gameIndex)=>Modify((db,g,c)=>{
        var pc=source.Database;var game=pc.Games[gameIndex];if(db.Games.Any(x=>CartridgeComparison.SameName(x.Name,game.Name)))throw new InvalidOperationException("A game with this name already exists on the cartridge; review the match first.");
        EnsureCapacity(db,1,pc.Cheats.Count(x=>x.GameId==game.Id));var used=db.Games.Select(x=>x.Id).ToHashSet();var id=!used.Contains(game.Id)?game.Id:(Enumerable.Range(1,255).Append(0).Where(x=>!used.Contains((byte)x)).Select(x=>(byte?)x).FirstOrDefault()??throw new InvalidDataException("No free game ID."));
        var record=Record(source.Working,false,gameIndex);record[0]=id;
        // Insert in native alphabetical order, preserving existing relative order and IDs.
        int insert=db.Games.ToList().FindIndex(x=>StringComparer.OrdinalIgnoreCase.Compare(x.Name,game.Name)>0);
        g.Insert(insert<0?g.Count:insert,record);foreach(var cheat in pc.Cheats.Where(x=>x.GameId==game.Id)){var row=Record(source.Working,true,cheat.Index);row[0]=id;c.Add(row);}
    });
    public void AddCheat(CheatCollection source,int cheatIndex,int cartGameIndex)=>Modify((db,g,c)=>{
        var pc=source.Database;var cheat=pc.Cheats[cheatIndex];var dest=db.Games[cartGameIndex];if(!CartridgeComparison.SameName(pc.Games.Single(x=>x.Id==cheat.GameId).Name,dest.Name))throw new InvalidOperationException("Game identity differs.");if(db.Cheats.Any(x=>x.GameId==dest.Id&&CartridgeComparison.SameName(x.Name,cheat.Name)))throw new InvalidOperationException("Duplicate cheat description on cartridge; resolve the conflict first.");EnsureCapacity(db,0,1);var row=Record(source.Working,true,cheatIndex);row[0]=dest.Id;c.Add(row);
    });
    public void ReplaceCheat(CheatCollection source,int cheatIndex,int cartCheatIndex)=>Modify((db,g,c)=>{
        var pc=source.Database;var src=pc.Cheats[cheatIndex];var dest=db.Cheats[cartCheatIndex];if(!CartridgeComparison.SameName(pc.Games.Single(x=>x.Id==src.GameId).Name,db.Games.Single(x=>x.Id==dest.GameId).Name))throw new InvalidOperationException("Game identity differs.");if(!CartridgeComparison.SameName(src.Name,dest.Name)&&db.Cheats.Any(x=>x.Index!=dest.Index&&x.GameId==dest.GameId&&CartridgeComparison.SameName(x.Name,src.Name)))throw new InvalidOperationException("Duplicate cheat description on cartridge.");var row=Record(source.Working,true,cheatIndex);row[0]=dest.GameId;row[1]=dest.Flags;c[cartCheatIndex]=row;
    });
}
