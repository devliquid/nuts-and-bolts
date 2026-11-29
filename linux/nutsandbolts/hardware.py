"""Hardware discovery (CPU, RAM, block devices), SMART via smartctl, and raw sector I/O."""
import errno
import fcntl
import glob
import json
import mmap
import os
import platform
import re
import struct
import sys

from .core import capture, read, which, fmt_bytes

HDD, SSD, NVME, USB_FLASH, USB_HDD, CARD, VIRTUAL, UNKNOWN = range(8)
KIND_NAMES = {HDD: "Mechanical HDD", SSD: "SATA/SAS SSD", NVME: "NVMe SSD", USB_FLASH: "USB flash / USB SSD",
              USB_HDD: "USB mechanical HDD", CARD: "Memory card", VIRTUAL: "Virtual / RAID volume", UNKNOWN: "Unknown type"}
SYSTEM_MOUNTS = ("/", "/boot", "/boot/efi", "/efi", "/usr", "/var", "/home")


class Volume:
    def __init__(self):
        self.name = self.path = self.fstype = self.label = ""
        self.mountpoints = []
        self.size = self.free = self.total = 0
        self.disk = ""

    @property
    def mounted(self):
        return bool(self.mountpoints)

    @property
    def display(self):
        where = self.mountpoints[0] if self.mountpoints else "not mounted"
        return "{} ({}{})".format(self.path, self.fstype or "no filesystem", ", " + where)


class Disk:
    def __init__(self):
        self.name = self.path = self.model = self.serial = self.firmware = self.tran = ""
        self.rota = False
        self.removable = False
        self.size = 0
        self.log_sec = self.phy_sec = 512
        self.disc_gran = 0
        self.volumes = []
        self.all_mounts = []
        self.is_system = False
        self.system_reason = ""
        self.kind = UNKNOWN

    @property
    def kind_name(self):
        return KIND_NAMES[self.kind]

    @property
    def is_mechanical(self):
        return self.kind in (HDD, USB_HDD)

    @property
    def is_flash(self):
        return self.kind in (SSD, NVME, USB_FLASH, CARD)

    @property
    def is_nvme(self):
        return self.kind == NVME

    @property
    def trim(self):
        return self.disc_gran > 0

    @property
    def title(self):
        return "Disk {}: {}".format(self.name, self.model or "(unnamed)")

    @property
    def mounts_text(self):
        return " ".join(self.all_mounts) if self.all_mounts else "not mounted"

    @property
    def summary(self):
        return "{} | {} | {} | {}".format(self.title, self.kind_name, fmt_bytes(self.size), self.mounts_text)

    @property
    def bus_name(self):
        return (self.tran or "unknown").upper()


class SystemSummary:
    def __init__(self):
        self.machine = platform.node()
        self.os = self.cpu = self.board = self.bios = ""
        self.cores = self.threads = self.max_mhz = 0
        self.l2_kb = self.l3_kb = 0
        self.ram_total = 0
        self.ram_modules = 0
        self.uptime = 0.0


disks = []
system = SystemSummary()


def refresh_all():
    refresh_system()
    refresh_disks()


def _os_name():
    txt = read("/etc/os-release")
    m = re.search(r'^PRETTY_NAME="?([^"\n]+)"?', txt, re.M)
    return (m.group(1) if m else platform.system()) + " (kernel " + platform.release() + ")"


def refresh_system():
    global system
    s = SystemSummary()
    s.os = _os_name()
    cpuinfo = read("/proc/cpuinfo")
    m = re.search(r"^model name\s*:\s*(.+)$", cpuinfo, re.M)
    s.cpu = m.group(1).strip() if m else platform.processor() or "Unknown CPU"
    s.threads = os.cpu_count() or 1
    cores = set()
    phys = core = None
    for line in cpuinfo.splitlines():
        if line.startswith("physical id"):
            phys = line.split(":")[1].strip()
        elif line.startswith("core id"):
            core = line.split(":")[1].strip()
            cores.add((phys, core))
    s.cores = len(cores) or s.threads
    mx = read("/sys/devices/system/cpu/cpu0/cpufreq/cpuinfo_max_freq")
    s.max_mhz = int(mx) // 1000 if mx.isdigit() else 0
    if not s.max_mhz:
        m = re.search(r"^cpu MHz\s*:\s*([\d.]+)", cpuinfo, re.M)
        s.max_mhz = int(float(m.group(1))) if m else 0
    for idx in glob.glob("/sys/devices/system/cpu/cpu0/cache/index*"):
        lvl, size = read(idx + "/level"), read(idx + "/size")
        if size.endswith("K") and size[:-1].isdigit():
            kb = int(size[:-1])
        elif size.endswith("M") and size[:-1].isdigit():
            kb = int(size[:-1]) * 1024
        else:
            continue
        if lvl == "2":
            s.l2_kb = kb
        elif lvl == "3":
            s.l3_kb = kb
    m = re.search(r"^MemTotal:\s*(\d+)", read("/proc/meminfo"), re.M)
    s.ram_total = int(m.group(1)) * 1024 if m else 0
    s.ram_modules = len(dimm_list())
    s.board = (read("/sys/class/dmi/id/board_vendor") + " " + read("/sys/class/dmi/id/board_name")).strip()
    s.bios = " ".join(x for x in (read("/sys/class/dmi/id/bios_vendor"), read("/sys/class/dmi/id/bios_version"),
                                  read("/sys/class/dmi/id/bios_date")) if x)
    up = read("/proc/uptime").split()
    s.uptime = float(up[0]) if up else 0.0
    system = s


