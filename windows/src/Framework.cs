using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;

namespace NutsAndBolts
{
    internal enum TestStatus { Pending, Running, Pass, Info, Warn, Fail, Skipped, Error, Cancelled }
    internal enum LogKind { Normal, Dim, Info, Good, Warn, Bad, Head }

    internal interface ILogSink { void Log(string text, LogKind kind); }

    internal sealed class TestResult
    {
        public string TestId = "", TestName = "", Category = "", Target = "", Summary = "", What = "", Recommendation = "";
        public TestStatus Status = TestStatus.Pending;
        public List<string> Details = new List<string>();
        public DateTime Started = DateTime.Now;
        public TimeSpan Duration;

        public TestResult() { }
        public TestResult(TestStatus s, string summary) { Status = s; Summary = summary; }
        public TestResult D(string fmt, params object[] a)
        {
            Details.Add(a == null || a.Length == 0 ? fmt : string.Format(CultureInfo.InvariantCulture, fmt, a));
            return this;
        }
        public TestResult Rec(string r) { Recommendation = r; return this; }
    }

    internal sealed class TestOptions
    {
        public int CpuSeconds = 20;
        public int SustainSeconds = 60;
        public int MemPercent = 50;
        public int MemPasses = 1;
        public int BitFadeSeconds = 30;
        public int BenchMB = 512;
        public int SurfaceSamples = 2000;
        public int WriteTestMB = 512;
        public int RandomSeconds = 10;
    }

    internal sealed class TestContext
    {
        public CancellationToken Token;
        public ILogSink Sink;
        public DiskInfo Disk;
        public VolumeInfo Volume;
        public TestOptions Opt;
        private double progress;
        public double ProgressValue { get { return Volatile.Read(ref progress); } }
        public string SubStatus = "";

        public void Log(string fmt, params object[] a) { Emit(LogKind.Normal, fmt, a); }
        public void LogDim(string fmt, params object[] a) { Emit(LogKind.Dim, fmt, a); }
        public void LogGood(string fmt, params object[] a) { Emit(LogKind.Good, fmt, a); }
        public void LogWarn(string fmt, params object[] a) { Emit(LogKind.Warn, fmt, a); }
        public void LogBad(string fmt, params object[] a) { Emit(LogKind.Bad, fmt, a); }
        private void Emit(LogKind k, string fmt, object[] a)
        {
            if (Sink == null) return;
            Sink.Log(a == null || a.Length == 0 ? fmt : string.Format(CultureInfo.InvariantCulture, fmt, a), k);
        }
        public void Progress(double p)
        {
            if (p < 0) p = 0; if (p > 1) p = 1;
            Volatile.Write(ref progress, p);
        }
        public bool Cancelled { get { return Token.IsCancellationRequested; } }
        public void Check() { Token.ThrowIfCancellationRequested(); }
        public void Sleep(int ms)
        {
            if (Token.WaitHandle.WaitOne(ms)) Token.ThrowIfCancellationRequested();
        }
    }

    internal sealed class TestDef
    {
        public string Id, Category, Name, Estimate, What, Safety, Reading;
        public bool PerDisk, DefaultOn = true;
        public Func<TestContext, TestResult> Run;
        public Func<DiskInfo, string> NotApplicable; // returns reason string if test does not apply
    }

    internal sealed class JobItem
    {
        public TestDef Test;
        public DiskInfo Disk;
        public VolumeInfo Volume;
        public string Label { get { return Disk != null ? Test.Name + "  [Disk " + Disk.Number + "]" : Volume != null ? Test.Name + "  [" + Volume.FirstLetter + "]" : Test.Name; } }
    }

    /// <summary>All results recorded during this session (feeds the report).</summary>
    internal static class Session
    {
        public static readonly List<TestResult> Results = new List<TestResult>();
        public static readonly DateTime Started = DateTime.Now;
        public static void Add(TestResult r) { lock (Results) Results.Add(r); }
        public static List<TestResult> Snapshot() { lock (Results) return Results.ToList(); }
        public static void Clear() { lock (Results) Results.Clear(); }
    }

    /// <summary>Only one hardware job may run at a time.</summary>
    internal static class Jobs
    {
        private static int busy;
        public static string Current = "";
        public static bool TryAcquire(string name)
        {
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return false;
            Current = name; return true;
        }
        public static void Release() { Current = ""; Interlocked.Exchange(ref busy, 0); }
        public static bool Busy { get { return Volatile.Read(ref busy) != 0; } }
    }

