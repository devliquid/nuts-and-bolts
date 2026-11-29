using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Threading;

namespace NutsAndBolts
{
    internal static class CpuTests
    {
        public static List<TestDef> Build()
        {
            var l = new List<TestDef>();
            l.Add(new TestDef
            {
                Id = "cpu.id", Category = "CPU", Name = "CPU Identification & Feature Check", Estimate = "~2 s",
                What = "Reads the processor's identity straight from the firmware tables (model, core/thread count, clock speeds, cache sizes, socket) and asks the CPU which instruction-set extensions it supports (SSE, AVX, AVX2, AVX-512, AES, virtualization, NX memory protection and more).",
                Safety = "Read-only. Nothing is stressed or changed.",
                Reading = "This is your baseline. If the core/thread count is lower than the spec sheet, a BIOS setting may be disabling cores. If virtualization shows disabled, it can be enabled in BIOS/UEFI setup. A firmware status other than OK is reported as a warning.",
                Run = Identify
            });
            l.Add(new TestDef
            {
                Id = "cpu.int", Category = "CPU", Name = "Integer ALU Torture Test", Estimate = "Torture time",
                What = "Runs the integer arithmetic units (add, multiply, divide, shift, rotate, XOR) on every logical core at once, each thread locked to its own core. Every calculation is self-checked (for example, quotient x divisor + remainder must equal the original number), and every core must produce exactly the same final checksum as a reference run.",
                Safety = "Safe. It is maximum-load arithmetic, the same kind of work a game or video encode does. Temperatures will rise; the test stops instantly if you press Stop.",
                Reading = "PASS means every core computed every answer correctly. Any mismatch is a hard error: the CPU (or an unstable overclock/undervolt, or weak power delivery) produced a wrong answer. Remove overclocks and retest before blaming the chip.",
                Run = IntegerTorture
            });
            l.Add(new TestDef
            {
                Id = "cpu.fpu", Category = "CPU", Name = "Floating-Point Precision Test", Estimate = "Torture time",
                What = "Exercises the floating-point unit with math that has exactly known answers: square roots of squares, sin^2 + cos^2 = 1, exp(log(x)) = x, and the Basel series (which must converge to pi^2/6 to 12 decimal places). Runs on all cores simultaneously and compares the bit-exact results between cores.",
                Safety = "Safe, full-load computation.",
                Reading = "Any core whose answers differ from the others, or that misses the known mathematical result, has an FPU fault or is unstable at its current clock/voltage.",
                Run = FpuPrecision
            });
            l.Add(new TestDef
            {
                Id = "cpu.prime", Category = "CPU", Name = "Prime Number Sieve Stress", Estimate = "Torture time",
                What = "Each core repeatedly finds every prime number below 10,000,000 using the Sieve of Eratosthenes. The correct count is exactly 664,579; every core must hit it every time. This hammers the integer units, branch predictor and the L1/L2 caches.",
                Safety = "Safe, full-load computation.",
                Reading = "A wrong prime count means the CPU or its cache returned bad data under load.",
                Run = PrimeSieve
            });
            l.Add(new TestDef
            {
                Id = "cpu.ll", Category = "CPU", Name = "Mersenne Lucas-Lehmer Torture Test", Estimate = "Torture time",
                What = "The classic 'prime-hunting' torture test: each core runs the Lucas-Lehmer primality test on Mersenne numbers (2^p - 1) with thousands of digits. Numbers like 2^4423-1 are known primes and 2^1201-1 is known composite, so every result can be checked against mathematical fact. Huge multi-precision multiplications stress the multiplier, caches and memory controller together.",
                Safety = "Safe, but this is one of the hottest workloads. Watch temperatures in the sustained-load test.",
                Reading = "Any wrong verdict (a known prime reported as composite or vice versa) means the CPU made a computational error. This is the error type that classic torture tools are famous for catching.",
                Run = LucasLehmer
            });
            l.Add(new TestDef
            {
                Id = "cpu.linpack", Category = "CPU", Name = "Linear Algebra Solver (Linpack-style)", Estimate = "Torture time",
                What = "Builds a 300x300 system of linear equations whose answer is known in advance (every unknown = 1), then solves it on every core with Gaussian elimination. It measures floating-point throughput (GFLOPS) and checks the solution's residual error.",
                Safety = "Safe, full-load computation.",
                Reading = "The solution should match 1.0 to about 9 decimal places, identically on every core. Larger errors or core-to-core differences point to FPU or cache instability.",
                Run = Linpack
            });
            l.Add(new TestDef
            {
                Id = "cpu.crypto", Category = "CPU", Name = "Cryptographic Engine Test (AES / SHA-256)", Estimate = "Torture time",
                What = "Checks the CPU's hardware encryption and hashing paths against official NIST test vectors (FIPS-197 AES-128 and SHA-256 of \"abc\"), then encrypts and hashes data on every core repeatedly and checks every result against a reference.",
                Safety = "Safe. No real data is encrypted or changed.",
                Reading = "A failed test vector means the AES/SHA instructions give wrong output, which would corrupt encrypted disks (BitLocker), HTTPS and compressed files.",
                Run = Crypto
            });
            l.Add(new TestDef
            {
                Id = "cpu.cores", Category = "CPU", Name = "Per-Core Performance Consistency", Estimate = "~5-20 s",
                What = "Runs an identical workload on each logical core one at a time and times it. A healthy CPU's identical cores finish within a few percent of each other.",
                Safety = "Safe; only one core is loaded at a time.",
                Reading = "Hybrid CPUs (Intel 12th gen and newer, some ARM chips) have slower efficiency cores, so two speed groups are normal. A single core that is much slower than its siblings can indicate thermal problems, a background process, or a degraded core.",
                Run = PerCore
            });
            l.Add(new TestDef
            {
                Id = "cpu.sustain", Category = "CPU", Name = "Sustained Load & Thermal Throttle Test", Estimate = "Sustained time",
                What = "Loads every core for the sustained-load duration while sampling throughput, effective clock speed (% of rated frequency) and, where the motherboard exposes it, temperature every 2 seconds. Compares the first seconds to the last seconds.",
                Safety = "Safe. Modern CPUs protect themselves by throttling; this test just measures whether that happens.",
                Reading = "A throughput drop above about 15% means the CPU is thermal- or power-throttling: check the cooler mounting, thermal paste, fans, dust, and the Windows power plan. Temperature readings come from ACPI thermal zones; many boards report only a chassis sensor or nothing at all.",
                Run = Sustained
            });
            l.Add(new TestDef
            {
                Id = "cpu.cache", Category = "CPU", Name = "Cache & Memory Latency Map", Estimate = "~10 s",
                What = "Walks randomly through memory blocks from 16 KB to 128 MB, following a chain of pointers so the CPU cannot predict the next address. The time per step reveals the speed of each cache level (L1, L2, L3) and of main RAM.",
                Safety = "Read-only measurement.",
                Reading = "You should see clear steps: about 1 ns in L1, 3-5 ns in L2, 10-20 ns in L3, and 60-120 ns in RAM. Unusually high RAM latency can mean memory is running in a slow fallback mode.",
                Run = CacheLatency
            });
            l.Add(new TestDef
            {
                Id = "cpu.bench", Category = "CPU", Name = "Single & Multi-Core Benchmark", Estimate = "~12 s",
                What = "Measures how much mixed integer + floating-point work the CPU completes per second on one core and on all cores, and the resulting multi-core scaling factor.",
                Safety = "Safe.",
                Reading = "Scores are Nuts & Bolts points (millions of operations per second). Compare the same machine over time, or before/after a repair. Scaling far below the core count suggests throttling or power limits.",
                Run = Bench
            });
            l.Add(new TestDef
            {
                Id = "cpu.whea", Category = "CPU", Name = "Hardware Error Log Review (WHEA / MCE)", Estimate = "~2 s",
                What = "Searches the Windows event log for the last 30 days of WHEA (Windows Hardware Error Architecture) reports. These are machine-check exceptions raised by the CPU itself when it detects cache, bus, memory-controller or PCIe errors.",
                Safety = "Read-only.",
                Reading = "Corrected errors (warnings) mean the hardware caught and fixed a problem; a few are tolerable, many are a sign of instability. Fatal errors usually come with a blue screen and point to CPU, RAM, motherboard or overclocking problems.",
                Run = Whea
            });
            return l;
        }

