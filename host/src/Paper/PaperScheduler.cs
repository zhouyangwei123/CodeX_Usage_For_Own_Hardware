using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CodexToolsHost.Paper
{
    // A single worker owns page transfers. Waiting for a foreground refresh never blocks a background slot.
    internal sealed class PaperScheduler : IDisposable
    {
        internal const int DefaultDebounceMs = 3000, DefaultCooldownMs = 10000;
        private sealed class Write
        {
            internal byte Page;
            internal PaperFrame Frame;
            internal bool Show, Bypass, Automatic, Restore, CacheWebhook;
            internal int TtlSeconds;
            internal Func<PaperFrame> Fallback;
            internal Func<bool> IsValid;
            internal long QueuedAt;
            internal readonly TaskCompletionSource<bool> Result =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private sealed class Notification
        {
            internal PaperFrame Previous;
            internal long ExpiresAt;
            internal long RetryAt;
        }

        private readonly PaperClient _client;
        private readonly Func<object> _identity;
        private readonly int _debounce, _cooldown;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly object _gate = new object();
        private readonly Timer _timer;
        private readonly Write[] _pending = new Write[PaperSlots.Count];
        private readonly PaperFrame[] _confirmed = new PaperFrame[PaperSlots.Count];
        private readonly PaperFrame[] _webhook = new PaperFrame[PaperSlots.Count];
        private object _session;
        private Notification _notification;
        private Write _active;
        private long? _lastForeground;
        private bool _running;
        private volatile bool _disposed;

        internal PaperScheduler(PaperClient client, Func<object> identity, int debounceMs = DefaultDebounceMs,
            int cooldownMs = DefaultCooldownMs)
        {
            if (debounceMs < 0 || cooldownMs < 0) throw new ArgumentOutOfRangeException();
            _client = client;
            _identity = identity;
            _debounce = debounceMs;
            _cooldown = cooldownMs;
            _timer = new Timer(Process, null, Timeout.Infinite, Timeout.Infinite);
        }

        internal Task<bool> QueueAsync(object session, byte page, byte[] pixels, bool show = false,
            bool bypassCooldown = false, bool automatic = false, int ttlSeconds = 0,
            Func<PaperFrame> fallback = null, Func<bool> isValid = null, bool cacheWebhook = false)
        {
            if (page >= PaperSlots.Count || (show && page != 2) || pixels == null ||
                pixels.Length != PaperRender.ByteCount || ttlSeconds < 0 || (ttlSeconds != 0 && (!show || page != 2)))
                throw new ArgumentException("Invalid scheduled paper frame.");
            var copy = (byte[])pixels.Clone();
            var write = new Write { Page = page, Frame = new PaperFrame(copy, PaperClient.Crc32(copy)),
                Show = show, Bypass = bypassCooldown, Automatic = automatic, TtlSeconds = ttlSeconds,
                Fallback = fallback, IsValid = isValid, CacheWebhook = cacheWebhook, QueuedAt = _clock.ElapsedMilliseconds };
            lock (_gate)
            {
                if (_disposed || session == null || session != _identity()) throw new IOException("墨水屏当前无法同步。");
                AdoptSession(session);
                var previous = _pending[page];
                if (automatic && (previous != null && !previous.Automatic ||
                    _active != null && _active.Page == page && !_active.Automatic || page == 2 && _notification != null))
                    return Task.FromResult(true);
                // Identical periodic updates must not extend the debounce window.
                if (automatic && previous != null && previous.Frame.Crc == write.Frame.Crc)
                    return previous.Result.Task;
                if (previous != null) previous.Result.TrySetResult(previous.Automatic);
                _pending[page] = write;
                if (!_running) _timer.Change(0, Timeout.Infinite);
            }
            return write.Result.Task;
        }

        internal PaperFrame Confirmed(byte page)
        {
            lock (_gate) return !_disposed && _session == _identity() ? _confirmed[page] : null;
        }

        internal PaperFrame Webhook(byte page)
        {
            lock (_gate) return _webhook[page];
        }

        private void AdoptSession(object session)
        {
            if (_session == session) return;
            _session = session;
            _notification = null;
            _lastForeground = null;
            Array.Clear(_confirmed, 0, _confirmed.Length);
            foreach (var write in _pending)
                if (write != null) write.Result.TrySetException(new IOException("墨水屏已断开。"));
            Array.Clear(_pending, 0, _pending.Length);
        }

        private void Process(object ignored)
        {
            lock (_gate)
            {
                if (_disposed || _running) return;
                _running = true;
            }
            while (true)
            {
                Write write;
                bool foreground;
                object session;
                lock (_gate)
                {
                    if (_disposed) return;
                    session = _identity();
                    AdoptSession(session);
                    long now = _clock.ElapsedMilliseconds;
                    if (_pending[2] == null && _notification != null && _notification.ExpiresAt <= now &&
                        _notification.RetryAt <= now)
                        _pending[2] = new Write { Page = 2, Frame = _notification.Previous, Restore = true,
                            QueuedAt = _notification.ExpiresAt };

                    write = TakeReady(now, _client.Status, out foreground);
                    _active = write;
                    if (write == null)
                    {
                        _running = false;
                        if (Array.Exists(_pending, pending => pending != null))
                            _timer.Change(50, Timeout.Infinite); // Recheck in case the user changes physical pages.
                        else if (_notification != null)
                        {
                            long remaining = Math.Max(_notification.ExpiresAt, _notification.RetryAt) - now;
                            _timer.Change((int)Math.Min(int.MaxValue, Math.Max(1, remaining)), Timeout.Infinite);
                        }
                        return;
                    }
                }
                Execute(write, session, foreground);
            }
        }

        private Write TakeReady(long now, PaperStatus status, out bool foreground)
        {
            foreground = false;
            Write ready = null;
            foreach (var write in _pending)
            {
                if (write == null) continue;
                // Page 0 can release the startup display when the connection has no status yet.
                bool front = write.Show || (status != null && status.Selected == write.Page);
                if (front && !write.Bypass && !Unchanged(write, status) &&
                    (now < write.QueuedAt + _debounce ||
                     (_lastForeground.HasValue && now < _lastForeground.Value + _cooldown))) continue;
                if (ready != null && (ready.Bypass && !write.Bypass ||
                    ready.Bypass == write.Bypass && ready.QueuedAt <= write.QueuedAt)) continue;
                ready = write;
                foreground = front;
            }
            if (ready != null) _pending[ready.Page] = null;
            return ready;
        }

        private bool Unchanged(Write write, PaperStatus status)
        {
            if (status != null && status.DisplayFault) return false;
            if (write.Show && (status == null || status.Selected != write.Page)) return false;
            var frame = _confirmed[write.Page];
            if (frame != null) return frame.Crc == write.Frame.Crc;
            return status != null && status.Selected == write.Page && status.Rendered == write.Page &&
                (status.AvailablePages & (1 << write.Page)) != 0 && status.RenderedCrc == write.Frame.Crc;
        }

        private void Execute(Write write, object session, bool foreground)
        {
            PaperFrame restore = null;
            bool attempted = false;
            try
            {
                if (write.IsValid != null && !write.IsValid())
                {
                    write.Result.TrySetResult(write.Automatic);
                    return;
                }
                if (session != _identity()) throw new IOException("墨水屏已断开。");
                var status = _client.Status;
                if (write.TtlSeconds > 0) restore = Snapshot(status, write.Fallback);
                bool unchanged;
                lock (_gate) unchanged = Unchanged(write, status);
                if (!unchanged)
                {
                    attempted = true;
                    _client.SendScheduledPage(write.Page, write.Frame.Pixels, write.Show, delegate
                    {
                        if (_disposed || session != _identity()) throw new IOException("墨水屏已断开。");
                    });
                }

                lock (_gate)
                {
                    if (_disposed || session != _identity()) throw new IOException("墨水屏已断开。");
                    _confirmed[write.Page] = write.Frame;
                    if (write.CacheWebhook) _webhook[write.Page] = write.Frame;
                    long now = _clock.ElapsedMilliseconds;
                    if (!unchanged && (foreground || write.Show || status != null && status.Selected == write.Page))
                        _lastForeground = now;
                    if (write.Page == 2 && !write.Automatic)
                    {
                        _notification = restore == null ? null :
                            new Notification { Previous = restore, ExpiresAt = now + 1000L * write.TtlSeconds };
                        if (_notification != null && _pending[2] != null && _pending[2].Automatic)
                        {
                            _pending[2].Result.TrySetResult(true);
                            _pending[2] = null;
                        }
                    }
                }
                write.Result.TrySetResult(true);
            }
            catch (Exception error)
            {
                lock (_gate)
                {
                    if (!_disposed && session == _session)
                    {
                        if (attempted)
                        {
                            // END can reach the board even if its acknowledgement is lost.
                            _confirmed[write.Page] = null;
                            if (foreground) _lastForeground = _clock.ElapsedMilliseconds;
                            if (restore != null && _notification == null)
                                _notification = new Notification { Previous = restore,
                                    ExpiresAt = _clock.ElapsedMilliseconds + 1000L * write.TtlSeconds };
                        }
                        if (write.Restore && _notification != null)
                            _notification.RetryAt = _clock.ElapsedMilliseconds + Math.Max(1000, _cooldown);
                    }
                }
                if (write.Restore) write.Result.TrySetResult(false);
                else write.Result.TrySetException(error);
            }
        }

        private PaperFrame Snapshot(PaperStatus status, Func<PaperFrame> fallback)
        {
            lock (_gate)
            {
                if (_notification != null) return _notification.Previous;
                if (_confirmed[2] != null) return _confirmed[2];
            }
            var candidate = fallback == null ? null : fallback();
            if (candidate != null && status != null && ((status.AvailablePages & (1 << 2)) == 0 ||
                (!status.DisplayFault && status.Rendered == 2 && status.RenderedCrc == candidate.Crc)))
                return candidate;
            throw new PaperSnapshotUnavailableException();
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                AdoptSession(null);
                _timer.Dispose();
            }
        }
    }

    internal sealed class PaperSnapshotUnavailableException : InvalidOperationException
    {
        internal PaperSnapshotUnavailableException() : base("当前 Page 2 像素无法读取。请先同步 Page 2，再推送临时通知。") { }
    }
}
