using Microsoft.Data.Sqlite;
namespace GameShark.Library;

// Comparison is observational: no merges, writes, or identity guesses from cartridge-local IDs.
public sealed record CartridgeReadback(byte[] Bytes, string ImportedUtc);
public sealed record GameComparison(GameRecord? Pc,GameRecord? Cart,bool Review,bool LocalEdit)
{
    public string Name=>Pc?.Name??Cart!.Name;
    public bool Different=>Pc is not null&&Cart is not null&&(Pc.Name!=Cart.Name||Pc.Flags!=Cart.Flags);
}
public sealed record CheatComparison(CheatRecord? Pc,CheatRecord? Cart,bool Review,bool DuplicateName,bool LocalEdit)
{
    public string Name=>Pc?.Name??Cart!.Name;
    public bool Different=>Pc is not null&&Cart is not null&&(Pc.Name!=Cart.Name||Pc.Code!=Cart.Code||Pc.Flags!=Cart.Flags);
}
public sealed class CartridgeComparison
{
    private readonly NativeDatabase pc,original;
    private readonly NativeDatabase? cart;
    public bool HasReadback=>cart is not null;
    public IReadOnlyList<GameComparison> Games {get;}
    public static bool SameName(string a,string b)=>string.Equals(a.Trim(),b.Trim(),StringComparison.OrdinalIgnoreCase);
    public CartridgeComparison(CheatCollection collection,CartridgeReadback? readback)
    {
        pc=collection.Database;original=new NativeDatabase(collection.Original);cart=readback is null?null:new NativeDatabase(readback.Bytes);
        var rows=new List<GameComparison>();var used=new HashSet<int>();
        var remote=cart?.Games??Array.Empty<GameRecord>();
        foreach(var g in pc.Games){
            var matches=remote.Where(r=>SameName(g.Name,r.Name)).ToArray();
            bool unique=pc.Games.Count(p=>SameName(p.Name,g.Name))==1;
            GameRecord? match=unique&&matches.Length==1?matches[0]:null;
            bool review=HasReadback&&(!unique||matches.Length>1);
            // Renamed games may be matched using their original name in a future explicit mapping UI.
            if(match is not null)used.Add(match.Index);
            rows.Add(new(g,match,review,g!=original.Games[g.Index]));
        }
        foreach(var r in remote.Where(r=>!used.Contains(r.Index)))rows.Add(new(null,r,pc.Games.Any(g=>SameName(g.Name,r.Name))||remote.Count(g=>SameName(g.Name,r.Name))>1,false));
        Games=rows.AsReadOnly();
    }
    public IReadOnlyList<CheatComparison> Cheats(GameComparison game)
    {
        var p=game.Pc is null?Array.Empty<CheatRecord>():pc.Cheats.Where(c=>c.GameId==game.Pc.Id).ToArray();
        var r=game.Cart is null?Array.Empty<CheatRecord>():cart!.Cheats.Where(c=>c.GameId==game.Cart.Id).ToArray();
        var pairs=new Dictionary<int,(CheatRecord Cart,bool Review)>();var used=new HashSet<int>();
        bool Exact(CheatRecord a,CheatRecord b)=>SameName(a.Name,b.Name)&&a.Code==b.Code;
        bool Related(CheatRecord a,CheatRecord b)=>SameName(a.Name,b.Name)||a.Code==b.Code;
        // Unique exact name+code pairs first; flags are compared, never assumed equivalent.
        foreach(var a in p){var hits=r.Where(b=>Exact(a,b)).ToArray();if(hits.Length==1&&p.Count(x=>Exact(x,hits[0]))==1){pairs.Add(a.Index,(hits[0],false));used.Add(hits[0].Index);}}
        var left=p.Where(a=>!pairs.ContainsKey(a.Index)).ToArray();var right=r.Where(b=>!used.Contains(b.Index)).ToArray();
        // A unique remaining same-code or same-name pair is only a proposed correspondence.
        // Competing matches (including exact pairs already consumed) remain separate for review.
        foreach(var a in left){var hits=right.Where(b=>Related(a,b)).ToArray();if(hits.Length!=1)continue;var b=hits[0];if(left.Count(x=>Related(x,b))!=1||r.Count(x=>Related(a,x))!=1||p.Count(x=>Related(x,b))!=1)continue;pairs.Add(a.Index,(b,true));used.Add(b.Index);}
        bool Dup(CheatRecord a,CheatRecord[] side)=>side.Count(b=>SameName(a.Name,b.Name))>1;
        var result=new List<CheatComparison>();
        foreach(var a in p){bool local=a!=original.Cheats[a.Index];if(pairs.TryGetValue(a.Index,out var pair))result.Add(new(a,pair.Cart,game.Review||pair.Review,Dup(a,p)||Dup(pair.Cart,r),local));else result.Add(new(a,null,game.Review||r.Any(b=>Related(a,b)),Dup(a,p),local));}
        foreach(var b in r.Where(b=>!used.Contains(b.Index)))result.Add(new(null,b,game.Review||p.Any(a=>Related(a,b)),Dup(b,r),false));
        return result.AsReadOnly();
    }
}

// Per-PC-collection comparison image, explicitly imported by operator. Import time is not capture time.
public sealed class CartridgeReadbacks
{
    private readonly string connection;
    public CartridgeReadbacks(string path){connection=new SqliteConnectionStringBuilder{DataSource=Path.GetFullPath(path)}.ToString();using var c=Open();using var q=c.CreateCommand();q.CommandText="CREATE TABLE IF NOT EXISTS cartridge_readbacks(collection_id TEXT PRIMARY KEY, data BLOB NOT NULL, sha TEXT NOT NULL, imported TEXT NOT NULL)";q.ExecuteNonQuery();}
    private SqliteConnection Open(){var c=new SqliteConnection(connection);c.Open();return c;}
    public void Save(string id,byte[] data,DateTimeOffset now){_=new NativeDatabase(data);using var c=Open();using var q=c.CreateCommand();q.CommandText="INSERT INTO cartridge_readbacks VALUES($id,$data,$sha,$time) ON CONFLICT(collection_id) DO UPDATE SET data=excluded.data,sha=excluded.sha,imported=excluded.imported";q.Parameters.AddWithValue("$id",id);q.Parameters.AddWithValue("$data",data);q.Parameters.AddWithValue("$sha",SnapshotLibrary.Hash(data));q.Parameters.AddWithValue("$time",now.ToUniversalTime().ToString("O"));q.ExecuteNonQuery();}
    public CartridgeReadback? Load(string id){using var c=Open();using var q=c.CreateCommand();q.CommandText="SELECT data,sha,imported FROM cartridge_readbacks WHERE collection_id=$id";q.Parameters.AddWithValue("$id",id);using var r=q.ExecuteReader();if(!r.Read())return null;var b=(byte[])r.GetValue(0);if(SnapshotLibrary.Hash(b)!=r.GetString(1))throw new InvalidDataException("Cartridge comparison checksum mismatch.");_=new NativeDatabase(b);return new(b,r.GetString(2));}
    public void Clear(string id){using var c=Open();using var q=c.CreateCommand();q.CommandText="DELETE FROM cartridge_readbacks WHERE collection_id=$id";q.Parameters.AddWithValue("$id",id);q.ExecuteNonQuery();}
}
