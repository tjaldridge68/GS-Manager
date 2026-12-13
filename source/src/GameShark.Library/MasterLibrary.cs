using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
namespace GameShark.Library;

public sealed record MasterCheat(string Id,string Name,string Code,byte? Flags);
public sealed record MasterGame(string Id,string Name,byte? Flags,MasterCheat[] Cheats);
// Independent PC library. Native IDs are assigned only when creating a bounded staging image.
// Authored PC entries retain null provenance; 0x02 is observed on hardware. Explicitly enabled live transfer may stage the same defaults for verification.
public sealed class MasterLibrary
{
    private readonly string connection;
    public MasterLibrary(string path){connection=new SqliteConnectionStringBuilder{DataSource=Path.GetFullPath(path)}.ToString();using var c=Open();using var q=c.CreateCommand();q.CommandText="CREATE TABLE IF NOT EXISTS master_library_v1(slot INTEGER PRIMARY KEY CHECK(slot=1), data TEXT NOT NULL, sha TEXT NOT NULL)";q.ExecuteNonQuery();q.CommandText="CREATE TABLE IF NOT EXISTS master_sources_v1(sha TEXT PRIMARY KEY,data BLOB NOT NULL)";q.ExecuteNonQuery();q.CommandText="INSERT OR IGNORE INTO master_library_v1 VALUES(1,$data,$sha)";q.Parameters.AddWithValue("$data","[]");q.Parameters.AddWithValue("$sha",Hash("[]"));q.ExecuteNonQuery();}
    private SqliteConnection Open(){var c=new SqliteConnection(connection);c.Open();return c;}
    private static string Hash(string text)=>SnapshotLibrary.Hash(Encoding.UTF8.GetBytes(text));
    private static string Id()=>Guid.NewGuid().ToString("N");
    private static bool Same(string a,string b)=>CartridgeComparison.SameName(a,b);
    private static string Name(string text,int max){text=text.Trim();if(text.Length==0||text.Length>max||text.Any(c=>c<32||c>126))throw new ArgumentException($"Use 1–{max} printable ASCII characters.");return text;}
    private static string NativeName(string text,int width){if(string.IsNullOrWhiteSpace(text)||text.Length>width||text.Any(c=>c<32||c>126))throw new InvalidDataException("Invalid native record name.");return text.PadRight(width);}
    private static string Code(string text){if(text.Length!=8||!text.All(Uri.IsHexDigit))throw new ArgumentException("Enter eight hexadecimal digits.");return text.ToUpperInvariant();}
    private static MasterGame[] Read(SqliteConnection c,SqliteTransaction? t=null){using var q=c.CreateCommand();q.Transaction=t;q.CommandText="SELECT data,sha FROM master_library_v1 WHERE slot=1";using var r=q.ExecuteReader();if(!r.Read())throw new InvalidDataException("Master library missing.");var json=r.GetString(0);if(Hash(json)!=r.GetString(1))throw new InvalidDataException("Master library checksum mismatch.");return JsonSerializer.Deserialize<MasterGame[]>(json)??throw new InvalidDataException("Invalid master library.");}
    public MasterGame[] List(){using var c=Open();return Read(c);}
    private void Change(Action<List<MasterGame>> edit,byte[]? source=null){using var c=Open();using var t=c.BeginTransaction();var rows=Read(c,t).ToList();edit(rows);string json=JsonSerializer.Serialize(rows);using var q=c.CreateCommand();q.Transaction=t;q.CommandText="UPDATE master_library_v1 SET data=$data,sha=$sha WHERE slot=1";q.Parameters.AddWithValue("$data",json);q.Parameters.AddWithValue("$sha",Hash(json));if(q.ExecuteNonQuery()!=1)throw new InvalidDataException("Master library update failed.");if(source is not null){using var a=c.CreateCommand();a.Transaction=t;a.CommandText="INSERT OR IGNORE INTO master_sources_v1 VALUES($sha,$data)";a.Parameters.AddWithValue("$sha",SnapshotLibrary.Hash(source));a.Parameters.AddWithValue("$data",source);a.ExecuteNonQuery();}t.Commit();}
    private static int Find(List<MasterGame> rows,string id){int i=rows.FindIndex(g=>g.Id==id);return i>=0?i:throw new KeyNotFoundException("Select a game.");}
    private static int FindCheat(MasterGame g,string id){int i=Array.FindIndex(g.Cheats,c=>c.Id==id);return i>=0?i:throw new KeyNotFoundException("Select a cheat.");}
    public string AddGame(string name){name=Name(name,16);var id=Id();Change(rows=>{if(rows.Any(g=>Same(g.Name,name)))throw new InvalidOperationException("Game name already exists; review existing game.");rows.Add(new(id,name,null,[]));});return id;}
    public string AddCheat(string game,string name,string code){name=Name(name,12);code=Code(code);var id=Id();Change(rows=>{int i=Find(rows,game);var g=rows[i];if(g.Cheats.Any(c=>Same(c.Name,name)))throw new InvalidOperationException("Duplicate cheat name in this game.");rows[i]=g with{Cheats=[..g.Cheats,new(id,name,code,null)]};});return id;}
    public void RenameGame(string id,string name){name=Name(name,16);Change(rows=>{int i=Find(rows,id);if(rows.Any(g=>g.Id!=id&&Same(g.Name,name)))throw new InvalidOperationException("Game name already exists.");rows[i]=rows[i] with{Name=name};});}
    public void EditCheat(string game,string id,string name,string code){name=Name(name,12);code=Code(code);Change(rows=>{int i=Find(rows,game);var g=rows[i];var cheats=g.Cheats.ToArray();int j=FindCheat(g,id);if(!Same(cheats[j].Name,name)&&cheats.Any(c=>c.Id!=id&&Same(c.Name,name)))throw new InvalidOperationException("Duplicate cheat name in this game.");cheats[j]=cheats[j] with{Name=name,Code=code};rows[i]=g with{Cheats=cheats};});}
    public void DeleteGame(string id)=>Change(rows=>rows.RemoveAt(Find(rows,id)));
    public void DeleteCheat(string game,string id)=>Change(rows=>{int i=Find(rows,game);var g=rows[i];_=FindCheat(g,id);rows[i]=g with{Cheats=g.Cheats.Where(c=>c.Id!=id).ToArray()};});
    private static bool Exact(MasterCheat a,MasterCheat b)=>a.Name==b.Name&&a.Code==b.Code&&(a.Flags is null||a.Flags==b.Flags||(b.Flags is byte f&&NativeFlags.SameCheatMetadata(a.Flags,f)));
    public void Import(byte[] bytes,int? gameIndex=null,int? cheatIndex=null)
    {
        bytes=(byte[])bytes.Clone();var db=new NativeDatabase(bytes);
        // Do not turn unknown native metadata into a reconstructed staging image.
        if(bytes.AsSpan(2+db.Games.Count*18,NativeDatabase.Region-2-db.Games.Count*18).ToArray().Any(b=>b!=0)||bytes.AsSpan(NativeDatabase.Region+2+db.Cheats.Count*18).ToArray().Any(b=>b!=0))throw new InvalidDataException("Unknown nonzero bytes outside record tables. Preserve this image as an independent native collection instead.");
        if(gameIndex is int gi&&(gi<0||gi>=db.Games.Count))throw new ArgumentOutOfRangeException(nameof(gameIndex));
        if(cheatIndex is int ci&&(gameIndex is null||ci<0||ci>=db.Cheats.Count||db.Cheats[ci].GameId!=db.Games[gameIndex.Value].Id))throw new ArgumentException("Cheat does not belong to selected game.");
        var incoming=db.Games.Where(g=>gameIndex is null||g.Index==gameIndex).Select(g=>new MasterGame(Id(),g.Name,g.Flags,db.Cheats.Where(c=>c.GameId==g.Id&&(cheatIndex is null||c.Index==cheatIndex)).Select(c=>new MasterCheat(Id(),c.Name,c.Code,c.Flags)).ToArray())).ToArray();
        if(incoming.GroupBy(g=>g.Name.Trim(),StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1))throw new InvalidOperationException("Ambiguous source game names; import individual games after review.");
        Change(rows=>{foreach(var src in incoming){var matches=rows.Where(g=>Same(g.Name,src.Name)).ToArray();if(matches.Length>1)throw new InvalidOperationException("Ambiguous game name: "+src.Name);if(matches.Length==0){rows.Add(src);continue;}
            var dst=matches[0];if(dst.Name!=src.Name||!(src.Flags is byte srcFlag&&NativeFlags.CanAdoptGameMetadata(dst.Flags,srcFlag)))throw new InvalidOperationException("Game metadata conflict: "+src.Name+". No records imported.");
            // Match exact records one-to-one, including duplicates. Never overwrite or infer identity from a code alone.
            var unused=dst.Cheats.ToList();var retained=dst.Cheats.ToArray();var additions=new List<MasterCheat>();foreach(var x in src.Cheats){int hit=unused.FindIndex(c=>Exact(c,x));if(hit>=0){var matched=unused[hit];unused.RemoveAt(hit);if(matched.Flags is null){int j=Array.FindIndex(retained,c=>c.Id==matched.Id);retained[j]=matched with{Flags=x.Flags};}continue;}if(dst.Cheats.Any(c=>Same(c.Name,x.Name)||c.Code==x.Code)||additions.Any(c=>Same(c.Name,x.Name)||c.Code==x.Code))throw new InvalidOperationException("Cheat conflict in "+src.Name+": "+x.Name+". No records imported; review or rename before importing.");additions.Add(x);}
            rows[Find(rows,dst.Id)]=dst with{Flags=dst.Flags??src.Flags,Cheats=[..retained,..additions]};
        }},bytes);
    }
    // Explicit resolution of a selected incoming cheat. Retain destination ID and flags.
    // Caller must present both records and get consent; reject a changed destination.
    public void ResolveCheat(byte[] source,int gameIndex,int cheatIndex,MasterGame expectedGame,MasterCheat expectedCheat)
    {
        source=(byte[])source.Clone();var db=new NativeDatabase(source);
        var game=db.Games[gameIndex];var cheat=db.Cheats[cheatIndex];
        if(cheat.GameId!=game.Id||!Same(game.Name,expectedGame.Name))throw new InvalidOperationException("Game identity differs.");
        if(game.Name!=expectedGame.Name||!NativeFlags.CanAdoptGameMetadata(expectedGame.Flags,game.Flags))throw new InvalidOperationException("Game metadata differs; review game identity first.");
        if(!Same(cheat.Name,expectedCheat.Name)&&cheat.Code!=expectedCheat.Code)throw new InvalidOperationException("No corresponding name or code; review identity first.");
        if(source.AsSpan(2+db.Games.Count*18,NativeDatabase.Region-2-db.Games.Count*18).ToArray().Any(b=>b!=0)||source.AsSpan(NativeDatabase.Region+2+db.Cheats.Count*18).ToArray().Any(b=>b!=0))throw new InvalidDataException("Unknown nonzero native padding; keep the complete source instead.");
        Change(rows=>{int i=Find(rows,expectedGame.Id);var dest=rows[i];int j=FindCheat(dest,expectedCheat.Id);var current=dest.Cheats[j];
            if(dest.Name!=expectedGame.Name||dest.Flags!=expectedGame.Flags||current!=expectedCheat)throw new InvalidOperationException("PC record changed since review; compare again.");
            if(dest.Cheats.Count(c=>Same(c.Name,cheat.Name)||c.Code==cheat.Code)!=1)throw new InvalidOperationException("Ambiguous match; review individual records before merging.");
            var items=dest.Cheats.ToArray();items[j]=current with{Name=Name(cheat.Name,12),Code=Code(cheat.Code),Flags=current.Flags??cheat.Flags};rows[i]=dest with{Flags=dest.Flags??game.Flags,Cheats=items};
        },source);
    }
    // Builds a NEW native-format PC staging collection. Never modifies an imported backup or pending cartridge.
    public byte[] BuildStaging(IEnumerable<string> ids)
    {
        var selected=ids.ToHashSet(StringComparer.Ordinal);var games=List().Where(g=>selected.Contains(g.Id)).ToArray();
        if(games.Length!=selected.Count)throw new InvalidDataException("A selected game no longer exists.");
        return BuildImage(games);
    }
    // Single-record transfer source, kept in memory only; never creates a native PC collection.
    public byte[] BuildTransfer(string gameId,string? cheatId=null)
    {
        var game=List().Single(g=>g.Id==gameId);
        if(cheatId is not null)game=game with{Cheats=[game.Cheats.Single(c=>c.Id==cheatId)]};
        return BuildImage([game],allowEmptyGame:true);
    }
    // Observed inactive/off default for preview or explicitly enabled live authored transfer. Preserve PC provenance.
    internal (byte[] Bytes,bool Provisional) BuildPreviewTransfer(string gameId,string? cheatId)
    {
        var game=List().Single(g=>g.Id==gameId);
        if(cheatId is not null)game=game with{Cheats=[game.Cheats.Single(c=>c.Id==cheatId)]};
        bool provisional=game.Flags is null||game.Cheats.Any(c=>c.Flags is null);
        return (BuildImage([game],allowEmptyGame:true,preview:true),provisional);
    }
    private static byte[] BuildImage(MasterGame[] games,bool allowEmptyGame=false,bool preview=false)
    {
        if(games.Length==0)throw new InvalidDataException("Select at least one game.");
        if(games.Length>255)throw new InvalidDataException($"Selected {games.Length} games; supported cartridge limit is 255.");
        if(games.Sum(g=>g.Cheats.Length)>NativeDatabase.TableLimit)throw new InvalidDataException($"Selected {games.Sum(g=>g.Cheats.Length)} cheats; supported limit is {NativeDatabase.TableLimit}. Transfer individual cheats instead.");
        foreach(var game in games){
            if(!allowEmptyGame&&game.Cheats.Length==0)throw new InvalidDataException($"{game.Name} has no cheats. Add at least one cheat before building a complete cartridge image.");
            if(!preview&&game.Flags is null)throw new InvalidDataException($"{game.Name} is a newly authored PC game. Its native GameShark metadata is not yet validated for cartridge transfer.");
            var unknown=game.Cheats.FirstOrDefault(c=>c.Flags is null);
            if(!preview&&unknown is not null)throw new InvalidDataException($"{game.Name} / {unknown.Name} is a newly authored cheat. Native metadata is not yet validated. Existing imported cheats can be transferred individually.");
        }
        var b=new byte[NativeDatabase.Size];BinaryPrimitives.WriteUInt16LittleEndian(b,(ushort)games.Length);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(NativeDatabase.Region),(ushort)games.Sum(g=>g.Cheats.Length));int j=0;
        for(int i=0;i<games.Length;i++){var g=games[i];byte nativeId=(byte)(preview&&games.Length==1&&g.Flags is null?0:i+1);int p=2+i*18;b[p]=nativeId;b[p+1]=g.Flags??NativeFlags.AuthoredInactive;Encoding.ASCII.GetBytes(NativeName(g.Name,16)).CopyTo(b,p+2);foreach(var cheat in g.Cheats){p=NativeDatabase.Region+2+j++*18;b[p]=nativeId;b[p+1]=cheat.Flags??NativeFlags.AuthoredInactive;Encoding.ASCII.GetBytes(NativeName(cheat.Name,12)).CopyTo(b,p+2);Convert.FromHexString(Code(cheat.Code)).CopyTo(b,p+14);}}
        _=new NativeDatabase(b);return b;
    }
}
