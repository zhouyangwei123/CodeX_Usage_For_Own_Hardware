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
                throw new ArgumentException("统计页页脚最多容纳 120 个 UTF-8 字节。", "text");
            if (!UseMediumSignoff(value))
            {
                if (value.Any(character => char.IsControl(character) || !HasGlyph(character)))
                    throw new ArgumentException("统计页页脚含有字体不支持的字符，请使用单行文字。", "text");
                if (TextWidth(value) > SignoffWidth)
                    throw new ArgumentException("统计页页脚超出一行 172 像素的宽度。", "text");
            }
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
            var weekly = codex == null ? null : CodexWeeklyWindow(codex).Remaining;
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
            for (int x = 6; x < 194; x++)
            {
                int phase = (x - 6) % 6;
                int tooth = Math.Min(phase, 5 - phase);
                page.Dot(x, 4 - tooth);
                page.Dot(x, 194 + tooth);
            }
            for (int x = 6; x < 8; x++) page.Vertical(x, 4, 194);
            for (int x = 192; x < 194; x++) page.Vertical(x, 4, 194);
            DrawReceiptRow(page, "STATS", Time(summary.Date, "MM/dd"), 8);
            DashedRule(page, 23);
            PaperPixelFont.DrawMedium("TOTAL", 14, 31, page.Dot);
            RightPixelText(page, CompactUsage(summary.TodayTotalTokens, 2), 186, 29, 2);
            DrawReceiptRow(page, "IN/OUT", CompactUsage(summary.TodayInputTokens, 2) + "/" +
                CompactUsage(summary.TodayOutputTokens, 2), 52);
            DrawReceiptRow(page, "SES/PK", summary.SessionCount.ToString(Invariant) + " / " + PeakText(summary), 71);
            DrawReceiptRow(page, "CDX/AGY", QuotaText(summary.Codex7dPercent) + " / " +
                QuotaText(summary.Antigravity7dPercent), 90);
            DashedRule(page, 109);
            DrawRhythm(page, summary.HourlyTokens24, 138, 22);
            DashedRule(page, 158);
            DrawSignoff(page, summary.SignoffText, 170, false);
        }

        private static void DrawReceiptRow(Canvas page, string label, string value, int y)
        {
            PaperPixelFont.DrawMedium(label, 14, y, page.Dot);
            RightMediumText(page, value, 186, y);
        }

        private static void DrawDaily(Canvas page, EndOfDaySummary summary)
        {
            page.Text("今日统计", 12, 11, bold: true);
            PaperPixelFont.DrawMedium(Time(summary.Date, "MM/dd"), 90, 13, page.Dot);
            PaperPixelIcons.CrescentAndStars(168, 9, page.Dot);
            StudioRule(page, 36);
            StudioRule(page, 37);
            page.Number(CompactUsage(summary.TodayTotalTokens, 2), 12, 43, 121, 28);
            RightMediumText(page, "TOKENS", 188, 57);
            DrawDailyMetric(page, "入", CompactUsage(summary.TodayInputTokens, 2), 12, 77);
            DrawDailyMetric(page, "出", CompactUsage(summary.TodayOutputTokens, 2), 104, 77);
            DrawRhythm(page, summary.HourlyTokens24, 126, 27);
            DrawDailyMetric(page, "会话", CompactUsage(summary.SessionCount, 2), 12, 140);
            DrawDailyMetric(page, "峰值", PeakText(summary), 104, 140);
            CenterMediumText("CDX " + QuotaText(summary.Codex7dPercent) + "   AGY " + QuotaText(summary.Antigravity7dPercent),
                100, 158, page.Dot);
            FillCapsule(page, 8, 174, 184, 22);
            DrawSignoff(page, summary.SignoffText, 178, true);
        }

        private static void DrawRhythm(Canvas page, long[] hourly, int baseline, int height)
        {
            const int barLeft = 17, barWidth = 11, step = 14;
            long max = hourly.Skip(9).Take(12).Max();
            for (int i = 0; i < 12; i++)
            {
                long tokens = hourly[i + 9];
                if (tokens == 0) continue;
                int bar = Math.Max(1, (int)Math.Round(height * (decimal)tokens / max));
                FillTone(page, barLeft + i * step, baseline - bar, barWidth, bar, 4);
            }
            page.Rule(14, 185, baseline);
            PaperPixelFont.Draw("09", barLeft, baseline + 3, 1, page.Dot);
            PaperPixelFont.Draw("15", barLeft + 6 * step, baseline + 3, 1, page.Dot);
            PaperPixelFont.Draw("20", barLeft + 11 * step, baseline + 3, 1, page.Dot);
        }

        private static void DrawDailyMetric(Canvas page, string label, string value, int x, int y)
        {
            page.Text(label, x, y, bold: true);
            PaperPixelFont.DrawMedium(value, x + TextWidth(label) + 2, y + 2, page.Dot);
        }

        private static string PeakText(EndOfDaySummary summary)
        {
            return summary.PeakHour < 0 ? "--" : summary.PeakHour.ToString("00", Invariant) + "H";
        }

        private static string QuotaText(int? percent)
        {
            return percent.HasValue ? Math.Max(0, Math.Min(100, percent.Value)).ToString(Invariant) + "%" : "--";
        }

        private static int TextWidth(string text) { return text.Sum(character => GlyphFor(character).Width); }

        private static bool UseMediumSignoff(string text)
        {
            // Round16 also preserves existing footers that fit only in the older font.
            return text.All(PaperPixelFont.HasMediumGlyph) && PaperPixelFont.MeasureMedium(text) <= SignoffWidth;
        }

        private static void DrawSignoff(Canvas page, string text, int y, bool white)
        {
            if (UseMediumSignoff(text))
                CenterMediumText(text, 100, y, white ? (Action<int, int>)page.WhiteDot : page.Dot);
            else
                page.Text(text, 100 - TextWidth(text) / 2, y - 2, white: white, bold: !white);
        }
    }
}
