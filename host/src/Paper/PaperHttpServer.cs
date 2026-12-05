using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using CodexToolsHost.Model;

namespace CodexToolsHost.Paper
{
    internal sealed class PaperHttpServer : IDisposable
    {
        private const string Api = "/api/v1/";
        private const int MaxJsonBytes = 64 * 1024, MaxRequests = 16;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly PaperSync _sync;
        private readonly AppConfig _config;
        private readonly object _gate = new object();
        private HttpListener _listener;
        private int _port, _requests;
        private string _state = "已停用";
        private bool _disposed;

        internal PaperHttpServer(AppConfig config, PaperSync sync)
        {
            _config = config;
            _sync = sync;
        }

        internal static string Address(int port) { return "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture); }

        internal string State { get { lock (_gate) return _state; } }

        internal void ApplyConfig()
        {
            lock (_gate)
            {
                if (_disposed) return;
                int port = AppConfig.NormalizePaperHttpPort(_config.PaperHttpPort);
                if (_listener != null && _port == port && _config.PaperHttpEnabled) return;
                CloseListener();
                _port = port;
                string address = Address(port);
                _state = address + " · 已停用";
                if (!_config.PaperHttpEnabled || _sync == null) return;
                if (string.IsNullOrWhiteSpace(_config.PaperHttpToken))
                {
                    _state = address + " · Token 不可用";
                    return;
                }
                if (_config.NeedsSave)
                {
                    try { _config.Save(); }
                    catch (IOException) { _state = address + " · 无法保存 Token"; return; }
                    catch (UnauthorizedAccessException) { _state = address + " · 无法保存 Token"; return; }
                }
                var listener = new HttpListener { IgnoreWriteExceptions = true };
                try
                {
                    listener.Prefixes.Add("http://" + address + "/");
                    listener.Start();
                    _listener = listener;
                    _state = address + " · 运行中";
                    byte[] hash = Hash(_config.PaperHttpToken);
                    Observe(Task.Run(() => AcceptAsync(listener, address, hash)));
                }
                catch (HttpListenerException error)
                {
                    listener.Close();
                    if (error.NativeErrorCode == 5) _state = address + " · 系统拒绝监听权限";
                    else if (error.NativeErrorCode == 32 || error.NativeErrorCode == 183 || error.NativeErrorCode == 10048)
                        _state = address + " · 端口已占用";
                    else _state = address + " · 无法监听 (" + error.NativeErrorCode + ")";
                }
                catch (InvalidOperationException)
                {
                    listener.Close();
                    _state = address + " · 无法启动 HTTP 服务";
                }
            }
        }

        private async Task AcceptAsync(HttpListener listener, string address, byte[] hash)
        {
            try
            {
                while (listener.IsListening)
                {
                    var context = await listener.GetContextAsync().ConfigureAwait(false);
                    if (Interlocked.Increment(ref _requests) > MaxRequests)
                    {
                        await RespondAsync(context, address, hash, atCapacity: true).ConfigureAwait(false);
                        continue;
                    }
                    // Hand requests off independently so a debounce, upload or USB transfer cannot block status.
                    Observe(Task.Run(() => RespondAsync(context, address, hash)));
                }
            }
            catch (ObjectDisposedException) { }
            catch (HttpListenerException)
            {
                lock (_gate)
                {
                    if (_listener != listener) return;
                    CloseListener();
                    _state = address + " · HTTP 监听已中断";
                }
            }
        }

        private async Task RespondAsync(HttpListenerContext context, string address, byte[] hash, bool atCapacity = false)
        {
            try
            {
                object result;
                try
                {
                    string route = Authenticate(context, address, hash);
                    if (atCapacity)
                    {
                        context.Response.KeepAlive = false;
                        throw new RequestError(503, "请求过多，请稍后重试。");
                    }
                    result = await RouteAsync(context, route).ConfigureAwait(false);
                }
                catch (RequestError error) { result = Error(context, error.Status, error.Message); }
                catch (PaperSnapshotUnavailableException error) { result = Error(context, 409, error.Message); }
                catch (ArgumentException error) { result = Error(context, 400, error.Message); }
                catch (ObjectDisposedException) { result = Error(context, 503, "墨水屏服务已关闭。"); }
                catch (IOException) { result = Error(context, 503, "墨水屏当前无法同步。"); }
                catch (Exception) { result = Error(context, 500, "推送处理失败。"); }

                byte[] bytes = Utf8.GetBytes(new JavaScriptSerializer().Serialize(result));
                var response = context.Response;
                response.ContentType = "application/json; charset=utf-8";
                response.AddHeader("Cache-Control", "no-store");
                response.ContentLength64 = bytes.Length;
                await response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            }
            catch (HttpListenerException) { }
            catch (ObjectDisposedException) { }
            catch (IOException) { }
            finally
            {
                Interlocked.Decrement(ref _requests);
                try { context.Response.Close(); }
                catch (ObjectDisposedException) { }
                catch (HttpListenerException) { }
            }
        }

        private static string Authenticate(HttpListenerContext context, string address, byte[] hash)
        {
            var request = context.Request;
            string host = request.Headers["Host"];
            bool loopbackHost = string.Equals(host, address, StringComparison.OrdinalIgnoreCase) ||
                (address == "127.0.0.1:80" && host == "127.0.0.1");
            if (!loopbackHost || request.RemoteEndPoint == null || !IPAddress.IsLoopback(request.RemoteEndPoint.Address))
                throw new RequestError(400, "Host 必须为本机监听地址。");
            string path = request.Url.AbsolutePath;
            if (!path.StartsWith(Api, StringComparison.Ordinal)) throw new RequestError(404, "接口不存在。");
            if (!Authorized(request.Headers["Authorization"], hash))
            {
                context.Response.AddHeader("WWW-Authenticate", "Bearer");
                throw new RequestError(401, "需要有效的 Bearer Token。");
            }

            return path.Substring(Api.Length);
        }

        private async Task<object> RouteAsync(HttpListenerContext context, string route)
        {
            var request = context.Request;
            if (route == "status")
            {
                ExpectMethod(context, "GET");
                var status = _sync.Status;
                return new { ready = _sync.IsReady, startupReady = _sync.IsStartupReady,
                    slots = new[] { _config.PaperSlot0, _config.PaperSlot1, _config.PaperSlot2 },
                    selected = status == null ? (byte?)null : status.Selected,
                    rendered = status == null ? (byte?)null : status.Rendered,
                    displayFault = status == null ? (bool?)null : status.DisplayFault,
                    availablePages = status == null ? (byte?)null : status.AvailablePages,
                    renderedCrc = status == null ? (uint?)null : status.RenderedCrc };
            }
            if (route == "startup")
            {
                ExpectMethod(context, "POST");
                var options = await ReadJsonAsync(request).ConfigureAwait(false);
                bool template = options.ContainsKey("template");
                string metadata = Text(options, "text", template ? "HTTP" : "");
                byte[] pixels = template ? Render(options) : PaperRender.Startup(metadata);
                await _sync.WriteStartupAsync(pixels, metadata, template).ConfigureAwait(false);
                return new { ok = true, page = PaperClient.StartupPage, crc = PaperClient.Crc32(pixels) };
            }
            if (route == "notify")
            {
                ExpectMethod(context, "POST");
                var options = await ReadJsonAsync(request).ConfigureAwait(false);
                bool show = Flag(options, "show", true);
                int ttl = Integer(options, "ttlSeconds", 0, 0, int.MaxValue);
                if (!show && ttl > 0) throw new RequestError(400, "ttlSeconds 需要 show=true。");
                return await PushAsync(2, Render(options), show, ttl, true).ConfigureAwait(false);
            }
            string[] parts = route.Split('/');
            if (parts.Length != 3 || parts[0] != "slots" || parts[1].Length != 1 ||
                parts[1][0] < '0' || parts[1][0] > '2' || (parts[2] != "render" && parts[2] != "image"))
                throw new RequestError(404, "接口不存在。");

            ExpectMethod(context, "POST");
            byte slot = (byte)(parts[1][0] - '0');
            byte[] frame;
            bool forceShow;
            if (parts[2] == "image")
            {
                forceShow = QueryShow(request);
                byte[] data = await ReadBodyAsync(request, PaperGraphics.MaxImageBytes).ConfigureAwait(false);
                frame = PaperGraphics.ImageFrame(data, request.QueryString["fit"] ?? "contain",
                    request.QueryString["dither"] ?? "floyd");
            }
            else
            {
                var options = await ReadJsonAsync(request).ConfigureAwait(false);
                forceShow = Flag(options, "show", false);
                frame = Render(options);
            }
            return await PushAsync(slot, frame, forceShow, 0, false).ConfigureAwait(false);
        }

        private async Task<object> PushAsync(byte slot, byte[] frame, bool show, int ttlSeconds, bool notification)
        {
            if (show && slot != 2) throw new RequestError(400, "只有 Page 2 支持 show=true。");
            if (!await _sync.PushAsync(slot, frame, show, ttlSeconds, notification).ConfigureAwait(false))
                throw new RequestError(409, "画面已被更新的请求取代。");
            return new { ok = true, page = slot, crc = PaperClient.Crc32(frame) };
        }

        private static void ExpectMethod(HttpListenerContext context, string method)
        {
            if (context.Request.HttpMethod == method) return;
            context.Response.AddHeader("Allow", method);
            throw new RequestError(405, "请求方法不受支持。");
        }

        private static bool QueryShow(HttpListenerRequest request)
        {
            string value = request.QueryString["show"];
            bool show;
            if (value == null) return false;
            if (!bool.TryParse(value, out show)) throw new RequestError(400, "show 须为 true 或 false。");
            return show;
        }

        private static async Task<IDictionary<string, object>> ReadJsonAsync(HttpListenerRequest request)
        {
            byte[] bytes = await ReadBodyAsync(request, MaxJsonBytes).ConfigureAwait(false);
            try
            {
                int start = bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
                var json = new JavaScriptSerializer { RecursionLimit = 16 };
                var result = json.DeserializeObject(Utf8.GetString(bytes, start, bytes.Length - start)) as IDictionary<string, object>;
                if (result != null) return result;
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            throw new RequestError(400, "请求体须为 UTF-8 JSON 对象。");
        }

        private static async Task<byte[]> ReadBodyAsync(HttpListenerRequest request, int limit)
        {
            if (request.ContentLength64 > limit) throw new RequestError(413, "请求体过大。");
            using (var timeout = new CancellationTokenSource())
            using (var body = new MemoryStream())
            {
                var buffer = new byte[8192];
                Task deadline = Task.Delay(10000, timeout.Token);
                try
                {
                    while (true)
                    {
                        var read = request.InputStream.ReadAsync(buffer, 0, (int)Math.Min(buffer.Length, limit - body.Length + 1));
                        if (await Task.WhenAny(read, deadline).ConfigureAwait(false) != read)
                        {
                            Observe(read);
                            throw new RequestError(408, "读取请求体超时。");
                        }
                        int count = await read.ConfigureAwait(false);
                        if (count == 0) return body.ToArray();
                        if (body.Length + count > limit) throw new RequestError(413, "请求体过大。");
                        body.Write(buffer, 0, count);
                    }
                }
                finally { timeout.Cancel(); }
            }
        }

        private static byte[] Render(IDictionary<string, object> options)
        {
            string title = Text(options, "title"), footer = Text(options, "footer");
            switch (Text(options, "template", "card"))
            {
                case "card": return PaperRender.WebhookCard(title, Text(options, "body"), footer, Text(options, "style", "info"));
                case "kv":
                    object raw;
                    object[] rows = options.TryGetValue("items", out raw) ? raw as object[] : null;
                    if (rows == null || rows.Length == 0 || rows.Length > 6)
                        throw new RequestError(400, "items 须包含 1 至 6 个键值对象。");
                    var items = new List<KeyValuePair<string, string>>();
                    foreach (var row in rows)
                    {
                        var pair = row as IDictionary<string, object>;
                        if (pair == null || !pair.ContainsKey("k") || !pair.ContainsKey("v"))
                            throw new RequestError(400, "items 的每项须包含 k 和 v。");
                        items.Add(new KeyValuePair<string, string>(Text(pair, "k"), Text(pair, "v")));
                    }
                    return PaperRender.WebhookKeyValues(title, items);
                case "progress":
                    return PaperRender.WebhookProgress(title, Integer(options, "percent", -1, 0, 100), Text(options, "subtitle"), footer);
                case "qr": return PaperRender.WebhookQr(title, Text(options, "data"), footer, Text(options, "ec", "L"));
                default: throw new RequestError(400, "template 须为 card、kv、progress 或 qr。");
            }
        }

        private static string Text(IDictionary<string, object> values, string key, string fallback = "")
        {
            object value;
            if (!values.TryGetValue(key, out value)) return fallback;
            if (value is string) return (string)value;
            throw new RequestError(400, key + " 须为字符串。");
        }

        private static bool Flag(IDictionary<string, object> values, string key, bool fallback)
        {
            object value;
            if (!values.TryGetValue(key, out value)) return fallback;
            if (value is bool) return (bool)value;
            throw new RequestError(400, key + " 须为布尔值。");
        }

        private static int Integer(IDictionary<string, object> values, string key, int fallback, int min, int max)
        {
            object value;
            if (!values.TryGetValue(key, out value)) return fallback;
            if (value is int && (int)value >= min && (int)value <= max) return (int)value;
            throw new RequestError(400, key + " 超出整数范围。");
        }

        private static bool Authorized(string header, byte[] hash)
        {
            if (header == null || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return false;
            byte[] supplied = Hash(header.Substring(7));
            int difference = 0;
            for (int i = 0; i < hash.Length; ++i) difference |= hash[i] ^ supplied[i];
            return difference == 0;
        }

        private static byte[] Hash(string value)
        {
            using (var sha = SHA256.Create()) return sha.ComputeHash(Encoding.UTF8.GetBytes(value));
        }

        private static void Observe(Task task)
        {
            task.ContinueWith(faulted => GC.KeepAlive(faulted.Exception),
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }

        private static object Error(HttpListenerContext context, int status, string message)
        {
            context.Response.StatusCode = status;
            if (status == 408 || status == 413) context.Response.KeepAlive = false;
            return new { error = message };
        }

        private sealed class RequestError : Exception
        {
            internal readonly int Status;
            internal RequestError(int status, string message) : base(message) { Status = status; }
        }

        private void CloseListener()
        {
            var listener = _listener;
            _listener = null;
            if (listener != null) listener.Close();
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                CloseListener();
            }
        }
    }
}
