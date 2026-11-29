"""CPU bench for Linux."""
import glob
import hashlib
import multiprocessing as mp
import os
import queue as queue_mod
import re
import subprocess
import time

from . import hardware, workers
from .core import TestDef, TestResult, PASS, INFO, WARN, FAIL, SKIP, capture, read, which

MP = mp.get_context("spawn")
NCPU = os.cpu_count() or 1


def _torture(ctx, kind, unit):
    secs = max(3, ctx.opt.cpu_seconds)
    ref = workers.reference(kind)
    stop = MP.Event()
    q = MP.Queue()
    ctx.log("Loading {} logical processors for {} s...".format(NCPU, secs))
    procs = [MP.Process(target=workers.torture_worker, args=(kind, c, secs, stop, q, ref), daemon=True) for c in range(NCPU)]
    for p in procs:
        p.start()
    t0 = time.time()
    results = {}
    while len(results) < NCPU:
        if ctx.cancelled:
            stop.set()
        try:
            core, rounds, errs, exc = q.get(timeout=0.25)
            results[core] = (rounds, errs, exc)
        except queue_mod.Empty:
            if not any(p.is_alive() for p in procs) and q.empty():
                break
        ctx.set_progress((time.time() - t0) / secs)
    for p in procs:
        p.join(5)
    ctx.check()
    r = TestResult()
    total_r = sum(v[0] for v in results.values())
    total_e = sum(v[1] for v in results.values())
    missing = [c for c in range(NCPU) if c not in results]
    r.d("Logical processors tested: {}", NCPU)
    r.d("Rounds completed: {:,} ({})", total_r, unit)
    for c in sorted(results):
        rr, ee, ex = results[c]
        r.d("  Core {:>2}: {:>6,} rounds, {} errors{}", c, rr, ee, "  (" + ex + ")" if ex else "")
    if missing:
        total_e += len(missing)
        r.d("Workers that never reported: {}", missing)
    bad = [c for c, v in results.items() if v[1]] + missing
    if total_e == 0:
        r.status, r.summary = PASS, "All {} cores produced correct results ({:,} verified rounds).".format(NCPU, total_r)
    else:
        r.status = FAIL
        r.summary = "{:,} computation errors on core(s) {}.".format(total_e, ", ".join(map(str, sorted(bad))))
        r.rec("The processor returned wrong answers under load. Reset BIOS overclocking/undervolting (including XMP/EXPO), "
              "check cooling and the power supply, then retest. Persistent errors at stock settings indicate a failing CPU or motherboard VRM.")
    return r


def identify(ctx):
    s = hardware.system
    r = TestResult(PASS)
    info = read("/proc/cpuinfo")
    flags = set()
    m = re.search(r"^(flags|Features)\s*:\s*(.+)$", info, re.M)
    if m:
        flags = set(m.group(2).split())
    r.d("Model:            {}", s.cpu)
    r.d("Cores / Threads:  {} / {}", s.cores, s.threads)
    r.d("Max clock:        {} MHz", s.max_mhz)
    r.d("L2 / L3 cache:    {} KB / {} KB", s.l2_kb, s.l3_kb)
    names = [("sse2", "SSE2"), ("sse4_2", "SSE4.2"), ("avx", "AVX"), ("avx2", "AVX2"), ("avx512f", "AVX-512F"),
             ("aes", "AES-NI"), ("sha_ni", "SHA-NI"), ("rdrand", "RDRAND"), ("nx", "NX"), ("vmx", "Intel VT-x"),
             ("svm", "AMD-V"), ("fma", "FMA"), ("bmi2", "BMI2"), ("aes", "AES"), ("asimd", "ARM NEON")]
    have = sorted(set(n for f, n in names if f in flags))
    r.d("Supported features: {}", ", ".join(have) or "(flags not reported)")
    if "vmx" not in flags and "svm" not in flags and flags:
        r.d("Virtualization: not reported - may be disabled in BIOS/UEFI")
    online = read("/sys/devices/system/cpu/online")
    offline = read("/sys/devices/system/cpu/offline")
    r.d("Online CPUs: {}   Offline CPUs: {}", online or "?", offline or "none")
    r.summary = "{} - {} cores / {} threads.".format(s.cpu, s.cores, s.threads)
    if offline:
        r.status = WARN
        r.rec("Some CPUs are offline ({}). Bring them back with 'echo 1 > /sys/devices/system/cpu/cpuN/online' or check kernel boot options (maxcpus=, nosmt).".format(offline))
    ctx.set_progress(1)
    return r