        // ------------------------------------------------------------------ helpers

        static ulong IntKernel(int iters, ref long errors)
        {
            ulong a = 0x9E3779B97F4A7C15UL, h = 1469598103934665603UL;
            for (int i = 0; i < iters; i++)
            {
                a ^= a << 13; a ^= a >> 7; a ^= a << 17;
                ulong b = a | 1UL;
                ulong m = a * b;
                ulong d = (b % 65521UL) + 1UL;
                ulong q = a / d, r = a % d;
                if (q * d + r != a) errors++;
                ulong rot = (a << 23) | (a >> 41);
                if (((rot >> 23) | (rot << 41)) != a) errors++;
                uint lo = (uint)a, hi = (uint)(a >> 32);
                if ((((ulong)hi << 32) | lo) != a) errors++;
                h = (h ^ m ^ q ^ rot) * 1099511628211UL;
            }
            return h;
        }

        static double FpKernel(int n, ref long errors)
        {
            double acc = 0;
            for (int i = 1; i <= n; i++)
            {
                double x = i * 0.001;
                double s = Math.Sqrt(x * x);
                if (Math.Abs(s - x) > 1e-12 * x) errors++;
                double sn = Math.Sin(x), cs = Math.Cos(x);
                if (Math.Abs(sn * sn + cs * cs - 1.0) > 1e-12) errors++;
                double e = Math.Exp(Math.Log(x + 1.0));
                if (Math.Abs(e - (x + 1.0)) > 1e-9 * (x + 1.0)) errors++;
                acc += 1.0 / ((double)i * i);
            }
            double nn = n;
            double expect = Math.PI * Math.PI / 6.0 - 1.0 / nn + 1.0 / (2 * nn * nn) - 1.0 / (6 * nn * nn * nn);
            if (Math.Abs(acc - expect) > 1e-11) errors++;
            return acc;
        }

