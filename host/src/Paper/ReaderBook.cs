using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace CodexToolsHost.Paper
{
    internal sealed class ReaderBook
    {
        internal const int Magic=0x314b4245;
        internal sealed class Chapter
        {
            internal int Page;
            internal string Name;
            public override string ToString(){return Name;}
        }
        internal string Title,Format,PathOnPc;
        internal List<Chapter> Chapters=new List<Chapter>();
        internal int Pages,Page,Slot=-1;
        internal uint Sequence;
        internal byte[] Header,Data;
        internal string Key {get{return BitConverter.ToString(Header,4,32).Replace("-","");}}
        internal string Label {get{return Slot<0?"电脑":"TF";}}
        public override string ToString(){return Title;}
        private static int Sector(long n){return checked((int)((n+511)/512));}
        private static void Align(BinaryWriter output){output.BaseStream.Position=Sector(output.BaseStream.Position)*512;}
        private static uint Hash(byte[] data)
        {
            uint result=0;byte[] block=new byte[4096];
            for(int at=0;at<data.Length;at+=4096){
                Buffer.BlockCopy(data,at,block,0,4096);
                result=((result<<1)|(result>>31))^PaperClient.Crc32(block);
            }
            return result;
        }
        internal static ReaderBook Import(string file,string library)
        {
            var input=BookSource.Read(file);
            var book=new ReaderBook{Title=input.Title,Format=input.Format};
            var pages=new List<string>();var chars=new SortedSet<char>();
            foreach(var part in input.Parts){
                var lines=PaperRender.ReaderLines(part.Text.ToString());
                if(lines.Count==0)continue;
                book.Chapters.Add(new Chapter{Name=part.Name,Page=pages.Count});
                for(int line=0;line<lines.Count;line+=9){
                    string s=String.Join("\n",lines.GetRange(line,Math.Min(9,lines.Count-line)));
                    chars.UnionWith(s);pages.Add(s);
                    if(pages.Count>65534)throw new InvalidDataException("单册页数过多，请分卷导入。");
                }
            }
            chars.Remove('\n');
            if(pages.Count==0 || chars.Count==0)throw new InvalidDataException("没有可排版的文字。");
            book.Pages=pages.Count;
            using(var stream=new MemoryStream())
            using(var w=new BinaryWriter(stream)){
                stream.Position=32;
                w.Write(book.Title);w.Write(book.Format);w.Write(book.Chapters.Count);
                foreach(var ch in book.Chapters){w.Write(ch.Page);w.Write(ch.Name);}
                int meta=(int)stream.Position;
                if(meta>250000)throw new InvalidDataException("目录过长，请分卷导入。");
                Align(w);int dict=Sector(stream.Position);
                foreach(char c in chars)w.Write((ushort)c);
                foreach(char c in chars)w.Write((byte)PaperRender.ReaderWidth(c));
                Align(w);int font=Sector(stream.Position);
                foreach(char c in chars)w.Write(PaperRender.ReaderGlyph(c));
                Align(w);int index=Sector(stream.Position);
                stream.Position+=8*pages.Count;
                Align(w);
                for(int i=0;i<pages.Count;i++){
                    byte[] text=Encoding.Unicode.GetBytes(pages[i]);
                    int at=(int)stream.Position;
                    stream.Position=index*512+8*i;
                    w.Write(at);w.Write((ushort)text.Length);w.Write((ushort)PaperClient.Crc32(text));
                    stream.Position=at;w.Write(text);
                }
                int blocks=(int)((stream.Length+4095)/4096);
                if(blocks>1023)throw new InvalidDataException("本书排版后超过单册约 4 MiB，请分卷导入。");
                stream.SetLength(4096*blocks);
                stream.Position=0;
                w.Write(Magic);w.Write(chars.Count);w.Write(dict);w.Write(font);w.Write(index);w.Write(meta);w.Write(book.Pages);
                book.Data=stream.ToArray();
                using(var sha=SHA256.Create())using(var h=new MemoryStream())using(var header=new BinaryWriter(h)){
                    header.Write(Magic);header.Write(sha.ComputeHash(book.Data));header.Write(Hash(book.Data));
                    header.Write(blocks);header.Write(book.Pages+2);book.Header=h.ToArray();
                }
            }
            Directory.CreateDirectory(library);
            book.PathOnPc=Path.Combine(library,book.Key+".book");
            string tmp=book.PathOnPc+".tmp";
            using(var output=File.Create(tmp)){output.Write(book.Header,0,48);output.Write(book.Data,0,book.Data.Length);output.Flush(true);}
            if(File.Exists(book.PathOnPc))File.Replace(tmp,book.PathOnPc,null);
            else File.Move(tmp,book.PathOnPc);
            return book;
        }
        internal static ReaderBook Catalog(byte[] header,byte[] meta)
        {
            if(meta.Length<32 || BitConverter.ToInt32(meta,0)!=Magic || BitConverter.ToInt32(header,0)!=Magic)
                throw new InvalidDataException("书籍标识错误。");
            var b=new ReaderBook{Header=header,Pages=BitConverter.ToInt32(header,44)-2};
            if(b.Pages<1 || b.Pages>65534 || BitConverter.ToInt32(meta,24)!=b.Pages)throw new InvalidDataException("页数无效。");
            using(var r=new BinaryReader(new MemoryStream(meta))){
                r.BaseStream.Position=32;
                b.Title=r.ReadString();b.Format=r.ReadString();int n=r.ReadInt32();
                if(n<1 || n>8192)throw new InvalidDataException("章节数量无效。");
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
                if(r.BaseStream.Length<4144 || r.BaseStream.Length>4194304)throw new InvalidDataException();
                var h=r.ReadBytes(48);var bytes=r.ReadBytes((int)r.BaseStream.Length-48);
                using(var sha=SHA256.Create())if(!sha.ComputeHash(bytes).SequenceEqual(h.Skip(4).Take(32)))
                    throw new InvalidDataException("书籍本地缓存不完整，请重新导入。");
                var b=Catalog(h,bytes);b.PathOnPc=path;b.Data=bytes;return b;
            }
        }
        internal string Text(int page)
        {
            int offset=BitConverter.ToInt32(Data,16)*512+page*8;
            return Encoding.Unicode.GetString(Data,BitConverter.ToInt32(Data,offset),BitConverter.ToUInt16(Data,offset+4));
        }
        internal void SetState(int slot,byte[] status)
        {
            if(status.Length!=66 || !Header.SequenceEqual(status.Skip(6).Take(48)))throw new IOException("卡上书籍已变化，请刷新。");
            Slot=slot;Sequence=BitConverter.ToUInt32(status,54);Page=BitConverter.ToInt32(status,58)-2;
            if(Page<0 || Page>=Pages)throw new InvalidDataException("书签位置无效。");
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
        internal static List<string> ReaderLines(string text)
        {
            var lines=new List<string>();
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
                        lines.Add(new string(line,start,end-start).TrimEnd());start=end;
                    }
                }
            }
            return lines;
        }
        internal static byte[] BookPage(string text,int page,int count)
        {
            var dst=new Canvas();int top=6;
            foreach(string line in text.Split('\n')){dst.Text(line,12,top,bold:true);top+=20;}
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
