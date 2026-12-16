using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using CodexToolsHost.Protocol;

namespace CodexToolsHost.Paper
{
    internal sealed class ReaderList
    {
        internal List<ReaderBook> Books=new List<ReaderBook>();
        internal int Free,Reserved;
        internal string Message;
        internal bool HasCard,Reading;
        internal ReaderBook Recent {get{return Books.Where(b=>b.Slot>=0).OrderByDescending(b=>b.Sequence).FirstOrDefault();}}
    }
    public sealed partial class PaperSync
    {
        private readonly object _bookGate=new object();
        private volatile bool _bookWriting;
        internal bool BookWriting {get{return _bookWriting;}}
        internal R02DeviceInfo BookDevice {get{return _bridge.PaperIdentity;}}
        internal bool CanReadBooks {
            get {var board=_bridge.PaperIdentity;return !_disposed && board!=null && board.SupportsBooks && _bridge.CanSyncPaper;}
        }
        private string LibraryPath {get{return Path.Combine(Path.GetDirectoryName(_config.ConfigPath),"reader");}}
        internal ReaderBook ImportBook(string path){lock(_bookGate)return ReaderBook.Import(path,LibraryPath);}
        private void VerifyReader(R02DeviceInfo board)
        {
            if(board==null || board!=_bridge.PaperIdentity || !CanReadBooks)throw new IOException("请连接 R0.2 电子书固件 0.15 或更高版本。");
        }
        private byte[] ReadSlot(int i){return _bridge.Paper.CardCommand(0,i);}
        private ReaderBook RemoteCatalog(int slot,byte[] h)
        {
            using(var buf=new MemoryStream()){
                int len=32;
                while(buf.Length<len){
                    byte[] part=_bridge.Paper.CardCommand(8,slot,BitConverter.GetBytes((int)buf.Length));
                    if(part.Length!=125)throw new IOException("目录传输中断。");
                    buf.Write(part,5,120);
                    if(buf.Length==120){
                        len=BitConverter.ToInt32(part,25);
                        if(len<32 || len>250000)throw new InvalidDataException("目录长度异常。");
                    }
                }
                return ReaderBook.Catalog(h,buf.ToArray());
            }
        }
        internal ReaderList Books()
        {
            lock(_bookGate){
                var result=new ReaderList();
                if(_config!=null && Directory.Exists(LibraryPath)){
                    foreach(var path in Directory.GetFiles(LibraryPath,"*.book")){
                        try{result.Books.Add(ReaderBook.Local(path));}
                        catch(Exception){result.Message="本地缓存损坏，请重新导入。";}
                    }
                }
                var board=_bridge.PaperIdentity;
                if(!CanReadBooks){result.Message="电脑书架 · 连接 App 0.15 后可同步";return result;}
                try{
                    for(int i=0;i<8;i++){
                        VerifyReader(board);var state=ReadSlot(i);
                        result.Reading=state[5]!=0;
                        if(state[4]==6){result.Free++;continue;}
                        if(BitConverter.ToInt32(state,6)!=ReaderBook.Magic){result.Reserved++;continue;}
                        var h=state.Skip(6).Take(48).ToArray();
                        var b=result.Books.FirstOrDefault(x=>x.Header.SequenceEqual(h));
                        if(b==null){b=RemoteCatalog(i,h);result.Books.Add(b);}
                        b.SetState(i,state);
                    }
                    result.HasCard=true;
                    RequestInkStatus();
                }catch(IOException e){result.Message=e.Message;}
                catch(TimeoutException e){result.Message=e.Message;}
                return result;
            }
        }
        internal int CurrentPage(ReaderBook book)
        {
            lock(_bookGate){
                if(!CanReadBooks || book.Slot<0)return book.Page;
                var state=ReadSlot(book.Slot);
                book.SetState(book.Slot,state);return book.Page;
            }
        }
        private void WaitDisplay(R02DeviceInfo board,bool? reading)
        {
            var sw=Stopwatch.StartNew();
            do{
                VerifyReader(board);RequestInkStatus();Thread.Sleep(110);
                var status=CurrentInk;
                if(status!=null && !status.Busy && (!reading.HasValue||status.Playing==reading)){
                    if(status.Fault && reading==true)throw new IOException("屏幕刷新失败，请重试。");
                    return;
                }
            }while(sw.ElapsedMilliseconds<12500);
            throw new IOException("屏幕未完成切换，请刷新书架。");
        }
        internal void CloseBook(){
            var board=_bridge.PaperIdentity;
            WaitDisplay(board,null);
            if(PlayingInk){
                if(!SetInkMode(false))throw new IOException("设备正忙，请重试。");
                WaitDisplay(board,false);
            }
        }
        internal void ReadBook(ReaderBook book,int page,Action<int> progress)
        {
            lock(_bookGate){
                _bookWriting=true;
                try{
                    var board=_bridge.PaperIdentity;VerifyReader(board);
                    int slot=-1,free=-1;byte[] state=null;uint volume=0;
                    for(int i=0;i<8;i++){
                        VerifyReader(board);var item=ReadSlot(i);
                        if(i==0)volume=BitConverter.ToUInt32(item,62);
                        else if(volume!=BitConverter.ToUInt32(item,62))throw new IOException("TF 卡已更换。");
                        if(item[4]==6 && free<0)free=i;
                        if(book.Header.SequenceEqual(item.Skip(6).Take(48))){state=item;slot=i;break;}
                    }
                    if(slot<0){
                        if(book.Data==null)throw new IOException("找不到卡上原书，请重新选择。");
                        if(free<0)throw new IOException("TF 书位已满，请先移出一本电子书。");
                        CloseBook();
                        slot=free;
                        if(BitConverter.ToUInt32(ReadSlot(slot),62)!=volume)throw new IOException("TF 卡已更换。");
                        _bridge.Paper.UploadBook(slot,book,()=>VerifyReader(board),progress);
                    }
                    WaitDisplay(board,null);
                    state=ReadSlot(slot);book.SetState(slot,state);
                    if(page<0)page=book.Page;
                    if(page>=book.Pages)throw new IOException("选定页码不在本书中。");
                    var payload=book.Header.Take(40).Concat(BitConverter.GetBytes(book.Sequence)).Concat(BitConverter.GetBytes(page+2)).ToArray();
                    _bridge.Paper.CardCommand(6,slot,payload);
                    WaitDisplay(board,true);
                    book.SetState(slot,ReadSlot(slot));
                    if(book.Page!=page)throw new IOException("页码已变化，请刷新。");
                }finally{_bookWriting=false;}
            }
        }
        internal void RemoveBook(ReaderBook book)
        {
            lock(_bookGate){
                var board=_bridge.PaperIdentity;VerifyReader(board);
                if(PlayingInk)throw new IOException("请先退出阅读。");
                byte[] before=ReadSlot(book.Slot);
                if(!book.Header.SequenceEqual(before.Skip(6).Take(48)) || book.Sequence!=BitConverter.ToUInt32(before,54))
                    throw new IOException("书架已变化，请重新选择。");
                var payload=book.Header.Take(40).Concat(BitConverter.GetBytes(book.Sequence)).Concat(BitConverter.GetBytes(0x544C4544)).ToArray();
                _bridge.Paper.CardCommand(7,book.Slot,payload);
                if(ReadSlot(book.Slot)[4]!=6)throw new IOException("请刷新书架核对。");
            }
        }
    }
}
