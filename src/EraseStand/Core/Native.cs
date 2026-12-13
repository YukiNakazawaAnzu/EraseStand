using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace EraseStand.Core;

/// <summary>Win32 API の薄いラッパー。物理ディスクの照会・読み書き・ボリュームのロック。</summary>
internal static unsafe class Native
{
    public const uint GENERIC_READ = 0x80000000;
    public const uint GENERIC_WRITE = 0x40000000;
    public const uint FILE_SHARE_READ = 0x1;
    public const uint FILE_SHARE_WRITE = 0x2;
    public const uint OPEN_EXISTING = 3;
    public const uint FILE_FLAG_NO_BUFFERING = 0x20000000;
    public const uint FILE_FLAG_WRITE_THROUGH = 0x80000000;

    public const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    public const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080;
    public const uint IOCTL_DISK_GET_LENGTH_INFO = 0x0007405C;
    public const uint IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x000700A0;
    public const uint IOCTL_DISK_UPDATE_PROPERTIES = 0x00070140;
    public const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;
    public const uint FSCTL_LOCK_VOLUME = 0x00090018;
    public const uint FSCTL_DISMOUNT_VOLUME = 0x00090020;

    public const uint ES_CONTINUOUS = 0x80000000;
    public const uint ES_SYSTEM_REQUIRED = 0x00000001;

