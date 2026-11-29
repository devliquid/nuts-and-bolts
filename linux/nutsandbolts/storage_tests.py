"""Storage bench for Linux (per drive)."""
import os
import random
import re
import time
import uuid

from . import hardware
from .hardware import RawDevice, aligned, errtext, smart, smart_raw
from .core import TestDef, TestResult, PASS, INFO, WARN, FAIL, SKIP, ERROR, run, capture, which, fmt_bytes, fmt_dur


def identify(ctx):
    d = ctx.disk
    r = TestResult(PASS)
    r.d("Device:          {}", d.path)
    r.d("Model:           {}", d.model)
    r.d("Serial number:   {}", d.serial)
    r.d("Firmware:        {}", d.firmware)
    r.d("Interface:       {}{}", d.bus_name, " (removable)" if d.removable else "")
    r.d("Drive type:      {}", d.kind_name)
    r.d("Capacity:        {} ({:,} bytes)", fmt_bytes(d.size), d.size)
    r.d("Sector size:     {} B logical / {} B physical", d.log_sec, d.phy_sec)
    r.d("TRIM/discard:    {}", "supported" if d.trim else "not supported")
    r.d("System disk:     {}", "YES - " + d.system_reason if d.is_system else "no")
    for v in d.volumes:
        r.d("  {:<16} {:<8} {:>9}  {}", v.path, v.fstype or "-", fmt_bytes(v.size), ", ".join(v.mountpoints) or "not mounted")
    if not d.volumes:
        r.d("  (no partitions)")
    health = ""
    if which("smartctl"):
        data, _ = smart(d)
        if data and "smart_status" in data:
            health = "PASSED" if data["smart_status"].get("passed") else "FAILING"
            r.d("SMART verdict:   {}", health)
    r.summary = "{}, {}, {}{}.".format(d.model or d.name, d.kind_name, fmt_bytes(d.size), ", SMART " + health if health else "")
    if health == "FAILING":
        r.status = FAIL
        r.rec("The drive reports imminent failure. Back up its data immediately and replace it.")
    ctx.set_progress(1)
    return r


def smart_test(ctx):
    data, err = smart(ctx.disk)
    ctx.set_progress(1)
    if data is None:
        return TestResult(SKIP, err)
    table = data.get("ata_smart_attributes", {}).get("table", [])
    if not table:
        return TestResult(SKIP, "The drive returned no ATA attribute table (it may be NVMe or behind an adapter).")
    r = TestResult()
    passed = data.get("smart_status", {}).get("passed")
    temp = data.get("temperature", {}).get("current")
    hours = data.get("power_on_time", {}).get("hours")
    r.d("Overall SMART self-assessment: {}", "not reported" if passed is None else "PASSED" if passed else "FAILING")
    if temp is not None:
        r.d("Temperature: {} C", temp)
    if hours is not None:
        r.d("Power-on time: {:,} hours (~{:.1f} years)", hours, hours / 8766.0)
    r.d(" ID  Attribute                          Value Worst Thresh  Raw")
    failing = []
    for a in table:
        f = a.get("thresh", 0) and a.get("value", 255) <= a.get("thresh", 0)
        raw = a.get("raw", {}).get("string", a.get("raw", {}).get("value"))
        r.d("{:>3}  {:<34} {:>5} {:>5} {:>6}  {}{}", a.get("id"), a.get("name", "")[:34], a.get("value"), a.get("worst"),
            a.get("thresh"), raw, "   <-- FAILING" if f or a.get("when_failed") else "")
        if f or a.get("when_failed") in ("now",):
            failing.append("attribute {} '{}' is at/below its failure threshold".format(a.get("id"), a.get("name")))
    warns = []
    for aid, what in ((5, "Reallocated sectors"), (197, "Pending (unstable) sectors"), (198, "Offline uncorrectable sectors"),
                      (187, "Reported uncorrectable errors"), (10, "Spin retries"), (184, "End-to-end errors")):
        v = smart_raw(data, aid)
        if 0 < v < 0xFFFFFFFF:
            warns.append("{}: {}".format(what, v))
    if temp is not None and temp > 60:
        warns.append("temperature {} C is high".format(temp))
    if passed is False:
        failing.insert(0, "the drive's own SMART self-assessment reports IMMINENT FAILURE")
    if failing:
        r.status, r.summary = FAIL, "; ".join(failing) + "."
        r.rec("BACK UP THIS DRIVE NOW and replace it.")
    elif warns:
        r.status, r.summary = WARN, "Warning signs: " + ", ".join(warns) + "."
        r.rec("Back up important data. On mechanical drives run Platter Doctor 'Sector Recovery' to make the drive re-read or remap pending sectors, then re-check. Rising counts mean the drive is degrading.")
    else:
        r.status, r.summary = PASS, "SMART healthy: {} attributes, none near threshold, no reallocated/pending sectors.".format(len(table))
    crc = smart_raw(data, 199)
    if 0 < crc < 0xFFFFFFFF:
        r.d("Note: {} interface CRC errors - usually a loose or poor-quality SATA cable.", crc)
        if r.status == PASS:
            r.status = INFO
            r.rec("Replace or reseat the SATA data cable.")
    return r


