"""Shared framework: results, test context, job lock, command runner, formatting."""
import os
import shutil
import subprocess
import threading
import time
import datetime

PASS, INFO, WARN, FAIL, SKIP, ERROR, STOPPED, PENDING, RUNNING = (
    "PASS", "INFO", "WARN", "FAIL", "SKIP", "ERROR", "STOPPED", "PENDING", "RUNNING")
SEVERITY = {FAIL: 5, ERROR: 4, WARN: 3, INFO: 1, PASS: 0, SKIP: 0, STOPPED: 0, PENDING: 0, RUNNING: 0}


class Cancelled(Exception):
    pass


class TestResult:
    def __init__(self, status=PENDING, summary=""):
        self.status = status
        self.summary = summary
        self.details = []
        self.recommendation = ""
        self.test_id = self.name = self.category = self.target = self.what = ""
        self.started = datetime.datetime.now()
        self.duration = 0.0

    def d(self, text, *args):
        self.details.append(text.format(*args) if args else text)
        return self

    def rec(self, text):
        self.recommendation = text
        return self


class Options:
    def __init__(self, **kw):
        self.cpu_seconds = 20
        self.sustain_seconds = 60
        self.mem_percent = 50
        self.mem_passes = 1
        self.bitfade_seconds = 30
        self.bench_mb = 512
        self.surface_samples = 2000
        self.write_mb = 512
        self.random_seconds = 10
        for k, v in kw.items():
            setattr(self, k, v)


class Context:
    """Passed to every test: logging, progress, cancellation."""

    def __init__(self, log, cancel, opt, disk=None, volume=None):
        self._log = log
        self.cancel = cancel
        self.opt = opt
        self.disk = disk
        self.volume = volume
        self.progress = 0.0
        self.sub = ""

    def log(self, msg, kind="normal"):
        if self._log:
            self._log(msg, kind)

    def set_progress(self, p):
        self.progress = max(0.0, min(1.0, p))

    @property
    def cancelled(self):
        return self.cancel.is_set()

    def check(self):
        if self.cancel.is_set():
            raise Cancelled()

    def sleep(self, seconds):
        if self.cancel.wait(seconds):
            raise Cancelled()


class TestDef:
    def __init__(self, id, category, name, estimate, what, safety, reading, run,
                 per_disk=False, default_on=True, not_applicable=None):
        self.id, self.category, self.name, self.estimate = id, category, name, estimate
        self.what, self.safety, self.reading, self.run = what, safety, reading, run
        self.per_disk, self.default_on, self.not_applicable = per_disk, default_on, not_applicable


class Session:
    _lock = threading.Lock()
    results = []

    @classmethod
    def add(cls, r):
        with cls._lock:
            cls.results.append(r)

    @classmethod
    def snapshot(cls):
        with cls._lock:
            return list(cls.results)

    @classmethod
    def clear(cls):
        with cls._lock:
            cls.results.clear()


class Jobs:
    _lock = threading.Lock()
    current = ""

    @classmethod
    def try_acquire(cls, name):
        if not cls._lock.acquire(blocking=False):
            return False
        cls.current = name
        return True

    @classmethod
    def release(cls):
        cls.current = ""
        try:
            cls._lock.release()
        except RuntimeError:
            pass

    @classmethod
    def busy(cls):
        return cls._lock.locked()


def which(name):
    return shutil.which(name)


def is_root():
    return hasattr(os, "geteuid") and os.geteuid() == 0


def run(cmd, ctx=None, input_text=None, timeout=None, stream=True):
    """Run a command (list). Streams output to ctx log. Returns (exit_code, output). -1 = not found, -2 = cancelled."""
    try:
        p = subprocess.Popen(cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                             stdin=subprocess.PIPE if input_text is not None else subprocess.DEVNULL,
                             universal_newlines=True, errors="replace",
                             env=dict(os.environ, LC_ALL="C", LANG="C"))
    except (OSError, ValueError) as e:
        if ctx:
            ctx.log("Could not start {}: {}".format(cmd[0], e), "bad")
        return -1, ""
    if input_text is not None:
        try:
            p.stdin.write(input_text)
            p.stdin.close()
        except OSError:
            pass
    out = []

    def reader():
        for line in p.stdout:
            line = line.rstrip()
            out.append(line)
            if ctx and stream and line:
                ctx.log(line, "dim")

    t = threading.Thread(target=reader, daemon=True)
    t.start()
    start = time.time()
    while p.poll() is None:
        if ctx is not None and ctx.cancelled:
            p.kill()
            ctx.log("Stopped by user.", "warn")
            return -2, "\n".join(out)
        if timeout and time.time() - start > timeout:
            p.kill()
            return -3, "\n".join(out)
        time.sleep(0.1)
    t.join(2)
    return p.returncode, "\n".join(out)


def capture(cmd, timeout=30):
    rc, out = run(cmd, None, timeout=timeout, stream=False)
    return out if rc >= 0 else ""


def read(path, default=""):
    try:
        with open(path, "r", errors="replace") as f:
            return f.read().strip()
    except OSError:
        return default


def fmt_bytes(b, binary=False):
    k = 1024.0 if binary else 1000.0
    units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB"] if binary else ["B", "KB", "MB", "GB", "TB", "PB"]
    b = float(b)
    i = 0
    while b >= k and i < len(units) - 1:
        b /= k
        i += 1
    if i == 0:
        return "%d B" % b
    return ("%.2f" if b < 10 else "%.1f" if b < 100 else "%.0f") % b + " " + units[i]


def fmt_dur(sec):
    sec = float(sec)
    if sec < 60:
        return "%.1f s" % sec
    if sec < 3600:
        return "%dm %02ds" % (sec // 60, sec % 60)
    return "%dh %02dm" % (sec // 3600, (sec % 3600) // 60)


def status_tag(s):
    return s
