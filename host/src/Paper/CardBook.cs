using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace CodexToolsHost.Paper
{
    // Compile the complete finite A/B graph on Windows. No Ink JSON or host file path goes onto the device.
    internal sealed partial class AdventureBook
    {
        private bool compiling;
        internal string SavePath { get { return save; } }
        internal string Key { get { return Path.GetFileNameWithoutExtension(save); } }
        private Bookmark Snapshot()
        {
            return new Bookmark {Ink=(string)Call(Get(story,"state"),"ToJson"), Text=text, Page=page,
                Choice=choice, ChoicePart=choicePart};
        }
        internal string Mark { get { return Json.Serialize(Snapshot()); } }
        internal static string Identity(string mark)
        {
            var v=Json.Deserialize<Bookmark>(mark);
            // Ink assigns a different seed on every new run, even for deterministic stories.
            v.Ink=Regex.Replace(v.Ink,"\"storySeed\":-?[0-9]+","\"storySeed\":0");
            using(var h=SHA256.Create())return Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(Json.Serialize(v))));
        }
        private void LoadMark(string mark)
        {
            var v=Json.Deserialize<Bookmark>(mark);
            Call(Get(story,"state"),"LoadJson",v.Ink);
            text=v.Text;page=v.Page;choice=v.Choice;choicePart=v.ChoicePart;
            Layout();
        }
        internal void AcceptMark(string mark)
        {
            LoadMark(mark);
            Save();
            if(SaveFailed)throw new IOException("电脑存档未写入。");
        }
        internal CardBook Compile()
        {
            var fork=(AdventureBook)MemberwiseClone();
            fork.compiling=true;fork.Restart();
            var pack=new CardBook();
            pack.AddPage(PaperRender.StoryPage("TF 书架",new[]{"《"+PaperRender.FitTitle(Title)+"》","","自动保存进度","长按五秒退出"},"下一本","打开",1,0,false));
            pack.AddPage(PaperRender.StoryPage("TF 书架",new[]{"《失物邮局》","","板载短篇","长按五秒退出"},"下一本","打开",2,0,false));
            var seen=new Dictionary<string,int>();
            Func<int> add=delegate{
                string mark=fork.Mark,id=Identity(mark);
                int found;
                if(seen.TryGetValue(id,out found))return found;
                if(seen.Count>=8190 || mark.Length>262144 || pack.DocBytes>32*1024*1024)
                    throw new InvalidDataException("分支或存档超出离线容量。");
                int node=pack.AddPage(fork.Pixels);
                seen[id]=node;pack.Marks.Add(mark);pack.DocBytes+=mark.Length;
                return node;
            };
            add();
            var watch=System.Diagnostics.Stopwatch.StartNew();
            for(int i=2;i<pack.Marks.Count+2;i++)
            {
                if(watch.Elapsed.TotalSeconds>90)throw new InvalidDataException("分支过多或含循环。");
                for(int key=0;key<2;key++){
                    fork.LoadMark(pack.Marks[i-2]);
                    bool last=fork.End && fork.Page==fork.Count-1;
                    int dest=last?(key==0?2:65535):fork.Press(key)?add():65535;
                    pack.Link(i,key,dest);
                }
            }
            pack.Finish(Key);
            return pack;
        }
    }
    public static partial class PaperRender
    {
        internal static string FitTitle(string s){return Fit(s,146);}
    }
    internal sealed class CardBook
    {
        // Sectors 0..2 of each slot hold header and two alternating saves.
        // An entry contains A, B and sector offset to a shared 10-sector image.
        private readonly List<int[]> rows=new List<int[]>();
        private readonly Dictionary<string,int> distinct=new Dictionary<string,int>();
        private readonly List<byte[]> images=new List<byte[]>();
        internal readonly List<string> Marks=new List<string>();
        internal int DocBytes;
        internal byte[] Header,Data;
        internal int AddPage(byte[] pixels)
        {
            string key=Convert.ToBase64String(pixels);
            int index;
            if(!distinct.TryGetValue(key,out index)){
                if(images.Count>=810)throw new InvalidDataException("离线画面超过 810 张。");
                distinct[key]=index=images.Count;
                images.Add(pixels);
            }
            rows.Add(new[]{0,0,index});return rows.Count-1;
        }
        internal void Link(int row,int input,int dest){rows[row][input]=dest;}
        internal static uint Hash(byte[] data)
        {
            var chunk=new byte[4096];uint hash=0;
            for(int i=0;i<data.Length;i+=4096){
                Buffer.BlockCopy(data,i,chunk,0,4096);
                hash=((hash<<1)|(hash>>31))^PaperClient.Crc32(chunk);
            }
            return hash;
        }
        internal void Finish(string key)
        {
            int table=(rows.Count+63)/64,blocks=(table+images.Count*10+7)/8;
            if(blocks>1023)throw new InvalidDataException("剧本超过每部 4 MiB 的离线容量。");
            Data=new byte[blocks*4096];
            using(var writer=new BinaryWriter(new MemoryStream(Data))){
                foreach(var row in rows){
                    writer.Write((ushort)row[0]);writer.Write((ushort)row[1]);writer.Write(table+10*row[2]);
                }
                for(int i=0;i<images.Count;i++){
                    writer.BaseStream.Position=(table+i*10)*512;
                    writer.Write(images[i]);writer.Write(PaperClient.Crc32(images[i]));
                }
            }
            Header=new byte[48];
            using(var w=new BinaryWriter(new MemoryStream(Header))){
                w.Write(0x334b4e49);
                for(int i=0;i<64;i+=2)w.Write(Convert.ToByte(key.Substring(i,2),16));
                w.Write(Hash(Data));w.Write(blocks);w.Write(rows.Count);
            }
            distinct.Clear();images.Clear();rows.Clear();
        }
        internal static CardBook Cached(AdventureBook book)
        {
            string file=book.SavePath+".pack13";
            if(File.Exists(file)){
                try{
                    using(var r=new BinaryReader(new GZipStream(File.OpenRead(file),CompressionMode.Decompress))){
                        var pack=new CardBook();
                        if(r.ReadString()!=book.Title)throw new InvalidDataException();
                        pack.Header=r.ReadBytes(48);
                        int count=BitConverter.ToInt32(pack.Header,44)-2;
                        int blocks=BitConverter.ToInt32(pack.Header,40);
                        if(blocks<1||blocks>1023||count<1||count>8190||
                            !String.Equals(BitConverter.ToString(pack.Header,4,32).Replace("-",""),book.Key))throw new InvalidDataException();
                        pack.Data=r.ReadBytes(blocks*4096);
                        if(pack.Data.Length!=blocks*4096 || CardBook.Hash(pack.Data)!=BitConverter.ToUInt32(pack.Header,36))
                            throw new InvalidDataException();
                        for(int i=0;i<count;i++)pack.Marks.Add(r.ReadString());
                        return pack;
                    }
                }catch(IOException){}catch(InvalidDataException){}catch(ArgumentException){}
            }
            var compiled=book.Compile();
            string temp=file+".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            using(var w=new BinaryWriter(new GZipStream(File.Create(temp),CompressionMode.Compress))){
                w.Write(book.Title);w.Write(compiled.Header);w.Write(compiled.Data);
                foreach(var mark in compiled.Marks)w.Write(mark);
            }
            if(File.Exists(file))File.Replace(temp,file,null);else File.Move(temp,file);
            return compiled;
        }
        internal int Find(string mark)
        {
            string id=AdventureBook.Identity(mark);
            for(int i=0;i<Marks.Count;i++)if(AdventureBook.Identity(Marks[i])==id)return i+2;
            throw new InvalidDataException("现有进度与离线分支不一致，已保留双方存档。");
        }
    }
}
