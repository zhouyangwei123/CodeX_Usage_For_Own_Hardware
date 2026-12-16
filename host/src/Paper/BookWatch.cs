using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CodexToolsHost.Paper
{
    // Lifetime is tied to the tray application, not the settings window.
    internal sealed class BookWatch:IDisposable
    {
        private readonly VolumeIndexer index;
        private readonly Timer tick;
        private int work;
        private volatile bool disposed,localRequest,openFolder;
        private volatile string path,message;
        private DateTime nextDiscovery;
        private int revision;
        internal int Revision {get{return Volatile.Read(ref revision);}}
        internal string Drive {get{return path;}}
        internal string Message {get{return message;}}
        internal bool Busy {get{return Volatile.Read(ref work)!=0;}}
        internal BookWatch(string library)
        {
            index=new VolumeIndexer(library,t=>message=t);
            tick=new Timer(Poll,null,1200,3500);
        }
        internal void Expect(bool open)
        {
            localRequest=true;
            openFolder=open;
            nextDiscovery=DateTime.MinValue;
            message="正在等待 Windows 挂载 TF 卡…";
        }
        internal void Explore()
        {
            var current=path;
            if(current==null || !VolumeIndexer.Marked(current))throw new IOException("等待 TF 卡挂载。");
            string dir=Path.Combine(current,"Books");
            if(Directory.Exists(dir))Process.Start(new ProcessStartInfo(dir){UseShellExecute=true});
        }
        private void Poll(object unused)
        {
            if(disposed || Interlocked.CompareExchange(ref work,1,0)!=0)return;
            try{
                string drive=path;
                if(drive!=null && (!Directory.Exists(drive)||!VolumeIndexer.Marked(drive)))drive=null;
                if(drive==null){
                    if(path!=null){index.Scan(null);path=null;message=null;Interlocked.Increment(ref revision);}
                    drive=VolumeIndexer.Discover();
                    if(drive==null && localRequest && DateTime.UtcNow>=nextDiscovery){
                        nextDiscovery=DateTime.UtcNow.AddSeconds(4);
                        drive=VolumeIndexer.FindBoardDrive();
                    }
                }
                if(drive==null || disposed)return;
                int before=index.Count;
                index.Scan(drive);
                bool newDrive=path!=drive;
                path=drive;localRequest=false;
                message=index.Error??(index.Waiting?"等待文件复制完成…":
                    "索引就绪 · 本次新增 "+index.Count+" 本 · "+drive+" 可用 "+Space(index.Space));
                if(newDrive || before!=index.Count)Interlocked.Increment(ref revision);
                if(openFolder && !disposed){openFolder=false;Explore();}
            }
            catch(Exception e){message=e is IOException || e is InvalidDataException?e.Message:"暂时无法扫描 TF 卡，稍后重试。";}
            finally{Interlocked.Exchange(ref work,0);}
        }
        internal static string Space(long n)
        {
            return n>=1073741824?(n/1073741824d).ToString("0.0")+" GiB":(n/1048576d).ToString("0.0")+" MiB";
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern SafeFileHandle CreateFile(string name,uint access,uint share,IntPtr sec,uint action,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool DeviceIoControl(SafeFileHandle h,uint op,IntPtr data,uint n,IntPtr dest,uint size,out int result,IntPtr overlap);
        internal void Eject()
        {
            if(Interlocked.CompareExchange(ref work,1,0)!=0)throw new IOException("请等待索引完成后再弹出。");
            try{
                string drive=path;
                if(drive==null || drive.Length!=3 || !VolumeIndexer.Marked(drive) || new DriveInfo(drive).DriveType!=DriveType.Removable)
                    throw new IOException("请从 Windows 安全弹出此卷。");
                message="正在复查新文件…";
                index.Scan(drive);
                if(index.Waiting)throw new IOException("尚有新文件，等待索引完成。");
                using(var h=CreateFile(@"\\.\"+drive.Substring(0,2),0xc0000000,3,IntPtr.Zero,3,0,IntPtr.Zero)){
                    if(h.IsInvalid)throw new IOException("请从 Windows 安全弹出 TF 卡。");
                    int result;
                    for(int n=0;!DeviceIoControl(h,0x90018,IntPtr.Zero,0,IntPtr.Zero,0,out result,IntPtr.Zero);n++){
                        if(n==5)throw new IOException("卡仍被占用，请关闭使用它的程序后重试。");
                        Thread.Sleep(600);
                    }
                    if(!DeviceIoControl(h,0x2D4808,IntPtr.Zero,0,IntPtr.Zero,0,out result,IntPtr.Zero))
                        throw new IOException("无法弹出，请从 Windows 安全弹出 TF 卡。");
                }
                path=null;index.Scan(null);message="已弹出，等待恢复串口。";Interlocked.Increment(ref revision);
            }
            catch(Exception e){message=e.Message;throw;}
            finally{Interlocked.Exchange(ref work,0);}
        }
        public void Dispose(){disposed=true;tick.Dispose();}
    }
    public sealed partial class PaperSync
    {
        internal BookWatch Watch {get;private set;}
        internal void StartBookWatch(){if(Watch==null)Watch=new BookWatch(LibraryPath);}
        internal async Task OpenBookDrive(){
            if(Watch==null)return;
            if(Watch.Drive!=null){Watch.Explore();return;}
            if(!CanReadBooks)throw new IOException("请连接 0.16 或更高版本。");
            if(BookWriting)throw new IOException("正在写入书籍。");
            await BeginReaderAsync(true);
            Watch.Expect(true);
        }
    }
}
