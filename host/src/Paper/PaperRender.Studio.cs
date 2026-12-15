using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CodexToolsHost.Model;
using CodexToolsHost.Quota;
using CodexToolsHost.Usage;

namespace CodexToolsHost.Paper
{
    public static partial class PaperRender
    {
        private const int StudioLeft = 8, StudioRight = 192;
        private static readonly string[] CompactUnits = { "", "K", "M", "B", "T", "Q", "E" };
        private static readonly Lazy<byte[]> WeChatQrFrame = new Lazy<byte[]>(LoadWeChatQr);

        public static byte[] WeChatQr()
        {
            return WeChatQr("", DateTimeOffset.Now);
        }

        public static byte[] WeChatQr(string phone, DateTimeOffset now)
        {
            var page = new Canvas();
            Array.Copy(WeChatQrFrame.Value, page.Bytes, ByteCount);
            phone = AppConfig.FilterPaperQrPhone(phone).Trim();
            const int footerY = 180;
            if (phone.Length == 0)
                CenterMediumText(Time(now, "yyyy/MM/dd"), 100, footerY, page.Dot);
            else
            {
                // Phone glyphs advance at most 7 px. Even 20 digits leave at least
                // 8 px between the phone and the right-aligned date.
                PaperPixelFont.DrawMedium(phone, 10, footerY, page.Dot);
                RightMediumText(page, Time(now, "MM/dd"), 190, footerY);
            }
            return page.Bytes;
        }

        private static byte[] LoadWeChatQr()
        {
            using (var stream = typeof(PaperRender).Assembly.GetManifestResourceStream("CodexToolsHost.Paper.WeChatQr"))
            {
                if (stream == null || stream.Length != ByteCount)
                    throw new InvalidDataException("微信二维码资源必须恰好为 5000 字节。");
                using (var reader = new BinaryReader(stream))
                {
                    byte[] pixels = reader.ReadBytes(ByteCount);
                    if (pixels.Length != ByteCount) throw new EndOfStreamException("微信二维码资源读取不完整。");
                    return pixels;
                }
            }
        }

        public static byte[] QuotaDual(QuotaSnapshot codex, AntigravityQuota antigravity, DateTimeOffset now,
            bool showReset = true)
        {
            return QuotaDual(codex, antigravity, now, showReset, null);
        }

        public static byte[] QuotaDual(QuotaSnapshot codex, AntigravityQuota antigravity, DateTimeOffset now,
            bool showReset, UsageReport usage)
        {
            codex = codex ?? QuotaSnapshot.EmptyStale();
            var page = new Canvas();
            page.Text("AI 额度", StudioLeft, 2, bold: true);
            RightMediumText(page, Time(now, "MM/dd"), StudioRight, 4);
            StudioRule(page, 21);
            StudioRule(page, 22);

            DrawCodexCard(page, CodexWeeklyWindow(codex), showReset, usage, now);
            DashedRule(page, 109);
            DrawQuotaCard(page, "ANTIGRAVITY", 92, 115,
                antigravity == null ? new QuotaWindow() : new QuotaWindow(PercentPoints(antigravity.FiveHourFraction), antigravity.FiveHourResetsAt),
                antigravity == null ? new QuotaWindow() : new QuotaWindow(PercentPoints(antigravity.WeeklyFraction), antigravity.WeeklyResetsAt),
                showReset);
            return page.Bytes;
        }

