using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using GI_Subtitles.Core.Overlay;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;

namespace GI_Test
{
    [TestClass]
    public class TestPipelineDiagnosticLog
    {
        [TestMethod]
        public void BackgroundLog_Throttles_Flushes_AndPrunesOnlyOwnedExpiredFiles()
        {
            string dir = Path.Combine(Path.GetTempPath(), "gi-performance-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            DateTime now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
            string old = Path.Combine(dir, "performance-2026112810-123-abcd1234.jsonl");
            string current = Path.Combine(dir, "performance-2026120110-123-abcd1234.jsonl");
            string unrelated = Path.Combine(dir, "notes.jsonl");
            File.WriteAllText(old, "old"); File.WriteAllText(current, "current"); File.WriteAllText(unrelated, "keep");
            var errors = new List<string>();
            try
            {
                var log = new PipelineDiagnosticLog(dir, error => { lock (errors) errors.Add(error); }, () => now);
                Assert.IsTrue(log.TryRecord(new PipelineDiagnosticRecord { Kind = "ocr", Id = 1, Outcome = "matched" }));
                Assert.IsFalse(log.TryRecord(new PipelineDiagnosticRecord { Kind = "ocr", Id = 2, Outcome = "matched" }));
                Assert.IsTrue(log.TryRecord(new PipelineDiagnosticRecord { Kind = "ocr", Id = 3, Outcome = "stale-discarded" }));
                log.Dispose(); Assert.IsTrue(log.WaitForCompletion(5000));
                Assert.IsFalse(File.Exists(old)); Assert.IsTrue(File.Exists(current)); Assert.IsTrue(File.Exists(unrelated));
                var rows = Directory.GetFiles(dir).Where(path => path != current && path != unrelated).SelectMany(File.ReadAllLines).ToArray();
                Assert.AreEqual(2, rows.Length);
                Assert.AreEqual(3L, JsonConvert.DeserializeObject<PipelineDiagnosticRecord>(rows[1]).Id);
                lock (errors)
                {
                    // Dispose has a short UI-thread wait budget. The worker can still finish
                    // successfully after reporting that its shutdown flush is pending.
                    var failures = errors.Where(message => message != "Performance diagnostic shutdown flush is still pending.").ToArray();
                    Assert.AreEqual(0, failures.Length, string.Join(Environment.NewLine, failures));
                }
            }
            finally { Directory.Delete(dir, true); }
        }

        [TestMethod]
        public void Retention_Recognizes72Hours_AndNeverDeletesUnknownNames()
        {
            DateTime now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
            Assert.IsTrue(PipelineDiagnosticLog.IsExpiredOwnedFile("performance-2026112911-123-abcd1234.jsonl", now));
            Assert.IsFalse(PipelineDiagnosticLog.IsExpiredOwnedFile("performance-2026112912-123-abcd1234.jsonl", now));
            Assert.IsFalse(PipelineDiagnosticLog.IsExpiredOwnedFile("performance-2026112912-123-abcd1234.jsonl", now.AddMinutes(59)));
            Assert.IsTrue(PipelineDiagnosticLog.IsExpiredOwnedFile("performance-2026112912-123-abcd1234.jsonl", now.AddHours(1)));
            Assert.IsFalse(PipelineDiagnosticLog.IsExpiredOwnedFile("performance-not-my-file.jsonl", now));
            Assert.IsFalse(PipelineDiagnosticLog.IsExpiredOwnedFile("app.log", now));
        }

        [TestMethod]
        [TestCategory("Benchmark")]
        public void BenchmarkAutomaticDiagnosticProducer()
        {
            string dir = Path.Combine(Path.GetTempPath(), "gi-diagnostic-bench-" + Guid.NewGuid().ToString("N"));
            DateTime now = DateTime.UtcNow;
            const int count = 100000;
            var errors = new List<string>();
            var baseline = new List<double>(); var logged = new List<double>();
            var log = new PipelineDiagnosticLog(dir, error => { lock (errors) errors.Add(error); }, () => now);
            try
            {
                for (int round = 0; round < 7; round++)
                {
                    var buffer = new PipelineDiagnostics();
                    var clock = Stopwatch.StartNew();
                    for (int i = 0; i < count; i++) buffer.Record(new PipelineDiagnosticRecord { Kind = "ocr", Outcome = "matched", Id = i, OcrMs = 100 });
                    baseline.Add(clock.Elapsed.TotalMilliseconds);
                    buffer.Observer = record => log.TryRecord(record);
                    clock.Restart();
                    for (int i = 0; i < count; i++) buffer.Record(new PipelineDiagnosticRecord { Kind = "ocr", Outcome = "matched", Id = i, OcrMs = 100 });
                    logged.Add(clock.Elapsed.TotalMilliseconds);
                }
                double plain = baseline.OrderBy(x => x).ElementAt(3), measured = logged.OrderBy(x => x).ElementAt(3);
                var report = new { CallsPerRound = count, Rounds = 7, BaselineMedianMs = plain, LoggedMedianMs = measured,
                    LoggedMicrosecondsPerRecord = measured * 1000 / count, IncrementalMicrosecondsPerRecord = (measured - plain) * 1000 / count,
                    Scope = "Producer/ring/throttle overhead; serialization and disk IO are on a background thread. Not a real-game latency benchmark." };
                string output = Environment.GetEnvironmentVariable("GI_DIAGNOSTIC_BENCHMARK_REPORT");
                if (string.IsNullOrWhiteSpace(output)) throw new InvalidOperationException("Set GI_DIAGNOSTIC_BENCHMARK_REPORT.");
                File.WriteAllText(output, JsonConvert.SerializeObject(report, Formatting.Indented));
            }
            finally { log.Dispose(); log.WaitForCompletion(5000); if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }

        [TestMethod]
        public void FileSystemFailure_IsReportedOffTheProducerThread()
        {
            string path = Path.Combine(Path.GetTempPath(), "gi-diagnostic-error-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(path, "not a directory");
            int producerThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
            int errorThread = producerThread;
            using (var signal = new System.Threading.ManualResetEventSlim())
            {
                var log = new PipelineDiagnosticLog(path, error => { errorThread = System.Threading.Thread.CurrentThread.ManagedThreadId; signal.Set(); });
                try
                {
                    log.TryRecord(new PipelineDiagnosticRecord { Kind = "ocr", Outcome = "matched" });
                    Assert.IsTrue(signal.Wait(5000), "Filesystem errors must be observable.");
                    Assert.AreNotEqual(producerThread, errorThread);
                }
                finally { log.Dispose(); log.WaitForCompletion(5000); File.Delete(path); }
            }
        }
    }
}
