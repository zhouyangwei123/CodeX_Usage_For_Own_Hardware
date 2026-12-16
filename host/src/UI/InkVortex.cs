using System;
using System.Drawing;

namespace CodexToolsHost.UI
{
    internal static class InkVortex
    {
        // A discrete 55x55 sprite field. Spiral arms are recalculated on the pixel grid.
        internal static void Paint(Graphics g,Rectangle area,int frame,bool hot,int swallow)
        {
            int step=Math.Max(1,Math.Min(area.Width,area.Height)/56);
            int cx=area.Width/2-step/2,cy=area.Height/2-step/2;
            var old=g.Save();g.SetClip(area);
            using(var shade=new SolidBrush(Color.FromArgb(196,16,17,24)))
            using(var glow=new SolidBrush(hot?Color.FromArgb(255,190,67):Color.FromArgb(207,214,223)))
            using(var edge=new SolidBrush(Color.FromArgb(245,245,224)))
            {
                g.FillRectangle(shade,area);
                double scale=swallow>0?Math.Min(1.0,swallow/7.0):1.0;
                for(int y=-27;y<=27;y++)for(int x=-27;x<=27;x++)
                {
                    double d=Math.Sqrt(x*x+y*y)/scale;
                    if(d>27)continue;
                    double theta=Math.Atan2(y,x);
                    double spiral=Math.Sin(3*theta+0.47*d-frame*Math.PI/10);
                    double orbit=Math.Sqrt(0.95*x*x+9*(y+x*.29)*(y+x*.29))/scale;
                    Brush b=null;
                    if(d<12)b=Brushes.Black;
                    else if(d<13.4)b=edge;
                    else if(d<15)b=glow;
                    else if(spiral>.45 && d<24)b=spiral>.85?edge:glow;
                    else if(((x*31+y*73+frame*7)&63)==0)b=edge;
                    if((y+x*.29>0 || d>13) && orbit>22 && orbit<26)b=orbit>24?glow:edge;
                    if(b!=null)g.FillRectangle(b,cx+x*step,cy+y*step,step,step);
                }
                if(swallow>0)
                {
                    int n=Math.Max(1,step*swallow/8);
                    g.FillRectangle(edge,cx-4*n,cy-5*n,8*n,10*n);
                    for(int j=0;j<3;j++)g.FillRectangle(Brushes.Black,cx-2*n,cy+(2*j-2)*n,4*n,n);
                }
            }
            g.Restore(old);
        }
    }
}