        private static void DrawCodexCard(Canvas page, QuotaWindow weekly, bool showReset, UsageReport usage, DateTimeOffset now)
        {
            Capsule(page, "CODEX", StudioLeft, 27, 56, 17);
            if (weekly.Remaining < 20) DrawQuotaWarning(page, weekly, 27);
            else RightPixelText(page, "7D " + weekly.Text, StudioRight, 27, 2);
            DrawQuotaRow(page, weekly, 54, false, showReset);

            var daily = DailyTotals(usage != null && !usage.IsImported ? usage : null, now);
            decimal today = TokensOn(daily, now.LocalDateTime.Date);
            bool hasActivitySource = usage != null && !usage.IsImported && usage.ActivitySourceAvailable;
            bool hasRate = hasActivitySource && !usage.ScanFailed && usage.FilesPending == 0 &&
                now - usage.UpdatedAt <= TimeSpan.FromSeconds(UsageActivity.StaleAfterSeconds);
            string day = today > 0 || hasRate ? CompactUsage(today, 2) : "--";
            string rate = "--";
            if (hasRate)
            {
                DateTimeOffset end;
                decimal perMinute = ClosedBuckets(usage, now, out end).Sum(tokens => (decimal)tokens) / 60m;
                rate = CompactUsage(perMinute, 1) + "/M";
            }
            PaperPixelFont.DrawMedium((usage != null && usage.ExcludesCache ? "NET " : "DAY ") + day, StudioLeft, 82, page.Dot);
            RightMediumText(page, "1H " + rate, StudioRight, 82);
        }

        public static byte[] TokenDetail(UsageReport report, DateTimeOffset now)
        {
            var page = new Canvas();
            bool net = report != null && report.ExcludesCache;
            bool ready = report != null && !report.IsImported && report.ActivitySourceAvailable &&
                !report.ScanFailed && report.FilesPending == 0 && report.UpdatedAt != default(DateTimeOffset);
            Capsule(page, "CODEX", 8, 7, 56, 19);
            RightMediumText(page, Time(now, "MM/dd"), 192, 10);
            StudioRule(page, 32);
            if (!ready)
            {
                CenterMediumText(report != null && report.FilesPending > 0 ? "SCANNING" : "NO DATA", 100, 93, page.Dot);
                return page.Bytes;
            }

            var day = UsageReport.Sum(report.Rows.Where(x => x.Day.Date == now.LocalDateTime.Date &&
                x.LastActivity <= now), "", "");
            decimal cache = day.CachedInputTokens;
            decimal raw = day.InputTokens + (net ? cache : 0);
            decimal hit = raw > 0 ? cache / raw : 0;
            page.Number(DetailCount(day.TotalTokens), 8, 42, 127, 31);
            RightMediumText(page, "DAY", 192, 40);
            RightMediumText(page, net ? "NET" : "RAW", 192, 60);
            DashedRule(page, 83);
            PaperPixelFont.DrawMedium("IN", 8, 93, page.Dot);
            PaperPixelFont.DrawMedium("OUT", 108, 93, page.Dot);
            page.Vertical(99, 92, 128);
            page.Number(DetailCount(day.InputTokens), 8, 111, 83, 18);
            page.Number(DetailCount(day.OutputTokens), 108, 111, 83, 18);

            PaperPixelFont.DrawMedium("CACHE", 8, 141, page.Dot);
            RightMediumText(page, raw == 0 ? "--" : (hit * 100).ToString("0.0", Invariant) + "%", 192, 141);
            Frame(page, 8, 159, 184, 9);
            int filled = (int)Math.Round(180 * hit);
            if (filled > 0) for (int y = 161; y <= 165; y++) page.Rule(10, 9 + filled, y);
            PaperPixelFont.DrawMedium(net ? "RAW" : "NET", 8, 178, page.Dot);
            RightMediumText(page, DetailCount(raw + day.OutputTokens - (net ? 0 : cache)), 192, 178);
            return page.Bytes;
        }

        private static string DetailCount(decimal value)
        {
            int unit = 0;
            while (value >= 999.995m && unit < CompactUnits.Length - 1) { value /= 1000; unit++; }
            return value.ToString("0.##", Invariant) + CompactUnits[unit];
        }

        private static string CompactUsage(decimal value, int decimalPlaces)
        {
            int unit = 0;
            while (value >= 999.5m && unit < CompactUnits.Length - 1) { value /= 1000; unit++; }
            int places = unit == 0 ? 0 : value < 10 ? decimalPlaces : value < 100 ? 1 : 0;
            return value.ToString(places > 0 ? "0." + new string('#', places) : "0", Invariant) + CompactUnits[unit];
        }

