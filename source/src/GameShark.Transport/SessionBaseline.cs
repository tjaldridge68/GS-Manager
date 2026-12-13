using System.Text.Json;
using GameShark.Library;
namespace GameShark.Transport;

// In-memory receipt from the current application's completed read. No load-from-file API.
// It establishes the observed baseline, not proof that the handheld has remained unchanged.
public sealed class SessionBaseline {
    readonly string folder;readonly AdapterCandidate adapter;readonly DateTimeOffset loadedAt;readonly byte[] observed;
    static string Identity(AdapterCandidate a)=>a.Port+" | "+a.Identity;
    SessionBaseline(ReadbackResult result,AdapterCandidate candidate,DateTimeOffset time){
        if(!result.Success||result.Database is null)throw new InvalidDataException("Completed readback required.");
        folder=Path.GetFullPath(result.Folder);adapter=candidate;loadedAt=time;observed=(byte[])result.Database.Clone();ValidateEvidence(folder);
    }
    public static SessionBaseline FromCompletedRead(ReadbackResult result,AdapterCandidate candidate,DateTimeOffset time)=>new(result,candidate,time);
    void ValidateEvidence(string source){
        using var completed=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(source,"completed.json")));
        using var session=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(source,"session.json")));
        var c=completed.RootElement;
        if(!c.GetProperty("readOnly").GetBoolean()||!c.GetProperty("idleConfirmed").GetBoolean()||c.GetProperty("packets").GetInt32()!=128||c.GetProperty("acks").GetInt32()!=128||c.GetProperty("sha256").GetString()!=ControlledUpload.Hash(observed)||session.RootElement.GetProperty("identity").GetString()!=Identity(adapter)||File.Exists(Path.Combine(source,"failed.json"))||File.Exists(Path.Combine(source,"session_failed.txt"))||!File.ReadAllBytes(Path.Combine(source,"database_complete.bin")).SequenceEqual(observed))throw new InvalidDataException("Current session read evidence is incomplete or changed.");
        var rebuilt=new byte[32768];for(int i=0;i<128;i++){
            var packet=File.ReadAllBytes(Path.Combine(source,$"packet_{i:D3}.bin"));DatabaseReader.CheckPacket(packet,i);
            var ack=File.ReadAllBytes(Path.Combine(source,$"ack_{i:D3}.bin"));if(ack.Length!=12||Wire.VerifyCapture(0xCE,ack[5],ack)!=0)throw new InvalidDataException("Invalid session ACK evidence.");
            packet.AsSpan(8).CopyTo(rebuilt.AsSpan(i*256));
        }
        if(!rebuilt.SequenceEqual(observed))throw new InvalidDataException("Session packet reconstruction mismatch.");
    }
    public void Require(CartridgeWorkspace workspace,AdapterCandidate candidate){
        if(!workspace.Ready||workspace.IsPreview||workspace.HasProvisionalMetadata||workspace.LoadedAt!=loadedAt||!Equals(adapter,candidate)||!workspace.Last.SequenceEqual(observed))throw new InvalidDataException("Read the selected cartridge in this application session before syncing.");
        ValidateEvidence(folder);
    }
    internal string Preserve(string destination){
        Directory.CreateDirectory(destination);
        foreach(var name in new[]{"started.json","session.json","completed.json","database_complete.bin"}.Concat(Enumerable.Range(0,128).SelectMany(i=>new[]{$"packet_{i:D3}.bin",$"ack_{i:D3}.bin"}))){
            using var f=new FileStream(Path.Combine(destination,name),FileMode.CreateNew,FileAccess.Write,FileShare.None);f.Write(File.ReadAllBytes(Path.Combine(folder,name)));f.Flush(true);
        }
        ValidateEvidence(destination);return destination;
    }
}