        delegate bool RoundFn(int core, int round, ref long errors, ref long work);

        /// <summary>Runs a self-checking round function on all cores for the torture duration.</summary>
        static TestResult TimedTorture(TestContext ctx, string unit, RoundFn round)
        {
            int secs = Math.Max(3, ctx.Opt.CpuSeconds);
            int n = Environment.ProcessorCount;
            long[] errs = new long[n], rounds = new long[n], work = new long[n];
            var sw = Stopwatch.StartNew();
            ctx.Log("Loading {0} logical processors for {1} s...", n, secs);
            var monitor = new Thread(() =>
            {
                while (sw.Elapsed.TotalSeconds < secs && !ctx.Cancelled) { ctx.Progress(sw.Elapsed.TotalSeconds / secs); Thread.Sleep(200); }
            });
            monitor.IsBackground = true; monitor.Start();
            Cpu.OnAllCores(ctx, core =>
            {
                int r = 0;
                while (sw.Elapsed.TotalSeconds < secs && !ctx.Cancelled)
                {
                    long e = 0, w = 0;
                    if (!round(core, r, ref e, ref w)) e++;
                    errs[core] += e; work[core] += w; rounds[core]++; r++;
                }
                return 0;
            });
            monitor.Join();
            ctx.Check();
            var res = new TestResult();
            long totalErr = errs.Sum(), totalRounds = rounds.Sum();
            var bad = Enumerable.Range(0, n).Where(i => errs[i] > 0).ToList();
            res.D("Logical processors tested: {0}", n);
            res.D("Rounds completed: {0:N0} ({1:N0} {2})", totalRounds, work.Sum(), unit);
            for (int i = 0; i < n; i++) res.D("  Core {0,2}: {1,6:N0} rounds, {2} errors", i, rounds[i], errs[i]);
            if (totalErr == 0) { res.Status = TestStatus.Pass; res.Summary = string.Format("All {0} cores produced correct results ({1:N0} verified rounds).", n, totalRounds); }
            else
            {
                res.Status = TestStatus.Fail;
                res.Summary = string.Format("{0:N0} computation errors on core(s) {1}.", totalErr, string.Join(", ", bad.Select(b => b.ToString()).ToArray()));
                res.Rec("The processor returned wrong answers under load. Reset BIOS overclocking/undervolting (including XMP/EXPO memory profiles), check CPU cooling and power supply, then retest. Persistent errors at stock settings indicate a failing CPU or motherboard VRM.");
            }
            return res;
        }

        // ------------------------------------------------------------------ tests

        static TestResult Identify(TestContext ctx)
        {
            var r = new TestResult(TestStatus.Pass, "");
            string status = "OK";
            foreach (var o in Wmi.Query(@"root\cimv2", "SELECT * FROM Win32_Processor"))
            {
                r.D("Model:            {0}", Wmi.Str(o, "Name"));
                r.D("Manufacturer:     {0}", Wmi.Str(o, "Manufacturer"));
                r.D("Socket:           {0}", Wmi.Str(o, "SocketDesignation"));
                r.D("Cores / Threads:  {0} / {1}", Wmi.Num(o, "NumberOfCores"), Wmi.Num(o, "NumberOfLogicalProcessors"));
                r.D("Enabled cores:    {0}", Wmi.Str(o, "NumberOfEnabledCore"));
                r.D("Rated clock:      {0} MHz   (current report: {1} MHz)", Wmi.Num(o, "MaxClockSpeed"), Wmi.Num(o, "CurrentClockSpeed"));
                r.D("L2 / L3 cache:    {0} KB / {1} KB", Wmi.Num(o, "L2CacheSize"), Wmi.Num(o, "L3CacheSize"));
                r.D("Processor ID:     {0}", Wmi.Str(o, "ProcessorId"));
                var virt = Wmi.Bool(o, "VirtualizationFirmwareEnabled");
                r.D("Virtualization:   {0}", virt == null ? "unknown (a hypervisor may already be running)" : virt.Value ? "enabled in firmware" : "DISABLED in firmware");
                string st = Wmi.Str(o, "Status");
                if (st.Length > 0) status = st;
                r.D("Firmware status:  {0}", st);
                ctx.Log("Identified {0}", Wmi.Str(o, "Name"));
            }
            var feats = new List<string>();
            var fl = new[] { new KeyValuePair<int, string>(6, "MMX"), new KeyValuePair<int, string>(10, "SSE2"), new KeyValuePair<int, string>(13, "SSE3"),
                new KeyValuePair<int, string>(36, "SSSE3"), new KeyValuePair<int, string>(37, "SSE4.1"), new KeyValuePair<int, string>(38, "SSE4.2"),
                new KeyValuePair<int, string>(39, "AVX"), new KeyValuePair<int, string>(40, "AVX2"), new KeyValuePair<int, string>(41, "AVX-512F"),
                new KeyValuePair<int, string>(12, "NX/DEP"), new KeyValuePair<int, string>(28, "RDRAND"), new KeyValuePair<int, string>(20, "SLAT"),
                new KeyValuePair<int, string>(21, "Virtualization"), new KeyValuePair<int, string>(17, "XSAVE"), new KeyValuePair<int, string>(23, "Fast-fail"),
                new KeyValuePair<int, string>(30, "ARM v8 crypto"), new KeyValuePair<int, string>(43, "ARM v8.1 atomics") };
            var missing = new List<string>();
            foreach (var f in fl)
            {
                bool p = false;
                try { p = Native.IsProcessorFeaturePresent(f.Key); } catch { }
                if (p) feats.Add(f.Value); else missing.Add(f.Value);
            }
            r.D("Supported features: {0}", string.Join(", ", feats.ToArray()));
            r.D("Not reported:       {0}", string.Join(", ", missing.ToArray()));
            r.Summary = Hardware.Sys.Cpu + " - " + Hardware.Sys.Cores + " cores / " + Hardware.Sys.Threads + " threads, firmware status " + status;
            if (!status.Equals("OK", StringComparison.OrdinalIgnoreCase)) { r.Status = TestStatus.Warn; r.Rec("Firmware reports processor status '" + status + "'. Check BIOS/UEFI for CPU errors and update the BIOS."); }
            ctx.Progress(1);
            return r;
        }