        private struct QuotaWindow
        {
            internal readonly decimal? Remaining;
            internal readonly DateTimeOffset? Reset;

            internal QuotaWindow(decimal? remaining, DateTimeOffset? reset)
            {
                Remaining = remaining.HasValue ? (decimal?)Math.Max(0m, Math.Min(100m, remaining.Value)) : null;
                Reset = reset;
            }

            internal string Text
            {
                get { return Remaining.HasValue ? RoundToInt(Remaining.Value).ToString(Invariant) + "%" : "--"; }
            }
        }

        internal static bool HasWeeklyCodexQuota(QuotaSnapshot quota)
        {
            return quota != null && !quota.IsStale && CodexWeeklyWindow(quota).Remaining.HasValue;
        }

        private static QuotaWindow CodexWeeklyWindow(QuotaSnapshot quota)
        {
            if (quota.PrimaryWindowMinutes == 10080 ||
                (!quota.PrimaryWindowMinutes.HasValue && quota.SecondaryWindowMinutes == 300))
                return new QuotaWindow(quota.PrimaryRemainingPercent, quota.PrimaryResetsAt);
            if (quota.SecondaryWindowMinutes == 10080 || !quota.SecondaryWindowMinutes.HasValue)
                return new QuotaWindow(quota.SecondaryRemainingPercent, quota.SecondaryResetsAt);
            return new QuotaWindow();
        }

        private static decimal PercentPoints(decimal fraction)
        {
            return Math.Max(0m, Math.Min(1m, fraction)) * 100m;
        }

        private static int RoundToInt(decimal value) { return (int)Math.Round(value, MidpointRounding.AwayFromZero); }

        private static void DrawQuotaCard(Canvas page, string name, int width, int top,
            QuotaWindow shortWindow, QuotaWindow longWindow, bool showReset)
        {
            Capsule(page, name, StudioLeft, top, width, 17);
            if (shortWindow.Remaining < 20 || longWindow.Remaining < 20)
                DrawQuotaWarning(page, longWindow, top);
            else RightPixelText(page, longWindow.Text, StudioRight, top, 2);
            DrawQuotaRow(page, shortWindow, top + 27, true, showReset);
            DrawQuotaRow(page, longWindow, top + 54, false, showReset);
        }

        private static void DrawQuotaWarning(Canvas page, QuotaWindow weekly, int top)
        {
            string text = "7D " + weekly.Text;
            int badgeRight = RightMediumText(page, text, StudioRight, top + 2) - 8;
            Capsule(page, "LOW", badgeRight - 30, top, 30, 17);
        }

        private static void DrawQuotaRow(Canvas page, QuotaWindow window, int y, bool shortWindow, bool showReset)
        {
            PaperPixelFont.DrawMedium(shortWindow ? "5H" : "7D", StudioLeft, y, page.Dot);
            const int barLeft = 28;
            int barWidth = showReset ? 54 : 104;
            Frame(page, barLeft, y, barWidth, PaperPixelFont.MediumHeight);
            int fill = RoundToInt((barWidth - 4) * window.Remaining.GetValueOrDefault() / 100);
            for (int row = 0; row < 9; row++)
                for (int col = 0; col < fill; col++)
                    if (!shortWindow || ((row + col) & 3) != 0) page.Dot(barLeft + 2 + col, y + 2 + row);
            RightMediumText(page, window.Text, showReset ? 124 : StudioRight, y);
            if (!showReset) return;
            PaperPixelIcons.Reset(129, y + 3, page.Dot);
            RightMediumText(page, window.Reset.HasValue ? Time(window.Reset.Value, shortWindow ? "HH:mm" : "MM/dd") : "--",
                StudioRight, y);
        }

