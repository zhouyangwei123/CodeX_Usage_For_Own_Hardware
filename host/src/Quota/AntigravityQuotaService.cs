using System;
using System.Threading;
using System.Threading.Tasks;

namespace CodexToolsHost.Quota
{
    public sealed class AntigravityQuotaService : IDisposable
    {
        private readonly object _gate = new object();
        private readonly Func<AntigravityQuota> _read;
        private readonly TimeSpan _period;
        private AntigravityQuota _current;
        private Timer _timer;
        private Task _refresh;
        private bool _disposed;

        public AntigravityQuotaService(Func<AntigravityQuota> read = null, TimeSpan? pollInterval = null)
        {
            _read = read ?? AntigravityQuota.ReadCurrent;
            _period = pollInterval ?? TimeSpan.FromSeconds(180);
            if (_period.TotalMilliseconds < 1 || _period.TotalMilliseconds > int.MaxValue)
                throw new ArgumentOutOfRangeException("pollInterval");
        }

        public AntigravityQuota Current { get { lock (_gate) return _current; } }
        public event Action Changed;

        public void Start()
        {
            lock (_gate)
            {
                if (_disposed || _timer != null) return;
                _timer = new Timer(_ => RefreshNowAsync(), null, TimeSpan.Zero, _period);
            }
        }

        public Task RefreshNowAsync()
        {
            lock (_gate)
            {
                if (_disposed) return Task.FromResult(false);
                if (_refresh == null || _refresh.IsCompleted) _refresh = Task.Run((Action)Refresh);
                return _refresh;
            }
        }

        private void Refresh()
        {
            AntigravityQuota value;
            try { value = _read(); }
            catch (Exception) { value = null; }

            Action handlers;
            lock (_gate)
            {
                if (_disposed) return;
                if (value == null && _current != null) value = _current.AsStale();
                bool changed = !SameQuota(_current, value);
                _current = value;
                handlers = changed ? Changed : null;
            }
            if (handlers == null) return;
            foreach (Action handler in handlers.GetInvocationList())
            {
                lock (_gate) if (_disposed) return;
                try { handler(); }
                catch (Exception) { /* A subscriber must not stop the shared poller. */ }
            }
        }

        private static bool SameQuota(AntigravityQuota first, AntigravityQuota second)
        {
            return first == second || (first != null && second != null &&
                first.FiveHourFraction == second.FiveHourFraction && first.WeeklyFraction == second.WeeklyFraction &&
                first.FiveHourResetsAt == second.FiveHourResetsAt && first.WeeklyResetsAt == second.WeeklyResetsAt &&
                first.IsStale == second.IsStale);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                if (_timer != null) _timer.Dispose();
                Changed = null;
            }
        }
    }
}
