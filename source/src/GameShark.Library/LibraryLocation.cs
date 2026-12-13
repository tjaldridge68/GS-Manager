using Microsoft.Data.Sqlite;
namespace GameShark.Library;
public static class LibraryLocation {
    public const string SkinFolderName="Skins";
    // Rename the old folder on the usual upgrade. If both exist, move only SKN
    // files without overwriting anything; unrelated legacy contents stay in place.
    static void PrepareSkins(string root){
        string old=Path.Combine(root,"Themes"),current=Path.Combine(root,SkinFolderName);
        foreach(string path in new[]{old,current}){
            if(Path.Exists(path)&&(!Directory.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0))
                throw new IOException("Skin storage must be an ordinary directory: "+path);
        }
        if(!Directory.Exists(old)){Directory.CreateDirectory(current);return;}
        if(!Directory.Exists(current)){Directory.Move(old,current);return;}
        var occupied=Directory.EnumerateFileSystemEntries(current).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(string source in Directory.EnumerateFiles(old).Where(p=>p.EndsWith(".skn",StringComparison.OrdinalIgnoreCase)).OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).ThenBy(p=>p,StringComparer.Ordinal)){
            if((File.GetAttributes(source)&FileAttributes.ReparsePoint)!=0)throw new IOException("Cannot migrate a linked skin file: "+source);
            string name=Path.GetFileName(source),candidate=name;int suffix=1;
            while(occupied.Contains(candidate))candidate=Path.GetFileNameWithoutExtension(name)+" (legacy "+(suffix++)+")"+Path.GetExtension(name);
            File.Move(source,Path.Combine(current,candidate)); // no overwrite; source survives failure
            occupied.Add(candidate);
        }
        if(!Directory.EnumerateFileSystemEntries(old).Any())Directory.Delete(old,false);
    }
    public static string Prepare(string documents,string legacy){
        if(string.IsNullOrWhiteSpace(documents))throw new IOException("Windows Documents folder unavailable.");
        string root=Path.Combine(documents,"GameShark Manager");Directory.CreateDirectory(root);
        string dest=Path.Combine(root,"Library.db"),source=Path.Combine(legacy,"Library.db");
        PrepareSkins(root);Directory.CreateDirectory(Path.Combine(root,"Evidence"));
        if(!File.Exists(dest)&&File.Exists(source)){
            string temp=dest+".migration-"+Guid.NewGuid().ToString("N");
            try{
                using(var input=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=source,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString()))
                using(var output=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=temp,Mode=SqliteOpenMode.ReadWriteCreate,Pooling=false}.ToString())){
                    input.Open();output.Open();input.BackupDatabase(output);
                    using var cmd=output.CreateCommand();cmd.CommandText="PRAGMA integrity_check";if((string?)cmd.ExecuteScalar()!="ok")throw new InvalidDataException("Migrated database integrity check failed.");
                }
                File.Move(temp,dest);
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
        return root;
    }
}
