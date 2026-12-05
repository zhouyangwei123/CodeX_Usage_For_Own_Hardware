using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CodexToolsHost.Core;
using CodexToolsHost.Model;
using CodexToolsHost.Protocol;
using CodexToolsHost.Quota;
using CodexToolsHost.Usage;

namespace CodexToolsHost.Paper
{
    public sealed class PaperSync : IDisposable
    {
        private const int RefreshPeriodMs = PaperRender.UpdateSeconds * 1000;
        private const int StartupRetryMs = 1500;
        private const int StartupRetryLimit = 2;
        private readonly BridgeService _bridge;
        private readonly LocalUsageService _usage;
        private readonly AppConfig _config;
        private readonly AntigravityQuotaService _antigravity;
        private readonly Timer _timer;
        private readonly object _gate = new object();
        private readonly object _noteWrite = new object();
        private readonly object _statisticsWrite = new object();
        private readonly PaperFrame[] _statistics = new PaperFrame[2];
        private readonly string _notePath;
        private Task _refresh;
        private R02DeviceInfo _refreshIdentity;
        private R02DeviceInfo _awaitingFirstQuota;
        private R02DeviceInfo _sendingFirstQuota;
        private int _startupRetriesLeft;
        private bool _disposed;
        private DateTimeOffset? _lastStatisticsSync;
        private PaperNoteCache _note;
        private PaperStartupState _startupSnapshot;
        private PaperFrame _startupFrame;

        public PaperSync(BridgeService bridge, LocalUsageService usage, string profileDirectory = null)
            : this(bridge, usage, profileDirectory, null, null)
        {
        }

        public PaperSync(BridgeService bridge, LocalUsageService usage, string profileDirectory, AppConfig config,
            AntigravityQuotaService antigravity)
        {
            _bridge = bridge;
            _usage = usage;
            _config = config;
            _antigravity = antigravity;
            if (!string.IsNullOrEmpty(profileDirectory))
                _notePath = Path.Combine(profileDirectory, "paper-note.bin");
            _note = PaperNoteCache.Read(_notePath);
            _timer = new Timer(_ => Observe(RefreshStatistics()), null, Timeout.Infinite, Timeout.Infinite);
            _bridge.PaperIdentified += OnIdentification;
            _bridge.Codex.Changed += OnQuotaChanged;
            if (_antigravity != null) _antigravity.Changed += QueueQuotaUpdate;
            if (bridge.CanSyncPaper) OnIdentification();
        }

        public bool IsReady { get { return _bridge.CanSyncPaper; } }
        public bool IsStartupReady
        {
            get
            {
                var identity = _bridge.PaperIdentity;
                return IsReady && identity != null && identity.SupportsStartupPage;
            }
        }
        public PaperStatus Status { get { return _bridge.Paper.Status; } }
        public PaperStartupState Startup { get { return IsStartupReady ? _bridge.Paper.Startup : null; } }
        internal QuotaSnapshot CodexQuota { get { return _bridge.Codex.Quota; } }
        internal AntigravityQuota AntigravityQuota { get { return _antigravity == null ? null : _antigravity.Current; } }
        internal UsageReport Usage { get { return _usage.Report; } }
        internal PaperNoteCache Note { get { lock (_gate) return _note; } }
        public DateTimeOffset? LastStatisticsSync
        {
            get { lock (_gate) return _lastStatisticsSync; }
        }
        public void QueryStatus() { _bridge.Paper.Query(); }
        public void QueryStartup() { if (IsStartupReady) _bridge.Paper.QueryStartup(); }

        internal PaperFrame GetFollowFrame(PaperStatus status, out string message)
        {
            if (status == null)
            {
                message = "等待 R0.2 屏幕状态";
                return null;
            }
            if (status.DisplayFault)
            {
                message = "墨水屏刷新失败";
                return null;
            }

            PaperFrame frame;
            lock (_gate)
            {
                if (status.Rendered == PaperClient.StartupPage) frame = GetStartupFrame();
                else if (status.Rendered == 2) frame = _note == null ? null : _note.Frame;
                else frame = status.Rendered < _statistics.Length ? _statistics[status.Rendered] : null;
            }
            if (frame != null && frame.Crc == status.RenderedCrc)
            {
                message = null;
                return frame;
            }
            message = status.Rendered == 2 && (status.AvailablePages & 4) != 0
                ? "板上已有便签\n同步后可在此显示"
                : "等待墨水屏刷新";
            return null;
        }

