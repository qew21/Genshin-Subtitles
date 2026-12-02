using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace GI_Subtitles.Core.Overlay
{
    /// <summary>Rate-limited producer; all serialization, retention and file IO run on one background worker.</summary>
    public sealed class PipelineDiagnosticLog : IDisposable
    {
        private readonly BlockingCollection<PipelineDiagnosticRecord> _queue = new BlockingCollection<PipelineDiagnosticRecord>(256);
        private readonly Dictionary<string, DateTime> _last = new Dictionary<string, DateTime>();
        private readonly Func<DateTime> _utcNow;
        private readonly string _directory, _suffix;
        private readonly Action<string> _error;
        private readonly Task _worker;
        private readonly ManualResetEventSlim _stopping = new ManualResetEventSlim();
        private int _dropped;
        private static readonly Regex Owned = new Regex(@"^performance-(\d{10})-\d+-[a-f0-9]{8}\.jsonl$", RegexOptions.CultureInvariant);

        public PipelineDiagnosticLog(string directory, Action<string> error, Func<DateTime> utcNow = null)
        {
            _directory = Path.GetFullPath(directory);
            _error = error ?? throw new ArgumentNullException(nameof(error));
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _suffix = Process.GetCurrentProcess().Id + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            _worker = Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        // UI-thread producer. Routine details are sampled every five seconds per kind/outcome.
        public bool TryRecord(PipelineDiagnosticRecord record, PipelineDiagnosticRecord associatedSample = null)
        {
            DateTime now = _utcNow();
            string key = record.Kind + ":" + record.Outcome;
            if (_last.TryGetValue(key, out DateTime last) && now >= last && now - last < TimeSpan.FromSeconds(5)) return false;
            _last[key] = now;
            if (_queue.IsAddingCompleted) return false;
            if (associatedSample != null && !_queue.TryAdd(associatedSample)) Interlocked.Increment(ref _dropped);
            if (_queue.TryAdd(record)) return true;
            Interlocked.Increment(ref _dropped);
            return false;
        }

        public static bool IsExpiredOwnedFile(string path, DateTime nowUtc)
        {
            Match match = Owned.Match(Path.GetFileName(path));
            return match.Success && DateTime.TryParseExact(match.Groups[1].Value, "yyyyMMddHH", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime hour) &&
                nowUtc - hour >= TimeSpan.FromHours(73);
        }

        private void Cleanup(DateTime now)
        {
            foreach (string file in Directory.EnumerateFiles(_directory, "performance-*.jsonl", SearchOption.TopDirectoryOnly))
            {
                if (!IsExpiredOwnedFile(file, now)) continue;
                try { File.Delete(file); }
                catch (Exception ex) { _error("Cannot remove expired performance diagnostic " + file + ": " + ex.Message); }
            }
        }

        private void Run()
        {
            StreamWriter writer = null;
            string currentHour = null;
            DateTime lastFlush = DateTime.MinValue, lastCleanup = DateTime.MinValue;
            bool directoryReady = false;
            var settings = new JsonSerializerSettings { DefaultValueHandling = DefaultValueHandling.Ignore, NullValueHandling = NullValueHandling.Ignore };
            try
            {
                while (!_queue.IsCompleted)
                {
                    try
                    {
                        DateTime now = _utcNow();
                        if (!directoryReady) { Directory.CreateDirectory(_directory); directoryReady = true; }
                        if (now - lastCleanup >= TimeSpan.FromHours(1)) { Cleanup(now); lastCleanup = now; }
                        if (_queue.TryTake(out PipelineDiagnosticRecord record, 1000))
                        {
                            string hour = _utcNow().ToString("yyyyMMddHH", CultureInfo.InvariantCulture);
                            if (writer == null || currentHour != hour)
                            {
                                writer?.Dispose();
                                writer = new StreamWriter(Path.Combine(_directory, "performance-" + hour + "-" + _suffix + ".jsonl"), true, new UTF8Encoding(false), 16384);
                                currentHour = hour;
                            }
                            writer.WriteLine(JsonConvert.SerializeObject(record, settings));
                        }
                        if (now - lastFlush >= TimeSpan.FromSeconds(5))
                        {
                            writer?.Flush(); lastFlush = now;
                            int dropped = Interlocked.Exchange(ref _dropped, 0);
                            if (dropped != 0) _error("Performance diagnostic records lost after backlog or write failure; count=" + dropped + ". Check disk availability.");
                        }
                    }
                    catch (Exception ex)
                    {
                        _error("Performance diagnostic write failed; check disk space and directory permissions: " + ex.Message);
                        try { writer?.Dispose(); } catch { }
                        writer = null;
                        directoryReady = false;
                        // Failure is observable; bounded memory and a retry delay protect gameplay.
                        if (_queue.IsAddingCompleted) break;
                        Interlocked.Increment(ref _dropped);
                        _stopping.Wait(30000);
                    }
                }
            }
            finally
            {
                try { writer?.Dispose(); }
                catch (Exception ex) { _error("Cannot flush performance diagnostics: " + ex.Message); }
            }
        }

        public void Dispose()
        {
            _queue.CompleteAdding();
            _stopping.Set();
            if (!_worker.Wait(200)) Task.Run(() => _error("Performance diagnostic shutdown flush is still pending."));
        }
        internal bool WaitForCompletion(int milliseconds) => _worker.Wait(milliseconds);
    }
}
