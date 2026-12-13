using GameShark.Graphics;
namespace GameShark.Library;

// ROM header labels are identifiers, not necessarily the retail titles.
public sealed record SnapshotIdentity(string RomName,string GameTitle)
{
    public static SnapshotIdentity FromBytes(ReadOnlySpan<byte> bytes)
    {
        byte[] p=SnapshotRenderer.ExtractPayload(bytes);
        int length=(p[0x180f]&0x80)!=0?15:16;
        string rom=new string(p.AsSpan(0x1800,length).ToArray().TakeWhile(x=>x!=0)
            .Select(x=>x is >=32 and <127?(char)x:'\ufffd').ToArray()).TrimEnd();
        string title=rom switch
        {
            "POKEMON_SLVAAXE"=>"Pokémon Silver",
            "POKEMON RED"=>"Pokémon Red",
            "POKEMON BLUE"=>"Pokémon Blue",
            "GAMEBOYCAMERA"=>"Game Boy Camera",
            "ZELDA NAYRUAZ8E"=>"The Legend of Zelda: Oracle of Ages",
            "VEGAS STAKES"=>"Vegas Stakes",
            _=>"Unknown game"
        };
        return new(rom,title);
    }
    // A physical backup's wrapper reflects the inserted cartridge, not the payload.
    // The first fifteen bytes of the embedded ROM title match all four observed
    // wrapper identities. For other well-formed title fields this is an inference,
    // not an independently verified hardware identifier. Invalid fields stay raw.
    public static byte[] NormalizeBackup(byte[] bytes,out bool normalized)
    {
        var payload=SnapshotRenderer.ExtractPayload(bytes);var result=(byte[])bytes.Clone();normalized=false;
        if(result.Length!=57363)return result;
        var field=payload.AsSpan(0x1800,15);bool ended=false,nonblank=false;
        foreach(byte b in field){if(b==0){ended=true;continue;}if(ended||b<32||b>126)return result;if(b!=32)nonblank=true;}
        if(!nonblank)return result;
        field.CopyTo(result.AsSpan(4,15));normalized=true;return result;
    }
    // The previous renderer supplied up to 15 characters, stripped controls on import.
    internal static string LegacyTitle(byte[] bytes)
    {
        var p=SnapshotRenderer.ExtractPayload(bytes);
        var text=new string(p[0x1800..0x180f].TakeWhile(x=>x!=0).Select(x=>x<128?(char)x:'\ufffd').Where(c=>!char.IsControl(c)).ToArray()).Trim();
        return text.Length==0?"Unknown game":text;
    }
}
