using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace CodexToolsHost.Paper
{
    // The board exchanges only pack IDs, revision numbers and node IDs.
    // Decode progress exclusively against the matching, locally compiled Ink states.
    internal sealed class CardLibrary
    {
        private readonly string folder;
        private bool postponed;
        internal string Conflict, ConflictTitle;
        private readonly PaperClient client;
        private readonly Action check;
        private readonly Func<bool> reading;
        internal CardLibrary(string path,PaperClient link,Action current,Func<bool> hasBook)
        { folder=path;client=link;check=current;reading=hasBook; }
        private byte[] Query(int slot)
        {
            check();
            return client.CardCommand(0,slot);
        }
        internal static readonly object Gate=new object();
        private void Merge(int slot,byte[] state,CardBook pack,AdventureBook title,int policy,DateTime savedAt)
        {
            if(!pack.Header.SequenceEqual(state.Skip(6).Take(48)))throw new InvalidDataException("剧本版本与卡上不一致");
            int node=BitConverter.ToInt32(state,58);
            if(node<2 || node-2>=pack.Marks.Count)throw new InvalidDataException("无法识别卡上存档");
            string path=title.SavePath;
            int pc=File.Exists(path)?pack.Find(title.Mark):2;
            uint revision=BitConverter.ToUInt32(state,54);
            string stamp=path+"."+BitConverter.ToUInt32(state,62).ToString("X8")+".sync";
            uint oldRevision=0;int oldNode=2;
            if(File.Exists(stamp)){
                string[] saved=File.ReadAllLines(stamp);
                if(saved.Length!=2 || !uint.TryParse(saved[0],out oldRevision)||!int.TryParse(saved[1],out oldNode))
                    throw new InvalidDataException("上次同步记录不完整");
            }
            if(pc!=node){
                bool cardChanged=revision!=oldRevision;
                bool pcChanged=pc!=oldNode && File.Exists(path);
                if(policy==0 && pcChanged && cardChanged){
                    if(Conflict==null){Conflict=title.Key;ConflictTitle=title.Title;}
                    throw new InvalidDataException("两端进度不同，请在 TF 书架选择保留哪边");
                }
                if(policy==1 || (policy==0 && !cardChanged && pcChanged)){
                    if(state[5]!=0){postponed=true;return;}
                    check();
                    var update=pack.Header.Take(40).Concat(BitConverter.GetBytes(revision)).Concat(BitConverter.GetBytes(pc)).ToArray();
                    if(cardChanged)File.WriteAllText(path+".tf-"+revision+".bak",pack.Marks[node-2]);
                    client.CardCommand(4,slot,update);
                    state=Query(slot);
                    if(!pack.Header.SequenceEqual(state.Skip(6).Take(48))||BitConverter.ToInt32(state,58)!=pc)
                        throw new IOException("TF 进度回读不一致");
                    node=pc;revision=BitConverter.ToUInt32(state,54);
                }else{
                    // Re-read before applying a change to exclude removal or a concurrent button press.
                    var again=Query(slot);
                    if(!again.Skip(4).SequenceEqual(state.Skip(4)))throw new IOException("TF 进度已变化，等待下一次同步");
                    lock(Gate){
                        if(reading())throw new IOException("合上电脑剧本后同步");
                        check();
                        if(File.GetLastWriteTimeUtc(path)!=savedAt)throw new IOException("电脑进度已变化，稍后同步");
                        title.AcceptMark(pack.Marks[node-2]);
                    }
                }
            }
            string text=revision.ToString()+"\n"+node;
            if(!File.Exists(stamp)||File.ReadAllText(stamp)!=text){
                File.WriteAllText(stamp+".new",text);
                if(File.Exists(stamp))File.Replace(stamp+".new",stamp,null);else File.Move(stamp+".new",stamp);
            }
        }
        // policy 0=automatic three-way merge, 1=prefer PC, 2=prefer card for a single conflict.
        internal string Run(int policy=0,string choice=null)
        {
            var slots=new byte[8][];
            for(int i=0;i<8;i++){
                slots[i]=Query(i);
                if(i>0 && !slots[0].Skip(62).SequenceEqual(slots[i].Skip(62)))throw new IOException("TF 卡已更换");
            }
            Directory.CreateDirectory(folder);
            int count=0;
            var seen=new HashSet<string>();
            string warning=null;
            foreach(string file in new string[]{null}.Concat(Directory.GetFiles(folder,"*.json").OrderBy(f=>f,StringComparer.OrdinalIgnoreCase)))
            {
                check();
                try{
                    var title=new AdventureBook(folder,file);
                    DateTime savedAt=File.GetLastWriteTimeUtc(title.SavePath);
                    if(!seen.Add(title.Key))continue;
                    int slot=Array.FindIndex(slots,s=>s[4]==0 && BitConverter.ToString(s,10,32).Replace("-","")==title.Key);
                    if(slot<0 && slots[0][5]!=0){postponed=true;continue;}
                    var pack=CardBook.Cached(title);
                    if(slot<0){
                        slot=Array.FindIndex(slots,s=>s[4]==6);
                        if(slot<0)throw new InvalidDataException("TF 书架已满");
                        client.UploadBook(slot,pack,check);
                        slots[slot]=Query(slot);
                    }
                    if(!reading() && File.GetLastWriteTimeUtc(title.SavePath)==savedAt)
                        Merge(slot,slots[slot],pack,title,choice==title.Key?policy:0,savedAt);
                    else postponed=true;
                    count++;
                }catch(InvalidDataException e){
                    string title=file==null?"末班电台":Path.GetFileNameWithoutExtension(file);
                    if(warning==null)warning=title+" · "+e.Message;
                }catch(System.Reflection.TargetInvocationException){
                    if(warning==null)warning="此剧本不能离线运行";
                }
            }
            return warning??("TF 已同步 "+count+" 部"+(postponed?" · 退出阅读后继续同步":" · 存档一致"));
        }
    }
}