        public static byte[] Heatmap(UsageReport report, DateTimeOffset now, string mode = "70d")
        {
            DateTime today = now.LocalDateTime.Date;
            var daily = DailyTotals(report, now);
            bool available = report != null && (report.ActivitySourceAvailable || daily.Count > 0);
            if (mode == "70d") return DailyHeatmap(daily, today, available);
            if (mode == "24h") return HourlyHeatmap(daily, HourlyTotals(report, now), today, available);
            throw new ArgumentException("Unknown heatmap mode.", "mode");
        }

        private static byte[] DailyHeatmap(Dictionary<DateTime, decimal> daily, DateTime today, bool available)
        {
            var page = new Canvas();
            page.Text("编码热力", StudioLeft, 2, bold: true);
            page.RightText("近10周", StudioRight, 2, bold: true);
            StudioRule(page, 21);
            StudioRule(page, 22);

            // Columns are local calendar weeks, Monday first. The current week's future cells stay open.
            int todayRow = ((int)today.DayOfWeek + 6) % 7;
            DateTime start = today.AddDays(-63 - todayRow);
            decimal[] values = Enumerable.Range(0, 70).Select(i => TokensOn(daily, start.AddDays(i))).ToArray();
            var scale = new HeatScale(values);
            string[] weekdays = { "一", "三", "五", "日" };
            for (int i = 0; i < weekdays.Length; i++) page.Text(weekdays[i], StudioLeft, 27 + i * 32, bold: true);
            for (int i = 0; i < values.Length; i++)
            {
                int x = 28 + i / 7 * 16, y = 28 + i % 7 * 16;
                int level = scale.Level(values[i]);
                if (i == 63 + todayRow)
                {
                    // The white inset keeps the outer ring separate at every fill level.
                    Frame(page, x - 1, y - 1, 16, 16);
                    HeatCell(page, x + 1, y + 1, 12, 12, level);
                }
                else HeatCell(page, x, y, 14, 14, level);
            }

            page.Text("少", 45, 144, bold: true);
            for (int level = 0; level <= 4; level++) HeatCell(page, 65 + level * 14, 147, 9, 9, level);
            page.Text("多", 135, 144, bold: true);
            StudioRule(page, 164);
            int streak = 0;
            DateTime day = today;
            while (TokensOn(daily, day) > 0) { streak++; day = day.AddDays(-1); }
            decimal week = Enumerable.Range(0, 7).Sum(i => TokensOn(daily, today.AddDays(-i)));
            page.Text("连签", StudioLeft, 174, bold: true);
            string count = available ? streak.ToString(Invariant) : "--";
            PaperPixelFont.Draw(count, 42, 178, 1, page.Dot);
            page.Text("天", 44 + PaperPixelFont.Measure(count, 1), 174, bold: true);
            RightMetrics(page, "周", available ? Compact(week) : "--", "今",
                available ? Compact(TokensOn(daily, today)) : "--", 174);
            return page.Bytes;
        }

