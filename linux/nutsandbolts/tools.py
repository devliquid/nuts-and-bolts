"""Repair Toolbox, Low-Level Format (wipe) and Platter Doctor for Linux."""
import errno
import glob
import os
import re
import struct
import time
import zlib

from . import hardware
from .hardware import RawDevice, aligned, errtext, smart, smart_raw
from .core import TestResult, PASS, INFO, WARN, FAIL, ERROR, STOPPED, run, capture, which, read, fmt_bytes, fmt_dur

VOLUME, DISK, SYSTEM = "volume", "disk", "system"


class RepairTool:
    def __init__(self, id, name, target, what, safety, when, run, supports=None):
        self.id, self.name, self.target, self.what, self.safety, self.when, self.run = id, name, target, what, safety, when, run
        self.supports = supports  # fn(target) -> None if OK, else reason


def _pkg_install(pkgs_by_mgr, ctx):
    for mgr, cmd in (("apt-get", ["apt-get", "install", "-y"]), ("dnf", ["dnf", "install", "-y"]),
                     ("pacman", ["pacman", "-S", "--noconfirm", "--needed"]), ("zypper", ["zypper", "--non-interactive", "install"])):
        if which(mgr):
            pkgs = pkgs_by_mgr.get(mgr, pkgs_by_mgr["default"])
            ctx.log("Installing with {}: {}".format(mgr, " ".join(pkgs)))
            return run(cmd + pkgs, ctx)[0]
    ctx.log("No supported package manager (apt, dnf, pacman, zypper) found.", "bad")
    return -1


def install_tools(ctx):
    rc = _pkg_install({"default": ["smartmontools", "nvme-cli", "hdparm", "dmidecode", "memtest86+"],
                       "pacman": ["smartmontools", "nvme-cli", "hdparm", "dmidecode", "memtest86+-efi"],
                       "zypper": ["smartmontools", "nvme-cli", "hdparm", "dmidecode", "memtest86+"]}, ctx)
    have = [t for t in ("smartctl", "nvme", "hdparm", "dmidecode") if which(t)]
    r = TestResult(PASS if rc == 0 else WARN, "Diagnostic tools available: " + (", ".join(have) or "none"))
    if rc != 0:
        r.rec("Some packages could not be installed (exit {}). Install smartmontools and nvme-cli with your package manager.".format(rc))
    return r


def _unmounted(v):
    if v is None:
        return "Pick a partition."
    if v.mounted:
        return "{} is mounted at {}. Filesystem repair needs it unmounted - unmount it first (or boot a live USB for the root filesystem).".format(v.path, v.mountpoints[0])
    return None


REPAIR = {"ext2": ["e2fsck", "-p", "-f"], "ext3": ["e2fsck", "-p", "-f"], "ext4": ["e2fsck", "-p", "-f"],
          "vfat": ["fsck.vfat", "-a"], "exfat": ["fsck.exfat", "-p"], "ntfs": ["ntfsfix"],
          "xfs": ["xfs_repair"], "btrfs": ["btrfs", "check", "--repair"]}


def _fs_supported(v):
    why = _unmounted(v)
    if why:
        return why
    if v.fstype not in REPAIR:
        return "Filesystem repair does not support '{}'. Supported: {}.".format(v.fstype or "no filesystem", ", ".join(sorted(REPAIR)))
    if not which(REPAIR[v.fstype][0]):
        return "The checker '{}' is not installed.".format(REPAIR[v.fstype][0])
    return None


def fs_repair(ctx):
    v = ctx.volume
    cmd = REPAIR[v.fstype] + [v.path]
    ctx.log("Running: " + " ".join(cmd))
    rc, out = run(cmd, ctx)
    r = TestResult()
    r.d("{} ({}) exit code {}", v.path, v.fstype, rc)
    if rc == 0:
        r.status, r.summary = PASS, "No problems found."
    elif rc in (1, 2) and v.fstype.startswith(("ext", "vfat", "exfat")):
        r.status, r.summary = PASS, "Errors were found and corrected" + (" - reboot recommended." if rc == 2 else ".")
    elif rc == 4 and v.fstype.startswith("ext"):
        r.status, r.summary = WARN, "Errors need manual attention (e2fsck exit 4)."
        r.rec("Run 'e2fsck -f {}' interactively from a terminal and answer the prompts, after backing up.".format(v.path))
    else:
        r.status, r.summary = WARN, "The checker finished with exit code {}.".format(rc)
        r.rec("Review the log. If bad sectors are involved, back up first and run Platter Doctor.")
    return r


