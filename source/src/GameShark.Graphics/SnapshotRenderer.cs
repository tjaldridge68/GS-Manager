using System.Security.Cryptography;
using System.Text;
namespace GameShark.Graphics;

public enum DisplayMode { Auto, Dmg, Cgb }
public sealed record Preview(byte[] Rgb, string PayloadSha256, string Title, bool Cgb,
    int UnknownPixels, int InferredPixels, string Recovery, int[] Stride20, int[] Stride24)
{
    public const int Width = 160, Height = 144;
}
/// <summary>Static preview of saved state; not an emulator or restore validator.</summary>
public static class SnapshotRenderer
{
    public const int PayloadSize = 0xe000;
    private static readonly int[] Registers = [0x00,0x01,0x02,0x04,0x05,0x06,0x07,0x40,0x41,0x42,0x43,0x44,0x45,0x47,0x48,0x49,0x4a,0x4b,0x10,0x11,0x12,0x13,0x14,0x16,0x17,0x18,0x19,0x1a,0x1b,0x1c,0x1d,0x1e,0x20,0x21,0x22,0x23,0x24,0x25,0x26,0x30,0x31,0x32,0x33,0x34,0x35,0x36,0x37,0x38,0x39,0x3a,0x3b,0x3c,0x3d,0x3e,0x3f];
    public static byte[] ExtractPayload(ReadOnlySpan<byte> blob)
    {
        if (blob.Length == PayloadSize) return blob.ToArray();
        if (blob.Length == PayloadSize + 19 && blob[..4].SequenceEqual("ARSN"u8)) return blob[19..].ToArray();
        throw new InvalidDataException("Expected raw 57344-byte or ARSN 57363-byte snapshot.");
    }
    public static Preview Render(ReadOnlySpan<byte> blob, DisplayMode mode = DisplayMode.Auto, bool recover = true)
    {
        var state = new State(ExtractPayload(blob), mode);
        var (rgb, unknown) = state.Draw();
        string status = unknown == 0 ? "not_needed" : "unsupported_or_no_agreement";
        int inferred = 0; int[] a = [], b = [];
        if (unknown == Preview.Width * Preview.Height && recover && state.TryRecoverBlueOverlay(out var blueStatus))
        {
            (rgb, unknown) = state.Draw(); inferred = Preview.Width * Preview.Height - unknown;
            status = blueStatus;
        }
        else if (unknown != 0 && recover && state.TryRecover(out a, out b))
        {
            int initial = unknown; (rgb, unknown) = state.Draw(); inferred = initial - unknown;
            status = "inferred_from_matching_buffers";
        }
        return new Preview(rgb, Convert.ToHexString(SHA256.HashData(state.Data)).ToLowerInvariant(), state.Title,
            state.Cgb, unknown, inferred, status, a, b);
    }
    private readonly record struct Color(byte R, byte G, byte B);
    private readonly record struct Background(Color Color, int Index, bool Priority);
    private readonly record struct ObjectPixel(Color Color, bool Priority);
    private sealed class State
    {
        public readonly byte[] Data;
        public readonly string Title;
        public readonly bool Cgb;
        private readonly byte[] reg = new byte[256], bg, attr, bgpal, objpal, oam;
        private readonly byte[][] tiles;
        private readonly bool[] known = new bool[1024];
        private bool blueMenuRecovered;
        private int Lcdc => reg[0x40] | 0x81;
        private int Height => (Lcdc & 4) != 0 ? 16 : 8;
        public State(byte[] d, DisplayMode mode)
        {
            Data = d;
            Title = new string(d[0x1800..0x180f].TakeWhile(x => x != 0).Select(x => x < 128 ? (char)x : '\ufffd').ToArray()).TrimEnd();
            Cgb = mode == DisplayMode.Cgb || (mode == DisplayMode.Auto && (d[0x180f]&0x80)!=0);
            for(int i=0;i<Registers.Length;i++) reg[Registers[i]]=d[0xa1aa+i];
            tiles = [d[0xa800..0xc000], d[0x3000..0x4000].Concat(d[0x2000..0x2800]).ToArray()];
            bg = new byte[1024]; attr = new byte[1024];
            Array.Copy(d,0xa240,bg,0,736); Array.Copy(d,0xa520,attr,0,736); Array.Fill(known,true,0,736);
            bgpal=d[0xa080..0xa0c0]; objpal=d[0xa0c0..0xa100]; oam=d[0xa100..0xa1a0];
        }
        private static Color Palette(byte[] p,int bank,int n)
        {
            int i=(bank*4+n)*2, v=p[i]|p[i+1]<<8;
            return new Color((byte)((v&31)*255/31),(byte)(((v>>5)&31)*255/31),(byte)(((v>>10)&31)*255/31));
        }
        private static Color Gray(int n) { byte v=(byte)(255-n*85); return new Color(v,v,v); }
        private int Pixel(int bank,int tile,int x,int y,bool unsigned=true)
        {
            int idx=unsigned?tile:256+(tile<128?tile:tile-256), i=idx*16+y*2, bit=7-x;
            return ((tiles[bank][i]>>bit)&1)|(((tiles[bank][i+1]>>bit)&1)<<1);
        }
        private Background? Bg(int x,int y)
        {
            x&=255;y&=255;int i=(y/8)*32+x/8;
            if(!known[i])return null;
            int a=Cgb?attr[i]:0, px=x%8, py=y%8;
            if((a&0x20)!=0)px=7-px;if((a&0x40)!=0)py=7-py;
            int n=Pixel((a>>3)&1,bg[i],px,py,(reg[0x40]&0x10)!=0);
            return new Background(Cgb?Palette(bgpal,a&7,n):Gray((reg[0x47]>>(2*n))&3),n,(a&0x80)!=0);
        }
        private ObjectPixel? Obj(int x,int y,int[] candidates)
        {
            foreach(int i in candidates)
            {
                int oy=oam[4*i],ox=oam[4*i+1],t=oam[4*i+2],a=oam[4*i+3];
                int sx=x-(ox-8),sy=y-(oy-16);
                if(sx<0||sx>=8||sy<0||sy>=Height)continue;
                if((a&0x20)!=0)sx=7-sx;if((a&0x40)!=0)sy=Height-1-sy;
                if(Height==16)t=(t&0xfe)+sy/8;
                int n=Pixel(Cgb?(a>>3)&1:0,t,sx,sy%8);
                if(n==0)continue;
                return new ObjectPixel(Cgb?Palette(objpal,a&7,n):Gray((reg[(a&0x10)!=0?0x49:0x48]>>(2*n))&3),(a&0x80)!=0);
            }
            return null;
        }
        public (byte[],int) Draw()
        {
            byte[] rgb=new byte[160*144*3];int missing=0;
            for(int y=0;y<144;y++)
            {
                var candidates=Enumerable.Range(0,40).Where(i=>oam[4*i]-16<=y&&y<oam[4*i]-16+Height).Take(10).ToArray();
                if(!Cgb)candidates=candidates.OrderBy(i=>oam[4*i+1]).ThenBy(i=>i).ToArray();
                for(int x=0;x<160;x++)
                {
                    bool win=(Lcdc&0x20)!=0&&y>=reg[0x4a]&&x>=reg[0x4b]-7&&reg[0x4b]<=166;
                    Background? p=win?((Lcdc&0x40)!=0&&!blueMenuRecovered?null:Bg(x-(reg[0x4b]-7),y-reg[0x4a])):((Lcdc&8)!=0?null:Bg(x+reg[0x43],y+reg[0x42]));
                    Color c;
                    if(p is null){missing++;byte shade=(byte)(((x/4+y/4)&1)!=0?202:140);c=new(shade,shade,shade);}
                    else
                    {
                        var v=p.Value;c=v.Color;
                        if((Lcdc&2)!=0&&Obj(x,y,candidates) is ObjectPixel o&&!(v.Index!=0&&(o.Priority||v.Priority)))c=o.Color;
                    }
                    int k=(y*160+x)*3;rgb[k]=c.R;rgb[k+1]=c.G;rgb[k+2]=c.B;
                }
            }
            return (rgb,missing);
        }
        // Infer the missing full-screen alternate window from the Blue RAM tilemap.
        // Validate a unique framed overlay and ALL available tiles outside it,
        // accounting for scroll and wrap. Uncaptured map rows remain inference.
        public bool TryRecoverBlueOverlay(out string status)
        {
            status="unsupported_or_no_agreement";
            if(Cgb||Title!="POKEMON BLUE"||Data[0x180f]!=0||reg[0x40]!=0x62||reg[0x4a]!=0||reg[0x4b]!=7)return false;
            int checksum=0;for(int i=0x1800;i<0x1819;i++)checksum=(checksum-Data[i]-1)&255;
            if(checksum!=Data[0x1819])return false;
            const int offset=0xc3a0;
            byte Tile(int x,int y)=>Data[offset+y*20+x];
            var candidates=new List<(int Left,int Top,int Right,int Bottom)>();
            if(reg[0x42]%8==0&&reg[0x43]%8==0)
            for(int top=0;top<16;top++)for(int left=0;left<18;left++)
            {
                if(Tile(left,top)!=0x79)continue;
                for(int right=left+2;right<20;right++)for(int bottom=top+2;bottom<18;bottom++)
                {
                    if(Tile(right,top)!=0x7b||Tile(left,bottom)!=0x7d||Tile(right,bottom)!=0x7e)continue;
                    bool border=true;
                    for(int x=left+1;x<right;x++)if(Tile(x,top)!=0x7a||Tile(x,bottom)!=0x7a)border=false;
                    for(int y=top+1;y<bottom;y++)if(Tile(left,y)!=0x7c||Tile(right,y)!=0x7c)border=false;
                    if(!border)continue;
                    int matches=0;bool agree=true;var distinct=new HashSet<byte>();
                    for(int y=0;y<18;y++)for(int x=0;x<20;x++)
                    {
                        if(x>=left&&x<=right&&y>=top&&y<=bottom)continue;
                        int i=((y+reg[0x42]/8)%32)*32+(x+reg[0x43]/8)%32;
                        if(!known[i])continue;
                        if(Tile(x,y)!=bg[i]){agree=false;continue;}
                        matches++;distinct.Add(bg[i]);
                    }
                    if(agree&&matches>=100&&distinct.Count>=8)candidates.Add((left,top,right,bottom));
                }
            }
            if(candidates.Count==1)
            {
                // Preserve existing overlay recovery and provenance.
                var box=candidates[0];
                status=box==(10,0,19,15)?"inferred_from_blue_menu_buffer":"inferred_from_blue_overlay_buffer";
            }
            else
            {
                // A full-screen menu replaces the field map. The saved 32-stride
                // region at payload 0x1400 agrees independently with the 20-stride
                // RAM buffer on all 360 visible tiles in the party screen. Do not
                // assume this region is a universally valid VRAM dump: require
                // complete agreement and diversity, retain inferred provenance.
                var distinct=new HashSet<byte>();
                for(int y=0;y<18;y++)for(int x=0;x<20;x++)
                {
                    byte tile=Tile(x,y);
                    if(Data[0x1400+y*32+x]!=tile)return false;
                    distinct.Add(tile);
                }
                if(distinct.Count<8)return false;
                status="inferred_from_blue_dual_buffer";
            }
            for(int y=0;y<18;y++)for(int x=0;x<20;x++){int i=y*32+x;bg[i]=Tile(x,y);attr[i]=0;known[i]=true;}
            blueMenuRecovered=true;return true;
        }
        public bool TryRecover(out int[] a,out int[] b)
        {
            a=[];b=[];int sx=reg[0x43],sy=reg[0x42];
            if(sx%8!=0||sy%8!=0||(Lcdc&8)!=0||((Lcdc&0x20)!=0&&reg[0x4a]<144&&reg[0x4b]<=166))return false;
            var cells=(from y in Enumerable.Range(0,18) from x in Enumerable.Range(0,20) select (Y:y,X:x,I:((sy/8+y)%32)*32+(sx/8+x)%32)).ToArray();
            var present=cells.Where(c=>known[c.I]).ToArray();var absent=cells.Where(c=>!known[c.I]).ToArray();
            if(present.Length<240||present.Select(c=>bg[c.I]).Distinct().Count()<8||absent.Length==0)return false;
            int[] Find(int stride)=>Enumerable.Range(0xc000,0xe000-17*stride-19-0xc000).Where(i=>present.All(c=>Data[i+c.Y*stride+c.X]==bg[c.I])).ToArray();
            a=Find(20);b=Find(24);if(a.Length!=1||b.Length!=1)return false;
            int p=a[0],q=b[0];if(!(p+360<=q||q+428<=p))return false;
            if(cells.Any(c=>Data[p+c.Y*20+c.X]!=Data[q+c.Y*24+c.X]))return false;
            var attrs=Enumerable.Range(0,736).GroupBy(i=>bg[i]).ToDictionary(g=>g.Key,g=>g.Select(i=>attr[i]).Distinct().ToArray());
            if(Cgb&&absent.Any(c=>!attrs.TryGetValue(Data[p+c.Y*20+c.X],out var v)||v.Length!=1))return false;
            foreach(var c in absent){byte t=Data[p+c.Y*20+c.X];bg[c.I]=t;attr[c.I]=Cgb?attrs[t][0]:(byte)0;known[c.I]=true;}
            return true;
        }
    }
}
