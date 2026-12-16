using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using CodexToolsHost.Paper;

namespace CodexToolsHost.UI
{
    public sealed partial class TrayApp
    {
        private AdventureBook _book;
        private bool _remoteStory, _sendingStory, _hideAfterReading;
        private int _readingSession;
        private int _expectedRevision=-1;
        private DateTime _frameSent;
        private Timer _storyTimer;
        private string Library { get { return Path.Combine(Path.GetDirectoryName(_config.ConfigPath),"stories"); } }
        private ToolStripMenuItem AdventureMenu()
        {
            var root=new ToolStripMenuItem("文字冒险");
            _storyTimer=new Timer {Interval=200};
            _storyTimer.Tick+=delegate{CheckReader();};
            var local=new ToolStripMenuItem("仅在电脑浮窗玩");
            var remote=new ToolStripMenuItem("在墨水屏玩 · 电脑运行剧本");
            var builtIn=new ToolStripMenuItem("板载短篇");
            var stop=new ToolStripMenuItem("保存并退出");
            var startOver=new ToolStripMenuItem("从头再读");
            var slow=new ToolStripMenuItem("硬件翻页使用全刷");
            var add=new ToolStripMenuItem("导入 Ink 剧本…");
            root.DropDownItems.AddRange(new ToolStripItem[]{local,remote,builtIn,
                new ToolStripSeparator(),add,startOver,stop,new ToolStripSeparator(),slow,CardMenu()});
            root.DropDownOpening+=delegate{
                var ink=_paper.CurrentInk;
                bool busy=_sendingStory || (ink!=null && ink.Busy);
                local.Enabled=!_sendingStory;
                local.Checked=_book!=null && !_remoteStory;
                remote.Enabled=!busy && _paper.CanReadStory && ink!=null;
                remote.Checked=_remoteStory;
                builtIn.Enabled=!busy && _paper.CanOpenReader && ink!=null && !_remoteStory;
                builtIn.Text=ink!=null && ink.Playing && !ink.Streamed ? "退出板载短篇" : "板载短篇 · 失物邮局";
                slow.Checked=ink!=null && ink.Slow;
                slow.Enabled=ink!=null && _paper.CanReadStory;
                stop.Enabled=_book!=null&&!_sendingStory;
                startOver.Enabled=_book!=null && !_sendingStory && (!_remoteStory || !busy);
                add.Enabled=!_sendingStory;
                Populate(local,false);Populate(remote,true);
            };
            builtIn.Click+=delegate {
                if(_book!=null)StopReading();
                _paper.SetInkMode(!_paper.PlayingInk);
            };
            slow.Click+=delegate { _paper.SetFullRefresh(!slow.Checked); };
            stop.Click+=delegate{StopReading();};
            startOver.Click+=delegate{
                if(_book==null||_sendingStory)return;
                try{_book.Restart();RequireSave();PresentStory();}
                catch(Exception ex){ReadingError(ex);}
            };
            add.Click+=delegate{
                using(var dialog=new OpenFileDialog{Title="选择编译好的 Ink JSON 剧本",Filter="Ink 剧本 (*.json)|*.json",CheckFileExists=true})
                {
                    if(dialog.ShowDialog()!=DialogResult.OK)return;
                    try
                    {
                        ImportStory(dialog.FileName);
                    }
                    catch(Exception){MessageBox.Show("无法导入。请选择已编译的 Ink JSON 文件，大小不超过 8 MiB。","文字冒险");}
                }
            };
            return root;
        }
        private void ImportStory(string path)
        {
            Directory.CreateDirectory(Library);
            lock(CardLibrary.Gate)
            {
                var book=new AdventureBook(Library,path);
                string name=Path.Combine(Library,Path.GetFileName(path));
                if(!string.Equals(name,path,StringComparison.OrdinalIgnoreCase))
                {
                    if(File.Exists(name) && !System.Linq.Enumerable.SequenceEqual(File.ReadAllBytes(path),File.ReadAllBytes(name)))
                        name=Path.Combine(Library,Path.GetFileNameWithoutExtension(path)+"-"+DateTime.Now.ToString("yyyyMMddHHmmss")+".json");
                    if(!File.Exists(name))File.Copy(path,name,false);
                    book=new AdventureBook(Library,name);
                }
                StartReading(book,false);
                _nextCard=DateTime.MinValue;
            }
        }
        private void Populate(ToolStripMenuItem group,bool remote)
        {
            while(group.DropDownItems.Count>0)
            {
                var prior=group.DropDownItems[0];group.DropDownItems.RemoveAt(0);prior.Dispose();
            }
            AddBook(group,null,"末班电台",remote);
            try
            {
                if(Directory.Exists(Library))
                    foreach(string path in Directory.GetFiles(Library,"*.json"))
                        AddBook(group,path,Path.GetFileNameWithoutExtension(path).Replace(".ink",""),remote);
            }
            catch(IOException){}
            catch(UnauthorizedAccessException){}
        }
        private void AddBook(ToolStripMenuItem group,string path,string title,bool remote)
        {
            var item=new ToolStripMenuItem(title.Replace("&","&&"));
            item.Click+=delegate{
                try{lock(CardLibrary.Gate)StartReading(new AdventureBook(Library,path),remote);}
                catch(Exception ex){ReadingError(ex);}
            };
            group.DropDownItems.Add(item);
        }
        private void StartReading(AdventureBook book,bool remote)
        {
            if(_sendingStory)return;
            lock(CardLibrary.Gate){
                book.SaveInitial();
                if(book.SaveFailed)throw new InvalidDataException("存档未成功写入，请检查本机目录。");
                _bookOpen=true;
            }
            if(_book!=null && !_remoteStory && remote)RestoreHud();
            if(_remoteStory&&!remote)_paper.SetInkMode(false);
            if(!remote && (_book==null||_remoteStory))_hideAfterReading=!_quotaHud.Visible;
            ++_readingSession;_book=book;_remoteStory=remote;_paper.ReadingRemote=remote;_expectedRevision=-1;
            if(remote)_storyTimer.Start();else _storyTimer.Stop();
            PresentStory();
        }
        private void RestoreHud()
        {
            _quotaHud.SetLocalStory(null,null);
            if(_hideAfterReading && !_config.QuotaHudVisible)_quotaHud.HideFromTray();
            _hideAfterReading=false;
            UpdateHudMenuChecks();
        }
        private void StopReading()
        {
            if(_book==null)return;
            ++_readingSession; _storyTimer.Stop();
            _paper.ReadingRemote=false;
            if(_remoteStory)_paper.SetInkMode(false);
            else RestoreHud();
            _book=null;_remoteStory=false;_expectedRevision=-1;_bookOpen=false;_nextCard=DateTime.MinValue;
        }
        private void ReadingError(Exception ex)
        {
            StopReading();
            MessageBox.Show("本次阅读已暂停，最近一次成功存档会保留。\r\n"+
                (ex is InvalidDataException?ex.Message:"请检查剧本是否完整、兼容 Ink 1.2.1。"),"文字冒险");
        }
        private void RequireSave()
        {
            if(_book.SaveFailed)throw new InvalidDataException("存档未成功写入，请检查本机目录。");
        }
        private void ChooseStory(int button)
        {
            if(_book==null||_sendingStory)return;
            try{
                if(!_book.Press(button)){StopReading();return;}
                RequireSave();
                PresentStory();
            }
            catch(Exception ex){ReadingError(ex);}
        }
        private void CheckReader()
        {
            if(_book==null||!_remoteStory||_sendingStory||_exiting)return;
            var state=_paper.CurrentInk;
            if(state==null){StopReading();return;}
            if(DateTime.UtcNow-state.Received>TimeSpan.FromSeconds(1.5))_paper.RequestInkStatus();
            if(_expectedRevision>=0)
            {
                if(state.Revision!=_expectedRevision){
                    if(DateTime.UtcNow-_frameSent>TimeSpan.FromSeconds(4))StopReading();
                    return;
                }
                _expectedRevision=-1;
            }
            if(!state.Streamed){StopReading();return;}
            if(!state.Busy && state.Action>=1 && state.Action<=2)ChooseStory(state.Action-1);
        }
        private async void PresentStory()
        {
            if(_book==null)return;
            if(!_remoteStory){
                _quotaHud.SetLocalStory(_book.Pixels,ChooseStory);
                if(!_quotaHud.Visible)_quotaHud.ShowFromTray();
                UpdateHudMenuChecks();
                return;
            }
            var state=_paper.CurrentInk;
            if(state==null || state.Busy || !_paper.CanReadStory){StopReading();return;}
            var pixels=_book.Pixels;
            int session=_readingSession;
            _sendingStory=true;
            try{
                await Task.Run(()=>_paper.SendStory(pixels,state.Revision));
                if(session!=_readingSession || _exiting)return;
                _expectedRevision=(ushort)(state.Revision+1);
                _frameSent=DateTime.UtcNow;
                _paper.RequestInkStatus();
            }
            catch(Exception){
                if(session==_readingSession&&!_exiting){
                    StopReading();
                    MessageBox.Show("墨水屏未接收本页。可在电脑浮窗接续阅读。","文字冒险");
                }
            }
            finally{_sendingStory=false;}
        }
    }
}
