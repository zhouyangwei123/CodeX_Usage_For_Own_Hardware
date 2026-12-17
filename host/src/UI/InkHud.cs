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
            int state=ink==null?0:ink.SaveFailed?4:ink.Busy?2:!ink.Playing?1:3;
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
            int h=Math.Min(32,Math.Max(10,(PortalArea.Height-8)/3));
            // IDs remain A=0, B=1, book=2 for both drawing and input.
            int row=2-button;
            return new Rectangle(ContentSize.Width+2,(PortalArea.Height-3*h-8)/2+row*(h+4),25,h);
        }
        private int InkButton(Point p)
        {
            return InkBounds(0).Contains(p)?0:InkBounds(1).Contains(p)?1:InkBounds(2).Contains(p)?2:-1;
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
                if(button==2){var open=OpenBooksRequested;if(open!=null)open();RequestRender();return true;}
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
                bool enabled=(ink!=null && (ink.Playing || _paper.CanReadStory) && !ink.Busy);
                for(int i=0;i<3;i++)
                {
                    bool ready=i==2 || enabled;
                    var r=InkBounds(i);
                    g.FillRectangle(Brushes.Black,r);
                    r.Inflate(-2,-2);
                    var bg=_down==i?Brushes.Goldenrod:ready?Brushes.White:Brushes.DimGray;
                    g.FillRectangle(bg,r);
                    if(i==2){
                        int x=r.X+r.Width/2,y=r.Y+r.Height/2;
                        int half=Math.Max(2,Math.Min(6,r.Height/2-1));
                        g.FillRectangle(Brushes.Black,x,y-half+1,1,half*2);
                        for(int side=-1;side<=1;side+=2){
                            g.FillRectangle(Brushes.Black,x+side*8,y-half,1,2*half-1);
                            for(int j=1;j<=7;j++){
                                int dy=j<=2?1:0;
                                g.FillRectangle(Brushes.Black,x+j*side,y-half+dy,1,1);
                                g.FillRectangle(Brushes.Black,x+j*side,y+half-2+dy,1,1);
                            }
                        }
                        continue;
                    }
                    int scale=r.Height>=19?2:1;
                    string key=i==0?"A":"B";
                    PaperPixelFont.Draw(key,r.X+(r.Width-PaperPixelFont.Measure(key,scale))/2,
                        r.Y+(r.Height-9*scale)/2,scale,(x,y)=>g.FillRectangle(ready?Brushes.Black:Brushes.White,x,y,1,1));
                }
                if(_drag || _anim>0)
                    InkVortex.Paint(g,PortalArea,_phase,_over||_anim>0,_anim);
                var text=_drag?(_over?(_virtual?"保留原件":"松开移入回收站"):"移到中心 · Ctrl 保留原件"):
                    _notice ?? (ink!=null && ink.SaveFailed?"存储异常":null);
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

        // Never advertise MOVE to the source. The shell operation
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
                if(files==null || files.Length!=1){InkNotice("每次请只拖入一个文件");return;}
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

                if(!keep)
                {
                    if(!InkRecycle.Recycle(info)){InkNotice("未确认回收 · 请核对原路径");return;}
                }
                _anim=11;
                InkNotice(keep?"已保留原件":"已移入回收站");
            }
            catch(Exception){InkNotice("未完成 · 请核对文件及回收站");}
            finally{_dialog=false;}
        }
    }

}