        private static byte[] HourlyHeatmap(Dictionary<DateTime, decimal> daily, decimal[] hourly, DateTime today, bool available)
        {
            var page = new Canvas();
            page.Text("今日活跃", StudioLeft, 2, bold: true);
            RightPixelText(page, today.ToString("MM/dd", Invariant), StudioRight, 6);
            StudioRule(page, 21);
            StudioRule(page, 22);
            const int gridX = 50, step = 12;
            PaperPixelFont.Draw("0", gridX + 2, 29, 1, page.Dot);
            PaperPixelFont.Draw("6", gridX + 6 * step + 2, 29, 1, page.Dot);
            RightPixelText(page, "11", gridX + 11 * step + 9, 29);
            PaperPixelFont.Draw("00-11", StudioLeft, 49, 1, page.Dot);
            PaperPixelFont.Draw("12-23", StudioLeft, 72, 1, page.Dot);
            var scale = new HeatScale(hourly);
            for (int i = 0; i < hourly.Length; i++)
                HeatCell(page, gridX + i % 12 * step, 46 + i / 12 * 23, 9, 15, scale.Level(hourly[i]));

            DashedRule(page, 92);
            decimal[] trend = Enumerable.Range(0, 14).Select(i => TokensOn(daily, today.AddDays(i - 13))).ToArray();
            const int baseline = 155, chartHeight = 55;
            decimal max = trend.Max();
            for (int i = 0; i < trend.Length; i++)
            {
                if (trend[i] <= 0) continue;
                int height = Math.Max(1, (int)Math.Round(chartHeight * (trend[i] / max)));
                FillTone(page, 11 + i * 13, baseline - height, 9, height, i == 13 ? 4 : 2);
            }
            StudioRule(page, baseline);
            StudioRule(page, 164);
            page.Text("峰值", StudioLeft, 174, bold: true);
            decimal peak = hourly.Max();
            string hour = peak > 0 ? Array.IndexOf(hourly, peak).ToString("00", Invariant) : "--";
            PaperPixelFont.Draw(hour, 42, 178, 1, page.Dot);
            page.Text("时", 44 + PaperPixelFont.Measure(hour, 1), 174, bold: true);
            string total = (available ? Compact(TokensOn(daily, today)) : "--") + " TOKENS";
            RightPixelText(page, total, StudioRight, 178);
            return page.Bytes;
        }

        private static Dictionary<DateTime, decimal> DailyTotals(UsageReport report, DateTimeOffset now)
        {
            var totals = new Dictionary<DateTime, decimal>();
            if (report == null || report.PeriodKind != "daily") return totals;
            if (report.Rows != null && report.Rows.Count > 0)
            {
                foreach (UsageRow row in report.Rows)
                    if (row != null && row.Day.Date <= now.LocalDateTime.Date && row.LastActivity <= now)
                        AddDailyTokens(totals, row.Day.Date, (decimal)row.InputTokens + row.OutputTokens);
            }
            else if (report.RecentActivity != null)
            {
                foreach (UsageActivityEvent item in report.RecentActivity)
                    if (item != null && item.Time <= now)
                        AddDailyTokens(totals, item.Time.LocalDateTime.Date, (decimal)item.InputTokens + item.OutputTokens);
            }
            return totals;
        }

        private static void AddDailyTokens(Dictionary<DateTime, decimal> totals, DateTime day, decimal tokens)
        {
            if (tokens > 0) totals[day] = TokensOn(totals, day) + tokens;
        }

        private static decimal TokensOn(Dictionary<DateTime, decimal> daily, DateTime day)
        {
            decimal total;
            return daily.TryGetValue(day, out total) ? total : 0;
        }

        private static decimal[] HourlyTotals(UsageReport report, DateTimeOffset now)
        {
            var values = new decimal[24];
            if (report == null) return values;
            DateTime today = now.LocalDateTime.Date;
            if (report.TodayHourlyTokens != null && report.UpdatedAt <= now && report.UpdatedAt.LocalDateTime.Date == today)
            {
                report.TodayHourlyTokens.CopyTo(values, 0);
                return values;
            }
            if (report.RecentActivity != null)
                foreach (UsageActivityEvent item in report.RecentActivity)
                    if (item != null && item.Time <= now && item.Time.LocalDateTime.Date == today)
                        values[item.Time.LocalDateTime.Hour] += (decimal)item.InputTokens + item.OutputTokens;
            return values;
        }

        private sealed class HeatScale
        {
            private readonly decimal _p25, _p50, _p75, _p90;

            internal HeatScale(decimal[] values)
            {
                decimal[] nonzero = values.Where(value => value > 0).OrderBy(value => value).ToArray();
                if (nonzero.Length == 0) return;
                _p25 = Percentile(nonzero, 0.25m);
                _p50 = Percentile(nonzero, 0.50m);
                _p75 = Percentile(nonzero, 0.75m);
                _p90 = Percentile(nonzero, 0.90m);
            }

            private static decimal Percentile(decimal[] values, decimal fraction)
            {
                decimal rank = fraction * (values.Length - 1);
                int lower = (int)rank, upper = (int)Math.Ceiling(rank);
                return values[lower] + (rank - lower) * (values[upper] - values[lower]);
            }