def per_core(ctx):
    q = MP.Queue()
    p = MP.Process(target=workers.percore_worker, args=(NCPU, q), daemon=True)
    p.start()
    times = None
    t0 = time.time()
    while times is None:
        if ctx.cancelled:
            p.terminate()
            ctx.check()
        try:
            times = q.get(timeout=0.3)
        except queue_mod.Empty:
            if not p.is_alive():
                break
        ctx.set_progress(min(0.95, (time.time() - t0) / (NCPU * 0.4 + 1)))
    p.join(2)
    r = TestResult()
    if not times:
        return TestResult(FAIL, "Per-core worker did not return results.")
    fastest = min(times)
    slow = [c for c, t in enumerate(times) if t > fastest * 1.25]
    for c, t in enumerate(times):
        r.d("Core {:>2}: {:7.1f} ms  ({:+.0f}% vs fastest)", c, t, (t / fastest - 1) * 100)
    if not slow:
        r.status, r.summary = PASS, "All {} cores perform within 25% of each other.".format(NCPU)
    elif len(slow) >= max(2, NCPU // 5):
        r.status, r.summary = INFO, "Two performance groups found ({} slower cores) - normal for hybrid P-core/E-core CPUs.".format(len(slow))
    else:
        r.status = WARN
        r.summary = "Core(s) {} are more than 25% slower than the rest.".format(", ".join(map(str, slow)))
        r.rec("Re-run with other programs closed. If the same core is always slow, check cooling and BIOS core settings.")
    return r


def read_temp():
    """Hottest CPU sensor (k10temp / coretemp / zenpower / thermal zones), in C."""
    best = None
    for hw in glob.glob("/sys/class/hwmon/hwmon*"):
        name = read(hw + "/name")
        if name not in ("k10temp", "coretemp", "zenpower", "cpu_thermal", "acpitz", "thinkpad"):
            continue
        for f in glob.glob(hw + "/temp*_input"):
            v = read(f)
            if v.lstrip("-").isdigit():
                c = int(v) / 1000.0
                if -20 < c < 150 and (best is None or c > best):
                    best = c
    if best is None:
        for z in glob.glob("/sys/class/thermal/thermal_zone*/temp"):
            v = read(z)
            if v.isdigit():
                c = int(v) / 1000.0
                if 0 < c < 150 and (best is None or c > best):
                    best = c
    return best


def avg_mhz():
    vals = [float(x) for x in re.findall(r"^cpu MHz\s*:\s*([\d.]+)", read("/proc/cpuinfo"), re.M)]
    if not vals:
        vals = [int(read(f)) / 1000.0 for f in glob.glob("/sys/devices/system/cpu/cpu*/cpufreq/scaling_cur_freq") if read(f).isdigit()]
    return sum(vals) / len(vals) if vals else None


def sustained(ctx):
    secs = max(10, ctx.opt.sustain_seconds)
    stop = MP.Event()
    counter = MP.Value("q", 0)
    procs = [MP.Process(target=workers.load_worker, args=(c, stop, counter), daemon=True) for c in range(NCPU)]
    for p in procs:
        p.start()
    r = TestResult()
    rates, temps, mhz = [], [], []
    last, last_t, t0 = 0, time.time(), time.time()
    try:
        while time.time() - t0 < secs:
            ctx.sleep(2)
            now = time.time()
            with counter.get_lock():
                v = counter.value
            rate = (v - last) / (now - last_t)
            last, last_t = v, now
            rates.append(rate)
            t, f = read_temp(), avg_mhz()
            extra = ""
            if f:
                mhz.append(f)
                extra += "  avg clock {:.0f} MHz".format(f)
            if t is not None:
                temps.append(t)
                extra += "  temp {:.0f} C".format(t)
            ctx.log("t={:4.0f}s  throughput {:8.1f} rounds/s{}".format(now - t0, rate, extra))
            r.d("t={:4.0f}s  {:8.1f} rounds/s{}", now - t0, rate, extra)
            ctx.set_progress((now - t0) / secs)
    finally:
        stop.set()
        for p in procs:
            p.join(3)
            if p.is_alive():
                p.terminate()
    k = max(1, min(3, len(rates) // 3))
    first, end = sum(rates[:k]) / k, sum(rates[-k:]) / k
    drop = (1 - end / first) * 100 if first else 0
    r.details.insert(0, "Throughput start {:.1f}, end {:.1f} rounds/s, change {:+.1f}%".format(first, end, -drop))
    r.details.insert(1, "Max CPU temperature: {:.0f} C".format(max(temps)) if temps else "Temperature: no CPU sensor exposed (load the k10temp/coretemp driver)")
    if mhz:
        r.details.insert(2, "Clock range under load: {:.0f} - {:.0f} MHz (rated max {} MHz)".format(min(mhz), max(mhz), hardware.system.max_mhz))
    if drop > 15:
        r.status = WARN
        r.summary = "Performance dropped {:.0f}% under sustained load - the CPU is throttling.".format(drop)
        r.rec("Clean dust from the heatsink and fans, re-seat the cooler with fresh thermal paste, and use Repair Toolbox > Reset CPU Frequency Limits.")
    elif temps and max(temps) >= 95:
        r.status = WARN
        r.summary = "No throttling, but the CPU reached {:.0f} C.".format(max(temps))
        r.rec("Improve cooling; sustained temperatures above 95 C shorten component life.")
    else:
        r.status, r.summary = PASS, "Stable under {} s of full load (change {:+.1f}%{}).".format(
            secs, -drop, ", max {:.0f} C".format(max(temps)) if temps else "")
    return r


def governor(ctx):
    r = TestResult(PASS)
    probs = []
    govs, capped = {}, []
    for cpu in sorted(glob.glob("/sys/devices/system/cpu/cpu[0-9]*/cpufreq")):
        g = read(cpu + "/scaling_governor")
        govs[g] = govs.get(g, 0) + 1
        mx, hw = read(cpu + "/scaling_max_freq"), read(cpu + "/cpuinfo_max_freq")
        if mx.isdigit() and hw.isdigit() and int(mx) < int(hw) * 0.95:
            capped.append(cpu.split("/")[-2])
    ctx.set_progress(1)
    if not govs:
        return TestResult(INFO, "This system does not expose CPU frequency scaling (common in virtual machines).")
    r.d("Governors in use: {}", ", ".join("{} x{}".format(k or "?", v) for k, v in govs.items()))
    r.d("Driver: {}", read("/sys/devices/system/cpu/cpu0/cpufreq/scaling_driver") or "?")
    epp = read("/sys/devices/system/cpu/cpu0/cpufreq/energy_performance_preference")
    if epp:
        r.d("Energy/performance preference: {}", epp)
    no_turbo = read("/sys/devices/system/cpu/intel_pstate/no_turbo")
    boost = read("/sys/devices/system/cpu/cpufreq/boost")
    if no_turbo == "1" or boost == "0":
        probs.append("turbo/boost is disabled")
    r.d("Turbo/boost: {}", "disabled" if (no_turbo == "1" or boost == "0") else "enabled/available")
    if capped:
        probs.append("maximum frequency is capped below hardware max on {} CPU(s)".format(len(capped)))
    if "powersave" in govs and read("/sys/devices/system/cpu/cpu0/cpufreq/scaling_driver") == "acpi-cpufreq":
        probs.append("the 'powersave' governor with acpi-cpufreq pins the CPU at its lowest clock")
    if probs:
        r.status = WARN
        r.summary = "CPU frequency is being limited: " + "; ".join(probs) + "."
        r.rec("Use Repair Toolbox > Reset CPU Frequency Limits to restore the full clock range.")
    else:
        r.summary = "Frequency scaling is healthy: full clock range and boost available."
    return r


def bench(ctx):
    def measure(n, secs):
        stop = MP.Event()
        counter = MP.Value("q", 0)
        ps = [MP.Process(target=workers.load_worker, args=(c, stop, counter), daemon=True) for c in range(n)]
        for p in ps:
            p.start()
        time.sleep(0.5)
        with counter.get_lock():
            start_v = counter.value
        t = time.time()
        try:
            ctx.sleep(secs)
        finally:
            with counter.get_lock():
                v = counter.value - start_v
            stop.set()
            for p in ps:
                p.join(3)
        return v / (time.time() - t) * 10

    ctx.log("Single-core run...")
    single = measure(1, 5)
    ctx.set_progress(0.45)
    ctx.log("All-core run ({} processes)...".format(NCPU))
    multi = measure(NCPU, 6)
    ctx.set_progress(1)
    ratio = multi / single if single else 0
    r = TestResult(INFO, "Single-core {:.0f} pts, multi-core {:.0f} pts, scaling x{:.1f} across {} threads.".format(single, multi, ratio, NCPU))
    r.d("Single-core score: {:.0f}", single)
    r.d("Multi-core score:  {:.0f}", multi)
    r.d("Scaling factor:    x{:.2f}", ratio)
    if hardware.system.cores > 2 and ratio < max(1.5, hardware.system.cores * 0.45):
        r.status = WARN
        r.rec("Multi-core scaling is poor. Check thermal throttling, CPU frequency limits and power settings.")
    return r


def hw_errors(ctx):
    r = TestResult()
    lines = []
    if which("journalctl"):
        out = capture(["journalctl", "-k", "--since", "30 days ago", "--no-pager", "-o", "short-iso"], timeout=60)
    else:
        out = capture(["dmesg"])
    pat = re.compile(r"(mce:|machine check|hardware error|\[Hardware Error\]|EDAC .*(CE|UE)|corrected error|uncorrectable)", re.I)
    for line in out.splitlines():
        if pat.search(line):
            lines.append(line.strip())
    ce = ue = 0
    for mc in glob.glob("/sys/devices/system/edac/mc/mc*"):
        ce += int(read(mc + "/ce_count", "0") or 0)
        ue += int(read(mc + "/ue_count", "0") or 0)
    ctx.set_progress(1)
    fatal = [l for l in lines if re.search(r"(fatal|uncorrect|panic| UE )", l, re.I)] or ([] if ue == 0 else ["EDAC UE"])
    r.d("Kernel hardware-error messages (30 days): {}", len(lines))
    r.d("EDAC memory-controller counters: {} corrected, {} uncorrected{}", ce, ue,
        "" if glob.glob("/sys/devices/system/edac/mc/mc*") else " (EDAC driver not loaded)")
    for l in lines[-15:]:
        r.d("  " + l[:160])
    if not lines and ue == 0 and ce == 0:
        r.status, r.summary = PASS, "No machine-check or hardware errors logged."
    elif fatal or ue:
        r.status = FAIL
        r.summary = "Uncorrectable/fatal hardware errors were logged."
        r.rec("Fatal machine-check errors point to CPU, RAM or motherboard instability. Remove overclocks/XMP, run the Memory Bench, update the BIOS.")
    else:
        r.status = WARN if (len(lines) + ce) > 10 else INFO
        r.summary = "{} corrected hardware error(s) logged; hardware recovered from them.".format(len(lines) + ce)
        if r.status == WARN:
            r.rec("Frequent corrected errors often come from PCIe link issues (reseat GPU/NVMe) or marginal RAM/CPU stability.")
    return r


def crypto_kat(ctx):
    res = []
    ok = hashlib.sha256(b"abc").hexdigest() == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"
    res.append("SHA-256 NIST vector (\"abc\"): " + ("correct" if ok else "WRONG"))
    ok3 = hashlib.sha3_256(b"abc").hexdigest() == "3a985da74fe225b2045c172d6bd390bd855f086e3e9d525b46bfe24511431532"
    res.append("SHA3-256 NIST vector (\"abc\"): " + ("correct" if ok3 else "WRONG"))
    aes_ok = None
    if which("openssl"):
        try:
            p = subprocess.run(["openssl", "enc", "-aes-128-ecb", "-nopad", "-K", "000102030405060708090a0b0c0d0e0f"],
                               input=bytes.fromhex("00112233445566778899aabbccddeeff"), capture_output=True, timeout=10)
            aes_ok = p.stdout.hex() == "69c4e0d86a7b0430d8cdb78070b4c55a"
            res.append("AES-128 FIPS-197 vector (via OpenSSL / AES-NI): " + ("correct" if aes_ok else "WRONG"))
        except (OSError, subprocess.SubprocessError):
            pass
    else:
        res.append("AES-128 vector: skipped (openssl not installed)")
    for s in res:
        ctx.log(s)
    r = _torture(ctx, "crypto", "1 MB hashed with SHA-256, SHA3-256 and BLAKE2b per round")
    r.details[0:0] = res
    if not ok or not ok3 or aes_ok is False:
        r.status = FAIL
        r.summary = "Official test vectors produced wrong output. " + r.summary
        r.rec("Hashing/encryption returned incorrect results. Reset BIOS to defaults and update it; if it persists the CPU is faulty.")
    return r


def build():
    T = TestDef
    return [
        T("cpu.id", "CPU", "CPU Identification & Feature Check", "~1 s",
          "Reads the processor's identity, core/thread layout, clock, cache sizes and instruction-set extensions (SSE, AVX, AES, virtualization...) from the kernel, and checks whether any CPUs are offline.",
          "Read-only. Nothing is stressed or changed.",
          "Your baseline. Fewer cores than the spec sheet means some are disabled (BIOS, or kernel options like nosmt/maxcpus).", identify),
        T("cpu.int", "CPU", "Integer ALU Torture Test", "Torture time",
          "Runs self-checking 64-bit integer arithmetic (add, multiply, divide, shift, rotate, XOR) in one process pinned to each logical CPU at once. Every result is checked (quotient x divisor + remainder must equal the original) and every core must reach exactly the same checksum as a reference run.",
          "Safe, full-load computation like a game or video encode. Press Stop at any time.",
          "Any mismatch is a hard error: the CPU (or an unstable overclock/undervolt, or weak power delivery) produced a wrong answer.",
          lambda c: _torture(c, "int", "20k-step integer passes")),
        T("cpu.fpu", "CPU", "Floating-Point Precision Test", "Torture time",
          "Exercises the floating-point unit with identities that have exact answers (sqrt of a square, sin^2+cos^2=1, exp(log(x))=x) and the Basel series, which must converge to pi^2/6. Results must be bit-identical on every core.",
          "Safe, full-load computation.",
          "A core whose answers differ from the others has an FPU fault or is unstable at its current clock/voltage.",
          lambda c: _torture(c, "fp", "20k-step FPU passes")),
        T("cpu.prime", "CPU", "Prime Number Sieve Stress", "Torture time",
          "Each core repeatedly counts every prime below 10,000,000 with the Sieve of Eratosthenes. The answer must be exactly 664,579 every time.",
          "Safe, full-load computation.",
          "A wrong prime count means the CPU or its cache returned bad data under load.",
          lambda c: _torture(c, "prime", "sieves of 10M")),
        T("cpu.ll", "CPU", "Mersenne Lucas-Lehmer Torture Test", "Torture time",
          "The classic prime-hunting torture test: Lucas-Lehmer primality tests on Mersenne numbers (2^p - 1) with thousands of digits. 2^3217-1 is a known prime and 2^1201-1 is known composite, so every verdict is checked against mathematical fact.",
          "Safe, but one of the hottest workloads.",
          "A wrong verdict means the CPU made a computational error.",
          lambda c: _torture(c, "ll", "Lucas-Lehmer tests")),
        T("cpu.linpack", "CPU", "Linear Algebra Solver (Linpack-style)", "Torture time",
          "Solves a 100x100 system of linear equations whose answer is known (every unknown = 1) on every core with Gaussian elimination, checking accuracy and bit-identical results across cores.",
          "Safe, full-load computation.",
          "Errors or core-to-core differences point to FPU or cache instability.",
          lambda c: _torture(c, "linpack", "100x100 solves")),
        T("cpu.crypto", "CPU", "Cryptographic Engine Test (SHA / AES)", "Torture time",
          "Checks hashing (SHA-256, SHA3-256) and, through OpenSSL, the hardware AES engine against official NIST test vectors, then hashes data on every core repeatedly and compares each result to a reference.",
          "Safe. No real data is encrypted or changed.",
          "A failed vector means the crypto instructions give wrong output, which would corrupt encrypted disks (LUKS), TLS and archives.",
          crypto_kat),
        T("cpu.cores", "CPU", "Per-Core Performance Consistency", "~5-30 s",
          "Runs an identical workload on each logical CPU one at a time and times it.",
          "Safe; one core is loaded at a time.",
          "Hybrid CPUs have slower efficiency cores, so two speed groups are normal. One core much slower than its siblings suggests a problem.",
          per_core),
        T("cpu.sustain", "CPU", "Sustained Load & Thermal Throttle Test", "Sustained time",
          "Loads every core for the sustained-load duration, sampling throughput, real clock speed and CPU temperature (k10temp/coretemp sensors) every 2 seconds, and compares the start with the end.",
          "Safe. CPUs protect themselves by throttling; this test measures whether that happens.",
          "A throughput drop above ~15% means thermal or power throttling: check cooler, paste, fans, dust and frequency limits.",
          sustained),
        T("cpu.gov", "CPU", "Frequency Scaling & Boost Check", "~1 s",
          "Inspects the kernel's CPU frequency settings: governor, driver, energy preference, turbo/boost state and whether the maximum frequency has been capped below what the hardware supports.",
          "Read-only.",
          "Capped frequencies or disabled boost leave performance on the table; fix with Repair Toolbox > Reset CPU Frequency Limits.",
          governor),
        T("cpu.bench", "CPU", "Single & Multi-Core Benchmark", "~12 s",
          "Measures how much mixed integer + floating-point work the CPU completes per second on one core and on all cores, and the scaling factor.",
          "Safe.",
          "Compare the same machine over time or before/after a repair. Scores are Nuts & Bolts points.",
          bench),
        T("cpu.mce", "CPU", "Hardware Error Log Review (MCE / EDAC)", "~2 s",
          "Searches the last 30 days of the kernel log for machine-check exceptions and hardware errors, and reads the EDAC memory-controller error counters.",
          "Read-only.",
          "Corrected errors mean the hardware caught a problem; a few are tolerable, many signal instability. Uncorrectable errors point to CPU, RAM or motherboard faults.",
          hw_errors),
    ]
