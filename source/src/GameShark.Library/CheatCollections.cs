using System.Buffers.Binary;
using System.Text.Json;
using Microsoft.Data.Sqlite;
namespace GameShark.Library;

// Each import is an independent local collection. Selection never deletes records.
public sealed record CheatCollection(string Id,string Name,byte[] Original,byte[] Working,int[] ExcludedGames,int[] ExcludedCheats)
{
    public NativeDatabase Database=>new(Working);
    public bool IncludesGame(int index)=>!ExcludedGames.Contains(index);
    public CheatCollection Rename(bool cheat,int index,string value)
    {
        var db=Database;var updated=db.Rename(cheat,index,value);
        if(cheat){var old=db.Cheats[index];var name=updated.Cheats[index].Name;if(!CartridgeComparison.SameName(old.Name,name)&&db.Cheats.Any(c=>c.Index!=index&&c.GameId==old.GameId&&CartridgeComparison.SameName(c.Name,name)))throw new ArgumentException("A cheat with this description already exists in this game. Choose a distinct name.");}
        else{var old=db.Games[index];var name=updated.Games[index].Name;if(!CartridgeComparison.SameName(old.Name,name)&&db.Games.Any(g=>g.Index!=index&&CartridgeComparison.SameName(g.Name,name)))throw new ArgumentException("A game with this name already exists in this collection.");}
        return this with {Working=updated.Export()};
    }
    public CheatCollection ChangeCode(int index,string code)
    {
        if(index<0||index>=Database.Cheats.Count||code.Length!=8||!code.All(Uri.IsHexDigit))throw new ArgumentException("Enter exactly eight hexadecimal digits.");
        byte[] data=(byte[])Working.Clone();Convert.FromHexString(code).CopyTo(data,NativeDatabase.Region+2+index*NativeDatabase.RecordSize+14);
        return this with {Working=data};
    }
    public CheatCollection Toggle(bool cheat,int index)
    {
        if(index<0||index>=(cheat?Database.Cheats.Count:Database.Games.Count))throw new ArgumentOutOfRangeException(nameof(index));
        var set=(cheat?ExcludedCheats:ExcludedGames).ToHashSet();if(!set.Add(index))set.Remove(index);
        return cheat?this with {ExcludedCheats=set.Order().ToArray()}:this with {ExcludedGames=set.Order().ToArray()};
    }
    public (int Games,int Cheats) Counts(){var db=Database;var ids=db.Games.Where(g=>IncludesGame(g.Index)).Select(g=>g.Id).ToHashSet();return(ids.Count,db.Cheats.Count(c=>ids.Contains(c.GameId)&&!ExcludedCheats.Contains(c.Index)));}
    // Offline candidate only. Preserve every unmodified record byte, ID and flag.
    public byte[] Candidate()
    {
        var db=Database;var games=db.Games.Where(g=>IncludesGame(g.Index)).ToArray();var ids=games.Select(g=>g.Id).ToHashSet();var cheats=db.Cheats.Where(c=>ids.Contains(c.GameId)&&!ExcludedCheats.Contains(c.Index)).ToArray();
        if(games.Length==db.Games.Count&&cheats.Length==db.Cheats.Count)return db.Export();
        if(games.Length==0||games.Any(g=>!cheats.Any(c=>c.GameId==g.Id)))throw new InvalidDataException("For this experimental format, select at least one game and one cheat per selected game.");
        var output=db.Export();
        void Compact(int offset,int oldCount,int[] selected){int used=2+oldCount*NativeDatabase.RecordSize;if(Working.AsSpan(offset+used,NativeDatabase.Region-used).ToArray().Any(b=>b!=0))throw new InvalidDataException("Nonzero unused table bytes: compaction is not supported for this image.");Array.Clear(output,offset+2,NativeDatabase.Region-2);BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(offset,2),(ushort)selected.Length);for(int i=0;i<selected.Length;i++)Working.AsSpan(offset+2+selected[i]*18,18).CopyTo(output.AsSpan(offset+2+i*18,18));}
        Compact(0,db.Games.Count,games.Select(g=>g.Index).ToArray());Compact(NativeDatabase.Region,db.Cheats.Count,cheats.Select(c=>c.Index).ToArray());_ = new NativeDatabase(output);return output;
    }
}
public sealed class CheatCollections
{
    private readonly string connection;
    public CheatCollections(string path){connection=new SqliteConnectionStringBuilder{DataSource=Path.GetFullPath(path)}.ToString();using var c=Open();using var q=c.CreateCommand();q.CommandText="CREATE TABLE IF NOT EXISTS cheat_collections(id TEXT PRIMARY KEY,name TEXT NOT NULL,original BLOB NOT NULL,original_sha TEXT NOT NULL,working BLOB NOT NULL,working_sha TEXT NOT NULL,excluded_games TEXT NOT NULL,excluded_cheats TEXT NOT NULL)";q.ExecuteNonQuery();}
    private SqliteConnection Open(){var c=new SqliteConnection(connection);c.Open();return c;}
    public (string Id,string Name)[] List(){using var c=Open();using var q=c.CreateCommand();q.CommandText="SELECT id,name FROM cheat_collections ORDER BY rowid DESC";using var r=q.ExecuteReader();var result=new List<(string,string)>();while(r.Read())result.Add((r.GetString(0),r.GetString(1)));return result.ToArray();}
    public CheatCollection Import(byte[] bytes,string name){_=new NativeDatabase(bytes);var item=new CheatCollection(Guid.NewGuid().ToString("N"),name,(byte[])bytes.Clone(),(byte[])bytes.Clone(),[],[]);using var c=Open();using var q=c.CreateCommand();q.CommandText="INSERT INTO cheat_collections VALUES($id,$name,$original,$osha,$working,$wsha,'[]','[]')";q.Parameters.AddWithValue("$id",item.Id);q.Parameters.AddWithValue("$name",item.Name);q.Parameters.AddWithValue("$original",item.Original);q.Parameters.AddWithValue("$osha",SnapshotLibrary.Hash(item.Original));q.Parameters.AddWithValue("$working",item.Working);q.Parameters.AddWithValue("$wsha",SnapshotLibrary.Hash(item.Working));q.ExecuteNonQuery();return item;}
    public CheatCollection Load(string id){using var c=Open();using var q=c.CreateCommand();q.CommandText="SELECT name,original,original_sha,working,working_sha,excluded_games,excluded_cheats FROM cheat_collections WHERE id=$id";q.Parameters.AddWithValue("$id",id);using var r=q.ExecuteReader();if(!r.Read())throw new KeyNotFoundException(id);var original=(byte[])r.GetValue(1);var working=(byte[])r.GetValue(3);if(SnapshotLibrary.Hash(original)!=r.GetString(2)||SnapshotLibrary.Hash(working)!=r.GetString(4))throw new InvalidDataException("Collection checksum mismatch.");var item=new CheatCollection(id,r.GetString(0),original,working,JsonSerializer.Deserialize<int[]>(r.GetString(5))!,JsonSerializer.Deserialize<int[]>(r.GetString(6))!);Validate(item);return item;}
    private static void Validate(CheatCollection item){var original=new NativeDatabase(item.Original);var db=item.Database;if(original.Games.Count!=db.Games.Count||original.Cheats.Count!=db.Cheats.Count||!original.Games.Select(g=>(g.Id,g.Flags)).SequenceEqual(db.Games.Select(g=>(g.Id,g.Flags)))||!original.Cheats.Select(c=>(c.GameId,c.Flags)).SequenceEqual(db.Cheats.Select(c=>(c.GameId,c.Flags))))throw new InvalidDataException("Record identity changed.");if(item.ExcludedGames.Any(i=>i<0||i>=db.Games.Count)||item.ExcludedCheats.Any(i=>i<0||i>=db.Cheats.Count))throw new InvalidDataException("Invalid selection.");}
    public void Save(CheatCollection item){Validate(item);var saved=Load(item.Id);if(!saved.Original.SequenceEqual(item.Original))throw new InvalidDataException("Original source changed.");using var c=Open();using var q=c.CreateCommand();q.CommandText="UPDATE cheat_collections SET working=$working,working_sha=$sha,excluded_games=$g,excluded_cheats=$c WHERE id=$id";q.Parameters.AddWithValue("$working",item.Working);q.Parameters.AddWithValue("$sha",SnapshotLibrary.Hash(item.Working));q.Parameters.AddWithValue("$g",JsonSerializer.Serialize(item.ExcludedGames));q.Parameters.AddWithValue("$c",JsonSerializer.Serialize(item.ExcludedCheats));q.Parameters.AddWithValue("$id",item.Id);if(q.ExecuteNonQuery()!=1)throw new KeyNotFoundException(item.Id);}
    public static void ExportNew(string path,byte[] data){_=new NativeDatabase(data);using var s=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);try{s.Write(data);}catch{s.Dispose();File.Delete(path);throw;}}
}