def nvme_test(ctx):
    data, err = smart(ctx.disk)
    ctx.set_progress(1)
    if data is None:
        return TestResult(SKIP, err)
    n = data.get("nvme_smart_health_information_log")
    if not n:
        return TestResult(SKIP, "The NVMe health log was not returned.")
    r = TestResult()
    cw = n.get("critical_warning", 0)
    flags = [t for bit, t in ((1, "spare below threshold"), (2, "temperature out of range"), (4, "reliability degraded"),
                              (8, "media read-only"), (16, "volatile backup failed")) if cw & bit]
    unit = 512000.0
    r.d("Critical warning:     0x{:02X} {}", cw, "(" + ", ".join(flags) + ")" if flags else "(none)")
    r.d("Temperature:          {} C", n.get("temperature"))
    r.d("Available spare:      {}% (threshold {}%)", n.get("available_spare"), n.get("available_spare_threshold"))
    r.d("Life used:            {}%", n.get("percentage_used"))
    r.d("Data read:            {}", fmt_bytes(n.get("data_units_read", 0) * unit))
    r.d("Data written:         {}", fmt_bytes(n.get("data_units_written", 0) * unit))
    r.d("Power-on hours:       {:,}", n.get("power_on_hours", 0))
    r.d("Power cycles:         {:,}", n.get("power_cycles", 0))
    r.d("Unsafe shutdowns:     {:,}", n.get("unsafe_shutdowns", 0))
    r.d("Media/integrity errs: {:,}", n.get("media_errors", 0))
    r.d("Error log entries:    {:,}", n.get("num_err_log_entries", 0))
    used, spare, thr = n.get("percentage_used", 0), n.get("available_spare", 100), n.get("available_spare_threshold", 0)
    temp, media = n.get("temperature", 0), n.get("media_errors", 0)
    if cw or (thr and spare < thr) or used >= 100:
        r.status, r.summary = FAIL, "NVMe drive reports a critical condition: " + (", ".join(flags) or "life/spare exhausted") + "."
        r.rec("Back up the drive and replace it.")
    elif media or used >= 90 or temp >= 70:
        r.status, r.summary = WARN, "Usable but with warnings: {} media errors, {}% life used, {} C.".format(media, used, temp)
        r.rec("Add a heatsink/airflow if hot; keep backups current if worn or erroring.")
    else:
        r.status, r.summary = PASS, "Healthy: {}% life used, {}% spare, {} C, no media errors.".format(used, spare, temp)
    return r


def _align(v, a):
    return v // a * a


