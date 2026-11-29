using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using CodexToolsHost.Model;
using CodexToolsHost.Usage;
using CodexToolsHost.Protocol;
using CodexToolsHost.Monitor;
using CodexToolsHost.Paper;
using CodexToolsHost.Quota;

namespace CodexToolsHost.UI
{
    internal sealed class HudStylePreview : Control
    {
        private readonly QuotaHudRenderer renderer = new QuotaHudRenderer();
        private readonly bool showGemini;
        private string style = "glass";
        private bool expanded = true;
        public string Style { get { return style; } set { style = value; Invalidate(); } }
        public bool ChartExpanded { get { return expanded; } set { expanded = value; Invalidate(); } }
        public HudStylePreview(bool showGemini)
        {
            this.showGemini = showGemini;
            DoubleBuffered = true; Height = 264; MinimumSize = new Size(330, 264);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var text = new SolidBrush(Color.FromArgb(75, 88, 106)))
                e.Graphics.DrawString("外观预览（演示数据）", Font, text, new PointF(0, 0));
            var quota = new QuotaSnapshot(68, 42, null, null, DateTimeOffset.UtcNow, false, 300, 10080, "");
            var gemini = new AntigravityQuota(.756m, .635m);
            if (style == "paper")
            {
                var pixels = PaperRender.Note("记录今天的想法\n整理桌面\n读十页书", DateTimeOffset.Now);
                using (var preview = PaperHudRenderer.Render(PaperHudRenderer.WindowSize(PaperRender.Size), pixels, null, quota, gemini))
                    e.Graphics.DrawImageUnscaled(preview, 0, 29);
                return;
            }
            var now = DateTimeOffset.UtcNow;
            var points = new List<UsageActivityPoint>();
            for (int i = 0; i <= 360; i++) points.Add(new UsageActivityPoint { Time = now.AddSeconds((i - 360) * 10),
                HasData = true, InputTokens = (long)(2600 + 1300 * Math.Sin(i * .075)), OutputTokens = (long)(650 + 500 * Math.Cos(i * .07)) });
            var activity = new UsageActivitySnapshot { AsOf = now, IsReady = true, Status = "正常", InputTokensPerMinute = 3200,
                OutputTokensPerMinute = 1000, HourTokens = 198000, Points = points.AsReadOnly() };
            var days = new List<AccountUsageDay>();
            for (int i = 0; i < 14; i++) days.Add(new AccountUsageDay { Date = DateTime.Today.AddDays(i - 14), Tokens = (long)(1800000 + 900000 * Math.Sin(i * .7)) });
            var account = new AccountUsageSnapshot { Days = days.AsReadOnly(), ObservedAt = now, LifetimeTokens = 128000000, Status = "演示数据" };
            var projection = new OledUsageProjector().Create(false, quota, activity, account, 678, true, false, false, now);
            bool pixel = style == "pixel";
            string geminiText = showGemini ? AntigravityQuota.FormatHudWindows(gemini, pixel) : null;
            Size canonical = QuotaHudRenderer.ActivityWindowSize(expanded, showGemini);
            using (var frame = pixel ? OledPixelRenderer.Render(new Size(272, OledPixelRenderer.LogicalSize(expanded, showGemini).Height * 2), projection,
                new PcMetricsSnapshot { SampledAtUtc = now, NetworkSpeedAvailable = true, NetworkUploadKiBPerSecond = 80, NetworkDownloadKiBPerSecond = 1234 }, expanded, geminiText)
                : renderer.RenderUsageFrame(new Size(315, (int)(canonical.Height * .75)), quota, style, 0, false,
                "CNY 6.78\r\n已更新 12:30", "↑80K ↓1.2M", false, true, false, SystemInformation.HighContrast, activity, expanded, projection, account, geminiText))
                e.Graphics.DrawImageUnscaled(frame, 0, 29);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (style == "paper") return;
            if (style == "pixel")
            { if (e.Button == MouseButtons.Left && new Rectangle(8, 29 + 8 + (expanded ? 112 : 40), 256, 16).Contains(e.Location)) ChartExpanded = !ChartExpanded; return; }
            var hit = QuotaHudRenderer.ActivityToggleBounds(showGemini);
            var scaled = new Rectangle((int)(hit.X * .75), 29 + (int)(hit.Y * .75), (int)(hit.Width * .75), (int)(hit.Height * .75));
            if (e.Button == MouseButtons.Left && scaled.Contains(e.Location)) ChartExpanded = !ChartExpanded;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) renderer.Dispose();
            base.Dispose(disposing);
        }
    }
}
