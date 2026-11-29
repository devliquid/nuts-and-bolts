using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace NutsAndBolts
{
    /// <summary>One shared block of RAM that every memory test works on.</summary>
    internal static class MemArena
    {
        public static IntPtr Ptr = IntPtr.Zero;
        public static long Bytes;

        public static void Ensure(TestContext ctx)
        {
            if (Ptr != IntPtr.Zero) return;
            var ms = new Native.MEMORYSTATUSEX();
            Native.GlobalMemoryStatusEx(ms);
            long avail = (long)ms.ullAvailPhys;
            long want = avail * Math.Max(5, Math.Min(90, ctx.Opt.MemPercent)) / 100;
            long reserve = 1L << 30; // always leave >= 1 GiB free for Windows
            if (avail - want < reserve) want = avail - reserve;
            if (IntPtr.Size == 4) want = Math.Min(want, 1L << 30);
            want = Math.Max(want, 64L << 20);
            want &= ~((1L << 20) - 1);
            while (want >= (64L << 20))
            {
                Native.SetProcessWorkingSetSize(Native.GetCurrentProcess(), new IntPtr(want + (64L << 20)), new IntPtr(want + (256L << 20)));
                Ptr = Native.VirtualAlloc(IntPtr.Zero, new UIntPtr((ulong)want), Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);
                if (Ptr != IntPtr.Zero) break;
                want = want * 3 / 4 & ~((1L << 20) - 1);
            }
            if (Ptr == IntPtr.Zero) throw new OutOfMemoryException("Could not reserve RAM for testing.");
            Bytes = want;
            bool locked = Native.VirtualLock(Ptr, new UIntPtr((ulong)want));
            ctx.Log("Reserved {0} of RAM for testing ({1} of {2} free){3}", Fmt.Bytes(want, true), ctx.Opt.MemPercent + "%", Fmt.Bytes(avail, true),
                locked ? ", locked into physical memory." : ".");
        }

        public static void Release()
        {
            if (Ptr != IntPtr.Zero)
            {
                Native.VirtualFree(Ptr, UIntPtr.Zero, Native.MEM_RELEASE);
                Ptr = IntPtr.Zero; Bytes = 0;
                Native.SetProcessWorkingSetSize(Native.GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
            }
        }
    }

    internal sealed class MemErrors
    {
        public long Count;
        public ulong BitsOr;
        public readonly List<string> Samples = new List<string>();
        public unsafe void Add(ulong* addr, ulong exp, ulong act)
        {
            Interlocked.Increment(ref Count);
            lock (Samples)
            {
                BitsOr |= exp ^ act;
                if (Samples.Count < 40)
                    Samples.Add(string.Format("addr 0x{0:X12}  expected {1:X16}  read {2:X16}  bad bits {3:X16}", (ulong)addr, exp, act, exp ^ act));
            }
        }
    }

    internal unsafe static class MemTests
    {
        public delegate ulong Pat(long index, ulong addr);

        public static List<TestDef> Build()
        {
            var l = new List<TestDef>();
            l.Add(new TestDef
            {
                Id = "mem.inv", Category = "Memory", Name = "Memory Module Inventory", Estimate = "~2 s",
                What = "Reads the SMBIOS tables to list every installed memory stick: slot, capacity, manufacturer, part number, rated speed and the speed it is actually configured to run at. Also counts free slots and the board's maximum supported capacity.",
                Safety = "Read-only.",
                Reading = "If 'configured' speed is lower than 'rated' speed, the XMP/EXPO profile is not enabled in BIOS (not a fault, but free performance). Mixed module sizes or speeds can cause instability. A single stick on a dual-channel board halves bandwidth.",
                Run = Inventory
            });
            Add(l, "mem.walk", "Data Bus Walking 1s / 0s", "~5-20 s",
                "Writes a single 1-bit that 'walks' through all 64 bit positions of every memory word (then a single 0-bit through a field of 1s), and reads each value back. Each pattern isolates one data line at a time.",
                "Detects stuck or shorted data lines - bits that are always 1, always 0, or tied to a neighbour.", WalkingBits);
            Add(l, "mem.addr", "Address Line Test (Own Address)", "~5-15 s",
                "Writes every memory word with its own address, then reads all of them back. A second pass writes the inverted address.",
                "If two addresses land on the same physical cell (a broken address line or decoder), one will overwrite the other and the test catches it immediately.", OwnAddress);
            Add(l, "mem.solid", "Solid Bits (all 0 / all 1)", "~5-15 s",
                "Fills the test area with all zeros, verifies, then all ones and verifies.",
                "Finds cells that cannot hold a 0 or a 1 at all - the most basic failure.", SolidBits);
            Add(l, "mem.checker", "Checkerboard Pattern", "~5-15 s",
                "Fills memory with alternating 1010... / 0101... patterns, verifies, then swaps them so every cell has held both values next to opposite neighbours.",
                "Catches 'coupling' faults, where charge leaks between adjacent cells.", Checkerboard);
            Add(l, "mem.march", "March C- Algorithm", "~20-60 s",
                "The industry-standard RAM test used by chip makers: six sweeps (write 0 up; read 0/write 1 up; read 1/write 0 up; read 0/write 1 down; read 1/write 0 down; read 0) run with two background patterns.",
                "Mathematically proven to catch every stuck-at, transition, address-decoder and most coupling faults. Errors here are a reliable sign of bad RAM.", MarchC);
            Add(l, "mem.random", "Random Pattern Test", "~10-20 s",
                "Fills memory with pseudo-random data from a known seed, then regenerates the same sequence to verify every word. Repeated with a second seed.",
                "Random data exercises bit combinations that fixed patterns miss, catching data-sensitive faults.", RandomPattern);
            Add(l, "mem.move", "Block Move Test", "~10-20 s",
                "Copies large blocks of patterned data from one half of the test area to the other and back using the CPU's fast block-copy path, then verifies the copies.",
                "Stresses the memory controller with long burst transfers; errors here often come from timing/voltage problems rather than bad cells.", BlockMove);
            Add(l, "mem.mod20", "Modulo-20 Pattern Test", "~30-90 s",
                "Writes a pattern into every 20th word and its inverse everywhere else, verifies, then shifts the starting offset through all 20 positions.",
                "Immune to cache and buffering effects; catches faults that only appear when neighbouring words are being rewritten.", Modulo20);
            Add(l, "mem.fade", "Bit Fade (Retention) Test", "Fade wait x2",
                "Fills memory with all 1s, waits (memory sits idle and must keep its charge), verifies; then repeats with all 0s.",
                "DRAM cells must be refreshed constantly. Weak cells that slowly lose their charge only fail after sitting idle - this test catches them.", BitFade);
            l.Add(new TestDef
            {
                Id = "mem.bw", Category = "Memory", Name = "Memory Bandwidth Benchmark", Estimate = "~10 s",
                What = "Measures how fast the memory system can read, write and copy data using all CPU cores.",
                Safety = "Safe - uses the same reserved test block.",
                Reading = "Typical figures: DDR4 dual-channel 25-45 GB/s read, DDR5 dual-channel 50-90 GB/s. Roughly half of that suggests single-channel operation.",
                Run = Bandwidth
            });
            l.Add(new TestDef
            {
                Id = "mem.mdsched", Category = "Memory", Name = "Windows Memory Diagnostic History", Estimate = "~2 s",
                What = "Looks up the results of any previous boot-time Windows Memory Diagnostic runs in the event log.",
                Safety = "Read-only.",
                Reading = "The boot-time test checks ALL RAM, including memory Windows is using right now, which an app running inside Windows cannot reach. Schedule one from the Repair Toolbox if it has never been run.",
                Run = MdSchedHistory
            });
            return l;
        }

        static void Add(List<TestDef> l, string id, string name, string est, string what, string reading, Func<TestContext, TestResult> run)
        {
            l.Add(new TestDef
            {
                Id = id, Category = "Memory", Name = name, Estimate = est, What = what + " The test runs on a block of free RAM reserved by Nuts & Bolts (size set by 'RAM to test') using every CPU core in parallel.",
                Safety = "Safe and non-destructive: only memory that Nuts & Bolts itself reserved is written, so no other program's data is touched. Windows keeps at least 1 GB free so the PC stays responsive.",
                Reading = reading + " Any error at all means data corruption is possible. Note: programs running inside Windows cannot reach memory Windows itself is using, so for a full-coverage test also schedule the boot-time Windows Memory Diagnostic.",
                Run = c => Wrap(c, run)
            });
        }

        static TestResult Wrap(TestContext ctx, Func<TestContext, TestResult> run)
        {
            MemArena.Ensure(ctx);
            var all = new List<TestResult>();
            int passes = Math.Max(1, ctx.Opt.MemPasses);
            TestResult last = null;
            long totalErr = 0;
            for (int p = 0; p < passes; p++)
            {
                if (passes > 1) ctx.Log("Pass {0} of {1}", p + 1, passes);
                last = run(ctx);
                totalErr += last.Status == TestStatus.Fail ? 1 : 0;
                all.Add(last);
            }
            if (passes > 1)
            {
                var worst = all.FirstOrDefault(r => r.Status == TestStatus.Fail) ?? last;
                worst.Details.Insert(0, string.Format("{0} passes run, {1} failed", passes, totalErr));
                return worst;
            }
            return last;
        }

        // ------------------------------------------------------------ core sweep engine

        static long done, total;

        static void Par(TestContext ctx, string label, int step, int steps, Action<IntPtr, long, long> body)
        {
            ctx.Check();
            long words = MemArena.Bytes / 8;
            int t = Math.Max(1, Environment.ProcessorCount);
            long per = (words / t) & ~511L;
            done = 0; total = words;
            ctx.SubStatus = label;
            var threads = new Thread[t];
            Exception err = null;
            for (int i = 0; i < t; i++)
            {
                long start = i * per;
                long count = i == t - 1 ? words - start : per;
                int core = i;
                threads[i] = new Thread(() =>
                {
                    try { Cpu.Pin(core); body(new IntPtr((byte*)MemArena.Ptr + start * 8), start, count); }
                    catch (Exception e) { err = e; }
                });
                threads[i].IsBackground = true;
                threads[i].Priority = ThreadPriority.BelowNormal;
                threads[i].Start();
            }
            foreach (var th in threads) th.Join();
            ctx.Check();
            if (err != null) throw new Exception("Memory worker failed: " + err.Message, err);
            ctx.Progress((step + 1.0) / steps);
        }

        static void Tick(TestContext ctx, long n, int step, int steps)
        {
            long d = Interlocked.Add(ref done, n);
            ctx.Progress((step + (double)d / total) / steps);
            ctx.Check();
        }

        const long Chunk = 1 << 20;

        static void Write(TestContext ctx, string label, int step, int steps, Pat f)
        {
            Par(ctx, label, step, steps, (p, start, count) =>
            {
                ulong* q = (ulong*)p;
                for (long i = 0; i < count; i++)
                {
                    q[i] = f(start + i, (ulong)(q + i));
                    if ((i & (Chunk - 1)) == Chunk - 1) Tick(ctx, Chunk, step, steps);
                }
            });
        }

        static void Verify(TestContext ctx, string label, int step, int steps, Pat f, MemErrors err)
        {
            Par(ctx, label, step, steps, (p, start, count) =>
            {
                ulong* q = (ulong*)p;
                for (long i = 0; i < count; i++)
                {
                    ulong v = q[i], e = f(start + i, (ulong)(q + i));
                    if (v != e) err.Add(q + i, e, v);
                    if ((i & (Chunk - 1)) == Chunk - 1) Tick(ctx, Chunk, step, steps);
                }
            });
        }

        static TestResult Finish(TestContext ctx, MemErrors err, string passMsg)
        {
            var r = new TestResult();
            r.D("Tested: {0} ({1:N0} 64-bit words)", Fmt.Bytes(MemArena.Bytes, true), MemArena.Bytes / 8);
            if (err.Count == 0)
            {
                r.Status = TestStatus.Pass;
                r.Summary = passMsg + " No errors in " + Fmt.Bytes(MemArena.Bytes, true) + ".";
            }
            else
            {
                r.Status = TestStatus.Fail;
                var bits = Enumerable.Range(0, 64).Where(b => ((err.BitsOr >> b) & 1) != 0).Select(b => b.ToString()).ToArray();
                r.Summary = string.Format("{0:N0} memory errors detected!", err.Count);
                r.D("Failing bit positions: {0}", string.Join(", ", bits));
                foreach (var s in err.Samples) r.D("  " + s);
                r.Rec("Memory errors mean data corruption. Reset memory to default speed (disable XMP/EXPO), then test one stick at a time in the same slot to find the bad module. Reseat modules and clean the contacts. If one stick fails consistently, replace it.");
                ctx.LogBad("{0:N0} errors found.", err.Count);
            }
            return r;
        }

        // ------------------------------------------------------------ tests

        static TestResult Inventory(TestContext ctx)
        {
            var r = new TestResult(TestStatus.Info, "");
            int sticks = 0; long totalCap = 0;
            var speeds = new HashSet<long>(); var caps = new HashSet<long>();
            bool underclocked = false;
            foreach (var o in Wmi.Query(@"root\cimv2", "SELECT * FROM Win32_PhysicalMemory"))
            {
                sticks++;
                long cap = Wmi.Num(o, "Capacity"); totalCap += cap; caps.Add(cap);
                long sp = Wmi.Num(o, "Speed"), cfg = Wmi.Num(o, "ConfiguredClockSpeed");
                speeds.Add(cfg > 0 ? cfg : sp);
                if (sp > 0 && cfg > 0 && cfg < sp * 0.9) underclocked = true;
                long type = Wmi.Num(o, "SMBIOSMemoryType");
                string t = type == 26 ? "DDR4" : type == 34 ? "DDR5" : type == 24 ? "DDR3" : type == 30 ? "LPDDR4" : type == 35 ? "LPDDR5" : "type " + type;
                r.D("{0,-14} {1,9}  {2}  {3}  rated {4} MT/s, running {5} MT/s  [{6}]", Wmi.Str(o, "DeviceLocator"), Fmt.Bytes(cap, true), t,
                    (Wmi.Str(o, "Manufacturer") + " " + Wmi.Str(o, "PartNumber")).Trim(), sp, cfg, Wmi.Str(o, "BankLabel"));
            }
            long slots = 0; long maxCap = 0;
            foreach (var o in Wmi.Query(@"root\cimv2", "SELECT MemoryDevices, MaxCapacityEx FROM Win32_PhysicalMemoryArray"))
            { slots += Wmi.Num(o, "MemoryDevices"); maxCap = Math.Max(maxCap, Wmi.Num(o, "MaxCapacityEx") * 1024); }
            var ms = new Native.MEMORYSTATUSEX(); Native.GlobalMemoryStatusEx(ms);
            r.D("Modules: {0} installed in {1} slots; board maximum {2}", sticks, slots, maxCap > 0 ? Fmt.Bytes(maxCap, true) : "unknown");
            r.D("Usable by Windows: {0}, currently free {1} ({2}% in use)", Fmt.Bytes(ms.ullTotalPhys, true), Fmt.Bytes(ms.ullAvailPhys, true), ms.dwMemoryLoad);
            r.Summary = string.Format("{0} module(s), {1} total.", sticks, Fmt.Bytes(totalCap, true));
            var recs = new List<string>();
            if (underclocked) recs.Add("RAM runs below its rated speed - enable the XMP/EXPO profile in BIOS if you want full performance (only after the tests pass at default speed).");
            if (speeds.Count > 1) recs.Add("Modules are running at different speeds - mixed kits can be unstable.");
            if (caps.Count > 1) recs.Add("Modules of different capacities are installed; this can disable dual-channel mode on some boards.");
            if (sticks == 1 && slots >= 2) recs.Add("Only one module is installed - a second matching module would enable dual-channel (roughly double bandwidth).");
            if (recs.Count > 0) { r.Rec(string.Join(" ", recs.ToArray())); foreach (var x in recs) r.D("Note: " + x); }
            ctx.Progress(1);
            return r;
        }

        static TestResult WalkingBits(TestContext ctx)
        {
            var err = new MemErrors();
            Pat ones = (i, a) => 1UL << (int)(i & 63);
            Pat zeros = (i, a) => ~(1UL << (int)(i & 63));
            Pat ones2 = (i, a) => 0x8000000000000000UL >> (int)(i & 63);
            Write(ctx, "walking 1s write", 0, 6, ones); Verify(ctx, "walking 1s verify", 1, 6, ones, err);
            Write(ctx, "walking 0s write", 2, 6, zeros); Verify(ctx, "walking 0s verify", 3, 6, zeros, err);
            Write(ctx, "reverse walk write", 4, 6, ones2); Verify(ctx, "reverse walk verify", 5, 6, ones2, err);
            return Finish(ctx, err, "All 64 data lines toggle correctly.");
        }

        static TestResult OwnAddress(TestContext ctx)
        {
            var err = new MemErrors();
            Pat own = (i, a) => a;
            Pat inv = (i, a) => ~a;
            Write(ctx, "own address write", 0, 4, own); Verify(ctx, "own address verify", 1, 4, own, err);
            Write(ctx, "inverted address write", 2, 4, inv); Verify(ctx, "inverted address verify", 3, 4, inv, err);
            return Finish(ctx, err, "Every address maps to a unique cell.");
        }

        static TestResult SolidBits(TestContext ctx)
        {
            var err = new MemErrors();
            Pat z = (i, a) => 0UL, o = (i, a) => ~0UL;
            Write(ctx, "zeros write", 0, 4, z); Verify(ctx, "zeros verify", 1, 4, z, err);
            Write(ctx, "ones write", 2, 4, o); Verify(ctx, "ones verify", 3, 4, o, err);
            return Finish(ctx, err, "All cells hold 0 and 1.");
        }

        static TestResult Checkerboard(TestContext ctx)
        {
            var err = new MemErrors();
            Pat c1 = (i, a) => (i & 1) == 0 ? 0xAAAAAAAAAAAAAAAAUL : 0x5555555555555555UL;
            Pat c2 = (i, a) => (i & 1) == 0 ? 0x5555555555555555UL : 0xAAAAAAAAAAAAAAAAUL;
            Write(ctx, "checkerboard write", 0, 4, c1); Verify(ctx, "checkerboard verify", 1, 4, c1, err);
            Write(ctx, "inverse checkerboard write", 2, 4, c2); Verify(ctx, "inverse checkerboard verify", 3, 4, c2, err);
            return Finish(ctx, err, "No coupling faults between neighbouring cells.");
        }

        static void MarchElem(TestContext ctx, string label, int step, int steps, bool up, bool doRead, ulong rExp, bool doWrite, ulong wVal, MemErrors err)
        {
            Par(ctx, label, step, steps, (p, start, count) =>
            {
                ulong* q = (ulong*)p;
                if (up)
                {
                    for (long i = 0; i < count; i++)
                    {
                        if (doRead) { ulong v = q[i]; if (v != rExp) err.Add(q + i, rExp, v); }
                        if (doWrite) q[i] = wVal;
                        if ((i & (Chunk - 1)) == Chunk - 1) Tick(ctx, Chunk, step, steps);
                    }
                }
                else
                {
                    for (long i = count - 1; i >= 0; i--)
                    {
                        if (doRead) { ulong v = q[i]; if (v != rExp) err.Add(q + i, rExp, v); }
                        if (doWrite) q[i] = wVal;
                        if ((i & (Chunk - 1)) == 0) Tick(ctx, Chunk, step, steps);
                    }
                }
            });
        }

        static TestResult MarchC(TestContext ctx)
        {
            var err = new MemErrors();
            ulong[] bgs = { 0UL, 0x3C3C3C3CC3C3C3C3UL };
            int steps = 12, s = 0;
            foreach (var b0 in bgs)
            {
                ulong b1 = ~b0;
                MarchElem(ctx, "M0 up(w0)", s++, steps, true, false, 0, true, b0, err);
                MarchElem(ctx, "M1 up(r0,w1)", s++, steps, true, true, b0, true, b1, err);
                MarchElem(ctx, "M2 up(r1,w0)", s++, steps, true, true, b1, true, b0, err);
                MarchElem(ctx, "M3 down(r0,w1)", s++, steps, false, true, b0, true, b1, err);
                MarchElem(ctx, "M4 down(r1,w0)", s++, steps, false, true, b1, true, b0, err);
                MarchElem(ctx, "M5 (r0)", s++, steps, true, true, b0, false, 0, err);
            }
            return Finish(ctx, err, "March C- completed with both background patterns.");
        }

        static TestResult RandomPattern(TestContext ctx)
        {
            var err = new MemErrors();
            int step = 0;
            foreach (ulong seed in new[] { 0x2545F4914F6CDD1DUL, 0x9E3779B97F4A7C15UL })
            {
                ulong sd = seed;
                Action<bool> pass = verify => Par(ctx, verify ? "random verify" : "random write", step, 4, (p, start, count) =>
                {
                    ulong* q = (ulong*)p;
                    ulong x = (sd ^ ((ulong)start * 0x9E3779B97F4A7C15UL)) | 1UL;
                    for (long i = 0; i < count; i++)
                    {
                        x ^= x << 13; x ^= x >> 7; x ^= x << 17;
                        if (verify) { ulong v = q[i]; if (v != x) err.Add(q + i, x, v); }
                        else q[i] = x;
                        if ((i & (Chunk - 1)) == Chunk - 1) Tick(ctx, Chunk, step, 4);
                    }
                });
                pass(false); step++;
                pass(true); step++;
            }
            return Finish(ctx, err, "Random data stored and read back exactly.");
        }

        static TestResult BlockMove(TestContext ctx)
        {
            var err = new MemErrors();
            const long blk = 1 << 22; // 4 MiB copies
            for (int round = 0; round < 2; round++)
            {
                ulong seed = round == 0 ? 0xDEADBEEFCAFEF00DUL : 0x0123456789ABCDEFUL;
                int step = round * 2;
                Par(ctx, "block move", step, 4, (p, start, count) =>
                {
                    ulong* q = (ulong*)p;
                    long half = count / 2 & ~511L;
                    ulong* src = round == 0 ? q : q + half, dst = round == 0 ? q + half : q;
                    ulong x = seed ^ (ulong)start | 1UL;
                    for (long i = 0; i < half; i++) { x ^= x << 13; x ^= x >> 7; x ^= x << 17; src[i] = x; }
                    for (long off = 0; off < half * 8; off += blk)
                    {
                        long n = Math.Min(blk, half * 8 - off);
                        Buffer.MemoryCopy((byte*)src + off, (byte*)dst + off, n, n);
                        Tick(ctx, n / 8, step, 4);
                    }
                });
                Par(ctx, "block move verify", step + 1, 4, (p, start, count) =>
                {
                    ulong* q = (ulong*)p;
                    long half = count / 2 & ~511L;
                    ulong* dst = round == 0 ? q + half : q;
                    ulong x = seed ^ (ulong)start | 1UL;
                    for (long i = 0; i < half; i++)
                    {
                        x ^= x << 13; x ^= x >> 7; x ^= x << 17;
                        ulong v = dst[i]; if (v != x) err.Add(dst + i, x, v);
                        if ((i & (Chunk - 1)) == Chunk - 1) Tick(ctx, Chunk, step + 1, 4);
                    }
                });
            }
            return Finish(ctx, err, "Burst copies verified in both directions.");
        }

        static TestResult Modulo20(TestContext ctx)
        {
            var err = new MemErrors();
            ulong pat = 0x5A5A5A5AA5A5A5A5UL;
            int steps = 40;
            for (int off = 0; off < 20; off++)
            {
                int o = off;
                Pat f = (i, a) => (i % 20) == o ? pat : ~pat;
                Write(ctx, "mod-20 offset " + off + " write", off * 2, steps, f);
                Verify(ctx, "mod-20 offset " + off + " verify", off * 2 + 1, steps, f, err);
            }
            return Finish(ctx, err, "All 20 offsets verified.");
        }

        static TestResult BitFade(TestContext ctx)
        {
            var err = new MemErrors();
            int wait = Math.Max(5, ctx.Opt.BitFadeSeconds);
            Pat o = (i, a) => ~0UL, z = (i, a) => 0UL;
            Write(ctx, "fill with 1s", 0, 6, o);
            ctx.Log("Letting memory sit idle for {0} s...", wait);
            ctx.SubStatus = "fading (1s)";
            for (int s = 0; s < wait; s++) { ctx.Sleep(1000); ctx.Progress((1 + (s + 1.0) / wait) / 6); }
            Verify(ctx, "verify 1s", 2, 6, o, err);
            Write(ctx, "fill with 0s", 3, 6, z);
            ctx.SubStatus = "fading (0s)";
            for (int s = 0; s < wait; s++) { ctx.Sleep(1000); ctx.Progress((4 + (s + 1.0) / wait) / 6); }
            Verify(ctx, "verify 0s", 5, 6, z, err);
            return Finish(ctx, err, string.Format("All cells retained their charge for {0} s.", wait));
        }

        static TestResult Bandwidth(TestContext ctx)
        {
            MemArena.Ensure(ctx);
            double gb = MemArena.Bytes / 1e9;
            Func<string, int, Action<IntPtr, long, long>, double> time = (label, step, body) =>
            {
                var sw = Stopwatch.StartNew();
                Par(ctx, label, step, 3, body);
                return sw.Elapsed.TotalSeconds;
            };
            ulong sink = 0;
            double tw = time("write", 0, (p, s, c) => { ulong* q = (ulong*)p; for (long i = 0; i < c; i++) q[i] = (ulong)i; });
            double tr = time("read", 1, (p, s, c) =>
            {
                ulong* q = (ulong*)p; ulong a = 0, b = 0, d = 0, e = 0;
                long i = 0;
                for (; i + 4 <= c; i += 4) { a += q[i]; b += q[i + 1]; d += q[i + 2]; e += q[i + 3]; }
                sink ^= a + b + d + e;
            });
            double tc = time("copy", 2, (p, s, c) =>
            {
                long half = c / 2 * 8;
                Buffer.MemoryCopy((void*)p, (byte*)p + half, half, half);
            });
            var r = new TestResult(TestStatus.Info, string.Format("Read {0:0.0} GB/s, write {1:0.0} GB/s, copy {2:0.0} GB/s.", gb / tr, gb / tw, (gb / 2) / tc));
            r.D("Read:  {0:0.0} GB/s", gb / tr);
            r.D("Write: {0:0.0} GB/s", gb / tw);
            r.D("Copy:  {0:0.0} GB/s (bytes copied per second)", (gb / 2) / tc);
            r.D("Test block: {0}, {1} threads", Fmt.Bytes(MemArena.Bytes, true), Environment.ProcessorCount);
            if (sink == 12345) r.D(".");
            return r;
        }

        static TestResult MdSchedHistory(TestContext ctx)
        {
            var hits = Events.Query("System", new[] { "Microsoft-Windows-MemoryDiagnostics-Results" }, 3650, 0, 20);
            ctx.Progress(1);
            var r = new TestResult();
            if (hits.Count == 0)
            {
                r.Status = TestStatus.Info;
                r.Summary = "The boot-time Windows Memory Diagnostic has never been run on this PC (or its log was cleared).";
                r.Rec("For a full test of ALL installed RAM, use Repair Toolbox > Schedule Windows Memory Diagnostic.");
                return r;
            }
            foreach (var h in hits) r.D("{0:yyyy-MM-dd HH:mm}  ID {1}  {2}", h.Time, h.Id, h.Message);
            var latest = hits[0];
            bool bad = latest.Message.IndexOf("detected hardware errors", StringComparison.OrdinalIgnoreCase) >= 0 || latest.Level <= 2;
            r.Status = bad ? TestStatus.Fail : TestStatus.Pass;
            r.Summary = string.Format("Latest boot-time diagnostic ({0:yyyy-MM-dd}): {1}", latest.Time, bad ? "HARDWARE ERRORS DETECTED" : "no errors");
            if (bad) r.Rec("Windows' own boot-time diagnostic found bad RAM. Test modules individually to find the failing stick and replace it.");
            return r;
        }
    }
}
