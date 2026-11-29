using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace NutsAndBolts
{
    internal enum DriveKind { HDD, SataSSD, NVMe, UsbFlash, UsbHDD, Card, Virtual, Unknown }

    internal sealed class VolumeInfo
    {
        public string Guid = "", DevicePath = "", Letters = "", FileSystem = "", Label = "";
        public List<int> Disks = new List<int>();
        public long Offset, Length;
        public ulong FreeBytes, TotalBytes;
        public string Display
        {
            get
            {
                string n = Letters.Length > 0 ? Letters : (Label.Length > 0 ? "\"" + Label + "\"" : "(no letter)");
                return n + (FileSystem.Length > 0 ? " [" + FileSystem + "]" : "");
            }
        }
        public string FirstLetter { get { return Letters.Length >= 2 ? Letters.Substring(0, 2) : ""; } }
    }

    internal sealed class DiskInfo
    {
        public int Number;
        public string Model = "", Serial = "", Firmware = "", Vendor = "";
        public int BusType;
        public bool Removable;
        public int SeekPenalty = -1, Trim = -1;
        public long Size;
        public int LogicalSector = 512, PhysicalSector = 512;
        public DriveKind Kind = DriveKind.Unknown;
        public List<VolumeInfo> Volumes = new List<VolumeInfo>();
        public bool IsSystem;
        public string SystemReason = "";
        public string WmiHealth = "Unknown";
        public int WmiMedia;
        public uint Rpm;

        public string BusName
        {
            get
            {
                switch (BusType)
                {
                    case 1: return "SCSI"; case 2: return "ATAPI"; case 3: return "ATA"; case 4: return "FireWire";
                    case 6: return "Fibre Channel"; case 7: return "USB"; case 8: return "RAID"; case 9: return "iSCSI";
                    case 10: return "SAS"; case 11: return "SATA"; case 12: return "SD"; case 13: return "MMC";
                    case 14: return "Virtual"; case 15: return "File-backed virtual"; case 16: return "Storage Spaces";
                    case 17: return "NVMe"; case 18: return "SCM"; case 19: return "UFS";
                    default: return "Unknown";
                }
            }
        }

        public string KindName
        {
            get
            {
                switch (Kind)
                {
                    case DriveKind.HDD: return "Mechanical HDD";
                    case DriveKind.SataSSD: return "SATA/SAS SSD";
                    case DriveKind.NVMe: return "NVMe SSD";
                    case DriveKind.UsbFlash: return "USB flash / USB SSD";
                    case DriveKind.UsbHDD: return "USB mechanical HDD";
                    case DriveKind.Card: return "Memory card";
                    case DriveKind.Virtual: return "Virtual / RAID volume";
                    default: return "Unknown type";
                }
            }
        }

        public bool IsMechanical { get { return Kind == DriveKind.HDD || Kind == DriveKind.UsbHDD; } }
        public bool IsFlash { get { return Kind == DriveKind.SataSSD || Kind == DriveKind.NVMe || Kind == DriveKind.UsbFlash || Kind == DriveKind.Card; } }
        public bool IsNvme { get { return BusType == 17; } }
        public string Title { get { return string.Format("Disk {0}: {1}", Number, Model.Length > 0 ? Model : "(unnamed)"); } }
        public string LettersText
        {
            get
            {
                var l = Volumes.Where(v => v.Letters.Length > 0).Select(v => v.Letters).ToArray();
                return l.Length == 0 ? "no drive letters" : string.Join(" ", l);
            }
        }
        public string Summary
        {
            get { return string.Format("{0} | {1} | {2} | {3}", Title, KindName, Fmt.Bytes(Size, false), LettersText); }
        }
    }

    internal sealed class SystemSummary
    {
        public string Machine = "", OS = "", Cpu = "", Board = "", Bios = "", CpuMaker = "";
        public int Cores, Threads, MaxMhz, L2KB, L3KB;
        public ulong RamTotal;
        public int RamModules;
        public TimeSpan Uptime;
    }

    internal static class Fmt
    {
        public static string Bytes(double b, bool binary)
        {
            double k = binary ? 1024 : 1000;
            string[] u = binary ? new[] { "B", "KiB", "MiB", "GiB", "TiB", "PiB" } : new[] { "B", "KB", "MB", "GB", "TB", "PB" };
            int i = 0;
            while (b >= k && i < u.Length - 1) { b /= k; i++; }
            return (i == 0 ? b.ToString("0") : b.ToString(b < 10 ? "0.00" : (b < 100 ? "0.0" : "0"))) + " " + u[i];
        }
        public static string Dur(TimeSpan t)
        {
            if (t.TotalSeconds < 60) return t.TotalSeconds.ToString("0.0") + " s";
            if (t.TotalHours < 1) return string.Format("{0}m {1:00}s", (int)t.TotalMinutes, t.Seconds);
            return string.Format("{0}h {1:00}m", (int)t.TotalHours, t.Minutes);
        }
    }

    internal static class Wmi
    {
        public static List<ManagementBaseObject> Query(string ns, string q)
        {
            var list = new List<ManagementBaseObject>();
            try
            {
                using (var s = new ManagementObjectSearcher(ns, q))
                {
                    s.Options.Timeout = TimeSpan.FromSeconds(15);
                    foreach (var o in s.Get()) list.Add(o);
                }
            }
            catch { }
            return list;
        }
        public static string Str(ManagementBaseObject o, string p)
        {
            try { object v = o[p]; return v == null ? "" : v.ToString().Trim(); } catch { return ""; }
        }
        public static long Num(ManagementBaseObject o, string p)
        {
            try { object v = o[p]; return v == null ? 0 : Convert.ToInt64(v); } catch { return 0; }
        }
        public static bool? Bool(ManagementBaseObject o, string p)
        {
            try { object v = o[p]; if (v == null) return null; return Convert.ToBoolean(v); } catch { return null; }
        }
    }

    internal static class Hardware
    {
        public static List<DiskInfo> Disks = new List<DiskInfo>();
        public static SystemSummary Sys = new SystemSummary();

        public static void RefreshAll()
        {
            RefreshSystem();
            RefreshDisks();
        }

        public static void RefreshSystem()
        {
            var s = new SystemSummary();
            s.Machine = Environment.MachineName;
            foreach (var o in Wmi.Query(@"root\cimv2", "SELECT Caption, Version, LastBootUpTime FROM Win32_OperatingSystem"))
            {
                s.OS = Wmi.Str(o, "Caption") + " (" + Wmi.Str(o, "Version") + ")";
                try { s.Uptime = DateTime.Now - ManagementDateTimeConverter.ToDateTime(Wmi.Str(o, "LastBootUpTime")); } catch { }
            }
            int sockets = 0;
            foreach (var o in Wmi.Query(@"root\cimv2", "SELECT Name, Manufacturer, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, L2CacheSize, L3CacheSize FROM Win32_Processor"))
            {
                sockets++;
                s.Cpu = Wmi.Str(o, "Name");
                s.CpuMaker = Wmi.Str(o, "Manufacturer");
                s.Cores += (int)Wmi.Num(o, "NumberOfCores");
                s.Threads += (int)Wmi.Num(o, "NumberOfLogicalProcessors");
                s.MaxMhz = (int)Wmi.Num(o, "MaxClockSpeed");
                s.L2KB = (int)Wmi.Num(o, "L2CacheSize");
                s.L3KB = (int)Wmi.Num(o, "L3CacheSize");
            }
            if (sockets > 1) s.Cpu = sockets + " x " + s.Cpu;
            if (s.Threads == 0) s.Threads = Environment.ProcessorCount;
            foreach (var o in Wmi.Query(@"root\cimv2", "SELECT Capacity FROM Win32_PhysicalMemory")) { s.RamModules++; }
            var ms = new Native.MEMORYSTATUSEX();
            if (Native.GlobalMemoryStatusEx(ms)) s.RamTotal = ms.ullTotalPhys;
            foreach (var o in Wmi.Query(@"root\cimv2", "SELECT Manufacturer, Product FROM Win32_BaseBoard"))
                s.Board = (Wmi.Str(o, "Manufacturer") + " " + Wmi.Str(o, "Product")).Trim();
            foreach (var o in Wmi.Query(@"root\cimv2", "SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS"))
            {
                string date = Wmi.Str(o, "ReleaseDate");
                if (date.Length >= 8) date = date.Substring(0, 4) + "-" + date.Substring(4, 2) + "-" + date.Substring(6, 2);
                s.Bios = (Wmi.Str(o, "Manufacturer") + " " + Wmi.Str(o, "SMBIOSBIOSVersion") + " " + date).Trim();
            }
            Sys = s;
        }

        public static List<VolumeInfo> EnumVolumes()
        {
            var list = new List<VolumeInfo>();
            var sb = new StringBuilder(1024);
            IntPtr fh = Native.FindFirstVolume(sb, sb.Capacity);
            if (fh == new IntPtr(-1)) return list;
            try
            {
                do
                {
                    var v = new VolumeInfo();
                    v.Guid = sb.ToString();
                    v.DevicePath = v.Guid.TrimEnd('\\');
                    char[] buf = new char[2048];
                    int ret;
                    if (Native.GetVolumePathNamesForVolumeName(v.Guid, buf, buf.Length, out ret))
                    {
                        var names = new string(buf, 0, Math.Max(0, ret)).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
                        v.Letters = string.Join(" ", names.Where(n => n.Length == 3 && n[1] == ':').Select(n => n.Substring(0, 2)).ToArray());
                    }
                    var lab = new StringBuilder(261); var fs = new StringBuilder(261);
                    uint ser, mc, fl;
                    if (Native.GetVolumeInformation(v.Guid, lab, lab.Capacity, out ser, out mc, out fl, fs, fs.Capacity))
                    {
                        v.Label = lab.ToString(); v.FileSystem = fs.ToString();
                    }
                    ulong fc, tot, fr;
                    if (Native.GetDiskFreeSpaceEx(v.Guid, out fc, out tot, out fr)) { v.FreeBytes = fc; v.TotalBytes = tot; }
                    using (var h = Native.OpenQuery(v.DevicePath))
                    {
                        if (!h.IsInvalid)
                        {
                            byte[] o = new byte[8 + 24 * 32];
                            int r;
                            if (Native.DeviceIoControl(h, Native.IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, null, 0, o, o.Length, out r, IntPtr.Zero))
                            {
                                int n = BitConverter.ToInt32(o, 0);
                                for (int i = 0; i < n && i < 32; i++)
                                {
                                    int b = 8 + i * 24;
                                    int disk = BitConverter.ToInt32(o, b);
                                    if (!v.Disks.Contains(disk)) v.Disks.Add(disk);
                                    if (i == 0) { v.Offset = BitConverter.ToInt64(o, b + 8); v.Length = BitConverter.ToInt64(o, b + 16); }
                                }
                            }
                        }
                    }
                    list.Add(v);
                    sb.Length = 0;
                } while (Native.FindNextVolume(fh, sb, sb.Capacity));
            }
            finally { Native.FindVolumeClose(fh); }
            return list;
        }

        public static void RefreshDisks()
        {
            var disks = new List<DiskInfo>();
            var vols = EnumVolumes();
            var wmi = new Dictionary<int, ManagementBaseObject>();
            foreach (var o in Wmi.Query(@"root\Microsoft\Windows\Storage", "SELECT DeviceId, MediaType, HealthStatus, SpindleSpeed, FriendlyName FROM MSFT_PhysicalDisk"))
            {
                int id;
                if (int.TryParse(Wmi.Str(o, "DeviceId"), out id)) wmi[id] = o;
            }
            for (int n = 0; n < 64; n++)
            {
                using (var h = Native.OpenDevice(@"\\.\PhysicalDrive" + n, false, false))
                {
                    if (h.IsInvalid) continue;
                    var d = new DiskInfo();
                    d.Number = n;
                    byte[] desc = Native.QueryProperty(h, 0, 4096);
                    if (desc != null)
                    {
                        d.Removable = desc[10] != 0;
                        d.Vendor = Native.Ansi(desc, BitConverter.ToInt32(desc, 12));
                        d.Model = Native.Ansi(desc, BitConverter.ToInt32(desc, 16));
                        d.Firmware = Native.Ansi(desc, BitConverter.ToInt32(desc, 20));
                        d.Serial = Native.Ansi(desc, BitConverter.ToInt32(desc, 24));
                        d.BusType = BitConverter.ToInt32(desc, 28);
                        if (d.Vendor.Length > 0 && !d.Model.StartsWith(d.Vendor, StringComparison.OrdinalIgnoreCase) && d.BusType != 17 && d.BusType != 11)
                            d.Model = d.Vendor + " " + d.Model;
                    }
                    byte[] al = Native.QueryProperty(h, 6, 64);
                    if (al != null)
                    {
                        int ls = BitConverter.ToInt32(al, 16), ps = BitConverter.ToInt32(al, 20);
                        if (ls >= 512) d.LogicalSector = ls;
                        if (ps >= 512) d.PhysicalSector = ps;
                    }
                    byte[] sp = Native.QueryProperty(h, 7, 16);
                    if (sp != null) d.SeekPenalty = sp[8] != 0 ? 1 : 0;
                    byte[] tr = Native.QueryProperty(h, 8, 16);
                    if (tr != null) d.Trim = tr[8] != 0 ? 1 : 0;
                    byte[] o = new byte[8];
                    int r;
                    if (Native.DeviceIoControl(h, Native.IOCTL_DISK_GET_LENGTH_INFO, null, 0, o, 8, out r, IntPtr.Zero)) d.Size = BitConverter.ToInt64(o, 0);
                    ManagementBaseObject w;
                    if (wmi.TryGetValue(n, out w))
                    {
                        d.WmiMedia = (int)Wmi.Num(w, "MediaType");
                        long hs = Wmi.Num(w, "HealthStatus");
                        d.WmiHealth = hs == 0 ? "Healthy" : hs == 1 ? "Warning" : hs == 2 ? "Unhealthy" : "Unknown";
                        d.Rpm = (uint)Wmi.Num(w, "SpindleSpeed");
                        if (d.Model.Length == 0) d.Model = Wmi.Str(w, "FriendlyName");
                    }
                    Classify(d);
                    foreach (var v in vols) if (v.Disks.Contains(n)) d.Volumes.Add(v);
                    if (d.Size > 0) disks.Add(d);
                }
            }
            MarkSystem(disks);
            Disks = disks;
        }

        private static void Classify(DiskInfo d)
        {
            bool hdd = d.SeekPenalty == 1 || d.WmiMedia == 3 || (d.Rpm > 0 && d.Rpm != uint.MaxValue);
            bool ssd = d.SeekPenalty == 0 || d.WmiMedia == 4;
            switch (d.BusType)
            {
                case 17: d.Kind = DriveKind.NVMe; break;
                case 7: d.Kind = hdd ? DriveKind.UsbHDD : DriveKind.UsbFlash; break;
                case 12: case 13: d.Kind = DriveKind.Card; break;
                case 14: case 15: case 16: d.Kind = DriveKind.Virtual; break;
                default:
                    if (hdd) d.Kind = DriveKind.HDD;
                    else if (ssd) d.Kind = DriveKind.SataSSD;
                    else d.Kind = DriveKind.Unknown;
                    break;
            }
        }

        private static void MarkSystem(List<DiskInfo> disks)
        {
            string sysDrive = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").ToUpperInvariant();
            var pageLetters = new List<string>();
            foreach (var o in Wmi.Query(@"root\cimv2", "SELECT Name FROM Win32_PageFileUsage"))
            {
                string nm = Wmi.Str(o, "Name");
                if (nm.Length >= 2) pageLetters.Add(nm.Substring(0, 2).ToUpperInvariant());
            }
            string exeLetter = "";
            try { exeLetter = System.IO.Path.GetPathRoot(System.Windows.Forms.Application.ExecutablePath).Substring(0, 2).ToUpperInvariant(); } catch { }
            foreach (var d in disks)
            {
                var reasons = new List<string>();
                foreach (var v in d.Volumes)
                {
                    string L = v.Letters.ToUpperInvariant();
                    if (L.Contains(sysDrive)) reasons.Add("Windows is installed on " + sysDrive);
                    foreach (var p in pageLetters) if (L.Contains(p)) reasons.Add("page file on " + p);
                    if (exeLetter.Length == 2 && L.Contains(exeLetter)) reasons.Add("Nuts & Bolts is running from " + exeLetter);
                }
                if (reasons.Count > 0) { d.IsSystem = true; d.SystemReason = string.Join(", ", reasons.Distinct().ToArray()); }
            }
        }

        public static DiskInfo FindDisk(int n)
        {
            return Disks.FirstOrDefault(d => d.Number == n);
        }
    }

    // ------------------------------------------------------------------ SMART / NVMe health

    internal sealed class SmartAttr
    {
        public int Id, Current, Worst, Threshold;
        public long Raw;
        public string Name;
        public bool Failing;
    }

    internal sealed class NvmeHealth
    {
        public int CriticalWarning, TempC, AvailSpare, SpareThreshold, PercentUsed;
        public ulong DataUnitsRead, DataUnitsWritten, PowerCycles, PowerOnHours, UnsafeShutdowns, MediaErrors, ErrorLogEntries;
        public uint WarnTempMinutes, CritTempMinutes;
    }

    internal static class Smart
    {
        static readonly Dictionary<int, string> names = new Dictionary<int, string>
        {
            {1,"Raw Read Error Rate"},{2,"Throughput Performance"},{3,"Spin-Up Time"},{4,"Start/Stop Count"},{5,"Reallocated Sectors Count"},
            {7,"Seek Error Rate"},{8,"Seek Time Performance"},{9,"Power-On Hours"},{10,"Spin Retry Count"},{11,"Calibration Retry Count"},
            {12,"Power Cycle Count"},{13,"Soft Read Error Rate"},{22,"Helium Level"},{170,"Available Reserved Space"},{171,"Program Fail Count"},{172,"Erase Fail Count"},
            {173,"Wear Leveling Count"},{174,"Unexpected Power Loss Count"},{175,"Power Loss Protection Failure"},{177,"Wear Range Delta"},
            {179,"Used Reserved Block Count"},{180,"Unused Reserved Block Count"},{181,"Program Fail Count (total)"},{182,"Erase Fail Count (total)"},
            {183,"Runtime Bad Block / SATA Downshift"},{184,"End-to-End Error"},{187,"Reported Uncorrectable Errors"},{188,"Command Timeout"},
            {189,"High Fly Writes"},{190,"Airflow Temperature"},{191,"G-Sense Error Rate"},{192,"Power-off Retract Count"},
            {193,"Load/Unload Cycle Count"},{194,"Temperature"},{195,"Hardware ECC Recovered"},{196,"Reallocation Event Count"},
            {197,"Current Pending Sector Count"},{198,"Offline Uncorrectable Sectors"},{199,"UltraDMA CRC Error Count"},{200,"Multi-Zone Error Rate"},
            {201,"Soft Read Error Rate"},{202,"Percent Lifetime Remaining"},{220,"Disk Shift"},{222,"Loaded Hours"},{223,"Load/Unload Retry Count"},
            {224,"Load Friction"},{225,"Load/Unload Cycle (alt)"},{226,"Load-in Time"},{230,"GMR Head Amplitude / Drive Life Protection"},{231,"SSD Life Left / Temperature"},
            {232,"Endurance Remaining"},{233,"Media Wearout Indicator"},{234,"Average Erase Count"},{235,"Good Block Count"},
            {240,"Head Flying Hours"},{241,"Total LBAs Written"},{242,"Total LBAs Read"},{250,"Read Error Retry Rate"},{254,"Free Fall Protection"}
        };

        public static string Name(int id)
        {
            string n;
            return names.TryGetValue(id, out n) ? n : "Vendor specific";
        }

        static byte[] Cmd(byte feature, int disk, int bufSize)
        {
            byte[] b = new byte[32];
            Native.W32(b, 0, bufSize);
            b[4] = feature; b[5] = 1; b[6] = 1; b[7] = 0x4F; b[8] = 0xC2; b[9] = 0xA0; b[10] = 0xB0;
            b[12] = (byte)disk;
            return b;
        }

        public static List<SmartAttr> ReadAta(int disk, out string error, out bool? predictFail)
        {
            error = null; predictFail = null;
            using (var h = Native.OpenDevice(@"\\.\PhysicalDrive" + disk, true, false))
            {
                if (h.IsInvalid) { error = "Cannot open drive: " + Native.LastErr(); return null; }
                byte[] o = new byte[16 + 512];
                int r;
                var ci = Cmd(0xD0, disk, 512);
                if (!Native.DeviceIoControl(h, Native.SMART_RCV_DRIVE_DATA, ci, ci.Length, o, o.Length, out r, IntPtr.Zero))
                {
                    error = "The drive or its controller did not answer the S.M.A.R.T. request (" + Native.LastErr() + "). USB enclosures, RAID controllers and some virtual disks block SMART pass-through.";
                    return null;
                }
                byte[] t = new byte[16 + 512];
                var ct = Cmd(0xD1, disk, 512);
                bool haveThr = Native.DeviceIoControl(h, Native.SMART_RCV_DRIVE_DATA, ct, ct.Length, t, t.Length, out r, IntPtr.Zero);
                var thr = new Dictionary<int, int>();
                if (haveThr)
                    for (int i = 0; i < 30; i++)
                    {
                        int b = 16 + 2 + i * 12;
                        if (t[b] != 0) thr[t[b]] = t[b + 1];
                    }
                var list = new List<SmartAttr>();
                for (int i = 0; i < 30; i++)
                {
                    int b = 16 + 2 + i * 12;
                    int id = o[b];
                    if (id == 0) continue;
                    var a = new SmartAttr();
                    a.Id = id; a.Name = Name(id);
                    a.Current = o[b + 3]; a.Worst = o[b + 4];
                    long raw = 0;
                    for (int k = 5; k >= 0; k--) raw = (raw << 8) | o[b + 5 + k];
                    a.Raw = raw;
                    int th;
                    a.Threshold = thr.TryGetValue(id, out th) ? th : 0;
                    a.Failing = a.Threshold > 0 && a.Current > 0 && a.Current <= a.Threshold;
                    list.Add(a);
                }
                byte[] so = new byte[16 + 8];
                var cs = Cmd(0xDA, disk, 0);
                if (Native.DeviceIoControl(h, Native.SMART_SEND_DRIVE_COMMAND, cs, cs.Length, so, so.Length, out r, IntPtr.Zero))
                {
                    byte lo = so[16 + 3], hi = so[16 + 4];
                    if (lo == 0xF4 && hi == 0x2C) predictFail = true;
                    else if (lo == 0x4F && hi == 0xC2) predictFail = false;
                }
                return list;
            }
        }

        public static long RawOf(List<SmartAttr> l, int id)
        {
            if (l == null) return -1;
            var a = l.FirstOrDefault(x => x.Id == id);
            return a == null ? -1 : a.Raw;
        }

        public static NvmeHealth ReadNvme(int disk, out string error)
        {
            error = null;
            using (var h = Native.OpenDevice(@"\\.\PhysicalDrive" + disk, false, false))
            {
                if (h.IsInvalid) { error = "Cannot open drive: " + Native.LastErr(); return null; }
                const int logLen = 512;
                int total = 8 + 40 + logLen;
                byte[] b = new byte[total];
                Native.W32(b, 0, 50);       // StorageDeviceProtocolSpecificProperty
                Native.W32(b, 4, 0);        // PropertyStandardQuery
                Native.W32(b, 8, 3);        // ProtocolTypeNvme
                Native.W32(b, 12, 2);       // NVMeDataTypeLogPage
                Native.W32(b, 16, 2);       // SMART / Health Information log
                Native.W32(b, 20, 0);
                Native.W32(b, 24, 40);      // ProtocolDataOffset
                Native.W32(b, 28, logLen);  // ProtocolDataLength
                int r;
                if (!Native.DeviceIoControl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, b, total, b, total, out r, IntPtr.Zero))
                {
                    error = "The NVMe health log could not be read (" + Native.LastErr() + ").";
                    return null;
                }
                int dataOff = 8 + BitConverter.ToInt32(b, 8 + 16);
                if (dataOff < 8 || dataOff + 200 > b.Length) dataOff = 48;
                var n = new NvmeHealth();
                n.CriticalWarning = b[dataOff];
                n.TempC = BitConverter.ToUInt16(b, dataOff + 1) - 273;
                n.AvailSpare = b[dataOff + 3];
                n.SpareThreshold = b[dataOff + 4];
                n.PercentUsed = b[dataOff + 5];
                n.DataUnitsRead = BitConverter.ToUInt64(b, dataOff + 32);
                n.DataUnitsWritten = BitConverter.ToUInt64(b, dataOff + 48);
                n.PowerCycles = BitConverter.ToUInt64(b, dataOff + 112);
                n.PowerOnHours = BitConverter.ToUInt64(b, dataOff + 128);
                n.UnsafeShutdowns = BitConverter.ToUInt64(b, dataOff + 144);
                n.MediaErrors = BitConverter.ToUInt64(b, dataOff + 160);
                n.ErrorLogEntries = BitConverter.ToUInt64(b, dataOff + 176);
                n.WarnTempMinutes = BitConverter.ToUInt32(b, dataOff + 192);
                n.CritTempMinutes = BitConverter.ToUInt32(b, dataOff + 196);
                return n;
            }
        }
    }
}
