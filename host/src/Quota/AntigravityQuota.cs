using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace CodexToolsHost.Quota
{
    public sealed class AntigravityQuota
    {
        private const int MaxReportLength = 64 * 1024;
        // Earlier versions could treat /usage as the prompt for a model turn.
        private static readonly Version FirstReadOnlyUsageVersion = new Version(1, 1, 11);

        public AntigravityQuota(decimal fiveHourFraction, decimal weeklyFraction)
            : this(fiveHourFraction, weeklyFraction, null, null, DateTimeOffset.UtcNow, false)
        {
        }

        public AntigravityQuota(decimal fiveHourFraction, decimal weeklyFraction,
            DateTimeOffset? fiveHourResetsAt, DateTimeOffset? weeklyResetsAt, DateTimeOffset observedAt, bool isStale)
        {
            FiveHourFraction = fiveHourFraction;
            WeeklyFraction = weeklyFraction;
            FiveHourResetsAt = fiveHourResetsAt;
            WeeklyResetsAt = weeklyResetsAt;
            ObservedAt = observedAt;
            IsStale = isStale;
        }

        public decimal FiveHourFraction { get; private set; }
        public decimal WeeklyFraction { get; private set; }
        public DateTimeOffset? FiveHourResetsAt { get; private set; }
        public DateTimeOffset? WeeklyResetsAt { get; private set; }
        public DateTimeOffset ObservedAt { get; private set; }
        public bool IsStale { get; private set; }

        internal AntigravityQuota AsStale()
        {
            return IsStale ? this : new AntigravityQuota(FiveHourFraction, WeeklyFraction,
                FiveHourResetsAt, WeeklyResetsAt, ObservedAt, true);
        }

        internal static string FormatHudWindows(AntigravityQuota quota, bool pixel)
        {
            string missing = pixel ? "--" : "—";
            string fiveHour = quota == null ? missing : FormatPercent(quota.FiveHourFraction, pixel);
            string weekly = quota == null ? missing : FormatPercent(quota.WeeklyFraction, pixel);
            return pixel ? "GEM 5H" + fiveHour + " 7D" + weekly : "5h " + fiveHour + "  ·  7d " + weekly;
        }

        private static string FormatPercent(decimal fraction, bool whole)
        {
            decimal percent = decimal.Round(fraction * 100m, whole ? 0 : 1, MidpointRounding.AwayFromZero);
            return percent.ToString(whole ? "0" : "0.#", CultureInfo.InvariantCulture) + "%";
        }

        internal static AntigravityQuota ReadCurrent()
        {
            try
            {
                string cli = FindCli();
                if (cli == null) return null;
                string versionOutput = Run(cli, "--version", 4000);
                var versionMatch = Regex.Match(versionOutput ?? "", @"^\s*(?:agy\s+)?(\d+\.\d+\.\d+)\s*$");
                Version version;
                if (!versionMatch.Success || !Version.TryParse(versionMatch.Groups[1].Value, out version) ||
                    version < FirstReadOnlyUsageVersion) return null;
                string report = Run(cli, "-p \"/usage\" --output-format json --print-timeout 15s", 20000);
                return Parse(report);
            }
            catch (Exception error)
            {
                if (error is Win32Exception || error is InvalidOperationException || error is IOException ||
                    error is UnauthorizedAccessException || error is AggregateException) return null;
                throw;
            }
        }

        private static string FindCli()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string official = Path.Combine(local, "agy", "bin", "agy.exe");
            if (File.Exists(official)) return official;

            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string directory in path.Split(Path.PathSeparator))
            {
                try
                {
                    string expanded = Environment.ExpandEnvironmentVariables(directory.Trim().Trim('"'));
                    if (!Path.IsPathRooted(expanded)) continue;
                    string candidate = Path.Combine(expanded, "agy.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException) { }
            }
            return null;
        }

        private static string Run(string executable, string arguments, int timeoutMs)
        {
            using (var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = executable,
                    Arguments = arguments,
                    WorkingDirectory = Path.GetTempPath(),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8
                }
            })
            {
                // The CLI updater can spawn a visible console beyond this hidden process.
                process.StartInfo.EnvironmentVariables["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
                if (!process.Start()) return null;
                process.StandardInput.Close();
                Task<string> stdout = process.StandardOutput.ReadToEndAsync();
                Task drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
                if (!process.WaitForExit(timeoutMs))
                {
                    process.Kill();
                    return null;
                }
                if (!Task.WaitAll(new Task[] { stdout, drain }, 1500) || process.ExitCode != 0) return null;
                return stdout.Result.Length <= MaxReportLength ? stdout.Result : null;
            }
        }

        internal static AntigravityQuota Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > MaxReportLength) return null;
            try
            {
                var root = new JavaScriptSerializer { MaxJsonLength = MaxReportLength, RecursionLimit = 20 }
                    .DeserializeObject(json) as IDictionary<string, object>;
                var command = QuotaParser.Dict(root, "command");
                if (QuotaParser.Text(root, "status") != "SUCCESS" || QuotaParser.Text(command, "name") != "usage")
                    return null;
                var groups = Objects(QuotaParser.Dict(command, "data"), "groups");
                var buckets = groups.SelectMany(group => Objects(group, "buckets")).ToArray();
                DateTimeOffset? fiveHourReset, weeklyReset;
                decimal? fiveHour = ReadBucket(buckets, "gemini-5h", "5h", out fiveHourReset);
                decimal? weekly = ReadBucket(buckets, "gemini-weekly", "weekly", out weeklyReset);
                return fiveHour.HasValue && weekly.HasValue
                    ? new AntigravityQuota(fiveHour.Value, weekly.Value, fiveHourReset, weeklyReset, DateTimeOffset.UtcNow, false)
                    : null;
            }
            catch (Exception error)
            {
                if (error is ArgumentException || error is OverflowException || error is InvalidOperationException) return null;
                throw;
            }
        }

        private static IEnumerable<IDictionary<string, object>> Objects(IDictionary<string, object> parent, string key)
        {
            object value;
            var list = parent != null && parent.TryGetValue(key, out value) ? value as IList : null;
            return list == null ? Enumerable.Empty<IDictionary<string, object>>() : list.OfType<IDictionary<string, object>>();
        }

        private static decimal? ReadBucket(IEnumerable<IDictionary<string, object>> buckets, string id, string window,
            out DateTimeOffset? reset)
        {
            reset = null;
            var matches = buckets.Where(bucket => QuotaParser.Text(bucket, "id") == id).Take(2).ToArray();
            if (matches.Length != 1 || QuotaParser.Text(matches[0], "window") != window) return null;
            object disabled;
            if (matches[0].TryGetValue("disabled", out disabled) && !Equals(disabled, false)) return null;
            object number;
            if (!matches[0].TryGetValue("remaining_fraction", out number) ||
                !(number is int || number is long || number is decimal || number is double)) return null;
            decimal fraction = Convert.ToDecimal(number, CultureInfo.InvariantCulture);
            if (fraction < 0m || fraction > 1m) return null;
            DateTimeOffset timestamp;
            if (DateTimeOffset.TryParse(QuotaParser.Text(matches[0], "reset_time"), CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out timestamp) && timestamp.Year > 1971)
                reset = timestamp;
            return fraction;
        }
    }
}
