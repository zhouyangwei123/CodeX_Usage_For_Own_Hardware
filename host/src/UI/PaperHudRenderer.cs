using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;
using CodexToolsHost.Model;
using CodexToolsHost.Paper;
using CodexToolsHost.Quota;

namespace CodexToolsHost.UI
{
    internal static class PaperHudRenderer
    {
        private const int Border = 2;
        private const int FooterGap = 4;
        private const int FooterHeight = 38;

        internal static Size WindowSize(int pixels)
        {
            int side = pixels + Border * 2;
            return new Size(side, side + FooterGap + FooterHeight);
        }

        internal static Rectangle PanelBounds(Size windowSize)
        {
            return new Rectangle(0, 0, windowSize.Width, windowSize.Width);
        }

        internal static Bitmap Render(Size size, byte[] pixels, string message, QuotaSnapshot quota, AntigravityQuota gemini)
        {
            var frame = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            using (var graphics = Graphics.FromImage(frame))
            {
                Rectangle panelBounds = PanelBounds(size);
                graphics.Clear(Color.Transparent);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle edge = Rectangle.Inflate(panelBounds, -1, -1);
                using (var surround = QuotaHudRenderer.RoundedRectangle(edge, 4))
                using (var fill = new SolidBrush(Color.FromArgb(205, 207, 207)))
                    graphics.FillPath(fill, surround);
                graphics.SmoothingMode = SmoothingMode.None;
                var screen = Rectangle.Inflate(panelBounds, -Border, -Border);
                graphics.FillRectangle(Brushes.White, screen);
                if (pixels != null)
                {
                    using (var panel = PaperRender.Preview(pixels))
                    {
                        if (screen.Size == panel.Size)
                        {
                            graphics.DrawImageUnscaled(panel, screen.Location);
                        }
                        else
                        {
                            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                            graphics.PixelOffsetMode = PixelOffsetMode.Half;
                            graphics.DrawImage(panel, screen, 0, 0, PaperRender.Size, PaperRender.Size,
                                GraphicsUnit.Pixel);
                        }
                    }
                }
                else
                {
                    TextRenderer.DrawText(graphics, message ?? "", SystemFonts.MessageBoxFont,
                        Rectangle.Inflate(screen, -12, -12), Color.Black,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                }
                DrawQuotaFooter(graphics, panelBounds, quota, gemini);
            }
            return frame;
        }

        private static void DrawQuotaFooter(Graphics graphics, Rectangle panelBounds, QuotaSnapshot quota, AntigravityQuota gemini)
        {
            var box = new RectangleF(1, panelBounds.Bottom + FooterGap, panelBounds.Width - 2, FooterHeight - 1);
            graphics.PixelOffsetMode = PixelOffsetMode.Default;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            bool highContrast = SystemInformation.HighContrast;
            using (var path = QuotaHudRenderer.RoundedRectangle(box, 4))
            using (var paper = new SolidBrush(highContrast ? SystemColors.Window : Color.FromArgb(248, 248, 244)))
            using (var ink = new SolidBrush(highContrast ? SystemColors.WindowText : Color.FromArgb(33, 34, 31)))
            using (var font = new Font(SystemFonts.MessageBoxFont.FontFamily, 12f, GraphicsUnit.Pixel))
            using (var divider = new Pen(highContrast ? SystemColors.WindowText : Color.FromArgb(221, 221, 215)))
            using (var alignment = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                graphics.FillPath(paper, path);
                var codexRow = new RectangleF(box.X + 8, box.Y + 1, box.Width - 16, 17);
                var geminiRow = new RectangleF(codexRow.X, codexRow.Bottom + 1, codexRow.Width, 17);
                graphics.DrawLine(divider, codexRow.Left, codexRow.Bottom, codexRow.Right, codexRow.Bottom);
                graphics.DrawString("Codex", font, ink, codexRow, alignment);
                graphics.DrawString("Gemini", font, ink, geminiRow, alignment);
                alignment.Alignment = StringAlignment.Far;
                graphics.DrawString(FormatCodexQuota(quota), font, ink, codexRow, alignment);
                graphics.DrawString(AntigravityQuota.FormatHudWindows(gemini, false), font, ink, geminiRow, alignment);
            }
        }

        internal static string FormatCodexQuota(QuotaSnapshot quota)
        {
            const int weeklyMinutes = 7 * 24 * 60;
            if (quota == null || quota.IsStale) return "7d —";
            int? remaining = quota.PrimaryWindowMinutes == weeklyMinutes ? quota.PrimaryRemainingPercent :
                quota.SecondaryWindowMinutes == weeklyMinutes ? quota.SecondaryRemainingPercent : null;
            return remaining.HasValue ? "7d " + remaining.Value + "%" : "7d —";
        }

    }
}
