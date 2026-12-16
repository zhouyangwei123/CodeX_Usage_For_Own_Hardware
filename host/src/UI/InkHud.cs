using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;
using CodexToolsHost.Paper;

namespace CodexToolsHost.UI
{
    public sealed partial class QuotaHudForm
    {
        internal const int RailWidth=28;
        private readonly Timer _inkTimer=new Timer { Interval=70 };
        private int _down=-1, _phase, _anim, _lastSignal=-1;
        private bool _drag, _over, _virtual, _dialog;
        private DateTime _until;
        private string _notice;
        private bool HasInkRail { get { return _paper!=null && _bridge.UsesPaper; } }
        private bool ShowGameUsage { get { return HasInkRail && _config.PaperGameUsage && _paper.PlayingInk; } }
        private Size ContentSize { get { return new Size(Math.Max(1,ClientSize.Width-(HasInkRail?RailWidth:0)),ClientSize.Height); } }
        private Rectangle PortalArea { get { return IsPaper ? PaperHudRenderer.PanelBounds(ContentSize) : new Rectangle(Point.Empty,ContentSize); } }
        private bool InkChanged()
        {
            var ink=_paper.CurrentInk;
            int state=ink==null?0:ink.SaveFailed?4:!ink.Playing?1:ink.Busy?2:3;
            if(state==_lastSignal)return false;
            _lastSignal=state;return true;
        }
        private void InitInk()
        {
            _inkTimer.Tick+=delegate {
                if(_shutdown){_inkTimer.Stop();return;}
                _phase=(_phase+1)%60;
                if(_anim>0)_anim--;
                if(DateTime.UtcNow>=_until)_notice=null;
                if(!_drag && _anim==0 && _notice==null)_inkTimer.Stop();
                RequestRender();
            };
        }
        private void InkNotice(string text)
        {
            _notice=text; _until=DateTime.UtcNow.AddMilliseconds(2100);
            _inkTimer.Start(); RequestRender();
        }
        private Rectangle InkBounds(int button)
        {
            int h=Math.Min(34,Math.Max(16,(ContentSize.Height-10)/2));
            return new Rectangle(ContentSize.Width+2,PortalArea.Height/2+(button==0?-h-3:3),25,h);
        }
        private int InkButton(Point p)
        {
            return InkBounds(0).Contains(p)?0:InkBounds(1).Contains(p)?1:-1;
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if(HasInkRail && e.Button==MouseButtons.Left)
            {
                _down=InkButton(e.Location);
                if(_down>=0)RequestRender();
            }
        }
        private bool InkMouseUp(Point point)
        {
            int button=InkButton(point), down=_down;
            _down=-1;
            if(button<0 && down<0)return false;
            if(down>=0 && button==down)
            {
                string result=_paper.SelectInk(button);
                if(result.Length>1) InkNotice(result);
            }
            RequestRender();
            return true;
        }
        private Bitmap InkCompose(Bitmap content)
        {
            Bitmap result=new Bitmap(content.Width+RailWidth,content.Height,PixelFormat.Format32bppPArgb);
            using(var g=Graphics.FromImage(result))
            {
                g.DrawImageUnscaled(content,0,0);
                var ink=_paper.CurrentInk;
                bool ready=ink!=null && ink.Playing && !ink.Busy;
                for(int i=0;i<2;i++)
                {
                    var r=InkBounds(i);
                    g.FillRectangle(Brushes.Black,r);
                    r.Inflate(-2,-2);
                    var bg=_down==i?Brushes.Goldenrod:ready?Brushes.White:Brushes.DimGray;
                    g.FillRectangle(bg,r);
                    int scale=r.Height>=16?2:1;
                    string key=i==0?"A":"B";
                    PaperPixelFont.Draw(key,r.X+(r.Width-PaperPixelFont.Measure(key,scale))/2,
                        r.Y+(r.Height-9*scale)/2,scale,(x,y)=>g.FillRectangle(ready?Brushes.Black:Brushes.White,x,y,1,1));
                }
                if(_drag || _anim>0)
                    InkVortex.Paint(g,PortalArea,_phase,_over||_anim>0,_anim);
                var text=_drag?(_over?(_virtual?"保留原件 · 虚拟投喂":"松开后确认移入回收站"):"移到中心 · Ctrl 保留原件"):
                    _notice ?? (ink!=null && ink.SaveFailed?"游戏存档失败":null);
                if(text!=null)
                {
                    int y=PortalArea.Height-23;
                    g.FillRectangle(Brushes.Black,0,y,content.Width,23);
                    using(var font=new Font("Microsoft YaHei UI",12,FontStyle.Bold,GraphicsUnit.Pixel))
                    using(var format=new StringFormat {Alignment=StringAlignment.Center, LineAlignment=StringAlignment.Center,
                        FormatFlags=StringFormatFlags.NoWrap, Trimming=StringTrimming.EllipsisCharacter})
                        g.DrawString(text,font,Brushes.White,new RectangleF(1,y,content.Width-2,23),format);
                }
            }
            return result;
        }

