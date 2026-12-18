using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;
using CodexToolsHost.Usage;
using CodexToolsHost.Protocol;
using CodexToolsHost.UI;
using CodexToolsHost.Model;

internal static class HostTokenSpeedTests
{
    static int checks;
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
    static void Check(bool value, string label) { checks++; if (!value) throw new Exception(label); }
    static Dictionary<string, object> Obj(object value) { return (Dictionary<string, object>)value; }
    static long Number(Dictionary<string, object> value, string key) { return Convert.ToInt64(value[key]); }
    static void Fixtures(string file)
    {
        foreach (var raw in (object[])Json.DeserializeObject(File.ReadAllText(file)))
        {
            var test = Obj(raw); var tracker = new TokenSpeedTracker();
            var records = (object[])test["records"]; int consumed = 0;
            foreach (var item in (object[])test["checks"])
            {
                var expected = Obj(item);
                while (consumed < Number(expected, "after")) tracker.Observe(Obj(records[consumed++]), null);
                var actual = tracker.Snapshot(DateTimeOffset.FromUnixTimeMilliseconds(Number(expected, "now")), true);
                object rate = expected["rate"];
                Check(rate == null ? !actual.TokensPerSecond.HasValue : actual.TokensPerSecond.HasValue &&
                    Math.Abs(actual.TokensPerSecond.Value - Convert.ToDouble(rate)) < .000001, test["name"] + " rate");
                Check(actual.ActiveSessions == Number(expected, "active") && actual.MeasuredSessions == Number(expected, "measured") &&
                    actual.SessionCount == Number(expected, "sources"), test["name"] + " source lifecycle");
            }
        }
    }
    static string Row(string type, object payload, DateTimeOffset at)
    { return Json.Serialize(new { type = type, payload = payload, timestamp = at.ToString("o") }) + "\n"; }
    static void PairedTools(string output)
    {
        string home = Path.Combine(output, "paired-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(home, "sessions"));
        string path = Path.Combine(home, "sessions", "page.jsonl");
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        string text = Row("session_meta", new { id = "test" }, now.AddSeconds(-45));
        text += Row("event_msg", new { type = "task_started", turn_id = "turn" }, now.AddSeconds(-40));
        text += Row("response_item", new { type = "function_call", arguments = "{\"call_id\":\"wrong\"}" +
            new string('x', 10000), call_id = "a" }, now.AddSeconds(-30));
        text += Row("response_item", new { type = "custom_tool_call", call_id = "b" }, now.AddSeconds(-30));
        text += Row("token_usage_record", new { turn_id = "turn", response_id = "one",
            usage = new { input_tokens = 100, output_tokens = 350, total_tokens = 450 } }, now.AddSeconds(-30));
        text += Row("response_item", new { type = "custom_tool_call_output", call_id = "b" }, now.AddSeconds(-28));
        text += Row("response_item", new { type = "function_call_output", call_id = "a" }, now.AddSeconds(-10));
        text += Row("response_item", new { type = "function_call_output", call_id = "a" }, now.AddSeconds(-2));
        text += Row("event_msg", new { type = "item_completed", turn_id = "turn",
            started_at_ms = now.AddSeconds(-1).ToUnixTimeMilliseconds(), completed_at_ms = now.ToUnixTimeMilliseconds(),
            item = new { type = "Reasoning", id = "short" } }, now);
        text += Row("token_usage_record", new { turn_id = "turn", response_id = "two",
            usage = new { input_tokens = 100, output_tokens = 550, total_tokens = 650 } }, now);
        File.WriteAllText(path, text);
        var speed = new UsageScanner(home).Scan(CancellationToken.None).TokenSpeed;
        // First 35/s, then 900/20=45/s in the rolling window. EMA = 38.5/s.
        Check(speed.IsReady && speed.TokensPerSecond == 38.5, "paired calls, duplicate results and nested argument text");
    }
    static void Service(string output)
    {
        string home = Path.Combine(output, "中文 service " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(home, "sessions"));
        string path = Path.Combine(home, "sessions", "page.jsonl");
        var now = DateTimeOffset.UtcNow;
        string text = Row("session_meta", new { id = "one", history_mode = "paginated" }, now.AddMinutes(-1));
        text += Row("event_msg", new { type = "task_started", turn_id = "turn" }, now.AddMilliseconds(-10500));
        text += Row("event_msg", new { type = "item_completed", thread_id = "one", turn_id = "turn",
            started_at_ms = now.AddSeconds(-3).ToUnixTimeMilliseconds(), completed_at_ms = now.AddSeconds(-1).ToUnixTimeMilliseconds(),
            item = new { type = "Reasoning", id = "reason" } }, now.AddSeconds(-1));
        text += Row("token_usage_record", new { thread_id = "one", turn_id = "turn", response_id = "response",
            usage = new { input_tokens = 1000, output_tokens = 1000, total_tokens = 2000 } }, now.AddMilliseconds(-500));
        File.WriteAllText(path, text);
        using (var service = new LocalUsageService(home))
        {
            service.Start();
            var end = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < end && (service.Report.TokenSpeed == null || service.Report.TokenSpeed.TokensPerSecond != 100)) Thread.Sleep(20);
            Check(service.Report.TokenSpeed != null && service.Report.TokenSpeed.TokensPerSecond == 100, "service uses 10s total, not 2s of reasoning");
            File.AppendAllText(path, Row("event_msg", new { type = "task_complete", turn_id = "turn" }, DateTimeOffset.UtcNow));
            end = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < end && service.Report.TokenSpeed.TokensPerSecond != 0) Thread.Sleep(20);
            Check(service.Report.TokenSpeed.TokensPerSecond == 0, "service completion reaches zero within refresh interval");
            string archived = Path.Combine(home, "archived_sessions"); Directory.CreateDirectory(archived);
            File.Copy(path, Path.Combine(archived, "copy.jsonl"));
            end = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < end && service.Report.FilesDiscovered < 2) Thread.Sleep(20);
            Check(service.Report.FilesDiscovered == 2 && service.Report.TokenSpeed.TokensPerSecond == 0 &&
                service.Report.TokenSpeed.SessionCount == 1, "discovered archive copy does not restart finished source");
        }
        var empty = new UsageScanner(Path.Combine(home, "missing")).Scan(CancellationToken.None);
        Check(!empty.TokenSpeed.IsReady && empty.TokenSpeed.CompactText() == "--/s", "unavailable directory is not fabricated idle zero");
    }
    static void Pixels(string output)
    {
        var frame = new OledUsageFrame { Flags = 165, Remaining = 78, ResetSeconds = 600000,
            Upper = 20000, Current = 7300, Input = 5300, Output = 2000, BalanceCents = 499,
            Points = Enumerable.Range(0, 76).Select(i => (byte)(4+i%29)).ToArray() };
        byte[] wire = frame.Encode(), legacy = OledPixelRenderer.RenderBits(frame, "U80K", "D1.2M");
        foreach (double? value in new double?[] { null, 0, 12.3, 300, 999.99, 999900, 2000000 })
        {
            var speed = new TokenSpeedSnapshot { IsReady = true, TokensPerSecond = value };
            Check(speed.CompactText().Length * 6 - 1 <= 41, "speed footer fits 41 pixels");
            byte[] bits = OledPixelRenderer.RenderHostBits(frame, "U80K", "D1.2M", speed);
            for (int y = 0; y < 64; y++) for (int x = 0; x < 128; x++)
            {
                if (x >= 2 && x <= 42 && y >= 56 && y <= 62) continue;
                int i = x + y / 8 * 128, mask = 1 << (y % 8);
                if ((legacy[i] & mask) != (bits[i] & mask)) throw new Exception("speed changed graph, quota, bezel or details");
            }
            Check(frame.Encode().SequenceEqual(wire), "host-only rate never mutates serial usage fields");
            string name = value.HasValue ? value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "waiting";
            using (Bitmap image = OledPixelRenderer.RenderLive(new Size(408, 216), frame, null, true, speed))
                image.Save(Path.Combine(output, "host-speed-" + name + ".png"), ImageFormat.Png);
        }
        frame.View = 1;
        Check(OledPixelRenderer.RenderBits(frame,"U80K","D1.2M").SequenceEqual(OledPixelRenderer.RenderHostBits(frame,"U80K","D1.2M",new TokenSpeedSnapshot())),
            "account daily mode is not presented as account live TPS");
        var rate = new TokenSpeedSnapshot { IsReady=true, TokensPerSecond=100 };
        foreach (byte view in new byte[] { 0, 1 })
        {
            frame.View=view;
            byte[] fresh=OledPixelRenderer.RenderHostBits(frame,"U80K","D1.2M",rate);
            frame.Flags|=OledUsageFrame.QuotaStale; byte[] staleWire=frame.Encode();
            Check(OledPixelRenderer.RenderHostBits(frame,"U80K","D1.2M",rate).SequenceEqual(fresh),
                "transient quota error retains percentage countdown and bar on host");
            Check(frame.Encode().SequenceEqual(staleWire), "host display does not alter device stale flag");
            frame.Flags=(byte)(frame.Flags & ~OledUsageFrame.QuotaKnown);
            Check(!OledPixelRenderer.RenderHostBits(frame,"U80K","D1.2M",rate).SequenceEqual(fresh),
                "cleared account quota is never restored from leftover numeric fields");
            frame.Flags|=OledUsageFrame.QuotaKnown;frame.Flags=(byte)(frame.Flags & ~OledUsageFrame.QuotaStale);
        }
        var quota=new QuotaSnapshot(78,null,DateTimeOffset.UtcNow.AddDays(3),null,DateTimeOffset.UtcNow,false,10080,null,"");
        var renderer=new QuotaHudRenderer();
        foreach(string style in new[]{"glass","minimal","classic"})
        using(var fresh=renderer.RenderActivityFrame(new Size(420,300),quota,style,0,false,"API 4.99","U0 D0",false,true,false,false,null,true))
        using(var stale=renderer.RenderActivityFrame(new Size(420,300),quota.AsStale("fixture"),style,0,false,"API 4.99","U0 D0",false,true,false,false,null,true))
        {
            bool same=true;
            foreach(var region in new[]{new Rectangle(280,8,76,24),new Rectangle(18,37,338,8)})
                for(int y=region.Top;y<region.Bottom;y++)for(int x=region.Left;x<region.Right;x++)
                    same&=fresh.GetPixel(x,y)==stale.GetPixel(x,y);
            Check(same,style+" retains last known quota number and fill during transient errors");
        }
    }
    static void Live(string output, string home)
    {
        var scanner = new UsageScanner(LocalUsageService.ResolveHome(home));
        UsageReport report = null; var start = DateTime.UtcNow;
        do { report = scanner.Scan(CancellationToken.None); } while (report.FilesPending > 0 && DateTime.UtcNow - start < TimeSpan.FromSeconds(30));
        var speed = report.TokenSpeed;
        Check(speed != null && speed.IsReady && speed.SessionCount > 0, "real native tracker initialized all local sources");
        File.WriteAllText(Path.Combine(output,"live-native.json"), Json.Serialize(new { passed=true,
            hostVersion=typeof(LocalUsageService).Assembly.GetName().Version.ToString(), files=report.FilesDiscovered,
            sources=speed.SessionCount, active=speed.ActiveSessions, measured=speed.MeasuredSessions,
            ready=speed.IsReady, rate=speed.TokensPerSecond, personalContentOrIdentityRecorded=false }));
    }
    [STAThread] static int Main(string[] args)
    {
        try
        {
            string output = Path.GetFullPath(args[1]); Directory.CreateDirectory(output);
            Fixtures(args[0]); PairedTools(output); Service(output); Pixels(output);
            if (args.Contains("--live"))
            { string home = args.FirstOrDefault(a => a.StartsWith("--probe-home=", StringComparison.Ordinal));
              Live(output, home == null ? null : home.Substring("--probe-home=".Length)); }
            Console.WriteLine("PASS " + checks + " native host TPS checks"); return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine("FAIL " + ex.Message); return 1; }
    }
}
