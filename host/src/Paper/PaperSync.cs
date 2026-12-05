using System;
using System.Collections.Generic;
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
    public sealed partial class PaperSync : IDisposable
    {
        private const int RefreshPeriodMs = PaperRender.UpdateSeconds * 1000;
        private const int StartupRetryMs = 1500;
        private const int StartupRetryLimit = 2;
        private static readonly byte[] SlotNumbers = { 0, 1, 2 };
        private readonly BridgeService _bridge;
        private readonly LocalUsageService _usage;
        private readonly AppConfig _config;
        private readonly AntigravityQuotaService _antigravity;
        private readonly Timer _timer;
        private readonly object _gate = new object();
        private readonly PaperScheduler _scheduler;
        private readonly SemaphoreSlim _noteWrite = new SemaphoreSlim(1);
        private readonly SemaphoreSlim _imageWrite = new SemaphoreSlim(1);
        private readonly string _notePath;
        private readonly string _imagePath;
        private Task _refresh;
        private R02DeviceInfo _refreshIdentity;
        private R02DeviceInfo _awaitingFirstQuota;
        private R02DeviceInfo _sendingFirstQuota;
        private int _startupRetriesLeft;
        private volatile bool _disposed;
        private DateTimeOffset? _lastStatisticsSync;
        private PaperNoteCache _note;
        private PaperImageCache _fixedImage;
        private bool _savingNote;
        private PaperStartupState _startupSnapshot;
        private PaperFrame _startupFrame;

        public PaperSync(BridgeService bridge, LocalUsageService usage, string profileDirectory = null)
            : this(bridge, usage, profileDirectory, null, null)
        {
        }

        public PaperSync(BridgeService bridge, LocalUsageService usage, string profileDirectory, AppConfig config,
            AntigravityQuotaService antigravity)
            : this(bridge, usage, profileDirectory, config, antigravity,
                PaperScheduler.DefaultDebounceMs, PaperScheduler.DefaultCooldownMs)
        {
        }

        internal PaperSync(BridgeService bridge, LocalUsageService usage, string profileDirectory, AppConfig config,
            AntigravityQuotaService antigravity, int debounceMs, int cooldownMs)
        {
            _bridge = bridge;
            _usage = usage;
            _config = config;
            _antigravity = antigravity;
            _scheduler = new PaperScheduler(bridge.Paper, CurrentIdentity, debounceMs, cooldownMs);
            if (!string.IsNullOrEmpty(profileDirectory))
            {
                _notePath = Path.Combine(profileDirectory, "paper-note.bin");
                _imagePath = Path.Combine(profileDirectory, "paper-image.bin");
            }
            _note = PaperNoteCache.Read(_notePath);
            _fixedImage = PaperImageCache.Read(_imagePath);
            if (config != null && !string.IsNullOrEmpty(config.ConfigPath))
            {
                _eodPath = Path.Combine(Path.GetDirectoryName(config.ConfigPath), "paper-eod.bin");
                _endOfDay = PaperNoteCache.Read(_eodPath);
                _eodTimer = new Timer(_ => Observe(TryEndOfDayAsync(false)), null,
                    EodCheckPeriodMs, EodCheckPeriodMs);
            }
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
        internal PaperImageCache FixedImage { get { lock (_gate) return _fixedImage; } }
        internal event Action FixedImageChanged;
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
                else if (status.Rendered >= PaperSlots.Count) frame = null;
                else
                {
                    frame = _scheduler.Confirmed(status.Rendered);
                    var content = PaperSlots.Resolve(_config, status.Rendered);
                    if (frame == null && content == PaperSlotContent.Note && _note != null)
                        frame = _note.Frame;
                    if ((frame == null || frame.Crc != status.RenderedCrc) && content == PaperSlotContent.Image && _fixedImage != null)
                        frame = _fixedImage.Frame;
                }
            }
            if (frame != null && frame.Crc == status.RenderedCrc)
            {
                message = null;
                return frame;
            }
            message = status.Rendered < PaperSlots.Count && (status.AvailablePages & (1 << status.Rendered)) != 0 &&
                PaperSlots.Resolve(_config, status.Rendered) == PaperSlotContent.Note
                ? "板上已有便签\n同步后可在此显示"
                : "等待墨水屏刷新";
            return null;
        }

        private PaperFrame GetStartupFrame()
        {
            var state = Startup;
            if (MatchesStartup(_webhookStartup, state)) return _webhookStartup.Frame;
            if (MatchesStartup(_endOfDay, state)) return _endOfDay.Frame;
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
            var content = PaperSlots.Resolve(_config, page);
            var saved = content == PaperSlotContent.Note ? Note : null;
            var image = content == PaperSlotContent.Image ? FixedImage : null;
            if (image != null) return image.Frame.Pixels.ToArray();
            if (content == PaperSlotContent.Webhook)
            {
                var cached = _scheduler.Webhook(page);
                return cached == null ? PaperRender.WebhookPlaceholder(HttpPort) : cached.Pixels.ToArray();
            }
            return saved != null && (note == null || note == saved.Text) ? saved.Frame.Pixels.ToArray() :
                PaperSlots.Render(content, CodexQuota, AntigravityQuota, Usage, note, now,
                    _config == null || _config.PaperShowQuotaReset);
        }

        public async Task RefreshAsync()
        {
            if (!IsReady) return;
            Task antigravity = _antigravity == null ? null : _antigravity.RefreshNowAsync();
            await RefreshStatistics().ConfigureAwait(false);
            if (antigravity != null)
            {
                await antigravity.ConfigureAwait(false);
                await RefreshQuotaSlotsAsync().ConfigureAwait(false);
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
                // Slot 0 releases the startup screen even while quota and usage are opening.
                Task<bool> first = initial ? SendSlotAsync(identity, 0) : Task.FromResult(true);
                var status = Status;
                if (initial && (status == null || status.Selected != 0) &&
                    !await first.ConfigureAwait(false)) return;
                var assignment = SlotNumbers.Select(slot => PaperSlots.Resolve(_config, slot)).ToArray();
                var quota = RefreshSlotsAsync(identity, SlotNumbers.Where(slot => PaperSlots.UsesQuota(assignment[slot])),
                    _bridge.Codex.RefreshQuotaAsync);
                var usage = RefreshSlotsAsync(identity, SlotNumbers.Where(slot => PaperSlots.UsesUsage(assignment[slot])), _usage.RefreshAsync);
                var staticSlots = RefreshSlotsAsync(identity,
                    SlotNumbers.Where(slot => !PaperSlots.UsesQuota(assignment[slot]) && !PaperSlots.UsesUsage(assignment[slot])), null);
                bool[] sent = await Task.WhenAll(first, quota, usage, staticSlots).ConfigureAwait(false);
                lock (_gate)
                    if (sent.All(ok => ok) && IsCurrent(identity)) _lastStatisticsSync = DateTimeOffset.Now;
            }
            catch (IOException)
            {
                if (initial) RetryStartup(identity);
                throw;
            }
        }

        private async Task<bool> RefreshSlotsAsync(R02DeviceInfo identity, IEnumerable<byte> slots, Func<Task> refresh)
        {
            if (refresh != null && slots.Any())
            {
                try { await refresh().ConfigureAwait(false); }
                catch { /* The source publishes its last available snapshot. */ }
            }
            return await SendSlotsAsync(identity, slots).ConfigureAwait(false);
        }

        private async Task<bool> SendSlotsAsync(R02DeviceInfo identity, IEnumerable<byte> slots)
        {
            // Queue every slot before waiting. A foreground debounce must not hold back a background page.
            var results = await Task.WhenAll(slots.Select(slot => SendSlotAsync(identity, slot))).ConfigureAwait(false);
            return results.All(ok => ok);
        }

        private async Task<bool> SendSlotAsync(R02DeviceInfo identity, byte slot)
        {
            if (!IsCurrent(identity)) return false;
            var content = PaperSlots.Resolve(_config, slot);
            var cached = _scheduler.Webhook(slot);
            var quota = CodexQuota;
            PaperNoteCache note;
            PaperImageCache image;
            lock (_gate)
            {
                note = _note;
                image = _fixedImage;
                if (content == PaperSlotContent.Note && _savingNote) return true;
            }
            // Preserve device-only notes when the host has no copy of their pixels.
            if (content == PaperSlotContent.Note && slot == 2 && note == null) return true;
            bool showReset = _config == null || _config.PaperShowQuotaReset;
            byte[] pixels = SlotPixels(content, cached, note, image, quota, DateTimeOffset.Now, showReset);
            bool sent = await _scheduler.QueueAsync(identity, slot, pixels, automatic: true, isValid: delegate
            {
                if (content != PaperSlots.Resolve(_config, slot) || cached != _scheduler.Webhook(slot)) return false;
                if (PaperSlots.UsesQuota(content) && _config != null && showReset != _config.PaperShowQuotaReset)
                    return false;
                if (content == PaperSlotContent.Note)
                    lock (_gate) return !_savingNote && note == _note;
                if (content == PaperSlotContent.Image) return image == FixedImage;
                return true;
            }).ConfigureAwait(false);
            if (sent && PaperSlots.UsesQuota(content) && IsUsableQuota(quota))
                lock (_gate) if (_awaitingFirstQuota == identity) _awaitingFirstQuota = null;
            return sent;
        }

        private byte[] SlotPixels(PaperSlotContent content, PaperFrame cached, PaperNoteCache note, PaperImageCache image,
            QuotaSnapshot quota, DateTimeOffset now, bool showReset)
        {
            if (content == PaperSlotContent.Note && note != null) return note.Frame.Pixels;
            if (content == PaperSlotContent.Image && image != null) return image.Frame.Pixels;
            if (content == PaperSlotContent.Webhook)
                return cached == null ? PaperRender.WebhookPlaceholder(HttpPort) : cached.Pixels;
            return PaperSlots.Render(content, quota, AntigravityQuota, Usage, null, now, showReset);
        }

        private int HttpPort { get { return _config == null ? AppConfig.DefaultPaperHttpPort : _config.PaperHttpPort; } }

        internal Task<bool> PushAsync(byte slot, byte[] pixels, bool show, int ttlSeconds, bool notification)
        {
            if (ttlSeconds > 0 && Status == null) QueryStatus();
            return _scheduler.QueueAsync(CurrentIdentity(), slot, pixels, show, ttlSeconds: ttlSeconds,
                fallback: ttlSeconds == 0 ? (Func<PaperFrame>)null : Page2Fallback, cacheWebhook: !notification);
        }

        private PaperFrame Page2Fallback()
        {
            byte[] pixels = Render(2, null, DateTimeOffset.Now);
            return new PaperFrame(pixels, PaperClient.Crc32(pixels));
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
            Observe(Task.Run(async delegate
            {
                try
                {
                    if (await SendQuotaSlotsAsync(identity).ConfigureAwait(false))
                        lock (_gate) if (_awaitingFirstQuota == identity) _awaitingFirstQuota = null;
                }
                catch (IOException) { RetryStartup(identity); throw; }
                finally
                {
                    lock (_gate) if (_sendingFirstQuota == identity) _sendingFirstQuota = null;
                }
            }));
        }

        internal void QueueQuotaUpdate()
        {
            Observe(RefreshQuotaSlotsAsync());
        }

        private Task RefreshQuotaSlotsAsync()
        {
            var identity = _bridge.PaperIdentity;
            lock (_gate)
                if (!IsCurrent(identity)) return Task.FromResult(false);
            return Task.Run(() => SendQuotaSlotsAsync(identity));
        }

        private Task<bool> SendQuotaSlotsAsync(R02DeviceInfo identity)
        {
            return SendSlotsAsync(identity, SlotNumbers.Where(slot => PaperSlots.UsesQuota(PaperSlots.Resolve(_config, slot))));
        }

        internal void QueueSlotUpdate(byte slot)
        {
            var identity = _bridge.PaperIdentity;
            if (IsCurrent(identity)) Observe(Task.Run(() => SendSlotAsync(identity, slot)));
        }

        private bool IsCurrent(R02DeviceInfo identity)
        {
            return !_disposed && identity != null && IsReady && _bridge.PaperIdentity == identity;
        }

        private R02DeviceInfo CurrentIdentity()
        {
            var identity = _bridge.PaperIdentity;
            return IsCurrent(identity) ? identity : null;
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

        public async Task<bool> SyncNoteAsync(string text)
        {
            var identity = CurrentIdentity();
            byte[] pixels = PaperRender.Note(text, DateTimeOffset.Now, false);
            var note = new PaperNoteCache(text ?? "", new PaperFrame(pixels, PaperClient.Crc32(pixels)));
            await _noteWrite.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed) throw new ObjectDisposedException("PaperSync");
                lock (_gate) _savingNote = true;
                var results = await Task.WhenAll(SlotNumbers.Where(slot => PaperSlots.Resolve(_config, slot) == PaperSlotContent.Note)
                    .Select(slot => _scheduler.QueueAsync(identity, slot, pixels, slot == 2, bypassCooldown: true))).ConfigureAwait(false);
                if (!results.All(ok => ok)) throw new IOException("便签同步被更新的推送取代，请重试。");
                lock (_gate) _note = note;
                return await Task.Run(delegate
                {
                    if (_notePath == null) return false;
                    try { note.Save(_notePath); return true; }
                    catch (IOException) { return false; }
                    catch (UnauthorizedAccessException) { return false; }
                }).ConfigureAwait(false);
            }
            finally
            {
                lock (_gate) _savingNote = false;
                _noteWrite.Release();
            }
        }

        public async Task<bool> SyncFixedImageAsync(byte[] sourceBytes, string mode)
        {
            await _imageWrite.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed) throw new ObjectDisposedException("PaperSync");
                var image = await Task.Run(delegate
                {
                    byte[] pixels = PaperGraphics.ImageFrame(sourceBytes, mode: mode);
                    var candidate = new PaperImageCache(mode, pixels);
                    if (_imagePath != null)
                    {
                        try { candidate.Save(_imagePath); }
                        catch (IOException ex) { throw new IOException("无法保存本机图片缓存。", ex); }
                        catch (UnauthorizedAccessException ex) { throw new IOException("无法保存本机图片缓存。", ex); }
                    }
                    return candidate;
                }).ConfigureAwait(false);
                lock (_gate) _fixedImage = image;
                var changed = FixedImageChanged;
                if (changed != null) changed();

                var identity = CurrentIdentity();
                if (identity == null) return false;
                try
                {
                    bool[] results = await Task.WhenAll(SlotNumbers
                        .Where(slot => PaperSlots.Resolve(_config, slot) == PaperSlotContent.Image)
                        .Select(async slot => await _scheduler.QueueAsync(identity, slot, image.Frame.Pixels,
                            show: slot == 2, bypassCooldown: true,
                            isValid: () => PaperSlots.Resolve(_config, slot) == PaperSlotContent.Image)
                            .ConfigureAwait(false))).ConfigureAwait(false);
                    if (results.Any(ok => !ok)) throw new IOException("画面已被更新的请求取代。");
                    return results.Length != 0;
                }
                catch (IOException ex)
                {
                    throw new IOException("图片已保存，墨水屏同步失败：" + ex.Message, ex);
                }
            }
            finally { _imageWrite.Release(); }
        }

        private void OnIdentification()
        {
            lock (_gate)
            {
                if (_disposed || !IsReady) return;
                _lastStatisticsSync = null;
                _awaitingFirstQuota = _bridge.PaperIdentity;
                _startupRetriesLeft = StartupRetryLimit;
                _timer.Change(0, RefreshPeriodMs);
            }
            QueryStatus();
            QueryStartup();
            Observe(TryEndOfDayAsync(false));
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
                if (_eodTimer != null) _eodTimer.Dispose();
            }
            _scheduler.Dispose();
        }
    }
}
