using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace CodexToolsHost.Paper
{
    public sealed partial class PaperClient
    {
        private byte[] _cardReply;
        private ushort _cardTag;
        private int _cardOp,_cardSlot;
        private static readonly string[] errors={
            "","未插入 TF 卡","TF 读写失败","请先准备 TF 卡","书库分段过多或分配链异常","未找到书库标记","未找到书籍",
            "书库校验失败","请先退出阅读","进度已变化，稍后重试","TF 卡空间不足或写入失败"
        };
        internal byte[] CardCommand(int op,int slot,byte[] data=null,int start=0)
        {
            // A dropped read can be repeated with a new tag. Mutations need
            // explicit acknowledgement and are never replayed blindly.
            for(int attempt=0;;attempt++){
                try{return ExchangeCard(op,slot,data,start);}
                catch(TimeoutException) {
                    if(attempt==2 || (op!=0 && op!=8))throw;
                    Thread.Sleep(100);
                }
            }
        }
        private byte[] ExchangeCard(int op,int slot,byte[] data,int start)
        {
            lock(_transfer)
            {
                int connection;
                lock(_response)
                {
                    connection=_connection;CheckConnection(connection);
                    _cardTag++;_cardReply=null;_cardOp=op;_cardSlot=slot;
                }
                int end=op==2?start+4096:data==null?0:data.Length;
                for(int at=start;;)
                {
                    int n=op==2?Math.Min(120,end-at):end;
                    byte[] part=new byte[n+(op==2?8:4)];
                    part[0]=(byte)op;part[1]=(byte)slot;
                    Array.Copy(BitConverter.GetBytes(_cardTag),0,part,2,2);
                    if(op==2)Array.Copy(BitConverter.GetBytes(at),0,part,4,4);
                    if(n>0)Buffer.BlockCopy(data,op==2?at-start:at,part,part.Length-n,n);
                    if(!_link.Send(0x27,part))throw new IOException("TF 传输中断。");
                    if(op==2 && _link is CodexToolsHost.Protocol.SerialLink && (at-start)%720==600)Thread.Sleep(1);
                    at+=n;if(at>=end)break;
                }
                var timer=Stopwatch.StartNew();
                lock(_response)
                {
                    while(_cardReply==null && timer.ElapsedMilliseconds<4500)
                    {
                        CheckConnection(connection);
                        System.Threading.Monitor.Wait(_response,Math.Max(1,4500-(int)timer.ElapsedMilliseconds));
                    }
                    CheckConnection(connection);
                    if(_cardReply==null)throw new TimeoutException("TF 卡未应答（操作 "+op+"）。");
                    int result=_cardReply[4];
                    if(result!=0 && !((op==0 || op==9) && result==6 && _cardReply.Length==66))
                        throw new IOException(result<errors.Length?errors[result]:"TF 卡返回异常。");
                    if((op==0 || op==9) && _cardReply.Length!=66)throw new IOException("TF 卡信息不完整。");
                    return _cardReply;
                }
            }
        }
        internal void UploadBook(int slot,ReaderBook pack,Action check,Action<int> progress)
        {
            for(int trial=0;;trial++){
                try{
                    check();CardCommand(1,slot,pack.Header);
                    using(var file=File.OpenRead(pack.PathOnPc)){
                        file.Position=48;var bytes=new byte[4096];int last=-1;
                        for(int i=0;i<pack.Blocks;i++){
                            if(file.Read(bytes,0,4096)!=4096)throw new InvalidDataException("本地书库文件不完整。");
                            check();CardCommand(2,slot,bytes,checked(4096*i));
                            int percent=100*(i+1)/pack.Blocks;
                            if(progress!=null && percent!=last){progress(percent);last=percent;}
                        }
                    }
                    check();CardCommand(3,slot);
                    return;
                }
                catch(Exception e){
                    check();
                    CardCommand(5,slot);
                    var actual=CardCommand(0,slot,pack.Digest);
                    if(actual[4]==0 && pack.Header.SequenceEqual(actual.Skip(6).Take(48)))return;
                    if(actual[4]!=6 || trial>=1 || !(e is TimeoutException || e is IOException))throw;
                    Thread.Sleep(300);
                }
            }
        }
    }
}
