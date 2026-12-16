using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Management;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using CodexToolsHost.Paper;
using Timer=System.Windows.Forms.Timer;

namespace CodexToolsHost.UI
{
    internal sealed class ReaderPanel:UserControl
    {
        private readonly PaperSync _sync;
        private readonly ListBox _shelf=new ListBox{Name="readerShelf",IntegralHeight=false,DrawMode=DrawMode.OwnerDrawFixed,
            Dock=DockStyle.Fill,BorderStyle=BorderStyle.FixedSingle,BackColor=PaperUiStyle.Surface};
        private readonly ComboBox _chapters=new ComboBox{Name="readerChapters",DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill};
        private readonly NumericUpDown _number=new NumericUpDown{Name="readerPage",Minimum=1,Maximum=1,Width=86,TextAlign=HorizontalAlignment.Center};
        private readonly Label _status=LabelOf("",false),_title=LabelOf("选择一本书",true),_total=LabelOf("",false);
        private readonly Label _summary=LabelOf("读取书架…",false);
        private readonly PictureBox _preview=new PictureBox{Dock=DockStyle.Fill,BackColor=PaperUiStyle.Surface,Name="readerPreview"};
        internal readonly Button OpenButton=Btn("从此页阅读","readHere");
        private readonly Button _add=Btn("导入电子书","bookImport"),_reload=Btn("刷新","bookRefresh"),
            _remove=Btn("移出 TF 卡","bookRemove"),_exit=Btn("退出阅读","bookStop"),
            _prepare=Btn("准备新卡","bookPrepare"),_prev=Btn("上一页","bookPrevious"),_next=Btn("下一页","bookNext");
        private readonly Timer _timer=new Timer{Interval=1800};
        private ReaderList _library;
        private bool _busy,_changing,_edited,_connected,_ticking;
        private ReaderBook Current{get{return _shelf.SelectedItem as ReaderBook;}}
        private static Button Btn(string name,string id)
        {
            return new Button{Text=name,Name=id,Width=Math.Max(76,26+16*name.Length),Height=34,Margin=new Padding(0,2,8,2)};
        }
        private static Label LabelOf(string text,bool large)
        {
            return new Label{Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,Text=text,UseMnemonic=false,
                Font=large?PaperUiStyle.SectionFont:PaperUiStyle.BodyFont,ForeColor=large?PaperUiStyle.Ink:PaperUiStyle.Muted};
        }
        private static FlowLayoutPanel Row(params Control[] content)
        {
            var f=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false,Margin=Padding.Empty};
            f.Controls.AddRange(content);return f;
        }
        private static TableLayoutPanel Stack(params int[] heights)
        {
            var grid=new TableLayoutPanel{RowCount=heights.Length,ColumnCount=1,Dock=DockStyle.Fill,Margin=Padding.Empty};
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            foreach(int h in heights)grid.RowStyles.Add(new RowStyle(h==0?SizeType.Percent:SizeType.Absolute,h==0?100:h));
            return grid;
        }
        internal ReaderPanel(PaperSync sync)
        {
            _sync=sync;Dock=DockStyle.Fill;Padding=new Padding(20,14,20,10);
            var root=Stack(56,0,44,31);
            var header=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty};
            var heading=LabelOf("电子书",true);heading.Font=PaperUiStyle.HeadingFont;
            var actions=Row(_add,_reload);actions.Dock=DockStyle.Right;actions.Width=210;actions.Padding=new Padding(0,5,0,0);
            header.Controls.Add(heading);header.Controls.Add(actions);root.Controls.Add(header,0,0);
            var body=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,53));body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,47));
            body.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            var left=Stack(38,0,37,45,46);
            left.Padding=new Padding(0,0,18,0);left.Controls.Add(_summary,0,0);
            _shelf.DrawItem+=DrawTitle;_shelf.ItemHeight=61;_shelf.Margin=new Padding(0,3,3,3);
            _shelf.SelectedIndexChanged+=delegate{if(!_changing)SelectTitle();};
            _shelf.DoubleClick+=delegate{if(OpenButton.Enabled)ReadHere();};
            left.Controls.Add(_shelf,0,1);
            left.Controls.Add(LabelOf("章节目录",true),0,2);left.Controls.Add(_chapters,0,3);
            _chapters.SelectedIndexChanged+=delegate{
                if(!_changing && _chapters.SelectedIndex>=0)ShowPage(((ReaderBook.Chapter)_chapters.SelectedItem).Page,true);
            };
            _number.ValueChanged+=delegate{if(!_changing)ShowPage((int)_number.Value-1,true);};
            _total.Dock=DockStyle.None;_total.Size=new Size(98,31);
            var page=LabelOf("页码",false);page.Dock=DockStyle.None;page.Size=new Size(43,31);
            left.Controls.Add(Row(page,_number,_total),0,4);
            body.Controls.Add(left,0,0);
            var right=Stack(38,0,46);
            right.Controls.Add(_title,0,0);right.Controls.Add(_preview,0,1);
            _preview.Paint+=PaintPreview;
            var controls=Row(_prev,_next);controls.Padding=new Padding(0,5,0,0);right.Controls.Add(controls,0,2);
            body.Controls.Add(right,1,0);root.Controls.Add(body,0,1);
            root.Controls.Add(Row(OpenButton,_exit,_remove,_prepare),0,2);
            _status.Name="readerStatus";root.Controls.Add(_status,0,3);Controls.Add(root);
            _prev.Click+=delegate{ShowPage((int)_number.Value-2,true);};
            _next.Click+=delegate{ShowPage((int)_number.Value,true);};
            OpenButton.Click+=delegate{ReadHere();};_reload.Click+=delegate{Reload(null);};
            _add.Click+=delegate{
                using(var chooser=new OpenFileDialog{Title="选择小说",Filter="电子书 (*.epub;*.txt;*.mobi)|*.epub;*.txt;*.mobi",CheckFileExists=true}){
                    if(chooser.ShowDialog(this)==DialogResult.OK)Import(chooser.FileName);
                }
            };
            _exit.Click+=delegate{Run(async delegate{await Task.Run(()=>_sync.CloseBook());await LoadTitles(CurrentKey());});};
            _remove.Click+=delegate{
                var book=Current;
                if(book!=null && MessageBox.Show(this,"从 TF 卡移出《"+book.Title+"》及卡上书签？电脑中的文件会保留。",
                    "移出书籍",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)==DialogResult.OK)
                    Run(async delegate{await Task.Run(()=>_sync.RemoveBook(book));await LoadTitles(book.Key);});
            };
            _prepare.Click+=delegate{PrepareCard();};
            _timer.Tick+=delegate{Poll();};
            VisibleChanged+=delegate{
                _timer.Enabled=Visible;
                _shelf.ItemHeight=Math.Max(58,Font.Height*2+19);
                if(Visible && !_busy && _sync!=null)Reload(CurrentKey());
            };
            Busy(false,"支持 EPUB、TXT、MOBI");
        }
        private string CurrentKey(){return Current==null?null:Current.Key;}
        private void DrawTitle(object sender,DrawItemEventArgs e)
        {
            if(e.Index<0 || e.Index>=_shelf.Items.Count)return;
            var b=(ReaderBook)_shelf.Items[e.Index];
            bool selected=(e.State&DrawItemState.Selected)!=0;
            using(var fill=new SolidBrush(selected?PaperUiStyle.Ink:PaperUiStyle.Surface))e.Graphics.FillRectangle(fill,e.Bounds);
            int x=e.Bounds.Left+12,y=e.Bounds.Top+6,h=(e.Bounds.Height-12)/2;
            var flags=TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter;
            TextRenderer.DrawText(e.Graphics,b.Title,PaperUiStyle.SectionFont,new Rectangle(x,y,e.Bounds.Width-24,h),
                selected?Color.White:PaperUiStyle.Ink,flags);
            string detail=b.Format+"   ·   "+b.Chapters.Count+" 章   ·   "+(b.Slot<0?"电脑书架": "TF 卡")+"   "+(b.Page+1)+" / "+b.Pages;
            TextRenderer.DrawText(e.Graphics,detail,PaperUiStyle.BodyFont,new Rectangle(x,y+h,e.Bounds.Width-24,h),
                selected?PaperUiStyle.Rail:PaperUiStyle.Muted,flags);
        }
        private Bitmap _picture;
        private void PaintPreview(object sender,PaintEventArgs e)
        {
            var area=_preview.ClientRectangle;
            if(_picture==null){
                TextRenderer.DrawText(e.Graphics,Current==null?"导入 EPUB、TXT 或 MOBI":"本机没有正文缓存",Font,area,
                    PaperUiStyle.Muted,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
                return;
            }
            int side=Math.Min(area.Width,area.Height)-6;
            if(side<5)return;
            e.Graphics.InterpolationMode=InterpolationMode.NearestNeighbor;
            e.Graphics.PixelOffsetMode=PixelOffsetMode.Half;
            var target=new Rectangle((area.Width-side)/2,(area.Height-side)/2,side,side);
            e.Graphics.DrawImage(_picture,target,new Rectangle(0,0,200,200),GraphicsUnit.Pixel);
            using(var p=new Pen(PaperUiStyle.Rule))e.Graphics.DrawRectangle(p,target);
        }
        private void SelectTitle()
        {
            _changing=true;_chapters.Items.Clear();
            var b=Current;
            if(b!=null)foreach(var c in b.Chapters)_chapters.Items.Add(c);
            _number.Maximum=b==null?1:b.Pages;
            _total.Text=b==null?"":"/ "+b.Pages+" 页";
            _title.Text=b==null?"阅读预览":b.Title;
            _changing=false;ShowPage(b==null?0:b.Page,false);
        }
        private void ShowPage(int p,bool edited)
        {
            var b=Current;_edited=edited;
            if(_picture!=null){_picture.Dispose();_picture=null;}
            if(b!=null){
                p=Math.Max(0,Math.Min(p,b.Pages-1));
                _changing=true;_number.Value=p+1;
                _chapters.SelectedIndex=b.Chapters.FindLastIndex(ch=>ch.Page<=p);_changing=false;
                if(b.Data!=null)_picture=PaperRender.Preview(PaperRender.BookPage(b.Text(p),p,b.Pages));
            }
            _preview.Invalidate();Busy(_busy,null);
        }
        private void Busy(bool value,string status)
        {
            if(value)_busy=true;
            if(status!=null)_status.Text=status;
            var b=Current;bool available=!value && _sync!=null && _sync.CanReadBooks;
            _add.Enabled=_reload.Enabled=!value && _sync!=null;
            _shelf.Enabled=!value;
            _chapters.Enabled=_number.Enabled=!value && b!=null;
            _prev.Enabled=!value && b!=null && _number.Value>1;
            _next.Enabled=!value && b!=null && _number.Value<b.Pages;
            OpenButton.Enabled=available && b!=null && _library!=null && _library.HasCard;
            OpenButton.Text=b!=null && b.Slot<0?"同步并阅读":_edited?"跳到此页":"继续阅读";
            var state=available?_sync.CurrentInk:null;
            bool reading=state!=null?state.Playing:(_library!=null && _library.Reading);
            _exit.Enabled=available && reading;
            _remove.Enabled=available && b!=null && b.Slot>=0 && !reading;
            _prepare.Visible=_sync!=null && _sync.CanReadBooks && _library!=null && !_library.HasCard;
            _prepare.Enabled=available && !reading;
            if(!value)_busy=false;
        }
        private async void Run(Func<Task> task)
        {
            if(_busy||_sync==null)return;
            Busy(true,"正在读取书架…");
            try{await task();}
            catch(Exception e){
                if(!IsDisposed)_status.Text=e is InvalidDataException || e is IOException || e is TimeoutException?e.Message:"文件无法读取，请检查格式、编码或是否加密。";
            }finally{if(!IsDisposed)Busy(false,null);}
        }
        private async Task LoadTitles(string key)
        {
            var result=await Task.Run(()=>_sync.Books());
            if(IsDisposed)return;
            _library=result;_connected=_sync.CanReadBooks;
            _changing=true;_shelf.Items.Clear();
            foreach(var title in result.Books.OrderByDescending(t=>t.Sequence).ThenBy(t=>t.Title))_shelf.Items.Add(title);
            var item=result.Books.FirstOrDefault(b=>b.Key==key)??result.Recent??result.Books.FirstOrDefault();
            if(item!=null)_shelf.SelectedItem=item;
            _changing=false;SelectTitle();
            _summary.Text="书架  "+result.Books.Count+(result.HasCard?"    ·    TF 卡还可存 "+result.Free+" 本":"");
            _status.Text=result.Message??"A 下一页    B 上一页    长按 5 秒切换阅读与监控";
        }
        private void Reload(string key){Run(()=>LoadTitles(key));}
        internal void Import(string path){
            Run(async delegate{
                Busy(true,"正在解析章节和排版…");
                var book=await Task.Run(()=>_sync.ImportBook(path));
                if(IsDisposed)return;
                await LoadTitles(book.Key);
                if(!IsDisposed && _library.HasCard && Current!=null && Current.Key==book.Key)
                    await Send(Current,-1);
            });
        }
        private void ReadHere(){
            var b=Current;int page=_edited?(int)_number.Value-1:-1;
            if(b!=null)Run(()=>Send(b,page));
        }
        private async Task Send(ReaderBook b,int page){
            Busy(true,"正在打开《"+b.Title+"》…");
            var report=new Progress<int>(n=>{if(!IsDisposed && _busy)_status.Text="写入 TF 卡    "+n+"%";});
            await Task.Run(()=>_sync.ReadBook(b,page,((IProgress<int>)report).Report));
            if(IsDisposed)return;
            await LoadTitles(b.Key);
            if(!IsDisposed){
                _status.Text="正在阅读《"+b.Title+"》    第 "+(b.Page+1)+" 页";
                _library.Reading=true;
            }
        }
        private async void Poll()
        {
            if(_busy || _ticking || _sync==null || !Visible)return;
            if(_connected!=_sync.CanReadBooks){Reload(CurrentKey());return;}
            var b=Current;
            if(_sync.CanReadBooks)_sync.RequestInkStatus();
            Busy(false,null);
            if(b==null || b.Slot<0 || !_sync.CanReadBooks)return;
            _ticking=true;
            try{
                int page=await Task.Run(()=>_sync.CurrentPage(b));
                if(!IsDisposed && !_busy && Current==b){
                    _shelf.Invalidate();
                    if(!_edited && page!=(int)_number.Value-1){
                        ShowPage(page,false);_status.Text="已同步书签    第 "+(page+1)+" 页";
                    }
                }
            }catch(Exception e){if(!IsDisposed && !_busy)_status.Text=e.Message;}
            finally{_ticking=false;}
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing){_timer.Dispose();if(_picture!=null)_picture.Dispose();}
            base.Dispose(disposing);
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
            if(_busy || !_sync.CanReadBooks)return;
            if(MessageBox.Show("将切换至读卡器，在对应 TF 卡上新建 32 MiB 书库。请等待写入完成再弹出。","准备新卡",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
            var id=_sync.BookDevice;
            string message="";
            Busy(true,"正在准备 TF 卡，请保持连接…");
            try{
                await _sync.BeginReaderAsync(true);
                await Task.Run(delegate{
                    string drive=null;
                    for(int i=0;i<22 && !IsDisposed && drive==null;i++){Thread.Sleep(1000);drive=Volume(id.Serial);}
                    if(IsDisposed || drive==null)throw new IOException("未找到目标读卡器上的卷。");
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
                message="书库已建立。";
            }catch(Exception e){message=e is IOException?e.Message:"准备失败，未格式化存储卡。";}
            finally{if(!IsDisposed)Busy(false,message);}
            if(!IsDisposed)MessageBox.Show(message+"\r\n请在 Windows 安全弹出 TF 卡。如仍处于读卡器模式，按住侧键 2 秒退出。","电子书");
        }
    }
}
