using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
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
    internal const string SampleNote = "先测 USB 恢复\n核对设备与版本\n检查断电重连\n记录测试结果\n发给硬件小组";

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

    private static bool RejectsNote(string note)
    {
        try { PaperRender.Note(note, SampleTime); return false; }
        catch (ArgumentException) { return true; }
    }

    public static int Main(string[] args)
    {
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
        Check(PaperRender.Note(new string('便', 55), SampleTime).Length == 5000 &&
            RejectsNote(new string('便', 56)) && RejectsNote("a\nb\nc\nd\ne\nf") &&
            RejectsNote("\uD83D\uDE00"), "16 px text wrapping and oversized or missing glyph detection");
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

        Directory.CreateDirectory(args[0]);
        try
        {
            CheckStatisticsStartup(info, Path.Combine(args[0], "startup-fixture"), false);
            CheckStatisticsStartup(info, Path.Combine(args[0], "startup-fixture"), true);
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

    private static void CheckStatisticsStartup(byte[] info, string usageHome, bool retry)
    {
        Directory.CreateDirectory(Path.Combine(usageHome, "sessions"));
        var codex = new DelayedQuotaSource();
        using (var link = new SimulatedPaperLink(retry))
        using (var usage = new LocalUsageService(usageHome))
        using (var bridge = (BridgeService)Activator.CreateInstance(typeof(BridgeService),
            BindingFlags.Instance | BindingFlags.NonPublic, null,
            new object[] { AppConfig.CreateDefault(), link, codex, new FakeDeepSeekSource() }, null))
        {
            Set(bridge, "UsesPaper", true);
            Set(bridge, "Paper", new PaperClient(link, () => bridge.CanSyncPaper));
            using (var sync = new PaperSync(bridge, usage))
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
                Check(SpinWait.SpinUntil(() => link.HasPage(1), 1800),
                    "local curve sends independently of the slow account request");

                var now = DateTimeOffset.Now;
                var fresh = new QuotaSnapshot(87, 68, null, null, now, false, 300, 10080, "");
                uint expected = PaperClient.Crc32(PaperRender.Quota(fresh, now));
                codex.Publish(fresh);
                Check(SpinWait.SpinUntil(() => link.HasPage(0, expected), 1800) && !codex.PendingRefresh.IsCompleted,
                    "first usable rate limit updates the board before the rest of the account refresh completes");
                codex.FinishRefresh();
                Check(SpinWait.SpinUntil(() => sync.LastStatisticsSync.HasValue, 1800),
                    "startup records both statistics pages after acknowledgement");
            }
        }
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
        private readonly List<Tuple<byte, uint>> completed = new List<Tuple<byte, uint>>();
        private readonly bool failFirstQuotaBegin;
        public bool QuotaBeginFailed { get; private set; }

        public SimulatedPaperLink(bool failFirstQuotaBegin = false)
        {
            this.failFirstQuotaBegin = failFirstQuotaBegin;
        }

        public bool HasPage(byte page, uint? crc = null)
        {
            lock (completed) return completed.Any(item => item.Item1 == page && (!crc.HasValue || item.Item2 == crc.Value));
        }

        public void EmitInfo(byte[] info)
        {
            var receiver = FrameReceived;
            if (receiver != null) receiver(FrameCodec.MsgInfo, info);
        }

        public bool Send(byte type, byte[] bytes)
        {
            if (type == FrameCodec.MsgPaperBegin)
            {
                if (bytes[0] == 0 && failFirstQuotaBegin && !QuotaBeginFailed)
                {
                    QuotaBeginFailed = true;
                    return false;
                }
                Received.Clear();
                ChunkCount = 0;
                _page = bytes[0];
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
                lock (completed) completed.Add(Tuple.Create(_page, _crc));
            }
            else if (type == FrameCodec.MsgPaperStartupQuery && _page == 3)
            {
                var receiver = FrameReceived;
                if (receiver != null)
                {
                    uint crc = PaperClient.Crc32(Received.Take(5000).ToArray());
                    receiver(FrameCodec.MsgPaperStartupText, BitConverter.GetBytes(crc)
                        .Concat(Received.Skip(5001).Take(Received[5000])).ToArray());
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
