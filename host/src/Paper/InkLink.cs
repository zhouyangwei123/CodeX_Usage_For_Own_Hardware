using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CodexToolsHost.Usage;

namespace CodexToolsHost.Paper
{
    internal sealed class InkStatus
    {
        internal readonly bool Playing, Busy, SaveFailed, Streamed, Fault, Slow;
        internal readonly byte Action, FastCount;
        internal readonly byte Item, Form, Room, Chapter;
        internal readonly ushort Revision;
        internal readonly DateTime Received = DateTime.UtcNow;
        internal InkStatus(byte[] bytes)
        {
            Playing=bytes[1]!=0; Busy=bytes[2]!=0;
            Room=bytes[3]; Chapter=bytes[4]; Item=bytes[5]; Form=bytes[6];
            Revision=BitConverter.ToUInt16(bytes,7); SaveFailed=bytes[9]!=0;
            if(bytes.Length==15){
                Streamed=bytes[10]!=0; Action=bytes[11]; FastCount=bytes[12];
                Fault=bytes[13]!=0; Slow=bytes[14]!=0;
            }
        }
    }
    public sealed partial class PaperSync
    {
        private readonly object _inkGate = new object();
        private DateTime _nextInk;
        private string _foodFile;
        private byte _food;
        internal bool CanOpenReader
        {
            get
            {
                var board=_bridge.PaperIdentity;
                return !_disposed && board!=null && board.SupportsReaderControl && _bridge.CanSyncPaper;
            }
        }
        internal Task<string> OpenReaderAsync(){return BeginReaderAsync(CanReadBooks);}
        internal async Task<string> BeginReaderAsync(bool prepare)
        {
            var board=_bridge.PaperIdentity;
            if(!CanOpenReader || board==null || !board.SupportsReaderControl)
                throw new IOException("请连接支持上位机启动读卡器的 App 0.11 或更高版本。");
            await Task.Run(()=>_bridge.Paper.StartReader(()=>CanOpenReader &&
                Object.ReferenceEquals(board,_bridge.PaperIdentity),prepare)).ConfigureAwait(false);
            if(prepare && Watch!=null)Watch.Expect(false);
            return "已请求切换读卡器。安全弹出后若未恢复，按住侧键 2 秒退出。";
        }
        internal bool SetInkMode(bool game)
        {
            var ink=CurrentInk;
            return CanOpenReader && ink!=null && !ink.Busy &&
                (ink.Playing==game || _bridge.Paper.InkCommand((byte)(CanReadBooks?7:4),(byte)(game?1:0),ink.Revision));
        }
        private bool InkReady
        {
            get
            {
                var board=_bridge.PaperIdentity;
                return !_disposed && board!=null && board.SupportsInkPost && _bridge.CanSyncPaper;
            }
        }
        internal InkStatus CurrentInk
        {
            get
            {
                var ink=InkReady ? _bridge.Paper.Ink : null;
                return ink!=null && DateTime.UtcNow-ink.Received<TimeSpan.FromSeconds(5) ? ink : null;
            }
        }
        internal bool PlayingInk { get { var ink=CurrentInk; return ink!=null && ink.Playing; } }
        internal bool CanReadStory
        {
            get {var board=_bridge.PaperIdentity;return InkReady && board!=null && board.SupportsAdventure;}
        }
        internal void RequestInkStatus(){if(CanReadStory)_bridge.Paper.InkCommand(0,2,0);}
        internal void SendStory(byte[] pixels,ushort revision)
        {
            var identity=_bridge.PaperIdentity;
            _bridge.Paper.SendAdventure(pixels,revision,delegate {
                if(!CanReadStory || identity!=_bridge.PaperIdentity)throw new IOException("设备已切换。");
            });
        }
        internal bool SetFullRefresh(bool full)
        { return CanReadStory && _bridge.Paper.InkCommand(6,(byte)(full?1:0),0); }
        private volatile BooxKeys _boox;
        internal string BooxStatus { get { var b=_boox; return b==null?"已停用":b.Status; } }
        internal void ConfigureBoox(bool enable)
        {
            var prior=_boox;
            _boox=null;
            if(prior!=null)prior.Dispose();
            if(!enable || _disposed)return;
            var keys=new BooxKeys(delegate(string status){
                // One current status only. No addresses, content or key history.
                if(_config==null || String.IsNullOrEmpty(_config.ConfigPath))return;
                try{File.WriteAllText(Path.Combine(Path.GetDirectoryName(_config.ConfigPath),"boox-status.txt"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+" "+status);}
                catch(IOException){}catch(UnauthorizedAccessException){}
            });
            _boox=keys;keys.Start();
        }

        internal enum KeyRoute { Wait, Book, Boox, Monitor }
        internal static KeyRoute RouteKey(InkStatus ink,bool boox)
        {
            if(ink==null || ink.Busy)return KeyRoute.Wait;
            if(ink.Playing)return KeyRoute.Book;
            return boox?KeyRoute.Boox:KeyRoute.Monitor;
        }
        internal string SelectInk(int button)
        {
            if (!InkReady) return "需连接 R0.2 App 0.10";
            var ink=CurrentInk;
            if (ink==null) return "等待设备响应";
            var remote=_boox;
            var route=RouteKey(ink,remote!=null);
            if(route==KeyRoute.Wait)return "墨水屏刷新中";
            if(route==KeyRoute.Boox){
                var board=BookDevice;
                return remote.Page(button,_config!=null && _config.BooxArrows,delegate{
                    var current=CurrentInk;
                    return !_disposed && remote==_boox && board==BookDevice &&
                        RouteKey(current,true)==KeyRoute.Boox && current.Revision==ink.Revision;
                });
            }
            if(route==KeyRoute.Monitor && !CanReadStory)return "切页需 App 0.12";
            return _bridge.Paper.InkCommand((byte)(route==KeyRoute.Book?1:5),(byte)button,ink.Revision) ? (button==0?"A":"B") : "连接已断开";
        }
        private void OpenInk(string profile)
        {
            if (String.IsNullOrEmpty(profile)) return;
            _foodFile=Path.Combine(profile,"ink-item.bin");
            try
            {
                if (!File.Exists(_foodFile)) return;
                using(var stream=File.OpenRead(_foodFile))
                {
                    int kind=stream.ReadByte();
                    if (kind>=1 && kind<=5) _food=(byte)kind;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        // There is one equipped item. Keep only its category, no paths or file metadata.
        internal bool Feed(byte kind)
        {
            if(kind<1 || kind>5) throw new ArgumentOutOfRangeException("kind");
            lock(_inkGate)
            {
                _food=kind;
                try
                {
                    if(_foodFile!=null)File.WriteAllBytes(_foodFile,new[]{kind});
                }
                catch(IOException) {return false;}
                catch(UnauthorizedAccessException) {return false;}
                return true;
            }
        }
        internal static byte FormFor(UsageReport report)
        {
            if(report==null || report.ScanFailed || report.IsImported || report.FilesPending>0) return 0;
            decimal net=report.Rows.Where(r=>r.Day.Date==DateTime.Today).Sum(r=>
                (decimal)r.InputTokens+r.OutputTokens-(report.ExcludesCache?0:r.CachedInputTokens));
            return (byte)(net>=150000?2:net>=30000?1:0);
        }
        private void PollInk()
        {
            if(!InkReady || DateTime.UtcNow<_nextInk)return;
            _nextInk=DateTime.UtcNow.AddSeconds(1);
            var ink=CurrentInk;
            if(ink!=null && !ink.Busy && ink.Streamed)
            {
                SetInkMode(false);return;
            }
            if(!CanReadBooks && ink!=null && !ink.Busy && !ink.SaveFailed)
            {
                lock(_inkGate)
                {
                    if(_food!=0 && _food!=ink.Item)
                    {
                        _bridge.Paper.InkCommand(2,_food,0);
                        return;
                    }
                }
                byte form=FormFor(_usage.Report);
                if(form>ink.Form){_bridge.Paper.InkCommand(3,form,0);return;}
            }
            _bridge.Paper.InkCommand(0,(byte)(CanReadStory?2:0),0);
        }
    }
}
