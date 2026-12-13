using System.Buffers.Binary;
using System.Text;
namespace GameShark.Library;
public sealed record GameRecord(int Index, byte Id, byte Flags, string Name);
public sealed record CheatRecord(int Index, byte GameId, byte Flags, string Name, string Code)
{
    // Observed 0x02/0x12 and 0x80/0x90 pairs. Other flag families remain unknown.
    public bool? Enabled => NativeFlags.CheatEnabled(Flags);
}
// Lossless fixed-width editor. Record additions, deletions and flag changes deliberately deferred.
public sealed class NativeDatabase
{
    public const int Size=32768, Region=8192, RecordSize=18, TableLimit=(Region-2)/RecordSize;
    private readonly byte[] raw;
    public IReadOnlyList<GameRecord> Games {get;}
    public IReadOnlyList<CheatRecord> Cheats {get;}
    public NativeDatabase(byte[] bytes)
    {
        if(bytes.Length!=Size) throw new InvalidDataException("Expected 32768-byte database.");
        raw=(byte[])bytes.Clone();
        int n=Count(0), m=Count(Region);
        Games=Array.AsReadOnly(Enumerable.Range(0,n).Select(i=>{int p=2+i*RecordSize;return new GameRecord(i,raw[p],raw[p+1],Name(p+2,16));}).ToArray());
        Cheats=Array.AsReadOnly(Enumerable.Range(0,m).Select(i=>{int p=Region+2+i*RecordSize;return new CheatRecord(i,raw[p],raw[p+1],Name(p+2,12),Convert.ToHexString(raw.AsSpan(p+14,4)));}).ToArray());
        var ids=Games.Select(g=>g.Id).ToHashSet();
        if(ids.Count!=n||Cheats.Any(c=>!ids.Contains(c.GameId))) throw new InvalidDataException("Duplicate game IDs or orphan cheats.");
    }
    private int Count(int offset){int n=BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(offset,2));if(n>TableLimit)throw new InvalidDataException("Record count exceeds table bounds.");return n;}
    private string Name(int offset,int length){var b=raw.AsSpan(offset,length).ToArray();if(b.Any(v=>v<32||v>126))throw new InvalidDataException("Non-printable record name; unsupported.");return Encoding.ASCII.GetString(b).TrimEnd(' ');}
    public byte[] Export()=> (byte[])raw.Clone();
    public NativeDatabase Rename(bool cheat,int index,string name)
    {
        int width=cheat?12:16, count=cheat?Cheats.Count:Games.Count;
        if(index<0||index>=count||string.IsNullOrWhiteSpace(name)||name.Length>width||name.Any(c=>c<32||c>126))throw new ArgumentException("Invalid record index or printable ASCII name.");
        byte[] output=Export();Encoding.ASCII.GetBytes(name.PadRight(width)).CopyTo(output,(cheat?Region:0)+2+index*RecordSize+2);return new(output);
    }
}