def smart_selftest(ctx):
    d = ctx.disk
    rc, out = run(["smartctl", "-t", "short", d.path], ctx)
    m = re.search(r"Please wait (\d+) minutes", out)
    wait = int(m.group(1)) if m else 2
    if rc not in (0, 4) and "Testing has begun" not in out and "Self-test has begun" not in out:
        return TestResult(ERROR, "The drive did not accept the self-test command (exit {}).".format(rc))
    ctx.log("Drive firmware self-test running (~{} min). Waiting for the result...".format(wait))
    for i in range(wait * 60 + 30):
        ctx.sleep(1)
        ctx.set_progress(i / (wait * 60 + 30))
        if i % 15 == 14:
            data, _ = smart(d)
            st = (data or {}).get("ata_smart_data", {}).get("self_test", {}).get("status", {})
            nst = (data or {}).get("nvme_self_test_log", {}).get("current_self_test_operation", {}).get("value")
            if st and st.get("remaining_percent") is None and i > 60:
                break
            if nst == 0 and i > 60:
                break
    data, _ = smart(d)
    log = capture(["smartctl", "-l", "selftest", d.path])
    r = TestResult()
    for l in [l for l in log.splitlines() if re.match(r"^#\s*1\b|^\s*0\s", l)][:3]:
        r.d(l.strip())
    ok = re.search(r"#\s*1\s+\S+.*Completed without error", log) or "without error" in log.split("\n# 2")[0]
    if ok:
        r.status, r.summary = PASS, "The drive's built-in short self-test completed without error."
    elif re.search(r"(read failure|failed|Fatal|electrical|servo)", log, re.I):
        r.status, r.summary = FAIL, "The drive's own self-test FAILED."
        r.rec("The drive firmware itself detected a fault. Back up immediately and replace the drive.")
    else:
        r.status, r.summary = INFO, "Self-test submitted; result not available yet - check SMART again in a few minutes."
    return r


def fstrim_all(ctx):
    rc, out = run(["fstrim", "-av"], ctx)
    return TestResult(PASS if rc == 0 else WARN, "TRIM sent to all mounted filesystems that support it." if rc == 0 else "fstrim exit code {}.".format(rc))


def enable_trim(ctx):
    rc, _ = run(["systemctl", "enable", "--now", "fstrim.timer"], ctx)
    state = capture(["systemctl", "is-enabled", "fstrim.timer"]).strip()
    return TestResult(PASS if state == "enabled" else WARN, "fstrim.timer is " + (state or "unavailable") + ".")


def reset_cpu(ctx):
    changed = 0
    for cpu in glob.glob("/sys/devices/system/cpu/cpu[0-9]*/cpufreq"):
        hw = read(cpu + "/cpuinfo_max_freq")
        lo = read(cpu + "/cpuinfo_min_freq")
        avail = read(cpu + "/scaling_available_governors").split()
        gov = next((g for g in ("schedutil", "ondemand", "powersave") if g in avail), None)
        if read(cpu + "/scaling_driver") in ("intel_pstate", "amd-pstate-epp") and "powersave" in avail:
            gov = "powersave"  # active-mode pstate drivers scale dynamically in 'powersave'
        for f, val in (("scaling_max_freq", hw), ("scaling_min_freq", lo), ("scaling_governor", gov)):
            if val:
                try:
                    with open(cpu + "/" + f, "w") as fh:
                        fh.write(val)
                    changed += 1
                except OSError as e:
                    ctx.log("{}: {}".format(cpu + "/" + f, e), "warn")
    for f, val in (("/sys/devices/system/cpu/intel_pstate/no_turbo", "0"), ("/sys/devices/system/cpu/cpufreq/boost", "1")):
        if os.path.exists(f):
            try:
                with open(f, "w") as fh:
                    fh.write(val)
            except OSError:
                pass
    r = TestResult(PASS if changed else WARN, "CPU frequency range, governor and boost reset ({} settings written).".format(changed) if changed
                   else "No CPU frequency controls were writable (virtual machine, or not running as root).")
    r.d("Note: this lasts until reboot. A power-management tool (TLP, auto-cpufreq, power-profiles-daemon) may re-apply its own limits.")
    return r


def rescan(ctx):
    n = 0
    for host in glob.glob("/sys/class/scsi_host/host*/scan"):
        try:
            with open(host, "w") as f:
                f.write("- - -")
            n += 1
        except OSError:
            pass
    for nv in glob.glob("/sys/class/nvme/nvme*/rescan_controller"):
        try:
            with open(nv, "w") as f:
                f.write("1")
            n += 1
        except OSError:
            pass
    before = len(hardware.disks)
    time.sleep(2)
    hardware.refresh_disks()
    r = TestResult(PASS, "Rescanned {} controller(s): {} drive(s) detected (was {}).".format(n, len(hardware.disks), before))
    for d in hardware.disks:
        r.d(d.summary)
    return r


def set_rw(ctx):
    d = ctx.disk
    rc, _ = run(["blockdev", "--setrw", d.path], ctx)
    ro = read("/sys/block/{}/ro".format(d.name))
    return TestResult(PASS if ro == "0" else WARN, "{} is writable.".format(d.path) if ro == "0" else
                      "The kernel still reports {} read-only - the drive or its adapter may be write-protected in hardware.".format(d.path))


def clean_tmp(ctx):
    rc, _ = run(["systemd-tmpfiles", "--clean"], ctx)
    return TestResult(PASS if rc == 0 else WARN, "Expired temporary files cleaned by systemd-tmpfiles." if rc == 0 else "systemd-tmpfiles exit code {}.".format(rc))


def _memtest_entry():
    for cfg in ("/boot/grub/grub.cfg", "/boot/grub2/grub.cfg"):
        for m in re.finditer(r"menuentry\s+['\"]([^'\"]*memtest[^'\"]*)['\"]", read(cfg), re.I):
            return m.group(1)
    return None


