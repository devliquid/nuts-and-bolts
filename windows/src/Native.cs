using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace NutsAndBolts
{
    internal static class Native
    {
        public const uint GENERIC_READ = 0x80000000;
        public const uint GENERIC_WRITE = 0x40000000;
        public const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2;
        public const uint CREATE_NEW = 1, OPEN_EXISTING = 3;
        public const uint FILE_FLAG_NO_BUFFERING = 0x20000000;
        public const uint FILE_FLAG_WRITE_THROUGH = 0x80000000;
        public const uint FILE_FLAG_DELETE_ON_CLOSE = 0x04000000;
        public const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, MEM_RELEASE = 0x8000, PAGE_READWRITE = 0x04;

        public const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
        public const uint IOCTL_STORAGE_REINITIALIZE_MEDIA = 0x002D9640;
        public const uint IOCTL_STORAGE_MANAGE_DATA_SET_ATTRIBUTES = 0x002D9404;
        public const uint IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x000700A0;
        public const uint IOCTL_DISK_GET_LENGTH_INFO = 0x0007405C;
        public const uint IOCTL_DISK_UPDATE_PROPERTIES = 0x00070140;
        public const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;
        public const uint FSCTL_LOCK_VOLUME = 0x00090018;
        public const uint FSCTL_UNLOCK_VOLUME = 0x0009001C;
        public const uint FSCTL_DISMOUNT_VOLUME = 0x00090020;
        public const uint SMART_SEND_DRIVE_COMMAND = 0x0007C084;
        public const uint SMART_RCV_DRIVE_DATA = 0x0007C088;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inSize, byte[] outBuf, int outSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReadFile(SafeFileHandle h, IntPtr buf, int len, out int read, IntPtr ov);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool WriteFile(SafeFileHandle h, IntPtr buf, int len, out int written, IntPtr ov);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetFilePointerEx(SafeFileHandle h, long dist, out long newPos, uint method);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool FlushFileBuffers(SafeFileHandle h);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr VirtualAlloc(IntPtr addr, UIntPtr size, uint type, uint protect);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool VirtualFree(IntPtr addr, UIntPtr size, uint type);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool VirtualLock(IntPtr addr, UIntPtr size);

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentThread();

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        public static extern UIntPtr SetThreadAffinityMask(IntPtr h, UIntPtr mask);

        [DllImport("kernel32.dll")]
        public static extern bool IsProcessorFeaturePresent(int feature);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);

        [StructLayout(LayoutKind.Sequential)]
        public class MEMORYSTATUSEX
        {
            public uint dwLength = 64;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll")]
        public static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX m);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr FindFirstVolume(StringBuilder name, int len);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool FindNextVolume(IntPtr h, StringBuilder name, int len);

        [DllImport("kernel32.dll")]
        public static extern bool FindVolumeClose(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool GetVolumePathNamesForVolumeName(string vol, char[] buf, int len, out int ret);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool GetVolumeInformation(string root, StringBuilder label, int labelLen, out uint serial, out uint maxComp, out uint flags, StringBuilder fs, int fsLen);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool GetDiskFreeSpaceEx(string dir, out ulong freeToCaller, out ulong total, out ulong free);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern int QueryDosDevice(string name, StringBuilder target, int max);

        /// <summary>Current kernel device path for a disk, e.g. \Device\Harddisk7\DR29 (the DR number changes on every reconnect).</summary>
        public static string DiskDevicePath(int disk)
        {
            var sb = new StringBuilder(1024);
            return QueryDosDevice("PhysicalDrive" + disk, sb, sb.Capacity) > 0 ? sb.ToString() : "";
        }

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        public static extern int SetWindowTheme(IntPtr hWnd, string app, string idList);

        public static SafeFileHandle OpenDevice(string path, bool write, bool unbuffered)
        {
            uint access = write ? (GENERIC_READ | GENERIC_WRITE) : GENERIC_READ;
            uint flags = unbuffered ? (FILE_FLAG_NO_BUFFERING | FILE_FLAG_WRITE_THROUGH) : 0;
            return CreateFile(path, access, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, flags, IntPtr.Zero);
        }

        public static SafeFileHandle OpenQuery(string path)
        {
            return CreateFile(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        }

        public static string ErrText(int code)
        {
            return string.Format("{0} (Win32 error {1})", new Win32Exception(code).Message, code);
        }

        public static string LastErr()
        {
            return ErrText(Marshal.GetLastWin32Error());
        }

        /// <summary>IOCTL_STORAGE_QUERY_PROPERTY with a standard query; returns null on failure.</summary>
        public static byte[] QueryProperty(SafeFileHandle h, int propertyId, int outSize)
        {
            byte[] q = new byte[12];
            BitConverter.GetBytes(propertyId).CopyTo(q, 0);
            byte[] o = new byte[outSize];
            int ret;
            if (!DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, q, q.Length, o, o.Length, out ret, IntPtr.Zero)) return null;
            if (ret == 0) return null;
            return o;
        }

        public static string Ansi(byte[] b, int off)
        {
            if (b == null || off <= 0 || off >= b.Length) return "";
            int e = off;
            while (e < b.Length && b[e] != 0) e++;
            return Encoding.ASCII.GetString(b, off, e - off).Trim();
        }

        public static void W32(byte[] b, int off, int v) { BitConverter.GetBytes(v).CopyTo(b, off); }
    }

    /// <summary>Page-aligned unmanaged buffer (required for unbuffered raw disk I/O).</summary>
    internal sealed class AlignedBuffer : IDisposable
    {
        public IntPtr Ptr;
        public readonly int Size;
        public AlignedBuffer(int size)
        {
            Size = size;
            Ptr = Native.VirtualAlloc(IntPtr.Zero, new UIntPtr((uint)size), Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);
            if (Ptr == IntPtr.Zero) throw new OutOfMemoryException("Could not allocate I/O buffer");
        }
        public unsafe void Fill(byte v)
        {
            byte* p = (byte*)Ptr;
            ulong pat = 0x0101010101010101UL * v;
            ulong* q = (ulong*)p;
            for (int i = 0; i < Size / 8; i++) q[i] = pat;
        }
        public void Dispose()
        {
            if (Ptr != IntPtr.Zero) { Native.VirtualFree(Ptr, UIntPtr.Zero, Native.MEM_RELEASE); Ptr = IntPtr.Zero; }
        }
    }

    /// <summary>Direct sector-level access to a physical disk (bypasses the file system).</summary>
    internal sealed class RawDisk : IDisposable
    {
        public readonly int Number;
        public readonly SafeFileHandle Handle;
        public long Size;
        public int SectorSize = 512;

        public RawDisk(int number, bool write)
        {
            Number = number;
            Handle = Native.OpenDevice(@"\\.\PhysicalDrive" + number, write, true);
            if (Handle.IsInvalid) throw new IOException("Cannot open PhysicalDrive" + number + ": " + Native.LastErr());
            int r;
            byte[] o = new byte[8];
            if (Native.DeviceIoControl(Handle, Native.IOCTL_DISK_GET_LENGTH_INFO, null, 0, o, 8, out r, IntPtr.Zero)) Size = BitConverter.ToInt64(o, 0);
            byte[] g = new byte[256];
            if (Native.DeviceIoControl(Handle, Native.IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, null, 0, g, g.Length, out r, IntPtr.Zero))
            {
                int bps = BitConverter.ToInt32(g, 20);
                if (bps >= 512 && bps <= 65536) SectorSize = bps;
                if (Size == 0) Size = BitConverter.ToInt64(g, 24);
            }
        }

        public int Read(long offset, IntPtr buf, int len, out int err)
        {
            err = 0;
            long np;
            if (!Native.SetFilePointerEx(Handle, offset, out np, 0)) { err = Marshal.GetLastWin32Error(); return -1; }
            int rd;
            if (!Native.ReadFile(Handle, buf, len, out rd, IntPtr.Zero)) { err = Marshal.GetLastWin32Error(); return -1; }
            return rd;
        }

        public int Write(long offset, IntPtr buf, int len, out int err)
        {
            err = 0;
            long np;
            if (!Native.SetFilePointerEx(Handle, offset, out np, 0)) { err = Marshal.GetLastWin32Error(); return -1; }
            int wr;
            if (!Native.WriteFile(Handle, buf, len, out wr, IntPtr.Zero)) { err = Marshal.GetLastWin32Error(); return -1; }
            return wr;
        }

        public void Dispose() { Handle.Dispose(); }
    }

    /// <summary>Locks and dismounts every volume on a disk so raw writes are permitted.</summary>
    internal sealed class VolumeLocker : IDisposable
    {
        private readonly System.Collections.Generic.List<SafeFileHandle> handles = new System.Collections.Generic.List<SafeFileHandle>();

        public static VolumeLocker Lock(DiskInfo d, bool force, Action<string> log, out string error)
        {
            error = null;
            var vl = new VolumeLocker();
            foreach (var v in d.Volumes)
            {
                var h = Native.OpenDevice(v.DevicePath, true, false);
                if (h.IsInvalid) { error = "Cannot open volume " + v.Display + ": " + Native.LastErr(); vl.Dispose(); return null; }
                int r;
                bool locked = Native.DeviceIoControl(h, Native.FSCTL_LOCK_VOLUME, null, 0, null, 0, out r, IntPtr.Zero);
                if (!locked && force)
                {
                    if (log != null) log("Volume " + v.Display + " is in use - forcing dismount.");
                    Native.DeviceIoControl(h, Native.FSCTL_DISMOUNT_VOLUME, null, 0, null, 0, out r, IntPtr.Zero);
                    locked = Native.DeviceIoControl(h, Native.FSCTL_LOCK_VOLUME, null, 0, null, 0, out r, IntPtr.Zero);
                }
                if (!locked)
                {
                    error = "Volume " + v.Display + " is in use and could not be locked. Close any programs or windows using it and try again (or enable forced dismount).";
                    h.Dispose(); vl.Dispose(); return null;
                }
                Native.DeviceIoControl(h, Native.FSCTL_DISMOUNT_VOLUME, null, 0, null, 0, out r, IntPtr.Zero);
                vl.handles.Add(h);
                if (log != null) log("Locked and dismounted volume " + v.Display);
            }
            return vl;
        }

        public void Dispose()
        {
            foreach (var h in handles)
            {
                int r;
                try { Native.DeviceIoControl(h, Native.FSCTL_UNLOCK_VOLUME, null, 0, null, 0, out r, IntPtr.Zero); } catch { }
                h.Dispose();
            }
            handles.Clear();
        }
    }
}
