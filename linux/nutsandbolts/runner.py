"""Runs a queue of tests on a worker thread; the GUI drains .events from its main loop."""
import queue
import threading
import time
import traceback

from .core import Context, Jobs, Session, TestResult, Cancelled, SKIP, ERROR, STOPPED, PASS, FAIL, WARN
from . import mem_tests


class Item:
    def __init__(self, test, disk=None, volume=None):
        self.test, self.disk, self.volume = test, disk, volume

    @property
    def label(self):
        if self.disk is not None:
            return "{}  [{}]".format(self.test.name, self.disk.path)
        if self.volume is not None:
            return "{}  [{}]".format(self.test.name, self.volume.path)
        return self.test.name


def execute(item, ctx):
    """Runs one item and fills in the result metadata."""
    t0 = time.time()
    r = None
    na = item.test.not_applicable(item.disk) if (item.disk is not None and item.test.not_applicable) else None
    if na:
        r = TestResult(SKIP, na)
    else:
        try:
            r = item.test.run(ctx) or TestResult(ERROR, "The test returned no result.")
        except Cancelled:
            r = TestResult(STOPPED, "Stopped by user.")
        except Exception as e:  # never let one test kill the run
            r = TestResult(ERROR, "{}: {}".format(type(e).__name__, e))
            r.d(traceback.format_exc().strip().splitlines()[-1])
    r.test_id, r.name, r.category, r.what = item.test.id, item.test.name, item.test.category, item.test.what
    if item.disk is not None:
        r.target = item.disk.title
    elif item.volume is not None:
        r.target = item.volume.path
    r.duration = time.time() - t0
    return r


class RunEngine:
    current = None

    def __init__(self, name, items, opt, log):
        self.name, self.items, self.opt, self.log = name, items, opt, log
        self.cancel = threading.Event()
        self.events = queue.Queue()
        self.idx = 0
        self.ctx = None
        self.results = []

    def start(self):
        if not Jobs.try_acquire(self.name):
            return False
        RunEngine.current = self
        threading.Thread(target=self._run, daemon=True).start()
        return True

    def stop(self):
        self.cancel.set()

    def progress(self):
        p = self.ctx.progress if self.ctx else 0.0
        return (self.idx + p) / max(1, len(self.items)), p

    def _run(self):
        self.log("=== {}: {} item(s) queued ===".format(self.name, len(self.items)), "head")
        try:
            for i, it in enumerate(self.items):
                if self.cancel.is_set():
                    break
                self.idx = i
                self.ctx = Context(self.log, self.cancel, self.opt, it.disk, it.volume)
                self.events.put(("start", it, None))
                self.log("> " + it.label, "head")
                r = execute(it, self.ctx)
                self.results.append(r)
                Session.add(r)
                kind = {PASS: "good", FAIL: "bad", ERROR: "bad", WARN: "warn"}.get(r.status, "info")
                self.log("  [{}] {}".format(r.status, r.summary), kind)
                self.events.put(("done", it, r))
        finally:
            mem_tests.Arena.release()
            Jobs.release()
            RunEngine.current = None
            self.log("=== Stopped ===" if self.cancel.is_set() else "=== Complete ===", "head")
            self.events.put(("finish", None, self.cancel.is_set()))
