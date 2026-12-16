using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Security.Cryptography;
using System.Text;

namespace CodexToolsHost.Paper
{
    // Windows owns the filesystem only while MSC is active. All source files
    // are read-only. Publish a fully written RBK by a same-directory rename.
    internal sealed partial class VolumeIndexer
    {
        internal const string Folder="R02BOOKS";
        internal const string Marker="READER.ID";
        private readonly string library;
        private readonly Action<string> notify;
        private readonly Dictionary<string,string> pending=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string,string> known=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        private string mounted,root,books,id,record;
        private readonly Dictionary<string,string> skipped=new Dictionary<string,string>();
        private bool migrated;
        private int imported;
        internal string Root {get{return root;}}
        internal bool Waiting {get;private set;}
        internal long Space {get;private set;}
        internal int Count {get{return imported;}}
        internal string Error {get;private set;}
        internal VolumeIndexer(string local,Action<string> status){library=local;notify=status;}
        private static bool Normal(string name)
        {
            return (File.GetAttributes(name)&(FileAttributes.ReparsePoint|FileAttributes.System|FileAttributes.Hidden))==0;
        }
        private static string Identity(string name)
        {
            if(!File.Exists(name)||!Normal(name))return null;
            using(var f=File.OpenRead(name))using(var r=new BinaryReader(f)){
                if(f.Length!=1536 || Encoding.ASCII.GetString(r.ReadBytes(8))!="R02LIB16")return null;
                return BitConverter.ToString(r.ReadBytes(16)).Replace("-","");
            }
        }
        private static byte[] Pad(byte[] data)
        {
            var sector=new byte[512];Array.Copy(data,sector,data.Length);return sector;
        }
        private void Check()
        {
            if(id==null || id!=Identity(Path.Combine(books,Marker)))throw new IOException("TF 卡已断开或更换。");
        }
        private static bool Legacy(string drive)
        {
            string path=Path.Combine(drive,"R02INK.BIN");
            if(!File.Exists(path)||!Normal(path))return false;
            using(var r=new BinaryReader(File.OpenRead(path)))
                return r.BaseStream.Length==33554432 && Encoding.ASCII.GetString(r.ReadBytes(8))=="R02INK13";
        }
        internal static bool Marked(string drive)
        {
            string dir=Path.Combine(drive,Folder);
            return (Directory.Exists(dir)&&Normal(dir)&&Identity(Path.Combine(dir,Marker))!=null) || Legacy(drive);
        }
        internal static string FindBoardDrive()
        {
            using(var disks=new ManagementObjectSearcher("SELECT * FROM Win32_DiskDrive WHERE InterfaceType='USB'"))
            using(var list=disks.Get())
            foreach(ManagementObject disk in list){
                string pnp=Convert.ToString(disk["PNPDeviceID"]);
                if(!pnp.StartsWith(@"USBSTOR\DISK&VEN_CODEX&PROD_TF_CARD_READER",StringComparison.OrdinalIgnoreCase))continue;
                using(var parts=disk.GetRelated("Win32_DiskPartition"))
                foreach(ManagementObject part in parts){
                    if(Convert.ToInt32(part["Index"])!=0)continue;
                    using(var volumes=part.GetRelated("Win32_LogicalDisk"))
                    foreach(ManagementObject vol in volumes){
                        string fs=Convert.ToString(vol["FileSystem"]).ToUpperInvariant();
                        if(fs!="FAT32" && fs!="FAT" && fs!="EXFAT")continue;
                        return Convert.ToString(vol["DeviceID"])+@"\";
                    }
                }
            }
            return null;
        }
        internal static string Discover()
        {
            // Skip ordinary fixed disks and unmarked removable media.
            foreach(var d in DriveInfo.GetDrives()){
                try{if(d.DriveType==DriveType.Removable && d.IsReady && Marked(d.Name))return d.Name;}
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
            return null;
        }
        private static void Publish(string path,Action<FileStream> fill)
        {
            string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072)){
                    fill(f);f.Flush(true);
                }
                File.Move(tmp,path);
            }catch{
                // Only the GUID-named scratch file created by this call is eligible for cleanup.
                try{if(File.Exists(tmp))File.Delete(tmp);}catch(IOException){}catch(UnauthorizedAccessException){}
                throw;
            }
        }
        private void Attach(string drive)
        {
            root=drive;books=Path.Combine(drive,Folder);
            Directory.CreateDirectory(books);
            if(!Normal(books))throw new IOException("书库目录异常。");
            string marker=Path.Combine(books,Marker);
            if(!File.Exists(marker)){
                Publish(marker,f=>{
                    byte[] data=Pad(Encoding.ASCII.GetBytes("R02LIB16").Concat(Guid.NewGuid().ToByteArray()).ToArray());
                    f.Write(data,0,512);f.Write(new byte[1024],0,1024);
                });
            }
            id=Identity(marker);Check();
            string originals=Path.Combine(root,"Books");
            Directory.CreateDirectory(originals);
            if(!Normal(originals))throw new IOException("Books 文件夹不可用。");
            Directory.CreateDirectory(library);
            record=Path.Combine(library,"sources-"+id+".lst");
            known.Clear();pending.Clear();skipped.Clear();imported=0;migrated=false;legacyPresent=null;
            if(File.Exists(record)){
                foreach(string row in File.ReadAllLines(record)){
                    var fields=row.Split('|');
                    if(fields.Length==2)known[fields[0]]=fields[1];
                }
            }
            mounted=drive;
        }
        private void Commit()
        {
            string tmp=record+".new";
            File.WriteAllLines(tmp,known.Select(k=>k.Key+"|"+k.Value).ToArray());
            if(File.Exists(record))File.Replace(tmp,record,null);else File.Move(tmp,record);
        }
        private void Migrate()
        {
            if(!Legacy(root)||known.ContainsKey("migration15"))return;
            notify("正在迁移原有书籍和书签…");
            using(var f=File.OpenRead(Path.Combine(root,"R02INK.BIN")))
            using(var reader=new BinaryReader(f)){
                uint max=0;byte[] recent=null;
                // This geometry applies exclusively to the old 0.15 file.
                for(int slot=0;slot<8;slot++){
                    f.Position=(1L+8190L*slot)*512;
                    byte[] header=reader.ReadBytes(1536);
                    if(BitConverter.ToInt32(header,0)!=ReaderBook.Magic)continue;
                    int blocks=BitConverter.ToInt32(header,40);
                    if(blocks<1 || blocks>1023 || BitConverter.ToUInt32(header,48)!=PaperClient.Crc32(header.Take(48).ToArray()))
                        throw new InvalidDataException("旧书库目录校验失败，已保留原文件。");
                    byte[] data=reader.ReadBytes(blocks*4096);
                    using(var sha=SHA256.Create())if(!sha.ComputeHash(data).SequenceEqual(header.Skip(4).Take(32)))
                        throw new InvalidDataException("旧书正文校验失败，已保留原文件。");
                    string key=BitConverter.ToString(header,4,32).Replace("-","");
                    string dest=Path.Combine(books,key.Substring(0,24)+".RBK");
                    if(!File.Exists(dest)){
                        Check();Publish(dest,o=>{o.Write(header,0,1536);o.Write(data,0,data.Length);});
                    }
                    string local=Path.Combine(library,key+".book");
                    if(!File.Exists(local))Publish(local,o=>{o.Write(header,0,48);o.Write(data,0,data.Length);});
                    for(int k=1;k<=2;k++){
                        var saved=header.Skip(k*512).Take(52).ToArray();uint seq=BitConverter.ToUInt32(saved,40);
                        if(seq>max && header.Take(40).SequenceEqual(saved.Take(40)) &&
                           BitConverter.ToUInt32(saved,48)==PaperClient.Crc32(saved.Take(48).ToArray())){
                            max=seq;recent=header.Skip(4).Take(32).ToArray();
                        }
                    }
                }
                if(recent!=null){
                    Check();
                    using(var state=File.Open(Path.Combine(books,Marker),FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
                        byte[] data=new byte[1024];state.Position=512;
                        if(state.Read(data,0,1024)==1024 && data.All(v=>v==0)){
                            data[0]=1;Array.Copy(recent,0,data,4,32);
                            Array.Copy(BitConverter.GetBytes(PaperClient.Crc32(data.Take(36).ToArray())),0,data,36,4);
                            state.Position=1024;state.Write(data,0,512);state.Flush(true);
                        }
                    }
                }
            }
            known["migration15"]="ok";Commit();
        }
        private static readonly HashSet<string> Ignore=new HashSet<string>(new[]{
            "cmdline.txt","config.txt","issue.txt","license.txt","readme.txt","usercfg.txt",
            "syscfg.txt","recovery.cmdline","bootcode.txt","changelog.txt"
        },StringComparer.OrdinalIgnoreCase);
        private IEnumerable<FileInfo> Sources(string dir)
        {
            foreach(string name in Directory.EnumerateFiles(dir)){
                var f=new FileInfo(name);string ext=f.Extension.ToLowerInvariant();
                if(ext!=".txt" && ext!=".epub" && ext!=".mobi")continue;
                if(f.Name.StartsWith(".") || !Normal(name) || (dir==root && Ignore.Contains(f.Name)))continue;
                yield return f;
            }
            foreach(string path in Directory.EnumerateDirectories(dir)){
                string name=Path.GetFileName(path);
                if(name.StartsWith(".") || name.StartsWith("$") || name.Equals(Folder,StringComparison.OrdinalIgnoreCase)
                    || name.Equals("System Volume Information",StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("overlays",StringComparison.OrdinalIgnoreCase)||!Normal(path))continue;
                foreach(var file in Sources(path))yield return file;
            }
        }
        private void Index(FileInfo f,string token,string signature)
        {
            ReaderBook book;
            Upgrade upgrade;
            using(var source=new FileStream(f.FullName,FileMode.Open,FileAccess.Read,FileShare.Read)){
                if(!source.CanRead || source.Length!=f.Length)throw new IOException("文件还在写入。");
                notify("正在生成索引 · "+f.Name);
                book=ReaderBook.Import(f.FullName,library);
                string previous;
                bool indexed=known.TryGetValue(token,out previous) && signature=="flow1-"+previous;
                upgrade=FindUpgrade(f.FullName,book,indexed);
            }
            f.Refresh();
            if(!f.Exists || signature!=Stamp(f))throw new IOException("正在等待文件复制完成。");
            Check();
            string dest=Path.Combine(books,book.CardFile);
            if(upgrade!=null && upgrade.LocalOnly){
                if(File.Exists(upgrade.Local) && Normal(upgrade.Local))Archive(upgrade.Local);
                known[token]=signature;Commit();return;
            }
            if(!File.Exists(dest)){
                if(new DriveInfo(root).AvailableFreeSpace<book.Blocks*4096L+65536)
                    throw new IOException("此分区空间不足，请换卡或释放空间。");
                using(var input=File.OpenRead(book.PathOnPc)){
                    input.Position=48;
                    Publish(dest,output=>{
                        byte[] h=Pad(book.Header);
                        Array.Copy(BitConverter.GetBytes(PaperClient.Crc32(book.Header)),0,h,48,4);
                        output.Write(h,0,512);
                        var bookmarks=upgrade==null?new byte[1024]:upgrade.Bookmarks;
                        output.Write(bookmarks,0,bookmarks.Length);
                        byte[] buf=new byte[262144];int n;
                        while((n=input.Read(buf,0,buf.Length))>0){
                            output.Write(buf,0,n);
                            notify("写入索引 "+(100L*input.Position/input.Length)+"% · "+f.Name);
                        }
                    });
                }
            }
            using(var r=new BinaryReader(File.OpenRead(dest))){
                if(r.BaseStream.Length!=1536+book.Blocks*4096L || !r.ReadBytes(48).SequenceEqual(book.Header))
                    throw new IOException("卡上已有同名的异常索引，未覆盖。");
            }
            if(upgrade!=null)FinishUpgrade(upgrade,book,dest);
            known[token]=signature;Commit();imported++;
        }
        private static string Stamp(FileInfo f){return "flow1-"+f.Length+"-"+f.LastWriteTimeUtc.Ticks;}
        internal void Scan(string drive,bool force=false)
        {
            if(drive==null){mounted=null;root=null;id=null;Waiting=false;return;}
            if(mounted!=drive || id!=Identity(Path.Combine(books,Marker)))Attach(drive);
            if(!migrated){Migrate();migrated=true;}
            var missing=new HashSet<string>(pending.Keys.Concat(known.Keys).Concat(skipped.Keys),StringComparer.OrdinalIgnoreCase);
            missing.Remove("migration15");
            Error=null;Waiting=false;
            foreach(var f in Sources(root)){
                if(f.Length==0)continue;
                string token;
                using(var sha=SHA256.Create())token=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(f.FullName.Substring(root.Length).ToUpperInvariant()))).Replace("-","");
                string stamp=Stamp(f),old;
                missing.Remove(token);
                if(known.TryGetValue(token,out old) && old==stamp)continue;
                if(skipped.TryGetValue(token,out old) && old==stamp){Error=f.Name+" · 未能建立索引，请检查文件";continue;}
                if(!force && (!pending.TryGetValue(token,out old) || old!=stamp)){
                    pending[token]=stamp;Waiting=true;continue;
                }
                try{Index(f,token,stamp);pending.Remove(token);}
                catch(Exception ex){
                    if(!Directory.Exists(books))throw;
                    Error=f.Name+" · "+(ex is IOException || ex is InvalidDataException?ex.Message:"无法识别此书");
                    if(!(ex is IOException)){pending.Remove(token);skipped[token]=stamp;}
                }
            }
            bool changed=false;
            foreach(string k in missing){pending.Remove(k);skipped.Remove(k);changed|=known.Remove(k);}
            if(changed)Commit();
            Space=new DriveInfo(root).AvailableFreeSpace;
        }
    }
}
