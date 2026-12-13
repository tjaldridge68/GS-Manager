namespace GameShark.Transport;
// The identifier is supplied independently of the target snapshot. It is not a
// title normalization or a probe; the operator must confirm it matches the inserted game.
public static class TransferIdentity {
    public static byte[] Require(byte[] identity){
        if(identity.Length!=15||identity.All(b=>b==0)||identity.All(b=>b==255))throw new InvalidDataException("Transfer identifier must contain exactly 15 nonblank bytes.");
        return (byte[])identity.Clone();
    }
    public static byte[] Parse(string? hex){
        if(hex is null||hex.Trim().Length!=30)throw new InvalidDataException("Enter exactly 30 hexadecimal digits for the inserted game's 15-byte transfer identifier.");
        try{return Require(Convert.FromHexString(hex.Trim()));}catch(FormatException){throw new InvalidDataException("Transfer identifier must be hexadecimal.");}
    }
}
