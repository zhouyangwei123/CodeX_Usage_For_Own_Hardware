using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace CodexToolsHost.Paper
{
    internal sealed partial class VolumeIndexer
    {
        private bool? legacyPresent;
        private sealed class Upgrade
        {
            internal string Path,Local;
            internal bool LocalOnly;
            internal byte[] Original,Bookmarks=new byte[1024];
        }
        private static uint Crc(byte[] data,int start,int length)
        {
            return PaperClient.Crc32(data,start,length);
        }
        private static void Put(byte[] dst,int off,uint value)
        {
            Array.Copy(BitConverter.GetBytes(value),0,dst,off,4);
        }
        private bool AnyLegacyBooks()
        {
            foreach(string p in Directory.EnumerateFiles(books,"*.RBK")){
                if(!Normal(p))continue;
                using(var r=new BinaryReader(File.OpenRead(p)))
                    if(r.BaseStream.Length>=1536 && r.ReadInt32()==ReaderBook.Magic)return true;
            }
            return false;
        }
        private Upgrade FindUpgrade(string file,ReaderBook book,bool indexedBefore)
        {
            if(!legacyPresent.HasValue)legacyPresent=AnyLegacyBooks();
            if(!indexedBefore && !legacyPresent.Value)return null;
            // Match by the exact previous content hash, never by title or filename.
            string temp=Path.Combine(library,"layout-"+Guid.NewGuid().ToString("N"));
            ReaderBook prior=null;
            try{
                prior=ReaderBook.LegacyImport(file,temp);
                var upgrade=new Upgrade{Path=Path.Combine(books,prior.CardFile),Local=Path.Combine(library,prior.Key+".book")};
                if(!File.Exists(upgrade.Path)){
                    // An unchanged original can remain after "remove from TF".
                    // Update its desktop cache without adding it back to the card.
                    if(!indexedBefore)return null;
                    upgrade.LocalOnly=true;return upgrade;
                }
                if(!Normal(upgrade.Path))throw new IOException("原阅读文件不可用。");
                using(var r=new BinaryReader(File.OpenRead(upgrade.Path))){
                    var old=upgrade.Original=r.ReadBytes(1536);
                    if(old.Length!=1536 || r.BaseStream.Length!=1536L+prior.Blocks*4096L ||
                       !prior.Header.SequenceEqual(old.Take(48)) || BitConverter.ToUInt32(old,48)!=Crc(old,0,48))
                        throw new InvalidDataException("旧索引校验失败，已保留原件。");
                    for(int k=0;k<2;k++){
                        int src=(k+1)*512,dst=k*512;
                        uint seq=BitConverter.ToUInt32(old,src+40);
                        int page=BitConverter.ToInt32(old,src+44)-2;
                        if(seq==0 || page<0 || page>=prior.Pages ||
                           !old.Skip(src).Take(40).SequenceEqual(prior.Header.Take(40)) ||
                           BitConverter.ToUInt32(old,src+48)!=Crc(old,src,48))continue;
                        int pos=MapBookmark(prior,page,book);
                        Array.Copy(book.Header,0,upgrade.Bookmarks,dst,40);
                        Put(upgrade.Bookmarks,dst+40,seq);
                        Put(upgrade.Bookmarks,dst+44,(uint)(pos+2));
                        Put(upgrade.Bookmarks,dst+48,Crc(upgrade.Bookmarks,dst,48));
                    }
                }
                return upgrade;
            }finally{
                if(prior!=null && File.Exists(prior.PathOnPc))File.Delete(prior.PathOnPc);
                if(Directory.Exists(temp) && !Directory.EnumerateFileSystemEntries(temp).Any())Directory.Delete(temp);
            }
        }

        // EBK1 inserted soft line breaks and discarded some whitespace. Map the
        // number of non-space characters since the start of the current chapter.
        internal static int MapBookmark(ReaderBook old,int page,ReaderBook book)
        {
            int chapter=old.Chapters.FindLastIndex(c=>c.Page<=page);
            if(chapter<0 || old.Chapters.Count!=book.Chapters.Count ||
               old.Chapters[chapter].Name!=book.Chapters[chapter].Name)
                throw new InvalidDataException("旧章节与原书不匹配，已保留旧索引。");
            int origin=book.Chapters[chapter].Start;
            if(page==old.Chapters[chapter].Page)return origin;
            int count=0;
            using(var r=new BinaryReader(File.OpenRead(old.PathOnPc))){
                var f=r.BaseStream;f.Position=64;long entries=48+512L*r.ReadUInt32();
                f.Position=entries+8L*old.Chapters[chapter].Page;
                long first=48+r.ReadUInt32();f.Position=entries+8L*page;
                long end=48+r.ReadUInt32();f.Position=first;
                while(f.Position<end)if(!Char.IsWhiteSpace((char)r.ReadUInt16()))count++;
            }
            int limit=chapter+1<book.Chapters.Count?book.Chapters[chapter+1].Start:BitConverter.ToInt32(book.Header,44)-2;
            using(var r=new BinaryReader(File.OpenRead(book.PathOnPc))){
                r.BaseStream.Position=60;
                r.BaseStream.Position=48+512L*r.ReadUInt32()+2L*origin;
                for(int p=origin;p<limit;p++){
                    if(Char.IsWhiteSpace((char)r.ReadUInt16()))continue;
                    if(count--==0)return p;
                }
            }
            throw new InvalidDataException("无法定位旧书签，已保留旧索引。");
        }
        private void FinishUpgrade(Upgrade prior,ReaderBook book,string path)
        {
            Check();
            if(!Normal(path))throw new IOException("新书文件异常。");
            using(var r=new BinaryReader(File.OpenRead(path))){
                var h=r.ReadBytes(1536);
                if(h.Length!=1536 || !h.Skip(512).SequenceEqual(prior.Bookmarks) ||
                   BitConverter.ToUInt32(h,48)!=Crc(h,0,48))throw new IOException("书签冲突，已保留两份阅读文件。");
                using(var sha=SHA256.Create())
                    if(!sha.ComputeHash(r.BaseStream).SequenceEqual(book.Digest))
                        throw new IOException("新阅读文件回读失败，已保留旧版。");
            }
            using(var r=new BinaryReader(File.OpenRead(prior.Path)))
                if(!r.ReadBytes(1536).SequenceEqual(prior.Original))throw new IOException("原书签有变化，已保留两份文件。");
            Check();
            string marker=Path.Combine(books,Marker);
            using(var s=new FileStream(marker,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
                var data=new byte[1536];
                if(s.Read(data,0,data.Length)!=data.Length)throw new IOException("无法读取书库标记。");
                int best=0;uint seq=0;
                for(int at=512;at<=1024;at+=512){
                    uint n=BitConverter.ToUInt32(data,at);
                    if(n>seq && BitConverter.ToUInt32(data,at+36)==Crc(data,at,36)){best=at;seq=n;}
                }
                if(best!=0 && prior.Original.Skip(4).Take(32).SequenceEqual(data.Skip(best+4).Take(32))){
                    var next=new byte[512];Put(next,0,checked(seq+1));
                    Array.Copy(book.Digest,0,next,4,32);Put(next,36,Crc(next,0,36));
                    uint size=BitConverter.ToUInt32(data,best+40);
                    if(BitConverter.ToUInt32(data,best+44)!=Crc(data,best,44) || (size!=20 && size!=22))size=18;
                    Put(next,40,size);Put(next,44,Crc(next,0,44));
                    uint weight=BitConverter.ToUInt32(data,best+48);
                    if(BitConverter.ToUInt32(data,best+52)!=Crc(data,best,52) || weight>2)weight=1;
                    Put(next,48,weight);Put(next,52,Crc(next,0,52));
                    long target=1536-best;s.Position=target;s.Write(next,0,512);s.Flush(true);
                    s.Position=target;var verify=new byte[512];
                    if(s.Read(verify,0,512)!=512 || !next.SequenceEqual(verify))throw new IOException("书库标记回读失败。");
                }
            }
            Check();
            // Retain both previous files. A card swap or failed publication must
            // never leave the original marker pointing at a removed title.
            if(File.Exists(prior.Local) && Normal(prior.Local))Archive(prior.Local);
            Archive(prior.Path);
        }
        private static void Archive(string path)
        {
            string backup=path+".v1";
            if(File.Exists(backup))backup=path+"."+Guid.NewGuid().ToString("N")+".v1";
            File.Move(path,backup);
        }
    }
}
