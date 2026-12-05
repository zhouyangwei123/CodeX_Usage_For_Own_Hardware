using System;
using System.Linq;

namespace CodexToolsHost.Paper
{
    public sealed class EndOfDaySummary
    {
        public const string DefaultSignoff = "Let us go then U n I";
        private readonly long[] _hourlyTokens;

        public EndOfDaySummary(DateTimeOffset date, long todayInputTokens, long todayOutputTokens,
            int sessionCount, int peakHour, long[] hourlyTokens24, int? codex7dPercent = null,
            int? antigravity7dPercent = null, string signoffText = DefaultSignoff)
        {
            if (hourlyTokens24 == null || hourlyTokens24.Length != 24 || hourlyTokens24.Any(value => value < 0))
                throw new ArgumentException("Expected 24 nonnegative hourly token totals.", "hourlyTokens24");
            if (todayInputTokens < 0) throw new ArgumentOutOfRangeException("todayInputTokens");
            if (todayOutputTokens < 0) throw new ArgumentOutOfRangeException("todayOutputTokens");
            if (sessionCount < 0) throw new ArgumentOutOfRangeException("sessionCount");
            if (peakHour < -1 || peakHour > 23) throw new ArgumentOutOfRangeException("peakHour");

            Date = date;
            TodayInputTokens = todayInputTokens;
            TodayOutputTokens = todayOutputTokens;
            SessionCount = sessionCount;
            PeakHour = peakHour;
            _hourlyTokens = (long[])hourlyTokens24.Clone();
            Codex7dPercent = codex7dPercent;
            Antigravity7dPercent = antigravity7dPercent;
            SignoffText = PaperRender.NormalizeEndOfDaySignoff(signoffText);
        }

        public DateTimeOffset Date { get; private set; }
        public long TodayInputTokens { get; private set; }
        public long TodayOutputTokens { get; private set; }
        public decimal TodayTotalTokens { get { return (decimal)TodayInputTokens + TodayOutputTokens; } }
        public int SessionCount { get; private set; }
        public int PeakHour { get; private set; }
        public long[] HourlyTokens24 { get { return (long[])_hourlyTokens.Clone(); } }
        public int? Codex7dPercent { get; private set; }
        public int? Antigravity7dPercent { get; private set; }
        public string SignoffText { get; private set; }
    }
}