        private PaperFrame GetStartupFrame()
        {
            var state = Startup;
            if (_startupSnapshot == state) return _startupFrame;
            _startupSnapshot = state;
            _startupFrame = null;
            if (state != null)
            {
                try
                {
                    byte[] pixels = PaperRender.Startup(state.Text);
                    if (PaperClient.Crc32(pixels) == state.ImageCrc) _startupFrame = new PaperFrame(pixels, state.ImageCrc);
                }
                catch (ArgumentException) { }
            }
            return _startupFrame;
        }

        public byte[] Render(byte page, string note, DateTimeOffset now)
        {
            if (page == 0) return RenderQuota(CodexQuota, now);
            if (page == 1) return PaperRender.Heatmap(Usage, now);
            return PaperRender.Note(note, now);
        }

        private byte[] RenderQuota(QuotaSnapshot codex, DateTimeOffset now)
        {
            return PaperRender.QuotaDual(codex, AntigravityQuota, now, _config == null || _config.PaperShowQuotaReset);
        }

        public async Task RefreshAsync()
        {
            if (!IsReady) return;
            Task antigravity = _antigravity == null ? null : _antigravity.RefreshNowAsync();
            await RefreshStatistics().ConfigureAwait(false);
            if (antigravity != null)
            {
                await antigravity.ConfigureAwait(false);
                await RefreshQuotaPageAsync().ConfigureAwait(false);
            }
        }

        private Task RefreshStatistics()
        {
            lock (_gate)
            {
                if (_disposed || !IsReady) return Task.FromResult(false);
                var identity = _bridge.PaperIdentity;
                if (_refresh != null && !_refresh.IsCompleted && _refreshIdentity == identity) return _refresh;
                _refreshIdentity = identity;
                bool initial = !_lastStatisticsSync.HasValue ||
                    _awaitingFirstQuota == identity && IsUsableQuota(_bridge.Codex.Quota);
                _refresh = Task.Run(() => RefreshStatisticsAsync(identity, initial));
                return _refresh;
            }
        }

        private async Task RefreshStatisticsAsync(R02DeviceInfo identity, bool initial)
        {
            try
            {
                // The quota page releases the board's startup screen even when the data sources are still opening.
                if (initial && !SendStatisticsPage(identity, 0)) return;
                var quota = RefreshPageAsync(identity, 0, _bridge.Codex.RefreshQuotaAsync);
                var heatmap = RefreshPageAsync(identity, 1, _usage.RefreshAsync);
                bool[] sent = await Task.WhenAll(quota, heatmap).ConfigureAwait(false);
                lock (_gate)
                    if (sent[0] && sent[1] && IsCurrent(identity)) _lastStatisticsSync = DateTimeOffset.Now;
            }
            catch (IOException)
            {
                if (initial) RetryStartup(identity);
                throw;
            }
        }

        private async Task<bool> RefreshPageAsync(R02DeviceInfo identity, byte page, Func<Task> refresh)
        {
            try { await refresh().ConfigureAwait(false); }
            catch { /* The source publishes its last available snapshot. */ }
            return SendStatisticsPage(identity, page);
        }

        private bool SendStatisticsPage(R02DeviceInfo identity, byte page)
        {
            lock (_statisticsWrite)
            {
                PaperFrame previous;
                lock (_gate)
                {
                    if (!IsCurrent(identity)) return false;
                    previous = _statistics[page];
                }
                var quota = page == 0 ? _bridge.Codex.Quota : null;
                var now = DateTimeOffset.Now;
                byte[] pixels = page == 0 ? RenderQuota(quota, now) : Render(page, null, now);
                var status = _bridge.Paper.Status;
                PaperFrame frame = previous != null && (status == null || !status.DisplayFault)
                    && previous.Pixels.SequenceEqual(pixels)
                    ? previous : new PaperFrame(pixels, _bridge.Paper.SendPage(page, pixels, false));
                lock (_gate)
                {
                    if (!IsCurrent(identity)) return false;
                    _statistics[page] = frame;
                    if (page == 0 && _awaitingFirstQuota == identity && IsUsableQuota(quota)) _awaitingFirstQuota = null;
                    return true;
                }
            }
        }

