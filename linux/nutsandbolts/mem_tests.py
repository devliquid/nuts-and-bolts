"""Memory bench for Linux: pattern tests on a reserved block of free RAM."""
import array
import ctypes
import ctypes.util
import glob
import mmap
import os
import re
import threading
import time
from concurrent.futures import ThreadPoolExecutor

from . import hardware
from .core import TestDef, TestResult, PASS, INFO, WARN, FAIL, read, which, capture, fmt_bytes

_libc = ctypes.CDLL(ctypes.util.find_library("c") or None, use_errno=True)
_libc.memset.argtypes = [ctypes.c_void_p, ctypes.c_int, ctypes.c_size_t]
_libc.memset.restype = ctypes.c_void_p
_libc.memcmp.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t]
_libc.memcmp.restype = ctypes.c_int
_libc.memmove.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t]
_libc.memmove.restype = ctypes.c_void_p
_libc.mlock.argtypes = [ctypes.c_void_p, ctypes.c_size_t]
_libc.munlock.argtypes = [ctypes.c_void_p, ctypes.c_size_t]

CH = 160 * 64 * 1024          # 10 MiB chunk: multiple of 160 B (mod-20) and 512 B (walking bits)
WORDS = CH // 8
M64 = (1 << 64) - 1
THREADS = max(1, os.cpu_count() or 1)


class Arena:
    buf = None
    addr = 0
    size = 0
    locked = False

    @classmethod
    def ensure(cls, ctx):
        if cls.buf is not None:
            return
        m = re.search(r"^MemAvailable:\s*(\d+)", read("/proc/meminfo"), re.M)
        avail = int(m.group(1)) * 1024 if m else 1 << 30
        want = avail * max(5, min(90, ctx.opt.mem_percent)) // 100
        if avail - want < (1 << 30):
            want = avail - (1 << 30)
        want = max(want, CH * 4) // CH * CH
        while want >= CH * 4:
            try:
                cls.buf = mmap.mmap(-1, want, flags=mmap.MAP_PRIVATE | mmap.MAP_ANONYMOUS)
                break
            except (OSError, ValueError):
                want = want * 3 // 4 // CH * CH
        if cls.buf is None:
            raise MemoryError("Could not reserve RAM for testing")
        cls.size = want
        cls._cref = ctypes.c_char.from_buffer(cls.buf)
        cls.addr = ctypes.addressof(cls._cref)
        cls.locked = _libc.mlock(cls.addr, want) == 0
        ctx.log("Reserved {} of RAM for testing ({}% of {} free){}".format(
            fmt_bytes(want, True), ctx.opt.mem_percent, fmt_bytes(avail, True),
            ", locked into physical memory." if cls.locked else "."))

    @classmethod
    def release(cls):
        if cls.buf is not None:
            if cls.locked:
                _libc.munlock(cls.addr, cls.size)
            cls.addr = 0
            cls._cref = None  # drop the exported pointer so the mapping can be closed
            try:
                cls.buf.close()
            except BufferError:
                pass
            cls.buf = None
            cls.size = 0

    @classmethod
    def chunks(cls):
        return cls.size // CH


class Errors:
    def __init__(self):
        self.count = 0
        self.bits = 0
        self.samples = []
        self.lock = threading.Lock()

    def record(self, chunk_index, expected):
        """Locate exact differing words in a failed chunk."""
        off = chunk_index * CH
        got = array.array("Q", Arena.buf[off:off + CH])
        exp = array.array("Q", expected)
        n = 0
        with self.lock:
            for i in range(WORDS):
                if got[i] != exp[i]:
                    n += 1
                    self.bits |= got[i] ^ exp[i]
                    if len(self.samples) < 40:
                        self.samples.append("addr 0x{:012X}  expected {:016X}  read {:016X}  bad bits {:016X}".format(
                            Arena.addr + off + i * 8, exp[i], got[i], got[i] ^ exp[i]))
            self.count += n


def _block(words):
    a = array.array("Q", words)
    reps = WORDS // len(a)
    return (a * reps).tobytes()


def _ref_ptr(b):
    """Keep a ctypes buffer alive for a bytes pattern; returns (holder, address)."""
    holder = ctypes.create_string_buffer(b, len(b))
    return holder, ctypes.addressof(holder)


def _parallel(ctx, step, steps, fn, label, order=None):
    ctx.check()
    ctx.sub = label
    n = Arena.chunks()
    idx = list(range(n)) if order is None else order
    done = [0]
    lock = threading.Lock()

    def work(i):
        if ctx.cancelled:
            return
        fn(i)
        with lock:
            done[0] += 1
            ctx.set_progress((step + done[0] / n) / steps)

    with ThreadPoolExecutor(THREADS) as ex:
        list(ex.map(work, idx))
    ctx.check()


