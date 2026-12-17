using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace CodexToolsHost.Paper
{
    // EBK2 keeps one stream. Directory entries contain offsets in UTF-16
    // units, a CRC of the source span and the number of units in each row.
    internal sealed partial class ReaderBook
    {
        internal const int FlowMagic=0x324b4245;
        internal int Position, Pixels=18, Weight=1;
        internal bool Flow {get{return BitConverter.ToInt32(Header,0)==FlowMagic;}}
        private readonly int[][] starts=new int[3][];
        private int[] Starts {get{return starts[(Pixels-18)/2];}}
        internal static int SizeFrom(byte[] state)
        {
            int choice=(state[5]>>2)&3;
            return choice==0?18:16+choice*2;
        }
        internal int StartOf(int page){return Flow?Starts[page]:page;}
        internal int PageAt(int position)
        {
            if(!Flow)return position;
            int index=Array.BinarySearch(Starts,position);
            return index<0?(~index)-1:index;
        }
        internal void ApplySize(int size)
        {
            if(!Flow){Page=Position;return;}
            if(size!=18 && size!=20 && size!=22)throw new ArgumentOutOfRangeException("size");
            if(Pixels!=size || Pages==0){
                Pixels=size;Pages=Starts.Length;
                foreach(var ch in Chapters)ch.Page=PageAt(ch.Start);
            }
            Page=PageAt(Position);
        }

        internal static int Cell(char c){return c<128?8:16;}
        internal static int Rows(int px){return 17-px/2;}
        internal static int Pitch(int px){return px+(px==18?4:px==20?6:8);}
        internal static int Left(int px){return px==22?12:10;}
        private static bool Word(char c){return c<128 && Char.IsLetterOrDigit(c);}
        private static int Break(string s,int start,int width)
        {
            int end=start;
            while(end<s.Length && s[end]!='\n' && Cell(s[end])<=width){
                width-=Cell(s[end]);end++;
            }
            if(end==s.Length)return end;
            if(s[end]=='\n')return end+1;
            if(end>start+1 && Word(s[end]) && Word(s[end-1])){
                int cut=end-1;
                while(cut>start && Word(s[cut-1]))cut--;
                if(cut>start)end=cut;
            }
            while(end>start+1 && ("，。！？、；：」）》】”’…,.!?;:".IndexOf(s[end])>=0 ||
                                  "（《“「【‘".IndexOf(s[end-1])>=0))end--;
            return end;
        }

        private sealed class Layout
        {
            internal readonly int Size;
            internal readonly MemoryStream Entries=new MemoryStream(),Lengths=new MemoryStream();
            internal int Font,Directory;
            internal Layout(int px){Size=px;}
            internal void Append(string part,byte[] raw,int origin)
            {
                int at=0,rows=Rows(Size),limit=(200-2*Left(Size))*16/Size;
                var entry=new byte[16];
                using(var writer=new BinaryWriter(Entries,Encoding.UTF8,true)){
                    while(at<part.Length){
                        int start=at;
                        Array.Clear(entry,0,16);
                        for(int row=0;row<rows && at<part.Length;row++){
                            int end=Break(part,at,limit);
                            if(end<=at)throw new InvalidDataException("正文换行失败。");
                            entry[8+row]=checked((byte)(end-at));
                            at=end;
                        }
                        int n=at-start;
                        if(n>192)throw new InvalidDataException("页长异常。");
                        writer.Write(checked(start+origin));writer.Write((ushort)n);
                        writer.Write((ushort)PaperClient.Crc32(raw,start*2,n*2));
                        writer.Write(entry,8,8);
                        Lengths.WriteByte((byte)n);
                    }
                }
            }
        }

        internal static ReaderBook Import(string file,string library)
        {
            Directory.CreateDirectory(library);
            string job=Path.Combine(library,Guid.NewGuid().ToString("N"));
            try{
                using(var body=new FileStream(job+".body",FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.DeleteOnClose))
                using(var pack=new FileStream(job+".pack",FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.DeleteOnClose))
                using(var output=new BinaryWriter(pack,Encoding.UTF8,true)){
                    var input=BookSource.Read(file);
                    var layouts=new[]{new Layout(18),new Layout(20),new Layout(22)};
                    var chapters=new List<Chapter>();
                    var chars=new SortedSet<char>();
                    foreach(var part in input.Parts){
                        string text=part.Text.ToString().Replace("\r","");part.Text=null;
                        if(text.Any(Char.IsSurrogate))text=System.Text.RegularExpressions.Regex.Replace(text,
                            @"[\uD800-\uDBFF][\uDC00-\uDFFF]|[\uD800-\uDFFF]","□");
                        if(text.Length==0)continue;
                        int start=checked((int)(body.Position/2));
                        chapters.Add(new Chapter{Name=part.Name,Start=start});
                        for(int j=0;j<text.Length;j++)if(text[j]!='\n')chars.Add(text[j]);
                        var raw=Encoding.Unicode.GetBytes(text);
                        foreach(var layout in layouts)layout.Append(text,raw,start);
                        body.Write(raw,0,raw.Length);
                    }
                    int units=checked((int)(body.Position/2));
                    if(units==0 || chars.Count==0)throw new InvalidDataException("没有可排版的文字。");
                    if(chars.Count>10240)throw new InvalidDataException("本书使用的不同字形超过设备字库缓存。");
                    pack.Position=64;
                    output.Write(input.Title);output.Write(input.Format);output.Write(chapters.Count);
                    foreach(var ch in chapters){output.Write(ch.Start);output.Write(ch.Name);}
                    foreach(var l in layouts)l.Lengths.WriteTo(pack);
                    int meta=checked((int)pack.Position);
                    if(meta>33554432)throw new InvalidDataException("目录元数据过大。");
                    Align(output);int dict=Sector(pack.Position);
                    foreach(var c in chars)output.Write((ushort)c);
                    foreach(var c in chars)output.Write((byte)Cell(c));
                    foreach(var l in layouts){
                        Align(output);l.Font=Sector(pack.Position);
                        using(var face=new BookFace(l.Size))
                            foreach(var c in chars)output.Write(face.Glyph(c));
                        Align(output);l.Directory=Sector(pack.Position);
                        l.Entries.WriteTo(pack);
                    }
                    Align(output);int data=Sector(pack.Position);
                    body.Position=0;body.CopyTo(pack);
                    int blocks=checked((int)((pack.Length+4095)/4096));
                    if(blocks>1048575)throw new InvalidDataException("索引超过单文件可寻址空间。");
                    pack.SetLength(blocks*4096L);pack.Position=0;
                    output.Write(FlowMagic);output.Write(chars.Count);output.Write(dict);output.Write(data);
                    output.Write(0);output.Write(meta);output.Write(units);
                    foreach(var l in layouts){output.Write(l.Font);output.Write(l.Directory);output.Write((int)l.Lengths.Length);}
                    output.Flush();
                    byte[] head;
                    using(var sha=SHA256.Create())using(var h=new MemoryStream())using(var w=new BinaryWriter(h)){
                        w.Write(FlowMagic);pack.Position=0;w.Write(sha.ComputeHash(pack));
                        pack.Position=0;w.Write(Hash(pack));w.Write(blocks);w.Write(units+2);
                        head=h.ToArray();
                    }
                    string dest=Path.Combine(library,BitConverter.ToString(head,4,32).Replace("-","")+".book");
                    using(var f=File.Create(job+".tmp")){
                        f.Write(head,0,48);pack.Position=0;pack.CopyTo(f);f.Flush(true);
                    }
                    if(File.Exists(dest))File.Replace(job+".tmp",dest,null);else File.Move(job+".tmp",dest);
                    return Local(dest);
                }
            }finally{if(File.Exists(job+".tmp"))File.Delete(job+".tmp");}
        }
        private static ReaderBook FlowCatalog(byte[] head,byte[] meta)
        {
            int length=BitConverter.ToInt32(head,44)-2;
            if(length<=0 || meta.Length<64 || BitConverter.ToInt32(meta,0)!=FlowMagic ||
               BitConverter.ToInt32(meta,24)!=length)throw new InvalidDataException("新版书籍标识错误。");
            var b=new ReaderBook{Header=head};
            using(var r=new BinaryReader(new MemoryStream(meta))){
                r.BaseStream.Position=64;
                b.Title=r.ReadString();b.Format=r.ReadString();int count=r.ReadInt32();
                if(count<=0 || count>length)throw new InvalidDataException("章节数量无效。");
                for(int i=0;i<count;i++){
                    int start=r.ReadInt32();
                    if(start>=length || (i==0?start!=0:start<=b.Chapters[i-1].Start))
                        throw new InvalidDataException("章节位置异常。");
                    b.Chapters.Add(new Chapter{Start=start,Name=r.ReadString()});
                }
                for(int i=0;i<3;i++){
                    int n=BitConverter.ToInt32(meta,36+12*i);
                    if(n<count || n>length || n>r.BaseStream.Length-r.BaseStream.Position)
                        throw new InvalidDataException("分页数量异常。");
                    int pos=0;var offsets=new int[n];
                    for(int j=0;j<n;j++){
                        offsets[j]=pos;int span=r.ReadByte();
                        if(span==0 || span>192)throw new InvalidDataException("分页数据异常。");
                        pos=checked(pos+span);
                    }
                    if(pos!=length)throw new InvalidDataException("正文长度与分页不符。");
                    b.starts[i]=offsets;
                }
            }
            b.ApplySize(18);return b;
        }
        internal string ReadText(int page,int anchor)
        {
            if(!Flow)return Text(page);
            using(var r=new BinaryReader(File.OpenRead(PathOnPc))){
                r.BaseStream.Position=48+12;
                long data=48+512L*r.ReadUInt32();
                r.BaseStream.Position=48+32+12*((Pixels-18)/2);
                r.BaseStream.Position=48+512L*r.ReadUInt32()+16L*page;
                int start=r.ReadInt32(),n=r.ReadUInt16(),crc=r.ReadUInt16();
                var rows=r.ReadBytes(8);
                if(n<1 || n>192 || start!=Starts[page] || anchor<start || anchor>=start+n)
                    throw new InvalidDataException("页偏移错误。");
                r.BaseStream.Position=data+start*2L;
                var bytes=r.ReadBytes(n*2);
                if(bytes.Length!=n*2 || (ushort)PaperClient.Crc32(bytes)!=crc)throw new InvalidDataException("页数据错误。");
                string text=Encoding.Unicode.GetString(bytes);
                var lines=new List<string>();int at=0;
                foreach(int span in rows){
                    if(at>=n)break;
                    int end=at+span,from=Math.Max(at,anchor-start);
                    if(end>n || span==0)throw new InvalidDataException("行长度异常。");
                    if(end>from)lines.Add(text.Substring(from,end-from).TrimEnd('\n'));
                    at=end;
                }
                if(at!=n)throw new InvalidDataException("页数据不完整。");
                return String.Join("\n",lines);
            }
        }
        internal byte[] Render(int page,int anchor)
        {
            if(!Flow)return PaperRender.SizedBookPage(Text(page),page,Pages,18,Weight);
            string text=ReadText(page,anchor);
            using(var r=new BinaryReader(File.OpenRead(PathOnPc))){
                r.BaseStream.Position=52;int n=r.ReadInt32();
                if(n<=0 || n>10240)throw new InvalidDataException();
                long dict=48+512L*r.ReadUInt32();
                r.BaseStream.Position=48+28+12*((Pixels-18)/2);
                long font=48+512L*r.ReadUInt32();
                r.BaseStream.Position=dict;var chars=Encoding.Unicode.GetString(r.ReadBytes(2*n)).ToCharArray();
                return PaperRender.FlowPage(text,page,Pages,Pixels,Weight,c=>{
                    int index=Array.BinarySearch(chars,c);
                    if(index<0)throw new InvalidDataException();
                    r.BaseStream.Position=font+index*64L;return r.ReadBytes(64);
                });
            }
        }
    }
}
