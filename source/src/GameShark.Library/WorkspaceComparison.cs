namespace GameShark.Library;

// One read-only projection of the permanent PC Database and current pending cartridge.
// No native ID allocation, capacity truncation or copying to an intermediate collection.
public sealed record WorkspaceGame(MasterGame? Pc, GameRecord? Cart, bool Review)
{
    public string Name => Pc?.Name ?? Cart!.Name;
    public bool Different => Pc is not null && Cart is not null && (Pc.Name != Cart.Name || (Pc.Flags is byte flags && !NativeFlags.SameGameMetadata(flags,Cart.Flags)));
}
public sealed record WorkspaceCheat(MasterCheat? Pc, CheatRecord? Cart, bool Review, bool DuplicateName)
{
    public string Name => Pc?.Name ?? Cart!.Name;
    public bool Different => Pc is not null && Cart is not null && (Pc.Name != Cart.Name || Pc.Code != Cart.Code || (Pc.Flags is byte flags && !NativeFlags.SameCheatMetadata(flags,Cart.Flags)));
}
public sealed class WorkspaceComparison
{
    private readonly NativeDatabase? cart;
    public bool Ready => cart is not null;
    public IReadOnlyList<WorkspaceGame> Games {get;}
    private static bool Same(string a,string b)=>CartridgeComparison.SameName(a,b);
    public WorkspaceComparison(MasterGame[] pc, CartridgeWorkspace workspace)
    {
        cart=workspace.Ready?new NativeDatabase(workspace.Pending):null;
        var remote=cart?.Games??Array.Empty<GameRecord>();var used=new HashSet<int>();var rows=new List<WorkspaceGame>();
        foreach(var g in pc){var matches=remote.Where(r=>Same(g.Name,r.Name)).ToArray();bool unique=pc.Count(p=>Same(p.Name,g.Name))==1;var match=unique&&matches.Length==1?matches[0]:null;if(match is not null)used.Add(match.Index);rows.Add(new(g,match,Ready&&(!unique||matches.Length>1)));}
        foreach(var r in remote.Where(r=>!used.Contains(r.Index)))rows.Add(new(null,r,pc.Any(g=>Same(g.Name,r.Name))||remote.Count(g=>Same(g.Name,r.Name))>1));
        Games=rows.AsReadOnly();
    }
    public IReadOnlyList<WorkspaceCheat> Cheats(WorkspaceGame game)
    {
        var p=game.Pc?.Cheats??Array.Empty<MasterCheat>();var r=game.Cart is null?Array.Empty<CheatRecord>():cart!.Cheats.Where(c=>c.GameId==game.Cart.Id).ToArray();
        bool Exact(MasterCheat a,CheatRecord b)=>Same(a.Name,b.Name)&&a.Code==b.Code;
        bool Related(MasterCheat a,CheatRecord b)=>Same(a.Name,b.Name)||a.Code==b.Code;
        var pairs=new Dictionary<string,(CheatRecord Cart,bool Review)>();var used=new HashSet<int>();
        foreach(var a in p){var hits=r.Where(b=>Exact(a,b)).ToArray();if(hits.Length==1&&p.Count(x=>Exact(x,hits[0]))==1){pairs.Add(a.Id,(hits[0],false));used.Add(hits[0].Index);}}
        var left=p.Where(a=>!pairs.ContainsKey(a.Id)).ToArray();var right=r.Where(b=>!used.Contains(b.Index)).ToArray();
        foreach(var a in left){var hits=right.Where(b=>Related(a,b)).ToArray();if(hits.Length!=1)continue;var b=hits[0];if(left.Count(x=>Related(x,b))!=1||r.Count(x=>Related(a,x))!=1||p.Count(x=>Related(x,b))!=1)continue;pairs.Add(a.Id,(b,true));used.Add(b.Index);}
        bool Pdup(MasterCheat a)=>p.Count(b=>Same(a.Name,b.Name))>1;bool Rdup(CheatRecord a)=>r.Count(b=>Same(a.Name,b.Name))>1;
        var result=new List<WorkspaceCheat>();foreach(var a in p){if(pairs.TryGetValue(a.Id,out var pair))result.Add(new(a,pair.Cart,game.Review||pair.Review,Pdup(a)||Rdup(pair.Cart)));else result.Add(new(a,null,game.Review||r.Any(b=>Related(a,b)),Pdup(a)));}
        foreach(var b in r.Where(b=>!used.Contains(b.Index)))result.Add(new(null,b,game.Review||p.Any(a=>Related(a,b)),Rdup(b)));
        return result.AsReadOnly();
    }
}