        static TestResult IntegerTorture(TestContext ctx)
        {
            long e0 = 0;
            ulong reference = IntKernel(200000, ref e0);
            ctx.LogDim("Reference checksum: 0x{0:X16}", reference);
            return TimedTorture(ctx, "kernel passes", (int core, int round, ref long errors, ref long w) =>
            {
                ulong h = IntKernel(200000, ref errors);
                w += 1;
                return h == reference;
            });
        }

        static TestResult FpuPrecision(TestContext ctx)
        {
            long e0 = 0;
            double reference = FpKernel(150000, ref e0);
            long refBits = BitConverter.DoubleToInt64Bits(reference);
            ctx.LogDim("Basel(150000) reference = {0:R} (pi^2/6 = {1:R})", reference, Math.PI * Math.PI / 6);
            if (e0 > 0) ctx.LogBad("Reference run itself had {0} precision errors!", e0);
            var r = TimedTorture(ctx, "FPU passes", (int core, int round, ref long errors, ref long w) =>
            {
                double v = FpKernel(150000, ref errors);
                w += 1;
                return BitConverter.DoubleToInt64Bits(v) == refBits;
            });
            if (e0 > 0 && r.Status == TestStatus.Pass) { r.Status = TestStatus.Fail; r.Summary = "Reference computation produced precision errors."; }
            return r;
        }

        static int Sieve(int limit)
        {
            int half = limit / 2;
            var comp = new bool[half];
            int count = 1; // the prime 2
            for (int i = 1; i < half; i++)
            {
                if (comp[i]) continue;
                int p = 2 * i + 1;
                count++;
                long start = (long)p * p / 2;
                for (long j = start; j < half; j += p) comp[j] = true;
            }
            return count;
        }

        static TestResult PrimeSieve(TestContext ctx)
        {
            return TimedTorture(ctx, "sieves of 10M", (int core, int round, ref long errors, ref long w) =>
            {
                int c = Sieve(10000000);
                w += 1;
                return c == 664579;
            });
        }

        static bool LucasLehmerIsPrime(int p, CancellationToken tok)
        {
            BigInteger m = (BigInteger.One << p) - 1;
            BigInteger s = 4;
            for (int i = 0; i < p - 2; i++)
            {
                s = s * s - 2;
                if (s.Sign < 0) s += m;
                // fast reduction modulo a Mersenne number
                while (s > m) s = (s & m) + (s >> p);
                if (s == m) s = 0;
                if ((i & 255) == 0 && tok.IsCancellationRequested) return false;
            }
            return s.IsZero;
        }

        static readonly int[] llPrime = { 521, 607, 1279, 2203, 2281, 3217 };
        static readonly int[] llComposite = { 509, 523, 1201 };

        static TestResult LucasLehmer(TestContext ctx)
        {
            var all = llPrime.Select(p => new KeyValuePair<int, bool>(p, true)).Concat(llComposite.Select(p => new KeyValuePair<int, bool>(p, false))).ToArray();
            ctx.LogDim("Exponents: known primes {0}; known composites {1}", string.Join(",", llPrime.Select(x => x.ToString()).ToArray()), string.Join(",", llComposite.Select(x => x.ToString()).ToArray()));
            return TimedTorture(ctx, "Lucas-Lehmer tests", (int core, int round, ref long errors, ref long w) =>
            {
                var item = all[(core + round) % all.Length];
                bool v = LucasLehmerIsPrime(item.Key, ctx.Token);
                if (ctx.Cancelled) return true;
                w += 1;
                return v == item.Value;
            });
        }

