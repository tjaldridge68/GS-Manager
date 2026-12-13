namespace GameShark.Library;

// Prepared offline transfer. The workspace is untouched until Apply; a stale draft is rejected.
public sealed class DirectTransfer
{
    private readonly byte[] source;
    private readonly string baseline;
    private readonly int? destinationGame,destinationCheat;
    private readonly bool wholeGame,unchanged,preview,provisional;
    public string ReviewText {get;}
    public bool NeedsReview=>destinationCheat is not null&&!unchanged;
    public bool Unchanged=>unchanged;
    private DirectTransfer(byte[] source,string baseline,bool wholeGame,int? game,int? cheat,bool unchanged,string text,bool preview,bool provisional)
    {this.source=(byte[])source.Clone();this.baseline=baseline;this.wholeGame=wholeGame;destinationGame=game;destinationCheat=cheat;this.unchanged=unchanged;this.preview=preview;this.provisional=provisional;ReviewText=text;}
    public static DirectTransfer Prepare(MasterLibrary master,CartridgeWorkspace workspace,string gameId,string? cheatId=null)
    {
        var preview=workspace.IsPreview;var input=(preview||workspace.AllowsAuthoredTransfer)?master.BuildPreviewTransfer(gameId,cheatId):(master.BuildTransfer(gameId,cheatId),false);var bytes=input.Item1;var provisional=input.Item2;var src=new NativeDatabase(bytes);var pending=workspace.Pending;var cart=new NativeDatabase(pending);var hash=SnapshotLibrary.Hash(pending);var game=src.Games.Single();
        var matches=cart.Games.Where(g=>CartridgeComparison.SameName(g.Name,game.Name)).ToArray();
        if(matches.Length>1)throw new InvalidOperationException("Ambiguous cartridge game name; resolve identity first.");
        if(matches.Length==0){CartridgeWorkspace.EnsureCapacity(cart,1,src.Cheats.Count);return new(bytes,hash,true,null,null,false,cheatId is null?"Add "+game.Name+" and its cheats to the pending cartridge?":"Add "+game.Name+" with the selected cheat to the pending cartridge?",preview,provisional);}
        var target=matches[0];
        if(target.Name!=game.Name||!NativeFlags.SameGameMetadata(game.Flags,target.Flags))throw new InvalidOperationException("Game metadata differs; review game identity before transferring cheats.");
        if(cheatId is null)throw new InvalidOperationException("Game already present. Select individual cheats to add or review.");
        var cheat=src.Cheats.Single();var candidates=cart.Cheats.Where(c=>c.GameId==target.Id).ToArray();
        var exact=candidates.Where(c=>c.Name==cheat.Name&&c.Code==cheat.Code).ToArray();
        if(exact.Length==1)return new(bytes,hash,false,target.Index,null,true,"Already present; native cartridge flags retained.",preview,provisional);
        var related=candidates.Where(c=>CartridgeComparison.SameName(c.Name,cheat.Name)||c.Code==cheat.Code).ToArray();
        if(related.Length>1)throw new InvalidOperationException("Multiple possible cheat matches. Nothing changed; review names/codes individually.");
        if(related.Length==0){CartridgeWorkspace.EnsureCapacity(cart,0,1);return new(bytes,hash,false,target.Index,null,false,"Add "+cheat.Name+" | "+cheat.Code+" to "+game.Name+"?",preview,provisional);}
        var old=related.Single();
        return new(bytes,hash,false,target.Index,old.Index,false,$"{game.Name}\nCurrent cartridge: {old.Name} | {old.Code}\nPC Database: {cheat.Name} | {cheat.Code}\nReplace only the pending description/code? Existing cartridge flags are retained.",preview,provisional);
    }
    public void Apply(CartridgeWorkspace workspace,bool approveReplacement=false)
    {
        if(workspace.IsPreview!=preview||SnapshotLibrary.Hash(workspace.Pending)!=baseline)throw new InvalidOperationException("Cartridge draft changed since review. Compare again.");
        if(provisional&&!preview&&!workspace.AllowsAuthoredTransfer)throw new InvalidOperationException("Live authored transfer is not enabled.");
        if(unchanged)return;
        if(NeedsReview&&!approveReplacement)throw new InvalidOperationException("Explicit conflict approval required.");
        var collection=new CheatCollection("transfer","In-memory PC transfer",source,source,[],[]);
        if(wholeGame)workspace.AddGame(collection,0);
        else if(destinationCheat is int index)workspace.ReplaceCheat(collection,0,index);
        else workspace.AddCheat(collection,0,destinationGame!.Value);
        if(provisional){if(preview)workspace.MarkProvisional();else workspace.MarkAuthored();}
    }
}
