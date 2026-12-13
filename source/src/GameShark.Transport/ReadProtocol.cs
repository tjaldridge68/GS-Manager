using System.Buffers.Binary;
namespace GameShark.Transport;

// Phase155 has no device discovery, serial implementation or upload pathway.
// Transport must return one byte within a bounded timeout or throw. All writes are USB frames.
public interface IByteTransport { void Write(byte[] frame); byte ReadByte(TimeSpan remaining); }
public sealed record UsbFrame(byte Channel, byte[] Payload);
public static class Wire {
    public static byte[] Encode(byte channel, byte[] payload) {
        if(channel>2 || payload.Length>64) throw new InvalidDataException("Invalid CDC frame");
        byte[] frame=new byte[5+payload.Length]; frame[0]=0x47;frame[1]=0x42;frame[2]=channel;frame[3]=(byte)payload.Length;payload.CopyTo(frame,5);return frame;
    }
    public static UsbFrame Read(IByteTransport io, TimeSpan timeout) {
        var timer=System.Diagnostics.Stopwatch.StartNew();
        byte Next(){var left=timeout-timer.Elapsed;if(left<=TimeSpan.Zero)throw new TimeoutException("CDC deadline");return io.ReadByte(left);}
        // Strict aligned framing: refuse corrupt data rather than silently resynchronize.
        if(Next()!=0x47||Next()!=0x42)throw new InvalidDataException("CDC sync missing");
        byte ch=Next();int n=Next();n|=Next()<<8;
        if(ch>2||n>64)throw new InvalidDataException("CDC channel or length");
        var payload=new byte[n];for(int i=0;i<n;i++)payload[i]=Next();return new(ch,payload);
    }
    public static byte VerifyCapture(byte tx,byte early,byte[] cap){
        if(cap.Length!=12||cap[0]!=0x4F||cap[1]!=3||cap[2]!=1||cap[3]!=tx||cap[4]!=tx||cap[5]!=early||cap[6]!=cap[7])throw new InvalidDataException("GPIO evidence mismatch");
        uint us=BinaryPrimitives.ReadUInt32LittleEndian(cap.AsSpan(8));if(us<500||us>2500)throw new InvalidDataException("GPIO duration outside bounds");return cap[6];
    }
    public static void RequireInvalidated(byte[] cap){if(cap.Length!=12||cap[0]!=0x4F||cap[1]!=3||cap[2]!=0||BinaryPrimitives.ReadUInt32LittleEndian(cap.AsSpan(8))!=0)throw new InvalidDataException("Capture not invalidated");}
}
public sealed class ReadLink {
    readonly IByteTransport io; readonly Action<int> wait; readonly bool snapshot;
    public ReadLink(IByteTransport io,Action<int> wait):this(io,wait,false){}
    internal ReadLink(IByteTransport io,Action<int> wait,bool snapshot){this.io=io;this.wait=wait;this.snapshot=snapshot;}
    bool used,modeRequested,prepared,faulted,closed;
    readonly System.Diagnostics.Stopwatch run=new();
    public int Exchanges{get;private set;}
    public bool IdleConfirmed{get;private set;}
    public byte LastEarly{get;private set;}
    public byte[] LastCapture{get;private set;}=[];
    static byte[] H(string hex)=>Convert.FromHexString(hex);
    void Send(byte channel,byte[] data)=>io.Write(Wire.Encode(channel,data));
    byte[] Expect(byte channel){var frame=Wire.Read(io,TimeSpan.FromSeconds(3));if(frame.Channel!=channel)throw new InvalidDataException("Unexpected CDC channel");return frame.Payload;}
    byte[] Query(string cmd){Send(0,H(cmd));return Expect(1);}
    void Equal(byte[] got,string expected){if(!got.SequenceEqual(H(expected)))throw new InvalidDataException("Unexpected USB response; expected "+expected+", received "+Convert.ToHexString(got));}
    public void Prepare(){
        if(used||closed)throw new InvalidOperationException("Single-use read session");used=true;
        try{
            var fw=Query("0F");if(fw.Length!=5||!fw.AsSpan(0,4).SequenceEqual(H("0F030004")))throw new InvalidDataException("Experimental firmware 3.0.4 required");
            modeRequested=true;Send(0,H("0002"));
            bool ready=false,finished=false,active=false;
            for(int i=0;i<8;i++){
                var s=Expect(2);
                if(s.SequenceEqual(H("0CFF"))&&!ready&&!finished){finished=true;continue;}
                if(s.SequenceEqual(H("08FF"))){ready=true;continue;}
                if(s.SequenceEqual(H("0AFF"))&&ready){active=true;break;}
                throw new InvalidDataException("No fresh GB mode transition");
            }
            if(!active)throw new InvalidDataException("GB mode not active");
            Equal(Query("3F00"),"3F010000");Equal(Query("4E"),"4E01050000000000");
            Equal(Query("3F01"),"3F010001");Equal(Query("4E"),"4E01050000200000");
            Wire.RequireInvalidated(Query("4F"));Send(0,H("30A00F0001"));wait(200);prepared=true;run.Start();
        }catch{faulted=true;throw;}
    }
    internal byte Exchange(byte tx){
        if(!prepared||closed||faulted)throw new InvalidOperationException("Not prepared or faulted");
        if(tx!= (snapshot?0x5A:0x64) && tx is not (0x00 or 0xAD or 0xCE))throw new InvalidDataException("Read-only TX allowlist");
        try{
            if(Exchanges>=(snapshot?60100:70000)||run.Elapsed>TimeSpan.FromMinutes(20))throw new TimeoutException("Read budget exhausted");
            Exchanges++;LastCapture=[];Send(1,[tx]);var early=Expect(1);if(early.Length!=1)throw new InvalidDataException("Expected one early byte");
            var cap=Query("4F");byte middle=Wire.VerifyCapture(tx,early[0],cap);LastEarly=early[0];LastCapture=cap;return middle;
        }catch{faulted=true;throw;}
    }
    public void Close(){
        if(closed)return;closed=true;prepared=false;
        if(!modeRequested)return;
        // At most one cancel, even if the write or response fails. No GB clocks.
        Send(0,H("01"));Equal(Expect(2),"0CFF");IdleConfirmed=true;
    }
}

