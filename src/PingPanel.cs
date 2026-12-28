// Player 2's ping panel: SC2's own (Alt + left button held: Attack on top, On my way right, Retreat below, Defend left, a close button in
// the middle), which the game doesn't show to a joining player. The pictures and the font are read from the player's own
// StarCraft II at run time (nothing of the game is shipped); positions are those of the game's PingPanel.SC2Layout, in UI
// units (the game's UI is 1200 units high at every resolution). Plain shapes stand in if the pictures can't be read.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

static class PingPanelArt {
    public const int Close=4;
    // Same order as the ping types (EventPingOption), then the close button.
    static readonly string[] Files={"attack","omw","retreat","defend","close"};
    static readonly string[] Labels={"ATTACK","ON MY WAY","RETREAT","DEFEND"};
    static readonly Color[] Tints={Color.FromArgb(220,50,45),Color.FromArgb(255,176,40),Color.FromArgb(170,40,220),Color.FromArgb(110,90,240),Color.FromArgb(120,170,210)};
    // Button frames relative to the ping spot, UI units: 60 x 60 in the middle, the others overlap it by 10.
    static readonly Rectangle[] Frames={new Rectangle(-111,-141,222,121),new Rectangle(20,-111,121,222),new Rectangle(-111,20,222,121),new Rectangle(-141,-111,121,222),new Rectangle(-30,-30,60,60)};
    // Label centre (x, relative to the ping spot) and bottom edge (y).
    static readonly Point[] LabelAt={new Point(0,-42),new Point(90,43),new Point(0,133),new Point(-85,43)};
    const int LabelHeight=16;
    public const int Reach=146;                    // half the panel's size, UI units
    const string Textures="mods/liberty.sc2mod/base.sc2assets/assets/textures/ui_ingame_pingmenu_",FontFile="mods/core.sc2mod/base.sc2data/ui/fonts/eurostile-bol.otf";

    static readonly object gate=new object();static bool started;
    static volatile Bitmap[][] art;                // [button][0 normal, 1 hover]
    static bool gameFont;

    // Once per launcher run, in the background (opening the game's storage takes a moment).
    public static void Load(string install,Action<string> log) {
        lock(gate){if(started)return;started=true;}
        var t=new Thread(()=>{
            try {
                var names=Files.SelectMany(f=>new[]{Textures+f+"btnup.dds",Textures+f+"btnover.dds"}).Concat(new[]{FontFile}).ToArray();
                var data=TrialPreparation.ReadFiles(install,names);
                var loaded=Files.Select(f=>new[]{Dds(data[Textures+f+"btnup.dds"]),Dds(data[Textures+f+"btnover.dds"])}).ToArray();
                uint count=0;byte[] font=data[FontFile];
                gameFont=font!=null&&AddFontMemResourceEx(font,(uint)font.Length,IntPtr.Zero,ref count)!=IntPtr.Zero&&count>0;
                art=loaded;log("Ping panel: the game's own pictures"+(gameFont?" and font":"")+" loaded");
            } catch(Exception e) {log("Ping panel: drawn with plain shapes ("+e.Message+")");}
        }){IsBackground=true,Name="ping-panel-art"};
        t.Start();
    }

