using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CodexToolsHost.Model;
using CodexToolsHost.Paper;
using CodexToolsHost.Tests;
using CodexToolsHost.Usage;

internal static partial class PaperHostTests
{
    private const BindingFlags InternalInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string AlertJson = "{\"template\":\"card\",\"style\":\"alert\",\"title\":\"BUILD ALERT\"," +
        "\"body\":\"构建失败\\n请检查日志\",\"footer\":\"CI / RUN 42\"}";

    private static void CheckStage3Frames(string output)
    {
        string previews = Path.GetFullPath(Path.Combine(output, "..", "r02-previews"));
        Directory.CreateDirectory(previews);
        byte[] alert = PaperRender.WebhookCard("BUILD ALERT", "构建失败\n请检查日志", "CI / RUN 42", "alert");
        byte[] info = PaperRender.WebhookCard("BUILD ALERT", "构建失败\n请检查日志", "CI / RUN 42");
        byte[] kv = PaperRender.WebhookKeyValues("设备状态",
            new[] { new KeyValuePair<string, string>("串口", "COM7"), new KeyValuePair<string, string>("状态", "已连接") });
        byte[] progress = PaperRender.WebhookProgress("BUILD", 72, "处理中", "STEP 3 / 4");
        byte[] qr = PaperRender.WebhookQr("打开文档", "https://example.org/r02", "SCAN TO OPEN");
        Check(new[] { alert, info, kv, progress, qr }.All(frame => frame.Length == 5000) &&
            Black(alert, 10, 6) && !Black(info, 10, 6) && Black(progress, 135, 103) &&
            !Black(progress, 145, 103) && PaperClient.Crc32(kv) != PaperClient.Crc32(progress),
            "all four webhook templates use native 1-bit pixels, with alert polarity and an exact progress bar");
        Check(ThrowsArgument(() => PaperRender.WebhookCard("TEST", "\U0001f642", "")) &&
            ThrowsArgument(() => PaperRender.WebhookCard("TEST", new string('格', 200), "")),
            "webhook lettering rejects unsupported glyphs and overflowing body text");
        SaveStudioPreview(previews, "webhook-notify-alert", alert);
        SaveStudioPreview(previews, "webhook-qr", qr);

        // Segno reference fingerprints for all eight masks, with padding up to the next codeword boundary.
        CheckQrReference("HELLO", "L", 21, new[] {
            0x18adc2dbu, 0xdf96938fu, 0xdc26405eu, 0x60336e5au, 0x649428c9u, 0x1f9c22beu, 0x0a2bc07cu, 0xa96366a3u });
        CheckQrReference("https://example.org/" + new string('a', 86), "M", 41, new[] {
            0xda23fe02u, 0x03c366b4u, 0xf3680ac9u, 0x727cddecu, 0xed5421c0u, 0x201a5b0du, 0xa1e8b4b9u, 0x2f42934bu });
        string utf8 = string.Concat(Enumerable.Repeat("你好", 15)) + "OK";
        CheckQrReference(utf8, "M", 41, new[] {
            0x7f57957cu, 0xa6b70dcau, 0x561c61b7u, 0xd708b692u, 0x48204abeu, 0x856e3073u, 0x049cdfc7u, 0x8a36f835u });
        CheckQrReference(string.Concat(Enumerable.Repeat("你好世界", 8)) + "完成OK", "L", 37, new[] {
            0x80a38855u, 0xc297b349u, 0x1e59abf4u, 0xf3267182u, 0xbe5e9348u, 0x6573a543u, 0x1853db61u, 0xbf37e4c1u });
        Check(PaperRender.WebhookQr("", new string('中', 35) + "A", "", "L").Length == 5000 &&
            ThrowsArgument(() => PaperRender.WebhookQr("", new string('x', 107), "", "M")) &&
            ThrowsArgument(() => PaperRender.WebhookQr("", new string('x', 135), "", "L")),
            "QR supports 106 UTF-8 bytes and checks the selected correction level's capacity");
        using (var image = PaperRender.Preview(PaperRender.WebhookQr("二维码", utf8, "SCAN", "M")))
            image.Save(Path.Combine(output, "qr-utf8-v6-m.png"), ImageFormat.Png);
        const int origin = 38, scale = 3, modules = 41;
        byte[] dense = PaperRender.WebhookQr("二维码", utf8, "SCAN", "M");
        int top = 24 + (152 - modules * scale) / 2;
        Check(Black(dense, origin, top) && !Black(dense, origin + scale, top + scale) &&
            Black(dense, origin + scale * 2, top + scale * 2) &&
            Enumerable.Range(origin - 12, modules * scale + 24).All(x => !Black(dense, x, top - 1) && !Black(dense, x, top + modules * scale)) &&
            Enumerable.Range(top, modules * scale).All(y => !Black(dense, origin - 12, y) && !Black(dense, origin + modules * scale + 11, y)),
            "QR finder modules and four-module quiet zone survive the native 200 px layout");

        byte[] gray = ImageFixture(ImageFormat.Png, Color.FromArgb(112, 112, 112));
        byte[] smooth = PaperGraphics.ImageFrame(gray, "cover", "floyd");
        int ink = Enumerable.Range(0, 200).Sum(y => Enumerable.Range(0, 200).Count(x => Black(smooth, x, y)));
        Check(ink > 21500 && ink < 23500 && PaperGraphics.ImageFrame(gray, "cover", "none").All(value => value == 0) &&
            smooth.SequenceEqual(PaperGraphics.ImageFrame(gray, "cover", "floyd")),
            "Floyd–Steinberg preserves gray coverage deterministically and differs from thresholding");
        Check(new[] { ImageFormat.Png, ImageFormat.Bmp, ImageFormat.Jpeg }.All(format =>
        {
            byte[] source = ImageFixture(format, Color.Black);
            byte[] contained = PaperGraphics.ImageFrame(source, "contain", "none");
            return !Black(contained, 100, 0) && Black(contained, 100, 100) &&
                PaperGraphics.ImageFrame(source, "cover", "none").All(value => value == 0);
        }) && PaperGraphics.ImageFrame(ImageFixture(ImageFormat.Png, Color.Transparent)).All(value => value == 255) &&
            ThrowsArgument(() => PaperGraphics.ImageFrame(new byte[] { 1, 2, 3 })) &&
            ThrowsArgument(() => PaperGraphics.ImageFrame(gray, "stretch", "none")),
            "PNG, BMP and JPEG import, centered cover/contain, alpha compositing and invalid input");
    }

