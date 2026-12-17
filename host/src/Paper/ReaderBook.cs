using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace CodexToolsHost.Paper
{
    internal sealed partial class ReaderBook
    {
        internal const int Magic=0x314b4245;
        internal sealed class Chapter
        {
            internal int Page,Start;
            internal string Name;
            public override string ToString(){return Name;}
        }
        internal string Title,Format,PathOnPc;
        internal List<Chapter> Chapters=new List<Chapter>();
        internal int Pages,Page,Slot=-1;
        internal uint Sequence;
        internal byte[] Header;
        internal bool IsCurrent;
        internal int Blocks {get{return BitConverter.ToInt32(Header,40);}}
        internal byte[] Digest {get{return Header.Skip(4).Take(32).ToArray();}}
        internal string CardFile {get{return Key.Substring(0,24)+".RBK";}}
        internal string Key {get{return BitConverter.ToString(Header,4,32).Replace("-","");}}
        internal string Label {get{return Slot<0?"电脑":"TF";}}
        public override string ToString(){return Title;}
        private static int Sector(long n){return checked((int)((n+511)/512));}
        private static void Align(BinaryWriter output){output.BaseStream.Position=Sector(output.BaseStream.Position)*512;}
        private static uint Hash(Stream data)
        {
            uint result=0;byte[] block=new byte[4096];
            for(long at=0;at<data.Length;at+=4096){
                if(data.Read(block,0,4096)!=4096)throw new EndOfStreamException();
                result=((result<<1)|(result>>31))^PaperClient.Crc32(block);
            }
            return result;
        }
        internal static ReaderBook LegacyImport(string file,string library)
        {
            Directory.CreateDirectory(library);
            string job=Path.Combine(library,Guid.NewGuid().ToString("N"));
            try{
                using(var body=new FileStream(job+".body",FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.DeleteOnClose))
                using(var pack=new FileStream(job+".pack",FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.DeleteOnClose)){
                    var input=BookSource.Read(file);
                    var book=new ReaderBook{Title=input.Title,Format=input.Format};
                    var chars=new SortedSet<char>();
                    var offsets=new List<uint>();
                    var sizes=new List<uint>();
                    var lines=new List<string>(9);
                    Action flush=delegate{
                        if(lines.Count==0)return;
                        string text=String.Join("\n",lines);lines.Clear();
                        chars.UnionWith(text);
                        var bytes=Encoding.Unicode.GetBytes(text);
                        offsets.Add(checked((uint)body.Position));
                        sizes.Add((uint)bytes.Length|(PaperClient.Crc32(bytes)<<16));
                        body.Write(bytes,0,bytes.Length);
                    };
                    foreach(var part in input.Parts){
                        bool first=true;
                        foreach(var line in PaperRender.ReaderLines(part.Text.ToString())){
                            if(first){book.Chapters.Add(new Chapter{Name=part.Name,Page=offsets.Count});first=false;}
                            lines.Add(line);if(lines.Count==9)flush();
                        }
                        flush();part.Text=null;
                    }
                    chars.Remove('\n');book.Pages=offsets.Count;
                    if(book.Pages==0 || chars.Count==0)throw new InvalidDataException("没有可排版的文字。");
                    if(chars.Count>10240)throw new InvalidDataException("本书使用的不同字形超过设备字库缓存。");
                    using(var w=new BinaryWriter(pack,Encoding.UTF8,true)){
                        pack.Position=32;
                        w.Write(book.Title);w.Write(book.Format);w.Write(book.Chapters.Count);
                        foreach(var ch in book.Chapters){w.Write(ch.Page);w.Write(ch.Name);}
                        int meta=checked((int)pack.Position);
                        if(meta>32*1024*1024)throw new InvalidDataException("目录元数据过大。");
                        Align(w);int dict=Sector(pack.Position);
                        foreach(char c in chars)w.Write((ushort)c);
                        foreach(char c in chars)w.Write((byte)PaperRender.ReaderWidth(c));
                        Align(w);int font=Sector(pack.Position);
                        foreach(char c in chars)w.Write(PaperRender.ReaderGlyph(c));
                        Align(w);int index=Sector(pack.Position);
                        uint start=checked((uint)(Sector(pack.Position+book.Pages*8L)*512L));
                        for(int i=0;i<book.Pages;i++){
                            w.Write(checked(start+offsets[i]));w.Write(sizes[i]);
                        }
                        pack.Position=start;body.Position=0;body.CopyTo(pack);
                        int blocks=checked((int)((pack.Length+4095)/4096));
                        if(blocks>1048575)throw new InvalidDataException("索引超过单文件可寻址空间。");
                        pack.SetLength(4096L*blocks);pack.Position=0;
                        w.Write(Magic);w.Write(chars.Count);w.Write(dict);w.Write(font);w.Write(index);w.Write(meta);w.Write(book.Pages);
                        w.Flush();
                        using(var sha=SHA256.Create())using(var h=new MemoryStream())using(var header=new BinaryWriter(h)){
                            header.Write(Magic);pack.Position=0;header.Write(sha.ComputeHash(pack));
                            pack.Position=0;header.Write(Hash(pack));header.Write(blocks);header.Write(book.Pages+2);
                            book.Header=h.ToArray();
                        }
                    }
                    book.PathOnPc=Path.Combine(library,book.Key+".book");
                    using(var output=File.Create(job+".tmp")){
                        output.Write(book.Header,0,48);pack.Position=0;pack.CopyTo(output);output.Flush(true);
                    }
                    if(File.Exists(book.PathOnPc))File.Replace(job+".tmp",book.PathOnPc,null);
                    else File.Move(job+".tmp",book.PathOnPc);
                    return book;
                }
            }finally{if(File.Exists(job+".tmp"))File.Delete(job+".tmp");}
        }
        internal static ReaderBook Catalog(byte[] header,byte[] meta)
        {
            if(header.Length==48 && BitConverter.ToInt32(header,0)==FlowMagic)return FlowCatalog(header,meta);
            if(meta.Length<32 || BitConverter.ToInt32(meta,0)!=Magic || BitConverter.ToInt32(header,0)!=Magic)
                throw new InvalidDataException("书籍标识错误。");
            var b=new ReaderBook{Header=header,Pages=BitConverter.ToInt32(header,44)-2};
            if(b.Pages<1 || b.Pages>536870910 || BitConverter.ToInt32(meta,24)!=b.Pages)throw new InvalidDataException("页数无效。");
            using(var r=new BinaryReader(new MemoryStream(meta))){
                r.BaseStream.Position=32;
                b.Title=r.ReadString();b.Format=r.ReadString();int n=r.ReadInt32();
                if(n<1 || n>b.Pages)throw new InvalidDataException("章节数量无效。");
                for(int i=0;i<n;i++){
                    int p=r.ReadInt32();
                    if(p<0 || p>=b.Pages || (i==0?p!=0:p<=b.Chapters[i-1].Page))throw new InvalidDataException("章节位置异常。");
                    b.Chapters.Add(new Chapter{Name=r.ReadString(),Page=p});
                }
            }
            return b;
        }
        internal static ReaderBook Local(string path)
        {
            using(var r=new BinaryReader(File.OpenRead(path))){
                var h=r.ReadBytes(48);
                if(h.Length!=48 || r.BaseStream.Length!=48+4096L*BitConverter.ToUInt32(h,40))throw new InvalidDataException();
                r.BaseStream.Position=68;
                int size=r.ReadInt32();
                if(size<32||size>33554432 || size+48>r.BaseStream.Length)throw new InvalidDataException();
                r.BaseStream.Position=48;
                var b=Catalog(h,r.ReadBytes(size));b.PathOnPc=path;return b;
            }
        }
        internal string Text(int page)
        {
            if(Flow)return ReadText(page,StartOf(page));
            using(var r=new BinaryReader(File.OpenRead(PathOnPc))){
                r.BaseStream.Position=64;
                long offset=48+512L*r.ReadUInt32()+page*8L;
                r.BaseStream.Position=offset;
                long pos=48+r.ReadUInt32();int n=r.ReadUInt16(),crc=r.ReadUInt16();
                if(n<1||n>480||pos+n>r.BaseStream.Length)throw new InvalidDataException();
                r.BaseStream.Position=pos;byte[] data=r.ReadBytes(n);
                if((ushort)PaperClient.Crc32(data)!=crc)throw new InvalidDataException("此页缓存已损坏，请重新导入。");
                return Encoding.Unicode.GetString(data);
            }
        }
        internal void SetState(int slot,byte[] status)
        {
            if(status.Length!=66 || !Header.SequenceEqual(status.Skip(6).Take(48)))throw new IOException("卡上书籍已变化，请刷新。");
            Slot=slot;IsCurrent=(status[5]&2)!=0;Sequence=BitConverter.ToUInt32(status,54);
            Position=BitConverter.ToInt32(status,58)-2;
            if(Position<0 || Position>=BitConverter.ToInt32(Header,44)-2)throw new InvalidDataException("书签位置无效。");
            ApplySize(Flow?SizeFrom(status):18);
        }
    }

    public static partial class PaperRender
    {
        internal static int ReaderWidth(char c){return GlyphFor(c).Width;}
        internal static byte[] ReaderGlyph(char c)
        {
            var glyph=GlyphFor(c);
            byte[] bits=(byte[])glyph.Bits.Clone();
            for(int row=0;row<16;row++){
                int old=bits[2*row]*256+bits[2*row+1];
                for(int col=0;col+2<glyph.Width;col++){
                    if((old&(0xe000>>col))==(0x8000>>col))
                        bits[row*2+(col+1)/8]|=(byte)(128>>((col+1)%8));
                }
            }
            return bits;
        }
        private static bool Letter(char c){return c<128 && Char.IsLetterOrDigit(c);}
        internal static IEnumerable<string> ReaderLines(string text)
        {

            using(var input=new StringReader(text)){
                string raw;
                while((raw=input.ReadLine())!=null){
                    char[] line=raw.Trim().ToCharArray();
                    for(int i=0;i<line.Length;i++)if(!HasGlyph(line[i]))line[i]=HasGlyph('□')?'□':'?';
                    int start=0;
                    while(start<line.Length){
                        while(start<line.Length && Char.IsWhiteSpace(line[start]))start++;
                        if(start==line.Length)break;
                        int end=start,width=0;
                        while(end<line.Length && width+ReaderWidth(line[end])<=176)width+=ReaderWidth(line[end++]);
                        if(end<line.Length && end>start+1){
                            if(Letter(line[end])&&Letter(line[end-1])){
                                int cut=end-1;
                                while(cut>start && Letter(line[cut-1]))cut--;
                                if(cut>start)end=cut;
                            }
                            while(end>start+1 && ("，。！？、；：」）》】”’…,.!?;:".IndexOf(line[end])>=0 ||
                                  "（《“「【‘".IndexOf(line[end-1])>=0))end--;
                        }
                        yield return new string(line,start,end-start).TrimEnd();start=end;
                    }
                }
            }

        }
        internal static byte[] BookPage(string text,int page,int count)
        {
            return SizedBookPage(text,page,count,16);
        }
        internal static byte[] SizedBookPage(string text,int page,int count,int size,int weight=0)
        {
            if(size!=16 && size!=18)throw new ArgumentOutOfRangeException("size");
            var dst=new Canvas();
            int top=6-(size-16)/2, left=(200-11*size)/2;
            foreach(string line in text.Split('\n')){
                if(size==16)dst.Text(line,left,top,bold:true);
                else {
                    int pen=left;
                    foreach(char c in line){
                        byte[] glyph=ReaderGlyph(c);
                        int width=ReaderWidth(c)*size/16;
                        var rows=new uint[size+3];
                        for(int y=0;y<size;y++)for(int col=0;col<width;col++){
                            int sy=(2*y+1)*8/size, sx=(2*col+1)*8/size;
                            if((glyph[2*sy+sx/8] & (128>>(sx%8)))!=0)rows[y+2]|=1u<<col;
                        }
                        DrawBookGlyph(dst,pen,top,rows,width,size,weight);
                        pen+=width;
                    }
                }
                top+=20;
            }
            return FinishPage(dst,page,count);
        }
        private static byte[] FinishPage(Canvas dst,int page,int count)
        {
            byte[,] digits={{62,81,73,69,62},{0,66,127,64,0},{66,97,81,73,70},{33,65,69,75,49},
                {24,20,18,127,16},{39,69,69,69,57},{60,74,73,73,48},{1,113,9,5,3},{54,73,73,73,54},
                {6,73,73,41,30},{32,16,8,4,2}};
            string number=(page+1).ToString(Invariant)+"/"+count.ToString(Invariant);int x=100-4*number.Length;
            foreach(char c in number){
                for(int col=0;col<5;col++)for(int r=0;r<7;r++)
                    if((digits[c=='/'?10:c-'0',col]&(1<<r))!=0)dst.Dot(x+col,187+r);
                x+=8;
            }
            return dst.Bytes;
        }
    }
}