def _fill(ctx, step, steps, pattern_bytes, label):
    h, p = _ref_ptr(pattern_bytes)
    _parallel(ctx, step, steps, lambda i: _libc.memmove(Arena.addr + i * CH, p, CH), label)


def _verify(ctx, step, steps, pattern_bytes, err, label):
    h, p = _ref_ptr(pattern_bytes)

    def f(i):
        if _libc.memcmp(Arena.addr + i * CH, p, CH) != 0:
            err.record(i, pattern_bytes)
    _parallel(ctx, step, steps, f, label)


def _const(byte):
    return bytes([byte]) * CH


def _finish(ctx, err, msg):
    r = TestResult()
    r.d("Tested: {} ({:,} 64-bit words)", fmt_bytes(Arena.size, True), Arena.size // 8)
    if err.count == 0:
        r.status, r.summary = PASS, "{} No errors in {}.".format(msg, fmt_bytes(Arena.size, True))
    else:
        r.status = FAIL
        r.summary = "{:,} memory errors detected!".format(err.count)
        r.d("Failing bit positions: {}", ", ".join(str(b) for b in range(64) if (err.bits >> b) & 1))
        for s in err.samples:
            r.d("  " + s)
        r.rec("Memory errors mean data corruption. Reset memory to default speed (disable XMP/EXPO), then test one stick at a time "
              "to find the bad module. Reseat modules and clean the contacts; replace any stick that fails consistently.")
        ctx.log("{:,} errors found.".format(err.count), "bad")
    return r


# ----------------------------------------------------------------------------- tests

def walking(ctx):
    err = Errors()
    w1 = _block([1 << i for i in range(64)])
    w0 = _block([M64 ^ (1 << i) for i in range(64)])
    wr = _block([(1 << 63) >> i for i in range(64)])
    for k, (pat, nm) in enumerate(((w1, "walking 1s"), (w0, "walking 0s"), (wr, "reverse walk"))):
        _fill(ctx, 2 * k, 6, pat, nm + " write")
        _verify(ctx, 2 * k + 1, 6, pat, err, nm + " verify")
    return _finish(ctx, err, "All 64 data lines toggle correctly.")


def own_address(ctx):
    err = Errors()
    for k, inv in enumerate((False, True)):
        def pat(i, inv=inv):
            base = (Arena.addr + i * CH) // 8
            if inv:
                return array.array("Q", range(M64 - base, M64 - base - WORDS, -1)).tobytes()
            return array.array("Q", range(base, base + WORDS)).tobytes()

        def w(i):
            b = pat(i)
            h, p = _ref_ptr(b)
            _libc.memmove(Arena.addr + i * CH, p, CH)

        def v(i):
            b = pat(i)
            h, p = _ref_ptr(b)
            if _libc.memcmp(Arena.addr + i * CH, p, CH) != 0:
                err.record(i, b)
        _parallel(ctx, 2 * k, 4, w, ("inverted " if inv else "") + "address write")
        _parallel(ctx, 2 * k + 1, 4, v, ("inverted " if inv else "") + "address verify")
    return _finish(ctx, err, "Every address maps to a unique cell.")


def solid(ctx):
    err = Errors()
    for k, b in enumerate((0x00, 0xFF)):
        pat = _const(b)
        _parallel(ctx, 2 * k, 4, lambda i, b=b: _libc.memset(Arena.addr + i * CH, b, CH), "fill 0x%02X" % b)
        _verify(ctx, 2 * k + 1, 4, pat, err, "verify 0x%02X" % b)
    return _finish(ctx, err, "All cells hold 0 and 1.")


def checker(ctx):
    err = Errors()
    a, b = 0xAAAAAAAAAAAAAAAA, 0x5555555555555555
    for k, words in enumerate(([a, b], [b, a])):
        pat = _block(words)
        _fill(ctx, 2 * k, 4, pat, "checkerboard write")
        _verify(ctx, 2 * k + 1, 4, pat, err, "checkerboard verify")
    return _finish(ctx, err, "No coupling faults between neighbouring cells.")


def march(ctx):
    err = Errors()
    steps, s = 12, 0
    n = Arena.chunks()
    up, down = list(range(n)), list(range(n - 1, -1, -1))
    for bg in (0, 0x3C3C3C3CC3C3C3C3):
        p0, p1 = _block([bg]), _block([M64 ^ bg])
        h0, a0 = _ref_ptr(p0)
        h1, a1 = _ref_ptr(p1)

        def rw(i, ra, rb, wa):
            if ra is not None and _libc.memcmp(Arena.addr + i * CH, ra, CH) != 0:
                err.record(i, rb)
            if wa is not None:
                _libc.memmove(Arena.addr + i * CH, wa, CH)
        for order, ra, rb, wa, nm in ((up, None, None, a0, "M0 up(w0)"), (up, a0, p0, a1, "M1 up(r0,w1)"),
                                      (up, a1, p1, a0, "M2 up(r1,w0)"), (down, a0, p0, a1, "M3 down(r0,w1)"),
                                      (down, a1, p1, a0, "M4 down(r1,w0)"), (up, a0, p0, None, "M5 (r0)")):
            _parallel(ctx, s, steps, lambda i, ra=ra, rb=rb, wa=wa: rw(i, ra, rb, wa), nm, order)
            s += 1
    return _finish(ctx, err, "March C- completed with both background patterns.")


def random_pattern(ctx):
    err = Errors()
    for k in range(2):
        pat = os.urandom(CH)
        _fill(ctx, 2 * k, 4, pat, "random write")
        _verify(ctx, 2 * k + 1, 4, pat, err, "random verify")
    return _finish(ctx, err, "Random data stored and read back exactly.")


def block_move(ctx):
    err = Errors()
    n = Arena.chunks()
    half = n // 2
    for k in range(2):
        pat = os.urandom(CH)
        h, p = _ref_ptr(pat)
        src, dst = (0, half) if k == 0 else (half, 0)

        def mv(i):
            _libc.memmove(Arena.addr + (src + i) * CH, p, CH)
            _libc.memmove(Arena.addr + (dst + i) * CH, Arena.addr + (src + i) * CH, CH)

        def vf(i):
            if _libc.memcmp(Arena.addr + (dst + i) * CH, p, CH) != 0:
                err.record(dst + i, pat)
        _parallel(ctx, 2 * k, 4, mv, "block move", list(range(half)))
        _parallel(ctx, 2 * k + 1, 4, vf, "block move verify", list(range(half)))
    return _finish(ctx, err, "Burst copies verified in both directions.")


def mod20(ctx):
    err = Errors()
    P = 0x5A5A5A5AA5A5A5A5
    for off in range(20):
        pat = _block([P if i == off else M64 ^ P for i in range(20)])
        _fill(ctx, off * 2, 40, pat, "mod-20 offset %d write" % off)
        _verify(ctx, off * 2 + 1, 40, pat, err, "mod-20 offset %d verify" % off)
    return _finish(ctx, err, "All 20 offsets verified.")


def bit_fade(ctx):
    err = Errors()
    wait = max(5, ctx.opt.bitfade_seconds)
    for k, b in enumerate((0xFF, 0x00)):
        _parallel(ctx, 3 * k, 6, lambda i, b=b: _libc.memset(Arena.addr + i * CH, b, CH), "fill 0x%02X" % b)
        ctx.log("Letting memory sit idle for {} s...".format(wait))
        ctx.sub = "fading"
        for s in range(wait):
            ctx.sleep(1)
            ctx.set_progress((3 * k + 1 + (s + 1) / wait) / 6)
        _verify(ctx, 3 * k + 2, 6, _const(b), err, "verify 0x%02X" % b)
    return _finish(ctx, err, "All cells retained their charge for {} s.".format(wait))


def bandwidth(ctx):
    Arena.ensure(ctx)
    gb = Arena.size / 1e9
    n = Arena.chunks()
    half = n // 2

    def timed(step, fn, label, order=None):
        t = time.perf_counter()
        _parallel(ctx, step, 3, fn, label, order)
        return time.perf_counter() - t
    # every chunk gets the same byte, so memcmp of two chunks must read both in full (no early exit)
    tw = timed(0, lambda i: _libc.memset(Arena.addr + i * CH, 0x5A, CH), "write")
    tr = timed(1, lambda i: _libc.memcmp(Arena.addr + i * CH, Arena.addr + (i + half) * CH, CH), "read", list(range(half)))
    tc = timed(2, lambda i: _libc.memmove(Arena.addr + (i + half) * CH, Arena.addr + i * CH, CH), "copy", list(range(half)))
    gb_read = 2 * half * CH / 1e9
    r = TestResult(INFO, "Read {:.1f} GB/s, write {:.1f} GB/s, copy {:.1f} GB/s.".format(gb_read / tr, gb / tw, (gb / 2) / tc))
    r.d("Read:  {:.1f} GB/s", gb_read / tr)
    r.d("Write: {:.1f} GB/s", gb / tw)
    r.d("Copy:  {:.1f} GB/s (bytes copied per second)", (gb / 2) / tc)
    r.d("Test block: {}, {} threads", fmt_bytes(Arena.size, True), THREADS)
    return r


def inventory(ctx):
    r = TestResult(INFO)
    mods = hardware.dimm_list()
    ctx.set_progress(1)
    m = re.search(r"^MemTotal:\s*(\d+)", read("/proc/meminfo"), re.M)
    a = re.search(r"^MemAvailable:\s*(\d+)", read("/proc/meminfo"), re.M)
    total = int(m.group(1)) * 1024 if m else 0
    avail = int(a.group(1)) * 1024 if a else 0
    if not mods:
        r.summary = "{} usable; module details need root and dmidecode.".format(fmt_bytes(total, True))
        r.d("Usable memory: {}, free now {}", fmt_bytes(total, True), fmt_bytes(avail, True))
        r.rec("Run Nuts & Bolts as root with 'dmidecode' installed to list individual memory modules.")
        return r
    speeds, sizes, under = set(), set(), False
    for f in mods:
        rated = f.get("Speed", "?")
        cfg = f.get("Configured Memory Speed", f.get("Configured Clock Speed", "?"))
        speeds.add(cfg)
        sizes.add(f.get("Size"))
        rm, cm = re.match(r"(\d+)", rated), re.match(r"(\d+)", cfg)
        if rm and cm and int(cm.group(1)) < int(rm.group(1)) * 0.9:
            under = True
        r.d("{:<16} {:>9}  {}  {} {}  rated {}, running {}", f.get("Locator", "?"), f.get("Size", "?"), f.get("Type", "?"),
            f.get("Manufacturer", ""), f.get("Part Number", ""), rated, cfg)
    r.d("Usable memory: {}, free now {}", fmt_bytes(total, True), fmt_bytes(avail, True))
    r.summary = "{} module(s), {} usable.".format(len(mods), fmt_bytes(total, True))
    notes = []
    if under:
        notes.append("RAM runs below its rated speed - enable XMP/EXPO in BIOS for full performance (only after the tests pass at default speed).")
    if len(speeds) > 1:
        notes.append("Modules are running at different speeds - mixed kits can be unstable.")
    if len(sizes) > 1:
        notes.append("Modules of different sizes are installed; this can disable dual-channel mode on some boards.")
    if len(mods) == 1:
        notes.append("Only one module is installed - a matching second module would enable dual-channel.")
    if notes:
        r.rec(" ".join(notes))
        for n in notes:
            r.d("Note: " + n)
    return r


def edac(ctx):
    r = TestResult()
    mcs = glob.glob("/sys/devices/system/edac/mc/mc*")
    ce = sum(int(read(m + "/ce_count", "0") or 0) for m in mcs)
    ue = sum(int(read(m + "/ue_count", "0") or 0) for m in mcs)
    memtest = glob.glob("/boot/memtest*") + glob.glob("/boot/efi/EFI/memtest*")
    ctx.set_progress(1)
    r.d("EDAC memory controllers: {}", len(mcs) or "none (non-ECC RAM, or the EDAC driver is not loaded)")
    r.d("Corrected errors: {}   Uncorrected errors: {}", ce, ue)
    r.d("memtest86+ boot-time tester installed: {}", "yes (" + ", ".join(memtest) + ")" if memtest else "no")
    if ue:
        r.status, r.summary = FAIL, "{} uncorrectable memory error(s) recorded by the memory controller.".format(ue)
        r.rec("Uncorrectable ECC errors mean failing RAM. Identify the DIMM from the EDAC csrow/dimm labels and replace it.")
    elif ce:
        r.status, r.summary = WARN, "{} corrected memory error(s) recorded - ECC is masking a weak module.".format(ce)
        r.rec("Corrected ECC errors are early warnings. Reseat RAM and watch whether the count keeps rising.")
    elif mcs:
        r.status, r.summary = PASS, "ECC memory controller reports zero errors."
    else:
        r.status, r.summary = INFO, "No ECC error counters available (normal for consumer non-ECC RAM)."
    if not memtest:
        r.rec((r.recommendation + " " if r.recommendation else "") +
              "For a full test of ALL RAM, install memtest86+ (Repair Toolbox > Install Diagnostic Tools) and boot it from the GRUB menu.")
    return r


def _wrap(fn):
    def run(ctx):
        Arena.ensure(ctx)
        results = []
        for p in range(max(1, ctx.opt.mem_passes)):
            if ctx.opt.mem_passes > 1:
                ctx.log("Pass {} of {}".format(p + 1, ctx.opt.mem_passes))
            results.append(fn(ctx))
        worst = next((x for x in results if x.status == FAIL), results[-1])
        if len(results) > 1:
            worst.details.insert(0, "{} passes run, {} failed".format(len(results), sum(1 for x in results if x.status == FAIL)))
        return worst
    return run


SAFE = ("Safe and non-destructive: only memory that Nuts & Bolts itself reserved is written, so no other program's data is touched. "
        "At least 1 GB is always left free so the PC stays responsive.")
NOTE = (" Any error means data corruption is possible. Programs running inside Linux cannot reach memory the kernel is using; "
        "for full coverage also boot memtest86+.")


def _m(id, name, est, what, reading, fn):
    return TestDef(id, "Memory", name, est, what + " Runs on a block of free RAM (size set by 'RAM to test') using every CPU core in parallel.",
                   SAFE, reading + NOTE, _wrap(fn))


def build():
    return [
        TestDef("mem.inv", "Memory", "Memory Module Inventory", "~1 s",
                "Reads the SMBIOS tables (dmidecode) to list every installed memory stick: slot, size, type, manufacturer, part number, rated and configured speed.",
                "Read-only.", "Configured speed below rated means XMP/EXPO is off. Mixed sizes or speeds can cause instability.", inventory),
        _m("mem.walk", "Data Bus Walking 1s / 0s", "~5-20 s", "Walks a single 1-bit (then a single 0-bit) through all 64 bit positions of every word and reads it back.",
           "Detects stuck or shorted data lines.", walking),
        _m("mem.addr", "Address Line Test (Own Address)", "~20-90 s", "Writes every memory word with its own address, reads all back, then repeats with the inverted address.",
           "If two addresses hit the same physical cell (a broken address line), one overwrites the other and the test catches it.", own_address),
        _m("mem.solid", "Solid Bits (all 0 / all 1)", "~5-15 s", "Fills the test area with all zeros, verifies, then all ones.",
           "Finds cells that cannot hold a 0 or a 1 at all.", solid),
        _m("mem.checker", "Checkerboard Pattern", "~5-15 s", "Fills memory with alternating 1010.../0101... words, verifies, then swaps them.",
           "Catches coupling faults where charge leaks between neighbouring cells.", checker),
        _m("mem.march", "March C- Algorithm", "~20-60 s", "The industry-standard six-element march test (w0; r0,w1 up; r1,w0 up; r0,w1 down; r1,w0 down; r0) with two background patterns.",
           "Proven to catch stuck-at, transition, address-decoder and most coupling faults.", march),
        _m("mem.random", "Random Pattern Test", "~10-20 s", "Fills memory with random data, verifies every word, then repeats with new random data.",
           "Random data exercises bit combinations fixed patterns miss.", random_pattern),
        _m("mem.move", "Block Move Test", "~10-20 s", "Copies large patterned blocks from one half of the test area to the other and back, then verifies the copies.",
           "Stresses the memory controller with burst transfers; errors often mean timing/voltage problems.", block_move),
        _m("mem.mod20", "Modulo-20 Pattern Test", "~30-90 s", "Writes a pattern into every 20th word and its inverse elsewhere, verifies, and shifts the offset through all 20 positions.",
           "Catches faults that only appear when neighbouring words are rewritten.", mod20),
        _m("mem.fade", "Bit Fade (Retention) Test", "Fade wait x2", "Fills memory with all 1s, lets it sit idle, verifies; then repeats with all 0s.",
           "Weak DRAM cells that slowly lose charge only fail after sitting idle.", bit_fade),
        TestDef("mem.bw", "Memory", "Memory Bandwidth Benchmark", "~5 s",
                "Measures how fast the memory system can write, read and copy data using all CPU cores.",
                "Safe - uses the same reserved test block.",
                "DDR4 dual-channel is typically 20-45 GB/s, DDR5 40-90 GB/s. About half of that suggests single-channel operation.", bandwidth),
        TestDef("mem.edac", "Memory", "ECC Error Counters & Boot-Test Check", "~1 s",
                "Reads the kernel's EDAC memory-controller counters (ECC corrected/uncorrected errors) and checks whether the memtest86+ boot-time tester is installed.",
                "Read-only.",
                "Any uncorrected error means failing RAM. memtest86+ tests ALL memory before Linux loads.", edac),
    ]