def memtest_once(ctx):
    entry = _memtest_entry()
    tool = "grub-reboot" if which("grub-reboot") else "grub2-reboot" if which("grub2-reboot") else None
    rc, _ = run([tool, entry], ctx)
    if rc != 0:
        return TestResult(ERROR, "{} failed (exit {}). GRUB may need GRUB_DEFAULT=saved for one-time boot entries.".format(tool, rc))
    return TestResult(INFO, "memtest86+ ('{}') will run on the next restart only. Restart when ready; it tests ALL RAM before Linux loads.".format(entry))


def build_tools():
    T = RepairTool
    return [
        T("fix.fsck", "Filesystem Repair (fsck)", VOLUME,
          "Runs the right repair tool for the partition's filesystem in safe automatic mode (e2fsck -p, fsck.vfat -a, fsck.exfat -p, ntfsfix, xfs_repair, btrfs check --repair) to fix lost clusters, bad directory entries, wrong free-space counts and the dirty flag.",
          "Hardware-safe. It only rewrites filesystem bookkeeping. The partition must be unmounted. Back up important data first when possible.",
          "Use when the Storage Bench reports filesystem problems or the kernel logs filesystem errors.", fs_repair, _fs_supported),
        T("fix.selftest", "Drive Built-in Self-Test (SMART short test)", DISK,
          "Asks the drive's own firmware to run its short self-test (about 2 minutes): it checks its electronics, read/write heads and a sample of the surface, then records the result in the SMART log.",
          "Safe: performed by the drive itself, read-only for your data.",
          "Use when SMART values look borderline, or to confirm a suspected failing drive.", smart_selftest,
          lambda d: None if which("smartctl") else "smartctl is not installed - run 'Install Diagnostic Tools' first."),
        T("fix.fstrim", "TRIM All Filesystems Now (fstrim)", SYSTEM,
          "Runs 'fstrim -av', telling every mounted SSD which blocks are free so it can erase them in the background and restore write speed.",
          "Safe. Only free space is affected.", "An SSD whose write speed has dropped.", fstrim_all,
          lambda t: None if which("fstrim") else "fstrim is not installed (package util-linux)."),
        T("fix.trimtimer", "Enable Weekly TRIM (fstrim.timer)", SYSTEM,
          "Enables and starts systemd's fstrim.timer, which trims all SSDs once a week.",
          "Safe; this is the default on most distributions.", "When the TRIM status test reports nothing is sending TRIM.", enable_trim,
          lambda t: None if which("systemctl") else "systemd is not available on this system."),
        T("fix.cpu", "Reset CPU Frequency Limits", SYSTEM,
          "Restores every CPU's minimum/maximum frequency to the hardware range, selects a dynamic governor (schedutil/ondemand, or powersave for active P-state drivers) and re-enables turbo/boost.",
          "Safe. Lasts until reboot; nothing is written to disk.", "Low benchmark scores or capped clocks without high temperatures.", reset_cpu,
          lambda t: None if glob.glob("/sys/devices/system/cpu/cpu0/cpufreq") else "This system does not expose CPU frequency controls (common in virtual machines)."),
        T("fix.memtest", "Boot memtest86+ Once (full RAM test)", SYSTEM,
          "Sets GRUB to start memtest86+ on the next restart only. memtest86+ tests ALL installed RAM, including memory Linux normally occupies.",
          "Safe. Only the next boot is affected; afterwards your normal system starts again.",
          "When the in-OS memory tests found errors, or for a complete RAM check.", memtest_once,
          lambda t: None if _memtest_entry() and (which("grub-reboot") or which("grub2-reboot")) else
          "memtest86+ was not found in the GRUB menu. Install it with 'Install Diagnostic Tools', run 'update-grub', then try again."),
        T("fix.rescan", "Rescan Storage Buses (find missing drives)", SYSTEM,
          "Asks every SATA/SAS/USB storage host and NVMe controller to re-scan for devices, so newly connected or missing drives appear without rebooting.",
          "Safe and read-only.", "A drive you just connected does not appear.", rescan),
        T("fix.rw", "Clear Read-Only Flag", DISK,
          "Clears the kernel's read-only flag on a drive ('blockdev --setrw'). The kernel sometimes sets it after I/O errors.",
          "Safe. Data is not changed.", "A drive refuses writes with 'Read-only file system' or 'write protected'.", set_rw,
          lambda d: None if which("blockdev") else "blockdev is not installed (package util-linux)."),
        T("fix.tmp", "Clean Temporary Files", SYSTEM,
          "Runs 'systemd-tmpfiles --clean', which removes expired files from /tmp, /var/tmp and other temporary locations according to the system's own age rules.",
          "Safe: only files the system has marked as expired are removed.", "A drive is nearly full.", clean_tmp,
          lambda t: None if which("systemd-tmpfiles") else "systemd-tmpfiles is not available."),
        T("fix.install", "Install Diagnostic Tools", SYSTEM,
          "Installs smartmontools (SMART/NVMe health), nvme-cli (NVMe format), hdparm (ATA secure erase), dmidecode (memory module details) and memtest86+ using your package manager.",
          "Safe. Standard packages from your distribution's repositories.",
          "When tests report that smartctl, nvme, hdparm or dmidecode is missing.", install_tools),
    ]


