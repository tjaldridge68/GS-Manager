using System.Buffers.Binary;
namespace GameShark.Library;
// Original SKN geometry established against six files on the original installation disc.
// Offline background preview only: does not claim to reproduce the entire handheld menu.
public static class ThemeSkin {
    public const int MaxSize=4522;
    public static byte[] Render(byte[] data){
        if(data.Length<442||data.Length>MaxSize||data[64]!=20||data[65]!=18||(data.Length-426)%16!=0)throw new InvalidDataException("Unsupported SKN geometry.");
        int tiles=(data.Length-426)/16;if(data.AsSpan(66,360).ToArray().Any(i=>i>=tiles))throw new InvalidDataException("Skin tile index out of range.");
        var palette=new byte[12];for(int i=0;i<4;i++){
            ushort c=BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(24+2*i,2));
            byte Scale(int value)=>(byte)((value<<3)|(value>>2));
            palette[i*3]=Scale(c&31);palette[i*3+1]=Scale((c>>5)&31);palette[i*3+2]=Scale((c>>10)&31);
        }
        byte[] rgb=new byte[160*144*3];for(int cell=0;cell<360;cell++){
            int tile=data[66+cell],off=426+tile*16;for(int y=0;y<8;y++)for(int x=0;x<8;x++){
                int bit=7-x,index=((data[off+2*y]>>bit)&1)|(((data[off+2*y+1]>>bit)&1)<<1),dst=((cell/20*8+y)*160+cell%20*8+x)*3;
                palette.AsSpan(index*3,3).CopyTo(rgb.AsSpan(dst,3));
            }
        }return rgb;
    }
}
