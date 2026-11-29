"""CPU kernels that run inside worker processes (one per logical CPU). Kept import-light for fast spawning."""
import hashlib
import math
import os
import time

M64 = (1 << 64) - 1
LL_PRIME = (521, 607, 1279, 2203, 2281, 3217)
LL_COMPOSITE = (509, 523, 1201)
LL_ALL = [(p, True) for p in LL_PRIME] + [(p, False) for p in LL_COMPOSITE]


def pin(core):
    try:
        os.sched_setaffinity(0, {core})
    except (AttributeError, OSError, ValueError):
        pass


def int_kernel(iters):
    """Mixed 64-bit integer work; every step is self-checked. Returns (checksum, errors)."""
    a = 0x9E3779B97F4A7C15
    h = 1469598103934665603
    err = 0
    for _ in range(iters):
        a ^= (a << 13) & M64
        a ^= a >> 7
        a ^= (a << 17) & M64
        b = a | 1
        m = (a * b) & M64
        d = (b % 65521) + 1
        q, r = divmod(a, d)
        if q * d + r != a:
            err += 1
        rot = ((a << 23) | (a >> 41)) & M64
        if (((rot >> 23) | (rot << 41)) & M64) != a:
            err += 1
        h = ((h ^ m ^ q ^ rot) * 1099511628211) & M64
    return h, err


def fp_kernel(n):
    """Floating-point identities with known answers plus the Basel series. Returns (value, errors)."""
    err = 0
    acc = 0.0
    for i in range(1, n + 1):
        x = i * 0.001
        if abs(math.sqrt(x * x) - x) > 1e-12 * x:
            err += 1
        s, c = math.sin(x), math.cos(x)
        if abs(s * s + c * c - 1.0) > 1e-12:
            err += 1
        if abs(math.exp(math.log(x + 1.0)) - (x + 1.0)) > 1e-9 * (x + 1.0):
            err += 1
        acc += 1.0 / (float(i) * i)
    nn = float(n)
    expect = math.pi ** 2 / 6 - 1 / nn + 1 / (2 * nn * nn) - 1 / (6 * nn ** 3)
    if abs(acc - expect) > 1e-11:
        err += 1
    return acc, err


def sieve(limit):
    half = limit // 2
    s = bytearray([1]) * half
    s[0] = 0
    i = 1
    while (2 * i + 1) ** 2 < limit:
        if s[i]:
            p = 2 * i + 1
            start = p * p // 2
            s[start::p] = bytes(len(range(start, half, p)))
        i += 1
    return s.count(1) + 1


def lucas_lehmer(p):
    m = (1 << p) - 1
    s = 4
    for _ in range(p - 2):
        s = (s * s - 2) % m
    return s == 0


def linpack(n=100, seed=7):
    x = (seed * 2654435761 + 1) & M64
    a = []
    for i in range(n):
        row = []
        for j in range(n):
            x ^= (x << 13) & M64
            x ^= x >> 7
            x ^= (x << 17) & M64
            row.append((x % 2000000) / 1000000.0 - 1.0)
        a.append(row)
    b = [sum(r) for r in a]
    for k in range(n):
        piv = max(range(k, n), key=lambda i: abs(a[i][k]))
        if a[piv][k] == 0:
            return 1e9, ""
        a[k], a[piv] = a[piv], a[k]
        b[k], b[piv] = b[piv], b[k]
        akk = a[k][k]
        rk = a[k]
        for i in range(k + 1, n):
            ri = a[i]
            f = ri[k] / akk
            if f:
                for j in range(k, n):
                    ri[j] -= f * rk[j]
                b[i] -= f * b[k]
    sol = [0.0] * n
    for i in range(n - 1, -1, -1):
        s = b[i]
        ri = a[i]
        for j in range(i + 1, n):
            s -= ri[j] * sol[j]
        sol[i] = s / ri[i]
    return max(abs(v - 1.0) for v in sol), "".join(v.hex() for v in sol[:16])


_DATA = None


def crypto_round():
    global _DATA
    if _DATA is None:
        _DATA = hashlib.shake_256(b"nuts-and-bolts").digest(1 << 20)
    return hashlib.sha256(_DATA).hexdigest() + hashlib.sha3_256(_DATA).hexdigest() + hashlib.blake2b(_DATA).hexdigest()


def run_kind(kind, core, rnd):
    """One self-checking round. Returns (comparable_result, internal_errors)."""
    if kind == "int":
        return int_kernel(20000)
    if kind == "fp":
        v, e = fp_kernel(20000)
        return v.hex(), e
    if kind == "prime":
        return sieve(10000000), 0
    if kind == "ll":
        p, expect = LL_ALL[(core + rnd) % len(LL_ALL)]
        return (lucas_lehmer(p) == expect), 0
    if kind == "linpack":
        err, chk = linpack()
        return chk, (1 if err > 1e-8 else 0)
    if kind == "crypto":
        return crypto_round(), 0
    raise ValueError(kind)


def reference(kind):
    if kind == "prime":
        return 664579
    if kind == "ll":
        return True
    return run_kind(kind, 0, 0)[0]


def torture_worker(kind, core, seconds, stop, queue, ref):
    pin(core)
    rounds = errs = 0
    deadline = time.time() + seconds
    try:
        while time.time() < deadline and not stop.is_set():
            val, e = run_kind(kind, core, rounds)
            if val != ref:
                e += 1
            errs += e
            rounds += 1
    except Exception as ex:  # report, never hang the parent
        queue.put((core, rounds, errs + 1, repr(ex)))
        return
    queue.put((core, rounds, errs, ""))


def load_worker(core, stop, counter):
    pin(core)
    while not stop.is_set():
        int_kernel(3000)
        fp_kernel(300)
        with counter.get_lock():
            counter.value += 1


def percore_worker(n, queue):
    times = []
    for c in range(n):
        pin(c)
        best = 1e9
        for _ in range(3):
            t = time.perf_counter()
            int_kernel(60000)
            best = min(best, time.perf_counter() - t)
        times.append(best * 1000)
    queue.put(times)
