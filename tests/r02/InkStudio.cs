using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using CodexToolsHost.Paper;
using CodexToolsHost.Usage;
using CodexToolsHost.UI;

// PC bench. Link only the pixel vortex, never the Windows file operation handler.
internal sealed class InkStudio : Form
{
    [DllImport("InkBoard.dll")] static extern void sim_init();
    [DllImport("InkBoard.dll")] static extern void sim_tick(uint tick,int down);
    [DllImport("InkBoard.dll")] static extern void sim_send(byte op,byte value,ushort revision);
    [DllImport("InkBoard.dll")] static extern int sim_get([Out] byte[] pixels,[Out] byte[] state);
    readonly byte[] pixels=new byte[5000], state=new byte[10];
    readonly Timer timer=new Timer { Interval=32 };
    readonly PictureBox board=new PictureBox();
    readonly Panel hud=new Panel();
    readonly Label status=new Label(), hint=new Label();
    readonly Color ink=Color.FromArgb(27,42,48), orange=Color.FromArgb(255,187,72);
    readonly Button key, a, b;
    readonly Bitmap sample;
    bool held,reader,inside,hot;
    int start,phase,snack,swallow;
    uint last;
    DateTime noticeUntil;
    static uint Now { get {return unchecked((uint)Environment.TickCount);} }
    Button Btn(string text,int x,int y,int w,int h,EventHandler click)
    {
        var btn=new Button{Text=text,Location=new Point(x,y),Size=new Size(w,h),BackColor=ink,
            FlatStyle=FlatStyle.Flat,ForeColor=Color.White,Cursor=Cursors.Hand,TabStop=false};
        btn.FlatAppearance.BorderSize=0;
        if(click!=null)btn.Click+=click;
        Controls.Add(btn);return btn;
    }
    Label Caption(string text,int x,int y,int w,int h,int size)
    {
        var l=new Label{Text=text,Bounds=new Rectangle(x,y,w,h),ForeColor=ink,
            Font=new Font("Microsoft YaHei UI",size,FontStyle.Bold,GraphicsUnit.Pixel)};
        Controls.Add(l);return l;
    }
    void Command(byte action,byte value)
    {
        sim_send(action,value,BitConverter.ToUInt16(state,7)); UpdateBoard();
    }
    void Feed(int kind)
    {
        if(reader)return;
        swallow=11; Command(2,(byte)kind);hud.Invalidate();
        hint.Text="虚拟投喂成功 · "+new[]{"","纸船","云朵灯","小口袋","算盘","小齿轮"}[kind];
        noticeUntil=DateTime.UtcNow.AddSeconds(2);
    }
    void UpdateBoard()
    {
        sim_tick(Now,held?1:0);reader=sim_get(pixels,state)!=0;
        uint hash=PaperClient.Crc32(pixels);
        if(hash!=last || board.Image==null)
        {
            var old=board.Image;
            using(var native=PaperRender.Preview(pixels))
            {
                var big=new Bitmap(400,400);
                using(var g=Graphics.FromImage(big)){g.InterpolationMode=InterpolationMode.NearestNeighbor;g.PixelOffsetMode=PixelOffsetMode.Half;
                    g.DrawImage(native,0,0,400,400);}
                board.Image=big;
            }
            if(old!=null)old.Dispose();
            last=hash;
        }
        a.Enabled=b.Enabled=state[1]!=0&&!reader;
        int t=held?unchecked(Environment.TickCount-start):0;
        key.Text=held?(t/1000.0).ToString("0.0")+" 秒":"按住侧键";
        key.BackColor=t>=600 ? Color.LightYellow : orange;
        status.Text=reader?"模拟读卡器 · 按 2 秒退出":state[1]==0?"普通显示 · 长按 5 秒进入游戏":
            "游戏模式    /    第 "+(state[4]+1)+" 封信    /    "+new[]{"墨团","飞翼邮差","星灯旅人"}[state[6]];
        if(DateTime.UtcNow>noticeUntil)hint.Text="拖动下方样例到浮窗中心，或直接点击。";
    }
    // Construct sample data without opening a real Codex profile.
    static Bitmap SampleUsage()
    {
        var now = new DateTimeOffset(2026,12,16,11,10,0,TimeSpan.FromHours(8));
        var report = new UsageReport();
        var row = new UsageRow();
        Action<object,string,object> set=(obj,k,v)=>obj.GetType().GetProperty(k).SetValue(obj,v,null);
        set(row,"Day",now.LocalDateTime.Date);set(row,"LastActivity",now);
        set(row,"InputTokens",126400L);set(row,"CachedInputTokens",3210000L);set(row,"OutputTokens",24520L);
        set(report,"Rows",Array.AsReadOnly(new[]{row}));set(report,"ExcludesCache",true);
        set(report,"UpdatedAt",now);set(report,"ActivitySourceAvailable",true);
        return PaperRender.Preview(PaperRender.TokenDetail(report,now));
    }
    InkStudio()
    {
        Text="失物邮局   /   R0.2 固件模拟器"; AutoScaleMode=AutoScaleMode.None;
        ClientSize=new Size(816,610); BackColor=Color.FromArgb(237,239,232);
        Font=new Font("Microsoft YaHei UI",14,FontStyle.Regular,GraphicsUnit.Pixel);
        FormBorderStyle=FormBorderStyle.FixedSingle;MaximizeBox=false;StartPosition=FormStartPosition.CenterScreen;
        Caption("失物邮局",30,19,310,50,30);
        Caption("桌面浮窗 · 示例用量",475,26,315,36,22);
        board.Bounds=new Rectangle(30,80,400,400);Controls.Add(board);
        status.Bounds=new Rectangle(30,493,410,28);Controls.Add(status);
        key=Btn("按住侧键",30,532,126,45,null);key.BackColor=orange;key.ForeColor=ink;
        key.MouseDown+=delegate(object sender,MouseEventArgs e){if(e.Button!=MouseButtons.Left)return;start=Environment.TickCount;held=true;UpdateBoard();};
        key.MouseUp+=delegate{held=false;UpdateBoard();};
        key.MouseCaptureChanged+=delegate{if(!key.Capture)held=false;};
        Caption("短按 A　按住 0.6 秒后松开 B\n按满 5 秒切换游戏和普通显示",172,531,279,58,14);
        sample=SampleUsage();
        hud.Bounds=new Rectangle(475,80,260,260);hud.AllowDrop=true;Controls.Add(hud);
        hud.Paint+=delegate(object sender,PaintEventArgs e){
            var g=e.Graphics;g.InterpolationMode=InterpolationMode.NearestNeighbor;g.PixelOffsetMode=PixelOffsetMode.Half;
            g.DrawImage(sample,0,0,260,260);g.DrawRectangle(Pens.Black,0,0,259,259);
            if(inside||swallow>0)InkVortex.Paint(g,hud.ClientRectangle,phase,hot||swallow>0,swallow);
        };
        a=Btn("A",741,161,42,42,delegate{Command(1,0);});
        b=Btn("B",741,213,42,42,delegate{Command(1,1);});
        hint.Bounds=new Rectangle(475,358,333,27);Controls.Add(hint);
        string[] names={"便签","图片","压缩包","表格","代码"};
        for(int j=0;j<5;j++){
            int n=j+1;
            var file=Btn(names[j],475+j*62,394,58,38,null);
            file.MouseDown+=delegate(object sender,MouseEventArgs evt){if(evt.Button!=MouseButtons.Left)return;
                snack=n; var drop=file.DoDragDrop("ink-demo",DragDropEffects.Copy);
                snack=0;inside=hot=false;hud.Invalidate();
                if(drop==DragDropEffects.None&&file.ClientRectangle.Contains(file.PointToClient(Cursor.Position)))Feed(n);
            };
        }
        hud.DragEnter+=delegate(object sender,DragEventArgs evt){inside=snack>0;evt.Effect=inside?DragDropEffects.Copy:DragDropEffects.None;};
        hud.DragOver+=delegate(object sender,DragEventArgs evt){var p=hud.PointToClient(new Point(evt.X,evt.Y));
            hot=inside&&Math.Pow(p.X-130,2)+Math.Pow(p.Y-130,2)<75*75;evt.Effect=hot?DragDropEffects.Copy:DragDropEffects.None;};
        hud.DragLeave+=delegate{inside=hot=false;hud.Invalidate();};
        hud.DragDrop+=delegate(object sender,DragEventArgs evt){if(hot&&snack>0){evt.Effect=DragDropEffects.Copy;Feed(snack);}inside=hot=false;};
        Btn("模拟 3 万 Token",475,449,148,39,delegate{Command(3,1);});
        Btn("模拟 15 万 Token",631,449,150,39,delegate{Command(3,2);});
        Caption("仅供试玩，不连接 USB，不操作文件。\n模拟器进度保留至窗口关闭。",475,525,329,61,14);
        sim_init();
        uint tick=unchecked(Now-5200);
        sim_tick(tick,1);sim_tick(tick+30,1);sim_tick(tick+5001,1);sim_tick(tick+5070,0);sim_tick(tick+5110,0);
        UpdateBoard();
        timer.Tick+=delegate{phase=(phase+1)%60;if(swallow>0||inside){if(swallow>0)swallow--;hud.Invalidate();}UpdateBoard();};
        timer.Start();
    }
    [STAThread] static int Main(string[] args)
    {
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        using(var form=new InkStudio()){
            if(args.Length==1&&args[0]=="--check")
            {
                if(form.state[1]!=1 || form.state[3]!=0)return 2;
                form.Feed(1);form.Command(3,1);form.Command(1,0);
                if(form.state[3]!=2 || form.state[5]!=1 || form.state[6]!=1)return 3;
                form.inside=form.hot=true;form.swallow=0;form.phase=5;
                form.Location=new Point(-24000,-24000);form.StartPosition=FormStartPosition.Manual;
                form.Show();form.timer.Stop();Application.DoEvents();
                using(var shot=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(shot,new Rectangle(Point.Empty,form.Size));shot.Save("InkStudio.png",ImageFormat.Png);
                    form.inside=form.hot=false;form.hud.Invalidate();Application.DoEvents();
                    form.hint.Text="拖动下方样例到浮窗中心，或直接点击。";
                    form.DrawToBitmap(shot,new Rectangle(Point.Empty,form.Size));shot.Save("InkStudio-normal.png",ImageFormat.Png);}
                form.Command(1,1);form.Command(1,0);return form.state[3]==7 ? 0 : 4;
            }
            Application.Run(form);
        }
        return 0;
    }
}
