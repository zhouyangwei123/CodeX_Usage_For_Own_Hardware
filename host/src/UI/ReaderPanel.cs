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
        private readonly ComboBox _textSize=new ComboBox{Name="readerTextSize",AccessibleName="正文字号",
            DropDownStyle=ComboBoxStyle.DropDownList,Width=116,Margin=new Padding(0,5,18,0)};
        private readonly ComboBox _weight=new ComboBox{Name="readerWeight",AccessibleName="正文字重",
            DropDownStyle=ComboBoxStyle.DropDownList,Width=88,Margin=new Padding(0,5,20,0)};
        private readonly ComboBox _chapters=new ComboBox{Name="readerChapters",DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill};
        private readonly NumericUpDown _chapterNo=new NumericUpDown{Name="readerChapterNumber",Minimum=1,Maximum=1,
            Width=82,TextAlign=HorizontalAlignment.Center,Anchor=AnchorStyles.Right|AnchorStyles.Top};
        private readonly NumericUpDown _number=new NumericUpDown{Name="readerPage",Minimum=1,Maximum=1,Width=86,TextAlign=HorizontalAlignment.Center};
        private readonly Label _status=LabelOf("",false),_title=LabelOf("选择一本书",true),_total=LabelOf("",false);
        private readonly Label _summary=LabelOf("读取书架…",false);
        private readonly PictureBox _preview=new PictureBox{Dock=DockStyle.Fill,BackColor=PaperUiStyle.Surface,Name="readerPreview"};
        internal readonly Button OpenButton=Btn("从此页阅读","readHere");
        private readonly Button _add=Btn("导入电子书","bookImport"),_reload=Btn("刷新","bookRefresh"),
            _remove=Btn("移出 TF 卡","bookRemove"),_exit=Btn("退出阅读","bookStop"),
            _prepare=Btn("打开 TF 卡","bookPrepare"),_eject=Btn("安全弹出","bookEject"),_prev=Btn("上一页","bookPrevious"),_next=Btn("下一页","bookNext");
        private readonly Timer _timer=new Timer{Interval=1800};
        private ReaderList _library;
        private bool _busy,_changing,_edited,_connected,_ticking;
        private int _scanRevision,_chapterStart=-1,_previewPosition;
        private const int WindowChapters=80;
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
            var sizeLabel=LabelOf("字号",false);
            var weightLabel=LabelOf("字重",false);
            foreach(var label in new[]{sizeLabel,weightLabel}){
                label.Dock=DockStyle.None;label.Size=new Size(43,36);label.Margin=Padding.Empty;
            }
            _textSize.Items.AddRange(new object[]{"标准  18 px","较大  20 px","大号  22 px"});
            _textSize.SelectedIndex=0;
            _weight.Items.AddRange(new object[]{"常规","中粗","加粗"});
            _weight.SelectedIndex=1;
            _textSize.SelectionChangeCommitted+=delegate{ChangeBookStyle();};
            _weight.SelectionChangeCommitted+=delegate{ChangeBookStyle();};
            var actions=Row(sizeLabel,_textSize,weightLabel,_weight,_add,_reload);actions.Dock=DockStyle.Right;actions.Width=538;actions.Padding=new Padding(0,5,0,0);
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
            var chapterHeader=new TableLayoutPanel{Dock=DockStyle.Fill,Margin=Padding.Empty,ColumnCount=2,RowCount=1};
            chapterHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            chapterHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,94));
            chapterHeader.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            chapterHeader.Controls.Add(LabelOf("章节目录",true),0,0);
            _chapterNo.Dock=DockStyle.Fill;_chapterNo.Margin=new Padding(3,4,3,0);
            chapterHeader.Controls.Add(_chapterNo,1,0);
            _chapterNo.ValueChanged+=delegate{
                if(!_changing && Current!=null)ShowPage(Current.Chapters[(int)_chapterNo.Value-1].Page,true);
            };
            left.Controls.Add(chapterHeader,0,2);left.Controls.Add(_chapters,0,3);
            _chapters.SelectedIndexChanged+=delegate{
                if(_changing || Current==null || _chapters.SelectedIndex<0)return;
                var chapter=_chapters.SelectedItem as ReaderBook.Chapter;
                if(chapter!=null)ShowPage(chapter.Page,true);
                else {
                    int index=_chapters.SelectedIndex==0?_chapterStart-1:_chapterStart+WindowChapters;
                    ShowPage(Current.Chapters[index].Page,true);
                }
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
            root.Controls.Add(Row(OpenButton,_exit,_remove,_prepare,_eject),0,2);
            _status.Name="readerStatus";root.Controls.Add(_status,0,3);Controls.Add(root);
            _prev.Click+=delegate{
                int p=(int)_number.Value-1;
                ShowPage(Current!=null && _previewPosition>Current.StartOf(p)?p:p-1,true);
            };
            _next.Click+=delegate{ShowPage((int)_number.Value,true);};
            OpenButton.Click+=delegate{ReadHere();};_reload.Click+=delegate{Reload(null);};
            _add.Click+=delegate{
                using(var chooser=new OpenFileDialog{Title="选择小说",Filter="电子书 (*.epub;*.txt;*.mobi)|*.epub;*.txt;*.mobi",CheckFileExists=true}){
                    if(chooser.ShowDialog(this)==DialogResult.OK)Import(chooser.FileName);
                }
            };
            _exit.Click+=delegate{Run(async delegate{
                await Task.Run(()=>_sync.CloseBook());
                if(!IsDisposed){if(_library!=null)_library.Reading=false;_status.Text="已退出阅读，书签保存在 TF 卡上。";}
            });};
            _remove.Click+=delegate{
                var book=Current;
                if(book!=null && MessageBox.Show(this,"从 TF 卡移出《"+book.Title+"》及卡上书签？电脑中的文件会保留。",
                    "移出书籍",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)==DialogResult.OK)
                    Run(async delegate{await Task.Run(()=>_sync.RemoveBook(book));await LoadTitles(book.Key);});
            };
            _prepare.Click+=delegate{Run(async delegate{await _sync.OpenBookDrive();_status.Text="请把小说复制到 Books 文件夹，程序会自动建立索引。";});};
            _eject.Click+=delegate{Run(async delegate{await Task.Run(()=>_sync.Watch.Eject());_status.Text="已弹出，等待设备重连。";});};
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
            _changing=true;var b=Current;
            _chapterStart=-1;_chapters.Items.Clear();
            _chapterNo.Maximum=b==null?1:b.Chapters.Count;
            _number.Maximum=b==null?1:b.Pages;
            _total.Text=b==null?"":"/ "+b.Pages+" 页";
            _title.Text=b==null?"阅读预览":b.Title;
            _changing=false;ShowPage(b==null?0:b.Page,false);
        }
        private void ShowChapter(ReaderBook book,int page)
        {
            var all=book.Chapters;
            int lo=0,hi=all.Count;
            while(lo+1<hi){
                int mid=lo+(hi-lo)/2;
                if(all[mid].Page<=page)lo=mid;else hi=mid;
            }
            int start=lo/WindowChapters*WindowChapters;
            if(start!=_chapterStart){
                _chapterStart=start;
                _chapters.BeginUpdate();
                try{
                    _chapters.Items.Clear();
                    if(start>0)_chapters.Items.Add("↑ 前面的章节");
                    _chapters.Items.AddRange(all.GetRange(start,Math.Min(WindowChapters,all.Count-start)).ToArray());
                    if(start+WindowChapters<all.Count)_chapters.Items.Add("↓ 后面的章节");
                }finally{_chapters.EndUpdate();}
            }
            _chapters.SelectedIndex=lo-start+(start>0?1:0);
            _chapterNo.Value=lo+1;
        }
        private void ShowPage(int p,bool edited,int anchor=-1)
        {
            var b=Current;_edited=edited;
            if(_picture!=null){_picture.Dispose();_picture=null;}
            if(b!=null){
                p=Math.Max(0,Math.Min(p,b.Pages-1));
                _previewPosition=anchor>=0?anchor:(!edited && p==b.Page?b.Position:b.StartOf(p));
                _changing=true;_number.Maximum=b.Pages;_number.Value=p+1;
                _total.Text="/ "+b.Pages+" 页";
                ShowChapter(b,p);_changing=false;
                if(b.PathOnPc!=null)try{_picture=PaperRender.Preview(b.Render(p,_previewPosition));}
                    catch(Exception){_status.Text="本地预览不可用，请检查缓存。";}
            }
            _preview.Invalidate();Busy(_busy,null);
        }
        private void ChangeBookStyle()
        {
            var list=_library;
            if(_busy || list==null || !list.CanResize || !list.HasCard)return;
            int size=18+2*_textSize.SelectedIndex;
            int weight=_weight.SelectedIndex;
            if(size==list.TextSize && weight==list.Weight)return;
            Run(async delegate {
                Busy(true,"正在保存字体设置…");
                int anchor=_previewPosition;
                bool edited=_edited;
                try{
                    await Task.Run(()=>_sync.SetBookStyle(list.Volume,size,weight));
                    if(IsDisposed)return;
                    list.TextSize=size;list.Weight=weight;
                    foreach(var book in list.Books){book.ApplySize(size);book.Weight=weight;}
                    _shelf.Invalidate();_chapterStart=-1;
                    if(Current!=null){
                        if(!edited)anchor=Current.Position;
                        ShowPage(Current.PageAt(anchor),edited,anchor);
                    }
                    _status.Text="正文 "+size+" px · "+_weight.Text+"，已保存到 TF 卡。";
                }catch{
                    if(!IsDisposed){
                        _textSize.SelectedIndex=(list.TextSize-18)/2;
                        _weight.SelectedIndex=list.Weight;
                    }
                    throw;
                }
            });
        }
        private void Busy(bool value,string status)
        {
            if(value)_busy=true;
            if(status!=null)_status.Text=status;
            var b=Current;bool available=!value && _sync!=null && _sync.CanReadBooks;
            _textSize.Enabled=available && _library!=null && _library.HasCard && _library.CanResize && (b==null || b.Flow);
            _weight.Enabled=available && _library!=null && _library.HasCard && _library.CanSetWeight;
            _add.Enabled=_reload.Enabled=!value && _sync!=null;
            _shelf.Enabled=!value;
            _chapterNo.Enabled=_chapters.Enabled=_number.Enabled=!value && b!=null;
            _prev.Enabled=!value && b!=null && _previewPosition>0;
            _next.Enabled=!value && b!=null && _number.Value<b.Pages;
            OpenButton.Enabled=available && b!=null && _library!=null && _library.HasCard;
            OpenButton.Text=b!=null && b.Slot<0?"同步并阅读":_edited?"跳到此页":"继续阅读";
            var state=available?_sync.CurrentInk:null;
            bool reading=state!=null?state.Playing:(_library!=null && _library.Reading);
            _exit.Enabled=available && reading;
            _remove.Enabled=available && b!=null && b.Slot>=0 && !reading;
            bool disk=_sync!=null && _sync.Watch!=null && _sync.Watch.Drive!=null;
            _prepare.Enabled=!value && (available||disk);
            _prepare.Text=disk?"打开目录":"打开 TF 卡";
            _eject.Visible=disk;_eject.Enabled=!value && disk;
            if(disk)_summary.Text="TF 卡 "+_sync.Watch.Drive+"    ·    "+_shelf.Items.Count+" 本";
            _remove.Visible=!disk;_exit.Visible=!disk;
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
            _textSize.SelectedIndex=(result.TextSize-18)/2;
            _weight.SelectedIndex=result.Weight;
            _changing=true;_shelf.BeginUpdate();
            try{
                _shelf.Items.Clear();
                _shelf.Items.AddRange(result.Books.OrderByDescending(t=>t.IsCurrent).ThenByDescending(t=>t.Sequence).ThenBy(t=>t.Title).ToArray());
            }finally{_shelf.EndUpdate();}
            var item=result.Books.FirstOrDefault(b=>b.Key==key)??result.Recent??result.Books.FirstOrDefault();
            if(item!=null)_shelf.SelectedItem=item;
            _changing=false;SelectTitle();
            _summary.Text="书架  "+result.Books.Count+(result.HasCard?"    ·    TF 卡 "+result.CardCount+" 本":"");
            _status.Text=(_sync.Watch!=null&&_sync.Watch.Drive!=null?_sync.Watch.Message:null)??result.Message??
                (result.HasCard && !result.CanSetWeight?"升级至固件 0.22 后可设置正文字号和字重。":"打开 TF 卡，复制小说后自动生成索引。");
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
            var b=Current;int page=_edited?_previewPosition:-1;
            if(b!=null)Run(()=>Send(b,page));
        }
        private async Task Send(ReaderBook b,int page){
            Busy(true,"正在打开《"+b.Title+"》…");
            var report=new Progress<int>(n=>{if(!IsDisposed && _busy)_status.Text="写入 TF 卡    "+n+"%";});
            bool adding=b.Slot<0;
            await Task.Run(()=>_sync.ReadBook(b,page,((IProgress<int>)report).Report));
            if(!IsDisposed){
                if(adding)_library.CardCount++;
                foreach(var title in _library.Books)title.IsCurrent=title.Key==b.Key;
                _summary.Text="书架  "+_library.Books.Count+"    ·    TF 卡 "+_library.CardCount+" 本";
                ShowPage(b.Page,false);_shelf.Invalidate();
                _status.Text="正在阅读《"+b.Title+"》    第 "+(b.Page+1)+" 页";
                _library.Reading=true;
            }
        }
        private async void Poll()
        {
            if(_busy || _ticking || _sync==null || !Visible)return;
            var watch=_sync.Watch;
            if(watch!=null && watch.Revision!=_scanRevision){_scanRevision=watch.Revision;Reload(CurrentKey());return;}
            if(_connected!=_sync.CanReadBooks){Reload(CurrentKey());return;}
            if(watch!=null && !_connected && watch.Message!=null)_status.Text=watch.Message;
            var b=Current;
            if(_sync.CanReadBooks)_sync.RequestInkStatus();
            Busy(false,null);
            if(b==null || b.Slot<0 || !_sync.CanReadBooks)return;
            _ticking=true;
            try{
                int page=await Task.Run(()=>_sync.CurrentPage(b));
                if(!IsDisposed && !_busy && Current==b){
                    _shelf.Invalidate();
                    if(!_edited && (page!=(int)_number.Value-1 || _previewPosition!=b.Position)){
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
    }
}