    const int StorageDeviceProperty = 0;
    const int StorageDeviceSeekPenaltyProperty = 7;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[]? inBuf, int inSize, byte[]? outBuf, int outSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFilePointerEx(SafeFileHandle h, long distance, out long newPos, uint method);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool WriteFile(SafeFileHandle h, byte* buf, int count, out int written, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadFile(SafeFileHandle h, byte* buf, int count, out int read, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool FlushFileBuffers(SafeFileHandle h);

    [DllImport("kernel32.dll")]
    public static extern uint SetThreadExecutionState(uint flags);

    public static SafeFileHandle OpenDisk(int number, uint access, uint flags, out int error)
    {
        var h = CreateFileW($@"\\.\PhysicalDrive{number}", access, FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero, OPEN_EXISTING, flags, IntPtr.Zero);
        error = h.IsInvalid ? Marshal.GetLastWin32Error() : 0;
        return h;
    }

    public static SafeFileHandle OpenQuery(string path, out int error)
    {
        var h = CreateFileW(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        error = h.IsInvalid ? Marshal.GetLastWin32Error() : 0;
        return h;
    }

    static (byte[] buf, int len) Ioctl(SafeFileHandle h, uint code, byte[]? input, int outSize)
    {
        var outBuf = new byte[outSize];
        if (!DeviceIoControl(h, code, input, input?.Length ?? 0, outBuf, outSize, out int ret, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return (outBuf, ret);
    }

    static bool IoctlNoData(SafeFileHandle h, uint code, out int error)
    {
        bool ok = DeviceIoControl(h, code, null, 0, null, 0, out _, IntPtr.Zero);
        error = ok ? 0 : Marshal.GetLastWin32Error();
        return ok;
    }

    public sealed record DeviceDescriptor(string Vendor, string Product, string Revision, string Serial, uint BusType, bool Removable);

    public static DeviceDescriptor QueryDescriptor(SafeFileHandle h)
    {
        var q = new byte[12];
        BitConverter.GetBytes(StorageDeviceProperty).CopyTo(q, 0);
        var (b, len) = Ioctl(h, IOCTL_STORAGE_QUERY_PROPERTY, q, 4096);
        string Str(int pos)
        {
            uint off = BitConverter.ToUInt32(b, pos);
            if (off == 0 || off == 0xFFFFFFFF || off >= len) return "";
            int end = Array.IndexOf<byte>(b, 0, (int)off, len - (int)off);
            if (end < 0) end = len;
            return Encoding.ASCII.GetString(b, (int)off, end - (int)off).Trim();
        }
        return new DeviceDescriptor(Str(12), Str(16), Str(20), Str(24), BitConverter.ToUInt32(b, 28), b[10] != 0);
    }

    /// <summary>true=HDD（シーク遅延あり）、false=SSD/フラッシュ、null=取得できない（USB ブリッジ等）</summary>
    public static bool? QuerySeekPenalty(SafeFileHandle h)
    {
        try
        {
            var q = new byte[12];
            BitConverter.GetBytes(StorageDeviceSeekPenaltyProperty).CopyTo(q, 0);
            var (b, len) = Ioctl(h, IOCTL_STORAGE_QUERY_PROPERTY, q, 12);
            return len >= 9 ? b[8] != 0 : null;
        }
        catch (Win32Exception) { return null; }
    }

    public static long GetLength(SafeFileHandle h) => BitConverter.ToInt64(Ioctl(h, IOCTL_DISK_GET_LENGTH_INFO, null, 8).buf, 0);

    public static int GetSectorSize(SafeFileHandle h) => (int)BitConverter.ToUInt32(Ioctl(h, IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, null, 256).buf, 20);

    public static int GetDeviceNumber(SafeFileHandle h) => (int)BitConverter.ToUInt32(Ioctl(h, IOCTL_STORAGE_GET_DEVICE_NUMBER, null, 12).buf, 4);

    /// <summary>ボリューム（例 \\.\C:）が載っている物理ディスク番号の一覧。</summary>
    public static List<int> GetVolumeDiskNumbers(string volumePath)
    {
        using var h = OpenQuery(volumePath, out int err);
        if (h.IsInvalid) throw new Win32Exception(err, $"Cannot open {volumePath}");
        var (b, _) = Ioctl(h, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, null, 8 + 24 * 64);
        int count = (int)BitConverter.ToUInt32(b, 0);
        var result = new List<int>();
        for (int i = 0; i < count && i < 64; i++) result.Add((int)BitConverter.ToUInt32(b, 8 + 24 * i));
        return result;
    }

    /// <summary>SAF-06: ボリュームをロックしてマウント解除する。返したハンドルを閉じるまでロックが続く。失敗時は null。</summary>
    public static SafeFileHandle? LockAndDismount(string volumePath, out int error)
    {
        var h = CreateFileW(volumePath, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) { error = Marshal.GetLastWin32Error(); h.Dispose(); return null; }

        bool locked = false;
        error = 0;
        for (int i = 0; i < 5 && !locked; i++)
        {
            locked = IoctlNoData(h, FSCTL_LOCK_VOLUME, out error);
            if (!locked) Thread.Sleep(500);
        }
        if (!locked) { h.Dispose(); return null; }
        if (!IoctlNoData(h, FSCTL_DISMOUNT_VOLUME, out error)) { h.Dispose(); return null; }
        error = 0;
        return h;
    }

    public static void UpdateDiskProperties(SafeFileHandle h) => IoctlNoData(h, IOCTL_DISK_UPDATE_PROPERTIES, out _);

    public static bool WriteAt(SafeFileHandle h, long offset, byte* p, int len, out int error)
    {
        if (!SetFilePointerEx(h, offset, out _, 0)) { error = Marshal.GetLastWin32Error(); return false; }
        if (!WriteFile(h, p, len, out int n, IntPtr.Zero)) { error = Marshal.GetLastWin32Error(); return false; }
        error = n == len ? 0 : -1;
        return n == len;
    }

    public static bool ReadAt(SafeFileHandle h, long offset, byte* p, int len, out int error)
    {
        if (!SetFilePointerEx(h, offset, out _, 0)) { error = Marshal.GetLastWin32Error(); return false; }
        if (!ReadFile(h, p, len, out int n, IntPtr.Zero)) { error = Marshal.GetLastWin32Error(); return false; }
        error = n == len ? 0 : -1;
        return n == len;
    }
}
