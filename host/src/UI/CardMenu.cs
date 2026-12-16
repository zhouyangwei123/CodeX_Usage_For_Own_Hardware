using System;
using System.IO;
using System.Linq;
using System.Management;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using CodexToolsHost.Paper;
using CodexToolsHost.Protocol;
using Timer=System.Windows.Forms.Timer;

namespace CodexToolsHost.UI
{
    public sealed partial class TrayApp
    {
        private Timer _cardTimer;
        private bool _cardWorking;
        private volatile bool _bookOpen;
        private string _cardMessage="等待连接",_cardConflict,_conflictName;
        private DateTime _nextCard;
        private R02DeviceInfo _lastCard;
        private bool _wasPlaying;
        private bool ShelfReady
        {
            get {var id=_bridge.PaperIdentity;return id!=null && id.SupportsShelf && _bridge.CanSyncPaper;}
        }
        private ToolStripMenuItem CardMenu()
        {
            var root=new ToolStripMenuItem("TF 离线书架");
            var info=new ToolStripMenuItem("等待连接"){Enabled=false};
            var sync=new ToolStripMenuItem("同步剧本与存档");
            var play=new ToolStripMenuItem("打开 TF 书架");
            var setup=new ToolStripMenuItem("准备新 TF 卡…");
            var pc=new ToolStripMenuItem("保留电脑进度");
            var card=new ToolStripMenuItem("保留 TF 卡进度");
            root.DropDownItems.AddRange(new ToolStripItem[]{info,sync,play,pc,card,new ToolStripSeparator(),setup});
            root.DropDownOpening+=delegate{
                var ink=_paper.CurrentInk;
                info.Text=(!ShelfReady && !_cardWorking?"请连接 App 0.14 或更高版本":_cardMessage).Replace("&","&&");
                bool ready=ShelfReady && !_cardWorking && ink!=null && !ink.Busy && !_sendingStory;
                sync.Enabled=ready && !_paper.PlayingInk;
                play.Enabled=ready && _book==null;
                play.Text=_paper.PlayingInk?"退出硬件游戏":"打开 TF 书架";
                setup.Enabled=ready && !_paper.PlayingInk && _book==null;
                pc.Visible=card.Visible=_cardConflict!=null;
                pc.Enabled=card.Enabled=sync.Enabled && _book==null;
                pc.Text="保留电脑进度 · "+_conflictName;
                card.Text="保留 TF 进度 · "+_conflictName;
            };
            sync.Click+=delegate{SyncCard(0,true);};
            pc.Click+=delegate{SyncCard(1,true);};
            card.Click+=delegate{SyncCard(2,true);};
            play.Click+=delegate{
                var ink=_paper.CurrentInk;
                if(ink!=null && !ink.Busy && ShelfReady)
                    _bridge.Paper.InkCommand(7,(byte)(ink.Playing?0:1),ink.Revision);
            };
            setup.Click+=delegate{PrepareCard();};
            _cardTimer=new Timer {Interval=2500};
            _cardTimer.Tick+=delegate{
                if(_exiting||_cardWorking)return;
                if(!ShelfReady){_lastCard=null;return;}
                if(_lastCard!=_bridge.PaperIdentity){_lastCard=_bridge.PaperIdentity;_nextCard=DateTime.MinValue;}
                if(_paper.PlayingInk)_wasPlaying=true;
                else if(_wasPlaying){_wasPlaying=false;_nextCard=DateTime.MinValue;}
                if(DateTime.UtcNow>=_nextCard && _paper.CurrentInk!=null)SyncCard(0,false);
            };
            _cardTimer.Start();
            return root;
        }
        private async void SyncCard(int policy,bool announce)
        {
            if(!ShelfReady || _exiting || _cardWorking || _sendingStory || _remoteStory)return;
            var board=_bridge.PaperIdentity;
            _nextCard=DateTime.UtcNow.AddSeconds(60);
            _cardWorking=true;_cardMessage="正在同步 TF 卡…";
            var job=new CardLibrary(Library,_bridge.Paper,delegate{
                if(_exiting || _bridge.PaperIdentity!=board || !_bridge.CanSyncPaper)
                    throw new IOException("设备已断开");
            },()=>_bookOpen);
            string choice=_cardConflict;
            try{
                _cardMessage=await Task.Run(()=>job.Run(policy,choice));
                _cardConflict=job.Conflict;_conflictName=job.ConflictTitle;
            }catch(Exception e){
                _cardMessage=e is IOException||e is InvalidDataException?e.Message:"同步未完成，请检查剧本和 TF 卡";
            }finally{
                _cardWorking=false;
            }
            if(announce && !_exiting)MessageBox.Show(_cardMessage,"TF 离线书架");
        }
        private static string Volume(string serial)
        {
            using(var disks=new ManagementObjectSearcher("SELECT * FROM Win32_DiskDrive WHERE InterfaceType='USB'"))
            using(var list=disks.Get())
            foreach(ManagementObject disk in list)
            {
                if(!String.Equals(Convert.ToString(disk["SerialNumber"]).Trim(),serial,StringComparison.OrdinalIgnoreCase)
                    || !Convert.ToString(disk["PNPDeviceID"]).StartsWith(@"USBSTOR\DISK&VEN_CODEX&PROD_TF_CARD_READER",StringComparison.OrdinalIgnoreCase))continue;
                using(var parts=disk.GetRelated("Win32_DiskPartition"))
                foreach(ManagementObject part in parts)
                {
                    if(Convert.ToInt32(part["Index"])!=0)continue;
                    using(var volumes=part.GetRelated("Win32_LogicalDisk"))
                    foreach(ManagementObject vol in volumes)
                    {
                        string fs=Convert.ToString(vol["FileSystem"]).ToUpperInvariant();
                        if(fs!="FAT32" && fs!="FAT" && fs!="EXFAT")throw new IOException("需要 FAT32 或 exFAT 卡。");
                        return Convert.ToString(vol["DeviceID"])+@"\";
                    }
                }
            }
            return null;
        }
        private async void PrepareCard()
        {
            if(!ShelfReady || _exiting || _cardWorking)return;
            var id=_bridge.PaperIdentity;
            _cardWorking=true;_cardMessage="正在准备 TF 卡，请保持连接…";
            try{
                await _paper.BeginReaderAsync(true);
                await Task.Run(delegate{
                    string drive=null;
                    for(int i=0;i<22 && !_exiting && drive==null;i++){Thread.Sleep(1000);drive=Volume(id.Serial);}
                    if(_exiting || drive==null)throw new IOException("未找到目标读卡器上的卷。");
                    string path=Path.Combine(drive,"R02INK.BIN");
                    if(File.Exists(path))throw new IOException("已存在 R02INK.BIN，未覆盖。");
                    if(new DriveInfo(drive).AvailableFreeSpace<40L*1024*1024)throw new IOException("TF 卡剩余空间不足。");
                    if(drive!=Volume(id.Serial))throw new IOException("读卡器已变化。");
                    using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){
                        var zero=new byte[1024*1024];
                        for(int i=0;i<32;i++)f.Write(zero,0,zero.Length);
                        f.Flush(true);
                        byte[] magic=Encoding.ASCII.GetBytes("R02INK13").Concat(Guid.NewGuid().ToByteArray()).ToArray();
                        f.Position=0;f.Write(magic,0,magic.Length);f.Flush(true);
                        f.Position=0;byte[] read=new byte[magic.Length];
                        if(f.Read(read,0,read.Length)!=read.Length || !read.SequenceEqual(magic))throw new IOException("TF 卡回读校验失败。");
                    }
                });
                _cardMessage="剧本库已建立。";
            }catch(Exception e){_cardMessage=e is IOException?e.Message:"准备失败，未格式化存储卡。";}
            finally{_cardWorking=false;_nextCard=DateTime.MinValue;}
            if(!_exiting)MessageBox.Show(_cardMessage+"\r\n请在 Windows 安全弹出 TF 卡。若仍处于读卡器模式，按住侧键 2 秒退出。","TF 离线书架");
        }
    }
}
