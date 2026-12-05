using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using CodexToolsHost.Model;
using CodexToolsHost.Quota;
using CodexToolsHost.Usage;

namespace CodexToolsHost.Paper
{
    public static partial class PaperRender
    {
        private const int SignoffWidth = 172;

        public static string ValidateEndOfDaySignoff(string text)
        {
            string value = string.IsNullOrWhiteSpace(text) ? EndOfDaySummary.DefaultSignoff : text.Trim();
            if (Encoding.UTF8.GetByteCount(value) > StartupTextMaxBytes)
                throw new ArgumentException("收工签名最多容纳 120 个 UTF-8 字节。", "text");
            if (value.Any(character => char.IsControl(character) || !HasGlyph(character)))
                throw new ArgumentException("收工签名含有圆体不支持的字符，请使用单行文字。", "text");
            if (TextWidth(value) > SignoffWidth)
                throw new ArgumentException("收工签名超出一行 172 像素的宽度。", "text");
            return value;
        }

        internal static string NormalizeEndOfDaySignoff(string text)
        {
            try { return ValidateEndOfDaySignoff(text); }
            catch (ArgumentException) { return EndOfDaySummary.DefaultSignoff; }
        }

        internal static EndOfDaySummary SummarizeDay(UsageReport report, QuotaSnapshot codex,
            AntigravityQuota antigravity, DateTimeOffset now, string signoff)
        {
            long input = 0, output = 0;
            var sessions = new HashSet<string>(StringComparer.Ordinal);
            // Use the day's canonical rows for totals and sessions, and the scanner's full-day
            // histogram for the chart. RecentActivity only retains just over one hour.
            if (report != null && !report.IsImported && report.PeriodKind == "daily")
            {
                foreach (var row in report.Rows)
                {
                    if (row == null || row.Day.Date != now.LocalDateTime.Date || row.LastActivity > now ||
                        (row.InputTokens <= 0 && row.OutputTokens <= 0)) continue;
                    input = AddTokens(input, row.InputTokens);
                    output = AddTokens(output, row.OutputTokens);
                    if (!string.IsNullOrEmpty(row.SessionId)) sessions.Add(row.SessionId);
                }
                if (report.Rows.Count == 0 && report.RecentActivity != null)
                    foreach (var item in report.RecentActivity)
                    {
                        if (item == null || item.Time > now || item.Time.LocalDateTime.Date != now.LocalDateTime.Date) continue;
                        input = AddTokens(input, item.InputTokens);
                        output = AddTokens(output, item.OutputTokens);
                    }
            }
            var hourly = HourlyTotals(report != null && !report.IsImported ? report : null, now);
            decimal peak = hourly.Max();
            var weekly = codex == null ? null : CodexWindow(codex, 10080).Remaining;
            return new EndOfDaySummary(now, input, output, sessions.Count, peak > 0 ? Array.IndexOf(hourly, peak) : -1,
                hourly.Select(value => (long)Math.Max(0, Math.Min(long.MaxValue, value))).ToArray(),
                weekly.HasValue ? (int?)RoundToInt(weekly.Value) : null,
                antigravity == null ? null : (int?)RoundToInt(PercentPoints(antigravity.WeeklyFraction)), signoff);
        }

        private static long AddTokens(long total, long count)
        {
            return count <= 0 ? total : (long)Math.Min(long.MaxValue, (decimal)total + count);
        }

        public static byte[] EndOfDayStartup(EndOfDaySummary summary, string style = "receipt")
        {
            if (summary == null) throw new ArgumentNullException("summary");
            var page = new Canvas();
            if (style == "receipt") DrawReceipt(page, summary);
            else if (style == "daily") DrawDaily(page, summary);
            else throw new ArgumentException("Unknown end-of-day style.", "style");
            return page.Bytes;
        }

        private static void DrawReceipt(Canvas page, EndOfDaySummary summary)
        {
            for (int x = 8; x < 192; x++)
            {
                int tooth = Math.Min((x - 8) % 8, 7 - (x - 8) % 8);
                page.Dot(x, 4 + tooth);
                page.Dot(x, 195 - tooth);
            }
            for (int x = 8; x < 10; x++) page.Vertical(x, 4, 195);
            for (int x = 190; x < 192; x++) page.Vertical(x, 4, 195);
            CenterPixelText("CODING RECEIPT", 100, 11, page.Dot);
            DashedRule(page, 25);
            string[] labels = { "DATE", "TOTAL", "IN/OUT", "SESSIONS", "CDX / AGY" };
            string[] values = {
                Time(summary.Date, "yyyy-MM-dd"), Compact(summary.TodayTotalTokens, 2) + " TOK",
                Compact(summary.TodayInputTokens, 2) + " / " + Compact(summary.TodayOutputTokens, 2),
                summary.SessionCount.ToString(Invariant) + (summary.PeakHour < 0 ? "" : " (PEAK " + PeakText(summary) + "H)"),
                QuotaText(summary.Codex7dPercent) + " / " + QuotaText(summary.Antigravity7dPercent)
            };
            for (int i = 0; i < labels.Length; i++)
            {
                int y = 33 + i * 16;
                PaperPixelFont.Draw(labels[i], 15, y, 1, page.Dot);
                RightPixelText(page, values[i], 185, y);
            }
            DashedRule(page, 115);
            DrawRhythm(page, summary.HourlyTokens24, 14, 9, 152, 28);
            PaperPixelIcons.StampFrame(126, 121, 59, 41, page.Dot);
            CenterText(page, ReceiptStamp(summary), 155, 127);
            CenterPixelText("STAMP", 155, 146, page.Dot);
            CenterText(page, summary.SignoffText, 100, 171);
        }

