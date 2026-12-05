using System;
using System.Collections.Generic;
using CodexToolsHost.Model;

namespace CodexToolsHost.Paper
{
    public static partial class PaperRender
    {
        private const int WebLeft = 10, WebRight = 190, WebWidth = WebRight - WebLeft;

        internal static byte[] WebhookPlaceholder(int port = AppConfig.DefaultPaperHttpPort)
        {
            return WebhookCard("WEBHOOK", "等待推送", "http://127.0.0.1:" + port.ToString(Invariant), "info");
        }

        public static byte[] WebhookCard(string title, string body, string footer, string style = "info")
        {
            if (style != "info" && style != "alert") throw new ArgumentException("卡片 style 须为 info 或 alert。");
            bool alert = style == "alert";
            var page = WebhookHeader(string.IsNullOrWhiteSpace(title) ? (alert ? "ALERT" : "WEBHOOK") : title, alert);
            int y = 43;
            foreach (string line in WebhookLines(body, WebWidth - 8, 6))
            {
                WebhookText(page, line, WebLeft + 4, y);
                y += 20;
            }
            WebhookFooter(page, footer);
            return page.Bytes;
        }

        public static byte[] WebhookKeyValues(string title, IList<KeyValuePair<string, string>> items)
        {
            if (items == null || items.Count == 0 || items.Count > 6)
                throw new ArgumentException("键值模板须包含 1 至 6 项。");
            var page = WebhookHeader(title, false);
            int y = 37;
            foreach (var item in items)
            {
                int valueWidth = WebhookWidth(item.Value, 96);
                WebhookWidth(item.Key, 76);
                WebhookText(page, item.Key, WebLeft + 4, y);
                WebhookText(page, item.Value, WebRight - 4 - valueWidth, y);
                DashedRule(page, y + 19);
                y += 25;
            }
            return page.Bytes;
        }

        public static byte[] WebhookProgress(string title, int percent, string subtitle, string footer)
        {
            if (percent < 0 || percent > 100) throw new ArgumentException("percent 须在 0 至 100 之间。");
            var page = WebhookHeader(title, false);
            string value = percent.ToString(Invariant) + "%";
            PaperPixelFont.Draw(value, (Size - PaperPixelFont.Measure(value, 2)) / 2, 63, 2, page.Dot);
            const int barTop = 98, barBottom = 117;
            page.Rule(WebLeft, WebRight - 1, barTop);
            page.Rule(WebLeft, WebRight - 1, barBottom);
            page.Vertical(WebLeft, barTop, barBottom);
            page.Vertical(WebRight - 1, barTop, barBottom);
            int filled = (WebWidth - 4) * percent / 100;
            for (int y = barTop + 2; y < barBottom - 1; ++y)
                page.Rule(WebLeft + 2, WebLeft + 1 + filled, y);
            WebhookCentered(page, subtitle, 132);
            WebhookFooter(page, footer);
            return page.Bytes;
        }

        public static byte[] WebhookQr(string title, string data, string footer, string ec = "L")
        {
            var page = new Canvas();
            bool hasTitle = !string.IsNullOrWhiteSpace(title), hasFooter = !string.IsNullOrWhiteSpace(footer);
            int top = hasTitle ? 24 : 0, bottom = hasFooter ? 176 : Size;
            if (hasTitle) WebhookCentered(page, title, 3, round: true);
            if (hasFooter) WebhookCentered(page, footer, 181);

            bool[,] modules = PaperGraphics.QrModules(data, ec);
            int count = modules.GetLength(0);
            // Reserve four whole modules on all sides, including next to title and footer.
            int scale = (bottom - top) / (count + 8);
            int left = (Size - count * scale) / 2;
            int startY = top + (bottom - top - count * scale) / 2;
            for (int y = 0; y < count; ++y)
                for (int x = 0; x < count; ++x)
                    if (modules[x, y])
                        for (int dy = 0; dy < scale; ++dy)
                            page.Rule(left + x * scale, left + (x + 1) * scale - 1, startY + y * scale + dy);
            return page.Bytes;
        }

        private static Canvas WebhookHeader(string title, bool alert)
        {
            var page = new Canvas();
            WebhookWidth(title, WebWidth - 12);
            if (alert)
                for (int y = 6; y < 29; ++y) page.Rule(WebLeft, WebRight - 1, y);
            else
            {
                page.Rule(WebLeft, WebRight - 1, 26);
                page.Rule(WebLeft, WebRight - 1, 27);
            }
            WebhookText(page, title, WebLeft + 6, 9, white: alert);
            return page;
        }

        private static void WebhookFooter(Canvas page, string footer)
        {
            if (string.IsNullOrWhiteSpace(footer)) return;
            DashedRule(page, 169);
            WebhookCentered(page, footer, 177);
        }

        private static void WebhookCentered(Canvas page, string text, int y, bool round = false)
        {
            int width = WebhookWidth(text, WebWidth, round);
            WebhookText(page, text, (Size - width) / 2, y, round);
        }

        private static int WebhookWidth(string text, int limit, bool round = false)
        {
            int width = 0;
            foreach (char value in text ?? "")
            {
                width += WebhookAdvance(value, round);
                if (width > limit) throw new ArgumentException("推送文字超出一行可显示的宽度。");
            }
            return width;
        }

        private static int WebhookAdvance(char value, bool round)
        {
            if (char.IsControl(value)) throw new ArgumentException("推送文字含不可显示的控制字符。");
            if (!round && PaperPixelFont.HasGlyph(value)) return PaperPixelFont.Advance(value);
            return GlyphFor(value).Width;
        }

        private static void WebhookText(Canvas page, string text, int x, int y, bool round = false, bool white = false)
        {
            foreach (char value in text ?? "")
            {
                string glyph = value.ToString();
                if (!round && PaperPixelFont.HasGlyph(value))
                    PaperPixelFont.Draw(glyph, x, y + 4, 1, white ? (Action<int, int>)page.WhiteDot : page.Dot);
                else page.Text(glyph, x, y, white: white);
                x += WebhookAdvance(value, round);
            }
        }

        private static IEnumerable<string> WebhookLines(string body, int width, int rows)
        {
            string text = (body ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            int start = 0, advance = 0;
            for (int i = 0; i < text.Length; ++i)
            {
                bool newline = text[i] == '\n';
                int glyph = newline ? 0 : WebhookAdvance(text[i], false);
                if (newline || advance + glyph > width)
                {
                    if (rows-- == 0) throw new ArgumentException("卡片正文最多显示 6 行。");
                    yield return text.Substring(start, i - start);
                    start = newline ? i + 1 : i;
                    advance = 0;
                }
                advance += glyph;
            }
            if (start < text.Length)
            {
                if (rows == 0) throw new ArgumentException("卡片正文最多显示 6 行。");
                yield return text.Substring(start);
            }
        }
    }
}