def dimm_list():
    """Installed memory modules from dmidecode (needs root)."""
    if not which("dmidecode"):
        return []
    out = capture(["dmidecode", "-t", "17"])
    mods = []
    for block in out.split("\n\n"):
        if "Memory Device" not in block:
            continue
        f = {}
        for line in block.splitlines():
            if ":" in line:
                k, v = line.split(":", 1)
                f[k.strip()] = v.strip()
        size = f.get("Size", "")
        if not size or "No Module" in size or size.startswith("0"):
            continue
        mods.append(f)
    return mods


def _int(v, default=0):
    try:
        return int(v)
    except (TypeError, ValueError):
        try:
            return int(float(v))
        except (TypeError, ValueError):
            return default


def _swap_devices():
    devs = []
    for line in read("/proc/swaps").splitlines()[1:]:
        parts = line.split()
        if parts:
            devs.append(os.path.realpath(parts[0]))
    return devs


def refresh_disks():
    global disks
    found = []
    if not which("lsblk"):
        disks = found
        return
    cols = "NAME,KNAME,TYPE,SIZE,MODEL,SERIAL,REV,TRAN,ROTA,RM,DISC-GRAN,LOG-SEC,PHY-SEC,MOUNTPOINT,FSTYPE,LABEL"
    out = capture(["lsblk", "-J", "-b", "-o", cols])
    try:
        tree = json.loads(out).get("blockdevices", [])
    except ValueError:
        tree = []
    swaps = _swap_devices()
    app_path = os.path.realpath(os.path.dirname(os.path.abspath(__file__)))
    for dev in tree:
        name = dev.get("name") or dev.get("kname") or ""
        if dev.get("type") != "disk" or name.startswith(("zram", "loop", "ram", "sr")):
            continue
        d = Disk()
        d.name = name
        d.path = "/dev/" + name
        d.model = (dev.get("model") or "").strip()
        d.serial = (dev.get("serial") or "").strip()
        d.firmware = (dev.get("rev") or "").strip()
        d.tran = (dev.get("tran") or "").strip().lower()
        d.rota = str(dev.get("rota")).lower() in ("1", "true")
        d.removable = str(dev.get("rm")).lower() in ("1", "true")
        d.size = _int(dev.get("size"))
        d.log_sec = _int(dev.get("log-sec"), 512) or 512
        d.phy_sec = _int(dev.get("phy-sec"), 512) or 512
        d.disc_gran = _int(dev.get("disc-gran"))
        if d.size <= 0:
            continue
        reasons = []

        def walk(node, top):
            mp = node.get("mountpoint")
            path = "/dev/" + (node.get("name") or "")
            if mp:
                d.all_mounts.append(mp)
                if mp in SYSTEM_MOUNTS:
                    reasons.append("{} is mounted from this disk".format(mp))
                elif app_path.startswith(mp.rstrip("/") + "/"):
                    reasons.append("Nuts & Bolts is running from " + mp)
            if os.path.realpath(path) in swaps or mp == "[SWAP]":
                reasons.append("swap space on " + path)
            for child in node.get("children") or []:
                walk(child, False)

        for child in dev.get("children") or []:
            v = Volume()
            v.name = child.get("name") or ""
            v.path = "/dev/" + v.name
            v.fstype = child.get("fstype") or ""
            v.label = child.get("label") or ""
            v.size = _int(child.get("size"))
            v.disk = d.name
            mps = []

            def collect(node):
                if node.get("mountpoint") and node.get("mountpoint") != "[SWAP]":
                    mps.append(node.get("mountpoint"))
                for c in node.get("children") or []:
                    collect(c)

            collect(child)
            v.mountpoints = mps
            if mps:
                try:
                    st = os.statvfs(mps[0])
                    v.free = st.f_bavail * st.f_frsize
                    v.total = st.f_blocks * st.f_frsize
                except OSError:
                    pass
            d.volumes.append(v)
        walk(dev, True)
        if reasons:
            d.is_system = True
            d.system_reason = ", ".join(sorted(set(reasons)))
        if d.tran == "nvme" or name.startswith("nvme"):
            d.kind = NVME
        elif d.tran == "usb":
            d.kind = USB_HDD if d.rota else USB_FLASH
        elif d.tran == "mmc" or name.startswith("mmcblk"):
            d.kind = CARD
        elif name.startswith(("md", "dm-", "vd", "xvd")) or "virtual" in d.model.lower():
            d.kind = VIRTUAL
        elif d.rota:
            d.kind = HDD
        else:
            d.kind = SSD
        found.append(d)
    disks = found