# ============================================================================= Low-level format

ZERO, NVME_FORMAT, ATA_ERASE, DISCARD = "Zero-Fill", "NVMe Format", "ATA Secure Erase", "Full-device TRIM"


class Stats:
    def __init__(self):
        self.done = self.total = self.errors = 0
        self.mbps = 0.0
        self.phase = ""
        self.began = time.time()


def ata_security(d):
    """Returns (supported, frozen, locked) from hdparm -I, or None if unknown."""
    if not which("hdparm"):
        return None
    out = capture(["hdparm", "-I", d.path])
    sec = out.split("Security:")[1] if "Security:" in out else ""
    if not sec:
        return None
    supported = re.search(r"^\s+supported\s*$", sec, re.M) is not None
    frozen = re.search(r"^\s+frozen\s*$", sec, re.M) is not None and "not\tfrozen" not in sec and "not frozen" not in sec
    locked = re.search(r"^\s+locked\s*$", sec, re.M) is not None and "not\tlocked" not in sec and "not locked" not in sec
    return supported, frozen, locked


def method_support(d, m):
    """None if the method can be used on this disk, else the reason."""
    if d.is_system:
        return "This is the system disk ({}).".format(d.system_reason)
    if m == ZERO:
        return None
    if m == NVME_FORMAT:
        if not d.is_nvme:
            return "NVMe Format only works on NVMe drives; this is a {}.".format(d.kind_name)
        return None if which("nvme") else "nvme-cli is not installed (Repair Toolbox > Install Diagnostic Tools)."
    if m == DISCARD:
        if not d.is_flash:
            return "TRIM only exists on solid-state/flash drives."
        return None if d.trim else "This drive (or its adapter) does not support TRIM."
    if m == ATA_ERASE:
        if d.is_nvme or d.tran not in ("sata", "ata", ""):
            return "ATA Secure Erase needs a SATA drive connected directly (not NVMe/USB)."
        s = ata_security(d)
        if s is None:
            return "hdparm is not installed or the drive reports no ATA security feature."
        if not s[0]:
            return "The drive does not support the ATA security feature set."
        if s[1]:
            return "The drive is 'frozen' by the BIOS. Suspend and resume the PC (or hot-plug the drive) to unfreeze it, then try again."
        if s[2]:
            return "The drive is security-locked with an unknown password."
        return None
    return "Unknown method."


def _unmount_all(d, ctx):
    for v in d.volumes:
        for mp in v.mountpoints:
            ctx.log("Unmounting {}".format(mp))
            rc, _ = run(["umount", mp], ctx)
            if rc != 0:
                return "Could not unmount {} - close any program using it and try again.".format(mp)
    for v in d.volumes:
        if v.fstype == "swap" or os.path.realpath(v.path) in hardware._swap_devices():
            run(["swapoff", v.path], ctx)
    return None


