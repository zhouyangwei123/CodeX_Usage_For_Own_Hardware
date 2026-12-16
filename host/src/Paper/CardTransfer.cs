using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace CodexToolsHost.Paper
{
    public sealed partial class PaperClient
    {
        private byte[] _cardReply;
        private ushort _cardTag;
        private int _cardOp,_cardSlot;
        private static readonly string[] errors={
            "","未插入 TF 卡","TF 读写失败","请先准备 TF 卡","剧本库分段过多或分配链异常","未找到剧本库标记","空槽位",
            "剧本库校验失败","请先退出 TF 书架","进度已变化，稍后重试"
        };
        internal byte[] CardCommand(int op,int slot,byte[] data=null,int start=0)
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
                    if(n>0)Buffer.BlockCopy(data,at,part,part.Length-n,n);
                    if(!_link.Send(0x27,part))throw new IOException("TF 传输中断。");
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
                    if(_cardReply==null)throw new IOException("TF 卡未应答。");
                    int result=_cardReply[4];
                    if(result!=0 && !(op==0 && result==6 && _cardReply.Length==66))
                        throw new IOException(result<errors.Length?errors[result]:"TF 卡返回异常。");
                    if(op==0 && _cardReply.Length!=66)throw new IOException("TF 卡信息不完整。");
                    return _cardReply;
                }
            }
        }
        internal void UploadBook(int slot,CardBook pack,Action check)
        {
            check();CardCommand(1,slot,pack.Header);
            try{
                for(int i=0;i<pack.Data.Length;i+=4096){
                    check();CardCommand(2,slot,pack.Data,i);
                }
                check();CardCommand(3,slot);
            }
            catch {
                try{check();CardCommand(5,slot);}catch(IOException){}
                throw;
            }
        }
    }
}