        private static string ReceiptStamp(EndOfDaySummary summary)
        {
            if (summary.PeakHour >= 22 || (summary.PeakHour >= 0 && summary.PeakHour < 5)) return "夜猫";
            decimal total = summary.TodayTotalTokens;
            if (total >= 3000000) return "爆肝";
            if (total >= 1000000) return "高产";
            if (total >= 300000) return "专注";
            if (total >= 50000) return "稳健";
            return "轻码";
        }

        private static void DrawDaily(Canvas page, EndOfDaySummary summary)
        {
            page.Text("今日收工", 12, 11);
            PaperPixelFont.Draw(Time(summary.Date, "MM/dd"), 82, 15, 1, page.Dot);
            PaperPixelIcons.CrescentAndStars(168, 9, page.Dot);
            StudioRule(page, 36);
            StudioRule(page, 37);
            string total = Compact(summary.TodayTotalTokens, 2);
            int width = page.Number(total, 12, 43, 132, 28);
            PaperPixelFont.Draw("TOKENS", 21 + width, 59, 1, page.Dot);
            int x = DrawMetric(page, "入", Compact(summary.TodayInputTokens, 2), 12, 77);
            DrawMetric(page, "出", Compact(summary.TodayOutputTokens, 2), x + 11, 77);
            DrawRhythm(page, summary.HourlyTokens24, 18, 14, 126, 27);
            string sessions = "会话" + Compact(summary.SessionCount, 2) + "次";
            page.Text(sessions, 12, 140);
            page.RightText("峰值" + (summary.PeakHour < 0 ? "--" : PeakText(summary) + "时"), 188, 140);
            CenterPixelText("CDX " + QuotaText(summary.Codex7dPercent) + " AGY " + QuotaText(summary.Antigravity7dPercent),
                100, 159, page.Dot);
            FillCapsule(page, 8, 172, 184, 22);
            CenterText(page, summary.SignoffText, 100, 175, true);
        }

        private static void DrawRhythm(Canvas page, long[] hourly, int x, int step, int baseline, int height)
        {
            long max = hourly.Skip(9).Take(12).Max();
            for (int i = 0; i < 12; i++)
            {
                long tokens = hourly[i + 9];
                if (tokens == 0) continue;
                int bar = Math.Max(1, (int)Math.Round(height * (decimal)tokens / max));
                FillTone(page, x + i * step, baseline - bar, 7, bar, 4);
            }
            int right = x + 11 * step + 7;
            page.Rule(x, right - 1, baseline);
            PaperPixelFont.Draw("09", x, baseline + 3, 1, page.Dot);
            CenterPixelText("15", x + 6 * step + 3, baseline + 3, page.Dot);
            RightPixelText(page, "20", right, baseline + 3);
        }

        private static int DrawMetric(Canvas page, string label, string value, int x, int y)
        {
            page.Text(label, x, y);
            PaperPixelFont.Draw(value, x + 18, y + 4, 1, page.Dot);
            return x + 18 + PaperPixelFont.Measure(value, 1);
        }

        private static string PeakText(EndOfDaySummary summary) { return summary.PeakHour.ToString("00", Invariant); }

        private static string QuotaText(int? percent)
        {
            return percent.HasValue ? Math.Max(0, Math.Min(100, percent.Value)).ToString(Invariant) + "%" : "--";
        }

        private static int TextWidth(string text) { return text.Sum(character => GlyphFor(character).Width); }

        private static void CenterText(Canvas page, string text, int center, int y, bool white = false)
        {
            page.Text(text, center - TextWidth(text) / 2, y, white: white);
        }

        private static void CenterPixelText(string text, int center, int y, Action<int, int> pixel)
        {
            PaperPixelFont.Draw(text, center - PaperPixelFont.Measure(text, 1) / 2, y, 1, pixel);
        }
    }
}