def wipe(ctx, method, verify, repartition, st):
    d = ctx.disk
    why = method_support(d, method)
    if why:
        return TestResult(ERROR, "Refused: " + why)
    st.phase = "Unmounting"
    err = _unmount_all(d, ctx)
    if err:
        return TestResult(ERROR, err)
    r = TestResult()
    st.phase = "Removing partition table and signatures"
    if which("wipefs"):
        run(["wipefs", "-a", "-f"] + [v.path for v in d.volumes] + [d.path], ctx)
        r.d("Filesystem and partition-table signatures removed (wipefs).")
    st.total = d.size
    if method == ZERO:
        _zero_fill(ctx, d, verify, st, r)
    elif method == NVME_FORMAT:
        st.phase = "NVMe Format running inside the drive"
        ctx.log("Sending NVMe Format with User Data Erase (SES=1). The drive erases itself; this can take seconds to minutes.")
        rc, out = run(["nvme", "format", d.path, "--ses=1", "--force"], ctx)
        if rc != 0:
            rc, out = run(["nvme", "format", d.path, "-s", "1"], ctx, input_text="y\n")
        st.done = st.total
        if rc == 0:
            r.status, r.summary = PASS, "The NVMe drive erased all user data with its own Format command (Secure Erase Setting 1)."
        else:
            r.status, r.summary = ERROR, "The drive refused NVMe Format (exit {}).".format(rc)
            r.rec("Try Full-device TRIM or Zero-Fill, or the manufacturer's tool. The partition table has already been removed.")
    elif method == DISCARD:
        st.phase = "Discarding every block"
        rc, _ = run(["blkdiscard", "-f", d.path], ctx)
        if rc != 0:
            rc, _ = run(["blkdiscard", d.path], ctx)
        st.done = st.total
        if rc != 0:
            r.status, r.summary = ERROR, "blkdiscard failed (exit {}).".format(rc)
        else:
            zeros = _sample_zero(d, ctx)
            r.d("{} of 64 sampled regions read back as zeros.", zeros)
            if zeros == 64:
                r.status, r.summary = PASS, "Full-device TRIM done; the drive returns zeros everywhere."
            else:
                r.status, r.summary = WARN, "TRIM accepted, but {} of 64 samples still return old data (non-deterministic TRIM).".format(64 - zeros)
                r.rec("The drive erases trimmed blocks in the background; for guaranteed erasure use Zero-Fill or a firmware erase.")
    elif method == ATA_ERASE:
        st.phase = "ATA Secure Erase running inside the drive"
        pw = "NutsBolts"
        ctx.log("Setting temporary ATA user password '{}' (required by the erase command)...".format(pw))
        rc, _ = run(["hdparm", "--user-master", "u", "--security-set-pass", pw, d.path], ctx)
        if rc != 0:
            r.status, r.summary = ERROR, "The drive refused the temporary password (exit {}).".format(rc)
        else:
            t0 = time.time()
            rc, _ = run(["hdparm", "--user-master", "u", "--security-erase", pw, d.path], ctx)
            st.done = st.total
            if rc == 0:
                r.status, r.summary = PASS, "ATA Secure Erase completed in {}; the password was cleared by the erase.".format(fmt_dur(time.time() - t0))
            else:
                r.status, r.summary = ERROR, "Secure Erase failed (exit {}).".format(rc)
                r.rec("IMPORTANT: the drive may still be locked with the password 'NutsBolts'. Unlock with: "
                      "hdparm --user-master u --security-disable NutsBolts {}".format(d.path))
    if r.status == PASS and repartition:
        st.phase = "Creating new partition"
        fs = "exfat" if (d.removable or d.kind in (hardware.USB_FLASH, hardware.CARD)) and which("mkfs.exfat") else "ext4"
        run(["parted", "-s", d.path, "mklabel", "gpt", "mkpart", "primary", "1MiB", "100%"], ctx)
        run(["udevadm", "settle"], ctx)
        part = d.path + ("p1" if d.name[-1].isdigit() else "1")
        rc, _ = run(["mkfs." + fs, "-L", "NUTSBOLTS"] + (["-F"] if fs == "ext4" else []) + [part], ctx)
        r.d("New GPT partition {} formatted {} ({}).".format(part, fs, "ok" if rc == 0 else "FAILED, exit %d" % rc))
    elif r.status == PASS:
        r.d("Drive left blank (no partition table). Create one with GParted or parted before use.")
    hardware.refresh_disks()
    return r


