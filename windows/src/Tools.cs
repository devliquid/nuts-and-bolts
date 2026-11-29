using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace NutsAndBolts
{
    internal enum ToolTarget { None, Volume, Disk }

    internal sealed class RepairTool
    {
        public string Id, Name, What, Safety, When;
        public ToolTarget Target;
        /// <summary>Returns null when the tool can work on the target, otherwise the reason it cannot.</summary>
        public Func<object, string> Supports;
        public Func<TestContext, TestResult> Run;
    }

    // =====================================================================================
    //  Repair Toolbox
    // =====================================================================================
    internal static class RepairTools
    {
        public static List<RepairTool> Build()
        {
            var l = new List<RepairTool>();
            l.Add(new RepairTool
            {
                Id = "fix.chkdsk", Name = "CHKDSK Repair (fix file system errors)", Target = ToolTarget.Volume,
                What = "Runs 'chkdsk X: /f'. CHKDSK locks the volume and repairs file-system damage: lost clusters, cross-linked files, bad directory entries, an incorrect free-space map and the dirty bit. If the volume is in use (always true for the Windows drive) the repair is scheduled for the next restart.",
                Safety = "Hardware-safe. It only rewrites file-system bookkeeping. Damaged files that cannot be reconstructed may be moved to a FOUND.000 folder, so back up important data first when possible.",
                When = "Use when the Storage Bench reports CHKDSK problems, a dirty volume, or NTFS corruption events.",
                Run = c => Chkdsk(c, "/f"),
                Supports = FsIs("CHKDSK", "NTFS", "FAT", "FAT32", "exFAT")
            });
            l.Add(new RepairTool
            {
                Id = "fix.chkdskr", Name = "CHKDSK Bad-Sector Recovery (/r)", Target = ToolTarget.Volume,
                What = "Runs 'chkdsk X: /r': everything /f does, plus it reads every sector that belongs to the volume, recovers readable data from bad sectors, and marks bad clusters so Windows never uses them again.",
                Safety = "Hardware-safe (reads, plus file-system updates). It can take hours on a large mechanical drive. On the Windows drive it is scheduled for the next restart.",
                When = "Use when bad sectors were found and you want the file system to stop using them.",
                Run = c => Chkdsk(c, "/r"),
                Supports = FsIs("CHKDSK", "NTFS", "FAT", "FAT32", "exFAT")
            });
            l.Add(new RepairTool
            {
                Id = "fix.spot", Name = "Online Scan & Spot-Fix (NTFS)", Target = ToolTarget.Volume,
                What = "Uses Windows' self-healing NTFS engine: 'Repair-Volume -Scan' finds corruption while the volume stays online, then '-SpotFix' briefly takes it offline to fix only the problems found. Much faster than a full CHKDSK.",
                Safety = "Hardware-safe. The volume is unavailable for a few seconds during the spot fix.",
                When = "Quick first attempt at fixing minor NTFS errors.",
                Run = SpotFix,
                Supports = FsIs("Online spot-fix", "NTFS")
            });
            l.Add(new RepairTool
            {
                Id = "fix.sfc", Name = "System File Checker (sfc /scannow)", Target = ToolTarget.None,
                What = "Scans every protected Windows system file and replaces corrupted or modified ones with the correct versions from the component store.",
                Safety = "Safe. Only Windows' own files are restored; your files are not touched.",
                When = "Use after disk errors, crashes or blue screens that may have damaged Windows files.",
                Run = c => Simple(c, "sfc.exe", "/scannow", "System File Checker")
            });
            l.Add(new RepairTool
            {
                Id = "fix.dism", Name = "Repair Windows Image (DISM RestoreHealth)", Target = ToolTarget.None,
                What = "Runs 'DISM /Online /Cleanup-Image /RestoreHealth', which checks the component store (the source SFC repairs from) and downloads clean copies of damaged components from Windows Update.",
                Safety = "Safe. Needs an internet connection; takes 5-20 minutes.",
                When = "Run when SFC reports it could not fix some files, then run SFC again.",
                Run = c => Simple(c, "dism.exe", "/Online /Cleanup-Image /RestoreHealth", "DISM")
            });
            l.Add(new RepairTool
            {
                Id = "fix.optimize", Name = "Optimize Drive (Defrag HDD / Re-TRIM SSD)", Target = ToolTarget.Volume,
                What = "Runs Windows' storage optimizer on the volume. On a mechanical drive it defragments files so the heads move less. On an SSD it sends a full re-TRIM so the drive knows every free block, instead of defragmenting (which would only add wear).",
                Safety = "Safe. Windows picks the right action for the drive type automatically.",
                When = "Slow mechanical drive, or an SSD whose write speed has dropped.",
                Run = Optimize,
                Supports = FsIs("The drive optimizer", "NTFS", "ReFS", "FAT32")
            });
            l.Add(new RepairTool
            {
                Id = "fix.trim", Name = "Enable TRIM", Target = ToolTarget.None,
                What = "Sets 'fsutil behavior set DisableDeleteNotify 0' so Windows sends TRIM commands to SSDs for NTFS and ReFS volumes.",
                Safety = "Safe. This is the Windows default; it was probably turned off by a tweak tool.",
                When = "When the TRIM status test reports that Windows is not sending TRIM.",
                Run = EnableTrim
            });
            l.Add(new RepairTool
            {
                Id = "fix.mdsched", Name = "Schedule Windows Memory Diagnostic (full RAM test at boot)", Target = ToolTarget.None,
                What = "Opens Windows Memory Diagnostic, which restarts the PC and tests ALL installed RAM before Windows loads, including the memory Windows normally occupies. Results appear after the next login and in Memory Bench > Diagnostic History.",
                Safety = "Safe. You choose 'Restart now' or 'Check next time I start'. Save your work first.",
                When = "When the in-Windows memory tests found errors, or for a complete RAM check.",
                Run = MdSched
            });
            l.Add(new RepairTool
            {
                Id = "fix.power", Name = "Reset CPU Power Limits (max processor state)", Target = ToolTarget.None,
                What = "Sets 'Maximum processor state' back to 100% and 'Minimum processor state' to 5% on the active power plan (plugged in and on battery). These are often lowered by battery-saver tweaks and leave the CPU permanently throttled.",
                Safety = "Safe. Only these two power-plan values on the current plan change; the plan itself stays as it is.",
                When = "Low benchmark scores or poor multi-core scaling without high temperatures.",
                Run = Power
            });
            l.Add(new RepairTool
            {
                Id = "fix.rescan", Name = "Rescan Storage Bus (find missing drives)", Target = ToolTarget.None,
                What = "Asks Windows to re-enumerate every storage controller ('diskpart rescan') so newly connected or 'missing' drives are detected without rebooting.",
                Safety = "Safe and read-only.",
                When = "A drive you just connected does not appear.",
                Run = Rescan
            });
            l.Add(new RepairTool
            {
                Id = "fix.online", Name = "Bring Disk Online & Clear Read-Only Flag", Target = ToolTarget.Disk,
                What = "Uses diskpart to bring an 'Offline' disk online and to clear the Windows read-only attribute. Windows sometimes leaves disks offline after a signature collision, or marks them read-only after errors.",
                Safety = "Safe. No data is changed; the disk simply becomes usable again.",
                When = "A disk shows as Offline or 'write protected' in Disk Management.",
                Run = Online,
                Supports = o => { var d = o as DiskInfo; return d != null && d.Kind == DriveKind.Virtual && d.BusType == 15 ? "This is a file-backed virtual disk; attach it with Disk Management instead." : null; }
            });
            l.Add(new RepairTool
            {
                Id = "fix.temp", Name = "Clean Temporary Files", Target = ToolTarget.None,
                What = "Deletes temporary files older than 24 hours from your user temp folder and the Windows temp folder. Files that are in use are skipped.",
                Safety = "Safe. Only temporary files are removed; locked or recent files are left alone.",
                When = "A drive is nearly full (SSDs slow down and HDDs fragment badly when full).",
                Run = CleanTemp
            });
            return l;
        }

        static Func<object, string> FsIs(string tool, params string[] fs)
        {
            return o =>
            {
                var v = o as VolumeInfo;
                if (v == null) return "Pick a volume.";
                if (v.Letters.Length == 0) return tool + " needs a volume with a drive letter.";
                if (!fs.Any(f => f.Equals(v.FileSystem, StringComparison.OrdinalIgnoreCase)))
                    return tool + " does not work on " + (v.FileSystem.Length > 0 ? v.FileSystem : "unformatted/RAW") + " volumes. It supports: " + string.Join(", ", fs) + ".";
                return null;
            };
        }

        static TestResult Chkdsk(TestContext c, string sw)
        {
            string L = c.Volume.FirstLetter;
            c.Log("Running chkdsk {0} {1} ...", L, sw);
            var cap = new StringBuilder();
            // Answer "Y" to "schedule at next restart" / "force dismount" prompts.
            int code = Proc.Run(Proc.Sys32("chkdsk.exe"), L + " " + sw, "Y\r\nY\r\n", c.Sink, c.Token, cap);
            string o = cap.ToString();
            bool scheduled = o.IndexOf("next time the system restarts", StringComparison.OrdinalIgnoreCase) >= 0 || o.IndexOf("will be checked", StringComparison.OrdinalIgnoreCase) >= 0;
            var r = new TestResult();
            r.D("Volume {0}, exit code {1}", c.Volume.Display, code);
            if (scheduled) { r.Status = TestStatus.Info; r.Summary = "The volume is in use - the repair is scheduled for the next restart."; r.Rec("Restart the PC to let CHKDSK run before Windows loads."); }
            else if (code == 0) { r.Status = TestStatus.Pass; r.Summary = "CHKDSK found no problems."; }
            else if (code == 1) { r.Status = TestStatus.Pass; r.Summary = "CHKDSK found errors and fixed them."; }
            else { r.Status = TestStatus.Warn; r.Summary = "CHKDSK could not complete all repairs (exit code " + code + ")."; r.Rec("Review the log. If bad sectors are involved, back up data and run Platter Doctor."); }
            return r;
        }

        static TestResult SpotFix(TestContext c)
        {
            string L = c.Volume.FirstLetter.Substring(0, 1);
            var cap = new StringBuilder();
            int code = Proc.Run(Proc.Sys32(@"WindowsPowerShell\v1.0\powershell.exe"), "-NoProfile -ExecutionPolicy Bypass -Command \"$r = Repair-Volume -DriveLetter " + L + " -Scan; 'Scan result: ' + $r; if ($r -ne 'NoErrorsFound') { $f = Repair-Volume -DriveLetter " + L + " -SpotFix; 'Spot-fix result: ' + $f }\"", null, c.Sink, c.Token, cap);
            string o = cap.ToString();
            var r = new TestResult();
            foreach (var line in o.Split('\n').Where(x => x.Trim().Length > 0)) r.D(line.Trim());
            if (o.Contains("NoErrorsFound")) { r.Status = TestStatus.Pass; r.Summary = "Online scan found no errors."; }
            else if (o.Contains("Spot-fix result: NoErrorsFound") || o.Contains("Spot-fix result: ErrorsFixed")) { r.Status = TestStatus.Pass; r.Summary = "Errors were found and spot-fixed."; }
            else if (code != 0) { r.Status = TestStatus.Error; r.Summary = "Repair-Volume failed (exit " + code + ")."; r.Rec("Use CHKDSK Repair instead (FAT/exFAT volumes don't support spot-fix)."); }
            else { r.Status = TestStatus.Warn; r.Summary = "Repair-Volume result: " + o.Trim(); r.Rec("If problems remain, run CHKDSK Repair."); }
            return r;
        }

        static TestResult Simple(TestContext c, string exe, string args, string name)
        {
            var cap = new StringBuilder();
            int code = Proc.Run(Proc.Sys32(exe), args, null, c.Sink, c.Token, cap);
            string o = cap.ToString();
            var r = new TestResult();
            r.D("{0} {1} exit code {2}", exe, args, code);
            foreach (var line in o.Split('\n').Where(x => x.Trim().Length > 0).Reverse().Take(6).Reverse()) r.D(line.Trim());
            if (o.IndexOf("did not find any integrity violations", StringComparison.OrdinalIgnoreCase) >= 0) { r.Status = TestStatus.Pass; r.Summary = "No integrity violations found."; }
            else if (o.IndexOf("successfully repaired", StringComparison.OrdinalIgnoreCase) >= 0) { r.Status = TestStatus.Pass; r.Summary = "Corrupt files were found and repaired."; r.Rec("Restart the PC to finish the repair."); }
            else if (o.IndexOf("unable to fix", StringComparison.OrdinalIgnoreCase) >= 0) { r.Status = TestStatus.Warn; r.Summary = "Some corrupt files could not be repaired."; r.Rec("Run 'Repair Windows Image (DISM)' and then System File Checker again."); }
            else if (code == 0) { r.Status = TestStatus.Pass; r.Summary = name + " completed successfully."; }
            else { r.Status = TestStatus.Warn; r.Summary = name + " finished with exit code " + code + "."; }
            return r;
        }

        static TestResult Optimize(TestContext c)
        {
            var cap = new StringBuilder();
            int code = Proc.Run(Proc.Sys32("defrag.exe"), c.Volume.FirstLetter + " /O /U /V", null, c.Sink, c.Token, cap);
            var r = new TestResult(code == 0 ? TestStatus.Pass : TestStatus.Warn, code == 0 ? "Drive optimized." : "Optimizer exit code " + code + " (the volume type may not support optimization).");
            r.D("Volume {0}", c.Volume.Display);
            return r;
        }

        static TestResult EnableTrim(TestContext c)
        {
            var cap = new StringBuilder();
            Proc.Run(Proc.Sys32("fsutil.exe"), "behavior set DisableDeleteNotify NTFS 0", null, c.Sink, c.Token, cap);
            Proc.Run(Proc.Sys32("fsutil.exe"), "behavior set DisableDeleteNotify ReFS 0", null, c.Sink, c.Token, cap);
            string q = Proc.Capture(Proc.Sys32("fsutil.exe"), "behavior query DisableDeleteNotify");
            c.Log(q);
            bool ok = q.Replace(" ", "").IndexOf("NTFSDisableDeleteNotify=0", StringComparison.OrdinalIgnoreCase) >= 0;
            return new TestResult(ok ? TestStatus.Pass : TestStatus.Warn, ok ? "TRIM is enabled." : "Could not confirm TRIM state: " + q.Trim());
        }

        static TestResult MdSched(TestContext c)
        {
            try { Process.Start(new ProcessStartInfo(Proc.Sys32("mdsched.exe")) { UseShellExecute = true }); }
            catch (Exception ex) { return new TestResult(TestStatus.Error, "Could not open Windows Memory Diagnostic: " + ex.Message); }
            c.Log("Windows Memory Diagnostic opened - choose when to restart.");
            return new TestResult(TestStatus.Info, "Windows Memory Diagnostic was opened. Choose 'Restart now' or 'Check next time'.");
        }

        static TestResult Power(TestContext c)
        {
            string pc = Proc.Sys32("powercfg.exe");
            var cap = new StringBuilder();
            int e = 0;
            e |= Proc.Run(pc, "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMAX 100", null, c.Sink, c.Token, cap);
            e |= Proc.Run(pc, "/setdcvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMAX 100", null, c.Sink, c.Token, cap);
            e |= Proc.Run(pc, "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMIN 5", null, c.Sink, c.Token, cap);
            e |= Proc.Run(pc, "/setdcvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMIN 5", null, c.Sink, c.Token, cap);
            e |= Proc.Run(pc, "/setactive SCHEME_CURRENT", null, c.Sink, c.Token, cap);
            string active = Proc.Capture(pc, "/getactivescheme").Trim();
            var r = new TestResult(e == 0 ? TestStatus.Pass : TestStatus.Warn, e == 0 ? "Processor state limits reset to 5% min / 100% max." : "Some power settings could not be changed.");
            r.D(active);
            return r;
        }

        public static int Diskpart(string script, TestContext c, StringBuilder cap)
        {
            string f = Path.Combine(Path.GetTempPath(), "nutsbolts_dp_" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(f, script, Encoding.ASCII);
            try { return Proc.Run(Proc.Sys32("diskpart.exe"), "/s \"" + f + "\"", null, c.Sink, c.Token, cap); }
            finally { try { File.Delete(f); } catch { } }
        }

        static TestResult Rescan(TestContext c)
        {
            int code = Diskpart("rescan\r\n", c, new StringBuilder());
            int before = Hardware.Disks.Count;
            Hardware.RefreshDisks();
            var r = new TestResult(code == 0 ? TestStatus.Pass : TestStatus.Warn, string.Format("Rescan complete: {0} disk(s) detected (was {1}).", Hardware.Disks.Count, before));
            foreach (var d in Hardware.Disks) r.D(d.Summary);
            return r;
        }

        static TestResult Online(TestContext c)
        {
            var cap = new StringBuilder();
            int code = Diskpart("select disk " + c.Disk.Number + "\r\nonline disk noerr\r\nattributes disk clear readonly noerr\r\nattributes disk\r\n", c, cap);
            var r = new TestResult(code == 0 ? TestStatus.Pass : TestStatus.Warn, code == 0 ? "Disk " + c.Disk.Number + " is online and writable." : "diskpart reported a problem (exit " + code + ").");
            foreach (var line in cap.ToString().Split('\n').Where(x => x.Contains(":") && !x.Contains("Microsoft"))) r.D(line.Trim());
            return r;
        }

        static TestResult CleanTemp(TestContext c)
        {
            var dirs = new[] { Path.GetTempPath(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp") };
            long freed = 0; int files = 0, skipped = 0;
            var cutoff = DateTime.Now.AddHours(-24);
            foreach (var dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(dir)) continue;
                c.Log("Cleaning {0}", dir);
                IEnumerable<string> all;
                try { all = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).ToList(); } catch { continue; }
                foreach (var f in all)
                {
                    c.Check();
                    try
                    {
                        var fi = new FileInfo(f);
                        if (fi.LastWriteTime > cutoff) { skipped++; continue; }
                        long len = fi.Length;
                        fi.Attributes = FileAttributes.Normal;
                        fi.Delete();
                        freed += len; files++;
                    }
                    catch { skipped++; }
                }
                try
                {
                    foreach (var sub in Directory.GetDirectories(dir, "*", SearchOption.AllDirectories).OrderByDescending(s => s.Length))
                        try { if (!Directory.EnumerateFileSystemEntries(sub).Any()) Directory.Delete(sub); } catch { }
                }
                catch { }
            }
            return new TestResult(TestStatus.Pass, string.Format("Removed {0:N0} files, freed {1}. {2:N0} recent or in-use files skipped.", files, Fmt.Bytes(freed, true), skipped));
        }
    }

    // =====================================================================================
    //  Low-level format (drive wipe)
    // =====================================================================================
    internal enum WipeMethod { ZeroFill, FirmwareReinit, TrimWipe }

    internal sealed class ProgressStats
    {
        public long Done, Total;
        public double MBps;
        public long Errors;
        public string Phase = "";
        public DateTime Began = DateTime.Now;
    }

    internal unsafe static class Wiper
    {
        public static TestResult Run(TestContext c, WipeMethod m, bool verify, bool reinit, ProgressStats st)
        {
            var d = c.Disk;
            var r = new TestResult();
            r.Target = d.Title;
            if (d.IsSystem) return new TestResult(TestStatus.Error, "Refused: this is a system disk (" + d.SystemReason + ").");
            st.Phase = "Removing partitions";
            c.Log("Step 1: removing all partitions from Disk {0} (diskpart clean)...", d.Number);
            var cap = new StringBuilder();
            int code = RepairTools.Diskpart("select disk " + d.Number + "\r\nattributes disk clear readonly noerr\r\nonline disk noerr\r\nclean\r\n", c, cap);
            c.Check();
            if (code != 0) return new TestResult(TestStatus.Error, "diskpart could not clean the disk (exit " + code + "). Close any program using it and try again.");
            Thread.Sleep(1500);
            r.D("Partition table removed (diskpart clean).");

            using (var disk = new RawDisk(d.Number, true))
            {
                st.Total = disk.Size;
                if (m == WipeMethod.ZeroFill) ZeroFill(c, disk, verify, st, r);
                else if (m == WipeMethod.FirmwareReinit) Reinit(c, disk, st, r);
                else TrimWipe(c, disk, st, r);
                int x;
                Native.DeviceIoControl(disk.Handle, Native.IOCTL_DISK_UPDATE_PROPERTIES, null, 0, null, 0, out x, IntPtr.Zero);
            }
            if (r.Status == TestStatus.Pass && reinit)
            {
                st.Phase = "Creating new partition";
                string fs = (d.Removable || d.Kind == DriveKind.UsbFlash || d.Kind == DriveKind.Card) ? "exfat" : "ntfs";
                c.Log("Creating a new GPT partition table and a {0} volume...", fs.ToUpperInvariant());
                int pc = RepairTools.Diskpart("select disk " + d.Number + "\r\nconvert gpt noerr\r\ncreate partition primary\r\nformat fs=" + fs + " quick label=\"NUTSBOLTS\"\r\nassign\r\n", c, new StringBuilder());
                r.D(pc == 0 ? "New " + fs.ToUpperInvariant() + " volume created and assigned a drive letter." : "Partitioning after the wipe failed (exit " + pc + ") - initialize the disk in Disk Management.");
            }
            else if (r.Status == TestStatus.Pass) r.D("Disk left blank (uninitialized). Initialize it in Disk Management before use.");
            Hardware.RefreshDisks();
            return r;
        }

        static void Speed(ProgressStats st, Stopwatch sw, long bytes)
        {
            double s = sw.Elapsed.TotalSeconds;
            if (s > 0.5) st.MBps = bytes / 1e6 / s;
        }

        static void ZeroFill(TestContext c, RawDisk disk, bool verify, ProgressStats st, TestResult r)
        {
            const int B = 4 << 20;
            int ss = disk.SectorSize;
            long bad = 0;
            using (var buf = new AlignedBuffer(B))
            using (var vb = new AlignedBuffer(B))
            {
                buf.Fill(0);
                st.Phase = "Writing zeros";
                c.Log("Step 2: writing zeros to all {0:N0} sectors ({1})...", disk.Size / ss, Fmt.Bytes(disk.Size, false));
                var sw = Stopwatch.StartNew();
                var lastLog = Stopwatch.StartNew();
                for (long off = 0; off < disk.Size; off += B)
                {
                    c.Check();
                    int len = (int)Math.Min(B, disk.Size - off);
                    int e;
                    if (disk.Write(off, buf.Ptr, len, out e) != len)
                    {
                        c.LogWarn("Write error at LBA {0:N0}: {1} - retrying sector by sector", off / ss, Native.ErrText(e));
                        for (long s = off; s < off + len; s += ss)
                        {
                            int e2;
                            if (disk.Write(s, buf.Ptr, ss, out e2) != ss) { bad++; st.Errors++; c.LogBad("  sector LBA {0:N0} could not be written", s / ss); }
                        }
                    }
                    st.Done = off + len;
                    Speed(st, sw, st.Done);
                    c.Progress(verify ? 0.5 * st.Done / disk.Size : (double)st.Done / disk.Size);
                    if (lastLog.Elapsed.TotalSeconds > 30) { lastLog.Restart(); c.LogDim("  {0:0.0}% written, {1:0} MB/s", 100.0 * st.Done / disk.Size, st.MBps); }
                }
                r.D("Zero-fill: {0} written in {1} ({2:0} MB/s), {3} unwritable sector(s)", Fmt.Bytes(disk.Size, false), Fmt.Dur(sw.Elapsed), st.MBps, bad);
                long mismatch = 0;
                if (verify)
                {
                    st.Phase = "Verifying"; st.Done = 0;
                    c.Log("Step 3: reading back every sector to verify it contains zeros...");
                    sw.Restart();
                    for (long off = 0; off < disk.Size; off += B)
                    {
                        c.Check();
                        int len = (int)Math.Min(B, disk.Size - off);
                        int e;
                        if (disk.Read(off, vb.Ptr, len, out e) != len) { mismatch++; c.LogBad("Read-back error at LBA {0:N0}: {1}", off / ss, Native.ErrText(e)); }
                        else
                        {
                            ulong* q = (ulong*)vb.Ptr; ulong acc = 0;
                            for (int i = 0; i < len / 8; i++) acc |= q[i];
                            if (acc != 0) { mismatch++; c.LogBad("Non-zero data found at LBA {0:N0}", off / ss); }
                        }
                        st.Done = off + len;
                        Speed(st, sw, st.Done);
                        c.Progress(0.5 + 0.5 * st.Done / disk.Size);
                    }
                    r.D("Verify: {0} block(s) failed verification", mismatch);
                }
                if (bad == 0 && mismatch == 0) { r.Status = TestStatus.Pass; r.Summary = "Every sector was overwritten with zeros" + (verify ? " and verified." : "."); }
                else
                {
                    r.Status = TestStatus.Warn;
                    r.Summary = string.Format("Wipe finished with {0} unwritable sector(s) and {1} failed verify block(s).", bad, mismatch);
                    r.Rec("Sectors that cannot be written even after a full wipe mean the drive has run out of spare sectors. Replace the drive.");
                }
            }
        }

        static void Reinit(TestContext c, RawDisk disk, ProgressStats st, TestResult r)
        {
            st.Phase = "Firmware erase (in progress inside the drive)";
            c.Log("Step 2: asking the drive firmware to reinitialize its media (NVMe Format / Sanitize)...");
            c.Log("The drive performs the erase internally; there is no progress feedback. This can take from seconds to several minutes.");
            var b = new byte[16];
            Native.W32(b, 0, 16); Native.W32(b, 4, 16); Native.W32(b, 8, 900); Native.W32(b, 12, 0);
            int ret;
            var sw = Stopwatch.StartNew();
            bool ok = Native.DeviceIoControl(disk.Handle, Native.IOCTL_STORAGE_REINITIALIZE_MEDIA, b, b.Length, null, 0, out ret, IntPtr.Zero);
            int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            st.Done = st.Total;
            c.Progress(1);
            if (ok)
            {
                r.Status = TestStatus.Pass;
                r.Summary = "The drive firmware erased all user data (Windows Reinitialize Media) in " + Fmt.Dur(sw.Elapsed) + ".";
                r.D("Firmware reinitialize completed in {0}.", Fmt.Dur(sw.Elapsed));
            }
            else
            {
                r.Status = TestStatus.Error;
                r.Summary = "This drive/driver does not accept the Windows Reinitialize Media command: " + Native.ErrText(err);
                r.Rec("Use the drive manufacturer's toolbox (Samsung Magician, WD Dashboard, Crucial Storage Executive, etc.) for a firmware Secure Erase, or choose TRIM Wipe / Zero-Fill instead. The partition table has already been removed.");
            }
        }

        static void TrimWipe(TestContext c, RawDisk disk, ProgressStats st, TestResult r)
        {
            st.Phase = "Sending TRIM for the whole device";
            c.Log("Step 2: telling the SSD that every block is free (full-device TRIM)...");
            var b = new byte[28];
            Native.W32(b, 0, 28); Native.W32(b, 4, 1); Native.W32(b, 8, 1);
            int ret;
            bool ok = Native.DeviceIoControl(disk.Handle, Native.IOCTL_STORAGE_MANAGE_DATA_SET_ATTRIBUTES, b, b.Length, null, 0, out ret, IntPtr.Zero);
            int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            if (!ok)
            {
                r.Status = TestStatus.Error;
                r.Summary = "The drive refused the full-device TRIM: " + Native.ErrText(err);
                r.Rec("Use Zero-Fill or the manufacturer's Secure Erase utility instead.");
                return;
            }
            Thread.Sleep(2000);
            st.Phase = "Checking result";
            int zeros = 0, samples = 64;
            const int B = 64 * 1024;
            using (var buf = new AlignedBuffer(B))
            {
                for (int i = 0; i < samples; i++)
                {
                    long off = (long)((disk.Size - B) * (i / (double)samples)) / 4096 * 4096;
                    int e;
                    if (disk.Read(off, buf.Ptr, B, out e) == B)
                    {
                        ulong* q = (ulong*)buf.Ptr; ulong acc = 0;
                        for (int k = 0; k < B / 8; k++) acc |= q[k];
                        if (acc == 0) zeros++;
                    }
                    c.Progress((i + 1.0) / samples);
                }
            }
            st.Done = st.Total;
            r.D("TRIM accepted. {0} of {1} sampled regions now read back as zeros.", zeros, samples);
            if (zeros == samples) { r.Status = TestStatus.Pass; r.Summary = "Full-device TRIM done; the drive now returns zeros everywhere (deterministic TRIM)."; }
            else
            {
                r.Status = TestStatus.Warn;
                r.Summary = string.Format("TRIM accepted, but {0} of {1} samples still return old data (non-deterministic TRIM).", samples - zeros, samples);
                r.Rec("The drive will erase the trimmed blocks in the background, but old data may stay readable until then. For guaranteed erasure use Zero-Fill or a firmware Secure Erase.");
            }
        }
    }

    // =====================================================================================
    //  Platter Doctor - surface scan / sector recovery / magnetic refresh
    // =====================================================================================
    internal enum SurfaceMode { Scan, Recover, Refresh, DeepRefresh }

    internal sealed class SurfaceJob
    {
        public SurfaceMode Mode;
        public int Retries = 8;
        public bool ZeroUnrecoverable;
        public bool ForceDismount;
        public double StartPct = 0, EndPct = 100;
    }

    internal sealed class SurfaceState
    {
        public const int Cells = 4000;
        public readonly byte[] Map = new byte[Cells];
        public long Start, End, Pos;
        public long Blocks, Slow, VerySlow, BadSectors, Recovered, Rewritten, Remapped, Unrecoverable;
        public double MBps;
        public DateTime Began = DateTime.Now;
        public readonly List<string> BadList = new List<string>();
        // 0 untested, 1 good, 2 refreshed, 3 slow, 4 very slow, 5 recovered, 6 remapped, 7 unreadable
        public void Mark(long off, long len, byte s)
        {
            if (End <= Start) return;
            int a = (int)((off - Start) * Cells / (End - Start));
            int b = (int)((off + len - 1 - Start) * Cells / (End - Start));
            a = Math.Max(0, Math.Min(Cells - 1, a)); b = Math.Max(0, Math.Min(Cells - 1, b));
            for (int i = a; i <= b; i++) if (Map[i] < s) Map[i] = s;
        }
        public void Reset() { Array.Clear(Map, 0, Map.Length); Blocks = Slow = VerySlow = BadSectors = Recovered = Rewritten = Remapped = Unrecoverable = 0; Pos = 0; MBps = 0; BadList.Clear(); Began = DateTime.Now; }
    }

    internal static class Crc32
    {
        static readonly uint[] T = Make();
        static uint[] Make()
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++) { uint c = i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; t[i] = c; }
            return t;
        }
        public static unsafe uint Of(byte* p, int len)
        {
            uint c = 0xFFFFFFFF;
            for (int i = 0; i < len; i++) c = T[(c ^ p[i]) & 0xFF] ^ (c >> 8);
            return c ^ 0xFFFFFFFF;
        }
    }

    /// <summary>
    /// Crash-safety journal for Deep Refresh. Before a block is temporarily inverted, a CRC of every
    /// sector's original contents is written (write-through) to the system drive. If power is lost
    /// mid-block, the next launch re-inverts exactly the sectors that do not match their original CRC.
    /// </summary>
    internal unsafe static class RefreshJournal
    {
        public sealed class Entry { public int Disk; public string Serial; public long Offset; public int Length, Unit; public uint[] Crcs; }

        public static string FilePath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NutsAndBolts", "deeprefresh.journal"); }
        }
        static FileStream fs;
        static bool dirty;

        public static void Open()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            fs = new FileStream(FilePath, FileMode.Create, FileAccess.ReadWrite, FileShare.Read, 4096, FileOptions.WriteThrough);
        }

        public static void Begin(int disk, string serial, long off, int len, int unit, uint[] crcs)
        {
            dirty = true;
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(0x314A424E); w.Write(1); w.Write(disk); w.Write(serial ?? ""); w.Write(off); w.Write(len); w.Write(unit); w.Write(crcs.Length);
            foreach (var c in crcs) w.Write(c);
            w.Flush();
            fs.Position = 0;
            fs.Write(ms.GetBuffer(), 0, (int)ms.Length);
            fs.Flush(true);
        }

        public static void End()
        {
            fs.Position = 4;
            fs.Write(BitConverter.GetBytes(0), 0, 4);
            fs.Flush(true);
            dirty = false;
        }

        public static void Close()
        {
            if (fs != null) { fs.Dispose(); fs = null; }
            if (dirty) return; // keep the journal so the block can be restored on next launch
            try { File.Delete(FilePath); } catch { }
        }

        public static Entry Pending()
        {
            try
            {
                if (!File.Exists(FilePath)) return null;
                using (var f = File.OpenRead(FilePath))
                using (var rd = new BinaryReader(f))
                {
                    if (f.Length < 12 || rd.ReadInt32() != 0x314A424E) return null;
                    if (rd.ReadInt32() != 1) return null;
                    var e = new Entry();
                    e.Disk = rd.ReadInt32(); e.Serial = rd.ReadString(); e.Offset = rd.ReadInt64(); e.Length = rd.ReadInt32(); e.Unit = rd.ReadInt32();
                    int n = rd.ReadInt32();
                    e.Crcs = new uint[n];
                    for (int i = 0; i < n; i++) e.Crcs[i] = rd.ReadUInt32();
                    return e;
                }
            }
            catch { return null; }
        }

        public static string Restore(Entry e)
        {
            var d = Hardware.FindDisk(e.Disk);
            if (d == null || (e.Serial.Length > 0 && d.Serial != e.Serial)) return "The disk from the interrupted session (Disk " + e.Disk + ", serial " + e.Serial + ") is not connected. Connect it and restart Nuts & Bolts.";
            string err;
            using (var lk = VolumeLocker.Lock(d, true, null, out err))
            {
                if (lk == null) return err;
                using (var disk = new RawDisk(d.Number, true))
                using (var buf = new AlignedBuffer(e.Length))
                {
                    int x;
                    if (disk.Read(e.Offset, buf.Ptr, e.Length, out x) != e.Length) return "Could not read the interrupted block: " + Native.ErrText(x);
                    byte* p = (byte*)buf.Ptr;
                    int fixedCount = 0, unknown = 0;
                    for (int i = 0; i < e.Crcs.Length; i++)
                    {
                        byte* u = p + (long)i * e.Unit;
                        if (Crc32.Of(u, e.Unit) == e.Crcs[i]) continue;
                        for (int k = 0; k < e.Unit; k++) u[k] = (byte)~u[k];
                        if (Crc32.Of(u, e.Unit) == e.Crcs[i]) fixedCount++;
                        else { for (int k = 0; k < e.Unit; k++) u[k] = (byte)~u[k]; unknown++; }
                    }
                    if (fixedCount > 0 && disk.Write(e.Offset, buf.Ptr, e.Length, out x) != e.Length) return "Could not write the restored block: " + Native.ErrText(x);
                    Close();
                    return string.Format("Interrupted block restored: {0} sector(s) re-inverted to their original data, {1} unknown (torn write).", fixedCount, unknown);
                }
            }
        }
    }

    internal unsafe static class PlatterDoctor
    {
        static bool Same(IntPtr a, IntPtr b, int len)
        {
            ulong* x = (ulong*)a, y = (ulong*)b;
            for (int i = 0; i < len / 8; i++) if (x[i] != y[i]) return false;
            return true;
        }

        static void Invert(IntPtr a, int len)
        {
            ulong* x = (ulong*)a;
            for (int i = 0; i < len / 8; i++) x[i] = ~x[i];
        }

        static bool WriteVerify(RawDisk disk, long off, IntPtr data, IntPtr scratch, int len)
        {
            int e;
            if (disk.Write(off, data, len, out e) != len) return false;
            if (disk.Read(off, scratch, len, out e) != len) return false;
            return Same(data, scratch, len);
        }

        public static TestResult Run(TestContext c, SurfaceJob job, SurfaceState st)
        {
            var d = c.Disk;
            bool writes = job.Mode != SurfaceMode.Scan;
            if (writes && d.IsSystem) return new TestResult(TestStatus.Error, "Write modes are not allowed on the system disk (" + d.SystemReason + "). Use Surface Scan, or run Platter Doctor from another Windows installation.");
            List<SmartAttr> before = null;
            if (!d.IsNvme) { string se; bool? pf; before = Smart.ReadAta(d.Number, out se, out pf); }
            VolumeLocker lk = null;
            if (writes && d.Volumes.Count > 0)
            {
                string err;
                lk = VolumeLocker.Lock(d, job.ForceDismount, s => c.Log(s), out err);
                if (lk == null) return new TestResult(TestStatus.Error, err);
            }
            var sw = Stopwatch.StartNew();
            try
            {
                if (job.Mode == SurfaceMode.DeepRefresh) RefreshJournal.Open();
                using (var disk = new RawDisk(d.Number, writes))
                {
                    Engine(c, job, st, disk, d);
                }
            }
            finally
            {
                if (job.Mode == SurfaceMode.DeepRefresh) RefreshJournal.Close();
                if (lk != null) { lk.Dispose(); c.Log("Volumes unlocked - Windows will remount them."); }
            }
            var r = new TestResult();
            r.D("Mode: {0}", job.Mode);
            r.D("Range: {0} - {1} ({2})", Fmt.Bytes(st.Start, false), Fmt.Bytes(st.End, false), Fmt.Bytes(st.End - st.Start, false));
            r.D("Elapsed: {0}, average {1:0} MB/s", Fmt.Dur(sw.Elapsed), (st.Pos - st.Start) / 1e6 / Math.Max(0.1, sw.Elapsed.TotalSeconds));
            r.D("1 MB blocks scanned: {0:N0}", st.Blocks);
            r.D("Slow blocks: {0:N0}, very slow blocks: {1:N0}", st.Slow, st.VerySlow);
            r.D("Unreadable sectors encountered: {0:N0}", st.BadSectors);
            if (writes)
            {
                r.D("Sectors recovered (read after retries, rewritten): {0:N0}", st.Recovered);
                r.D("Sectors overwritten with zeros to force remapping: {0:N0}", st.Remapped);
                r.D("Blocks refreshed (rewritten and verified): {0:N0}", st.Rewritten);
            }
            r.D("Sectors still unreadable: {0:N0}", st.Unrecoverable);
            foreach (var b in st.BadList.Take(60)) r.D("  " + b);
            if (before != null)
            {
                string se; bool? pf;
                var after = Smart.ReadAta(d.Number, out se, out pf);
                foreach (int id in new[] { 5, 196, 197, 198 })
                {
                    long a = Smart.RawOf(before, id), b = Smart.RawOf(after, id);
                    if (a >= 0 && b >= 0) r.D("SMART {0} {1}: before {2}, after {3}{4}", id, Smart.Name(id), a, b, a != b ? "  (changed)" : "");
                }
            }
            if (c.Cancelled) { r.Status = TestStatus.Cancelled; r.Summary = "Stopped by user at " + Fmt.Bytes(st.Pos, false) + "."; return r; }
            if (st.Unrecoverable > 0)
            {
                r.Status = TestStatus.Fail;
                r.Summary = string.Format("{0:N0} sector(s) remain unreadable.", st.Unrecoverable);
                r.Rec(writes ? "These sectors could not be read even after retries. Copy off your data now; enable 'zero-fill unrecoverable sectors' to force the drive to remap them (their contents are already lost)." : "Bad sectors found. Back up the drive, then run Sector Recovery mode (needs the disk not to be the Windows disk).");
            }
            else if (st.Recovered > 0 || st.Remapped > 0 || st.VerySlow > 0)
            {
                r.Status = TestStatus.Warn;
                r.Summary = string.Format("Surface issues handled: {0} recovered, {1} remapped, {2} very slow block(s).", st.Recovered, st.Remapped, st.VerySlow);
                r.Rec("The drive had weak or failing areas. Keep backups current and re-run the scan in a few weeks; growing counts mean the drive is wearing out.");
            }
            else { r.Status = TestStatus.Pass; r.Summary = string.Format("Surface clean: {0} read without errors{1}.", Fmt.Bytes(st.End - st.Start, false), writes ? " and refreshed" : ""); }
            return r;
        }

        static void Engine(TestContext c, SurfaceJob job, SurfaceState st, RawDisk disk, DiskInfo d)
        {
            const int B = 1 << 20;
            int ss = disk.SectorSize;
            int unit = Math.Max(ss, d.PhysicalSector);
            if (B % unit != 0) unit = ss;
            st.Start = (long)(disk.Size * job.StartPct / 100) / B * B;
            st.End = job.EndPct >= 100 ? disk.Size : (long)(disk.Size * job.EndPct / 100) / B * B;
            if (st.End <= st.Start) st.End = Math.Min(disk.Size, st.Start + B);
            st.Pos = st.Start;
            double slowMs = d.IsMechanical ? 150 : 50, verySlowMs = d.IsMechanical ? 600 : 250;
            bool refresh = job.Mode == SurfaceMode.Refresh || job.Mode == SurfaceMode.DeepRefresh;
            bool writes = job.Mode != SurfaceMode.Scan;
            c.Log("Platter Doctor: {0} of Disk {1}, {2} to {3}, recovery unit {4} bytes.", job.Mode, d.Number, Fmt.Bytes(st.Start, false), Fmt.Bytes(st.End, false), unit);
            using (var buf = new AlignedBuffer(B))
            using (var vbuf = new AlignedBuffer(B))
            using (var ubuf = new AlignedBuffer(Math.Max(unit, 4096)))
            {
                var timer = new Stopwatch();
                var total = Stopwatch.StartNew();
                var lastLog = Stopwatch.StartNew();
                for (long off = st.Start; off < st.End; off += B)
                {
                    if (c.Cancelled) return;
                    int len = (int)Math.Min(B, st.End - off);
                    int e;
                    timer.Restart();
                    int got = disk.Read(off, buf.Ptr, len, out e);
                    double ms = timer.Elapsed.TotalMilliseconds;
                    st.Blocks++;
                    if (got == len)
                    {
                        byte state = ms > verySlowMs ? (byte)4 : ms > slowMs ? (byte)3 : (byte)1;
                        if (state == 3) st.Slow++;
                        if (state == 4) { st.VerySlow++; c.LogWarn("Very slow block at LBA {0:N0}: {1:0} ms (weak sectors)", off / ss, ms); }
                        bool rewrite = refresh || (job.Mode == SurfaceMode.Recover && state == 4);
                        if (rewrite)
                        {
                            bool ok = job.Mode == SurfaceMode.DeepRefresh ? DeepBlock(disk, d, off, buf.Ptr, vbuf.Ptr, len, unit) : WriteVerify(disk, off, buf.Ptr, vbuf.Ptr, len);
                            if (ok) { st.Rewritten++; if (state == 1) state = 2; }
                            else
                            {
                                c.LogBad("Refresh of block at LBA {0:N0} failed verification - checking sector by sector", off / ss);
                                UnitPass(c, job, st, disk, off, len, unit, ubuf, vbuf, refresh, ref state);
                            }
                        }
                        st.Mark(off, len, state);
                    }
                    else
                    {
                        byte state = 1;
                        c.LogWarn("Read error in block at LBA {0:N0} ({1}) - examining each sector", off / ss, Native.ErrText(e));
                        UnitPass(c, job, st, disk, off, len, unit, ubuf, vbuf, refresh, ref state);
                        st.Mark(off, len, state);
                    }
                    st.Pos = off + len;
                    double secs = total.Elapsed.TotalSeconds;
                    if (secs > 0.5) st.MBps = (st.Pos - st.Start) / 1e6 / secs;
                    c.Progress((double)(st.Pos - st.Start) / (st.End - st.Start));
                    if (lastLog.Elapsed.TotalSeconds >= 60)
                    {
                        lastLog.Restart();
                        c.LogDim("  {0:0.00}% at {1:0} MB/s - slow {2}, bad {3}, recovered {4}", 100.0 * (st.Pos - st.Start) / (st.End - st.Start), st.MBps, st.Slow + st.VerySlow, st.BadSectors, st.Recovered);
                    }
                }
            }
        }

        static void UnitPass(TestContext c, SurfaceJob job, SurfaceState st, RawDisk disk, long off, int len, int unit, AlignedBuffer ubuf, AlignedBuffer vbuf, bool refresh, ref byte state)
        {
            int ss = disk.SectorSize;
            for (long u = off; u < off + len; u += unit)
            {
                if (c.Cancelled) return;
                int e;
                if (disk.Read(u, ubuf.Ptr, unit, out e) == unit)
                {
                    if (refresh) WriteVerify(disk, u, ubuf.Ptr, vbuf.Ptr, unit);
                    continue;
                }
                st.BadSectors++;
                string where = string.Format("LBA {0:N0}-{1:N0}", u / ss, (u + unit) / ss - 1);
                if (job.Mode == SurfaceMode.Scan)
                {
                    st.Unrecoverable++; state = 7;
                    lock (st.BadList) st.BadList.Add("UNREADABLE " + where);
                    c.LogBad("  Unreadable: {0} ({1})", where, Native.ErrText(e));
                    continue;
                }
                bool recovered = false;
                int attempt;
                for (attempt = 1; attempt <= job.Retries && !c.Cancelled; attempt++)
                {
                    // Move the heads far away and back, so the next read approaches the track afresh.
                    long far = u < disk.Size / 2 ? (disk.Size - (1 << 20)) / unit * unit : 0;
                    int ex;
                    disk.Read(far, vbuf.Ptr, unit, out ex);
                    if (disk.Read(u, ubuf.Ptr, unit, out ex) == unit) { recovered = true; break; }
                }
                if (recovered)
                {
                    bool ok = WriteVerify(disk, u, ubuf.Ptr, vbuf.Ptr, unit);
                    st.Recovered++; if (state < 5) state = 5;
                    lock (st.BadList) st.BadList.Add(string.Format("RECOVERED {0} after {1} retries{2}", where, attempt, ok ? ", rewritten" : ", rewrite FAILED"));
                    c.LogGood("  Recovered {0} on retry {1}; data rewritten{2}.", where, attempt, ok ? " and verified" : " (verify failed)");
                }
                else if (job.ZeroUnrecoverable)
                {
                    var z = (ulong*)ubuf.Ptr;
                    for (int i = 0; i < unit / 8; i++) z[i] = 0;
                    bool ok = WriteVerify(disk, u, ubuf.Ptr, vbuf.Ptr, unit);
                    if (ok) { st.Remapped++; if (state < 6) state = 6; lock (st.BadList) st.BadList.Add("ZEROED/REMAPPED " + where); c.LogWarn("  {0} unrecoverable - overwritten with zeros; the drive remapped/refreshed it and it now reads correctly.", where); }
                    else { st.Unrecoverable++; state = 7; lock (st.BadList) st.BadList.Add("DEAD " + where); c.LogBad("  {0} cannot be read or written - the drive is out of spare sectors.", where); }
                }
                else
                {
                    st.Unrecoverable++; state = 7;
                    lock (st.BadList) st.BadList.Add("UNREADABLE " + where + " (after " + job.Retries + " retries)");
                    c.LogBad("  {0} still unreadable after {1} retries.", where, job.Retries);
                }
            }
        }

        static bool DeepBlock(RawDisk disk, DiskInfo d, long off, IntPtr data, IntPtr scratch, int len, int unit)
        {
            int n = len / unit;
            var crcs = new uint[n];
            for (int i = 0; i < n; i++) crcs[i] = Crc32.Of((byte*)data + (long)i * unit, unit);
            RefreshJournal.Begin(d.Number, d.Serial, off, len, unit, crcs);
            Invert(data, len);
            int e;
            bool pass1 = disk.Write(off, data, len, out e) == len && disk.Read(off, scratch, len, out e) == len && Same(data, scratch, len);
            Invert(data, len);
            bool pass2 = WriteVerify(disk, off, data, scratch, len);
            if (!pass2) pass2 = WriteVerify(disk, off, data, scratch, len); // one more attempt to restore
            if (!pass2) throw new IOException(string.Format("Deep Refresh could not restore the block at LBA {0:N0}. Stopping; the crash journal has been kept and Nuts & Bolts will offer to restore it on next launch.", off / disk.SectorSize));
            RefreshJournal.End();
            return pass1 && pass2;
        }
    }
}
