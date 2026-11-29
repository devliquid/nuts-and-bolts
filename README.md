# Nuts & Bolts

**A PC technician's workbench for testing and repairing CPUs, memory and drives, for Windows and Linux.**

Nuts & Bolts runs a broad set of hardware tests and explains each one in plain language: what it does, whether it's safe, and how to read the result. It offers hardware-safe fixes for what it finds and saves a PDF or text report when a run finishes.

| Edition | Folder | Built with | Runs on |
|---|---|---|---|
| Windows | [`windows/`](windows) | C# / WinForms (.NET Framework 4.8, ships with Windows) | Windows 10 / 11 |
| Linux | [`linux/`](linux) | Python 3 + Tkinter (standard library only) | Any modern distro |

Both editions have the same eight stations:

1. **Workbench**: what's inside the PC, plus a one-click Quick Inspection.
2. **CPU Bench**: self-verifying torture tests (integer, floating-point, prime sieve, Mersenne Lucas-Lehmer, Linpack-style solver, AES/SHA test vectors), per-core consistency, sustained-load throttling, benchmark, and machine-check error logs.
3. **Memory Bench**: walking 1s/0s, own-address, solid bits, checkerboard, March C-, random pattern, block move, modulo-20, bit-fade retention, bandwidth, module inventory, plus the boot-time / ECC memory checks.
4. **Storage Bench**: SMART (SATA) and NVMe health logs, raw-sector sequential and random benchmarks, surface sampling, a free-space write/read-back verify, read-only filesystem checks, TRIM status, and storage error logs. Covers HDDs, SATA SSDs, NVMe, USB drives and memory cards.
5. **Repair Toolbox**: filesystem repair, bad-sector recovery, system-file repair (Windows), TRIM, the boot-time memory test, CPU throttle reset, bus rescan, clear read-only, temp cleanup, the drive's built-in self-test (Linux).
6. **Low-Level Format**: zero-fill (any drive), plus firmware erase where the drive supports it: NVMe Format, ATA Secure Erase (Linux), Windows Reinitialize Media, and full-device TRIM.
7. **Platter Doctor**: sector-level maintenance for mechanical drives. Surface Scan (read-only), Sector Recovery (retries and rewrites weak sectors), Magnetic Refresh (rewrites every block in place and verifies it) and Deep Refresh (bit-flip exercise, with a crash-recovery journal). It includes a live surface map.
8. **Reports**: every result from the session, saved as PDF or text.

If a drive or volume doesn't support a tool, that tool is disabled and the app asks you to pick a supported drive.

## Safety

- Tests are **non-destructive**. RAM tests write only to memory the app reserved itself. Drive tests are read-only, except the write/verify test, which uses a temporary file in free space.
- The **system disk is protected**: the Windows/root disk, swap/page-file disks and the disk the app runs from can't be wiped or refreshed.
- Destructive tools (Low-Level Format, and Platter Doctor's write modes) need explicit confirmation. A wipe also requires typing `ERASE <disk>`.

## Honest limits

- No tool can run "every known test". This is the standard industry set.
- A **true factory low-level format** (writing servo tracks) has been impossible outside the factory since the early 1990s. "Low-level format" here means zero-fill or a firmware erase, which is what every modern LLF tool does.
- Platter Doctor works **beneath the filesystem** on raw sectors, but still goes through the OS disk driver. Fully OS-independent repair needs a bootable environment.
- RAM tests inside the OS can't reach memory the OS is using. Use Windows Memory Diagnostic or memtest86+ (both can be scheduled from the Repair Toolbox) for full coverage.

## Windows

Build (no SDK needed, uses the C# compiler that ships with Windows):

```powershell
.\windows\build.ps1
```

This produces `NutsAndBolts.exe` in the repository root. It asks for administrator rights when it starts, because raw hardware access requires them. Ready-built exes are on the [Releases page](https://github.com/devliquid/nuts-and-bolts/releases/latest).

## Linux

**Easiest:** grab a package from the [latest release](https://github.com/devliquid/nuts-and-bolts/releases/latest):

```sh
chmod +x NutsAndBolts-*-x86_64.AppImage && ./NutsAndBolts-*-x86_64.AppImage   # any distro, self-contained
sudo apt install ./nutsandbolts_*_all.deb                 # Debian / Ubuntu / Mint
tar xzf nutsandbolts-*-linux.tar.gz && cd nutsandbolts-*   # any other distro
sudo ./install.sh
```

**From source:** requires Python 3.8+, Tkinter, and ideally `smartmontools nvme-cli hdparm dmidecode`.

```sh
# Debian/Ubuntu
sudo apt install python3-tk smartmontools nvme-cli hdparm dmidecode
cd linux
./nutsandbolts.sh            # run in place (asks for root via pkexec/sudo)
sudo ./install.sh            # or install to /opt with a menu entry and the 'nutsandbolts' command
```

Headless self-test of every non-destructive test, which writes PDF and text reports:

```sh
sudo ./nutsandbolts.sh --selftest ./reports
```

## CI

Every push runs [`.github/workflows/ci.yml`](.github/workflows/ci.yml). It runs the full non-destructive Linux self-test as root on Ubuntu, runs a GUI smoke test as root and as a normal user (with a screenshot of every page), and builds the Windows exe. Publishing a release triggers [`.github/workflows/release.yml`](.github/workflows/release.yml), which builds the `.deb`, the tarball and a self-contained AppImage (bundled Python 3.12 + Tk), tests all three (the AppImage also on a Debian system with no Python), and attaches them to the release.

## License

[MIT](LICENSE) © 2026 devliquid. Nuts & Bolts is provided as-is, without warranty; back up important data before using the wipe or write-mode tools.