public static class DatabaseReader {
    static ushort Sum(ReadOnlySpan<byte> bytes){int s=0;foreach(byte b in bytes)s+=b;return (ushort)s;}
    static ushort U16(ReadOnlySpan<byte> bytes)=>BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    static void Need(bool ok,string why){if(!ok)throw new InvalidDataException(why);}
    public static void CheckHeader(byte[] header,int seq){
        Need(seq>=0&&seq<128&&header.Length==8,"Invalid packet header size/index");
        Need(Sum(header.AsSpan(0,6))==U16(header.AsSpan(6)),"Header checksum; no CE");
        Need(header[0]==0x80&&header[1]==seq&&U16(header.AsSpan(2))==(seq==127?0x8100:0x0100),"Unexpected packet type, index, length or final bit; no CE");
    }
    public static void CheckPacket(byte[] raw,int seq){
        Need(raw.Length==264,"Packet size");CheckHeader(raw[..8],seq);
        Need((ushort)(Sum(raw.AsSpan(0,4))+Sum(raw.AsSpan(8)))==U16(raw.AsSpan(4)),"Payload checksum; no CE");
    }
    // Save callback MUST durably save and read back the raw validated packet before returning.
    // ACK callback records the capture following verified CE; either callback may abort.
    public static byte[] Read(ReadLink link,Action<int> wait,Action<int,byte[]> saveBeforeCe,Action<int,byte[]> recordAck){
        byte Ex(byte tx)=>link.Exchange(tx);
        try{
            link.Prepare();bool ack=false;int previous=-1;
            for(int i=1;i<=3;i++){
                byte rx=Ex(0x64);if(rx==0x9B){ack=true;break;}
                if(i==2&&previous==0&&rx==0x67&&link.LastEarly==0x33)break;
                Need(rx is 0 or 0xFF or 0x99 or 0x64 or 0x32,"Unexpected read request reply");if(rx==0x32)break;previous=rx;if(i<3)wait(250);
            }
            if(!ack){wait(1000);Need(Ex(0)==0x9B,"Download ACK absent");}wait(1000);
            var data=new byte[32768];
            for(int seq=0;seq<128;seq++){
                wait(250);bool found=false;
                for(int i=0;i<4;i++){byte rx=Ex(0);if(rx==0x71){found=true;break;}Need(rx is 0 or 0xFF,"Unexpected packet sync");wait(1);}
                Need(found,"No sync in four clocks");wait(1);Need(Ex(0xAD)==0x71,"AD reply invalid");wait(1);
                byte[] raw=new byte[264];for(int i=0;i<8;i++)raw[i]=Ex(0);CheckHeader(raw[..8],seq);
                for(int i=8;i<264;i++)raw[i]=Ex(0);CheckPacket(raw,seq);
                saveBeforeCe(seq,(byte[])raw.Clone());Need(Ex(0xCE)==0,"CE reply invalid; no retry");recordAck(seq,(byte[])link.LastCapture.Clone());
                raw.AsSpan(8).CopyTo(data.AsSpan(seq*256));
            }
            link.Close();Need(link.IdleConfirmed,"USB idle not confirmed");return data;
        }catch{try{link.Close();}catch{/* Original failure preserved; no retry. IdleConfirmed stays false. */}throw;}
    }
}
