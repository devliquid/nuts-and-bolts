"""Entry point.

    python3 -m nutsandbolts              launch the GUI (run as root for full hardware access)
    python3 -m nutsandbolts --selftest   headless run of every non-destructive test, writes report files
    python3 -m nutsandbolts --gui-smoke  build every GUI page and exit (used by CI)
"""
import argparse
import os
import sys
import threading


def selftest(outdir, quick):
    from . import hardware, catalog, report, tools
    from .core import Context, Options, TestDef, ERROR, fmt_bytes
    from .runner import Item, execute
    from .mem_tests import Arena

    hardware.refresh_all()
    s = hardware.system
    print("System: {} | {} | {} threads | {} RAM | root={}".format(s.os, s.cpu, s.threads, fmt_bytes(s.ram_total, True), os.geteuid() == 0))
    for d in hardware.disks:
        print("  " + d.summary + (" [SYSTEM: " + d.system_reason + "]" if d.is_system else ""))
    opt = Options(cpu_seconds=3 if quick else 10, sustain_seconds=10, mem_percent=10, bitfade_seconds=5,
                  bench_mb=192, surface_samples=200, write_mb=128, random_seconds=3)
    cancel = threading.Event()

    def log(msg, kind):
        if kind in ("bad", "warn"):
            print("      log[{}] {}".format(kind, msg))

    items = [Item(t) for t in catalog.CPU + catalog.MEM]
    for d in hardware.disks:
        items += [Item(t, d) for t in catalog.STO]
    results, crashed = [], []
    for it in items:
        r = execute(it, Context(log, cancel, opt, it.disk, it.volume))
        results.append(r)
        print("[{:<5}] {:<48} {:6.1f}s  {}".format(r.status, it.label[:48], r.duration, r.summary))
        if r.status == ERROR:
            crashed.append(it.label + ": " + r.summary)
    Arena.release()
    # Platter Doctor read-only scan of the first 0.2% of each disk, plus support-rule checks
    for d in hardware.disks:
        st = tools.SurfaceState()
        scan = TestDef("pd.scan", "Platter Doctor", "Platter Doctor Surface Scan", "", "", "", "",
                       lambda c, st=st: tools.platter_doctor(c, tools.SurfaceJob(tools.SCAN, end_pct=0.2), st))
        it = Item(scan, d)
        r = execute(it, Context(log, cancel, opt, d))
        results.append(r)
        print("[{:<5}] Platter Doctor scan {:<28} {:6.1f}s  {}".format(r.status, d.path, r.duration, r.summary))
        if r.status == ERROR:
            crashed.append("Platter Doctor " + d.path + ": " + r.summary)
        print("        write modes: " + (tools.write_block_reason(d) or "available"))
        for m in (tools.ZERO, tools.NVME_FORMAT, tools.DISCARD, tools.ATA_ERASE):
            print("        wipe {:<18}: {}".format(m, tools.method_support(d, m) or "available"))
    for t in tools.build_tools():
        tgt = None
        if t.target == tools.DISK and hardware.disks:
            tgt = hardware.disks[0]
        elif t.target == tools.VOLUME:
            tgt = next((v for d in hardware.disks for v in d.volumes), None)
        why = t.supports(tgt) if t.supports else None
        print("  tool {:<44} {}".format(t.name[:44], why or "available"))
    os.makedirs(outdir, exist_ok=True)
    report.save_pdf(os.path.join(outdir, "nutsbolts-selftest.pdf"), results)
    with open(os.path.join(outdir, "nutsbolts-selftest.txt"), "w") as f:
        f.write(report.text(results))
    print("Reports written to " + outdir)
    if crashed:
        print("\nTESTS THAT CRASHED (code errors, not hardware findings):")
        for c in crashed:
            print("  " + c)
        return 1
    return 0


def main():
    ap = argparse.ArgumentParser(prog="nutsandbolts", description="Nuts & Bolts - PC hardware diagnostic & repair bench")
    ap.add_argument("--selftest", metavar="OUTDIR", help="run every non-destructive test headless and write reports")
    ap.add_argument("--quick", action="store_true", help="shorter CPU torture time for --selftest")
    ap.add_argument("--gui-smoke", metavar="OUTDIR", help="build every GUI page, screenshot if possible, and exit")
    a = ap.parse_args()
    if sys.platform != "linux":
        print("This edition of Nuts & Bolts is for Linux. Use the Windows build on Windows.")
        return 2
    if a.selftest:
        return selftest(a.selftest, a.quick)
    from . import gui
    return gui.main(smoke_dir=a.gui_smoke)


if __name__ == "__main__":
    sys.exit(main())
