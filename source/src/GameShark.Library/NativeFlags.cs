namespace GameShark.Library;

// Observed on physical v3.1 cartridge. Do not infer meanings for other bits.
public static class NativeFlags
{
    public const byte ActiveGameBit=0x20, EnabledCheatBit=0x10, AuthoredInactive=0x02;
    public static byte InactiveGame(byte flags)=>(byte)(flags & ~ActiveGameBit);
    public static bool SameGameMetadata(byte? a,byte b)=>a is byte value && InactiveGame(value)==InactiveGame(b);
    // Missing PC provenance is not a competing native flag. Only import/explicit reverse review uses this rule.
    public static bool CanAdoptGameMetadata(byte? pc,byte observed)=>pc is null||SameGameMetadata(pc,observed);
    public static bool? CheatEnabled(byte flags)=>flags switch {0x02 or 0x80=>false,0x12 or 0x90=>true,_=>null};
    public static bool SameCheatMetadata(byte? a,byte b)=>a is byte value && (value==b || (CheatEnabled(value) is not null && CheatEnabled(b) is not null && (value & ~EnabledCheatBit)==(b & ~EnabledCheatBit)));
    public static byte[] ClearActiveGames(byte[] bytes)
    {
        var db=new NativeDatabase(bytes);var result=db.Export();
        foreach(var g in db.Games) result[2+g.Index*NativeDatabase.RecordSize+1]=InactiveGame(g.Flags);
        return result;
    }
}
