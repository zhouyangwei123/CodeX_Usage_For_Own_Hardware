using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CodexToolsHost.Core;
using CodexToolsHost.Model;
using CodexToolsHost.Paper;
using CodexToolsHost.Protocol;
using CodexToolsHost.Quota;
using CodexToolsHost.Tests;
using CodexToolsHost.Usage;

internal static class PaperHostTests
{
    internal static readonly DateTimeOffset SampleTime =
        new DateTimeOffset(2026, 11, 28, 13, 24, 0, TimeSpan.FromHours(8));
    internal const string SampleNote = "先测 USB 恢复\n核对设备与版本\n检查断电重连\n记录测试结果\n发给硬件小组\n确认六行排版无遮挡";

    internal static byte[][] ExamplePages()
    {
        DateTimeOffset now = SampleTime;
        var sampleQuota = new QuotaSnapshot(87, 68, now.AddHours(2), now.AddDays(3).Date.AddHours(9),
            now, false, 300, 10080, "");
        int[] thousands = { 0, 1, 4, 7, 9, 6, 2, 0, 2, 0, 1, 5, 8, 12, 10, 7, 4, 1, 0, 4 };
        var events = new List<UsageActivityEvent>();
        for (int i = 0; i < thousands.Length; i++)
            events.Add(Activity(now.AddHours(-1).AddMinutes(3 * i), 1000L * thousands[i], 0));
        return new[] {
            PaperRender.Quota(sampleQuota, now),
            PaperRender.Curve(Report(now, events), now),
            PaperRender.Note(SampleNote, now)
        };
    }

    private static void Set(object target, string property, object value)
    {
        target.GetType().GetProperty(property).SetValue(target, value, null);
    }

    private static UsageActivityEvent Activity(DateTimeOffset at, long input, long output)
    {
        var result = new UsageActivityEvent();
        Set(result, "Time", at);
        Set(result, "InputTokens", input);
        Set(result, "OutputTokens", output);
        return result;
    }

    private static UsageReport Report(DateTimeOffset at, List<UsageActivityEvent> events)
    {
        var result = new UsageReport();
        Set(result, "ActivitySourceAvailable", true);
        Set(result, "IsScanComplete", true);
        Set(result, "UpdatedAt", at);
        Set(result, "RecentActivity", events.AsReadOnly());
        return result;
    }