        static bool SolveLinear(int n, int seed, out double maxErr, out ulong checksum)
        {
            var a = new double[n * n];
            var b = new double[n];
            ulong x = (ulong)seed * 2654435761UL + 1;
            for (int i = 0; i < n * n; i++) { x ^= x << 13; x ^= x >> 7; x ^= x << 17; a[i] = (x % 2000000) / 1000000.0 - 1.0; }
            for (int i = 0; i < n; i++) { double s = 0; for (int j = 0; j < n; j++) s += a[i * n + j]; b[i] = s; }
            for (int k = 0; k < n; k++)
            {
                int piv = k; double best = Math.Abs(a[k * n + k]);
                for (int i = k + 1; i < n; i++) { double v = Math.Abs(a[i * n + k]); if (v > best) { best = v; piv = i; } }
                if (best == 0) { maxErr = double.MaxValue; checksum = 0; return false; }
                if (piv != k)
                {
                    for (int j = 0; j < n; j++) { double t = a[k * n + j]; a[k * n + j] = a[piv * n + j]; a[piv * n + j] = t; }
                    double tb = b[k]; b[k] = b[piv]; b[piv] = tb;
                }
                double akk = a[k * n + k];
                for (int i = k + 1; i < n; i++)
                {
                    double f = a[i * n + k] / akk;
                    if (f == 0) continue;
                    int ri = i * n, rk = k * n;
                    for (int j = k; j < n; j++) a[ri + j] -= f * a[rk + j];
                    b[i] -= f * b[k];
                }
            }
            var sol = new double[n];
            for (int i = n - 1; i >= 0; i--)
            {
                double s = b[i];
                for (int j = i + 1; j < n; j++) s -= a[i * n + j] * sol[j];
                sol[i] = s / a[i * n + i];
            }
            maxErr = 0; checksum = 1469598103934665603UL;
            for (int i = 0; i < n; i++)
            {
                maxErr = Math.Max(maxErr, Math.Abs(sol[i] - 1.0));
                checksum = (checksum ^ (ulong)BitConverter.DoubleToInt64Bits(sol[i])) * 1099511628211UL;
            }
            return true;
        }

        static TestResult Linpack(TestContext ctx)
        {
            const int N = 300;
            double e0; ulong refSum;
            SolveLinear(N, 7, out e0, out refSum);
            ctx.LogDim("Reference solve: max |x-1| = {0:E2}", e0);
            var sw = Stopwatch.StartNew();
            var r = TimedTorture(ctx, "300x300 solves", (int core, int round, ref long errors, ref long w) =>
            {
                double err; ulong sum;
                SolveLinear(N, 7, out err, out sum);
                w += 1;
                return sum == refSum && err < 1e-8;
            });
            double solves = 0;
            foreach (var d in r.Details) { }
            long totalSolves = 0;
            var line = r.Details.FirstOrDefault(d => d.StartsWith("Rounds completed"));
            if (line != null)
            {
                var parts = line.Split(' ');
                long.TryParse(parts[2].Replace(",", ""), out totalSolves);
            }
            solves = totalSolves;
            double gflops = solves * (2.0 / 3.0 * N * N * N) / sw.Elapsed.TotalSeconds / 1e9;
            r.D("Approximate throughput: {0:0.0} GFLOPS (scalar double precision)", gflops);
            r.D("Reference accuracy: max |x - 1| = {0:E2}", e0);
            if (r.Status == TestStatus.Pass) r.Summary += string.Format(" ~{0:0.0} GFLOPS.", gflops);
            return r;
        }