def _zero_fill(ctx, d, verify, st, r):
    B = 4 << 20
    bad = 0
    with RawDevice(d.path, write=True, exclusive=True) as dev:
        buf = aligned(B)
        ss = dev.sector
        st.phase = "Writing zeros"
        ctx.log("Writing zeros to all {:,} sectors ({})...".format(dev.size // ss, fmt_bytes(dev.size)))
        t0 = last = time.time()
        off = 0
        while off < dev.size:
            ctx.check()
            n = min(B, dev.size - off)
            got, e = dev.write(off, buf, n)
            if got != n:
                ctx.log("Write error at LBA {:,}: {} - retrying sector by sector".format(off // ss, errtext(e)), "warn")
                for s in range(off, off + n, ss):
                    g, _ = dev.write(s, buf, ss)
                    if g != ss:
                        bad += 1
                        st.errors += 1
                        ctx.log("  sector LBA {:,} could not be written".format(s // ss), "bad")
            off += n
            st.done = off
            el = time.time() - t0
            st.mbps = off / 1e6 / el if el > 0.5 else 0
            ctx.set_progress((0.5 if verify else 1.0) * off / dev.size)
            if time.time() - last > 30:
                last = time.time()
                ctx.log("  {:.1f}% written, {:.0f} MB/s".format(100.0 * off / dev.size, st.mbps), "dim")
        r.d("Zero-fill: {} written in {} ({:.0f} MB/s), {} unwritable sector(s)", fmt_bytes(dev.size), fmt_dur(time.time() - t0), st.mbps, bad)
        mism = 0
        if verify:
            st.phase, st.done = "Verifying", 0
            zero = bytes(B)
            t0 = time.time()
            off = 0
            while off < dev.size:
                ctx.check()
                n = min(B, dev.size - off)
                got, e = dev.read(off, buf, n)
                if got != n or buf[:n] != zero[:n]:
                    mism += 1
                    ctx.log("Verify failed at LBA {:,}".format(off // ss), "bad")
                off += n
                st.done = off
                el = time.time() - t0
                st.mbps = off / 1e6 / el if el > 0.5 else 0
                ctx.set_progress(0.5 + 0.5 * off / dev.size)
            r.d("Verify: {} block(s) failed", mism)
    if bad == 0 and mism == 0:
        r.status, r.summary = PASS, "Every sector was overwritten with zeros" + (" and verified." if verify else ".")
    else:
        r.status, r.summary = WARN, "Wipe finished with {} unwritable sector(s) and {} failed verify block(s).".format(bad, mism)
        r.rec("Sectors that cannot be written even after a full wipe mean the drive has run out of spares. Replace it.")


def _sample_zero(d, ctx):
    B = 64 * 1024
    zeros = 0
    with RawDevice(d.path) as dev:
        buf = aligned(B)
        z = bytes(B)
        for i in range(64):
            off = (dev.size - B) * i // 64 // 4096 * 4096
            got, _ = dev.read(off, buf, B)
            if got == B and buf[:B] == z:
                zeros += 1
            ctx.set_progress((i + 1) / 64)
    return zeros


# ============================================================================= Platter Doctor

SCAN, RECOVER, REFRESH, DEEP = "Surface Scan", "Sector Recovery", "Magnetic Refresh", "Deep Refresh"
CELLS = 4000
STATE_NAMES = ["Untested", "Good", "Refreshed", "Slow", "Very slow", "Recovered", "Remapped", "Unreadable"]


class SurfaceJob:
    def __init__(self, mode=SCAN, retries=8, zero_bad=False, start_pct=0.0, end_pct=100.0):
        self.mode, self.retries, self.zero_bad, self.start_pct, self.end_pct = mode, retries, zero_bad, start_pct, end_pct


class SurfaceState:
    def __init__(self):
        self.map = bytearray(CELLS)
        self.start = self.end = self.pos = 0
        self.blocks = self.slow = self.very_slow = self.bad = self.recovered = self.rewritten = self.remapped = self.unrecoverable = 0
        self.mbps = 0.0
        self.began = time.time()
        self.bad_list = []

    def mark(self, off, length, s):
        if self.end <= self.start:
            return
        a = (off - self.start) * CELLS // (self.end - self.start)
        b = (off + length - 1 - self.start) * CELLS // (self.end - self.start)
        for i in range(max(0, a), min(CELLS - 1, b) + 1):
            if self.map[i] < s:
                self.map[i] = s


def write_block_reason(d):
    if d.is_system:
        return "Disk {} is the system disk ({}). Only Surface Scan (read-only) is available.".format(d.name, d.system_reason)
    if d.is_flash:
        return "Disk {} is a {}. It has no magnetic platters, so Recovery/Refresh would only add flash wear. Only Surface Scan is available.".format(d.name, d.kind_name)
    if d.kind == hardware.VIRTUAL:
        return "Disk {} is a virtual/RAID device; its physical drives can't be reached sector-by-sector. Only Surface Scan is available.".format(d.name)
    return None


JOURNAL = "/var/lib/nutsandbolts/deeprefresh.journal"
MAGIC = 0x314A424E


class Journal:
    """Crash-safety journal for Deep Refresh: CRC of every original sector before a block is inverted."""
    fh = None
    dirty = False

    @classmethod
    def open(cls):
        os.makedirs(os.path.dirname(JOURNAL), exist_ok=True)
        cls.fh = open(JOURNAL, "wb")

    @classmethod
    def begin(cls, disk, serial, off, length, unit, crcs):
        cls.dirty = True
        s = serial.encode()[:200]
        data = struct.pack("<IiH", MAGIC, 1, len(s)) + s + struct.pack("<16sQiiI", disk.encode()[:16], off, length, unit, len(crcs))
        data += struct.pack("<%dI" % len(crcs), *crcs)
        cls.fh.seek(0)
        cls.fh.write(data)
        cls.fh.flush()
        os.fsync(cls.fh.fileno())

    @classmethod
    def end(cls):
        cls.fh.seek(4)
        cls.fh.write(struct.pack("<i", 0))
        cls.fh.flush()
        os.fsync(cls.fh.fileno())
        cls.dirty = False

    @classmethod
    def close(cls):
        if cls.fh:
            cls.fh.close()
            cls.fh = None
        if not cls.dirty:
            try:
                os.remove(JOURNAL)
            except OSError:
                pass

    @staticmethod
    def pending():
        try:
            with open(JOURNAL, "rb") as f:
                b = f.read()
            magic, active, sl = struct.unpack_from("<IiH", b, 0)
            if magic != MAGIC or active != 1:
                return None
            p = 10
            serial = b[p:p + sl].decode(errors="replace")
            p += sl
            disk, off, length, unit, n = struct.unpack_from("<16sQiiI", b, p)
            p += struct.calcsize("<16sQiiI")
            crcs = struct.unpack_from("<%dI" % n, b, p)
            return {"disk": disk.rstrip(b"\0").decode(), "serial": serial, "offset": off, "length": length, "unit": unit, "crcs": crcs}
        except (OSError, struct.error, ValueError):
            return None

    @staticmethod
    def restore(e):
        d = hardware.find_disk(e["disk"])
        if d is None or (e["serial"] and d.serial != e["serial"]):
            return "The disk from the interrupted session (/dev/{}, serial {}) is not connected. Connect it and restart Nuts & Bolts.".format(e["disk"], e["serial"])
        with RawDevice(d.path, write=True) as dev:
            buf = aligned(e["length"])
            got, err = dev.read(e["offset"], buf, e["length"])
            if got != e["length"]:
                return "Could not read the interrupted block: " + errtext(err)
            fixed = unknown = 0
            u = e["unit"]
            for i, crc in enumerate(e["crcs"]):
                chunk = buf[i * u:(i + 1) * u]
                if zlib.crc32(chunk) & 0xFFFFFFFF == crc:
                    continue
                inv = bytes(x ^ 0xFF for x in chunk)
                if zlib.crc32(inv) & 0xFFFFFFFF == crc:
                    buf[i * u:(i + 1) * u] = inv
                    fixed += 1
                else:
                    unknown += 1
            if fixed:
                dev.write(e["offset"], buf, e["length"])
        os.remove(JOURNAL)
        return "Interrupted block restored: {} sector(s) re-inverted to their original data, {} unknown (torn write).".format(fixed, unknown)


def _invert(buf, n):
    buf[:n] = bytes(x ^ 0xFF for x in buf[:n]) if n <= 4096 else (int.from_bytes(buf[:n], "little") ^ ((1 << (8 * n)) - 1)).to_bytes(n, "little")


def _write_verify(dev, off, data_buf, scratch, n):
    got, _ = dev.write(off, data_buf, n)
    if got != n:
        return False
    got, _ = dev.read(off, scratch, n)
    return got == n and scratch[:n] == data_buf[:n]


def platter_doctor(ctx, job, st):
    d = ctx.disk
    writes = job.mode != SCAN
    if writes:
        why = write_block_reason(d)
        if why:
            return TestResult(ERROR, why)
        mounted = [mp for v in d.volumes for mp in v.mountpoints]
        if mounted:
            return TestResult(ERROR, "Write modes need exclusive access. Unmount these first: " + ", ".join(mounted))
    before = None
    if not d.is_nvme and which("smartctl"):
        before, _ = smart(d)
    t0 = time.time()
    if job.mode == DEEP:
        Journal.open()
    try:
        with RawDevice(d.path, write=writes, exclusive=writes) as dev:
            _engine(ctx, job, st, dev, d)
    except OSError as e:
        if e.errno == errno.EBUSY:
            return TestResult(ERROR, "The drive is busy (mounted, swap, LVM/RAID member or open elsewhere). Free it and try again.")
        raise
    finally:
        if job.mode == DEEP:
            Journal.close()
    r = TestResult()
    el = time.time() - t0
    r.d("Mode: {}", job.mode)
    r.d("Range: {} - {} ({})", fmt_bytes(st.start), fmt_bytes(st.end), fmt_bytes(st.end - st.start))
    r.d("Elapsed: {}, average {:.0f} MB/s", fmt_dur(el), (st.pos - st.start) / 1e6 / max(0.1, el))
    r.d("1 MB blocks scanned: {:,}", st.blocks)
    r.d("Slow blocks: {:,}, very slow blocks: {:,}", st.slow, st.very_slow)
    r.d("Unreadable sectors encountered: {:,}", st.bad)
    if writes:
        r.d("Sectors recovered (read after retries, rewritten): {:,}", st.recovered)
        r.d("Sectors overwritten with zeros to force remapping: {:,}", st.remapped)
        r.d("Blocks refreshed (rewritten and verified): {:,}", st.rewritten)
    r.d("Sectors still unreadable: {:,}", st.unrecoverable)
    for b in st.bad_list[:60]:
        r.d("  " + b)
    if before:
        after, _ = smart(d)
        for aid in (5, 196, 197, 198):
            a, b = smart_raw(before, aid), smart_raw(after or {}, aid)
            if a >= 0 and b >= 0:
                r.d("SMART {}: before {}, after {}{}", aid, a, b, "  (changed)" if a != b else "")
    if ctx.cancelled:
        r.status, r.summary = STOPPED, "Stopped by user at {}.".format(fmt_bytes(st.pos))
    elif st.unrecoverable:
        r.status, r.summary = FAIL, "{:,} sector(s) remain unreadable.".format(st.unrecoverable)
        r.rec("Copy off your data now. Enable 'zero-fill unrecoverable sectors' to force the drive to remap them (their contents are already lost)."
              if writes else "Bad sectors found. Back up the drive, then run Sector Recovery (drive must not be the system disk).")
    elif st.recovered or st.remapped or st.very_slow:
        r.status, r.summary = WARN, "Surface issues handled: {} recovered, {} remapped, {} very slow block(s).".format(st.recovered, st.remapped, st.very_slow)
        r.rec("The drive had weak or failing areas. Keep backups current and re-scan in a few weeks; growing counts mean it is wearing out.")
    else:
        r.status, r.summary = PASS, "Surface clean: {} read without errors{}.".format(fmt_bytes(st.end - st.start), " and refreshed" if writes else "")
    return r


def _engine(ctx, job, st, dev, d):
    B = 1 << 20
    ss = dev.sector
    unit = max(ss, d.phy_sec)
    if B % unit:
        unit = ss
    st.start = int(dev.size * job.start_pct / 100) // B * B
    st.end = dev.size if job.end_pct >= 100 else int(dev.size * job.end_pct / 100) // B * B
    if st.end <= st.start:
        st.end = min(dev.size, st.start + B)
    st.pos = st.start
    slow_ms, vslow_ms = (150, 600) if d.is_mechanical else (50, 250)
    refresh = job.mode in (REFRESH, DEEP)
    ctx.log("Platter Doctor: {} of {}, {} to {}, recovery unit {} bytes.".format(job.mode, d.path, fmt_bytes(st.start), fmt_bytes(st.end), unit))
    buf, vbuf, ubuf = aligned(B), aligned(B), aligned(max(unit, 4096))
    t0 = last_log = time.time()
    off = st.start
    while off < st.end:
        if ctx.cancelled:
            return
        n = min(B, st.end - off)
        t = time.perf_counter()
        got, e = dev.read(off, buf, n)
        ms = (time.perf_counter() - t) * 1000
        st.blocks += 1
        if got == n:
            state = 4 if ms > vslow_ms else 3 if ms > slow_ms else 1
            if state == 3:
                st.slow += 1
            if state == 4:
                st.very_slow += 1
                ctx.log("Very slow block at LBA {:,}: {:.0f} ms (weak sectors)".format(off // ss, ms), "warn")
            if refresh or (job.mode == RECOVER and state == 4):
                ok = _deep_block(dev, d, off, buf, vbuf, n, unit) if job.mode == DEEP else _write_verify(dev, off, buf, vbuf, n)
                if ok:
                    st.rewritten += 1
                    state = 2 if state == 1 else state
                else:
                    ctx.log("Refresh of block at LBA {:,} failed verification - checking each sector".format(off // ss), "bad")
                    state = _unit_pass(ctx, job, st, dev, off, n, unit, ubuf, vbuf, refresh, state)
            st.mark(off, n, state)
        else:
            ctx.log("Read error in block at LBA {:,} ({}) - examining each sector".format(off // ss, errtext(e)), "warn")
            st.mark(off, n, _unit_pass(ctx, job, st, dev, off, n, unit, ubuf, vbuf, refresh, 1))
        off += n
        st.pos = off
        el = time.time() - t0
        st.mbps = (st.pos - st.start) / 1e6 / el if el > 0.5 else 0
        ctx.set_progress((st.pos - st.start) / (st.end - st.start))
        if time.time() - last_log >= 60:
            last_log = time.time()
            ctx.log("  {:.2f}% at {:.0f} MB/s - slow {}, bad {}, recovered {}".format(
                100.0 * (st.pos - st.start) / (st.end - st.start), st.mbps, st.slow + st.very_slow, st.bad, st.recovered), "dim")


def _unit_pass(ctx, job, st, dev, off, n, unit, ubuf, vbuf, refresh, state):
    ss = dev.sector
    for u in range(off, off + n, unit):
        if ctx.cancelled:
            return state
        got, e = dev.read(u, ubuf, unit)
        if got == unit:
            if refresh:
                _write_verify(dev, u, ubuf, vbuf, unit)
            continue
        st.bad += 1
        where = "LBA {:,}-{:,}".format(u // ss, (u + unit) // ss - 1)
        if job.mode == SCAN:
            st.unrecoverable += 1
            state = 7
            st.bad_list.append("UNREADABLE " + where)
            ctx.log("  Unreadable: {} ({})".format(where, errtext(e)), "bad")
            continue
        recovered, attempt = False, 0
        for attempt in range(1, job.retries + 1):
            if ctx.cancelled:
                break
            far = (dev.size - (1 << 20)) // unit * unit if u < dev.size // 2 else 0
            dev.read(far, vbuf, unit)  # move the heads away and back
            got, _ = dev.read(u, ubuf, unit)
            if got == unit:
                recovered = True
                break
        if recovered:
            ok = _write_verify(dev, u, ubuf, vbuf, unit)
            st.recovered += 1
            state = max(state, 5)
            st.bad_list.append("RECOVERED {} after {} retries{}".format(where, attempt, ", rewritten" if ok else ", rewrite FAILED"))
            ctx.log("  Recovered {} on retry {}; data rewritten{}.".format(where, attempt, " and verified" if ok else " (verify failed)"), "good")
        elif job.zero_bad:
            ubuf[:unit] = bytes(unit)
            if _write_verify(dev, u, ubuf, vbuf, unit):
                st.remapped += 1
                state = max(state, 6)
                st.bad_list.append("ZEROED/REMAPPED " + where)
                ctx.log("  {} unrecoverable - overwritten with zeros; the drive remapped it and it now reads correctly.".format(where), "warn")
            else:
                st.unrecoverable += 1
                state = 7
                st.bad_list.append("DEAD " + where)
                ctx.log("  {} cannot be read or written - the drive is out of spare sectors.".format(where), "bad")
        else:
            st.unrecoverable += 1
            state = 7
            st.bad_list.append("UNREADABLE {} (after {} retries)".format(where, job.retries))
            ctx.log("  {} still unreadable after {} retries.".format(where, job.retries), "bad")
    return state


def _deep_block(dev, d, off, buf, scratch, n, unit):
    crcs = [zlib.crc32(buf[i:i + unit]) & 0xFFFFFFFF for i in range(0, n, unit)]
    Journal.begin(d.name, d.serial, off, n, unit, crcs)
    _invert(buf, n)
    got, _ = dev.write(off, buf, n)
    pass1 = got == n and dev.read(off, scratch, n)[0] == n and scratch[:n] == buf[:n]
    _invert(buf, n)
    pass2 = _write_verify(dev, off, buf, scratch, n) or _write_verify(dev, off, buf, scratch, n)
    if not pass2:
        raise IOError("Deep Refresh could not restore the block at LBA {:,}. Stopping; the crash journal was kept and will be offered on next launch.".format(off // dev.sector))
    Journal.end()
    return pass1