    private static void Check(bool pass, string name)
    {
        if (!pass) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    private static bool RejectsNote(string note, bool autoNumber = false)
    {
        try
        {
            typeof(PaperRender).GetMethod("Note", BindingFlags.Static | BindingFlags.NonPublic, null,
                new[] { typeof(string), typeof(DateTimeOffset), typeof(bool), typeof(bool) }, null)
                .Invoke(null, new object[] { note, SampleTime, true, autoNumber });
            return false;
        }
        catch (TargetInvocationException error)
        {
            if (error.InnerException is ArgumentException) return true;
            throw;
        }
    }

    public static int Main(string[] args)
    {
        Directory.CreateDirectory(args[0]);
        try
        {
            CheckDesktopActivity();
            CheckAntigravityActivity(args[0]);
            CheckAntigravityResets();
            CheckAntigravityService();
            CheckStudioFrames(Path.GetFullPath(Path.Combine(args[0], "..", "r02-previews")));
            CheckTokenDetail(Path.GetFullPath(Path.Combine(args[0], "..", "r02-previews")));
            CheckEndOfDayFrames(Path.GetFullPath(Path.Combine(args[0], "..", "r02-previews")));
            CheckStudioConfig(args[0]);
            CheckFullDayUsage(args[0]);
            CheckEmbeddedQr(Path.GetFullPath(Path.Combine(args[0], "..", "r02-previews")));
            CheckReleaseAssembly();
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.GetBaseException().Message);
            return 1;
        }
        var source = Report(SampleTime, new List<UsageActivityEvent> {
            Activity(SampleTime.AddHours(-1).AddSeconds(-1), 99, 99),
            Activity(SampleTime.AddHours(-1), 20, 3),
            Activity(SampleTime.AddMinutes(-57), 4, 2),
            Activity(SampleTime.AddMinutes(-1), 10, 1),
            Activity(SampleTime, 99, 4)
        });
        DateTimeOffset end;
        var buckets = PaperRender.ClosedBuckets(source, SampleTime.AddSeconds(179), out end);
        Check(buckets.Length == 20 && buckets[0] == 23 && buckets[1] == 6 &&
            buckets[19] == 11 && buckets.Sum() == 40 && end == SampleTime &&
            PaperRender.UpdateSeconds == 180, "twenty closed three-minute buckets and boundary samples");
        Check(PaperRender.Note(new string('便', 66), SampleTime).Length == 5000 &&
            RejectsNote(new string('便', 67)) && RejectsNote("a\nb\nc\nd\ne\nf\ng") &&
            RejectsNote("\uD83D\uDE00"), "16 px text wrapping and oversized or missing glyph detection");
        var renderNote = typeof(PaperRender).GetMethod("Note", BindingFlags.Static | BindingFlags.NonPublic, null,
            new[] { typeof(string), typeof(DateTimeOffset), typeof(bool), typeof(bool) }, null);
        byte[] numbered60 = (byte[])renderNote.Invoke(null, new object[] { new string('便', 60), SampleTime, false, true });
        byte[] numberedWrapped = (byte[])renderNote.Invoke(null, new object[] { "第一件超过十个字的事项测试\n\n第二项", SampleTime, false, true });
        byte[] numberedPreview = (byte[])renderNote.Invoke(null, new object[] { SampleNote, SampleTime, true, true });
        Check(numbered60.Length == 5000 && RejectsNote(new string('便', 61), true) && RejectsNote("1\n2\n3\n4\n5\n6\n7", true) &&
            numberedPreview.Length == 5000,
            "auto-numbered note supports 6 lines of 10 full-width glyphs and rejects overflow");
        using (Bitmap wrappedPreview = PaperRender.Preview(numberedWrapped))
        {
            Check(BlackPixels(wrappedPreview, 8, 39, 10, 13) > 0 &&
                BlackPixels(wrappedPreview, 8, 66, 10, 13) == 0 &&
                BlackPixels(wrappedPreview, 8, 93, 10, 13) == 0 &&
                BlackPixels(wrappedPreview, 8, 120, 10, 13) > 0,
                "auto-numbering marks only first lines of non-empty paragraphs and leaves blank lines unnumbered");
        }
        SaveStudioPreview(Path.GetFullPath(Path.Combine(args[0], "..", "r02-previews")), "note-numbered", numberedPreview);
        Check(PaperRender.Note("便签", SampleTime).SequenceEqual(PaperRender.Note("便签", SampleTime.AddSeconds(20))) &&
            !PaperRender.Note("便签", SampleTime).SequenceEqual(PaperRender.Note("便签", SampleTime.AddMinutes(1))),
            "note header records sync minute");
        Check(PaperClient.Crc32(System.Text.Encoding.ASCII.GetBytes("123456789")) == 0xcbf43926u, "image CRC-32 reference");
        byte[] startup = PaperRender.Startup(PaperRender.DefaultStartupText);
        byte[] customStartup = PaperRender.Startup("午后\n继续向前");
        Check(startup.Length == PaperRender.ByteCount && customStartup.Length == startup.Length &&
            startup.Any(value => value != 255) && !startup.SequenceEqual(customStartup) &&
            startup.SequenceEqual(PaperRender.Startup(PaperRender.DefaultStartupText.Replace("\n", "\r\n"))),
            "startup poem and editable text share the 200 by 200 monochrome renderer");
        var info = new byte[37];
        info[5] = 1;
        info[36] = 1;
        Array.Copy(System.Text.Encoding.ASCII.GetBytes(R02DeviceInfo.Model), 0, info, 8, R02DeviceInfo.Model.Length);
        Array.Copy(System.Text.Encoding.ASCII.GetBytes("1234ABCD5678"), 0, info, 24, 12);
        Check(R02DeviceInfo.Parse(info).SupportsStartupPage &&
            !R02DeviceInfo.Parse(info.Take(36).ToArray()).SupportsStartupPage,
            "startup capability leaves older 36-byte device identities usable");
        if (args.Length > 1)
            Check(startup.SequenceEqual(File.ReadAllBytes(args[1])), "firmware default startup matches the host pixel for pixel");

        var pages = ExamplePages();
        var empty = PaperRender.Curve(null, SampleTime);
        Check(pages.All(page => page.Length == 5000 && page.Any(pixel => pixel != 255)) &&
            !empty.SequenceEqual(pages[1]), "three 200 by 200 1 bpp pages with data availability");
        using (Bitmap curve = PaperRender.Preview(pages[1]))
        {
            Check(curve.GetPixel(43, 128).R == 255 && curve.GetPixel(43, 129).R == 0 &&
                curve.GetPixel(43, 130).R == 0 && curve.GetPixel(43, 131).R == 255,
                "chart horizontal trace is exactly two pixels thick");
            Check(curve.GetPixel(54, 105).R == 255 && curve.GetPixel(55, 105).R == 0 &&
                curve.GetPixel(56, 105).R == 0 && curve.GetPixel(57, 105).R == 255,
                "chart vertical trace is exactly two pixels thick");
        }
        using (var link = new SimulatedPaperLink())
        using (var driver = new PaperClient(link))
        {
            uint proof = driver.SendPage(2, pages[2], true);
            Check(proof == PaperClient.Crc32(pages[2]) && link.Received.SequenceEqual(pages[2]) &&
                link.ChunkCount == 41, "complete frame transfer with consistent offsets and CRC");
            const string custom = "午后\n继续向前";
            uint startupCrc = driver.SendStartup(customStartup, custom);
            Check(startupCrc == PaperClient.Crc32(customStartup) && link.Received.Count == 5128 &&
                link.Received.Take(PaperRender.ByteCount).SequenceEqual(customStartup),
                "startup transfer commits text and pixels in one record");
            Check(driver.QueryStartup() && driver.Startup != null && driver.Startup.Text == custom &&
                driver.Startup.ImageCrc == startupCrc, "startup text and bitmap CRC can be read back");
        }

        try
        {
            CheckInkBridge(info, args[0]);
            CheckStatisticsStartup(info, Path.Combine(args[0], "startup-fixture"), false);
            CheckStatisticsStartup(info, Path.Combine(args[0], "startup-fixture"), true);
            CheckOfflineNotePersistence(info, args[0]);
            CheckConfiguredSlots(info, args[0]);
            CheckEndOfDayTriggers(info, args[0]);
            CheckQrAndReceiptSlots(info, args[0]);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.GetBaseException().Message);
            return 1;
        }
        File.WriteAllBytes(Path.Combine(args[0], "startup-default.bin"), startup);
        using (Bitmap preview = PaperRender.Preview(startup))
            preview.Save(Path.Combine(args[0], "startup-default.png"), ImageFormat.Png);
        string[] names = { "quota", "curve", "note" };
        for (int i = 0; i < pages.Length; i++)
            using (Bitmap preview = PaperRender.Preview(pages[i]))
                preview.Save(Path.Combine(args[0], names[i] + ".png"), ImageFormat.Png);
        return 0;
    }

    private static void CheckAntigravityResets()
    {
        var parse = typeof(AntigravityQuota).GetMethod("Parse", BindingFlags.Static | BindingFlags.NonPublic);
        const string sample = "{\"status\":\"SUCCESS\",\"command\":{\"name\":\"usage\",\"data\":{\"groups\":[{\"buckets\":[" +
            "{\"id\":\"gemini-5h\",\"window\":\"5h\",\"remaining_fraction\":0.846,\"reset_time\":\"2026-12-05T06:30:00Z\"}," +
            "{\"id\":\"gemini-weekly\",\"window\":\"weekly\",\"remaining_fraction\":0,\"reset_time\":\"2026-12-09T01:30:00Z\"}]}]}}}";
        Func<string, AntigravityQuota> read = json => (AntigravityQuota)parse.Invoke(null, new object[] { json });
        var before = DateTimeOffset.UtcNow;
        var quota = read(sample);
        Check(quota.FiveHourFraction == .846m && quota.WeeklyFraction == 0 &&
            quota.FiveHourResetsAt == new DateTimeOffset(2026, 12, 5, 6, 30, 0, TimeSpan.Zero) &&
            quota.WeeklyResetsAt == new DateTimeOffset(2026, 12, 9, 1, 30, 0, TimeSpan.Zero) &&
            quota.ObservedAt >= before && quota.ObservedAt <= DateTimeOffset.UtcNow && !quota.IsStale,
            "Antigravity usage records both fixed UTC resets and observation time");
        foreach (string reset in new[] { "1970-01-01T00:00:00Z", "1971-12-31T23:59:59Z", "invalid" })
        {
            var filtered = read(sample.Replace("2026-12-05T06:30:00Z", reset)
                .Replace(",\"reset_time\":\"2026-12-09T01:30:00Z\"", ""));
            Check(filtered.FiveHourFraction == quota.FiveHourFraction && !filtered.FiveHourResetsAt.HasValue &&
                !filtered.WeeklyResetsAt.HasValue, "optional reset does not invalidate quota: " + reset);
        }
        Check(new AntigravityQuota(.2m, .9m).WeeklyFraction == .9m, "legacy Antigravity constructor still works");
    }

    private static void CheckAntigravityService()
    {
        var fresh = new AntigravityQuota(.61m, .82m, SampleTime.AddHours(1), SampleTime.AddDays(3), SampleTime, false);
        int reads = 0, changes = 0;
        using (var entered = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        using (var service = new AntigravityQuotaService(() =>
        {
            switch (Interlocked.Increment(ref reads))
            {
                case 1: return null;
                case 2: entered.Set(); release.Wait(3000); return fresh;
                case 3: throw new IOException("synthetic transient failure");
                case 4: return null;
                default: return fresh;
            }
        }))
        {
            service.Changed += () => Interlocked.Increment(ref changes);
            Check(service.RefreshNowAsync().Wait(2000) && service.Current == null && changes == 0,
                "initial Antigravity failure has no invented quota");
            Task pending = service.RefreshNowAsync();
            try
            {
                Check(entered.Wait(2000) && !pending.IsCompleted && service.Current == null &&
                    ReferenceEquals(pending, service.RefreshNowAsync()) && reads == 2,
                    "parallel manual Antigravity refreshes share one nonblocking read");
            }
            finally { release.Set(); }
            Check(pending.Wait(2000) && ReferenceEquals(service.Current, fresh) && changes == 1,
                "successful Antigravity read publishes its quota");
            Check(service.RefreshNowAsync().Wait(2000) && service.RefreshNowAsync().Wait(2000) &&
                service.Current.IsStale && service.Current.ObservedAt == fresh.ObservedAt &&
                service.Current.FiveHourFraction == fresh.FiveHourFraction &&
                service.Current.WeeklyFraction == fresh.WeeklyFraction &&
                service.Current.FiveHourResetsAt == fresh.FiveHourResetsAt &&
                service.Current.WeeklyResetsAt == fresh.WeeklyResetsAt && changes == 2,
                "repeated reader failures retain values, reset times and timestamp while marking stale once");
            Check(service.RefreshNowAsync().Wait(2000) && service.Current == fresh && changes == 3,
                "a subsequent Antigravity success clears staleness");
        }

        int polls = 0;
        using (var service = new AntigravityQuotaService(() => { Interlocked.Increment(ref polls); return fresh; },
            TimeSpan.FromMilliseconds(40)))
        {
            service.Start();
            Check(SpinWait.SpinUntil(() => Volatile.Read(ref polls) >= 2, 2000),
                "Antigravity schedules an initial background read and periodic polling");
        }

        using (var entered = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        using (var service = new AntigravityQuotaService(() => { entered.Set(); release.Wait(3000); return fresh; }))
        {
            Task pending = service.RefreshNowAsync();
            try
            {
                Check(entered.Wait(2000), "Antigravity reader can be in flight during disposal");
                service.Dispose();
            }
            finally { release.Set(); }
            Check(pending.Wait(2000) && service.Current == null && service.RefreshNowAsync().IsCompleted,
                "disposed Antigravity poller ignores late results and new refresh requests");
        }
    }

    private static DateTimeOffset LocalTime(DateTime day, int hour, int minute = 0)
    {
        return new DateTimeOffset(DateTime.SpecifyKind(day.Date.AddHours(hour).AddMinutes(minute), DateTimeKind.Local));
    }

    private static void CheckStudioFrames(string previewDirectory)
    {
        var hasRound = typeof(PaperRender).GetMethod("HasGlyph", BindingFlags.Static | BindingFlags.NonPublic);
        var pixelFont = PixelFontType;
        var hasPixel = pixelFont.GetMethod("HasGlyph", BindingFlags.Static | BindingFlags.NonPublic);
        const string glyphs = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz%:/-.!+=()| ";
        Check("AI 额度编码热力近10周一三五日少多连签天今速今日活跃峰值时统计"
            .All(c => (bool)hasRound.Invoke(null, new object[] { c })) &&
            glyphs.All(c => (bool)hasPixel.Invoke(null, new object[] { c })) &&
            Enumerable.Range(32, 95).All(c => PaperPixelFont.HasMediumGlyph((char)c)) &&
            !PaperPixelFont.HasMediumGlyph('↻') && PaperPixelFont.MediumHeight == 13 &&
            MediumWidth("0123456789") == 69, "legacy font stays available and PixelMedium covers printable ASCII at 13 px");
        var stems = new List<int>();
        PaperPixelFont.DrawMedium("0", 0, 0, (x, y) => { if (y == 6) stems.Add(x); });
        Check(stems.SequenceEqual(new[] { 0, 1, 4, 5 }), "medium digits keep two-pixel stems and an open counter");

        var now = LocalTime(new DateTime(2026, 12, 5), 18, 35);
        var shortReset = now.AddMinutes(115);
        var longReset = now.AddDays(4);
        var codex = new QuotaSnapshot(84, 68, shortReset, longReset, now, false, 300, 10080, "");
        var agy = new AntigravityQuota(.92m, .75m, now.AddHours(1), now.AddDays(3), now, false);
        var low = new QuotaSnapshot(13, 17, shortReset, longReset, now, false, 300, 10080, "");
        var agyLow = new AntigravityQuota(.08m, .64m, null, longReset, now, false);
        var quotaUsage = Report(now, new List<UsageActivityEvent> {
            Activity(now.AddHours(-1).AddMinutes(-5), 1654000, 0),
            Activity(now.AddMinutes(-5), 160000, 26000),
            Activity(now.AddSeconds(-30), 9000000, 0)
        });
        var todayRow = new UsageRow();
        Set(todayRow, "Day", now.LocalDateTime.Date);
        Set(todayRow, "LastActivity", now.AddSeconds(-30));
        Set(todayRow, "InputTokens", 1420000L);
        Set(todayRow, "OutputTokens", 420000L);
        Set(quotaUsage, "Rows", new List<UsageRow> { todayRow }.AsReadOnly());
        byte[] healthy = PaperRender.QuotaDual(codex, agy, now, true, quotaUsage);
        byte[] warning = PaperRender.QuotaDual(low, agyLow, now, true, quotaUsage);
        var swapped = new QuotaSnapshot(68, 84, longReset, shortReset, now, false, 10080, 300, "");
        var lowFiveHour = new QuotaSnapshot(1, 68, now.AddMinutes(30), longReset, now, false, 300, 10080, "");
        var stale = new AntigravityQuota(.92m, .75m, agy.FiveHourResetsAt, agy.WeeklyResetsAt, now.AddMinutes(2), true);
        Check(healthy.Length == 5000 && healthy.SequenceEqual(PaperRender.QuotaDual(swapped, agy, now, true, quotaUsage)) &&
            healthy.SequenceEqual(PaperRender.QuotaDual(lowFiveHour, agy, now, true, quotaUsage)) &&
            healthy.SequenceEqual(PaperRender.QuotaDual(codex.AsStale(), stale, now.AddSeconds(10), true, quotaUsage)) &&
            PaperRender.QuotaDual(codex, agy, now).SequenceEqual(PaperRender.QuotaDual(codex, agy, now, true, null)),
            "Codex ignores five-hour quota entirely and retains the four-argument API and stable closed-bucket pixels");
        using (Bitmap shown = PaperRender.Preview(healthy))
        using (Bitmap hidden = PaperRender.Preview(PaperRender.QuotaDual(codex, agy, now, false)))
        using (Bitmap missing = PaperRender.Preview(PaperRender.QuotaDual(codex, null, now)))
        using (Bitmap lowPreview = PaperRender.Preview(warning))
        using (Bitmap threshold = PaperRender.Preview(PaperRender.QuotaDual(codex, new AntigravityQuota(.199m, .64m), now)))
        {
            Check(BlackPixels(shown, 30, 56, 8, 8) == 64 &&
                BlackPixels(shown, 129, 57, 7, 7) > 0 && BlackPixels(hidden, 132, 57, 4, 7) == 0 &&
                BlackPixels(shown, 28, 54, 54, 1) == 54 && BlackPixels(hidden, 28, 54, 104, 1) == 104 &&
                BlackPixels(missing, 30, 144, 50, 9) == 0 && BlackPixels(missing, 30, 171, 50, 9) == 0,
                "quota progress patterns, reset icon toggle, widened bars and missing Antigravity data");
            Check(BlackPixels(lowPreview, 115, 30, 25, 13) > 0 &&
                BlackPixels(lowPreview, 115, 118, 25, 13) > 0 &&
                BlackPixels(threshold, 115, 118, 25, 13) > 0 &&
                BlackPixels(lowPreview, 100, 115, 12, 17) == 0,
                "weekly Codex and five-hour Antigravity warnings have clear badge spacing");
            Check(TextPixelsMatch(shown, "7D 68%", 192, 27, 2, true) &&
                MediumPixelsMatch(shown, "12/05", 192 - MediumWidth("12/05"), 4) &&
                MediumPixelsMatch(shown, "7D", 8, 54) && MediumPixelsMatch(shown, "68%", 124 - MediumWidth("68%"), 54) &&
                MediumPixelsMatch(shown, "12/09", 192 - MediumWidth("12/09"), 54) &&
                MediumPixelsMatch(shown, "DAY 1.84M", 8, 82) && MediumPixelsMatch(shown, "1H 3.1K/M", 192 - MediumWidth("1H 3.1K/M"), 82) &&
                MediumPixelsMatch(shown, "5H", 8, 142) && MediumPixelsMatch(shown, "7D", 8, 169) &&
                MediumPixelsMatch(lowPreview, "7D 17%", 192 - MediumWidth("7D 17%"), 29),
                "quota uses exact medium-size dates, labels, percentages, reset times, totals and rates");
        }
        using (var full = PaperRender.Preview(PaperRender.QuotaDual(codex,
            new AntigravityQuota(1m, 1m, now.AddHours(1), longReset, now, false), now)))
            Check(MediumPixelsMatch(full, "100%", 124 - MediumWidth("100%"), 142) &&
                MediumPixelsMatch(full, "19:35", 192 - MediumWidth("19:35"), 142) &&
                BlackPixels(full, 82, 142, 124 - MediumWidth("100%") - 82, 13) == 0 &&
                BlackPixels(full, 124, 142, 5, 13) == 0 && BlackPixels(full, 136, 142, 20, 13) == 0,
                "100%, the reset icon, and 19:35 fit between untouched white gaps");
        Set(todayRow, "InputTokens", 12380000L);
        Set(quotaUsage, "RecentActivity", new List<UsageActivityEvent> { Activity(now.AddMinutes(-5), 5994000, 0) }.AsReadOnly());
        using (var wide = PaperRender.Preview(PaperRender.QuotaDual(codex, agy, now, true, quotaUsage)))
        {
            int dayEnd = 8 + MediumWidth("DAY 12.8M");
            int rateStart = 192 - MediumWidth("1H 99.9K/M");
            Check(MediumPixelsMatch(wide, "DAY 12.8M", 8, 82) && MediumPixelsMatch(wide, "1H 99.9K/M", rateStart, 82) &&
                rateStart - dayEnd >= 10 && BlackPixels(wide, dayEnd, 80, rateStart - dayEnd, 16) == 0,
                "wide daily and rate labels keep a clear gap");
        }
        using (var noUsage = PaperRender.Preview(PaperRender.QuotaDual(codex, agy, now)))
        using (var idle = PaperRender.Preview(PaperRender.QuotaDual(codex, agy, now, true, Report(now, new List<UsageActivityEvent>()))))
        using (var small = PaperRender.Preview(PaperRender.QuotaDual(codex, agy, now, true,
            Report(now, new List<UsageActivityEvent> { Activity(now.AddMinutes(-5), 51000, 0) }))))
            Check(MediumPixelsMatch(noUsage, "DAY --", 8, 82) && MediumPixelsMatch(noUsage, "1H --", 192 - MediumWidth("1H --"), 82) &&
                MediumPixelsMatch(idle, "1H 0/M", 192 - MediumWidth("1H 0/M"), 82) && MediumPixelsMatch(small, "1H 850/M", 192 - MediumWidth("1H 850/M"), 82),
                "quota distinguishes unavailable, observed zero and sub-thousand token rates");

        var rows = new List<UsageRow>();
        var activity = new List<UsageActivityEvent>();
        int[] totals = { 620000, 1120000, 510000, 1940000, 250000, 630000, 800000, 0, 720000, 30000, 190000, 0, 340000, 65000 };
        for (int i = 0; i < 70; i++)
        {
            int total = i < totals.Length ? totals[i] : i % 6 == 0 ? 0 : (i * 19081) % 1300000;
            var row = new UsageRow();
            Set(row, "Day", now.Date.AddDays(-i));
            Set(row, "InputTokens", (long)total);
            Set(row, "LastActivity", now.AddDays(-i));
            rows.Add(row);
        }
        int[] hours = { 8, 9, 10, 12, 13, 14, 15, 16, 17, 18 };
        int[] amounts = { 2000, 34000, 58000, 800, 3000, 46000, 233000, 122000, 75200, 46000 };
        for (int i = 0; i < hours.Length; i++)
            activity.Add(Activity(LocalTime(now.Date, hours[i]), amounts[i], 0));
        activity.Add(Activity(LocalTime(now.Date, 23), 10000000, 0));
        var usage = Report(now, activity);
        Set(usage, "Rows", rows.AsReadOnly());
        byte[] days = PaperRender.Heatmap(usage, now);
        byte[] hourly = PaperRender.Heatmap(usage, now, "24h");
        Check(days.Length == 5000 && hourly.Length == 5000 &&
            days.SequenceEqual(PaperRender.Heatmap(usage, now.AddMinutes(3))) &&
            hourly.SequenceEqual(PaperRender.Heatmap(usage, now.AddMinutes(3), "24h")) &&
            !days.SequenceEqual(PaperRender.Heatmap(null, now)) &&
            !hourly.SequenceEqual(PaperRender.Heatmap(null, now, "24h")), "both heatmaps respond to data with stable fixed headers");
        using (Bitmap calendar = PaperRender.Preview(days))
        using (Bitmap day = PaperRender.Preview(hourly))
        {
            int[] sampleCounts = Enumerable.Range(0, 5).Select(level => BlackPixels(calendar, 65 + level * 14, 147, 9, 9)).ToArray();
            Check(sampleCounts.SequenceEqual(new[] { 32, 25, 41, 61, 81 }) && calendar.GetPixel(172, 107).R == 0 &&
                calendar.GetPixel(172, 108).R == 255 &&
                BlackPixels(day, 50, 69, 9, 15) == 40 && BlackPixels(day, 86, 69, 9, 15) == 135 &&
                BlackPixels(day, 182, 69, 9, 15) == 44 && BlackPixels(day, 180, 150, 9, 5) == 45,
                "five exact dither patterns, separated today outline, low-volume floor, peak hour, future exclusion and solid today bar");
        }
        Directory.CreateDirectory(previewDirectory);
        SaveStudioPreview(previewDirectory, "quota-dual-healthy", healthy);
        SaveStudioPreview(previewDirectory, "quota-dual-low", warning);
        SaveStudioPreview(previewDirectory, "heatmap-70d", days);
        SaveStudioPreview(previewDirectory, "heatmap-24h", hourly);
    }

    private static int BlackPixels(Bitmap image, int x, int y, int width, int height)
    {
        int black = 0;
        for (int row = y; row < y + height; row++)
            for (int col = x; col < x + width; col++)
                if (image.GetPixel(col, row).R == 0) black++;
        return black;
    }

    private static bool TextPixelsMatch(Bitmap image, string text, int x, int y, int scale = 1, bool rightAligned = false)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var font = PixelFontType;
        int width = (int)font.GetMethod("Measure", flags).Invoke(null, new object[] { text, scale });
        var expected = new bool[width, 9 * scale];
        Action<int, int> setInk = (column, row) => expected[column, row] = true;
        font.GetMethod("Draw", flags).Invoke(null, new object[] { text, 0, 0, scale, setInk });
        int left = rightAligned ? x - width : x;
        for (int row = 0; row < expected.GetLength(1); row++)
            for (int column = 0; column < width; column++)
                if ((image.GetPixel(left + column, y + row).R == 0) != expected[column, row]) return false;
        return true;
    }

    private static readonly Type PixelFontType = typeof(PaperRender).Assembly.GetType("CodexToolsHost.Paper.PaperPixelFont", true);

    private static int MediumWidth(string text)
    {
        return PaperPixelFont.MeasureMedium(text);
    }

    private static bool MediumPixelsMatch(Bitmap image, string text, int x, int y, bool white = false)
    {
        var expected = new bool[MediumWidth(text), 13];
        PaperPixelFont.DrawMedium(text, 0, 0, (column, row) => expected[column, row] = true);
        for (int row = 0; row < expected.GetLength(1); row++)
            for (int column = 0; column < expected.GetLength(0); column++)
                if ((image.GetPixel(x + column, y + row).R == (white ? 255 : 0)) != expected[column, row]) return false;
        return true;
    }

    private static void CheckEmbeddedQr(string output)
    {
        var now = LocalTime(new DateTime(2026, 12, 5), 13);
        const string phone = "138-0000-0000", longPhone = "01234567890123456789";
        var assembly = typeof(PaperRender).Assembly;
        byte[] frame = PaperRender.WeChatQr(phone, now);
        using (Stream stream = assembly.GetManifestResourceStream("CodexToolsHost.Paper.WeChatQr"))
        using (var reader = new BinaryReader(stream))
        {
            byte[] asset = reader.ReadBytes(5000);
            Check(stream.Length == 5000 && frame.Length == 5000 && frame.Take(180 * 25).SequenceEqual(asset.Take(180 * 25)) &&
                asset.Skip(168 * 25).All(value => value == 255) && frame.Skip(193 * 25).All(value => value == 255),
                "the QR renderer preserves the embedded symbol, quiet zone and white margin outside the footer");
        }
        using (var preview = PaperRender.Preview(frame))
        using (var longest = PaperRender.Preview(PaperRender.WeChatQr(longPhone + "77", now)))
        using (var dateOnly = PaperRender.Preview(PaperRender.WeChatQr("  ", now)))
        {
            const string date = "12/05", fullDate = "2026/12/05";
            int dateX = 190 - MediumWidth(date), phoneRight = 10 + MediumWidth(longPhone);
            Check(MediumPixelsMatch(preview, phone, 10, 180) && MediumPixelsMatch(preview, date, dateX, 180) &&
                MediumPixelsMatch(longest, longPhone, 10, 180) && MediumPixelsMatch(longest, date, dateX, 180) &&
                dateX - phoneRight >= 8 && BlackPixels(longest, phoneRight, 180, dateX - phoneRight, 13) == 0 &&
                MediumPixelsMatch(dateOnly, fullDate, 100 - MediumWidth(fullDate) / 2, 180),
                "QR footer fits a 20-character phone and date or centers the full date without a phone");
        }
        byte first = frame[0];
        frame[0] ^= 255;
        byte[] fresh = PaperRender.WeChatQr(phone, now);
        Check(!ReferenceEquals(frame, fresh) && fresh[0] == first &&
            PaperRender.WeChatQr().SequenceEqual(PaperRender.WeChatQr("", DateTimeOffset.Now)) &&
            !fresh.SequenceEqual(PaperRender.WeChatQr(phone, now.AddDays(1))), "QR frames are independent and the date follows the local day");
        SaveStudioPreview(output, "wechat-qr-embedded", fresh);
    }

    private static void CheckReleaseAssembly()
    {
        var assembly = typeof(PaperRender).Assembly;
        var removed = new[] { "PaperHttpServer", "PaperGraphics", "PaperImageCache", "PaperScheduler" };
        Check(removed.All(name => assembly.GetType("CodexToolsHost.Paper." + name) == null) &&
            !typeof(PaperRender).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .Any(method => method.Name.StartsWith("Webhook", StringComparison.Ordinal)) &&
            typeof(PaperSync).GetMethod("SyncFixedImageAsync") == null,
            "release EXE excludes HTTP push, scheduler, runtime imports and webhook rendering");
        Check(assembly.GetType("CodexToolsHost.Tests.FakeDeviceLink") == null &&
            assembly.GetType("CodexToolsHost.Program").GetMethod("RunDevelopmentCheck",
                BindingFlags.Static | BindingFlags.NonPublic) == null &&
            assembly.GetReferencedAssemblies().All(reference => reference.Name == "mscorlib" ||
                reference.Name.StartsWith("System", StringComparison.Ordinal) || reference.Name == "WindowsBase" ||
                reference.Name.StartsWith("UIAutomation", StringComparison.Ordinal) ||
                (reference.ContentType==AssemblyContentType.WindowsRuntime &&
                 new[]{"Windows.Foundation","Windows.Devices","Windows.Storage"}.Contains(reference.Name))),
            "release excludes development checks and references only framework and in-box BLE APIs");
        Check(assembly.GetType("CodexToolsHost.Mijia.MijiaService") == null &&
            assembly.GetType("CodexToolsHost.UI.MijiaSettingsPanel") == null &&
            assembly.GetType("CodexToolsHost.Mijia.MijiaCliRunner") == null &&
            typeof(AppConfig).GetProperty("Mijia") == null &&
            typeof(BridgeService).GetMethod("RunMijiaShortcut") == null,
            "removed home automation UI, service, CLI, settings and actions");
        var keys=assembly.GetType("CodexToolsHost.Paper.BooxKeys",true);
        var report=keys.GetMethod("Report",BindingFlags.Static|BindingFlags.NonPublic);
        foreach(bool arrows in new[]{false,true})foreach(int button in new[]{0,1}){
            byte[] actual=(byte[])report.Invoke(null,new object[]{button,arrows});
            byte expected=arrows?(byte)(button==0?0x4f:0x50):(byte)(button==0?0x4e:0x4b);
            Check(actual.SequenceEqual(new byte[]{0,0,expected,0,0,0,0,0}),"single-key BOOX BLE input report");
        }
        var route=typeof(PaperSync).GetMethod("RouteKey",BindingFlags.Static|BindingFlags.NonPublic);
        var inkType=assembly.GetType("CodexToolsHost.Paper.InkStatus",true);
        foreach(bool remote in new[]{false,true}){
            foreach(bool reading in new[]{false,true})foreach(bool busy in new[]{false,true}){
                byte[] state=new byte[15];state[1]=(byte)(reading?1:0);state[2]=(byte)(busy?1:0);
                var ink=Activator.CreateInstance(inkType,BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{state},null);
                var expected=busy?"Wait":reading?"Book":remote?"Boox":"Monitor";
                Check(route.Invoke(null,new object[]{ink,remote}).ToString()==expected,"exclusive A/B routing "+expected);
            }
            Check(route.Invoke(null,new object[]{null,remote}).ToString()=="Wait","missing board state never forwards");
        }
    }

    private static void SaveStudioPreview(string output, string name, byte[] frame)
    {
        using (Bitmap one = PaperRender.Preview(frame))
        using (var two = new Bitmap(400, 400))
        {
            one.Save(Path.Combine(output, name + "-1x.png"), ImageFormat.Png);
            using (Graphics graphics = Graphics.FromImage(two))
            {
                graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                graphics.PixelOffsetMode = PixelOffsetMode.Half;
                graphics.DrawImage(one, new Rectangle(0, 0, 400, 400), 0, 0, 200, 200, GraphicsUnit.Pixel);
            }
            for (int y = 0; y < two.Height; y++)
                for (int x = 0; x < two.Width; x++)
                    if (two.GetPixel(x, y) != one.GetPixel(x / 2, y / 2))
                        throw new Exception(name + " was not enlarged pixel for pixel");
            two.Save(Path.Combine(output, name + "-2x.png"), ImageFormat.Png);
        }
    }

    private static void CheckTokenDetail(string output)
    {
        var now = new DateTimeOffset(2026, 12, 15, 11, 30, 0, TimeSpan.FromHours(8));
        var row = new UsageRow();
        Set(row, "Day", now.LocalDateTime.Date);
        Set(row, "LastActivity", now);
        Set(row, "InputTokens", 6662896L);
        Set(row, "CachedInputTokens", 6478514L);
        Set(row, "OutputTokens", 25992L);
        var report = Report(now, new List<UsageActivityEvent>());
        Set(report, "Rows", new List<UsageRow> { row }.AsReadOnly());
        var net = (UsageReport)typeof(UsageReport).GetMethod("WithoutCache",
            BindingFlags.Instance | BindingFlags.NonPublic).Invoke(report, null);
        byte[] frame = PaperRender.TokenDetail(net, now);
        using (var bitmap = PaperRender.Preview(frame))
            Check(frame.Length == 5000 && MediumPixelsMatch(bitmap, "97.2%", 192 - MediumWidth("97.2%"), 141) &&
                net.Totals.TotalTokens == 210374 && report.Totals.TotalTokens == 6688888 &&
                !frame.SequenceEqual(PaperRender.TokenDetail(report, now)), "token detail cache rate, net and raw totals");
        SaveStudioPreview(output, "token-detail-net", frame);
        SaveStudioPreview(output, "token-detail-raw", PaperRender.TokenDetail(report, now));
    }

    private static void CheckEndOfDayFrames(string output)
    {
        var now = LocalTime(new DateTime(2026, 12, 5), 18, 30);
        long[] hourly = { 0, 0, 0, 0, 0, 0, 0, 0, 0, 45000, 71000, 162000, 52000, 145000, 196000,
            386000, 237000, 218000, 183000, 70000, 75000, 0, 0, 0 };
        var summary = new EndOfDaySummary(now, 1420000, 420000, 9, 15, hourly, 68, 92);
        var receipt = PaperRender.EndOfDayStartup(summary);
        var daily = PaperRender.EndOfDayStartup(summary, "daily");
        Check(receipt.Length == 5000 && daily.Length == 5000 && !receipt.SequenceEqual(daily) &&
            receipt.SequenceEqual(PaperRender.EndOfDayStartup(new EndOfDaySummary(now.AddHours(1), 1420000, 420000, 9, 15, hourly, 68, 92))),
            "receipt and daily are distinct monochrome frames and unchanged statistics keep the same CRC across hours");
        using (var small = PaperRender.Preview(receipt))
        using (var report = PaperRender.Preview(daily))
        {
            string signoff = EndOfDaySummary.DefaultSignoff;
            int footerX = 100 - MediumWidth(signoff) / 2;
            Check(signoff == "Let us go then U n I" && MediumPixelsMatch(small, "STATS", 14, 8) &&
                MediumPixelsMatch(small, "12/05", 186 - MediumWidth("12/05"), 8) &&
                MediumPixelsMatch(small, "TOTAL", 14, 31) && TextPixelsMatch(small, "1.84M", 186, 29, 2, true) &&
                MediumPixelsMatch(small, "IN/OUT", 14, 52) && MediumPixelsMatch(small, "1.42M/420K", 186 - MediumWidth("1.42M/420K"), 52) &&
                MediumPixelsMatch(small, "SES/PK", 14, 71) && MediumPixelsMatch(small, "9 / 15H", 186 - MediumWidth("9 / 15H"), 71) &&
                MediumPixelsMatch(small, "CDX/AGY", 14, 90) && MediumPixelsMatch(small, "68% / 92%", 186 - MediumWidth("68% / 92%"), 90) &&
                MediumPixelsMatch(small, signoff, footerX, 170), "receipt rows and footer match their native bitmap positions");
            Check(small.GetPixel(8, 2).R == 0 && small.GetPixel(8, 196).R == 0 &&
                BlackPixels(small, 6, 100, 2, 1) == 2 && BlackPixels(small, 192, 100, 2, 1) == 2 &&
                new[] { 23, 109, 158 }.All(y => BlackPixels(small, 14, y, 6, 1) == 3) &&
                BlackPixels(small, 101, 116, 11, 22) == 11 * 22 &&
                BlackPixels(small, 112, 114, 3, 24) == 0 && BlackPixels(small, 14, 138, 172, 1) == 172 &&
                Enumerable.Range(0, 12).All(i => BlackPixels(small, 17 + 14 * i, 137, 11, 1) == 11) &&
                TextPixelsMatch(small, "09", 17, 141) && TextPixelsMatch(small, "15", 101, 141) && TextPixelsMatch(small, "20", 171, 141) &&
                BlackPixels(small, 14, 150, 172, 8) == 0, "full-width 12-hour chart has separated bars, compact ticks and no stamp");
            Check(BlackPixels(report, 12, 11, 64, 16) > 0 && MediumPixelsMatch(report, "12/05", 90, 13) &&
                MediumPixelsMatch(report, "1.42M", 30, 79) && MediumPixelsMatch(report, "420K", 122, 79) &&
                MediumPixelsMatch(report, "15H", 138, 142) && MediumPixelsMatch(report, signoff, footerX, 178, true),
                "daily report uses medium statistics and a white-on-black medium footer");
        }
        var fixtures = new[] { "继续向前\U0001f642", new string('收', 41), new string('W', 40), "今日\n收工" };
        foreach (string invalid in fixtures)
        {
            bool rejected = false;
            try { PaperRender.ValidateEndOfDaySignoff(invalid); }
            catch (ArgumentException) { rejected = true; }
            var fallback = new EndOfDaySummary(now, 1420000, 420000, 9, 15, hourly, 68, 92, invalid);
            Check(rejected && fallback.SignoffText == EndOfDaySummary.DefaultSignoff &&
                PaperRender.EndOfDayStartup(fallback).SequenceEqual(receipt), "invalid signoff is rejected interactively and safe in background rendering");
        }
        const string custom = "午后继续向前";
        var customFrame = PaperRender.EndOfDayStartup(new EndOfDaySummary(now, 1420000, 420000, 9, 15, hourly, 68, 92, custom));
        using (var preview = PaperRender.Preview(customFrame))
            Check(Encoding.UTF8.GetByteCount(PaperRender.ValidateEndOfDaySignoff(custom)) == 18 &&
                customFrame.Take(168 * 25).SequenceEqual(receipt.Take(168 * 25)) && BlackPixels(preview, 52, 168, 96, 16) > 0 &&
                BlackPixels(preview, 14, 168, 38, 16) == 0 && BlackPixels(preview, 148, 168, 38, 16) == 0,
                "custom CJK footer keeps its UTF-8 metadata and renders centered with Round16");
        var wideCustom = new string('W', 20);
        Check(MediumWidth(wideCustom) > 172 && PaperRender.ValidateEndOfDaySignoff(wideCustom) == wideCustom,
            "existing wide ASCII footers still fit through the Round16 fallback");
        using (var link = new SimulatedPaperLink())
        using (var driver = new PaperClient(link))
        {
            driver.SendStartup(receipt, new string('收', 40));
            bool rejects121 = false;
            try { driver.SendStartup(receipt, new string('收', 40) + "A"); }
            catch (ArgumentException) { rejects121 = true; }
            Check(rejects121 && link.PageTransfers(3) == 1 && link.Received[5000] == 120,
                "the startup protocol accepts 120 UTF-8 metadata bytes and rejects 121 before USB transfer");
        }
        SaveStudioPreview(output, "eod-receipt", receipt);
        SaveStudioPreview(output, "eod-daily", daily);
    }

    private static void CheckStudioConfig(string output)
    {
        string legacy = Path.Combine(output, "retired-config-" + Guid.NewGuid().ToString("N"));
        var legacyConfig = AppConfig.LoadR02(legacy);
        File.WriteAllText(legacyConfig.ConfigPath, "{\"configVersion\":14,\"booxEnabled\":true,\"mijia\":{\"autoRefresh\":true}," +
            "\"bindings\":{\"btn0_click\":{\"action\":\"mijia1\"},\"btn1_click\":{\"action\":\"refreshQuota\"}}," +
            "\"encoderRotate\":{\"action\":\"mijia8\"}}");
        legacyConfig = AppConfig.LoadR02(legacy);
        Check(legacyConfig.NeedsSave && legacyConfig.BooxEnabled && legacyConfig.Bindings["btn0_click"].Action == "none" &&
            legacyConfig.Bindings["btn1_click"].Action == "refreshQuota" && legacyConfig.EncoderRotate.Action == "none",
            "legacy scenes become no-ops without affecting other bindings or BOOX");
        legacyConfig.Save();
        Check(!File.ReadAllText(legacyConfig.ConfigPath).Contains("mijia") && !AppConfig.LoadR02(legacy).NeedsSave,
            "obsolete settings removed on first run");
        string profile = Path.Combine(output, "stage2-config-" + Guid.NewGuid().ToString("N"));
        var config = AppConfig.LoadR02(profile);
        File.WriteAllText(config.ConfigPath, "{\"configVersion\":13,\"paperShowQuotaReset\":false," +
            "\"paperHudSizePixels\":270,\"paperHudFollowBoard\":true,\"quotaHudStyle\":\"glass\"}");
        config = AppConfig.LoadR02(profile);
        Check(config.ConfigVersion == 14 && config.NeedsSave && config.PaperHudSizePixels == 270 &&
            config.PaperHudFollowBoard && config.QuotaHudStyle == "glass" && !config.PaperShowQuotaReset &&
            config.PaperSlot0 == "quota_dual" && config.PaperSlot1 == "heatmap_70d" && config.PaperSlot2 == "note" &&
            config.PaperEodEnabled && config.PaperEodStyle == "receipt" && config.PaperEodOnLockOrShutdown &&
            config.PaperEodSignoff == EndOfDaySummary.DefaultSignoff && config.PaperQrPhone == "" &&
            config.PaperNoteAutoNumber,
            "v13 migrates to v14 with preserved settings and the statistics and QR defaults");
        config.PaperSlot0 = "note";
        config.PaperSlot1 = "wechat_qr";
        config.PaperSlot2 = "eod_receipt";
        config.PaperEodEnabled = config.PaperEodOnLockOrShutdown = false;
        config.PaperEodStyle = "daily";
        config.PaperEodSignoff = "继续向前";
        config.PaperQrPhone = "+86 (138) 0000-0000";
        config.PaperNoteAutoNumber = false;
        config.Save();
        config = AppConfig.LoadR02(profile);
        Check(!config.NeedsSave && config.PaperSlot0 == "note" && config.PaperSlot1 == "wechat_qr" &&
            config.PaperSlot2 == "eod_receipt" && !config.PaperEodEnabled && !config.PaperEodOnLockOrShutdown &&
            config.PaperEodStyle == "daily" && config.PaperEodSignoff == "继续向前" &&
            config.PaperQrPhone == "+86 (138) 0000-0000" && !config.PaperNoteAutoNumber,
            "v14 persists statistics, slot assignments, note numbering and the QR phone");
        foreach (string old in new[] { "", "今日收工 · 明日继续" })
        {
            File.WriteAllText(config.ConfigPath, "{\"configVersion\":14,\"paperEodTriggerTime\":\"18:30\"," +
                "\"paperLastEodDate\":\"2026-12-05\",\"paperPendingEodDate\":\"2026-12-05\",\"paperEodSignoff\":\"" + old + "\"}");
            config = AppConfig.LoadR02(profile);
            Check(config.NeedsSave && config.PaperEodSignoff == EndOfDaySummary.DefaultSignoff,
                "empty and legacy v14 footers migrate to the new default");
            config.Save();
            string saved = File.ReadAllText(config.ConfigPath);
            Check(!saved.Contains("paperEodTriggerTime") && !saved.Contains("paperLastEodDate") && !saved.Contains("paperPendingEodDate"),
                "saving v14 omits the obsolete daily schedule keys");
        }
        File.WriteAllText(config.ConfigPath, "{\"configVersion\":14,\"paperSlot2\":\"unknown\",\"paperEodStyle\":\"unknown\"," +
            "\"paperQrPhone\":\"a012345678901234567890?\",\"paperEodSignoff\":\"\\ud83d\\ude42\"}");
        config = AppConfig.LoadR02(profile);
        Check(config.PaperSlot2 == "note" && config.PaperEodStyle == "receipt" && config.PaperEodSignoff == EndOfDaySummary.DefaultSignoff &&
            config.PaperQrPhone == "01234567890123456789", "invalid settings recover and phone input is safely bounded");
        File.WriteAllText(config.ConfigPath, "{\"configVersion\":14,\"paperSlot0\":\"image\",\"paperSlot1\":\"webhook\"," +
            "\"paperHttpEnabled\":true,\"paperHttpPort\":18432,\"paperHttpToken\":\"synthetic-legacy-value\"}");
        config = AppConfig.LoadR02(profile);
        config.Save();
        Check(config.PaperSlot0 == "wechat_qr" && config.PaperSlot1 == "note" &&
            File.ReadAllText(config.ConfigPath).IndexOf("paperHttp", StringComparison.OrdinalIgnoreCase) < 0,
            "old image and webhook slots migrate and retired HTTP fields are ignored and omitted on save");
    }

    private static void CheckFullDayUsage(string output)
    {
        string home = Path.Combine(output, "heatmap-fixture");
        string sessions = Path.Combine(home, "sessions");
        Directory.CreateDirectory(sessions);
        var now = DateTimeOffset.Now;
        var morning = LocalTime(now.Date, 0);
        if (morning > now) morning = now;
        var earlier = morning.AddDays(-1);
        var future = now.AddMinutes(10);
        var times = new[] { earlier, morning, now, future };
        var lines = new List<string> { "{\"timestamp\":\"" + earlier.ToString("o") +
            "\",\"type\":\"session_meta\",\"payload\":{\"id\":\"heatmap-fixture\"}}" };
        for (int i = 0; i < times.Length; i++)
            lines.Add("{\"timestamp\":\"" + times[i].ToString("o") +
                "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"total_token_usage\":{\"input_tokens\":" +
                (i + 1) * 80000 + ",\"output_tokens\":0}}}}");
        File.WriteAllLines(Path.Combine(sessions, "heatmap.jsonl"), lines);
        using (var usage = new LocalUsageService(home))
        {
            usage.RefreshAsync().Wait();
            var report = usage.Report;
            var buckets = (IEnumerable<decimal>)typeof(UsageReport).GetProperty("TodayHourlyTokens",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(report, null);
            Check(buckets.Count() == 24 && buckets.Sum() == 160000 && buckets.ElementAt(morning.Hour) >= 80000 &&
                report.Rows.Where(row => row.Day == now.Date).Sum(row => row.TotalTokens) == 160000 &&
                (now - morning <= TimeSpan.FromMinutes(63) || !report.RecentActivity.Any(item => item.Time == morning)),
                "local scans aggregate the whole day from canonical deltas independently of recent-event retention");
        }
    }

    private static void CheckDesktopActivity()
    {
        var type = typeof(DesktopLogStatusMonitor);
        var processEvent = type.GetMethod("ProcessEvent", BindingFlags.Instance | BindingFlags.NonPublic);
        using (var monitor = new DesktopLogStatusMonitor())
        {
            Action<string> send = name => processEvent.Invoke(monitor, new object[] {
                "app-server event: " + name + " targeted_connections=1"
            });
            send("turn/started");
            send("item/started");
            send("item/completed");
            Check(monitor.State == DesktopLogStatusMonitor.CodexStateRunning,
                "an intermediate item completion keeps an active Codex turn running");
            send("guardianWarning");
            send("item/completed");
            Check(monitor.State == DesktopLogStatusMonitor.CodexStateWaiting,
                "an item completion does not clear a waiting approval");
            send("turn/completed");
            Check(monitor.State == DesktopLogStatusMonitor.CodexStateComplete,
                "turn completion ends desktop activity");
        }

        var recognize = type.GetMethod("RecognizesDesktopExecutable", BindingFlags.Static | BindingFlags.NonPublic);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string bundled = Path.Combine(local, "OpenAI", "Codex", "bin", "build", "codex.exe");
        const string package = @"C:\Program Files\WindowsApps\OpenAI.Codex_1.0.0.0_x64__2p2nqsd0c76g0\app\";
        var packaged = package + "ChatGPT.exe";
        Func<string, string, bool> matches = (image, parent) =>
            (bool)recognize.Invoke(null, new object[] { image, parent });
        Check(matches(package + @"resources\codex.exe", null) && matches(bundled, packaged) &&
            !matches(bundled, @"C:\Tools\CodexToolsHost-R02.exe") &&
            !matches(bundled, @"C:\Tools\ChatGPT.exe") &&
            !matches(Path.Combine(local, "OpenAI", "Codex", "bin-old", "codex.exe"), packaged),
            "desktop discovery includes the packaged app's cached Codex child and excludes the quota service");
    }

    private static void CheckAntigravityActivity(string output)
    {
        Type monitor = typeof(BridgeService).Assembly.GetType("CodexToolsHost.Quota.AntigravityActivity", true);
        var query = monitor.GetMethod("HasRunningConversation", BindingFlags.Static | BindingFlags.NonPublic);
        var getLedState = typeof(BridgeService).GetMethod("GetPaperState", BindingFlags.Static | BindingFlags.NonPublic);
        var started = new DateTimeOffset(2026, 11, 29, 11, 0, 0, TimeSpan.Zero);
        string database = Path.Combine(output, "状态-" + Guid.NewGuid().ToString("N") + ".db");
        IntPtr writer;
        int open = sqlite3_open_v2(Encoding.UTF8.GetBytes(database + "\0"), out writer, 6, IntPtr.Zero);
        try
        {
            Check(open == 0, "create Antigravity WAL database fixture");
            Action<string> write = sql => {
                if (sqlite3_exec(writer, sql, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0)
                    throw new InvalidOperationException("failed to write Antigravity database fixture");
            };
            Func<bool> running = () => (bool)query.Invoke(null, new object[] { database, started });
            write("PRAGMA journal_mode=WAL; CREATE TABLE conversation_summaries " +
                "(status TEXT, not_fully_idle INTEGER, killed INTEGER, last_modified_time TEXT); " +
                "INSERT INTO conversation_summaries VALUES " +
                "('CASCADE_RUN_STATUS_RUNNING', 1, 0, '0001-01-01 00:00:00+00:00'), " +
                "('CASCADE_RUN_STATUS_RUNNING', 1, 0, '2026-11-29 10:59:00+00:00'), " +
                "('CASCADE_RUN_STATUS_RUNNING', 1, 1, '2026-11-29 11:01:00+00:00'), " +
                "('CASCADE_RUN_STATUS_IDLE', 1, 0, '2026-11-29 11:02:00+00:00');");
            Check(!running(), "ignore idle, canceled and stale Antigravity conversations");
            write("INSERT INTO conversation_summaries VALUES " +
                "('CASCADE_RUN_STATUS_RUNNING', 1, 0, '2026-11-29 11:03:00.1234567+00:00'), " +
                "('CASCADE_RUN_STATUS_RUNNING', 1, 0, '2026-11-29 11:04:00+00:00');");
            Check(running(), "read committed Antigravity running WAL updates with the app open");
            write("UPDATE conversation_summaries SET status='CASCADE_RUN_STATUS_IDLE' " +
                "WHERE last_modified_time='2026-11-29 11:04:00+00:00';");
            Check(running(), "another active Antigravity conversation keeps the LED in running mode");
            write("UPDATE conversation_summaries SET status='CASCADE_RUN_STATUS_IDLE' " +
                "WHERE last_modified_time='2026-11-29 11:03:00.1234567+00:00';");
            Check(!running(), "the last Antigravity completion clears running state");
        }
        finally
        {
            if (writer != IntPtr.Zero) sqlite3_close(writer);
            File.Delete(database);
        }
        Check(!(bool)query.Invoke(null, new object[] { database, started }) && !File.Exists(database),
            "missing Antigravity database stays inactive without creating a file");
        Func<int, bool, int> led = (state, active) => (int)getLedState.Invoke(null, new object[] { state, active });
        Check(led(1, true) == 2 && led(0, true) == 2 && led(3, true) == 3 &&
            led(2, false) == 2 && led(1, false) == 1 && led(5, false) == 5,
            "Gemini shares fast breathing and Codex approval keeps steady light");
    }

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern int sqlite3_exec(IntPtr db, string sql, IntPtr callback, IntPtr context, IntPtr errmsg);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr db);

    private static void CheckInkBridge(byte[] info,string path)
    {
        byte[] inkInfo=(byte[])info.Clone();inkInfo[36]=3;inkInfo[1]=10;
        Check(!R02DeviceInfo.Parse(info).SupportsInkPost && R02DeviceInfo.Parse(inkInfo).SupportsInkPost,
            "INFO bit 1 gates Ink Post on new devices only");
        var config=AppConfig.CreateDefault();
        var codex=new DelayedQuotaSource();codex.FinishRefresh();
        using(var link=new SimulatedPaperLink())
        using(var usage=new LocalUsageService(path))
        using(var bridge=MockPaperBridge(config,link,codex))
        using(var sync=new PaperSync(bridge,usage,null,config,null))
        {
            bridge.Start();link.EmitInfo(info);
            var select=typeof(PaperSync).GetMethod("SelectInk",BindingFlags.Instance|BindingFlags.NonPublic);
            var tick=typeof(PaperSync).GetMethod("PollInk",BindingFlags.Instance|BindingFlags.NonPublic);
            var feed=typeof(PaperSync).GetMethod("Feed",BindingFlags.Instance|BindingFlags.NonPublic);
            var next=typeof(PaperSync).GetField("_nextInk",BindingFlags.Instance|BindingFlags.NonPublic);
            tick.Invoke(sync,null);select.Invoke(sync,new object[]{0});
            Check(link.InkBytes==null,"old hardware receives no new commands");
            link.EmitInfo(inkInfo);
            tick.Invoke(sync,null);
            Check(link.InkBytes!=null && link.InkBytes[0]==0,"new hardware receives game query");
            var canRead=typeof(PaperSync).GetProperty("CanOpenReader",BindingFlags.Instance|BindingFlags.NonPublic);
            Check(!(bool)canRead.GetValue(sync,null),"reader stays unavailable on App 0.10");
            inkInfo[36]=7; inkInfo[1]=11;link.EmitInfo(inkInfo);
            Check((bool)canRead.GetValue(sync,null),"App 0.11 announces host-started MSC");
            var openReader=typeof(PaperSync).GetMethod("OpenReaderAsync",BindingFlags.Instance|BindingFlags.NonPublic);
            ((Task<string>)openReader.Invoke(sync,null)).GetAwaiter().GetResult();
            Check(link.ReaderStarts==1,"reader sends exactly one startup request with ACK");
            byte[] state={1,1,0,2,0,0,0,42,1,0};
            link.GameState(state);
            select.Invoke(sync,new object[]{1});
            Check(link.InkBytes.SequenceEqual(new byte[]{1,1,42,1}),"B includes board revision");
            state[2]=1;link.GameState(state);
            select.Invoke(sync,new object[]{0});
            Check(link.InkBytes[1]==1,"busy board does not accept another choice");
            state[1]=state[2]=0;link.GameState(state);
            feed.Invoke(sync,new object[]{(byte)4});next.SetValue(sync,DateTime.MinValue);tick.Invoke(sync,null);
            Check(link.InkBytes.SequenceEqual(new byte[]{2,4,0,0}),"feed transmits category only while game not shown");
            state[5]=4;link.GameState(state);
            SetUsageDay(usage,DateTimeOffset.Now,0);next.SetValue(sync,DateTime.MinValue);tick.Invoke(sync,null);
            Check(link.InkBytes.SequenceEqual(new byte[]{3,2,0,0}),"net work threshold equips star form");
            inkInfo[36]=15;inkInfo[1]=12;link.EmitInfo(inkInfo);
            Array.Resize(ref state,15);link.GameState(state);
            select.Invoke(sync,new object[]{0});
            Check(link.InkBytes.SequenceEqual(new byte[]{5,0,42,1}),"A maps to normal single click");
            select.Invoke(sync,new object[]{1});
            Check(link.InkBytes.SequenceEqual(new byte[]{5,1,42,1}),"B maps to normal double click");
        }
    }

    private static void CheckStatisticsStartup(byte[] info, string usageHome, bool retry)
    {
        Directory.CreateDirectory(Path.Combine(usageHome, "sessions"));
        var codex = new DelayedQuotaSource();
        var config = AppConfig.CreateDefault();
        var gemini = new AntigravityQuota(.45m, .8m);
        using (var antigravity = new AntigravityQuotaService(() => gemini))
        using (var link = new SimulatedPaperLink(retry))
        using (var usage = new LocalUsageService(usageHome))
        using (var bridge = (BridgeService)Activator.CreateInstance(typeof(BridgeService),
            BindingFlags.Instance | BindingFlags.NonPublic, null,
            new object[] { config, link, codex, new FakeDeepSeekSource() }, null))
        {
            Set(bridge, "UsesPaper", true);
            Set(bridge, "Paper", new PaperClient(link, () => bridge.CanSyncPaper));
            int running = 0;
            var activity = typeof(BridgeService).GetField("_readAntigravityActivity", BindingFlags.Instance | BindingFlags.NonPublic);
            activity.SetValue(bridge, new Func<bool>(() => Volatile.Read(ref running) != 0));
            using (var sync = new PaperSync(bridge, usage, null, config, antigravity))
            {
                bridge.Start();
                var watch = Stopwatch.StartNew();
                link.EmitInfo(info);
                R02DeviceInfo firstIdentity = bridge.PaperIdentity;
                var duplicate = (byte[])info.Clone();
                duplicate[6]++;
                link.EmitInfo(duplicate);
                bool firstPacket = SpinWait.SpinUntil(() => link.HasPage(0), retry ? 3500 : 1800);
                Check(firstPacket && ReferenceEquals(firstIdentity, bridge.PaperIdentity) && link.QuotaBeginFailed == retry,
                    (retry ? "startup quota recovers after one transient USB send refusal" :
                    "first paper quota packet reaches USB while Codex is still opening, even with duplicate INFO")
                    + " (" + watch.ElapsedMilliseconds + " ms)");
                Check(SpinWait.SpinUntil(() => link.HasPage(1, PaperClient.Crc32(PaperRender.Heatmap(usage.Report, DateTimeOffset.Now))), 1800),
                    "Page 1 sends the local heatmap independently of the slow account request");

                var now = DateTimeOffset.Now;
                var fresh = new QuotaSnapshot(87, 68, null, null, now, false, 300, 10080, "");
                uint expected = PaperClient.Crc32(PaperRender.QuotaDual(fresh, null, now, true, usage.Report));
                codex.Publish(fresh);
                Check(SpinWait.SpinUntil(() => link.HasPage(0, expected), 1800) && !codex.PendingRefresh.IsCompleted,
                    "first usable rate limit updates the board before the rest of the account refresh completes");
                codex.FinishRefresh();
                Check(SpinWait.SpinUntil(() => sync.LastStatisticsSync.HasValue, 1800),
                    "startup records both statistics pages after acknowledgement");
                if (!retry)
                {
                    Check(antigravity.RefreshNowAsync().Wait(1800) &&
                        SpinWait.SpinUntil(() => link.HasPage(0, PaperClient.Crc32(PaperRender.QuotaDual(fresh, gemini, now, true, usage.Report))), 1800),
                        "Page 0 picks up the shared Antigravity quota as soon as it arrives");
                    config.PaperShowQuotaReset = false;
                    Check(sync.RefreshAsync().Wait(1800) &&
                        link.HasPage(0, PaperClient.Crc32(PaperRender.QuotaDual(fresh, gemini, now, false, usage.Report))),
                        "Page 0 sends the configured reset visibility to the board");
                    int page0Transfers = link.PageTransfers(0), page1Transfers = link.PageTransfers(1);
                    Check(sync.RefreshAsync().Wait(1800) && link.PageTransfers(0) == page0Transfers &&
                        link.PageTransfers(1) == page1Transfers, "unchanged statistics pixels skip repeat USB transfers");
                    Volatile.Write(ref running, 1);
                    Check(SpinWait.SpinUntil(() => link.LastStatusState == 2, 1800),
                        "Antigravity activity is sent to R0.2 as the running STATUS byte");
                    Volatile.Write(ref running, 0);
                    Check(SpinWait.SpinUntil(() => link.LastStatusState == 1, 1800),
                        "completed Antigravity activity is sent to R0.2 as the idle STATUS byte");
                }
            }
        }
    }

    private static void CheckOfflineNotePersistence(byte[] info, string output)
    {
        string profile = Path.Combine(output, "offline-note-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        var config = AppConfig.LoadR02(profile);
        config.PaperEodEnabled = false;
        var codex = new DelayedQuotaSource();
        codex.Publish(new QuotaSnapshot(80, 70, null, null, DateTimeOffset.Now, false, 300, 10080, ""));
        codex.FinishRefresh();
        int notifications = 0;
        using (var link = new SimulatedPaperLink())
        using (var usage = new LocalUsageService(profile))
        using (var bridge = MockPaperBridge(config, link, codex))
        using (var sync = new PaperSync(bridge, usage, profile, config, null))
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var noteChanged = typeof(PaperSync).GetEvent("NoteChanged", flags);
            Action onChanged = () => Interlocked.Increment(ref notifications);
            noteChanged.GetAddMethod(true).Invoke(sync, new object[] { onChanged });
            var renderOffline = typeof(PaperRender).GetMethod("Note", BindingFlags.Static | BindingFlags.NonPublic, null,
                new[] { typeof(string), typeof(DateTimeOffset), typeof(bool), typeof(bool) }, null);
            byte[] expectedPixels = (byte[])renderOffline.Invoke(null, new object[] { "离线脱机便签", DateTimeOffset.Now, false, true });
            Check(sync.SyncNoteAsync("离线脱机便签").GetAwaiter().GetResult() &&
                Volatile.Read(ref notifications) == 1 &&
                sync.Render(2, null, DateTimeOffset.Now).SequenceEqual(expectedPixels) &&
                File.Exists(Path.Combine(profile, "paper-note.bin")),
                "note saves standalone to desktop cache when R0.2 is disconnected");

            uint noteCrc = PaperClient.Crc32(expectedPixels);
            bridge.Start();
            link.EmitInfo(info);
            Check(SpinWait.SpinUntil(() => link.HasPage(2, noteCrc), 1800),
                "previously saved offline note syncs automatically when R0.2 connects");
        }
    }

    private static void CheckConfiguredSlots(byte[] info, string output)
    {
        string profile = Path.Combine(output, "slot-fixture-" + Guid.NewGuid().ToString("N"));
        var config = AppConfig.LoadR02(profile);
        config.PaperEodEnabled = false;
        config.PaperSlot0 = "heatmap_24h";
        config.PaperSlot1 = "token_curve";
        config.PaperSlot2 = "quota_codex";
        var codex = new DelayedQuotaSource();
        var now = DateTimeOffset.Now;
        var quota = new QuotaSnapshot(87, 68, now.AddHours(4), now.AddDays(1), now, false, 300, 10080, "");
        codex.Publish(quota);
        codex.FinishRefresh();
        using (var link = new SimulatedPaperLink())
        using (var usage = new LocalUsageService(profile))
        using (var bridge = MockPaperBridge(config, link, codex))
        using (var sync = new PaperSync(bridge, usage, Path.GetDirectoryName(config.ConfigPath), config, null))
        {
            bridge.Start();
            link.EmitInfo(info);
            Check(SpinWait.SpinUntil(() => sync.LastStatisticsSync.HasValue, 1800), "assigned dynamic slots complete their first refresh");
            now = DateTimeOffset.Now;
            Check(sync.Render(0, null, now).SequenceEqual(PaperRender.Heatmap(usage.Report, now, "24h")) &&
                sync.Render(1, null, now).SequenceEqual(PaperRender.Heatmap(usage.Report, now)) &&
                sync.Render(2, null, now).SequenceEqual(PaperRender.QuotaDual(quota, null, now, true, usage.Report)) &&
                Enumerable.Range(0, 3).All(slot => link.HasPage((byte)slot, PaperClient.Crc32(sync.Render((byte)slot, null, now)))) &&
                !link.WasShown(2), "legacy token curve and classic quota settings render the daily heatmap and dual quota with show=false");
            config.Save();
            var migrated = AppConfig.LoadR02(profile);
            Check(migrated.PaperSlot0 == "heatmap_24h" && migrated.PaperSlot1 == "heatmap_70d" && migrated.PaperSlot2 == "quota_dual",
                "the profile reload resolves both legacy IDs to their replacements");
            codex.Publish(new QuotaSnapshot(87, 68, quota.PrimaryResetsAt, quota.SecondaryResetsAt,
                now.AddMinutes(1), false, 300, 10080, ""));
            int quotaWrites = link.PageTransfers(2), heatmapWrites = link.PageTransfers(1);
            Check(sync.RefreshAsync().Wait(1800) && quotaWrites == link.PageTransfers(2) && heatmapWrites == link.PageTransfers(1),
                "observation timestamps do not resend unchanged dual quota or heatmap pixels");

            config.PaperSlot0 = "note";
            config.PaperSlot1 = "webhook";
            config.PaperSlot2 = "note";
            Check(sync.RefreshAsync().Wait(1800) && link.HasPage(1, PaperClient.Crc32(sync.Render(1, null, now))),
                "the legacy webhook ID reassigned at runtime renders as a note");
            Check(sync.SyncNoteAsync("继续向前").GetAwaiter().GetResult(), "saving a note updates the existing cache file");
            uint note = PaperClient.Crc32(sync.Render(2, null, now));
            Check(link.HasPage(0, note) && link.HasPage(2, note) && !link.WasShown(0) && link.WasShown(2) &&
                sync.Render(0, null, now.AddDays(1)).SequenceEqual(sync.Render(2, "继续向前", now)),
                "only an assigned Page 2 note can force-show and all assigned notes reuse the same saved pixels");
            config.PaperSlot2 = "quota_dual";
            int page2 = link.PageTransfers(2);
            Check(sync.SyncNoteAsync("再次继续").GetAwaiter().GetResult() && link.PageTransfers(2) == page2 &&
                link.HasPage(0, PaperClient.Crc32(sync.Render(0, null, now))), "manual note preserves another component assigned to Page 2");
        }
    }

    private static void CheckQrAndReceiptSlots(byte[] info, string output)
    {
        string profile = Path.Combine(output, "qr-receipt-fixture-" + Guid.NewGuid().ToString("N"));
        var config = AppConfig.LoadR02(profile);
        config.PaperSlot1 = "wechat_qr";
        config.PaperSlot2 = "eod_receipt";
        config.PaperEodEnabled = false;
        config.PaperEodStyle = "daily";
        var now = DateTimeOffset.Now;
        var quota = new QuotaSnapshot(90, 68, null, null, now, false, 300, 10080, "");
        var codex = new DelayedQuotaSource();
        codex.Publish(quota);
        codex.FinishRefresh();
        string sessions = Path.Combine(profile, "sessions");
        Directory.CreateDirectory(sessions);
        string log = Path.Combine(sessions, "receipt-fixture.jsonl");
        File.WriteAllText(log, "");
        var dailyTokens = new long[24];
        using (var link = new SimulatedPaperLink(simulatePaperStatus: true))
        using (var usage = new LocalUsageService(profile))
        using (var bridge = MockPaperBridge(config, link, codex))
        using (var sync = new PaperSync(bridge, usage, null, config, null))
        {
            bridge.Start();
            // Dynamic slots must also work on firmware without the optional startup page.
            link.EmitInfo(info.Take(36).ToArray());
            Check(SpinWait.SpinUntil(() => sync.LastStatisticsSync.HasValue, 1800) &&
                link.HasPage(1, PaperClient.Crc32(PaperRender.WeChatQr())) && !sync.IsStartupReady,
                "the slot sends the embedded QR on a simulated R0.2 without startup support");
            int qrWrites = link.PageTransfers(1);
            config.PaperQrPhone = "138-0000-0000";
            uint qrCrc = PaperClient.Crc32(PaperRender.WeChatQr(config.PaperQrPhone, DateTimeOffset.Now));
            typeof(PaperSync).GetMethod("QueueQrUpdate", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(sync, null);
            Check(SpinWait.SpinUntil(() => link.HasPage(1, qrCrc), 1800) && sync.RefreshAsync().Wait(1800) &&
                link.PageTransfers(1) == qrWrites + 1, "the configured QR footer syncs and an identical frame skips retransmission");
            int before = link.PageTransfers(2);
            link.ReportSelection(2);
            now = DateTimeOffset.Now;
            string timestamp = now.ToString("o", CultureInfo.InvariantCulture);
            File.WriteAllLines(log, new[] {
                "{\"timestamp\":\"" + timestamp + "\",\"type\":\"session_meta\",\"payload\":{\"id\":\"receipt-fixture\"}}",
                "{\"timestamp\":\"" + timestamp + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\"," +
                    "\"info\":{\"total_token_usage\":{\"input_tokens\":120000,\"output_tokens\":30000}}}}"
            });
            dailyTokens[now.Hour] = 150000;
            var receipt = PaperRender.EndOfDayStartup(
                new EndOfDaySummary(now, 120000, 30000, 1, now.Hour, dailyTokens, 68), "receipt");
            Check(sync.RefreshAsync().Wait(1800) && usage.Report.Totals.TotalTokens == 150000,
                "refresh scans the newly written receipt usage fixture");
            Check(sync.Render(2, null, now).SequenceEqual(receipt), "the receipt preview matches today's usage and weekly quota");
            Check(link.PageTransfers(2) == before + 1 && link.HasPage(2, PaperClient.Crc32(receipt)) &&
                !link.WasShown(2) && link.PageTransfers(PaperClient.StartupPage) == 0,
                "the selected side-key slot receives today's receipt independently of the startup page");
            Check(link.HasPage(0, PaperClient.Crc32(PaperRender.QuotaDual(quota, null, DateTimeOffset.Now, true, usage.Report))),
                "Page 0 receives the quota card with the current local usage report");
            int writes = link.PageTransfers(2);
            Check(sync.RefreshAsync().Wait(1800) && link.PageTransfers(2) == writes,
                "matching CRC skips a rewrite while the receipt is selected");
            link.ReportSelection(2, fault: true);
            Check(sync.RefreshAsync().Wait(1800) && link.PageTransfers(2) == writes + 1,
                "display fault allows the selected receipt to be retried");
        }
    }

    private static void CheckEndOfDayTriggers(byte[] info, string output)
    {
        string profile = Path.Combine(output, "eod-fixture-" + Guid.NewGuid().ToString("N"));
        var config = AppConfig.LoadR02(profile);
        config.PaperEodEnabled = false;
        var codex = new DelayedQuotaSource();
        var first = LocalTime(DateTime.Today.AddDays(10), 17, 55);
        string sessions = Path.Combine(profile, "sessions");
        Directory.CreateDirectory(sessions);
        string manualLog = Path.Combine(sessions, "manual.jsonl");
        File.WriteAllText(manualLog, "");
        codex.Publish(new QuotaSnapshot(87, 68, null, null, first, false, 300, 10080, ""));
        codex.FinishRefresh();
        using (var gemini = new AntigravityQuotaService(() => new AntigravityQuota(.5m, .92m)))
        using (var link = new SimulatedPaperLink())
        using (var usage = new LocalUsageService(profile))
        using (var bridge = MockPaperBridge(config, link, codex))
        {
            gemini.RefreshNowAsync().GetAwaiter().GetResult();
            bridge.Start();
            link.EmitInfo(info.Take(36).ToArray());
            using (var sync = new PaperSync(bridge, usage, null, config, gemini))
            {
                Check(SpinWait.SpinUntil(() => sync.LastStatisticsSync.HasValue, 1800), "startup capability fixture is ready");
                SetUsageDay(usage, first);
                config.PaperEodEnabled = true;
                Check(!TryEod(sync, true, first).GetAwaiter().GetResult() && !TryEod(sync, false, first).GetAwaiter().GetResult() &&
                    link.PageTransfers(3) == 0, "firmware without Page 3 support skips all statistics startup writes");
                config.PaperEodEnabled = false;
                link.EmitInfo(info);
                Check(SpinWait.SpinUntil(() => sync.LastStatisticsSync.HasValue && sync.IsStartupReady, 1800), "Page 3 capability can be picked up on re-identification");
                SetUsageDay(usage, first);
                Check(!TryEod(sync, true, first).GetAwaiter().GetResult() && !TryEod(sync, false, first).GetAwaiter().GetResult(),
                    "disabled hourly updates skip the clock and Windows session events");
                config.PaperEodEnabled = true;
                config.PaperEodOnLockOrShutdown = false;
                Check(!TryEod(sync, true, first).GetAwaiter().GetResult() && link.PageTransfers(3) == 0,
                    "the lock and shutdown preference gates session events independently of the clock");
                var callbacks = Enumerable.Range(0, 8).Select(_ => TryEod(sync, false, first)).ToArray();
                Check(Task.WaitAll(callbacks, 3500) && callbacks.Any(task => task.Result) && link.PageTransfers(3) == 1,
                    "concurrent hourly checks commit just once before the former 18:30 threshold");
                var hourly = new long[24];
                hourly[9] = 520000;
                hourly[15] = 1320000;
                uint expected = PaperClient.Crc32(PaperRender.EndOfDayStartup(new EndOfDaySummary(first, 1420000, 420000, 2, 15, hourly, 68, 92)));
                Check(sync.Startup.ImageCrc == expected && sync.Startup.Text == EndOfDaySummary.DefaultSignoff,
                    "startup record uses today's input/output, distinct sessions, full-day peak, and both weekly quotas");
                var nextHour = first.AddMinutes(5);
                int queries = link.StartupQueries;
                Check(!TryEod(sync, false, first.AddMinutes(1)).GetAwaiter().GetResult() && link.StartupQueries == queries &&
                    !TryEod(sync, false, nextHour).GetAwaiter().GetResult() && link.StartupQueries == queries + 1 && link.PageTransfers(3) == 1,
                    "crossing a local hour rechecks the board CRC and an idle hour has zero Page 3 writes");

                SetUsageDay(usage, nextHour.AddMinutes(1), 235000);
                config.PaperEodOnLockOrShutdown = true;
                Check(TryEod(sync, true, nextHour.AddMinutes(1)).GetAwaiter().GetResult() &&
                    !TryEod(sync, true, nextHour.AddMinutes(2)).GetAwaiter().GetResult() && link.PageTransfers(3) == 2,
                    "lock or shutdown syncs changed usage during the same hour and skips identical pixels");

                var followingHour = nextHour.AddHours(1);
                SetUsageDay(usage, followingHour, 370000);
                config.PaperEodStyle = "daily";
                config.PaperEodSignoff = "继续向前";
                link.DropNextStartupQueryReply = true;
                Check(EndOfDayIoFailure(TryEod(sync, false, followingHour)) && link.PageTransfers(3) == 2,
                    "a missing CRC response prevents a blind startup write");
                link.FailNextStartupBegin = true;
                Check(EndOfDayIoFailure(TryEod(sync, false, followingHour)) && link.PageTransfers(3) == 2 &&
                    TryEod(sync, false, followingHour).GetAwaiter().GetResult() && link.PageTransfers(3) == 3 && sync.Startup.Text == "继续向前",
                    "a failed transfer leaves the same hour eligible for retry");

                var lostAck = followingHour.AddHours(1);
                SetUsageDay(usage, lostAck, 560000);
                config.Save();
                link.DropNextStartupEndAck = true;
                Check(EndOfDayIoFailure(TryEod(sync, false, lostAck)) && link.PageTransfers(3) == 4 &&
                    File.Exists(Path.Combine(Path.GetDirectoryName(config.ConfigPath), "paper-eod.bin")),
                    "a lost END ACK leaves a durable copy of the candidate bitmap");
            }
            var reloaded = AppConfig.LoadR02(profile);
            using (var sync = new PaperSync(bridge, usage, null, reloaded, gemini))
            {
                var lostAck = first.AddMinutes(5).AddHours(2);
                Check(!TryEod(sync, false, lostAck).GetAwaiter().GetResult() && link.PageTransfers(3) == 4 &&
                    !TryEod(sync, true, lostAck.AddMinutes(1)).GetAwaiter().GetResult(),
                    "restart reconciles a lost commit ACK by reading the persisted bitmap CRC without erasing Flash again");
                CheckStartupFollow(sync);

                var midnight = LocalTime(first.LocalDateTime.Date.AddDays(1), 0);
                Check(!TryEod(sync, false, midnight).GetAwaiter().GetResult() && link.PageTransfers(3) == 4,
                    "a previous day's report is not treated as a confirmed zero at midnight");
                SetUsageReport(usage, Report(midnight, new List<UsageActivityEvent>()));
                Check(TryEod(sync, false, midnight).GetAwaiter().GetResult() && link.PageTransfers(3) == 5 &&
                    !TryEod(sync, false, midnight.AddHours(1)).GetAwaiter().GetResult(),
                    "a fresh scan can show zero usage for a new day and the next idle hour skips a write");

                reloaded.PaperEodEnabled = false;
                var manual = typeof(PaperSync).GetMethod("SyncEndOfDayAsync", BindingFlags.Instance | BindingFlags.NonPublic);
                Func<string, bool> settle = signoff => ((Task<bool>)manual.Invoke(sync, new object[] { signoff })).GetAwaiter().GetResult();
                var now = DateTimeOffset.Now;
                string timestamp = now.ToString("o", CultureInfo.InvariantCulture);
                File.AppendAllLines(manualLog, new[] {
                    "{\"timestamp\":\"" + timestamp + "\",\"type\":\"session_meta\",\"payload\":{\"id\":\"manual\"}}",
                    "{\"timestamp\":\"" + timestamp + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\"," +
                        "\"info\":{\"total_token_usage\":{\"input_tokens\":1000,\"output_tokens\":800}}}}"
                });
                Check(settle("明日继续") && sync.Startup.Text == "明日继续" && link.PageTransfers(3) == 6 &&
                    settle("明日继续") && link.PageTransfers(3) == 6 && settle("继续向前") && link.PageTransfers(3) == 7,
                    "manual sync works with hourly updates disabled and writes only changed pixels");
            }
        }
    }

    private static void CheckStartupFollow(PaperSync sync)
    {
        byte[] status = { 3, 3, 0, 8, 0, 0, 0, 0 };
        Array.Copy(BitConverter.GetBytes(sync.Startup.ImageCrc), 0, status, 4, 4);
        var displayed = Activator.CreateInstance(typeof(PaperStatus), BindingFlags.Instance | BindingFlags.NonPublic,
            null, new object[] { status }, null);
        var follow = typeof(PaperSync).GetMethod("GetFollowFrame", BindingFlags.Instance | BindingFlags.NonPublic);
        Check(follow.Invoke(sync, new object[] { displayed, null }) != null,
            "the desktop can follow the board's exact end-of-day startup bitmap after a restart");
    }

    private static BridgeService MockPaperBridge(AppConfig config, SimulatedPaperLink link, ICodexStatusSource codex)
    {
        var bridge = (BridgeService)Activator.CreateInstance(typeof(BridgeService), BindingFlags.Instance | BindingFlags.NonPublic,
            null, new object[] { config, link, codex, new FakeDeepSeekSource() }, null);
        Set(bridge, "UsesPaper", true);
        Set(bridge, "Paper", new PaperClient(link, () => bridge.CanSyncPaper));
        return bridge;
    }

    private static void SetUsageDay(LocalUsageService usage, DateTimeOffset now, long extra = 0)
    {
        var report = Report(now.AddSeconds(-1), new List<UsageActivityEvent>());
        var rows = new List<UsageRow>();
        long[] input = { 400000 + extra, 300000, 720000, 990000, 990000 };
        long[] output = { 120000, 100000, 200000, 0, 0 };
        for (int i = 0; i < input.Length; i++)
        {
            var row = new UsageRow();
            var activity = i == 0 ? LocalTime(now.LocalDateTime.Date, 9) : i == 3 ? now.AddDays(-1) :
                i == 4 ? LocalTime(now.LocalDateTime.Date, 23, 59) : LocalTime(now.LocalDateTime.Date, 15);
            Set(row, "LastActivity", activity);
            Set(row, "Day", activity.LocalDateTime.Date);
            Set(row, "SessionId", i < 2 ? "same-session" : "other-session");
            Set(row, "InputTokens", input[i]);
            Set(row, "OutputTokens", output[i]);
            rows.Add(row);
        }
        Set(report, "Rows", rows.AsReadOnly());
        var hourly = new decimal[24];
        hourly[9] = 520000 + extra;
        hourly[15] = 1320000;
        typeof(UsageReport).GetProperty("TodayHourlyTokens", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(report, Array.AsReadOnly(hourly), null);
        SetUsageReport(usage, report);
    }

    private static void SetUsageReport(LocalUsageService usage, UsageReport report)
    {
        typeof(LocalUsageService).GetField("report", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(usage, report);
    }

    private static Task<bool> TryEod(PaperSync sync, bool session, DateTimeOffset now)
    {
        var trigger = typeof(PaperSync).GetMethod("TryEndOfDayAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        return (Task<bool>)trigger.Invoke(sync, new object[] { session, now });
    }

    private static bool EndOfDayIoFailure(Task<bool> task)
    {
        try { task.GetAwaiter().GetResult(); return false; }
        catch (IOException) { return true; }
    }

    private sealed class DelayedQuotaSource : ICodexStatusSource
    {
        private readonly TaskCompletionSource<bool> refresh = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile QuotaSnapshot quota = QuotaSnapshot.EmptyStale();
        public event Action Changed;
        public event Action<string> StatusChanged { add { } remove { } }
        public QuotaSnapshot Quota { get { return quota; } }
        public int State { get { return CodexStatusProvider.CodexStateIdle; } }
        public string StatusText { get { return "mock"; } }
        public Task PendingRefresh { get { return refresh.Task; } }
        public Task StartAsync() { return Task.FromResult(true); }
        public Task RefreshQuotaAsync() { return refresh.Task; }
        public void Publish(QuotaSnapshot current)
        {
            quota = current;
            var handler = Changed;
            if (handler != null) handler();
        }
        public void FinishRefresh() { refresh.TrySetResult(true); }
        public void Stop() { FinishRefresh(); }
        public void Dispose() { Stop(); }
    }

    private sealed class SimulatedPaperLink : IDeviceLink
    {
        public event Action<byte, byte[]> FrameReceived;
        public event Action Connected { add { } remove { } }
        public event Action Disconnected { add { } remove { } }
        public event Action<string> StatusChanged { add { } remove { } }
        public bool IsConnected { get { return true; } }
        public string PortName { get { return "mock"; } }
        public void ConfigurePort(string name) { }
        public void Start() { }
        public void Pause() { }
        public void Reconnect() { }
        public void Dispose() { }
        public readonly List<byte> Received = new List<byte>();
        public int ChunkCount;
        private ushort _id;
        private uint _crc;
        private byte _page;
        private bool _show;
        private byte[] _startupRecord;
        private readonly List<Tuple<byte, uint, bool>> completed = new List<Tuple<byte, uint, bool>>();
        private readonly bool failFirstQuotaBegin;
        private readonly bool simulatePaperStatus;
        private byte selected = 3, available;
        private readonly uint[] pageCrcs = new uint[4];
        private bool displayFault;
        private int lastStatusState = -1;
        private int startupQueries;
        public int LastStatusState { get { return Volatile.Read(ref lastStatusState); } }
        public int StartupQueries { get { return Volatile.Read(ref startupQueries); } }
        public bool QuotaBeginFailed { get; private set; }
        public volatile bool FailNextStartupBegin;
        public volatile bool DropNextStartupQueryReply;
        public volatile bool DropNextStartupEndAck;

        public SimulatedPaperLink(bool failFirstQuotaBegin = false, bool simulatePaperStatus = false)
        {
            this.failFirstQuotaBegin = failFirstQuotaBegin;
            this.simulatePaperStatus = simulatePaperStatus;
        }

        public bool HasPage(byte page, uint? crc = null)
        {
            lock (completed) return completed.Any(item => item.Item1 == page && (!crc.HasValue || item.Item2 == crc.Value));
        }

        public int PageTransfers(byte page)
        {
            lock (completed) return completed.Count(item => item.Item1 == page);
        }

        public bool WasShown(byte page)
        {
            lock (completed) return completed.Any(item => item.Item1 == page && item.Item3);
        }

        public bool LastWriteWasShown(byte page)
        {
            lock (completed) return completed.Last(item => item.Item1 == page).Item3;
        }

        public void ReportSelection(byte page, bool fault = false, byte? installedPages = null)
        {
            byte[] status;
            lock (completed)
            {
                selected = page;
                displayFault = fault;
                if (installedPages.HasValue) available = installedPages.Value;
                status = new[] { selected, selected, (byte)(fault ? 1 : 0), available }
                    .Concat(BitConverter.GetBytes(pageCrcs[selected])).ToArray();
            }
            var receiver = FrameReceived;
            if (receiver != null) receiver(FrameCodec.MsgPaperStatus, status);
        }

        public int ReaderStarts;
        public byte[] InkBytes;
        public void GameState(byte[] data){FrameReceived(FrameCodec.MsgInkState,data);}
        public void EmitInfo(byte[] info)
        {
            var receiver = FrameReceived;
            if (receiver != null) receiver(FrameCodec.MsgInfo, info);
        }

        public bool Send(byte type, byte[] bytes)
        {
            if(type==FrameCodec.MsgReaderEnter && Encoding.ASCII.GetString(bytes)=="R02MSC01"){
                ReaderStarts++;
                FrameReceived(FrameCodec.MsgAck,new byte[]{type,0});
                return true;
            }
            if(type==FrameCodec.MsgInkCtrl){InkBytes=bytes;return true;}
            if (type == FrameCodec.MsgStatus)
            {
                Volatile.Write(ref lastStatusState, bytes[0]);
                return true;
            }
            if (type == FrameCodec.MsgPaperBegin)
            {
                if (bytes[0] == 3 && FailNextStartupBegin)
                {
                    FailNextStartupBegin = false;
                    return false;
                }
                if (bytes[0] == 0 && failFirstQuotaBegin && !QuotaBeginFailed)
                {
                    QuotaBeginFailed = true;
                    return false;
                }
                Received.Clear();
                ChunkCount = 0;
                _page = bytes[0];
                _show = bytes[1] != 0;
                _id = BitConverter.ToUInt16(bytes, 2);
                _crc = BitConverter.ToUInt32(bytes, 4);
            }
            else if (type == FrameCodec.MsgPaperData)
            {
                if (BitConverter.ToUInt16(bytes, 0) != _id ||
                    BitConverter.ToUInt16(bytes, 2) != Received.Count)
                    throw new IOException("Chunk identity or sequence differed");
                Received.AddRange(bytes.Skip(4));
                ChunkCount++;
            }
            else if (type == FrameCodec.MsgPaperEnd)
            {
                if (Received.Count != (_page == 3 ? 5128 : 5000) || PaperClient.Crc32(Received.ToArray()) != _crc)
                    throw new IOException("Received data differed");
                lock (completed)
                {
                    completed.Add(Tuple.Create(_page, _crc, _show));
                    if (_page == 3) _startupRecord = Received.ToArray();
                    available |= (byte)(1 << _page);
                    pageCrcs[_page] = _crc;
                }
                if (simulatePaperStatus && _page != 3) ReportSelection(_show ? _page : selected);
                if (_page == 3 && DropNextStartupEndAck)
                {
                    DropNextStartupEndAck = false;
                    return true;
                }
            }
            else if (type == FrameCodec.MsgPaperQuery && simulatePaperStatus)
            {
                ReportSelection(selected, displayFault);
                return true;
            }
            else if (type == FrameCodec.MsgPaperStartupQuery)
            {
                Interlocked.Increment(ref startupQueries);
                if (DropNextStartupQueryReply)
                {
                    DropNextStartupQueryReply = false;
                    return true;
                }
                byte[] record;
                lock (completed) record = _startupRecord;
                var receiver = FrameReceived;
                if (receiver != null)
                {
                    if (record == null)
                        receiver(FrameCodec.MsgPaperStartupText, BitConverter.GetBytes(PaperClient.Crc32(PaperRender.Startup(null))));
                    else
                    {
                        uint crc = PaperClient.Crc32(record.Take(5000).ToArray());
                        receiver(FrameCodec.MsgPaperStartupText, BitConverter.GetBytes(crc)
                            .Concat(record.Skip(5001).Take(record[5000])).ToArray());
                    }
                }
                return true;
            }
            else return false;
            var frame = FrameReceived;
            if (frame != null) frame(FrameCodec.MsgAck, new byte[] {
                type, 0, (byte)_id, (byte)(_id >> 8), (byte)Received.Count, (byte)(Received.Count >> 8)
            });
            return true;
        }
    }
}