    internal static class Proc
    {
        /// <summary>Runs a console program, streaming its output to the log. Returns exit code (-1 if it failed to start).</summary>
        public static int Run(string file, string args, string stdin, ILogSink log, CancellationToken tok, StringBuilder capture)
        {
            var psi = new ProcessStartInfo(file, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.RedirectStandardInput = stdin != null;
            Encoding enc;
            try { enc = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); } catch { enc = Encoding.Default; }
            psi.StandardOutputEncoding = enc;
            psi.StandardErrorEncoding = enc;
            Process p;
            try { p = Process.Start(psi); }
            catch (Exception ex) { if (log != null) log.Log("Could not start " + file + ": " + ex.Message, LogKind.Bad); return -1; }
            DataReceivedEventHandler h = (s, e) =>
            {
                if (e.Data == null) return;
                string line = e.Data.Replace("\r", "").Replace("\0", "").TrimEnd();
                if (line.Length == 0) return;
                if (capture != null) lock (capture) capture.AppendLine(line);
                if (log != null) log.Log(line, LogKind.Dim);
            };
            p.OutputDataReceived += h;
            p.ErrorDataReceived += h;
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            if (stdin != null) { try { p.StandardInput.Write(stdin); p.StandardInput.Close(); } catch { } }
            while (!p.WaitForExit(250))
            {
                if (tok.IsCancellationRequested)
                {
                    try { p.Kill(); } catch { }
                    if (log != null) log.Log("Stopped by user.", LogKind.Warn);
                    return -2;
                }
            }
            p.WaitForExit();
            return p.ExitCode;
        }

        public static string Capture(string file, string args)
        {
            var sb = new StringBuilder();
            Run(file, args, null, null, CancellationToken.None, sb);
            return sb.ToString();
        }

        public static string Sys32(string exe)
        {
            string dir = Environment.GetFolderPath(Environment.SpecialFolder.System);
            // A 64-bit process sees System32 directly; a 32-bit one must use Sysnative.
            if (!Environment.Is64BitProcess && Environment.Is64BitOperatingSystem)
                dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Sysnative");
            return System.IO.Path.Combine(dir, exe);
        }
    }

    internal sealed class EventHit
    {
        public DateTime Time; public int Id; public int Level; public string Provider = "", Message = "";
    }

    internal static class Events
    {
        public static List<EventHit> Query(string log, string[] providers, int days, int maxLevel, int max)
        {
            var hits = new List<EventHit>();
            string prov = string.Join(" or ", providers.Select(p => "@Name='" + p + "'").ToArray());
            long ms = (long)days * 24 * 3600 * 1000;
            string lvl = maxLevel > 0 ? " and (" + string.Join(" or ", Enumerable.Range(1, maxLevel).Select(l => "Level=" + l).ToArray()) + ")" : "";
            string xp = "*[System[Provider[" + prov + "]" + lvl + " and TimeCreated[timediff(@SystemTime) <= " + ms + "]]]";
            try
            {
                var q = new EventLogQuery(log, PathType.LogName, xp);
                q.ReverseDirection = true;
                using (var r = new EventLogReader(q))
                {
                    EventRecord e;
                    while ((e = r.ReadEvent()) != null && hits.Count < max)
                    {
                        using (e)
                        {
                            var h = new EventHit();
                            h.Time = e.TimeCreated ?? DateTime.MinValue;
                            h.Id = e.Id;
                            h.Level = e.Level ?? 4;
                            h.Provider = e.ProviderName ?? "";
                            string msg = null;
                            try { msg = e.FormatDescription(); } catch { }
                            if (string.IsNullOrEmpty(msg))
                            {
                                try { msg = string.Join(" | ", e.Properties.Select(p => Convert.ToString(p.Value)).ToArray()); } catch { msg = ""; }
                            }
                            h.Message = (msg ?? "").Replace("\r", " ").Replace("\n", " ");
                            hits.Add(h);
                        }
                    }
                }
            }
            catch (EventLogNotFoundException) { }
            return hits;
        }

        public static string LevelName(int l)
        {
            switch (l) { case 1: return "CRITICAL"; case 2: return "ERROR"; case 3: return "WARNING"; default: return "INFO"; }
        }
    }

    /// <summary>Pins the calling thread to one logical processor.</summary>
    internal static class Cpu
    {
        public static void Pin(int core)
        {
            if (core < 0 || core >= 64 || IntPtr.Size != 8) return;
            Native.SetThreadAffinityMask(Native.GetCurrentThread(), new UIntPtr(1UL << core));
        }

        public static T[] OnAllCores<T>(TestContext ctx, Func<int, T> work)
        {
            int n = Environment.ProcessorCount;
            var res = new T[n];
            var threads = new Thread[n];
            Exception err = null;
            for (int i = 0; i < n; i++)
            {
                int core = i;
                threads[i] = new Thread(() =>
                {
                    try { Pin(core); res[core] = work(core); }
                    catch (Exception e) { err = e; }
                }, 4 * 1024 * 1024);
                threads[i].IsBackground = true;
                threads[i].Priority = ThreadPriority.BelowNormal;
                threads[i].Start();
            }
            foreach (var t in threads) t.Join();
            ctx.Check();
            if (err != null) throw new Exception("A worker thread failed: " + err.Message, err);
            return res;
        }
    }
}