            internal int Level(decimal tokens)
            {
                if (tokens <= 0) return 0;
                if (tokens <= 1000 || tokens < _p25) return 1;
                if (tokens <= 10000 || tokens < _p50) return 2;
                // Flat samples retain visible texture. A solid cell denotes a distinct high outlier.
                return tokens >= 50000 && tokens >= _p90 && tokens > _p75 ? 4 : 3;
            }
        }

        private static string Compact(decimal value, int decimalPlaces = 1)
        {
            int unit = 0;
            while (value >= 999.5m && unit < CompactUnits.Length - 1) { value /= 1000; unit++; }
            return value.ToString(unit > 0 && value < 10 ? "0." + new string('#', decimalPlaces) : "0", Invariant) + CompactUnits[unit];
        }

        private static void RightMetrics(Canvas page, string leftLabel, string leftValue, string rightLabel, string rightValue, int y)
        {
            int x = StudioRight - PaperPixelFont.Measure(rightValue, 1) - 18;
            page.Text(rightLabel, x, y, bold: true);
            PaperPixelFont.Draw(rightValue, x + 18, y + 4, 1, page.Dot);
            x -= PaperPixelFont.Measure(leftValue, 1) + 24;
            page.Text(leftLabel, x, y, bold: true);
            PaperPixelFont.Draw(leftValue, x + 18, y + 4, 1, page.Dot);
        }

        private static void StudioRule(Canvas page, int y) { page.Rule(StudioLeft, StudioRight - 1, y); }

        private static void DashedRule(Canvas page, int y)
        {
            for (int x = StudioLeft; x < StudioRight; x++)
                if ((x - StudioLeft) % 6 < 3) page.Dot(x, y);
        }

        private static void RightPixelText(Canvas page, string text, int right, int y, int scale = 1)
        {
            PaperPixelFont.Draw(text, right - PaperPixelFont.Measure(text, scale), y, scale, page.Dot);
        }

        private static int RightMediumText(Canvas page, string text, int right, int y)
        {
            int left = right - PaperPixelFont.MeasureMedium(text);
            PaperPixelFont.DrawMedium(text, left, y, page.Dot);
            return left;
        }

        private static void CenterMediumText(string text, int center, int y, Action<int, int> dot)
        {
            PaperPixelFont.DrawMedium(text, center - PaperPixelFont.MeasureMedium(text) / 2, y, dot);
        }

        private static void Capsule(Canvas page, string label, int x, int y, int width, int height)
        {
            FillCapsule(page, x, y, width, height);
            CenterMediumText(label, x + width / 2, y + (height - PaperPixelFont.MediumHeight) / 2, page.WhiteDot);
        }

        private static void FillCapsule(Canvas page, int x, int y, int width, int height)
        {
            for (int row = 0; row < height; row++)
            {
                int inset = Math.Max(0, 3 - Math.Min(row, height - row - 1));
                page.Rule(x + inset, x + width - 1 - inset, y + row);
            }
        }

        private static void Frame(Canvas page, int x, int y, int width, int height)
        {
            page.Rule(x, x + width - 1, y);
            page.Rule(x, x + width - 1, y + height - 1);
            page.Vertical(x, y + 1, y + height - 2);
            page.Vertical(x + width - 1, y + 1, y + height - 2);
        }

        private static void HeatCell(Canvas page, int x, int y, int width, int height, int level)
        {
            if (level == 0) Frame(page, x, y, width, height);
            else FillTone(page, x, y, width, height, level);
        }

        private static void FillTone(Canvas page, int x, int y, int width, int height, int level)
        {
            // 2x2 Bayer order, anchored to each block.
            for (int row = 0; row < height; row++)
                for (int col = 0; col < width; col++)
                    if ((((row & 1) ^ (col & 1)) * 2 + (row & 1)) < level)
                        page.Dot(x + col, y + row);
        }
    }
}
