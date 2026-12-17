using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace CodexToolsHost.Paper
{
    // Rasterize on the PC when indexing. Both preview and offline reading
    // consume the same one-bit glyphs, including when moved to another PC.
    internal sealed class BookFace : IDisposable
    {
        private readonly Bitmap bitmap=new Bitmap(40,40,PixelFormat.Format32bppArgb);
        private readonly Graphics g;
        private readonly Font han,latin;
        private readonly int pixels;
        private readonly byte[] raster=new byte[40*40*4];
        private readonly StringFormat format=(StringFormat)StringFormat.GenericTypographic.Clone();
        internal BookFace(int px)
        {
            pixels=px;
            g=Graphics.FromImage(bitmap);
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            format.FormatFlags|=StringFormatFlags.NoClip;
            han=new Font("Noto Sans SC",px,FontStyle.Regular,GraphicsUnit.Pixel);
            if(han.Name.IndexOf("Noto Sans",StringComparison.OrdinalIgnoreCase)<0){
                han.Dispose();han=new Font("Microsoft YaHei",px,FontStyle.Regular,GraphicsUnit.Pixel);
            }
            latin=new Font("Consolas",px*0.89f,FontStyle.Regular,GraphicsUnit.Pixel);
        }
        internal byte[] Glyph(char c)
        {
            byte[] result=new byte[64];
            if(Char.IsWhiteSpace(c))return result;
            int w=c<128?pixels/2:pixels;
            var font=c<128?latin:han;
            g.Clear(Color.White);
            g.DrawString(c.ToString(),font,Brushes.Black,6,6-(font.GetHeight(g)-pixels)/2,format);
            var bits=bitmap.LockBits(new Rectangle(0,0,40,40),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try{Marshal.Copy(bits.Scan0,raster,0,raster.Length);}
            finally{bitmap.UnlockBits(bits);}
            for(int y=0;y<pixels;y++)for(int x=0;x<w;x++){
                if(raster[((y+6)*40+x+6)*4]<(c<128?166:136)){
                    int bit=y*w+x;result[bit/8]|=(byte)(128>>(bit%8));
                }
            }
            return result;
        }
        public void Dispose(){g.Dispose();bitmap.Dispose();han.Dispose();latin.Dispose();format.Dispose();}
    }
    public static partial class PaperRender
    {
        // Bit x represents column x. Read only the original rows when adding ink,
        // keeping one white pixel between parallel strokes and between cells.
        private static void DrawBookGlyph(Canvas dst,int x,int y,uint[] rows,int width,int size,int weight)
        {
            uint inside=(1u<<(width-1))-1;
            for(int r=0;r<size;r++){
                uint ink=rows[r+2],above=rows[r+1],below=rows[r+3];
                uint result=ink;
                if(weight>0){
                    uint thin=ink & (above|below) & ~(ink<<1);
                    result|=(thin<<1) & ~(ink>>1) & inside;
                }
                if(weight==2 && r+1<size){
                    uint thin=above & ((above<<1)|(above>>1)) & ~rows[r];
                    result|=thin & ~below;
                }
                for(int col=0;col<width;col++)if((result & (1u<<col))!=0)dst.Dot(x+col,y+r);
            }
        }
        internal static byte[] FlowPage(string text,int page,int pages,int size,int weight,Func<char,byte[]> glyph)
        {
            var dst=new Canvas();
            int pitch=ReaderBook.Pitch(size),left=ReaderBook.Left(size);
            int y=(184-(ReaderBook.Rows(size)-1)*pitch-size)/2;
            foreach(string line in text.Split('\n')){
                int x=left;
                foreach(char c in line){
                    byte[] bytes=glyph(c);int w=ReaderBook.Cell(c)*size/16;
                    var rows=new uint[size+3];
                    for(int r=0;r<size;r++)for(int col=0;col<w;col++){
                        int bit=r*w+col;
                        if((bytes[bit/8]&(128>>(bit%8)))!=0)rows[r+2]|=1u<<col;
                    }
                    DrawBookGlyph(dst,x,y,rows,w,size,weight);
                    x+=w;
                }
                y+=pitch;
            }
            return FinishPage(dst,page,pages);
        }
    }
}