    // Uncompressed 32-bit BGRA, the format of these textures.
    static Bitmap Dds(byte[] d) {
        if(d==null)throw new Exception("a picture is missing");
        int h=BitConverter.ToInt32(d,12),w=BitConverter.ToInt32(d,16);
        if(d.Length<128||BitConverter.ToUInt32(d,0)!=0x20534444||BitConverter.ToInt32(d,88)!=32||BitConverter.ToInt32(d,92)!=0xFF0000||w<1||h<1||w>1024||h>1024||d.Length<128+w*h*4)throw new Exception("unknown picture format");
        var b=new Bitmap(w,h,PixelFormat.Format32bppArgb);var l=b.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,b.PixelFormat);
        Marshal.Copy(d,128,l.Scan0,w*h*4);b.UnlockBits(l);return b;
    }

    // Outline of a button (UI units, relative to the ping spot), as in the pictures; for the plain shapes.
    static PointF[] Outline(int i) {
        if(i==Close)return new[]{new PointF(-28,-28),new PointF(28,-28),new PointF(28,28),new PointF(-28,28)};
        var up=new[]{new PointF(-28,-30),new PointF(28,-30),new PointF(107,-110),new PointF(84,-134),new PointF(-84,-134),new PointF(-107,-110)};
        return up.Select(p=>i==0?p:i==1?new PointF(-p.Y,p.X):i==2?new PointF(-p.X,-p.Y):new PointF(p.Y,-p.X)).ToArray();
    }
    // The button in the direction of a point relative to the ping spot (UI units), however far out: 0-3 ping type, 4 close.
    public static int Hit(double x,double y) {
        if(Math.Abs(x)<=30&&Math.Abs(y)<=30)return Close;
        return Math.Abs(x)>Math.Abs(y)?(x>0?1:3):(y<0?0:2);
    }

    // The whole panel, ping spot in the middle, premultiplied for UpdateLayeredWindow. scale: pixels per UI unit.
    public static Bitmap Compose(double scale,int hover) {
        int size=2*(int)Math.Ceiling(Reach*scale);float mid=size/2f,s=(float)scale;
        var bmp=new Bitmap(size,size,PixelFormat.Format32bppPArgb);var pictures=art;
        using(var g=Graphics.FromImage(bmp)) {
            g.SmoothingMode=SmoothingMode.AntiAlias;g.InterpolationMode=InterpolationMode.HighQualityBicubic;g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            for(int i=0;i<Files.Length;i++) {
                if(pictures!=null){var f=Frames[i];g.DrawImage(pictures[i][i==hover?1:0],new RectangleF(mid+f.X*s,mid+f.Y*s,f.Width*s,f.Height*s));continue;}
                var outline=Outline(i).Select(p=>new PointF(mid+p.X*s,mid+p.Y*s)).ToArray();
                using(var fill=new SolidBrush(i==hover?Color.FromArgb(215,20,62,96):Color.FromArgb(175,18,26,32)))g.FillPolygon(fill,outline);
                using(var pen=new Pen(i==hover?Color.FromArgb(90,190,240):Color.FromArgb(60,90,110),1.5f*s))g.DrawPolygon(pen,outline);
                using(var edge=new Pen(i==hover?Color.White:Tints[i],3.5f*s)) {
                    if(i<4)g.DrawLine(edge,outline[0],outline[1]);
                    else {float a=9*s;g.DrawLine(edge,mid-a,mid-a,mid+a,mid+a);g.DrawLine(edge,mid-a,mid+a,mid+a,mid-a);}
                }
            }
        }
        for(int i=0;i<4;i++)Text(bmp,Labels[i],mid+LabelAt[i].X*s,mid+LabelAt[i].Y*s,LabelHeight*s);
        return bmp;
    }

    // White text centred on x with its cell's bottom at y. GDI, because GDI+ can't use the game's OpenType font; GDI knows no
    // alpha, so the text is drawn white on black and its brightness is the coverage.
    static void Text(Bitmap target,string text,float x,float bottom,float height) {
        int w=(int)(height*text.Length)+8,h=(int)Math.Ceiling(height*1.4);
        using(var ink=new Bitmap(w,h,PixelFormat.Format32bppRgb)) {
            using(var g=Graphics.FromImage(ink)) {
                g.Clear(Color.Black);IntPtr dc=g.GetHdc();
                IntPtr font=CreateFont(-(int)Math.Round(height),0,0,0,700,0,0,0,1,0,0,4,0,gameFont?"Eurostile":"Segoe UI"),old=SelectObject(dc,font);
                SetBkMode(dc,1);SetTextColor(dc,0xFFFFFF);var r=new RECT{Right=w,Bottom=h};
                DrawText(dc,text,text.Length,ref r,0x1|0x8|0x20|0x100);   // centre, bottom, single line, no clip
                SelectObject(dc,old);DeleteObject(font);g.ReleaseHdc(dc);
            }
            int left=(int)Math.Round(x-w/2f),top=(int)Math.Round(bottom)-h;
            var a=ink.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,ink.PixelFormat);var b=target.LockBits(new Rectangle(0,0,target.Width,target.Height),ImageLockMode.ReadWrite,target.PixelFormat);
            var src=new byte[a.Stride*h];var dst=new byte[b.Stride*target.Height];Marshal.Copy(a.Scan0,src,0,src.Length);Marshal.Copy(b.Scan0,dst,0,dst.Length);
            for(int j=0;j<h;j++)for(int i=0;i<w;i++) {
                int tx=left+i,ty=top+j,c=src[j*a.Stride+i*4+1];if(c==0||tx<0||ty<0||tx>=target.Width||ty>=target.Height)continue;
                int o=ty*b.Stride+tx*4;for(int k=0;k<4;k++)dst[o+k]=(byte)(c+dst[o+k]*(255-c)/255);
            }
            Marshal.Copy(dst,0,b.Scan0,dst.Length);target.UnlockBits(b);ink.UnlockBits(a);
        }
    }

    // Puts the picture on a layered window at a screen position (UpdateLayeredWindow: per-pixel transparency) and shows it.
    public static void Show(IntPtr hwnd,Bitmap picture,int left,int top) {
        IntPtr screen=GetDC(IntPtr.Zero),dc=CreateCompatibleDC(screen),bits=picture.GetHbitmap(Color.FromArgb(0)),old=SelectObject(dc,bits);
        try {
            var at=new POINT{X=left,Y=top};var from=new POINT();var size=new POINT{X=picture.Width,Y=picture.Height};
            var blend=new BLENDFUNCTION{SourceConstantAlpha=255,AlphaFormat=1};
            if(!UpdateLayeredWindow(hwnd,screen,ref at,ref size,dc,ref from,0,ref blend,2))throw new Exception("UpdateLayeredWindow "+Marshal.GetLastWin32Error());
        } finally {SelectObject(dc,old);DeleteObject(bits);DeleteDC(dc);ReleaseDC(IntPtr.Zero,screen);}
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT {public int X,Y;}
    [StructLayout(LayoutKind.Sequential)] struct RECT {public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)] struct BLENDFUNCTION {public byte BlendOp,BlendFlags,SourceConstantAlpha,AlphaFormat;}
    [DllImport("user32.dll",SetLastError=true)] static extern bool UpdateLayeredWindow(IntPtr hwnd,IntPtr screen,ref POINT at,ref POINT size,IntPtr dc,ref POINT from,uint key,ref BLENDFUNCTION blend,uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int DrawText(IntPtr dc,string text,int length,ref RECT r,uint format);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern int SetBkMode(IntPtr dc,int mode);
    [DllImport("gdi32.dll")] static extern uint SetTextColor(IntPtr dc,uint color);
    [DllImport("gdi32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CreateFont(int height,int width,int escapement,int orientation,int weight,uint italic,uint underline,uint strike,uint charset,uint outPrecision,uint clipPrecision,uint quality,uint pitch,string face);
    [DllImport("gdi32.dll")] static extern IntPtr AddFontMemResourceEx(byte[] font,uint size,IntPtr reserved,ref uint count);
}
