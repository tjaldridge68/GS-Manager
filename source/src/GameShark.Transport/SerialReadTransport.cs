using System.IO.Ports;
namespace GameShark.Transport;

// Read-only CDC guard; no firmware flashing, upload, or snapshot restore commands.
public static class ReadOnlyWireGuard {
    static readonly HashSet<string> Commands=new(){"0F","0002","3F00","3F01","4E","4F","30A00F0001","01"};
    public static void Validate(byte[] frame,bool firmwareOnly){
        if(frame.Length<5||frame[0]!=0x47||frame[1]!=0x42||frame[4]!=0||frame[3]!=frame.Length-5||frame[3]>64)throw new InvalidDataException("Invalid outgoing frame");
        var payload=Convert.ToHexString(frame.AsSpan(5));
        if(frame[2]==0&&(firmwareOnly?payload=="0F":Commands.Contains(payload)))return;
        if(!firmwareOnly&&frame[2]==1&&frame.Length==6&&frame[5] is 0x64 or 0x00 or 0xAD or 0xCE)return;
        throw new InvalidDataException("Outgoing frame not allowed in read-only session");
    }
}
public sealed class SerialReadTransport:IByteTransport,IDisposable {
    readonly SerialPort serial;readonly bool firmwareOnly,snapshot;readonly BufferedReadOnlyWire? buffered;
    // Only an explicitly selected, freshly identified candidate may be opened.
    public SerialReadTransport(AdapterCandidate selected,bool firmwareOnly=true):this(selected,firmwareOnly,false){}
    internal SerialReadTransport(AdapterCandidate selected,bool firmwareOnly,bool snapshot):this(selected,firmwareOnly,snapshot,false){}
    public static SerialReadTransport OpenBufferedBackup(AdapterCandidate selected,bool snapshot)=>new(selected,false,snapshot,true);
    private SerialReadTransport(AdapterCandidate selected,bool firmwareOnly,bool snapshot,bool bufferedReceive){
        DeviceDiscovery.RequirePresent(selected,DeviceDiscovery.Scan());this.firmwareOnly=firmwareOnly;this.snapshot=snapshot;if(snapshot&&firmwareOnly)throw new ArgumentException("Snapshot mode is not a firmware probe");
        serial=new SerialPort(selected.Port,115200,Parity.None,8,StopBits.One){Handshake=Handshake.None,DtrEnable=true,RtsEnable=true,ReadTimeout=150,WriteTimeout=1000};
        try{serial.Open();}catch{serial.Dispose();throw;}
        if(bufferedReceive)buffered=new BufferedReadOnlyWire(frame=>serial.Write(frame,0,frame.Length),ReadAvailable,snapshot);
    }
    int ReadAvailable(byte[] buffer,TimeSpan remaining){
        serial.ReadTimeout=Math.Clamp((int)Math.Ceiling(remaining.TotalMilliseconds),1,150);
        try{return serial.Read(buffer,0,Math.Clamp(serial.BytesToRead,1,buffer.Length));}catch(TimeoutException){return 0;}
    }
    public void Write(byte[] frame){if(buffered is not null){buffered.Write(frame);return;}if(snapshot)SnapshotWireGuard.Validate(frame);else ReadOnlyWireGuard.Validate(frame,firmwareOnly);serial.Write(frame,0,frame.Length);}
    public byte ReadByte(TimeSpan remaining){
        if(buffered is not null)return buffered.ReadByte(remaining);
        var timer=System.Diagnostics.Stopwatch.StartNew();
        while(true){var left=remaining-timer.Elapsed;if(left<=TimeSpan.Zero)throw new TimeoutException("Serial receive deadline");serial.ReadTimeout=Math.Clamp((int)Math.Ceiling(left.TotalMilliseconds),1,150);try{int b=serial.ReadByte();if(b<0)throw new EndOfStreamException();return (byte)b;}catch(TimeoutException){if(timer.Elapsed>=remaining)throw;}}
    }
    public void Dispose()=>serial.Dispose();
}
public static class FirmwareProbe {
    public static string Check(IByteTransport io){
        io.Write(Wire.Encode(0,[0x0F]));var reply=Wire.Read(io,TimeSpan.FromSeconds(3));
        if(reply.Channel!=1||reply.Payload.Length!=5||!reply.Payload.AsSpan(0,4).SequenceEqual(Convert.FromHexString("0F030004")))throw new InvalidDataException("Unsupported firmware response: "+Convert.ToHexString(reply.Payload)+". Experimental v3.0.4 required.");
        return "3.0.4";
    }
}
