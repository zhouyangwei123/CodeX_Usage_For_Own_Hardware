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
        internal int CardCount, TextSize=18, Weight=1;
        internal uint Volume;
        internal bool CanResize, CanSetWeight;
        internal string Message;
        internal bool HasCard,Reading;
        internal ReaderBook Recent {get{return Books.Where(b=>b.Slot>=0).OrderByDescending(b=>b.IsCurrent).ThenByDescending(b=>b.Sequence).FirstOrDefault();}}
    }
    public sealed partial class PaperSync
    {
        private readonly object _bookGate=new object();
        private volatile bool _bookWriting;
        internal bool BookWriting {get{return _bookWriting;}}
        internal R02DeviceInfo BookDevice {get{return _bridge.PaperIdentity;}}
        internal bool CanReadBooks {
            get {var board=_bridge.PaperIdentity;return !_disposed && board!=null && board.SupportsFileBooks && _bridge.CanSyncPaper;}
        }
        private string LibraryPath {get{return Path.Combine(Path.GetDirectoryName(_config.ConfigPath),"reader");}}
        internal ReaderBook ImportBook(string path){lock(_bookGate)return ReaderBook.Import(path,LibraryPath);}
        private void VerifyReader(R02DeviceInfo board)
        {
            if(board==null || board!=_bridge.PaperIdentity || !CanReadBooks)throw new IOException("请连接 R0.2 电子书固件 0.16 或更高版本。");
        }
        private byte[] ReadState(ReaderBook book){return _bridge.Paper.CardCommand(0,0,book.Digest);}
        private ReaderBook RemoteCatalog(int slot,byte[] h)
        {
            using(var buf=new MemoryStream()){
                int len=32;
                while(buf.Length<len){
                    byte[] part=_bridge.Paper.CardCommand(8,0,h.Skip(4).Take(32).Concat(BitConverter.GetBytes((int)buf.Length)).ToArray());
                    if(part.Length!=125)throw new IOException("目录传输中断。");
                    buf.Write(part,5,120);
                    if(buf.Length==120){
                        len=BitConverter.ToInt32(part,25);
                        if(len<32 || len>33554432)throw new InvalidDataException("目录长度异常。");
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
                if(!CanReadBooks){result.Message="电脑书架 · 连接 App 0.16 后可同步";return result;}
                try{
                    var all=result.Books.ToDictionary(x=>x.Key);
                    var seen=new HashSet<string>();
                    while(true){
                        VerifyReader(board);
                        var state=_bridge.Paper.CardCommand(9,0,new byte[]{(byte)(result.CardCount==0?1:0)});
                        uint volume=BitConverter.ToUInt32(state,62);
                        if(result.CardCount>0 && result.Volume!=volume)throw new IOException("TF 卡已更换，请刷新书架。");
                        result.Volume=volume;
                        result.CanResize=board.SupportsBookFlow;
                        result.CanSetWeight=board.SupportsBookWeight;
                        result.Weight=result.CanSetWeight?Math.Min(2,(state[5]>>4)&3):0;
                        result.TextSize=result.CanResize?ReaderBook.SizeFrom(state):18;
                        result.Reading=(state[5]&1)!=0;
                        if(state[4]==6)break;
                        var h=state.Skip(6).Take(48).ToArray();
                        string key=BitConverter.ToString(h,4,32).Replace("-","");
                        if(!seen.Add(key))throw new IOException("书库已变化，请刷新。");
                        ReaderBook b;
                        if(!all.TryGetValue(key,out b)){
                            b=RemoteCatalog(0,h);result.Books.Add(b);
                        }
                        b.SetState(result.CardCount++,state);
                    }
                    foreach(var item in result.Books){item.ApplySize(result.TextSize);item.Weight=result.Weight;}
                    result.HasCard=true;
                    RequestInkStatus();
                }catch(IOException e){result.Message=e.Message;}
                catch(TimeoutException e){result.Message=e.Message;}
                return result;
            }
        }
        internal void SetBookStyle(uint volume,int pixels,int weight)
        {
            if(weight<0 || weight>2)throw new ArgumentOutOfRangeException("weight");
            if(pixels!=18 && pixels!=20 && pixels!=22)throw new ArgumentOutOfRangeException("pixels");
            lock(_bookGate){
                var board=_bridge.PaperIdentity;
                VerifyReader(board);
                if(!board.SupportsBookFlow)throw new IOException("请将设备固件更新至 0.21 或更高版本。");
                WaitDisplay(board,null);
                var before=CurrentInk;
                // 0.21 accepts just size. The optional sixth byte atomically sets weight.
                if(!board.SupportsBookWeight && weight!=0)throw new IOException("调整字重需要固件 0.22 或更高版本。");
                byte[] data=new byte[board.SupportsBookWeight?6:5];
                Array.Copy(BitConverter.GetBytes(volume),data,4);
                data[4]=(byte)pixels;
                if(board.SupportsBookWeight)data[5]=(byte)weight;
                VerifyReader(board);
                var reply=_bridge.Paper.CardCommand(10,0,data);
                if(reply.Length!=data.Length+2 || reply[5]!=pixels || (board.SupportsBookWeight && reply[7]!=weight))
                    throw new IOException("字体设置未确认，请刷新书架。");
                if(reply[6]!=0 && before!=null && before.Playing)
                    WaitDisplay(board,true,before.Revision);
            }
        }
        internal int CurrentPage(ReaderBook book)
        {
            lock(_bookGate){
                if(!CanReadBooks || book.Slot<0)return book.Page;
                var state=ReadState(book);
                book.SetState(book.Slot,state);return book.Page;
            }
        }
        private void WaitDisplay(R02DeviceInfo board,bool? reading,int previousRevision=-1)
        {
            var sw=Stopwatch.StartNew();
            do{
                VerifyReader(board);RequestInkStatus();Thread.Sleep(110);
                var status=CurrentInk;
                if(status!=null && status.Revision!=previousRevision && !status.Busy &&
                    (!reading.HasValue||status.Playing==reading)){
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
                    if(book.Flow && !board.SupportsBookFlow)throw new IOException("请将设备固件更新至 0.21 后再同步。");
                    var state=ReadState(book);
                    uint volume=BitConverter.ToUInt32(state,62);
                    int slot=Math.Max(0,book.Slot);
                    if(state[4]==6){
                        if(book.PathOnPc==null)throw new IOException("找不到卡上原书，请重新选择。");
                        CloseBook();VerifyReader(board);
                        if(BitConverter.ToUInt32(ReadState(book),62)!=volume)throw new IOException("TF 卡已更换。");
                        _bridge.Paper.UploadBook(0,book,()=>VerifyReader(board),progress);
                    }
                    WaitDisplay(board,null);
                    state=ReadState(book);book.SetState(slot,state);
                    int position=page<0?book.Position:page;
                    if(position<0 || position>=BitConverter.ToInt32(book.Header,44)-2)throw new IOException("选定位置不在本书中。");
                    var payload=book.Header.Take(40).Concat(BitConverter.GetBytes(book.Sequence)).Concat(BitConverter.GetBytes(position+2)).ToArray();
                    var previous=CurrentInk;
                    _bridge.Paper.CardCommand(6,0,payload);
                    // When jumping inside an open book, the old page is already in
                    // reading mode. Wait for this command's revision to finish.
                    WaitDisplay(board,true,previous==null?-1:previous.Revision);
                    book.SetState(slot,ReadState(book));
                    if(book.Position!=position)throw new IOException("页码已变化，请刷新。");
                }finally{_bookWriting=false;}
            }
        }
        internal void RemoveBook(ReaderBook book)
        {
            lock(_bookGate){
                var board=_bridge.PaperIdentity;VerifyReader(board);
                if(PlayingInk)throw new IOException("请先退出阅读。");
                byte[] before=ReadState(book);
                if(!book.Header.SequenceEqual(before.Skip(6).Take(48)) || book.Sequence!=BitConverter.ToUInt32(before,54))
                    throw new IOException("书架已变化，请重新选择。");
                var payload=book.Header.Take(40).Concat(BitConverter.GetBytes(book.Sequence)).Concat(BitConverter.GetBytes(0x544C4544)).ToArray();
                _bridge.Paper.CardCommand(7,0,payload);
                if(ReadState(book)[4]!=6)throw new IOException("请刷新书架核对。");
            }
        }
    }
}