        private static bool IsUsableQuota(QuotaSnapshot quota)
        {
            return quota != null && !quota.IsStale && (quota.PrimaryRemainingPercent.HasValue || quota.SecondaryRemainingPercent.HasValue);
        }

        private void OnQuotaChanged()
        {
            R02DeviceInfo identity;
            lock (_gate)
            {
                identity = _awaitingFirstQuota;
                if (!IsCurrent(identity) || _sendingFirstQuota == identity || !IsUsableQuota(_bridge.Codex.Quota)) return;
                _sendingFirstQuota = identity;
            }
            Observe(Task.Run(delegate
            {
                bool sent = false;
                try { sent = SendStatisticsPage(identity, 0); }
                catch (IOException) { RetryStartup(identity); throw; }
                finally
                {
                    lock (_gate) if (_sendingFirstQuota == identity) _sendingFirstQuota = null;
                }
                if (sent) OnQuotaChanged();
            }));
        }

        internal void QueueQuotaUpdate()
        {
            Observe(RefreshQuotaPageAsync());
        }

        private Task RefreshQuotaPageAsync()
        {
            var identity = _bridge.PaperIdentity;
            lock (_gate)
                if (!IsCurrent(identity)) return Task.FromResult(false);
            return Task.Run(() => SendStatisticsPage(identity, 0));
        }

        private bool IsCurrent(R02DeviceInfo identity)
        {
            return !_disposed && identity != null && IsReady && _bridge.PaperIdentity == identity;
        }

        private void RetryStartup(R02DeviceInfo identity)
        {
            lock (_gate)
            {
                if (!IsCurrent(identity) || _startupRetriesLeft == 0) return;
                _startupRetriesLeft--;
                _timer.Change(StartupRetryMs, RefreshPeriodMs);
            }
        }

        public Task<bool> SyncNoteAsync(string text)
        {
            if (!IsReady) throw new IOException("请先连接支持墨水屏协议的 R0.2。");
            var identity = _bridge.PaperIdentity;
            return Task.Run(delegate
            {
                lock (_noteWrite)
                {
                    if (!IsReady || _bridge.PaperIdentity != identity)
                        throw new IOException("墨水屏已断开，请重新连接后再同步便签。");
                    byte[] pixels = PaperRender.Note(text, DateTimeOffset.Now);
                    uint crc = _bridge.Paper.SendPage(2, pixels, true);
                    var note = new PaperNoteCache(text ?? "", new PaperFrame(pixels, crc));
                    lock (_gate) _note = note;
                    if (_notePath == null) return false;
                    try { note.Save(_notePath); return true; }
                    catch (IOException) { return false; }
                    catch (UnauthorizedAccessException) { return false; }
                }
            });
        }

        public Task SyncStartupAsync(string text)
        {
            if (!IsStartupReady) throw new IOException("请连接支持启动页的 R0.2 固件。");
            var identity = _bridge.PaperIdentity;
            return Task.Run(delegate
            {
                byte[] pixels = PaperRender.Startup(text);
                if (!IsStartupReady || _bridge.PaperIdentity != identity)
                    throw new IOException("墨水屏已断开，请重新连接后再同步启动页。");
                _bridge.Paper.SendStartup(pixels, text);
                QueryStartup();
            });
        }

        private void OnIdentification()
        {
            lock (_gate)
            {
                if (_disposed || !IsReady) return;
                _lastStatisticsSync = null;
                _awaitingFirstQuota = _bridge.PaperIdentity;
                _startupRetriesLeft = StartupRetryLimit;
                Array.Clear(_statistics, 0, _statistics.Length);
                _timer.Change(0, RefreshPeriodMs);
            }
            QueryStartup();
        }

        private static void Observe(Task task)
        {
            task.ContinueWith(failed => { GC.KeepAlive(failed.Exception); },
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }

        public void Dispose()
        {
            _bridge.PaperIdentified -= OnIdentification;
            _bridge.Codex.Changed -= OnQuotaChanged;
            if (_antigravity != null) _antigravity.Changed -= QueueQuotaUpdate;
            lock (_gate)
            {
                _disposed = true;
                _timer.Dispose();
            }
        }
    }
}
