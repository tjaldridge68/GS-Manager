using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using GameShark.Graphics;
using Microsoft.Data.Sqlite;
namespace GameShark.Library;
public sealed record SnapshotEntry(string Id,string Game,string Name,string Description,string ImportedUtc,string? CapturedUtc,string Extension,string Sha256,int Unknown,int Inferred,string RomName);
public sealed class SnapshotLibrary
{
    private readonly string connection;
    public SnapshotLibrary(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        connection=new SqliteConnectionStringBuilder{DataSource=Path.GetFullPath(path)}.ToString();
        using var c=Open();using var cmd=c.CreateCommand();cmd.CommandText="""
        CREATE TABLE IF NOT EXISTS snapshots(id TEXT PRIMARY KEY, game TEXT NOT NULL, name TEXT NOT NULL, description TEXT NOT NULL,
        imported TEXT NOT NULL, captured TEXT, extension TEXT NOT NULL, sha TEXT NOT NULL, unknown INTEGER NOT NULL, inferred INTEGER NOT NULL, data BLOB NOT NULL);
        """;cmd.ExecuteNonQuery();
        EnsureIdentityColumn(c);
        RepairKnownDefaultTitles(c);
    }
    // In-place transactional upgrade: preserve custom titles, timestamps, checksums and blobs.
    private static void EnsureIdentityColumn(SqliteConnection c)
    {
        using var tx=c.BeginTransaction();
        using var cmd=c.CreateCommand();cmd.Transaction=tx;
        cmd.CommandText="PRAGMA table_info(snapshots)";
        bool found=false;using(var r=cmd.ExecuteReader())while(r.Read())if(r.GetString(1)=="rom_name")found=true;
        if(found){tx.Commit();return;}
        cmd.CommandText="ALTER TABLE snapshots ADD COLUMN rom_name TEXT NOT NULL DEFAULT ''";cmd.ExecuteNonQuery();
        cmd.CommandText="SELECT id,game,sha,data FROM snapshots";
        var updates=new List<(string Id,string Game,string Rom)>();
        using(var r=cmd.ExecuteReader())while(r.Read())
        {
            string id=r.GetString(0),game=r.GetString(1);var bytes=(byte[])r.GetValue(3);
            if(Hash(bytes)!=r.GetString(2))throw new InvalidDataException("Snapshot checksum mismatch during migration: "+id);
            var identity=SnapshotIdentity.FromBytes(bytes);
            if(game==SnapshotIdentity.LegacyTitle(bytes))game=identity.GameTitle;
            updates.Add((id,game,identity.RomName));
        }
        cmd.CommandText="UPDATE snapshots SET game=$game,rom_name=$rom WHERE id=$id";
        var gameParam=cmd.Parameters.Add("$game",SqliteType.Text);var romParam=cmd.Parameters.Add("$rom",SqliteType.Text);var idParam=cmd.Parameters.Add("$id",SqliteType.Text);
        foreach(var row in updates){gameParam.Value=row.Game;romParam.Value=row.Rom;idParam.Value=row.Id;cmd.ExecuteNonQuery();}
        tx.Commit();
    }
    // One-time metadata-only repair for titles previously missing from the lookup.
    // Do not rewrite user-provided titles, unknown ROMs, or unverified blobs.
    private static void RepairKnownDefaultTitles(SqliteConnection c)
    {
        using var tx=c.BeginTransaction();using var cmd=c.CreateCommand();cmd.Transaction=tx;
        cmd.CommandText="CREATE TABLE IF NOT EXISTS snapshot_title_migrations(version INTEGER PRIMARY KEY)";cmd.ExecuteNonQuery();
        cmd.CommandText="SELECT COUNT(*) FROM snapshot_title_migrations WHERE version=180";
        if(Convert.ToInt64(cmd.ExecuteScalar())!=0){tx.Commit();return;}
        cmd.CommandText="SELECT id,rom_name,sha,data FROM snapshots WHERE game='Unknown game' AND rom_name IN ('GAMEBOYCAMERA','POKEMON BLUE')";
        var updates=new List<(string Id,string Title)>();
        using(var r=cmd.ExecuteReader())while(r.Read()){
            var data=(byte[])r.GetValue(3);if(Hash(data)!=r.GetString(2))continue;
            SnapshotIdentity identity;try{identity=SnapshotIdentity.FromBytes(data);}catch(InvalidDataException){continue;}
            if(identity.RomName==r.GetString(1)&&identity.GameTitle!="Unknown game")updates.Add((r.GetString(0),identity.GameTitle));
        }
        cmd.CommandText="UPDATE snapshots SET game=$game WHERE id=$id AND game='Unknown game'";
        var game=cmd.Parameters.Add("$game",SqliteType.Text);var id=cmd.Parameters.Add("$id",SqliteType.Text);
        foreach(var row in updates){game.Value=row.Title;id.Value=row.Id;cmd.ExecuteNonQuery();}
        cmd.Parameters.Clear();cmd.CommandText="INSERT INTO snapshot_title_migrations(version) VALUES(180)";cmd.ExecuteNonQuery();tx.Commit();
    }
    private SqliteConnection Open(){var c=new SqliteConnection(connection);c.Open();return c;}
    public static string Hash(byte[] b)=>Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
    private static string Text(string s,int max){s=s.Trim();if(s.Length==0||s.Length>max||s.Any(char.IsControl))throw new ArgumentException("Invalid metadata text.");return s;}
    public SnapshotEntry Import(byte[] bytes,DateTimeOffset imported,DateTimeOffset? captured=null)
    {
        // A file import timestamp is not evidence of when the console originally captured the state.
        var p=SnapshotRenderer.Render(bytes);var identity=SnapshotIdentity.FromBytes(bytes);string game=identity.GameTitle;
        string name=(captured??imported).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture);
        var item=new SnapshotEntry(Guid.NewGuid().ToString("N"),game,name,"",imported.ToUniversalTime().ToString("O"),captured?.ToUniversalTime().ToString("O"),bytes.Length==SnapshotRenderer.PayloadSize?".bin":".gbs",Hash(bytes),p.UnknownPixels,p.InferredPixels,identity.RomName);
        using var c=Open();using var cmd=c.CreateCommand();cmd.CommandText="INSERT INTO snapshots(id,game,name,description,imported,captured,extension,sha,unknown,inferred,data,rom_name) VALUES($id,$game,$name,$desc,$imported,$captured,$ext,$sha,$unknown,$inferred,$data,$rom)";
        cmd.Parameters.AddWithValue("$id",item.Id);cmd.Parameters.AddWithValue("$game",game);cmd.Parameters.AddWithValue("$name",name);cmd.Parameters.AddWithValue("$desc","");cmd.Parameters.AddWithValue("$imported",item.ImportedUtc);cmd.Parameters.AddWithValue("$captured",(object?)item.CapturedUtc??DBNull.Value);cmd.Parameters.AddWithValue("$ext",item.Extension);cmd.Parameters.AddWithValue("$sha",item.Sha256);cmd.Parameters.AddWithValue("$unknown",item.Unknown);cmd.Parameters.AddWithValue("$inferred",item.Inferred);cmd.Parameters.Add("$data",SqliteType.Blob).Value=bytes;cmd.Parameters.AddWithValue("$rom",item.RomName);cmd.ExecuteNonQuery();return item;
    }
    private static SnapshotEntry Read(SqliteDataReader r)=>new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.IsDBNull(5)?null:r.GetString(5),r.GetString(6),r.GetString(7),r.GetInt32(8),r.GetInt32(9),r.GetString(10));
    public SnapshotEntry[] List(){using var c=Open();using var cmd=c.CreateCommand();cmd.CommandText="SELECT id,game,name,description,imported,captured,extension,sha,unknown,inferred,rom_name FROM snapshots ORDER BY imported DESC,id";using var r=cmd.ExecuteReader();var rows=new List<SnapshotEntry>();while(r.Read())rows.Add(Read(r));return rows.ToArray();}
    public void Edit(string id,string game,string name,string description)
    {
        game=Text(game,160);name=Text(name,160);if(description.Length>8000)throw new ArgumentException("Description exceeds 8000 characters.");
        using var c=Open();using var cmd=c.CreateCommand();cmd.CommandText="UPDATE snapshots SET game=$game,name=$name,description=$desc WHERE id=$id";cmd.Parameters.AddWithValue("$id",id);cmd.Parameters.AddWithValue("$game",game);cmd.Parameters.AddWithValue("$name",name);cmd.Parameters.AddWithValue("$desc",description);if(cmd.ExecuteNonQuery()!=1)throw new KeyNotFoundException(id);
    }
    public byte[] ReadVerified(string id)
    {
        using var c=Open();using var cmd=c.CreateCommand();cmd.CommandText="SELECT sha,data FROM snapshots WHERE id=$id";cmd.Parameters.AddWithValue("$id",id);using var r=cmd.ExecuteReader();if(!r.Read())throw new KeyNotFoundException(id);var b=(byte[])r.GetValue(1);if(Hash(b)!=r.GetString(0))throw new InvalidDataException("Stored snapshot checksum mismatch.");return b;
    }
    // Match game-state data, not the transient cartridge wrapper or editable title.
    public SnapshotEntry[] FindPayloadDuplicates(byte[] bytes)
    {
        var payload=SnapshotRenderer.ExtractPayload(bytes);
        return List().Where(x=>SnapshotRenderer.ExtractPayload(ReadVerified(x.Id)).AsSpan().SequenceEqual(payload)).ToArray();
    }
    public void ReplaceBackup(string id,byte[] bytes,DateTimeOffset imported)
    {
        var preview=SnapshotRenderer.Render(bytes);var identity=SnapshotIdentity.FromBytes(bytes);
        using var c=Open();using var tx=c.BeginTransaction();using var cmd=c.CreateCommand();cmd.Transaction=tx;
        cmd.CommandText="SELECT sha,data FROM snapshots WHERE id=$id";cmd.Parameters.AddWithValue("$id",id);
        using(var r=cmd.ExecuteReader()){
            if(!r.Read())throw new KeyNotFoundException(id);var prior=(byte[])r.GetValue(1);
            if(Hash(prior)!=r.GetString(0)||!SnapshotRenderer.ExtractPayload(prior).AsSpan().SequenceEqual(SnapshotRenderer.ExtractPayload(bytes)))throw new InvalidDataException("Existing snapshot changed or is not a duplicate.");
        }
        cmd.CommandText="UPDATE snapshots SET imported=$time,extension=$ext,sha=$sha,unknown=$unknown,inferred=$inferred,data=$data,rom_name=$rom WHERE id=$id";
        cmd.Parameters.AddWithValue("$time",imported.ToUniversalTime().ToString("O"));cmd.Parameters.AddWithValue("$ext",bytes.Length==SnapshotRenderer.PayloadSize?".bin":".gbs");cmd.Parameters.AddWithValue("$sha",Hash(bytes));cmd.Parameters.AddWithValue("$unknown",preview.UnknownPixels);cmd.Parameters.AddWithValue("$inferred",preview.InferredPixels);cmd.Parameters.Add("$data",SqliteType.Blob).Value=bytes;cmd.Parameters.AddWithValue("$rom",identity.RomName);
        if(cmd.ExecuteNonQuery()!=1)throw new InvalidDataException("Duplicate replacement failed.");tx.Commit();
    }
    public void Delete(string id){using var c=Open();using var cmd=c.CreateCommand();cmd.CommandText="DELETE FROM snapshots WHERE id=$id";cmd.Parameters.AddWithValue("$id",id);if(cmd.ExecuteNonQuery()!=1)throw new KeyNotFoundException(id);}
    public string Export(string id,string folder,bool archive,bool includeDescription)
    {
        var item=List().Single(x=>x.Id==id);var data=ReadVerified(id);
        // Fixed ID filename avoids traversal, invalid names and collisions with imported originals.
        string path=Path.Combine(folder,"snapshot-"+item.Id+(archive?".zip":item.Extension));
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        try{
            if(!archive)output.Write(data);
            else {using var zip=new ZipArchive(output,ZipArchiveMode.Create,true);using(var s=zip.CreateEntry("snapshot"+item.Extension).Open())s.Write(data);using(var s=zip.CreateEntry("metadata.json").Open())JsonSerializer.Serialize(s,new {format=2,item.Game,item.RomName,item.Name,Description=includeDescription?item.Description:null,item.ImportedUtc,item.CapturedUtc,item.Sha256,item.Unknown,item.Inferred});}
        }catch{output.Dispose();File.Delete(path);throw;}return path;
    }
}