        static byte[] Hex(string s)
        {
            var b = new byte[s.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(s.Substring(i * 2, 2), 16);
            return b;
        }

        static TestResult Crypto(TestContext ctx)
        {
            var res0 = new List<string>();
            bool katOk = true;
            using (var sha = new SHA256Cng())
            {
                var h = sha.ComputeHash(System.Text.Encoding.ASCII.GetBytes("abc"));
                bool ok = BitConverter.ToString(h).Replace("-", "").Equals("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", StringComparison.OrdinalIgnoreCase);
                res0.Add("SHA-256 NIST vector (\"abc\"): " + (ok ? "correct" : "WRONG"));
                katOk &= ok;
            }
            using (var aes = new AesCryptoServiceProvider())
            {
                aes.Mode = CipherMode.ECB; aes.Padding = PaddingMode.None;
                aes.Key = Hex("000102030405060708090a0b0c0d0e0f");
                using (var enc = aes.CreateEncryptor())
                {
                    var c = enc.TransformFinalBlock(Hex("00112233445566778899aabbccddeeff"), 0, 16);
                    bool ok = BitConverter.ToString(c).Replace("-", "").Equals("69C4E0D86A7B0430D8CDB78070B4C55A", StringComparison.OrdinalIgnoreCase);
                    res0.Add("AES-128 FIPS-197 vector: " + (ok ? "correct" : "WRONG"));
                    katOk &= ok;
                }
            }
            foreach (var s in res0) ctx.Log(s);
            var data = new byte[1 << 20];
            new Random(1234).NextBytes(data);
            byte[] refHash, refAes;
            using (var sha = new SHA256Cng()) refHash = sha.ComputeHash(data);
            using (var aes = new AesCryptoServiceProvider())
            {
                aes.Key = Hex("603deb1015ca71be2b73aef0857d77811f352c073b6108d72d9810a30914dff4"); aes.IV = new byte[16]; aes.Padding = PaddingMode.None;
                using (var enc = aes.CreateEncryptor()) using (var sha = new SHA256Cng()) refAes = sha.ComputeHash(enc.TransformFinalBlock(data, 0, data.Length));
            }
            var r = TimedTorture(ctx, "MB hashed+encrypted", (int core, int round, ref long errors, ref long w) =>
            {
                bool ok;
                using (var sha = new SHA256Cng())
                {
                    ok = sha.ComputeHash(data).SequenceEqual(refHash);
                    using (var aes = new AesCryptoServiceProvider())
                    {
                        aes.Key = Hex("603deb1015ca71be2b73aef0857d77811f352c073b6108d72d9810a30914dff4"); aes.IV = new byte[16]; aes.Padding = PaddingMode.None;
                        using (var enc = aes.CreateEncryptor()) ok &= sha.ComputeHash(enc.TransformFinalBlock(data, 0, data.Length)).SequenceEqual(refAes);
                    }
                }
                w += 2;
                return ok;
            });
            r.Details.InsertRange(0, res0);
            if (!katOk)
            {
                r.Status = TestStatus.Fail;
                r.Summary = "Official test vectors produced wrong output. " + r.Summary;
                r.Rec("Hardware AES/SHA produced incorrect results. Reset BIOS to defaults and update the BIOS; if it persists the CPU is faulty.");
            }
            return r;
        }

        static TestResult PerCore(TestContext ctx)
        {
            int n = Environment.ProcessorCount;
            var times = new double[n];
            for (int c = 0; c < n; c++)
            {
                ctx.Check();
                double best = double.MaxValue;
                var t = new Thread(() =>
                {
                    Cpu.Pin(c);
                    for (int rep = 0; rep < 3; rep++)
                    {
                        long e = 0;
                        var sw = Stopwatch.StartNew();
                        IntKernel(1500000, ref e);
                        best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
                    }
                });
                t.Priority = ThreadPriority.AboveNormal;
                t.Start(); t.Join();
                times[c] = best;
                ctx.LogDim("Core {0,2}: {1,7:0.0} ms", c, best);
                ctx.Progress((c + 1.0) / n);
            }
            var sorted = times.OrderBy(x => x).ToArray();
            double fastest = sorted[0], median = sorted[n / 2];
            var r = new TestResult();
            var slow = new List<int>();
            for (int c = 0; c < n; c++)
            {
                double pct = (times[c] / fastest - 1) * 100;
                r.D("Core {0,2}: {1,7:0.0} ms  ({2,5:+0;-0;0}% vs fastest)", c, times[c], pct);
                if (times[c] > fastest * 1.25) slow.Add(c);
            }
            if (slow.Count == 0) { r.Status = TestStatus.Pass; r.Summary = string.Format("All {0} cores perform within 25% of each other.", n); }
            else if (slow.Count >= Math.Max(2, n / 5))
            {
                r.Status = TestStatus.Info;
                r.Summary = string.Format("Two performance groups found ({0} slower cores) - normal for hybrid P-core/E-core CPUs.", slow.Count);
            }
            else
            {
                r.Status = TestStatus.Warn;
                r.Summary = "Core(s) " + string.Join(", ", slow.Select(s => s.ToString()).ToArray()) + " are more than 25% slower than the rest.";
                r.Rec("Re-run with all other programs closed. If the same core is always slow, check cooling and BIOS core settings.");
            }
            return r;
        }

        static double ReadThermalC()
        {
            double max = double.NaN;
            foreach (var o in Wmi.Query(@"root\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature"))
            {
                double k = Wmi.Num(o, "CurrentTemperature") / 10.0;
                double c = k - 273.15;
                if (c > -20 && c < 150 && (double.IsNaN(max) || c > max)) max = c;
            }
            return max;
        }

        static TestResult Sustained(TestContext ctx)
        {
            int secs = Math.Max(10, ctx.Opt.SustainSeconds);
            int n = Environment.ProcessorCount;
            long ops = 0;
            bool stop = false;
            PerformanceCounter perf = null;
            try { perf = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total"); perf.NextValue(); } catch { perf = null; }
            double startTemp = ReadThermalC();
            var workers = new Thread[n];
            for (int i = 0; i < n; i++)
            {
                int core = i;
                workers[i] = new Thread(() =>
                {
                    Cpu.Pin(core);
                    long e = 0;
                    while (!Volatile.Read(ref stop)) { IntKernel(50000, ref e); FpKernel(5000, ref e); Interlocked.Increment(ref ops); }
                });
                workers[i].IsBackground = true; workers[i].Priority = ThreadPriority.BelowNormal; workers[i].Start();
            }
            var samples = new List<double>();
            var r = new TestResult();
            double maxTemp = startTemp, minPerf = double.NaN, maxPerf = double.NaN;
            var sw = Stopwatch.StartNew();
            long last = 0; double lastT = 0;
            try
            {
                while (sw.Elapsed.TotalSeconds < secs)
                {
                    ctx.Sleep(2000);
                    double t = sw.Elapsed.TotalSeconds;
                    long now = Interlocked.Read(ref ops);
                    double rate = (now - last) / (t - lastT);
                    last = now; lastT = t;
                    samples.Add(rate);
                    string extra = "";
                    if (perf != null)
                    {
                        try
                        {
                            double p = perf.NextValue();
                            if (double.IsNaN(minPerf) || p < minPerf) minPerf = p;
                            if (double.IsNaN(maxPerf) || p > maxPerf) maxPerf = p;
                            extra += string.Format("  clock {0:0}% of rated ({1:0} MHz)", p, p / 100.0 * Hardware.Sys.MaxMhz);
                        }
                        catch { }
                    }
                    double temp = ReadThermalC();
                    if (!double.IsNaN(temp)) { extra += string.Format("  temp {0:0} C", temp); if (double.IsNaN(maxTemp) || temp > maxTemp) maxTemp = temp; }
                    ctx.Log("t={0,4:0}s  throughput {1,8:0.0} kops/s{2}", t, rate / 1000.0, extra);
                    r.D("t={0,4:0}s  {1,8:0.0} kops/s{2}", t, rate / 1000.0, extra);
                    ctx.Progress(t / secs);
                }
            }
            finally
            {
                Volatile.Write(ref stop, true);
                foreach (var w in workers) w.Join();
                if (perf != null) perf.Dispose();
            }
            int k = Math.Max(1, Math.Min(3, samples.Count / 3));
            double first = samples.Take(k).Average(), lastAvg = samples.Skip(samples.Count - k).Average();
            double drop = (1 - lastAvg / first) * 100;
            r.Details.Insert(0, string.Format("Throughput start {0:0.0} kops/s, end {1:0.0} kops/s, change {2:+0.0;-0.0}%", first / 1000, lastAvg / 1000, -drop));
            if (!double.IsNaN(minPerf)) r.Details.Insert(1, string.Format("Effective clock range: {0:0}% - {1:0}% of rated {2} MHz", minPerf, maxPerf, Hardware.Sys.MaxMhz));
            r.Details.Insert(1, double.IsNaN(maxTemp) ? "Temperature: not exposed by this motherboard's ACPI firmware" : string.Format("Max ACPI thermal-zone temperature: {0:0} C", maxTemp));
            if (drop > 15)
            {
                r.Status = TestStatus.Warn;
                r.Summary = string.Format("Performance dropped {0:0}% under sustained load - the CPU is throttling.", drop);
                r.Rec("Clean dust from heatsink and fans, verify the cooler is seated with fresh thermal paste, and use the Repair Toolbox 'Reset CPU Power Limits' tool.");
            }
            else if (!double.IsNaN(maxTemp) && maxTemp >= 95)
            {
                r.Status = TestStatus.Warn;
                r.Summary = string.Format("No throttling, but temperature reached {0:0} C.", maxTemp);
                r.Rec("Improve cooling; sustained temperatures above 95 C shorten component life.");
            }
            else { r.Status = TestStatus.Pass; r.Summary = string.Format("Stable under {0} s of full load (change {1:+0.0;-0.0}%).", secs, -drop); }
            return r;
        }

        static TestResult CacheLatency(TestContext ctx)
        {
            var r = new TestResult(TestStatus.Info, "");
            int[] kb = { 16, 32, 64, 128, 256, 512, 1024, 2048, 4096, 8192, 16384, 32768, 65536, 131072 };
            var lat = new double[kb.Length];
            var t = new Thread(() =>
            {
                Cpu.Pin(0);
                var rnd = new Random(42);
                for (int s = 0; s < kb.Length; s++)
                {
                    if (ctx.Cancelled) return;
                    int lines = kb[s] * 1024 / 64;
                    var next = new int[lines * 16];
                    var perm = Enumerable.Range(0, lines).ToArray();
                    for (int i = lines - 1; i > 0; i--) { int j = rnd.Next(i + 1); int tmp = perm[i]; perm[i] = perm[j]; perm[j] = tmp; }
                    for (int i = 0; i < lines; i++) next[perm[i] * 16] = perm[(i + 1) % lines] * 16;
                    int p = 0;
                    for (int i = 0; i < lines; i++) p = next[p];
                    int steps = 4000000;
                    var sw = Stopwatch.StartNew();
                    for (int i = 0; i < steps; i++) p = next[p];
                    lat[s] = sw.Elapsed.TotalMilliseconds * 1e6 / steps;
                    if (p == -1) lat[s] = 0;
                    ctx.Progress((s + 1.0) / kb.Length);
                    ctx.LogDim("{0,8} block: {1,6:0.0} ns per access", kb[s] >= 1024 ? (kb[s] / 1024) + " MB" : kb[s] + " KB", lat[s]);
                }
            }, 16 * 1024 * 1024);
            t.Start(); t.Join();
            ctx.Check();
            for (int s = 0; s < kb.Length; s++)
            {
                string bar = new string('#', (int)Math.Min(60, Math.Max(1, lat[s] / 2)));
                r.D("{0,8}: {1,6:0.0} ns  {2}", kb[s] >= 1024 ? (kb[s] / 1024) + " MB" : kb[s] + " KB", lat[s], bar);
            }
            r.Summary = string.Format("L1 ~{0:0.0} ns, L2 ~{1:0.0} ns, L3 ~{2:0.0} ns, RAM ~{3:0} ns.", lat[0], lat[4], lat[9], lat[kb.Length - 1]);
            if (lat[kb.Length - 1] > 180) { r.Status = TestStatus.Warn; r.Rec("Main-memory latency is unusually high. Check that RAM is running in dual-channel mode and at its rated speed (see Memory Bench > Module Inventory)."); }
            return r;
        }

        static TestResult Bench(TestContext ctx)
        {
            int n = Environment.ProcessorCount;
            Func<int, int, double> measure = (threads, secs) =>
            {
                long ops = 0; bool stop = false;
                var ws = new Thread[threads];
                for (int i = 0; i < threads; i++)
                {
                    int core = i;
                    ws[i] = new Thread(() => { Cpu.Pin(core); long e = 0; while (!Volatile.Read(ref stop)) { IntKernel(20000, ref e); FpKernel(2000, ref e); Interlocked.Increment(ref ops); } });
                    ws[i].IsBackground = true; ws[i].Start();
                }
                var sw = Stopwatch.StartNew();
                try { ctx.Sleep(secs * 1000); }
                finally { Volatile.Write(ref stop, true); foreach (var w in ws) w.Join(); }
                return ops * 26000.0 / sw.Elapsed.TotalSeconds / 1e6;
            };
            ctx.Log("Single-core run...");
            double single = measure(1, 5);
            ctx.Progress(0.45);
            ctx.Log("All-core run ({0} threads)...", n);
            double multi = measure(n, 6);
            ctx.Progress(1);
            var r = new TestResult(TestStatus.Info, string.Format("Single-core {0:0} pts, multi-core {1:0} pts, scaling x{2:0.0} across {3} threads.", single, multi, multi / single, n));
            r.D("Single-core score: {0:0} points", single);
            r.D("Multi-core score:  {0:0} points", multi);
            r.D("Scaling factor:    x{0:0.00} (ideal with SMT is roughly 1.2-1.3 x physical cores)", multi / single);
            if (multi / single < Math.Max(1.5, Hardware.Sys.Cores * 0.45) && Hardware.Sys.Cores > 2)
            {
                r.Status = TestStatus.Warn;
                r.Rec("Multi-core scaling is poor for a " + Hardware.Sys.Cores + "-core CPU. Check power plan, thermal throttling and BIOS power limits.");
            }
            return r;
        }

        static TestResult Whea(TestContext ctx)
        {
            var hits = Events.Query("System", new[] { "Microsoft-Windows-WHEA-Logger" }, 30, 0, 500);
            ctx.Progress(1);
            int fatal = hits.Count(h => h.Level <= 2), corrected = hits.Count(h => h.Level >= 3);
            var r = new TestResult();
            r.D("WHEA events in last 30 days: {0} ({1} fatal/error, {2} corrected/warning)", hits.Count, fatal, corrected);
            foreach (var h in hits.Take(15))
                r.D("  {0:yyyy-MM-dd HH:mm}  ID {1,3}  {2,-8}  {3}", h.Time, h.Id, Events.LevelName(h.Level), h.Message.Length > 140 ? h.Message.Substring(0, 140) + "..." : h.Message);
            if (hits.Count == 0) { r.Status = TestStatus.Pass; r.Summary = "No hardware errors were logged in the last 30 days."; }
            else if (fatal > 0)
            {
                r.Status = TestStatus.Fail;
                r.Summary = string.Format("{0} fatal hardware error(s) were logged in the last 30 days.", fatal);
                r.Rec("Fatal machine-check errors usually point to CPU, RAM or motherboard instability. Remove overclocks/XMP, run the Memory Bench, update BIOS and chipset drivers.");
            }
            else
            {
                r.Status = corrected > 10 ? TestStatus.Warn : TestStatus.Info;
                r.Summary = string.Format("{0} corrected hardware error(s) logged; hardware recovered from them.", corrected);
                if (corrected > 10) r.Rec("Frequent corrected errors often come from PCIe link issues (reseat GPU/NVMe) or marginal RAM/CPU stability.");
            }
            return r;
        }
    }
}