        // Never advertise MOVE to the source. The shell operation, if confirmed,
        // belongs to this process and must not be repeated by the drag source.
        private static DragDropEffects DropEffect(DragEventArgs e)
        {
            if ((e.AllowedEffect&DragDropEffects.Copy)!=0) return DragDropEffects.Copy;
            if ((e.AllowedEffect&DragDropEffects.Link)!=0) return DragDropEffects.Link;
            return DragDropEffects.None;
        }
        private bool Inside(DragEventArgs e)
        {
            Point p=PointToClient(new Point(e.X,e.Y));
            var area=PortalArea;
            double x=p.X-area.Width/2,y=p.Y-area.Height/2;
            double r=Math.Min(area.Width,area.Height)*0.29;
            return x*x+y*y<=r*r;
        }
        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            e.Effect=DragDropEffects.None;
            if(!HasInkRail || _shutdown || _dialog || e.Data==null || !e.Data.GetDataPresent(DataFormats.FileDrop,false))return;
            _drag=true;_anim=0;_inkTimer.Start();
            OnDragOver(e);
        }
        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            if(!_drag){e.Effect=DragDropEffects.None;return;}
            _virtual=(e.KeyState&8)!=0;
            _over=Inside(e);
            e.Effect=_over?DropEffect(e):DragDropEffects.None;
        }
        protected override void OnDragLeave(EventArgs e)
        {
            base.OnDragLeave(e);_drag=_over=false;RequestRender();
        }
        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            e.Effect=DragDropEffects.None;
            try
            {
                if(!_drag || _dialog || !Inside(e) || DropEffect(e)==DragDropEffects.None) return;
                var files=e.Data.GetData(DataFormats.FileDrop,false) as string[];
                if(files==null || files.Length!=1){InkNotice("每次请只投喂一个文件");return;}
                string file=files[0];
                bool keep=(e.KeyState&8)!=0;
                e.Effect=DropEffect(e);
                _dialog=true;
                BeginInvoke((Action)delegate { FinishFeed(file,keep); });
            }
            catch(Exception){_dialog=false;InkNotice("未接收文件");}
            finally{_drag=_over=false;RequestRender();}
        }
        private void FinishFeed(string path,bool keep)
        {
            try
            {
                if(_shutdown || !HasInkRail)return;
                var info=InkRecycle.Candidate(path);
                if(info==null){InkNotice("仅支持本地普通文件 ≤256 MB");return;}
                byte item=InkRecycle.Kind(path);
                if(!keep)
                {
                    var answer=MessageBox.Show(this,"将下面的文件移入 Windows 回收站？\r\n\r\n"+
                        info.FullName+"\r\n\r\n同步目录可能影响其他设备。按 Ctrl 拖入可保留文件。",
                        "墨团投喂 · 确认回收",MessageBoxButtons.YesNo,MessageBoxIcon.None,MessageBoxDefaultButton.Button2);
                    if(answer!=DialogResult.Yes || _shutdown){InkNotice("已取消 · 文件保持原样");return;}
                    if(!InkRecycle.Recycle(info)){InkNotice("未确认回收 · 请核对原路径");return;}
                }
                string[] items={"","纸船","云朵灯","小口袋","算盘","小齿轮"};
                _anim=11;
                string saved=_paper.Feed(item)?(_paper.CurrentInk==null?" · 待同步":""):" · 未缓存";
                InkNotice((keep?"已保留":"已回收")+" · "+items[item]+saved);
            }
            catch(Exception){InkNotice("未完成 · 请核对文件及回收站");}
            finally{_dialog=false;}
        }
    }

}
