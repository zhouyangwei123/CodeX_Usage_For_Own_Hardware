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
        private readonly object _slotWrite = new object();
        private readonly PaperFrame[] _slots = new PaperFrame[PaperSlots.Count];
        private readonly string _notePath;
        private Task _refresh;
        private R02DeviceInfo _refreshIdentity;
        private R02DeviceInfo _awaitingFirstQuota;
        private R02DeviceInfo _sendingFirstQuota;
        private int _startupRetriesLeft;
        private volatile bool _disposed;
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
                else if (status.Rendered >= _slots.Length) frame = null;
                else
                {
                    frame = _slots[status.Rendered];
                    if (frame == null && PaperSlots.Resolve(_config, status.Rendered) == PaperSlotContent.Note && _note != null)
                        frame = _note.Frame;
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
                if (initial && !SendSlot(identity, 0)) return;
                var assignment = SlotNumbers.Select(slot => PaperSlots.Resolve(_config, slot)).ToArray();
                var quota = RefreshSlotsAsync(identity, SlotNumbers.Where(slot => PaperSlots.UsesQuota(assignment[slot])),
                    _bridge.Codex.RefreshQuotaAsync);
                var usage = RefreshSlotsAsync(identity, SlotNumbers.Where(slot => PaperSlots.UsesUsage(assignment[slot])), _usage.RefreshAsync);
                var staticSlots = RefreshSlotsAsync(identity,
                    SlotNumbers.Where(slot => !PaperSlots.UsesQuota(assignment[slot]) && !PaperSlots.UsesUsage(assignment[slot])), null);
                bool[] sent = await Task.WhenAll(quota, usage, staticSlots).ConfigureAwait(false);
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
            return SendSlots(identity, slots);
        }

        private bool SendSlots(R02DeviceInfo identity, IEnumerable<byte> slots)
        {
            foreach (byte slot in slots)
                if (!SendSlot(identity, slot)) return false;
            return true;
        }

        private bool SendSlot(R02DeviceInfo identity, byte slot)
        {
            lock (_slotWrite)
            {
                PaperFrame previous;
                PaperNoteCache note;
                lock (_gate)
                {
                    if (!IsCurrent(identity)) return false;
                    previous = _slots[slot];
                    note = _note;
                }
                var content = PaperSlots.Resolve(_config, slot);
                // With no local note, preserve an existing device-only note across reconnects.
                if (content == PaperSlotContent.Note && slot == 2 && note == null && previous == null) return true;
                var quota = CodexQuota;
                var now = DateTimeOffset.Now;
                byte[] pixels = content == PaperSlotContent.Note && note != null ? note.Frame.Pixels :
                    PaperSlots.Render(content, quota, AntigravityQuota, Usage, null, now,
                        _config == null || _config.PaperShowQuotaReset);
                if (!SendSlotFrame(identity, slot, previous, pixels, false)) return false;
                if (PaperSlots.UsesQuota(content) && IsUsableQuota(quota))
                    lock (_gate) if (_awaitingFirstQuota == identity) _awaitingFirstQuota = null;
                return true;
            }
        }

        private bool SendSlotFrame(R02DeviceInfo identity, byte slot, PaperFrame previous, byte[] pixels, bool show)
        {
            if (!IsCurrent(identity)) return false;
            var status = Status;
            if (previous != null && (status == null || !status.DisplayFault) && previous.Pixels.SequenceEqual(pixels) &&
                (!show || status != null && status.Selected == slot)) return true;

            var frame = new PaperFrame(pixels, _bridge.Paper.SendPage(slot, pixels, show));
            lock (_gate)
            {
                if (!IsCurrent(identity)) return false;
                _slots[slot] = frame;
                return true;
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
                try
                {
                    if (SendQuotaSlots(identity))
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
            return Task.Run(() => SendQuotaSlots(identity));
        }

        private bool SendQuotaSlots(R02DeviceInfo identity)
        {
            return SendSlots(identity, SlotNumbers.Where(slot => PaperSlots.UsesQuota(PaperSlots.Resolve(_config, slot))));
        }

        internal void QueueSlotUpdate(byte slot)
        {
            var identity = _bridge.PaperIdentity;
            if (IsCurrent(identity)) Observe(Task.Run(() => SendSlot(identity, slot)));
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
            var identity = _bridge.PaperIdentity;
            return Task.Run(delegate
            {
                lock (_slotWrite)
                {
                    if (_disposed) throw new ObjectDisposedException("PaperSync");
                    byte[] pixels = PaperRender.Note(text, DateTimeOffset.Now, false);
                    var note = new PaperNoteCache(text ?? "", new PaperFrame(pixels, PaperClient.Crc32(pixels)));
                    foreach (byte slot in SlotNumbers.Where(slot => PaperSlots.Resolve(_config, slot) == PaperSlotContent.Note))
                    {
                        PaperFrame previous;
                        lock (_gate) previous = _slots[slot];
                        if (!SendSlotFrame(identity, slot, previous, pixels, slot == 2))
                            throw new IOException("墨水屏已断开，请重新连接后再同步便签。");
                    }
                    lock (_gate) _note = note;
                    if (_notePath == null) return false;
                    try { note.Save(_notePath); return true; }
                    catch (IOException) { return false; }
                    catch (UnauthorizedAccessException) { return false; }
                }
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
                Array.Clear(_slots, 0, _slots.Length);
                _timer.Change(0, RefreshPeriodMs);
            }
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
        }
    }
}
