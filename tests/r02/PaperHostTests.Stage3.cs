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
        Check(new[] { alert, info, kv, progress }.All(frame => frame.Length == 5000) &&
            Black(alert, 10, 6) && !Black(info, 10, 6) && Black(progress, 135, 103) &&
            !Black(progress, 145, 103) && PaperClient.Crc32(kv) != PaperClient.Crc32(progress),
            "all three webhook templates use native 1-bit pixels, with alert polarity and an exact progress bar");
        Check(ThrowsArgument(() => PaperRender.WebhookCard("TEST", "\U0001f642", "")) &&
            ThrowsArgument(() => PaperRender.WebhookCard("TEST", new string('格', 200), "")),
            "webhook lettering rejects unsupported glyphs and overflowing body text");
        SaveStudioPreview(previews, "webhook-notify-alert", alert);

        byte[] qr = PaperGraphics.ImageFrame(OrangeQrFixture(), mode: "qr");
        Check(qr.Length == 5000 && Enumerable.Range(0, 200).All(y => Enumerable.Range(0, 200).All(x =>
        {
            bool inside = x >= 12 && x < 188 && y >= 12 && y < 188;
            bool hole = x >= 56 && x < 144 && y >= 56 && y < 144;
            return Black(qr, x, y) == (inside && !hole);
        })), "655 x 1024 orange screenshot crops avatar and caption, keeping a clean 176 px pattern and 12 px quiet zone");
        SaveStudioPreview(previews, "fixed-image-qr", qr);
        Check(PaperGraphics.ImageFrame(ImageFixture(ImageFormat.Png, Color.FromArgb(64, 255, 0, 0)), mode: "qr")
                .All(pixel => pixel == 255) &&
            ThrowsArgument(() => PaperGraphics.ImageFrame(OrangeQrFixture(), mode: "unknown")),
            "QR thresholds after white alpha compositing and rejects unknown image modes");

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

    private static byte[] OrangeQrFixture()
    {
        using (var image = new Bitmap(655, 1024))
        using (var graphics = Graphics.FromImage(image))
        using (var orange = new SolidBrush(Color.FromArgb(255, 166, 24)))
        using (var caption = new SolidBrush(Color.FromArgb(148, 148, 148)))
        using (var stream = new MemoryStream())
        {
            graphics.Clear(Color.White);
            graphics.FillEllipse(Brushes.Teal, 77, 70, 95, 95);
            graphics.FillRectangle(Brushes.Black, 193, 110, 140, 19);
            graphics.FillRectangle(orange, 77, 259, 500, 500);
            graphics.FillRectangle(Brushes.White, 202, 384, 250, 250);
            for (int x = 104; x < 530; x += 24) graphics.FillRectangle(caption, x, 841, 16, 19);
            image.Save(stream, ImageFormat.Png);
            return stream.ToArray();
        }
    }

    private static string FixedImageMode(PaperSync sync)
    {
        var cache = typeof(PaperSync).GetProperty("FixedImage", InternalInstance).GetValue(sync, null);
        return cache == null ? null : (string)cache.GetType().GetField("Mode", InternalInstance).GetValue(cache);
    }

    private static void CheckFixedImageSlots(byte[] info, string output)
    {
        string profile = Path.Combine(output, "image-fixture-" + Guid.NewGuid().ToString("N"));
        var config = AppConfig.LoadR02(profile);
        config.PaperSlot0 = config.PaperSlot2 = "image";
        config.PaperEodEnabled = false;
        config.Save();
        config = AppConfig.LoadR02(profile);
        string directory = Path.GetDirectoryName(config.ConfigPath);
        string path = Path.Combine(directory, "paper-image.bin");
        byte[] source = OrangeQrFixture();
        byte[] qr = PaperGraphics.ImageFrame(source, mode: "qr");
        byte[] placeholder;
        var codex = new DelayedQuotaSource();
        codex.FinishRefresh();
        using (var link = new SimulatedPaperLink(false, true))
        using (var usage = new LocalUsageService(profile))
        using (var bridge = MockPaperBridge(config, link, codex))
        {
            using (var offline = new PaperSync(bridge, usage, directory, config, null))
            {
                placeholder = offline.Render(0, null, SampleTime);
                Check(placeholder.Length == 5000 && placeholder.Any(pixel => pixel != 255) &&
                    placeholder.SequenceEqual(offline.Render(2, null, SampleTime)),
                    "unconfigured fixed-image slots share a Round16 placeholder");
                Check(!offline.SyncFixedImageAsync(source, "qr").GetAwaiter().GetResult() && File.Exists(path) &&
                    offline.Render(0, null, SampleTime).SequenceEqual(qr) && FixedImageMode(offline) == "qr",
                    "offline fixed-image import saves only the converted frame and mode and updates the preview");
            }

            using (var sync = new PaperSync(bridge, usage, directory, config, null))
            {
                Check(sync.Render(2, null, SampleTime).SequenceEqual(qr) && FixedImageMode(sync) == "qr",
                    "fixed image and its import mode survive restart");
                byte[] saved = File.ReadAllBytes(path);
                Check(ThrowsArgument(() => sync.SyncFixedImageAsync(new byte[] { 1, 2, 3 }, "qr").GetAwaiter().GetResult()) &&
                    saved.SequenceEqual(File.ReadAllBytes(path)), "a failed import preserves the prior cache");
                bridge.Start();
                link.EmitInfo(info);
                uint qrCrc = PaperClient.Crc32(qr);
                Check(SpinWait.SpinUntil(() => sync.LastStatisticsSync.HasValue, 1800) &&
                    link.HasPage(0, qrCrc) && link.HasPage(2, qrCrc) && !link.WasShown(2),
                    "device identification restores the cached fixed image to each assigned slot in the background");
                int heatmapWrites = link.PageTransfers(1);
                byte[] photo = PaperGraphics.ImageFrame(source);
                uint photoCrc = PaperClient.Crc32(photo);
                Check(sync.SyncFixedImageAsync(source, "photo").GetAwaiter().GetResult() &&
                    link.HasPage(0, photoCrc) && link.HasPage(2, photoCrc) && !link.LastWriteWasShown(0) &&
                    link.LastWriteWasShown(2) && link.PageTransfers(1) == heatmapWrites,
                    "manual import updates every image slot, forces only Page 2 and preserves the heatmap");
            }
            using (var reloaded = new PaperSync(bridge, usage, directory, config, null))
                Check(FixedImageMode(reloaded) == "photo" && reloaded.Render(0, null, SampleTime)
                    .SequenceEqual(PaperGraphics.ImageFrame(source)), "replacing the cache persists photo mode and its exact pixels");

            byte[] damaged = File.ReadAllBytes(path);
            damaged[damaged.Length - 1] ^= 1;
            File.WriteAllBytes(path, damaged);
            using (var reloaded = new PaperSync(bridge, usage, directory, config, null))
                Check(FixedImageMode(reloaded) == null && reloaded.Render(0, null, SampleTime).SequenceEqual(placeholder),
                    "a corrupt fixed image cache falls back to the placeholder");
        }
    }

    private static void CheckReleaseAssembly()
    {
        var assembly = typeof(PaperRender).Assembly;
        Check(typeof(PaperRender).GetMethod("WebhookQr") == null &&
            typeof(PaperGraphics).GetMethod("QrModules", BindingFlags.Static | BindingFlags.NonPublic) == null,
            "release EXE omits the dynamic QR encoder and webhook renderer");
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
            Check(new[] { "slots/0/render", "notify", "startup" }.All(route =>
            {
                string qrError, unknownError;
                return Request(port, route, token, out qrError, Encoding.UTF8.GetBytes("{\"template\":\"qr\"}")) == 400 &&
                    Request(port, route, token, out unknownError, Encoding.UTF8.GetBytes("{\"template\":\"unknown\"}")) == 400 &&
                    qrError == unknownError && qrError.Contains("\"error\"") &&
                    qrError.Contains("card") && qrError.Contains("kv") && qrError.Contains("progress");
            }), "removed QR and unknown templates return the same JSON 400 on render, notify and startup");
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
                    Encoding.UTF8.GetBytes("{\"template\":\"progress\",\"percent\":72}")) == 200,
                "KV and progress templates reach the board through HTTP");
            byte[] orange = OrangeQrFixture();
            Check(Request(port, "slots/1/image", token, out body, orange) == 200 &&
                link.HasPage(1, PaperClient.Crc32(PaperGraphics.ImageFrame(orange, mode: "photo"))) &&
                Request(port, "slots/1/image?mode=qr", token, out body, orange) == 200 &&
                link.HasPage(1, PaperClient.Crc32(PaperGraphics.ImageFrame(orange, mode: "qr"))) &&
                Request(port, "slots/1/image?mode=unknown", token, out body, orange) == 400 && body.Contains("mode"),
                "HTTP image uploads default to photo, accept QR auto-crop and reject unknown modes");
            byte[] notify = Encoding.UTF8.GetBytes(AlertJson.TrimEnd('}') + ",\"ttlSeconds\":1}");
            link.ReportSelection(3, installedPages: 0x07);
            Check(Request(port, "notify", token, out body, notify) == 409 && link.PageTransfers(2) == 0,
                "a temporary notification preserves an existing board-only Page 2 frame with no readable snapshot");
            Check(Request(port, "slots/2/image?mode=photo&fit=cover&dither=none", token, out body,
                ImageFixture(ImageFormat.Png, Color.Black)) == 200 &&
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
