using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace NutsAndBolts
{
    internal unsafe static class StorageTests
    {
        public static List<TestDef> Build()
        {
            var l = new List<TestDef>();
            l.Add(D("sto.id", "Drive Identification & Health Status", "~1 s",
                "Queries the drive directly for model, serial number, firmware revision, interface (SATA, NVMe, USB...), whether it is mechanical or solid-state, sector sizes, TRIM support, its partitions/volumes, and the health verdict Windows' storage stack maintains for it.",
                "Read-only.",
                "Use this to confirm the drive is what you think it is and is connected at the right interface. A Windows health status of Warning or Unhealthy means the drive itself is reporting a problem.",
                Identify, null));
            l.Add(D("sto.smart", "S.M.A.R.T. Health Analysis (SATA/ATA)", "~1 s",
                "Reads the drive's built-in Self-Monitoring, Analysis and Reporting Technology table: dozens of counters the drive firmware keeps about itself (reallocated sectors, pending sectors, uncorrectable errors, CRC/cable errors, power-on hours, temperature, SSD wear) and compares each against the manufacturer's failure threshold. Also asks the drive for its overall pass/fail verdict.",
                "Read-only. SMART data is read from the drive's controller; nothing on the disk is touched.",
                "Reallocated (5), Pending (197) and Uncorrectable (198) sectors are the key failure predictors on mechanical drives - any non-zero value deserves attention and rising values mean the drive is dying. CRC errors (199) usually mean a bad SATA cable, not a bad drive. Any attribute at or below its threshold = FAIL.",
                SmartTest, d => d.IsNvme ? "NVMe drives use the NVMe health log instead (see next test)." : null));
            l.Add(D("sto.nvme", "NVMe Health Log Analysis", "~1 s",
                "Reads the NVMe 'SMART / Health Information' log page that every NVMe SSD maintains: critical-warning flags, composite temperature, spare capacity remaining, percentage of rated life used, data written/read, power-on hours, unsafe shutdowns and media/data-integrity errors.",
                "Read-only.",
                "Percentage Used is the drive's own estimate of wear (100% = rated endurance reached; drives often keep working past it). Available Spare below its threshold or any Critical Warning bit = FAIL. Media errors mean the drive has failed to return data at least once.",
                NvmeTest, d => d.IsNvme ? null : "Only applies to NVMe drives."));
            l.Add(D("sto.seq", "Sequential Read Benchmark", "~10-30 s",
                "Reads large contiguous blocks straight from the physical disk (bypassing the file system and Windows' cache) at the start, middle and end of the drive and reports the transfer speed of each zone.",
                "Read-only - no data is written.",
                "Mechanical drives are fastest at the start (outer edge of the platter) and roughly half as fast at the end; that is normal. SSDs should be flat. Speeds far below the drive's class (HDD < 40 MB/s, SATA SSD < 150 MB/s, NVMe < 500 MB/s) can mean a degraded link (wrong port, bad cable, USB 2.0) or a failing drive.",
                SeqRead, null));
            l.Add(D("sto.rand", "Random Access / Seek Time Test (4K)", "Random time",
                "Reads thousands of small 4 KB blocks from random locations across the whole disk and measures how long each one takes (IOPS, average, 99th percentile and worst-case latency). For a mechanical drive this is a seek-time test that works the head actuator across the platters.",
                "Read-only.",
                "Typical average latency: HDD 8-20 ms, SATA SSD 0.1-0.3 ms, NVMe 0.05-0.15 ms. Occasional reads taking more than a second suggest the drive is retrying weak sectors internally.",
                RandomRead, null));
            l.Add(D("sto.surface", "Surface Sample Scan", "~20-60 s",
                "Reads evenly spaced sample blocks across the entire surface of the disk (number set by 'Surface samples') and times each one to find unreadable or abnormally slow regions. For a complete, every-sector scan with repair options use the Platter Doctor tool.",
                "Read-only.",
                "Any unreadable block is a FAIL - those sectors are bad. Slow blocks mean the drive needed many internal retries to read them (weak sectors) - back up your data and run Platter Doctor.",
                SurfaceSample, null));
            l.Add(D("sto.write", "Write / Read-Back Verify (free space only)", "~10-60 s",
                "Creates a temporary file in the volume's free space, fills it with a known pseudo-random pattern using write-through (forcing data all the way to the drive), reads it back and checks every byte, then deletes it. Measures write speed too.",
                "Safe: only free space is used and the temporary file is automatically deleted - existing files are never touched. Needs a drive letter with free space.",
                "Any mismatch means the drive (or its cable/controller/RAM path) is silently corrupting data - a serious fault. Very slow writes on an SSD can mean it is nearly full or its cache is exhausted.",
                WriteVerify, d => d.Volumes.Any(v => v.Letters.Length > 0 && v.FreeBytes > (64UL << 20)) ? null : "No volume with a drive letter and free space on this disk."));
            l.Add(D("sto.chkdsk", "File System Integrity Scan (CHKDSK read-only)", "~1-10 min",
                "Runs Windows CHKDSK in read-only mode on each volume of the disk. It inspects the file system's internal structures (master file table, directories, security descriptors, free-space bitmap) for inconsistencies.",
                "Read-only: without the /F switch CHKDSK reports problems but changes nothing.",
                "Errors here are logical (file system) damage, not necessarily hardware damage. They can be repaired with Repair Toolbox > CHKDSK Repair. Note: scanning a volume that is in use can occasionally report transient false errors.",
                Chkdsk, d => d.Volumes.Any(v => v.Letters.Length > 0 && (v.FileSystem == "NTFS" || v.FileSystem.StartsWith("FAT") || v.FileSystem == "exFAT")) ? null : "No NTFS/FAT/exFAT volume with a drive letter."));
            l.Add(D("sto.dirty", "Volume Dirty-Bit Check", "~1 s",
                "Asks Windows whether each volume's 'dirty bit' is set. Windows sets it when a volume was not cleanly unmounted or when the file system detected corruption, and it forces a disk check at next boot.",
                "Read-only.",
                "A dirty volume should be repaired with Repair Toolbox > CHKDSK Repair.",
                Dirty, d => d.Volumes.Any(v => v.Letters.Length > 0) ? null : "No volume with a drive letter."));
            l.Add(D("sto.trim", "TRIM / SSD Optimization Status", "~1 s",
                "Checks that the drive advertises TRIM support and that Windows is actually sending TRIM commands. TRIM tells an SSD which blocks are free so it can erase them in the background, keeping write speed high and reducing wear.",
                "Read-only.",
                "If TRIM is disabled in Windows, use Repair Toolbox > Enable TRIM. If the drive does not support TRIM (often behind old USB adapters or RAID), performance may degrade over time.",
                Trim, d => d.IsFlash ? null : "Only applies to solid-state/flash drives."));
            l.Add(D("sto.events", "Disk Error Event Log Review", "~2 s",
                "Searches the last 30 days of the Windows System log for storage errors tied to this disk: bad-block reports, controller errors, paging I/O errors, I/O retries, surprise removals, and NTFS corruption warnings for its volumes.",
                "Read-only.",
                "'Bad block' (disk event 7) or 'paging error' (51) entries mean Windows could not read the disk. Event 153 (I/O retried) and 129 (reset) often point to cable, port or power problems. NTFS 55/98 means file system damage.",
                EventsTest, null));
            return l;
        }

        static TestDef D(string id, string name, string est, string what, string safety, string reading, Func<TestContext, TestResult> run, Func<DiskInfo, string> na)
        {
            return new TestDef { Id = id, Category = "Storage", Name = name, Estimate = est, What = what, Safety = safety, Reading = reading, Run = run, PerDisk = true, NotApplicable = na };
        }

        // ------------------------------------------------------------ tests

        static TestResult Identify(TestContext ctx)
        {
            var d = ctx.Disk;
            var r = new TestResult(TestStatus.Pass, "");
            r.D("Model:           {0}", d.Model);
            r.D("Serial number:   {0}", d.Serial);
            r.D("Firmware:        {0}", d.Firmware);
            r.D("Interface:       {0}{1}", d.BusName, d.Removable ? " (removable media)" : "");
            r.D("Drive type:      {0}{1}", d.KindName, d.Rpm > 0 && d.Rpm != uint.MaxValue ? " @ " + d.Rpm + " RPM" : "");
            r.D("Capacity:        {0} ({1:N0} bytes)", Fmt.Bytes(d.Size, false), d.Size);
            r.D("Sector size:     {0} B logical / {1} B physical{2}", d.LogicalSector, d.PhysicalSector, d.LogicalSector == 512 && d.PhysicalSector == 4096 ? " (512e Advanced Format)" : d.LogicalSector == 4096 ? " (4Kn native)" : "");
            r.D("TRIM supported:  {0}", d.Trim == 1 ? "yes" : d.Trim == 0 ? "no" : "unknown");
            r.D("Windows health:  {0}", d.WmiHealth);
            r.D("System disk:     {0}", d.IsSystem ? "YES - " + d.SystemReason : "no");
            foreach (var v in d.Volumes)
                r.D("  Volume {0,-22} {1,10} total, {2,10} free  at offset {3}", v.Display, Fmt.Bytes(v.TotalBytes, false), Fmt.Bytes(v.FreeBytes, false), Fmt.Bytes(v.Offset, true));
            if (d.Volumes.Count == 0) r.D("  (no mounted volumes)");
            r.Summary = string.Format("{0}, {1}, {2}, Windows health: {3}.", d.Model, d.KindName, Fmt.Bytes(d.Size, false), d.WmiHealth);
            if (d.WmiHealth == "Warning") { r.Status = TestStatus.Warn; r.Rec("Windows reports this drive's health as Warning. Back up its data and check SMART/NVMe results."); }
            if (d.WmiHealth == "Unhealthy") { r.Status = TestStatus.Fail; r.Rec("Windows reports this drive as UNHEALTHY. Back up its data immediately and plan to replace it."); }
            ctx.Progress(1);
            return r;
        }

        static TestResult SmartTest(TestContext ctx)
        {
            string err; bool? predict;
            var attrs = Smart.ReadAta(ctx.Disk.Number, out err, out predict);
            ctx.Progress(1);
            if (attrs == null) return new TestResult(TestStatus.Skipped, err);
            var r = new TestResult();
            r.D(" ID  Attribute                          Value Worst Thresh  Raw");
            foreach (var a in attrs)
                r.D("{0,3}  {1,-34} {2,5} {3,5} {4,6}  {5}{6}", a.Id, a.Name, a.Current, a.Worst, a.Threshold,
                    a.Id == 194 || a.Id == 190 ? (a.Raw & 0xFF) + " C" : a.Id == 9 ? (a.Raw & 0xFFFFFFFF).ToString() : a.Raw.ToString(), a.Failing ? "   <-- FAILING" : "");
            var problems = new List<string>();
            var warns = new List<string>();
            if (predict == true) problems.Add("The drive's own SMART self-assessment reports IMMINENT FAILURE");
            foreach (var a in attrs.Where(x => x.Failing)) problems.Add(string.Format("attribute {0} '{1}' is at/below its failure threshold", a.Id, a.Name));
            Action<int, string> chk = (id, what) => { long v = Smart.RawOf(attrs, id); if (v > 0 && v < 0xFFFFFFFFL) warns.Add(string.Format("{0}: {1}", what, v)); };
            chk(5, "Reallocated sectors");
            chk(197, "Pending (unstable) sectors");
            chk(198, "Offline uncorrectable sectors");
            chk(187, "Reported uncorrectable errors");
            chk(10, "Spin retries");
            chk(184, "End-to-end errors");
            long crc = Smart.RawOf(attrs, 199);
            long hours = Smart.RawOf(attrs, 9);
            long temp = Smart.RawOf(attrs, 194); if (temp < 0) temp = Smart.RawOf(attrs, 190);
            if (hours >= 0) r.Details.Insert(0, string.Format("Power-on time: {0:N0} hours (~{1:0.0} years)", hours & 0xFFFFFFFF, (hours & 0xFFFFFFFF) / 8766.0));
            if (temp >= 0) r.Details.Insert(0, string.Format("Temperature: {0} C", temp & 0xFF));
            r.Details.Insert(0, "Overall SMART self-assessment: " + (predict == null ? "not reported" : predict.Value ? "FAILING" : "PASSED"));
            if ((temp & 0xFF) > 60 && temp >= 0) warns.Add("temperature " + (temp & 0xFF) + " C is high");
            if (problems.Count > 0)
            {
                r.Status = TestStatus.Fail;
                r.Summary = string.Join("; ", problems.ToArray()) + ".";
                r.Rec("BACK UP THIS DRIVE NOW and replace it. Platter Doctor can help read weak sectors, but a drive failing SMART thresholds should not be trusted with data.");
            }
            else if (warns.Count > 0)
            {
                r.Status = TestStatus.Warn;
                r.Summary = "Warning signs: " + string.Join(", ", warns.ToArray()) + ".";
                r.Rec("Back up important data. Run Platter Doctor 'Sector Recovery' on mechanical drives to force pending sectors to be re-read or remapped, then re-check these counts. Rising counts mean the drive is degrading.");
            }
            else
            {
                r.Status = TestStatus.Pass;
                r.Summary = string.Format("SMART healthy: {0} attributes, none near threshold, no reallocated/pending sectors.", attrs.Count);
            }
            if (crc > 0 && crc < 0xFFFFFFFFL)
            {
                r.D("Note: {0} interface CRC errors recorded - usually a loose or poor-quality SATA cable.", crc);
                if (r.Status == TestStatus.Pass) { r.Status = TestStatus.Info; r.Rec("Replace or reseat the SATA data cable; CRC errors are transmission errors between drive and motherboard."); }
            }
            return r;
        }

        static TestResult NvmeTest(TestContext ctx)
        {
            string err;
            var n = Smart.ReadNvme(ctx.Disk.Number, out err);
            ctx.Progress(1);
            if (n == null) return new TestResult(TestStatus.Skipped, err);
            var r = new TestResult();
            var cw = new List<string>();
            if ((n.CriticalWarning & 1) != 0) cw.Add("spare capacity below threshold");
            if ((n.CriticalWarning & 2) != 0) cw.Add("temperature out of range");
            if ((n.CriticalWarning & 4) != 0) cw.Add("reliability degraded by media/internal errors");
            if ((n.CriticalWarning & 8) != 0) cw.Add("media placed in read-only mode");
            if ((n.CriticalWarning & 16) != 0) cw.Add("volatile memory backup failed");
            r.D("Critical warning:     0x{0:X2} {1}", n.CriticalWarning, cw.Count == 0 ? "(none)" : "(" + string.Join(", ", cw.ToArray()) + ")");
            r.D("Temperature:          {0} C", n.TempC);
            r.D("Available spare:      {0}% (threshold {1}%)", n.AvailSpare, n.SpareThreshold);
            r.D("Life used:            {0}%", n.PercentUsed);
            r.D("Data read:            {0}", Fmt.Bytes(n.DataUnitsRead * 512000.0, false));
            r.D("Data written:         {0}", Fmt.Bytes(n.DataUnitsWritten * 512000.0, false));
            r.D("Power-on hours:       {0:N0}", n.PowerOnHours);
            r.D("Power cycles:         {0:N0}", n.PowerCycles);
            r.D("Unsafe shutdowns:     {0:N0}", n.UnsafeShutdowns);
            r.D("Media/integrity errs: {0:N0}", n.MediaErrors);
            r.D("Error log entries:    {0:N0}", n.ErrorLogEntries);
            r.D("Time above warn temp: {0} min, above critical: {1} min", n.WarnTempMinutes, n.CritTempMinutes);
            if (n.CriticalWarning != 0 || (n.SpareThreshold > 0 && n.AvailSpare < n.SpareThreshold) || n.PercentUsed >= 100)
            {
                r.Status = TestStatus.Fail;
                r.Summary = "NVMe drive reports a critical condition: " + (cw.Count > 0 ? string.Join(", ", cw.ToArray()) : "life/spare exhausted") + ".";
                r.Rec("Back up the drive and replace it.");
            }
            else if (n.MediaErrors > 0 || n.PercentUsed >= 90 || n.TempC >= 70)
            {
                r.Status = TestStatus.Warn;
                r.Summary = string.Format("Usable but with warnings: {0} media errors, {1}% life used, {2} C.", n.MediaErrors, n.PercentUsed, n.TempC);
                r.Rec(n.TempC >= 70 ? "The SSD runs hot - add a heatsink or improve airflow." : "Keep backups current; the SSD is showing wear or has had read failures.");
            }
            else
            {
                r.Status = TestStatus.Pass;
                r.Summary = string.Format("Healthy: {0}% life used, {1}% spare, {2} C, no media errors.", n.PercentUsed, n.AvailSpare, n.TempC);
            }
            return r;
        }

        static long Align(long v, long a) { return v / a * a; }

        static TestResult SeqRead(TestContext ctx)
        {
            var d = ctx.Disk;
            const int B = 1 << 20;
            var r = new TestResult();
            using (var disk = new RawDisk(d.Number, false))
            using (var buf = new AlignedBuffer(B))
            {
                long per = Align(Math.Min((long)ctx.Opt.BenchMB * B / 3, disk.Size / 4), B);
                if (per < B) per = B;
                double[] fr = { 0.0, 0.5, 0.9 };
                string[] nm = { "start (outer)", "middle", "end (inner)" };
                var speeds = new List<double>();
                int errors = 0;
                for (int z = 0; z < 3; z++)
                {
                    long start = Align((long)(disk.Size * fr[z]), B);
                    if (start + per > disk.Size) start = Align(disk.Size - per, B);
                    long readBytes = 0;
                    var sw = Stopwatch.StartNew();
                    while (readBytes < per && sw.Elapsed.TotalSeconds < 10)
                    {
                        ctx.Check();
                        int e;
                        int got = disk.Read(start + readBytes, buf.Ptr, B, out e);
                        if (got <= 0) { errors++; ctx.LogWarn("Read error at offset {0}: {1}", start + readBytes, Native.ErrText(e)); readBytes += B; continue; }
                        readBytes += got;
                        ctx.Progress((z + (double)readBytes / per) / 3);
                    }
                    double mbs = readBytes / 1e6 / sw.Elapsed.TotalSeconds;
                    speeds.Add(mbs);
                    ctx.Log("Zone {0,-14}: {1,8:0.0} MB/s", nm[z], mbs);
                    r.D("Zone {0,-14} @ {1,9}: {2,8:0.0} MB/s", nm[z], Fmt.Bytes(start, false), mbs);
                }
                double avg = speeds.Average();
                double floor = d.IsMechanical ? 40 : d.IsNvme ? 500 : d.Kind == DriveKind.SataSSD ? 150 : 5;
                r.Summary = string.Format("Average {0:0} MB/s (outer {1:0} / middle {2:0} / inner {3:0}).", avg, speeds[0], speeds[1], speeds[2]);
                if (errors > 0) { r.Status = TestStatus.Fail; r.Summary = errors + " read error(s)! " + r.Summary; r.Rec("The drive failed to read data. Back it up and run Platter Doctor."); }
                else if (avg < floor) { r.Status = TestStatus.Warn; r.Rec(string.Format("Speed is below what a healthy {0} usually reaches (~{1}+ MB/s). Check the cable and port (USB 3 / SATA III / PCIe slot) and the drive's health.", d.KindName, floor)); }
                else r.Status = TestStatus.Pass;
            }
            return r;
        }

        static TestResult RandomRead(TestContext ctx)
        {
            var d = ctx.Disk;
            const int B = 4096;
            var lat = new List<double>();
            int errors = 0;
            using (var disk = new RawDisk(d.Number, false))
            using (var buf = new AlignedBuffer(B))
            {
                var rnd = new Random(Environment.TickCount);
                long blocks = disk.Size / B - 1;
                int secs = Math.Max(3, ctx.Opt.RandomSeconds);
                var total = Stopwatch.StartNew();
                var sw = new Stopwatch();
                while (total.Elapsed.TotalSeconds < secs)
                {
                    ctx.Check();
                    long off = (long)(rnd.NextDouble() * blocks) * B;
                    int e;
                    sw.Restart();
                    int got = disk.Read(off, buf.Ptr, B, out e);
                    double ms = sw.Elapsed.TotalMilliseconds;
                    if (got != B) { errors++; ctx.LogWarn("Read error at LBA {0}: {1}", off / d.LogicalSector, Native.ErrText(e)); }
                    else lat.Add(ms);
                    if (lat.Count % 64 == 0) ctx.Progress(total.Elapsed.TotalSeconds / secs);
                }
            }
            var r = new TestResult();
            if (lat.Count == 0) return new TestResult(TestStatus.Fail, "No random reads succeeded.");
            lat.Sort();
            double avg = lat.Average(), p99 = lat[(int)(lat.Count * 0.99)], max = lat[lat.Count - 1];
            double iops = lat.Count / (lat.Sum() / 1000.0);
            r.D("Reads completed: {0:N0}", lat.Count);
            r.D("IOPS (queue depth 1): {0:N0}", iops);
            r.D("Average latency: {0:0.000} ms", avg);
            r.D("Median latency:  {0:0.000} ms", lat[lat.Count / 2]);
            r.D("99th percentile: {0:0.000} ms", p99);
            r.D("Worst read:      {0:0.0} ms", max);
            r.D("Read errors:     {0}", errors);
            r.Summary = string.Format("{0:N0} IOPS, avg {1:0.00} ms, worst {2:0} ms.", iops, avg, max);
            if (errors > 0) { r.Status = TestStatus.Fail; r.Rec("Random reads hit unreadable sectors. Back up and run Platter Doctor."); }
            else if (max > 1500 || (d.IsMechanical && avg > 30) || (d.IsFlash && avg > 5))
            {
                r.Status = TestStatus.Warn;
                r.Rec("Some reads were very slow, a sign of internal retries on weak sectors or a struggling controller. Back up data and run a full Platter Doctor scan.");
            }
            else r.Status = TestStatus.Pass;
            return r;
        }

        static TestResult SurfaceSample(TestContext ctx)
        {
            var d = ctx.Disk;
            const int B = 64 * 1024;
            int n = Math.Max(100, ctx.Opt.SurfaceSamples);
            double slowMs = d.IsMechanical ? 400 : 100;
            int slow = 0;
            var bad = new List<long>();
            var slowList = new List<string>();
            double worst = 0;
            using (var disk = new RawDisk(d.Number, false))
            using (var buf = new AlignedBuffer(B))
            {
                var rnd = new Random(7);
                long span = disk.Size - B;
                var sw = new Stopwatch();
                for (int i = 0; i < n; i++)
                {
                    ctx.Check();
                    long off = Align((long)((i + rnd.NextDouble()) / n * span), 4096);
                    if (off > span) off = Align(span, 4096);
                    int e;
                    sw.Restart();
                    int got = disk.Read(off, buf.Ptr, B, out e);
                    double ms = sw.Elapsed.TotalMilliseconds;
                    worst = Math.Max(worst, ms);
                    if (got != B)
                    {
                        // pin down exactly which sectors failed
                        int ss = disk.SectorSize;
                        for (long s = off; s < off + B; s += ss)
                        {
                            int e2;
                            if (disk.Read(s, buf.Ptr, ss, out e2) != ss) bad.Add(s / ss);
                        }
                        ctx.LogBad("Unreadable block at {0} ({1})", Fmt.Bytes(off, false), Native.ErrText(e));
                    }
                    else if (ms > slowMs)
                    {
                        slow++;
                        if (slowList.Count < 25) slowList.Add(string.Format("  slow block at LBA {0:N0}: {1:0} ms", off / d.LogicalSector, ms));
                    }
                    if ((i & 15) == 0) ctx.Progress((double)i / n);
                }
            }
            var r = new TestResult();
            r.D("Samples: {0:N0} x 64 KB spread over {1}", n, Fmt.Bytes(d.Size, false));
            r.D("Slow threshold: {0} ms; slow samples: {1}; worst sample {2:0} ms", slowMs, slow, worst);
            r.D("Unreadable sectors found: {0}", bad.Count);
            foreach (var b in bad.Take(40)) r.D("  BAD sector LBA {0:N0}", b);
            r.Details.AddRange(slowList);
            if (bad.Count > 0)
            {
                r.Status = TestStatus.Fail;
                r.Summary = string.Format("{0} unreadable sector(s) found in the sample.", bad.Count);
                r.Rec("Bad sectors found. Back up all data immediately (Platter Doctor 'Sector Recovery' can retry the unreadable sectors), then consider replacing the drive.");
            }
            else if (slow > n / 200 + 1)
            {
                r.Status = TestStatus.Warn;
                r.Summary = string.Format("No bad sectors, but {0} slow region(s) found.", slow);
                r.Rec("Slow regions indicate weak sectors. On a mechanical drive, Platter Doctor 'Magnetic Refresh' can rewrite them.");
            }
            else { r.Status = TestStatus.Pass; r.Summary = string.Format("All {0:N0} sampled regions read cleanly (worst {1:0} ms).", n, worst); }
            return r;
        }

        static void FillPattern(IntPtr p, int bytes, ulong seed)
        {
            ulong* q = (ulong*)p;
            ulong x = seed | 1;
            for (int i = 0; i < bytes / 8; i++) { x ^= x << 13; x ^= x >> 7; x ^= x << 17; q[i] = x; }
        }

        static int CheckPattern(IntPtr p, int bytes, ulong seed)
        {
            ulong* q = (ulong*)p;
            ulong x = seed | 1;
            int bad = 0;
            for (int i = 0; i < bytes / 8; i++) { x ^= x << 13; x ^= x >> 7; x ^= x << 17; if (q[i] != x) bad++; }
            return bad;
        }

        static TestResult WriteVerify(TestContext ctx)
        {
            var d = ctx.Disk;
            var v = d.Volumes.Where(x => x.Letters.Length > 0).OrderByDescending(x => x.FreeBytes).First();
            const int B = 4 << 20;
            long size = Math.Min((long)ctx.Opt.WriteTestMB << 20, (long)(v.FreeBytes / 2));
            size = Align(size, B);
            if (size < B) return new TestResult(TestStatus.Skipped, "Not enough free space on " + v.Letters);
            string path = v.FirstLetter + "\\NutsBolts_verify_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            ctx.Log("Using temporary file {0} ({1})", path, Fmt.Bytes(size, true));
            var r = new TestResult();
            long badWords = 0;
            double wSecs, rSecs;
            using (var h = Native.CreateFile(path, Native.GENERIC_READ | Native.GENERIC_WRITE, 0, IntPtr.Zero, Native.CREATE_NEW,
                Native.FILE_FLAG_NO_BUFFERING | Native.FILE_FLAG_WRITE_THROUGH | Native.FILE_FLAG_DELETE_ON_CLOSE, IntPtr.Zero))
            {
                if (h.IsInvalid) return new TestResult(TestStatus.Error, "Could not create test file: " + Native.LastErr());
                using (var buf = new AlignedBuffer(B))
                {
                    long np; int n;
                    var sw = Stopwatch.StartNew();
                    for (long off = 0; off < size; off += B)
                    {
                        ctx.Check();
                        FillPattern(buf.Ptr, B, 0xA5A5A5A5UL + (ulong)off);
                        if (!Native.WriteFile(h, buf.Ptr, B, out n, IntPtr.Zero) || n != B)
                            return new TestResult(TestStatus.Fail, "Write failed at " + Fmt.Bytes(off, true) + ": " + Native.LastErr()).Rec("The drive refused a write - check its health and free space.");
                        ctx.Progress(0.5 * (off + B) / size);
                    }
                    Native.FlushFileBuffers(h);
                    wSecs = sw.Elapsed.TotalSeconds;
                    Native.SetFilePointerEx(h, 0, out np, 0);
                    sw.Restart();
                    for (long off = 0; off < size; off += B)
                    {
                        ctx.Check();
                        if (!Native.ReadFile(h, buf.Ptr, B, out n, IntPtr.Zero) || n != B)
                            return new TestResult(TestStatus.Fail, "Read-back failed at " + Fmt.Bytes(off, true) + ": " + Native.LastErr()).Rec("Data just written could not be read back - the drive is failing.");
                        int bw = CheckPattern(buf.Ptr, B, 0xA5A5A5A5UL + (ulong)off);
                        if (bw > 0) { badWords += bw; ctx.LogBad("Mismatch in block at {0}: {1} corrupted 8-byte words", Fmt.Bytes(off, true), bw); }
                        ctx.Progress(0.5 + 0.5 * (off + B) / size);
                    }
                    rSecs = sw.Elapsed.TotalSeconds;
                }
            }
            r.D("Volume: {0}, test size {1}", v.Display, Fmt.Bytes(size, true));
            r.D("Write speed (write-through): {0:0.0} MB/s", size / 1e6 / wSecs);
            r.D("Read-back speed: {0:0.0} MB/s", size / 1e6 / rSecs);
            r.D("Corrupted 8-byte words: {0:N0}", badWords);
            r.D("Temporary file deleted automatically.");
            if (badWords > 0)
            {
                r.Status = TestStatus.Fail;
                r.Summary = string.Format("SILENT DATA CORRUPTION: {0:N0} words read back differently from what was written.", badWords);
                r.Rec("Data is being corrupted on its way to or from the drive. Test RAM (Memory Bench), replace the cable/enclosure, and if it persists replace the drive.");
            }
            else { r.Status = TestStatus.Pass; r.Summary = string.Format("{0} written and verified byte-for-byte. Write {1:0} MB/s, read {2:0} MB/s.", Fmt.Bytes(size, true), size / 1e6 / wSecs, size / 1e6 / rSecs); }
            return r;
        }

        static TestResult Chkdsk(TestContext ctx)
        {
            var vols = ctx.Disk.Volumes.Where(v => v.Letters.Length > 0 && (v.FileSystem == "NTFS" || v.FileSystem.StartsWith("FAT") || v.FileSystem == "exFAT")).ToList();
            var r = new TestResult(TestStatus.Pass, "");
            int bad = 0, i = 0;
            foreach (var v in vols)
            {
                ctx.Log("CHKDSK {0} (read-only)...", v.FirstLetter);
                var cap = new StringBuilder();
                int code = Proc.Run(Proc.Sys32("chkdsk.exe"), v.FirstLetter, null, ctx.Sink, ctx.Token, cap);
                ctx.Check();
                string o = cap.ToString();
                bool clean = code == 0 || o.IndexOf("found no problems", StringComparison.OrdinalIgnoreCase) >= 0;
                r.D("{0}: exit code {1} - {2}", v.Display, code, clean ? "no problems found" : "PROBLEMS FOUND");
                foreach (var line in o.Split('\n').Where(x => x.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0 || x.IndexOf("corrupt", StringComparison.OrdinalIgnoreCase) >= 0 || x.IndexOf("bad sectors", StringComparison.OrdinalIgnoreCase) >= 0).Take(10))
                    r.D("    " + line.Trim());
                if (!clean) bad++;
                i++; ctx.Progress((double)i / vols.Count);
            }
            if (bad > 0)
            {
                r.Status = TestStatus.Warn;
                r.Summary = string.Format("File system problems found on {0} of {1} volume(s).", bad, vols.Count);
                r.Rec("Run Repair Toolbox > CHKDSK Repair on the affected volume(s). Back up first if bad sectors were reported.");
            }
            else r.Summary = string.Format("{0} volume(s) checked; file systems are consistent.", vols.Count);
            return r;
        }

        static TestResult Dirty(TestContext ctx)
        {
            var r = new TestResult(TestStatus.Pass, "");
            int dirty = 0;
            foreach (var v in ctx.Disk.Volumes.Where(x => x.Letters.Length > 0))
            {
                string o = Proc.Capture(Proc.Sys32("fsutil.exe"), "dirty query " + v.FirstLetter);
                bool isDirty = o.IndexOf("NOT Dirty", StringComparison.OrdinalIgnoreCase) < 0 && o.IndexOf("Dirty", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isDirty) dirty++;
                r.D("{0}: {1}", v.Display, o.Trim().Length > 0 ? o.Trim() : "(no answer)");
            }
            ctx.Progress(1);
            if (dirty > 0) { r.Status = TestStatus.Warn; r.Summary = dirty + " volume(s) are marked dirty."; r.Rec("Run Repair Toolbox > CHKDSK Repair on the dirty volume(s)."); }
            else r.Summary = "All volumes are cleanly mounted.";
            return r;
        }

        static TestResult Trim(TestContext ctx)
        {
            string o = Proc.Capture(Proc.Sys32("fsutil.exe"), "behavior query DisableDeleteNotify");
            ctx.Progress(1);
            var r = new TestResult();
            r.D("Drive reports TRIM support: {0}", ctx.Disk.Trim == 1 ? "yes" : ctx.Disk.Trim == 0 ? "no" : "unknown");
            foreach (var line in o.Split('\n')) if (line.Trim().Length > 0) r.D("Windows: " + line.Trim());
            bool ntfsDisabled = o.Replace(" ", "").IndexOf("NTFSDisableDeleteNotify=1", StringComparison.OrdinalIgnoreCase) >= 0;
            if (ntfsDisabled) { r.Status = TestStatus.Warn; r.Summary = "Windows is NOT sending TRIM commands."; r.Rec("Use Repair Toolbox > Enable TRIM, then Optimize Drives."); }
            else if (ctx.Disk.Trim == -1) { r.Status = TestStatus.Info; r.Summary = "Windows sends TRIM, but this drive/adapter did not report whether it supports TRIM."; r.Rec("Common for memory-card readers and simple USB adapters; nothing to fix, but write speed on such media may drop over time."); }
            else if (ctx.Disk.Trim == 0) { r.Status = TestStatus.Warn; r.Summary = "The drive (or its adapter) does not support TRIM."; r.Rec("If this SSD is behind a USB adapter or RAID controller, connect it directly to SATA/NVMe for TRIM support."); }
            else { r.Status = TestStatus.Pass; r.Summary = "TRIM is supported and enabled."; }
            return r;
        }

        static TestResult EventsTest(TestContext ctx)
        {
            var d = ctx.Disk;
            var hits = Events.Query("System", new[] { "disk", "Disk", "Ntfs", "Microsoft-Windows-Ntfs", "storahci", "stornvme", "iaStorAC", "iaStorA", "iaStorAVC", "atapi", "volmgr", "partmgr", "UASPStor", "USBSTOR", "nvme" }, 30, 3, 2000);
            ctx.Progress(1);
            // Disk numbers are reused when USB devices reconnect, but the \Device\HarddiskN\DRm
            // path is unique to this connection, so match on it exactly when we can.
            string dev = Native.DiskDevicePath(d.Number);
            int k = dev.IndexOf("\\Harddisk", StringComparison.OrdinalIgnoreCase);
            string exact = k >= 0 ? dev.Substring(k + 1) : "";
            string tag = "Harddisk" + d.Number + "\\";
            var mine = new List<EventHit>();
            int controller = 0, other = 0;
            foreach (var h in hits)
            {
                bool isDiskProv = h.Provider.Equals("disk", StringComparison.OrdinalIgnoreCase) || h.Provider == "partmgr" || h.Provider == "volmgr";
                bool isNtfs = h.Provider.IndexOf("Ntfs", StringComparison.OrdinalIgnoreCase) >= 0;
                int at = h.Message.IndexOf(tag, StringComparison.OrdinalIgnoreCase);
                if (at >= 0)
                {
                    bool same = exact.Length == 0 || MatchesExact(h.Message, exact);
                    if (same) mine.Add(h); else other++;
                }
                else if (!isDiskProv && !isNtfs) controller++;
            }
            var r = new TestResult();
            r.D("Current device path: {0}", dev.Length > 0 ? dev : "(unknown)");
            r.D("Storage events (errors/warnings, 30 days) for this exact device: {0}", mine.Count);
            if (other > 0) r.D("Ignored {0} event(s) from a different device that previously used disk number {1}.", other, d.Number);
            r.D("Controller-level events not tied to a specific disk: {0}", controller);
            foreach (var g in mine.GroupBy(h => h.Provider + " " + h.Id).OrderByDescending(g => g.Count()))
                r.D("  {0,4} x  {1,-22} ID {2,-4} last {3:yyyy-MM-dd}: {4}", g.Count(), g.First().Provider, g.First().Id, g.Max(x => x.Time), Trunc(g.First().Message, 110));
            bool badBlock = mine.Any(h => h.Provider.Equals("disk", StringComparison.OrdinalIgnoreCase) && (h.Id == 7 || h.Id == 51));
            bool corrupt = mine.Any(h => h.Provider.IndexOf("Ntfs", StringComparison.OrdinalIgnoreCase) >= 0 && (h.Id == 55 || h.Id == 98 || h.Id == 137));
            if (badBlock)
            {
                r.Status = TestStatus.Fail;
                r.Summary = "Windows logged bad-block or paging errors for this disk.";
                r.Rec("The disk has failed to read data. Back up immediately and run Platter Doctor 'Sector Recovery' (mechanical drives).");
            }
            else if (corrupt || mine.Count > 0)
            {
                r.Status = TestStatus.Warn;
                r.Summary = string.Format("{0} storage warning/error event(s) linked to this disk.", mine.Count);
                r.Rec(corrupt ? "NTFS reported corruption: run Repair Toolbox > CHKDSK Repair." : "Check cables and power connectors; repeated retries/resets often indicate a connection problem.");
            }
            else { r.Status = TestStatus.Pass; r.Summary = "No storage errors logged for this disk in 30 days."; }
            return r;
        }

        static string Trunc(string s, int n) { return s.Length > n ? s.Substring(0, n) + "..." : s; }

        /// <summary>True if the message names exactly this device path (so DR2 does not match DR27).</summary>
        static bool MatchesExact(string msg, string exact)
        {
            int i = 0;
            while ((i = msg.IndexOf(exact, i, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                int end = i + exact.Length;
                if (end >= msg.Length || !char.IsDigit(msg[end])) return true;
                i = end;
            }
            return false;
        }
    }
}