def seq_read(ctx):
    d = ctx.disk
    B = 1 << 20
    r = TestResult()
    with RawDevice(d.path) as dev:
        buf = aligned(B)
        per = max(B, _align(min(ctx.opt.bench_mb * B // 3, dev.size // 4), B))
        speeds, errors = [], 0
        for z, (frac, nm) in enumerate(((0.0, "start (outer)"), (0.5, "middle"), (0.9, "end (inner)"))):
            start = _align(int(dev.size * frac), B)
            if start + per > dev.size:
                start = _align(dev.size - per, B)
            got_total, t0 = 0, time.perf_counter()
            while got_total < per and time.perf_counter() - t0 < 10:
                ctx.check()
                got, e = dev.read(start + got_total, buf, B)
                if got <= 0:
                    errors += 1
                    ctx.log("Read error at offset {}: {}".format(start + got_total, errtext(e)), "warn")
                    got_total += B
                    continue
                got_total += got
                ctx.set_progress((z + got_total / per) / 3)
            mbs = got_total / 1e6 / max(1e-6, time.perf_counter() - t0)
            speeds.append(mbs)
            ctx.log("Zone {:<14}: {:8.1f} MB/s".format(nm, mbs))
            r.d("Zone {:<14} @ {:>9}: {:8.1f} MB/s", nm, fmt_bytes(start), mbs)
    avg = sum(speeds) / 3
    floor = 40 if d.is_mechanical else 500 if d.is_nvme else 150 if d.kind == hardware.SSD else 5
    r.summary = "Average {:.0f} MB/s (outer {:.0f} / middle {:.0f} / inner {:.0f}).".format(avg, *speeds)
    if errors:
        r.status, r.summary = FAIL, "{} read error(s)! ".format(errors) + r.summary
        r.rec("The drive failed to read data. Back it up and run Platter Doctor.")
    elif avg < floor:
        r.status = WARN
        r.rec("Speed is below what a healthy {} usually reaches (~{}+ MB/s). Check cable/port (USB 3, SATA III, PCIe slot) and drive health.".format(d.kind_name, floor))
    else:
        r.status = PASS
    return r


def random_read(ctx):
    d = ctx.disk
    B = 4096
    lat, errors = [], 0
    with RawDevice(d.path) as dev:
        buf = aligned(B)
        blocks = dev.size // B - 1
        secs = max(3, ctx.opt.random_seconds)
        t_end = time.perf_counter() + secs
        while time.perf_counter() < t_end:
            ctx.check()
            off = random.randrange(blocks) * B
            t = time.perf_counter()
            got, e = dev.read(off, buf, B)
            ms = (time.perf_counter() - t) * 1000
            if got != B:
                errors += 1
                ctx.log("Read error at LBA {}: {}".format(off // d.log_sec, errtext(e)), "warn")
            else:
                lat.append(ms)
            if len(lat) % 64 == 0:
                ctx.set_progress(1 - (t_end - time.perf_counter()) / secs)
    if not lat:
        return TestResult(FAIL, "No random reads succeeded.")
    lat.sort()
    avg = sum(lat) / len(lat)
    p99, mx = lat[int(len(lat) * 0.99)], lat[-1]
    iops = len(lat) / (sum(lat) / 1000.0)
    r = TestResult()
    r.d("Reads completed: {:,}", len(lat))
    r.d("IOPS (queue depth 1): {:,.0f}", iops)
    r.d("Average latency: {:.3f} ms", avg)
    r.d("Median latency:  {:.3f} ms", lat[len(lat) // 2])
    r.d("99th percentile: {:.3f} ms", p99)
    r.d("Worst read:      {:.1f} ms", mx)
    r.d("Read errors:     {}", errors)
    r.summary = "{:,.0f} IOPS, avg {:.2f} ms, worst {:.0f} ms.".format(iops, avg, mx)
    if errors:
        r.status = FAIL
        r.rec("Random reads hit unreadable sectors. Back up and run Platter Doctor.")
    elif mx > 1500 or (d.is_mechanical and avg > 30) or (d.is_flash and avg > 5):
        r.status = WARN
        r.rec("Some reads were very slow - a sign of internal retries on weak sectors. Back up and run a full Platter Doctor scan.")
    else:
        r.status = PASS
    return r


def surface_sample(ctx):
    d = ctx.disk
    B = 64 * 1024
    n = max(100, ctx.opt.surface_samples)
    slow_ms = 400 if d.is_mechanical else 100
    slow, bad, slow_list, worst = 0, [], [], 0.0
    with RawDevice(d.path) as dev:
        buf = aligned(B)
        span = dev.size - B
        rnd = random.Random(7)
        for i in range(n):
            ctx.check()
            off = min(_align(int((i + rnd.random()) / n * span), 4096), _align(span, 4096))
            t = time.perf_counter()
            got, e = dev.read(off, buf, B)
            ms = (time.perf_counter() - t) * 1000
            worst = max(worst, ms)
            if got != B:
                ss = dev.sector
                for s in range(off, off + B, ss):
                    g2, _ = dev.read(s, buf, ss)
                    if g2 != ss:
                        bad.append(s // ss)
                ctx.log("Unreadable block at {} ({})".format(fmt_bytes(off), errtext(e)), "bad")
            elif ms > slow_ms:
                slow += 1
                if len(slow_list) < 25:
                    slow_list.append("  slow block at LBA {:,}: {:.0f} ms".format(off // d.log_sec, ms))
            if i % 16 == 0:
                ctx.set_progress(i / n)
    r = TestResult()
    r.d("Samples: {:,} x 64 KB spread over {}", n, fmt_bytes(d.size))
    r.d("Slow threshold: {} ms; slow samples: {}; worst sample {:.0f} ms", slow_ms, slow, worst)
    r.d("Unreadable sectors found: {}", len(bad))
    for b in bad[:40]:
        r.d("  BAD sector LBA {:,}", b)
    r.details.extend(slow_list)
    if bad:
        r.status, r.summary = FAIL, "{} unreadable sector(s) found in the sample.".format(len(bad))
        r.rec("Bad sectors found. Back up all data now (Platter Doctor 'Sector Recovery' can retry unreadable sectors), then consider replacing the drive.")
    elif slow > n // 200 + 1:
        r.status, r.summary = WARN, "No bad sectors, but {} slow region(s) found.".format(slow)
        r.rec("Slow regions indicate weak sectors. On a mechanical drive, Platter Doctor 'Magnetic Refresh' can rewrite them.")
    else:
        r.status, r.summary = PASS, "All {:,} sampled regions read cleanly (worst {:.0f} ms).".format(n, worst)
    return r


def write_verify(ctx):
    d = ctx.disk
    vols = sorted([v for v in d.volumes if v.mountpoints and v.free > (64 << 20)], key=lambda v: -v.free)
    v = vols[0]
    B = 4 << 20
    size = _align(min(ctx.opt.write_mb << 20, v.free // 2), B)
    if size < B:
        return TestResult(SKIP, "Not enough free space on " + v.mountpoints[0])
    path = os.path.join(v.mountpoints[0], ".nutsbolts_verify_" + uuid.uuid4().hex[:8] + ".tmp")
    ctx.log("Using temporary file {} ({})".format(path, fmt_bytes(size, True)))
    bad_blocks = 0
    flags = os.O_RDWR | os.O_CREAT | os.O_EXCL
    direct = getattr(os, "O_DIRECT", 0)
    try:
        try:
            fd = os.open(path, flags | direct, 0o600)
        except OSError:
            fd = os.open(path, flags, 0o600)  # filesystem without O_DIRECT support
            direct = 0
    except OSError as e:
        return TestResult(ERROR, "Could not create test file: {}".format(e))
    try:
        buf = aligned(B)
        t0 = time.perf_counter()
        for off in range(0, size, B):
            ctx.check()
            buf.seek(0)
            buf.write(random.Random(off).getrandbits(B * 8).to_bytes(B, "little"))
            os.pwritev(fd, [buf], off)
            ctx.set_progress(0.5 * (off + B) / size)
        os.fsync(fd)
        w_secs = time.perf_counter() - t0
        if not direct:
            try:
                os.posix_fadvise(fd, 0, 0, os.POSIX_FADV_DONTNEED)
            except (AttributeError, OSError):
                pass
        t0 = time.perf_counter()
        for off in range(0, size, B):
            ctx.check()
            os.preadv(fd, [buf], off)
            if bytes(buf[:B]) != random.Random(off).getrandbits(B * 8).to_bytes(B, "little"):
                bad_blocks += 1
                ctx.log("Mismatch in block at {}".format(fmt_bytes(off, True)), "bad")
            ctx.set_progress(0.5 + 0.5 * (off + B) / size)
        r_secs = time.perf_counter() - t0
    except OSError as e:
        return TestResult(FAIL, "I/O error during write/read-back: {}".format(e)).rec("The drive failed a basic write/read - check its health.")
    finally:
        os.close(fd)
        try:
            os.remove(path)
        except OSError:
            pass
    r = TestResult()
    r.d("Filesystem: {} ({}), test size {}", v.mountpoints[0], v.fstype, fmt_bytes(size, True))
    r.d("Write speed (synced): {:.1f} MB/s", size / 1e6 / w_secs)
    r.d("Read-back speed: {:.1f} MB/s{}", size / 1e6 / r_secs, "" if direct else " (cache dropped; O_DIRECT not supported here)")
    r.d("Corrupted 4 MB blocks: {}", bad_blocks)
    r.d("Temporary file deleted.")
    if bad_blocks:
        r.status, r.summary = FAIL, "SILENT DATA CORRUPTION: {} block(s) read back differently from what was written.".format(bad_blocks)
        r.rec("Data is being corrupted on its way to or from the drive. Test RAM, replace the cable/enclosure, and if it persists replace the drive.")
    else:
        r.status, r.summary = PASS, "{} written and verified byte-for-byte. Write {:.0f} MB/s, read {:.0f} MB/s.".format(
            fmt_bytes(size, True), size / 1e6 / w_secs, size / 1e6 / r_secs)
    return r


FSCK = {"ext2": ["e2fsck", "-n", "-f"], "ext3": ["e2fsck", "-n", "-f"], "ext4": ["e2fsck", "-n", "-f"],
        "vfat": ["fsck.vfat", "-n"], "exfat": ["fsck.exfat", "-n"], "ntfs": ["ntfsfix", "-n"],
        "xfs": ["xfs_repair", "-n"], "btrfs": ["btrfs", "check", "--readonly"]}


def fs_check(ctx):
    vols = [v for v in ctx.disk.volumes if v.fstype in FSCK or v.fstype in ("ext4", "ext3", "ext2")]
    r = TestResult(PASS)
    problems, checked = 0, 0
    for i, v in enumerate(vols):
        ctx.check()
        if v.mounted:
            if v.fstype.startswith("ext") and which("dumpe2fs"):
                out = capture(["dumpe2fs", "-h", v.path])
                state = re.search(r"^Filesystem state:\s*(.+)$", out, re.M)
                errs = re.search(r"^FS Error count:\s*(\d+)", out, re.M)
                st = state.group(1).strip() if state else "unknown"
                ec = int(errs.group(1)) if errs else 0
                bad = st != "clean" or ec > 0
                r.d("{} ({}, mounted): state '{}', recorded errors {}{}", v.path, v.fstype, st, ec, "  <-- PROBLEM" if bad else "")
                problems += bad
                checked += 1
            else:
                r.d("{} ({}, mounted at {}): skipped - a full check needs the filesystem unmounted", v.path, v.fstype, v.mountpoints[0])
            continue
        cmd = FSCK.get(v.fstype)
        if not cmd or not which(cmd[0]):
            r.d("{} ({}): no checker installed ({})", v.path, v.fstype, cmd[0] if cmd else "-")
            continue
        ctx.log("Checking {} read-only with {}...".format(v.path, cmd[0]))
        rc, out = run(cmd + [v.path], ctx)
        clean = rc == 0
        r.d("{} ({}): exit code {} - {}", v.path, v.fstype, rc, "no problems found" if clean else "PROBLEMS FOUND")
        for line in [l for l in out.splitlines() if re.search(r"(error|corrupt|inconsisten|dirty|bad)", l, re.I)][:8]:
            r.d("    " + line.strip())
        problems += not clean
        checked += 1
        ctx.set_progress((i + 1) / max(1, len(vols)))
    ctx.set_progress(1)
    if not checked:
        return TestResult(SKIP, "No filesystem on this drive could be checked (mounted non-ext filesystems need to be unmounted first).").rec(
            "Unmount the partition and run the check again for a full read-only scan.")
    if problems:
        r.status, r.summary = WARN, "Filesystem problems found on {} of {} filesystem(s).".format(problems, checked)
        r.rec("Unmount the filesystem and use Repair Toolbox > Filesystem Repair. Back up first if the drive also has bad sectors.")
    else:
        r.summary = "{} filesystem(s) checked; all consistent.".format(checked)
    return r


def trim(ctx):
    d = ctx.disk
    r = TestResult()
    timer = capture(["systemctl", "is-enabled", "fstrim.timer"]).strip() if which("systemctl") else ""
    discard_mounts = [l.split()[1] for l in open("/proc/mounts").read().splitlines()
                      if l.split()[0].startswith(d.path) and "discard" in l.split()[3]]
    r.d("Drive supports discard/TRIM: {} (granularity {})", "yes" if d.trim else "no", fmt_bytes(d.disc_gran) if d.trim else "-")
    r.d("Weekly fstrim.timer: {}", timer or "not available")
    r.d("Filesystems mounted with continuous 'discard': {}", ", ".join(discard_mounts) or "none")
    ctx.set_progress(1)
    if not d.trim:
        r.status, r.summary = WARN, "The drive (or its adapter) does not support TRIM."
        r.rec("If this SSD is behind a USB adapter, connect it directly to SATA/NVMe for TRIM support (or enable UAS/unmap on the adapter).")
    elif timer != "enabled" and not discard_mounts:
        r.status, r.summary = WARN, "The drive supports TRIM, but nothing is sending it (fstrim.timer disabled, no discard mounts)."
        r.rec("Use Repair Toolbox > Enable Weekly TRIM.")
    else:
        r.status, r.summary = PASS, "TRIM is supported and being used."
    return r


def kernel_log(ctx):
    d = ctx.disk
    if which("journalctl"):
        out = capture(["journalctl", "-k", "--since", "30 days ago", "--no-pager", "-o", "short-iso"], timeout=90)
    else:
        out = capture(["dmesg"])
    names = [d.name] + [v.name for v in d.volumes]
    dev_re = re.compile(r"\b(" + "|".join(re.escape(n) for n in names) + r")\b")
    err_re = re.compile(r"(I/O error|Medium Error|UNC|unrecovered read|critical medium|Buffer I/O error|failed command|"
                        r"exception Emask|hard resetting link|timeout|reset controller|EXT4-fs error|BTRFS error|XFS .*corrupt|"
                        r"FAT-fs .*error|Sense Key)", re.I)
    hits = [l for l in out.splitlines() if dev_re.search(l) and err_re.search(l)]
    ctx.set_progress(1)
    r = TestResult()
    r.d("Kernel storage errors mentioning {} (30 days): {}", d.name, len(hits))
    r.d("Note: device names like sdb can be reused by different USB drives over time.")
    for l in hits[-20:]:
        r.d("  " + l.strip()[:170])
    media = [l for l in hits if re.search(r"(Medium Error|UNC|unrecovered read|critical medium)", l, re.I)]
    fs = [l for l in hits if re.search(r"(EXT4-fs error|BTRFS error|XFS|FAT-fs)", l, re.I)]
    if media:
        r.status, r.summary = FAIL, "The kernel logged {} media/read error(s) for this drive.".format(len(media))
        r.rec("The drive has failed to read data. Back up immediately and run Platter Doctor 'Sector Recovery' (mechanical drives).")
    elif hits:
        r.status, r.summary = WARN, "{} storage warning/error message(s) for this drive.".format(len(hits))
        r.rec("Filesystem errors were logged: unmount and run Repair Toolbox > Filesystem Repair." if fs else
              "Link resets/timeouts usually point to a loose cable, a weak USB port/hub or insufficient power.")
    else:
        r.status, r.summary = PASS, "No storage errors logged for this drive in 30 days."
    return r


def build():
    T = lambda *a, **k: TestDef(*a, per_disk=True, **k)
    return [
        T("sto.id", "Storage", "Drive Identification & Health Status", "~1 s",
          "Reads the drive's model, serial, firmware, interface (SATA, NVMe, USB, MMC...), rotational vs solid-state, sector sizes, TRIM support, partitions and mount points, plus the drive's own SMART pass/fail verdict.",
          "Read-only.", "Confirms the drive is what you expect and connected at the right interface.", identify),
        T("sto.smart", "Storage", "S.M.A.R.T. Health Analysis (SATA/ATA)", "~1 s",
          "Uses smartctl to read the drive's self-monitoring table: reallocated, pending and uncorrectable sectors, CRC errors, power-on hours, temperature and SSD wear, comparing each to the manufacturer's failure threshold.",
          "Read-only; data comes from the drive's controller.",
          "Reallocated (5), Pending (197) and Uncorrectable (198) are the key failure predictors. CRC errors (199) usually mean a bad cable.",
          smart_test, not_applicable=lambda d: "NVMe drives use the NVMe health log instead (see next test)." if d.is_nvme else None),
        T("sto.nvme", "Storage", "NVMe Health Log Analysis", "~1 s",
          "Reads the NVMe SMART/Health log: critical warnings, temperature, spare capacity, percentage of rated life used, data written, power-on hours, unsafe shutdowns and media errors.",
          "Read-only.", "Percentage Used is the drive's own wear estimate. Spare below threshold or any critical warning = FAIL.",
          nvme_test, not_applicable=lambda d: None if d.is_nvme else "Only applies to NVMe drives."),
        T("sto.seq", "Storage", "Sequential Read Benchmark", "~10-30 s",
          "Reads large blocks straight from the block device (O_DIRECT, bypassing the filesystem and page cache) at the start, middle and end of the drive.",
          "Read-only.", "Mechanical drives are fastest at the start (outer edge). SSDs should be flat. Far-below-class speeds point to a bad link or failing drive.", seq_read),
        T("sto.rand", "Storage", "Random Access / Seek Time Test (4K)", "Random time",
          "Reads thousands of 4 KB blocks from random positions across the drive and measures IOPS and latency. On a mechanical drive this works the head actuator.",
          "Read-only.", "Typical average: HDD 8-20 ms, SATA SSD 0.1-0.3 ms, NVMe < 0.15 ms. Reads over a second suggest internal retries.", random_read),
        T("sto.surface", "Storage", "Surface Sample Scan", "~20-60 s",
          "Reads evenly spaced sample blocks across the whole drive, timing each, to find unreadable or abnormally slow regions. Use Platter Doctor for a full every-sector scan.",
          "Read-only.", "Any unreadable block = FAIL. Slow blocks mean weak sectors needing internal retries.", surface_sample),
        T("sto.write", "Storage", "Write / Read-Back Verify (free space only)", "~10-60 s",
          "Creates a temporary file in a mounted filesystem's free space, fills it with a known pattern, forces it to the drive, reads it back and compares every byte, then deletes it.",
          "Safe: only free space is used and the file is removed - existing files are never touched.",
          "Any mismatch means silent data corruption somewhere between RAM and the drive.",
          write_verify, not_applicable=lambda d: None if any(v.mountpoints and v.free > (64 << 20) for v in d.volumes) else "No mounted filesystem with free space on this drive."),
        T("sto.fsck", "Storage", "Filesystem Check (read-only)", "~1-10 min",
          "Runs the right checker in no-changes mode for each filesystem (e2fsck -n, fsck.vfat -n, fsck.exfat -n, ntfsfix -n, xfs_repair -n, btrfs check --readonly). Mounted ext filesystems get their recorded state and error count read instead.",
          "Read-only: all checkers run in report-only mode.",
          "Problems are logical damage, repairable with Repair Toolbox > Filesystem Repair once unmounted.",
          fs_check, not_applicable=lambda d: None if any(v.fstype in FSCK for v in d.volumes) else "No supported filesystem on this drive."),
        T("sto.trim", "Storage", "TRIM / SSD Optimization Status", "~1 s",
          "Checks the drive advertises discard (TRIM) and that Linux actually sends it - via the weekly fstrim.timer or 'discard' mount options.",
          "Read-only.", "No TRIM lets SSD write speed degrade over time. Enable it from the Repair Toolbox.",
          trim, not_applicable=lambda d: None if d.is_flash else "Only applies to solid-state/flash drives."),
        T("sto.log", "Storage", "Kernel Storage Error Log Review", "~2 s",
          "Searches the last 30 days of the kernel log for this drive's I/O errors, medium errors, link resets, timeouts and filesystem errors.",
          "Read-only.", "Medium/UNC errors mean unreadable sectors. Resets and timeouts usually point to cables, ports or power.", kernel_log),
    ]