    private static void CheckQrReference(string text, string ec, int size, uint[] masks)
    {
        var encode = typeof(PaperGraphics).GetMethod("QrModules", BindingFlags.Static | BindingFlags.NonPublic);
        var matrix = (bool[,])encode.Invoke(null, new object[] { text, ec });
        var bytes = new List<byte>();
        for (int y = 0; y < size; ++y)
            for (int x = 0; x < size; ++x) bytes.Add(matrix[x, y] ? (byte)1 : (byte)0);
        Check(matrix.GetLength(0) == size && masks.Contains(PaperClient.Crc32(bytes.ToArray())),
            "QR v" + (size - 17) / 4 + "-" + ec + " matches an independent module reference");
    }

    private static bool ThrowsArgument(Action test)
    {
        try { test(); return false; }
        catch (ArgumentException) { return true; }
    }

    private static bool Black(byte[] pixels, int x, int y)
    {
        return (pixels[y * (PaperRender.Size / 8) + x / 8] & (128 >> (x % 8))) == 0;
    }

    private static byte[] ImageFixture(ImageFormat format, Color fill)
    {
        using (var image = new Bitmap(32, 16, PixelFormat.Format32bppArgb))
        using (var graphics = Graphics.FromImage(image))
        using (var stream = new MemoryStream())
        {
            graphics.Clear(fill);
            image.Save(stream, format);
            return stream.ToArray();
        }
    }

