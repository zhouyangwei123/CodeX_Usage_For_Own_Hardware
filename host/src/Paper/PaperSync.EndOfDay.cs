using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CodexToolsHost.Model;
using CodexToolsHost.Protocol;

namespace CodexToolsHost.Paper
{
    public sealed partial class PaperSync
    {
        private const int EodCheckPeriodMs = 15000;
        private readonly object _startupWrite = new object();
        private readonly Timer _eodTimer;
        private readonly string _eodPath;
        private PaperNoteCache _endOfDay;
        private Task<bool> _autoEndOfDay;
        private R02DeviceInfo _autoEndOfDayIdentity, _checkedStartupIdentity;
        private DateTime _checkedStartupHour;

        public Task SyncStartupAsync(string text)
        {
            byte[] pixels = PaperRender.Startup(text);
            if (!IsStartupReady) throw new IOException("请连接支持启动页的 R0.2 固件。");
            var identity = _bridge.PaperIdentity;
            text = PaperRender.NormalizeStartupText(text);
            return Task.Run(delegate
            {
                lock (_startupWrite)
                {
                    EnsureStartupReady(identity);
                    var cache = new PaperNoteCache(text, new PaperFrame(pixels, PaperClient.Crc32(pixels)));
                    QueryStartup();
                    if (!MatchesStartup(cache, Startup))
                        _bridge.Paper.SendStartup(pixels, text, () => EnsureStartupReady(identity));
                    QueryStartup();
                }
            });
        }

        internal bool IsRenderedStartup(PaperStartupState state)
        {
            lock (_gate) return MatchesStartup(_endOfDay, state);
        }

        private static bool MatchesStartup(PaperNoteCache cache, PaperStartupState startup)
        {
            return cache != null && startup != null && cache.Frame.Crc == startup.ImageCrc && cache.Text == startup.Text;
        }

        internal async Task<bool> SyncEndOfDayAsync(string signoff)
        {
            signoff = PaperRender.ValidateEndOfDaySignoff(signoff);
            if (!IsStartupReady || _eodPath == null) throw new IOException("请连接支持启动页的 R0.2 固件。");
            var identity = _bridge.PaperIdentity;
            await _usage.RefreshAsync().ConfigureAwait(false);
            return await Task.Run(() => WriteEndOfDay(identity, true, false, null, signoff)).ConfigureAwait(false);
        }

        internal Task<bool> TryEndOfDayAsync(bool sessionEvent, DateTimeOffset? at = null)
        {
            lock (_gate)
            {
                var now = at ?? DateTimeOffset.Now;
                var identity = _bridge.PaperIdentity;
                if (_eodPath == null || !IsCurrent(identity) || !IsStartupReady || !AutoEndOfDayDue(identity, sessionEvent, now))
                    return Task.FromResult(false);
                if (_autoEndOfDay == null || _autoEndOfDay.IsCompleted || _autoEndOfDayIdentity != identity)
                {
                    _autoEndOfDayIdentity = identity;
                    _autoEndOfDay = Task.Run(() => WriteEndOfDay(identity, false, sessionEvent, now, null));
                }
                return _autoEndOfDay;
            }
        }

        private bool AutoEndOfDayDue(R02DeviceInfo identity, bool sessionEvent, DateTimeOffset now)
        {
            return _config.PaperEodEnabled && (sessionEvent
                ? _config.PaperEodOnLockOrShutdown
                : _checkedStartupIdentity != identity || _checkedStartupHour != LocalHour(now));
        }

        private bool WriteEndOfDay(R02DeviceInfo identity, bool manual, bool sessionEvent, DateTimeOffset? at, string signoff)
        {
            lock (_startupWrite)
            {
                if (!IsCurrent(identity) || !IsStartupReady)
                {
                    if (manual) EnsureStartupReady(identity);
                    return false;
                }
                var report = Usage;
                var now = at ?? DateTimeOffset.Now;
                lock (_gate)
                    if (!manual && !AutoEndOfDayDue(identity, sessionEvent, now)) return false;

                var summary = PaperRender.SummarizeDay(report, CodexQuota, AntigravityQuota, now, signoff ?? _config.PaperEodSignoff);
                // A fresh, complete scan can establish a genuine zero after midnight.
                if (summary.TodayTotalTokens == 0 && (!report.ActivitySourceAvailable || report.IsImported ||
                    report.PeriodKind != "daily" || !report.IsScanComplete || report.ScanFailed ||
                    report.UpdatedAt.LocalDateTime.Date != now.LocalDateTime.Date)) return false;

                var frame = new PaperFrame(PaperRender.EndOfDayStartup(summary, AppConfig.NormalizePaperEodStyle(_config.PaperEodStyle)));
                var startup = _bridge.Paper.ReadStartup();
                EnsureStartupReady(identity);
                bool changed = frame.Crc != startup.ImageCrc;
                if (changed)
                {
                    var cache = new PaperNoteCache(summary.SignoffText, frame);
                    _bridge.Paper.SendStartup(frame.Pixels, cache.Text, delegate
                    {
                        EnsureStartupReady(identity);
                        // Keep the bitmap available for Follow even if the END acknowledgement is lost.
                        CacheStatisticsStartup(cache);
                        EnsureStartupReady(identity);
                    });
                }
                else
                {
                    bool cached;
                    lock (_gate) cached = MatchesStartup(_endOfDay, startup);
                    if (!cached) CacheStatisticsStartup(new PaperNoteCache(startup.Text, frame));
                }
                lock (_gate)
                {
                    _checkedStartupIdentity = identity;
                    _checkedStartupHour = LocalHour(now);
                }
                return changed || manual;
            }
        }

        private void CacheStatisticsStartup(PaperNoteCache cache)
        {
            cache.Save(_eodPath);
            lock (_gate) _endOfDay = cache;
        }

        private void EnsureStartupReady(R02DeviceInfo identity)
        {
            if (!IsCurrent(identity) || !IsStartupReady)
                throw new IOException("墨水屏已断开，请重新连接后再同步启动页。");
        }

        private static DateTime LocalHour(DateTimeOffset now)
        {
            DateTime local = now.LocalDateTime;
            return local.Date.AddHours(local.Hour);
        }
    }
}