def find_disk(name):
    for d in disks:
        if d.name == name:
            return d
    return None


# --------------------------------------------------------------------------- SMART

ATTR_NAMES = {1: "Raw Read Error Rate", 5: "Reallocated Sectors Count", 9: "Power-On Hours", 10: "Spin Retry Count",
              12: "Power Cycle Count", 184: "End-to-End Error", 187: "Reported Uncorrectable Errors",
              188: "Command Timeout", 190: "Airflow Temperature", 194: "Temperature", 196: "Reallocation Event Count",
              197: "Current Pending Sector Count", 198: "Offline Uncorrectable Sectors", 199: "UltraDMA CRC Error Count"}


def smart(disk):
    """Returns (data_dict, error_text). Uses smartctl JSON output (smartmontools 7+)."""
    if not which("smartctl"):
        return None, "smartctl is not installed. Use Repair Toolbox > Install Diagnostic Tools (package 'smartmontools')."
    out = capture(["smartctl", "-j", "-a", disk.path], timeout=60)
    try:
        data = json.loads(out)
    except ValueError:
        return None, "smartctl returned no readable data."
    msgs = [m.get("string", "") for m in data.get("smartctl", {}).get("messages", [])]
    if "smart_status" not in data and "ata_smart_attributes" not in data and "nvme_smart_health_information_log" not in data:
        return None, "The drive or its adapter did not return S.M.A.R.T. data ({}). USB bridges and RAID controllers often block it.".format(
            "; ".join(msgs) or "no details")
    return data, None


def smart_raw(data, attr_id):
    for a in data.get("ata_smart_attributes", {}).get("table", []):
        if a.get("id") == attr_id:
            return _int(a.get("raw", {}).get("value"), -1)
    return -1


# --------------------------------------------------------------------------- raw I/O

BLKSSZGET = 0x1268
BLKDISCARD = 0x1277


class RawDevice:
    """Direct sector access to a block device, bypassing the page cache (O_DIRECT)."""

    def __init__(self, path, write=False, exclusive=False):
        flags = (os.O_RDWR if write else os.O_RDONLY) | getattr(os, "O_DIRECT", 0)
        if exclusive:
            flags |= os.O_EXCL
        if write:
            flags |= getattr(os, "O_SYNC", 0)
        try:
            self.fd = os.open(path, flags)
        except OSError as e:
            if e.errno == errno.EINVAL:  # filesystem/driver without O_DIRECT
                self.fd = os.open(path, flags & ~getattr(os, "O_DIRECT", 0))
            else:
                raise
        self.size = os.lseek(self.fd, 0, os.SEEK_END)
        try:
            buf = fcntl.ioctl(self.fd, BLKSSZGET, struct.pack("I", 0))
            self.sector = struct.unpack("I", buf)[0] or 512
        except OSError:
            self.sector = 512

    def read(self, offset, buf, n):
        """Reads n bytes into an mmap buffer. Returns (bytes_read, errno)."""
        try:
            got = os.preadv(self.fd, [memoryview(buf)[:n]], offset)
            return got, 0
        except OSError as e:
            return -1, e.errno

    def write(self, offset, buf, n):
        try:
            return os.pwritev(self.fd, [memoryview(buf)[:n]], offset), 0
        except OSError as e:
            return -1, e.errno

    def close(self):
        try:
            os.close(self.fd)
        except OSError:
            pass

    def __enter__(self):
        return self

    def __exit__(self, *a):
        self.close()


def aligned(n):
    """Page-aligned buffer suitable for O_DIRECT."""
    return mmap.mmap(-1, max(n, mmap.PAGESIZE))


def errtext(code):
    return "{} (errno {})".format(os.strerror(code), code) if code else "short read"