    private static void CheckReleaseAssembly()
    {
        var assembly = typeof(PaperRender).Assembly;
        Check(assembly.GetType("CodexToolsHost.Tests.FakeDeviceLink") == null &&
            assembly.GetType("CodexToolsHost.Program").GetMethod("RunDevelopmentCheck",
                BindingFlags.Static | BindingFlags.NonPublic) == null &&
            assembly.GetReferencedAssemblies().All(reference => reference.Name == "mscorlib" ||
                reference.Name.StartsWith("System", StringComparison.Ordinal) || reference.Name == "WindowsBase" ||
                reference.Name.StartsWith("UIAutomation", StringComparison.Ordinal)),
            "release EXE excludes development checks and retains framework-only assembly references");
    }

    private static void CheckScheduler()
    {
        byte[][] pixels = { Enumerable.Repeat((byte)255, 5000).ToArray(),
            new byte[5000], Enumerable.Repeat((byte)0x55, 5000).ToArray() };
        var type = typeof(PaperClient).Assembly.GetType("CodexToolsHost.Paper.PaperScheduler", true);
        object identity = new object();
        using (var link = new SimulatedPaperLink(false, true))
        using (var client = new PaperClient(link))
        using (var scheduler = (IDisposable)Activator.CreateInstance(type, InternalInstance, null,
            new object[] { client, new Func<object>(() => identity), 180, 500 }, null))
        {
            var enqueue = type.GetMethod("QueueAsync", InternalInstance);
            Func<byte, int, bool, bool, int, Task<bool>> push = (slot, frame, show, bypass, ttl) =>
                (Task<bool>)enqueue.Invoke(scheduler, new object[] {
                    identity, slot, pixels[frame], show, bypass, false, ttl, null, null, false });
            link.ReportSelection(0);
            var old = push(0, 0, false, false, 0);
            var latest = push(0, 1, false, false, 0);
            Check(push(1, 0, false, false, 0).GetAwaiter().GetResult() && !old.Result &&
                !link.HasPage(0, PaperClient.Crc32(pixels[0])) && latest.Result &&
                link.PageTransfers(0) == 1, "foreground debounce keeps the latest frame while a background slot proceeds");
            Check(push(0, 1, false, false, 0).Result && link.PageTransfers(0) == 1,
                "same CRC skips a healthy foreground write");
            var sw = Stopwatch.StartNew();
            var cooled = push(0, 2, false, false, 0);
            Check(!cooled.Wait(220) && cooled.Result && sw.ElapsedMilliseconds >= 410,
                "selected slot honours the global foreground cooldown after debounce");
            link.ReportSelection(0, true);
            Check(push(0, 2, false, true, 0).Result && link.PageTransfers(0) == 3,
                "a display fault re-sends identical pixels and a manual write bypasses the cooldown");

            Check(push(2, 0, false, false, 0).Result, "baseline Page 2 established in the background");
            Check(push(2, 1, true, false, 1).Result && link.LastWriteWasShown(2),
                "temporary Page 2 notification force-shows the frame after the cooldown");
            Check(push(2, 2, true, true, 1).Result, "new notification supersedes the earlier expiry");
            link.ReportSelection(0);
            Check(SpinWait.SpinUntil(() => link.PageTransfers(2) == 4, 2500) &&
                !link.LastWriteWasShown(2) &&
                SoftwarePixelCrc(scheduler, type, 2) == PaperClient.Crc32(pixels[0]),
                "the latest notification restores the original Page 2 pixels once with show=false");

            Check(push(2, 1, true, true, 1).Result && push(2, 2, true, true, 0).Result,
                "a manual Page 2 write replaces an active notification");
            int page2Writes = link.PageTransfers(2);
            Thread.Sleep(1250);
            Check(link.PageTransfers(2) == page2Writes && SoftwarePixelCrc(scheduler, type, 2) == PaperClient.Crc32(pixels[2]),
                "an old notification timer cannot overwrite a later manual frame");
            identity = new object();
            link.ReportSelection(0);
            Check(push(2, 2, false, false, 0).Result && link.PageTransfers(2) == page2Writes + 1,
                "confirmed CRCs are scoped to one device connection");
        }
    }

    private static uint SoftwarePixelCrc(object scheduler, Type type, byte slot)
    {
        var frame = type.GetMethod("Confirmed", InternalInstance).Invoke(scheduler, new object[] { slot });
        return frame == null ? 0 : (uint)frame.GetType().GetField("Crc", InternalInstance).GetValue(frame);
    }

    private static int FreeHttpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string HttpAddress(int port) { return "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture); }

    private static int Request(int port, string path, string token, out string response, byte[] body = null,
        bool chunked = false, string host = null)
    {
        var request = (HttpWebRequest)WebRequest.Create(HttpAddress(port) + "/api/v1/" + path);
        request.Proxy = null;
        request.Timeout = 6000;
        request.ReadWriteTimeout = 6000;
        if (host != null) request.Host = host;
        if (token != null) request.Headers[HttpRequestHeader.Authorization] = "Bearer " + token;
        HttpWebResponse reply;
        try
        {
            if (body != null)
            {
                request.Method = "POST";
                request.ContentType = "application/octet-stream";
                request.SendChunked = chunked;
                if (!chunked) request.ContentLength = body.Length;
                using (var stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
            }
            reply = (HttpWebResponse)request.GetResponse();
        }
        catch (WebException error)
        {
            reply = (HttpWebResponse)error.Response;
            if (reply == null) throw;
        }
        using (reply)
        using (var stream = new StreamReader(reply.GetResponseStream(), Encoding.UTF8))
        {
            response = stream.ReadToEnd();
            return (int)reply.StatusCode;
        }
    }

    private static void CheckPaperHttp(byte[] info, string output)
    {
        string profile = Path.Combine(output, "stage3-config-" + Guid.NewGuid().ToString("N"));
        var config = AppConfig.LoadR02(profile);
        string token = config.PaperHttpToken;
        Check(config.PaperHttpEnabled && config.PaperHttpPort == 18432 && token.Length == 32 &&
            token.All(value => Uri.IsHexDigit(value)) && !AppConfig.CreateDefault().PaperHttpEnabled,
            "R0.2 has a generated 128-bit bearer credential and default loopback port");
        config.PaperHttpPort = FreeHttpPort();
        config.PaperHttpEnabled = false;
        config.PaperEodEnabled = false;
        config.PaperSlot1 = "webhook";
        config.Save();
        config = AppConfig.LoadR02(profile);
        Check(!config.PaperHttpEnabled && config.PaperHttpPort != 18432 && config.PaperHttpToken == token,
            "HTTP settings round-trip without rotating the existing credential");
        config.PaperHttpEnabled = true;
        int port = config.PaperHttpPort;
        var codex = new DelayedQuotaSource();
        codex.FinishRefresh();
        var httpType = typeof(PaperClient).Assembly.GetType("CodexToolsHost.Paper.PaperHttpServer", true);
        using (var link = new SimulatedPaperLink(false, true))
        using (var usage = new LocalUsageService(profile))
        using (var bridge = MockPaperBridge(config, link, codex))
        using (var sync = (PaperSync)Activator.CreateInstance(typeof(PaperSync), InternalInstance, null,
            new object[] { bridge, usage, Path.GetDirectoryName(config.ConfigPath), config, null, 40, 140 }, null))
        using (var server = (IDisposable)Activator.CreateInstance(httpType, InternalInstance, null, new object[] { config, sync }, null))
        {
            var apply = httpType.GetMethod("ApplyConfig", InternalInstance);
            var state = httpType.GetProperty("State", InternalInstance);
            Func<string> serverState = () => (string)state.GetValue(server, null);
            using (var occupied = new HttpListener())
            {
                occupied.Prefixes.Add(HttpAddress(port) + "/");
                occupied.Start();
                apply.Invoke(server, null);
                Check(serverState().Contains("占用"), "port collision is reported without stopping the host");
            }
            apply.Invoke(server, null);
            Check(serverState().Contains("运行中"), "listener recovers on the configured IPv4 loopback address");
            string body;
            int noAuth = Request(port, "status", null, out body);
            bool jsonError = body.Contains("error");
            int badAuth = Request(port, "slots/0/render", "invalid", out body, Encoding.UTF8.GetBytes("{}"));
            Check(noAuth == 401 && jsonError && badAuth == 401,
                "missing and invalid bearer tokens return JSON 401 on read and write routes (GET " + noAuth +
                ", body JSON " + jsonError + ", POST " + badAuth + ")");
            int alternateHost = Request(port, "status", token, out body, host: "localhost:" + port);
            Check(alternateHost == 400 || alternateHost == 404, "an alternate Host authority cannot reach the API");
            Check(Request(port, "status", token, out body) == 200 && body.Contains("\"ready\":false") && !body.Contains(token),
                "authenticated offline status is available and contains no credential");
            Check(Request(port, "slots/3/render", token, out body) == 404 &&
                Request(port, "notify", token, out body) == 405 &&
                Request(port, "slots/2/render", token, out body, Encoding.UTF8.GetBytes("[]")) == 400 &&
                Request(port, "slots/0/render", token, out body, Encoding.UTF8.GetBytes("{\"show\":true}")) == 400 &&
                Request(port, "notify", token, out body, Encoding.UTF8.GetBytes("{\"show\":false,\"ttlSeconds\":1}")) == 400,
                "routes validate the page, method, JSON shape, force-show capability and TTL options");
            Check(Request(port, "startup", token, out body, Encoding.UTF8.GetBytes("{}")) == 503 &&
                Request(port, "slots/1/render", token, out body, Encoding.UTF8.GetBytes(AlertJson)) == 503,
                "valid operations report JSON 503 while the device is offline");
            Check(Request(port, "notify", token, out body, new byte[65537], chunked: true) == 413 &&
                Request(port, "slots/2/image", token, out body, new byte[2 * 1024 * 1024 + 1]) == 413,
                "streamed JSON and declared image bodies are capped independently with 413");

            bridge.Start();
            link.EmitInfo(info.Take(36).ToArray());
            Check(SpinWait.SpinUntil(() => sync.LastStatisticsSync.HasValue, 1800) &&
                !sync.IsStartupReady && Request(port, "startup", token, out body, Encoding.UTF8.GetBytes("{}")) == 503,
                "firmware without startup capability leaves the other HTTP routes available");
            link.EmitInfo(info);
            Check(SpinWait.SpinUntil(() => sync.LastStatisticsSync.HasValue, 1800) &&
                Request(port, "status", token, out body) == 200 && body.Contains("\"startupReady\":true") &&
                body.Contains("\"selected\":3"), "status exposes board selection and startup capability");

            byte[] placeholder = PaperRender.WebhookCard("WEBHOOK", "等待推送",
                HttpAddress(port), "info");
            Check(sync.Render(1, null, SampleTime).SequenceEqual(placeholder),
                "empty webhook slot displays the configured loopback endpoint");
            Check(Request(port, "slots/1/render", token, out body, Encoding.UTF8.GetBytes(AlertJson)) == 200 &&
                body.Contains("\"page\":1") && !link.LastWriteWasShown(1), "render route pushes an alert to a background slot");
            uint alert = PaperClient.Crc32(PaperRender.WebhookCard("BUILD ALERT", "构建失败\n请检查日志", "CI / RUN 42", "alert"));
            int renders = link.PageTransfers(1);
            sync.RefreshAsync().GetAwaiter().GetResult();
            Check(link.PageTransfers(1) == renders && PaperClient.Crc32(sync.Render(1, null, SampleTime)) == alert,
                "periodic synchronization and live preview keep the latest webhook frame");
            Check(Request(port, "slots/0/render", token, out body,
                Encoding.UTF8.GetBytes("{\"template\":\"kv\",\"items\":[{\"k\":\"A\",\"v\":\"1\"}]}")) == 200 &&
                Request(port, "slots/0/render", token, out body,
                    Encoding.UTF8.GetBytes("{\"template\":\"progress\",\"percent\":72}")) == 200 &&
                Request(port, "slots/0/render", token, out body,
                    Encoding.UTF8.GetBytes("{\"template\":\"qr\",\"data\":\"https://example.org\",\"ec\":\"M\"}")) == 200,
                "KV, progress and QR templates reach the board through HTTP");
            byte[] notify = Encoding.UTF8.GetBytes(AlertJson.TrimEnd('}') + ",\"ttlSeconds\":1}");
            link.ReportSelection(3, installedPages: 0x07);
            Check(Request(port, "notify", token, out body, notify) == 409 && link.PageTransfers(2) == 0,
                "a temporary notification preserves an existing board-only Page 2 frame with no readable snapshot");
            Check(Request(port, "slots/2/image?fit=cover&dither=none", token, out body, ImageFixture(ImageFormat.Png, Color.Black)) == 200 &&
                link.HasPage(2, PaperClient.Crc32(new byte[5000])), "image route decodes upload and applies query options");
            Check(Request(port, "notify", token, out body, notify) == 200 &&
                link.LastWriteWasShown(2) && link.HasPage(2, alert), "notify force-shows Page 2 with a TTL");
            Check(SpinWait.SpinUntil(() => !link.LastWriteWasShown(2), 2400) &&
                link.HasPage(2, PaperClient.Crc32(new byte[5000])), "HTTP TTL restores the previous image silently");
            Check(Request(port, "notify", token, out body, notify) == 200 &&
                sync.SyncNoteAsync("继续向前").GetAwaiter().GetResult(), "saving a note can replace an HTTP notification");
            int savedWrites = link.PageTransfers(2);
            Thread.Sleep(1250);
            byte[] savedNote = sync.Render(2, null, SampleTime);
            Check(link.PageTransfers(2) == savedWrites &&
                savedNote.SequenceEqual(sync.Render(2, "继续向前", SampleTime.AddDays(1))) &&
                link.HasPage(2, PaperClient.Crc32(savedNote)) &&
                !savedNote.SequenceEqual(sync.Render(2, "其他", SampleTime)),
                "the expired HTTP notification leaves the new cached note in place");

            Check(Request(port, "startup", token, out body, Encoding.UTF8.GetBytes("{\"text\":\"继续向前\"}")) == 200 &&
                sync.Startup != null && sync.Startup.Text == "继续向前" &&
                Request(port, "startup", token, out body, Encoding.UTF8.GetBytes(AlertJson.TrimEnd('}') + ",\"text\":\"构建失败\"}")) == 200 &&
                sync.Startup != null && sync.Startup.Text == "构建失败" && sync.Startup.ImageCrc == alert,
                "startup route persists both legacy text and template frames using Page 3 metadata");
            int startups = link.PageTransfers(3);
            Check(Request(port, "startup", token, out body, Encoding.UTF8.GetBytes(AlertJson.TrimEnd('}') + ",\"text\":\"构建失败\"}")) == 200 &&
                link.PageTransfers(3) == startups, "identical HTTP startup pixels and metadata skip a repeated Flash write");

            config.PaperHttpEnabled = false;
            apply.Invoke(server, null);
            Check(serverState().Contains("停用"), "disabling the API closes the listener");
        }
    }
}
