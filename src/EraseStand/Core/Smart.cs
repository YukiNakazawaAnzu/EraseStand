using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace EraseStand.Core;

public enum SmartKind { None, Ata, Nvme }

/// <summary>ATA IDENTIFY DEVICE から取った、ドライブ本来の識別情報。</summary>
public sealed record AtaIdentity(string Model, string Serial, string Firmware, long Capacity, bool? IsHdd, int? RotationRate);
public enum SmartHealth { Unknown, Good, Caution, Bad }

public sealed class SmartAttribute
{
    public byte Id { get; init; }
    public ushort Flags { get; init; }
    public byte Current { get; init; }
    public byte Worst { get; init; }
    public byte? Threshold { get; set; }
    public ulong Raw { get; init; }
    public string Name => SmartNames.Of(Id);
}

/// <summary>SMART / NVMe Health の取得結果（7 章）。取得できなかったときは Available=false と理由。</summary>
public sealed class SmartReport
{
    public DateTimeOffset RetrievedAt { get; init; } = DateTimeOffset.Now;
    public SmartKind Kind { get; set; }
    public bool Available { get; set; }
    public string Method { get; set; } = "";
    public string? Error { get; set; }

    public string Model { get; set; } = "";
    public string Firmware { get; set; } = "";
    public string Serial { get; set; } = "";
    public string Wwn { get; set; } = "";
    public long Size { get; set; }
    public string Bus { get; set; } = "";
    public bool? IsHdd { get; set; }
    public int? RotationRate { get; set; }

    public List<SmartAttribute> Attributes { get; } = new();

    // 共通の要約
    public long? PowerOnHours { get; set; }
    public long? PowerCycles { get; set; }
    public int? TemperatureC { get; set; }

    // ATA
    public long? Reallocated { get; set; }     // 05
    public long? Pending { get; set; }         // C5
    public long? Uncorrectable { get; set; }   // C6
    public long? CrcErrors { get; set; }       // C7

    // NVMe
    public byte? CriticalWarning { get; set; }
    public int? AvailableSpare { get; set; }
    public int? SpareThreshold { get; set; }
    public int? PercentageUsed { get; set; }
    public ulong? DataUnitsRead { get; set; }
    public ulong? DataUnitsWritten { get; set; }
    public ulong? MediaErrors { get; set; }
    public ulong? UnsafeShutdowns { get; set; }

    /// <summary>SMT-04：健康状態は参考表示（保証しない）。</summary>
    public SmartHealth Health
    {
        get
        {
            if (!Available) return SmartHealth.Unknown;
            if (Kind == SmartKind.Nvme)
            {
                if (CriticalWarning is > 0) return SmartHealth.Bad;
                if (AvailableSpare is int s && SpareThreshold is int t && t > 0 && s < t) return SmartHealth.Bad;
                if (PercentageUsed is >= 90 || MediaErrors is > 0) return SmartHealth.Caution;
                return SmartHealth.Good;
            }
            if (Attributes.Any(a => a.Threshold is byte th && th > 0 && th < 0xFE && a.Current <= th)) return SmartHealth.Bad;
            if (Reallocated is > 0 || Pending is > 0 || Uncorrectable is > 0) return SmartHealth.Caution;
            return SmartHealth.Good;
        }
    }
}

/// <summary>
/// SMART の読み取り（読み取り系のコマンドだけを送る。書き込み・設定変更のコマンドは送らない）。
/// SATA 直結：SMART_RCV_DRIVE_DATA → だめなら SAT の ATA PASS-THROUGH(16)。
/// USB：SAT の ATA PASS-THROUGH(16)（ブリッジが塞ぐことがある → USB-01/03）。
/// NVMe 直結：IOCTL_STORAGE_QUERY_PROPERTY のログページ 02h（SMT-02）。
/// </summary>
public static unsafe class SmartReader
{
    const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
    const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
    const uint SMART_RCV_DRIVE_DATA = 0x0007C088;
    const uint IOCTL_SCSI_PASS_THROUGH = 0x0004D004;
    const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inSize, byte[] outBuf, int outSize, out int returned, IntPtr overlapped);

    /// <summary>ATA のパススルー（SMART・IDENTIFY）は、アプリ全体で 1 本ずつ送る（同じ USB ブリッジに重ねると応答しないことがある）。</summary>
    static readonly object PassThroughGate = new();

    public static SmartReport Read(DiskEntry d)
    {
        lock (PassThroughGate) return ReadCore(d);
    }

    static SmartReport ReadCore(DiskEntry d)
    {
        var r = new SmartReport
        {
            Model = d.ExpectedModel,
            Firmware = d.Revision,
            Serial = d.Serial,
            Size = d.Size,
            Bus = Fmt.BusName(d.BusTypeCode),
            IsHdd = d.IsHdd,
        };
        var errors = new List<string>();
        try
        {
            if (d.BusTypeCode == 17) // NVMe
            {
                using var h = Open(d.Number, GENERIC_READ, errors);
                if (h is not null && TryNvme(h, r, errors)) return r;
            }
            else
            {
                // パススルー系の IOCTL は読み書きのアクセス権で開いたハンドルを求める（送るのは読み取りコマンドだけ）
                using var h = Open(d.Number, GENERIC_READ | GENERIC_WRITE, errors);
                if (h is not null)
                {
                    bool sata = d.BusTypeCode is 3 or 11;
                    if (sata && TryAta(h, r, viaSat: false, errors)) return r;
                    if (TryAta(h, r, viaSat: true, errors)) return r;
                }
            }
        }
        catch (Exception ex)
        {
            errors.Add(ex.Message);
        }
        r.Available = false;
        r.Error = string.Join("; ", errors.Distinct());
        return r;
    }

    /// <summary>
    /// ATA IDENTIFY DEVICE（読み取りのみ）で、ドライブ本来の型番・シリアル・回転数・容量を取る。
    /// USB ブリッジがブリッジ自身の値を返す場合でも、SAT のパススルーが通ればドライブの値が取れる。
    /// handle を渡さないときは読み書きのアクセス権で開き直す（パススルー系の IOCTL が求めるため。送るのは読み取りコマンドだけ）。
    /// </summary>
    public static AtaIdentity? Identify(int number, bool sataDirect, SafeFileHandle? handle, List<string> errors)
    {
        lock (PassThroughGate) return IdentifyCore(number, sataDirect, handle, errors);
    }

    static AtaIdentity? IdentifyCore(int number, bool sataDirect, SafeFileHandle? handle, List<string> errors)
    {
        SafeFileHandle? own = null;
        try
        {
            var h = handle;
            if (h is null)
            {
                own = Open(number, GENERIC_READ | GENERIC_WRITE, errors);
                if (own is null) return null;
                h = own;
            }
            byte[]? ident = null;
            if (sataDirect) ident = AtaRead(h, viaSat: false, 0xEC, 0, errors);
            if (ident is null || ident.All(b => b == 0)) ident = AtaRead(h, viaSat: true, 0xEC, 0, errors);
            if (ident is null || ident.All(b => b == 0)) return null;
            return ParseIdentity(ident, errors);
        }
        catch (Exception ex)
        {
            errors.Add($"IDENTIFY: {ex.Message}");
            return null;
        }
        finally
        {
            own?.Dispose();
        }
    }

    internal static AtaIdentity? ParseIdentity(byte[] ident, List<string> errors)
    {
        string model = AtaString(ident, 27, 20), fw = AtaString(ident, 23, 4), sn = AtaString(ident, 10, 10);
        // 整合性：word 255 の下位が A5h なら上位はチェックサム（全 512 バイトの和が 0）
        if ((ident[510]) == 0xA5)
        {
            byte sum = 0;
            foreach (var b in ident) sum += b;
            if (sum != 0) { errors.Add("IDENTIFY: checksum error"); return null; }
        }
        if (!Printable(model) || !Printable(sn)) { errors.Add("IDENTIFY: model/serial not printable"); return null; }

        // 容量：48 ビットの LBA（word 83 bit 10）なら words 100-103、なければ words 60-61
        ulong lba = (Word(ident, 83) & 0x0400) != 0
            ? Word(ident, 100) | ((ulong)Word(ident, 101) << 16) | ((ulong)Word(ident, 102) << 32) | ((ulong)Word(ident, 103) << 48)
            : Word(ident, 60) | ((ulong)Word(ident, 61) << 16);
        // 論理セクタ長：word 106 が有効（bit14=1, bit15=0）で bit12 が立っていれば words 117-118（ワード数）
        ushort w106 = Word(ident, 106);
        long logical = 512;
        if ((w106 & 0xC000) == 0x4000 && (w106 & 0x1000) != 0)
        {
            uint words = Word(ident, 117) | ((uint)Word(ident, 118) << 16);
            if (words >= 256) logical = words * 2L;
        }

        bool? hdd = null;
        int? rate = null;
        ushort rot = Word(ident, 217);
        if (rot == 1) { hdd = false; rate = 0; }
        else if (rot >= 0x0401 && rot <= 0xFFFE) { hdd = true; rate = rot; }

        return new AtaIdentity(model, sn, fw, (long)lba * logical, hdd, rate);
    }

    /// <summary>空でなく、表示できる ASCII だけで、同じ文字の繰り返しでない（ブリッジが埋め草を返す場合を除く）。</summary>
    static bool Printable(string s) =>
        s.Length >= 4 && s.All(c => c >= 0x21 && c <= 0x7E || c == ' ') && s.Distinct().Count() > 1;

    static SafeFileHandle? Open(int number, uint access, List<string> errors)
    {
        var h = CreateFileW($@"\\.\PhysicalDrive{number}", access, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid)
        {
            errors.Add($"open: Win32 error {Marshal.GetLastWin32Error()}");
            h.Dispose();
            return null;
        }
        return h;
    }

    // ---------------- ATA ----------------

    static bool TryAta(SafeFileHandle h, SmartReport r, bool viaSat, List<string> errors)
    {
        string method = viaSat ? "SAT ATA PASS-THROUGH(16)" : "SMART_RCV_DRIVE_DATA";
        var data = AtaRead(h, viaSat, 0xB0, 0xD0, errors);
        if (data is null || data.All(b => b == 0))
        {
            if (data is not null) errors.Add($"{method}: empty SMART data");
            return false;
        }
        var thr = AtaRead(h, viaSat, 0xB0, 0xD1, errors);
        var ident = AtaRead(h, viaSat, 0xEC, 0, errors);

        r.Kind = SmartKind.Ata;
        r.Method = method;
        r.Available = true;

        for (int i = 0; i < 30; i++)
        {
            int o = 2 + i * 12;
            byte id = data[o];
            if (id == 0) continue;
            ulong raw = 0;
            for (int k = 5; k >= 0; k--) raw = (raw << 8) | data[o + 5 + k];
            r.Attributes.Add(new SmartAttribute
            {
                Id = id,
                Flags = BitConverter.ToUInt16(data, o + 1),
                Current = data[o + 3],
                Worst = data[o + 4],
                Raw = raw,
            });
        }
        if (thr is not null && !thr.All(b => b == 0))
        {
            for (int i = 0; i < 30; i++)
            {
                int o = 2 + i * 12;
                var a = r.Attributes.FirstOrDefault(x => x.Id == thr[o]);
                if (a is not null && thr[o] != 0) a.Threshold = thr[o + 1];
            }
        }

        if (ident is not null && !ident.All(b => b == 0))
        {
            string model = AtaString(ident, 27, 20), fw = AtaString(ident, 23, 4), sn = AtaString(ident, 10, 10);
            if (model.Length > 0) r.Model = model;
            if (fw.Length > 0) r.Firmware = fw;
            if (sn.Length > 0) r.Serial = sn;
            ushort w108 = Word(ident, 108);
            if (w108 >> 12 == 5)
                r.Wwn = $"{w108:X4}{Word(ident, 109):X4}{Word(ident, 110):X4}{Word(ident, 111):X4}";
            ushort rot = Word(ident, 217);
            if (rot == 1) { r.RotationRate = 0; r.IsHdd = false; }
            else if (rot >= 0x0401 && rot <= 0xFFFE) { r.RotationRate = rot; r.IsHdd = true; }
        }

        long? Raw(byte id, bool low32 = false, bool low16 = false)
        {
            var a = r.Attributes.FirstOrDefault(x => x.Id == id);
            if (a is null) return null;
            if (low16) return (long)(a.Raw & 0xFFFF);
            if (low32) return (long)(a.Raw & 0xFFFFFFFF);
            return (long)a.Raw;
        }
        r.PowerOnHours = Raw(0x09, low32: true);
        r.PowerCycles = Raw(0x0C, low32: true);
        var temp = r.Attributes.FirstOrDefault(x => x.Id == 0xC2) ?? r.Attributes.FirstOrDefault(x => x.Id == 0xBE);
        if (temp is not null && (temp.Raw & 0xFF) is > 0 and < 120) r.TemperatureC = (int)(temp.Raw & 0xFF);
        r.Reallocated = Raw(0x05, low16: true);
        r.Pending = Raw(0xC5, low16: true);
        r.Uncorrectable = Raw(0xC6, low16: true);
        r.CrcErrors = Raw(0xC7, low32: true);
        return true;
    }

    static ushort Word(byte[] b, int w) => BitConverter.ToUInt16(b, w * 2);

    static string AtaString(byte[] b, int word, int words)
    {
        var chars = new byte[words * 2];
        for (int i = 0; i < words; i++)
        {
            chars[i * 2] = b[(word + i) * 2 + 1];
            chars[i * 2 + 1] = b[(word + i) * 2];
        }
        return Encoding.ASCII.GetString(chars).Replace('\0', ' ').Trim();
    }

    /// <summary>ATA の読み取りコマンド（SMART READ DATA / READ THRESHOLDS / IDENTIFY DEVICE）を 512 バイト受け取る。</summary>
    static byte[]? AtaRead(SafeFileHandle h, bool viaSat, byte command, byte features, List<string> errors)
    {
        if (command != 0xB0 && command != 0xEC) throw new InvalidOperationException("Only read commands are allowed.");
        bool smart = command == 0xB0;
        return viaSat ? SatRead(h, command, features, smart, errors) : RcvRead(h, command, features, smart, errors);
    }

    static byte[]? RcvRead(SafeFileHandle h, byte command, byte features, bool smart, List<string> errors)
    {
        var inp = new byte[32];
        BitConverter.GetBytes(512u).CopyTo(inp, 0);
        inp[4] = features;
        inp[5] = 1;                       // sector count
        inp[6] = 1;                       // sector number
        inp[7] = smart ? (byte)0x4F : (byte)0;
        inp[8] = smart ? (byte)0xC2 : (byte)0;
        inp[9] = 0xA0;
        inp[10] = command;
        var outp = new byte[16 + 512];
        if (!DeviceIoControl(h, SMART_RCV_DRIVE_DATA, inp, inp.Length, outp, outp.Length, out int ret, IntPtr.Zero))
        {
            errors.Add($"SMART_RCV_DRIVE_DATA {command:X2}/{features:X2}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
            return null;
        }
        if (ret < 16 + 512) { errors.Add("SMART_RCV_DRIVE_DATA: short"); return null; }
        if (outp[4] != 0) { errors.Add($"SMART_RCV_DRIVE_DATA: driver error {outp[4]}, ide {outp[5]}"); return null; }
        return outp.AsSpan(16, 512).ToArray();
    }

    static byte[]? SatRead(SafeFileHandle h, byte command, byte features, bool smart, List<string> errors)
    {
        // SCSI_PASS_THROUGH（x64 で 56 バイト）＋センス 32 バイト＋データ 512 バイト
        const int HeaderLen = 56, SenseOff = 56, SenseLen = 32, DataOff = 88, DataLen = 512;
        var buf = new byte[DataOff + DataLen];
        BitConverter.GetBytes((ushort)HeaderLen).CopyTo(buf, 0);
        buf[6] = 16;                      // CdbLength
        buf[7] = SenseLen;                // SenseInfoLength
        buf[8] = 1;                       // DataIn = SCSI_IOCTL_DATA_IN
        BitConverter.GetBytes((uint)DataLen).CopyTo(buf, 12);
        BitConverter.GetBytes(15u).CopyTo(buf, 16);        // TimeOutValue（秒）
        BitConverter.GetBytes((ulong)DataOff).CopyTo(buf, 24);
        BitConverter.GetBytes((uint)SenseOff).CopyTo(buf, 32);
        // ATA PASS-THROUGH(16)：PIO Data-In、T_DIR=受信、BYT_BLOK=1、T_LENGTH=セクタ数の欄
        int c = 36;
        buf[c + 0] = 0x85;
        buf[c + 1] = 4 << 1;
        buf[c + 2] = 0x0E;
        buf[c + 4] = features;
        buf[c + 6] = 1;
        buf[c + 8] = smart ? (byte)0x00 : (byte)0;
        buf[c + 10] = smart ? (byte)0x4F : (byte)0;
        buf[c + 12] = smart ? (byte)0xC2 : (byte)0;
        buf[c + 13] = 0xA0;
        buf[c + 14] = command;
        var outp = new byte[buf.Length];
        if (!DeviceIoControl(h, IOCTL_SCSI_PASS_THROUGH, buf, buf.Length, outp, outp.Length, out int ret, IntPtr.Zero))
        {
            errors.Add($"SAT {command:X2}/{features:X2}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
            return null;
        }
        byte scsiStatus = outp[2];
        if (scsiStatus != 0) { errors.Add($"SAT {command:X2}/{features:X2}: SCSI status {scsiStatus:X2}, sense key {(outp[SenseOff + 2] & 0x0F):X}"); return null; }
        uint got = BitConverter.ToUInt32(outp, 12);
        if (got < DataLen) { errors.Add($"SAT {command:X2}/{features:X2}: {got} bytes"); return null; }
        return outp.AsSpan(DataOff, DataLen).ToArray();
    }

    // ---------------- NVMe ----------------

    static bool TryNvme(SafeFileHandle h, SmartReport r, List<string> errors)
    {
        byte[]? log = null;
        foreach (int prop in new[] { 50, 49 }) // StorageDeviceProtocolSpecificProperty, StorageAdapterProtocolSpecificProperty
        {
            log = NvmeLogPage(h, prop, 0x02, 512, errors);
            if (log is not null) break;
        }
        if (log is null) return false;

        r.Kind = SmartKind.Nvme;
        r.Method = "NVMe Get Log Page 02h (IOCTL_STORAGE_QUERY_PROPERTY)";
        r.Available = true;
        r.IsHdd = false;
        r.CriticalWarning = log[0];
        int kelvin = BitConverter.ToUInt16(log, 1);
        if (kelvin > 0) r.TemperatureC = kelvin - 273;
        r.AvailableSpare = log[3];
        r.SpareThreshold = log[4];
        r.PercentageUsed = log[5];
        r.DataUnitsRead = U64(log, 32);
        r.DataUnitsWritten = U64(log, 48);
        r.PowerCycles = (long)Math.Min(U64(log, 112), long.MaxValue);
        r.PowerOnHours = (long)Math.Min(U64(log, 128), long.MaxValue);
        r.UnsafeShutdowns = U64(log, 144);
        r.MediaErrors = U64(log, 160);
        return true;
    }

    /// <summary>128 ビットの欄は下位 64 ビットだけ使う（それを超える値は実用上ない）。</summary>
    static ulong U64(byte[] b, int off) => BitConverter.ToUInt64(b, off);

    static byte[]? NvmeLogPage(SafeFileHandle h, int propertyId, uint logId, int length, List<string> errors)
    {
        const int Header = 8, ProtoLen = 40;
        var buf = new byte[Header + ProtoLen + length];
        BitConverter.GetBytes(propertyId).CopyTo(buf, 0);
        BitConverter.GetBytes(0).CopyTo(buf, 4);                    // PropertyStandardQuery
        BitConverter.GetBytes(3).CopyTo(buf, Header + 0);           // ProtocolTypeNvme
        BitConverter.GetBytes(2).CopyTo(buf, Header + 4);           // NVMeDataTypeLogPage
        BitConverter.GetBytes(logId).CopyTo(buf, Header + 8);       // ProtocolDataRequestValue
        BitConverter.GetBytes(0u).CopyTo(buf, Header + 12);         // SubValue（オフセット下位）
        BitConverter.GetBytes((uint)ProtoLen).CopyTo(buf, Header + 16); // ProtocolDataOffset
        BitConverter.GetBytes((uint)length).CopyTo(buf, Header + 20);   // ProtocolDataLength
        var outp = new byte[buf.Length];
        if (!DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, buf, buf.Length, outp, outp.Length, out int ret, IntPtr.Zero))
        {
            errors.Add($"NVMe log {logId:X2} (property {propertyId}): {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
            return null;
        }
        // 出力：STORAGE_PROTOCOL_DATA_DESCRIPTOR（Version, Size, STORAGE_PROTOCOL_SPECIFIC_DATA）
        uint dataOff = BitConverter.ToUInt32(outp, 8 + 16);
        uint dataLen = BitConverter.ToUInt32(outp, 8 + 20);
        int start = 8 + (int)dataOff;
        if (dataLen < length || start + length > ret) { errors.Add($"NVMe log {logId:X2}: {dataLen} bytes"); return null; }
        return outp.AsSpan(start, length).ToArray();
    }
}

/// <summary>主な SMART 属性の名前（表示用）。</summary>
public static class SmartNames
{
    static readonly Dictionary<byte, string> Names = new()
    {
        [0x01] = "Raw Read Error Rate",
        [0x02] = "Throughput Performance",
        [0x03] = "Spin-Up Time",
        [0x04] = "Start/Stop Count",
        [0x05] = "Reallocated Sectors Count",
        [0x07] = "Seek Error Rate",
        [0x08] = "Seek Time Performance",
        [0x09] = "Power-On Hours",
        [0x0A] = "Spin Retry Count",
        [0x0B] = "Calibration Retry Count",
        [0x0C] = "Power Cycle Count",
        [0x16] = "Current Helium Level",
        [0xAA] = "Available Reserved Space",
        [0xAB] = "Program Fail Count",
        [0xAC] = "Erase Fail Count",
        [0xAD] = "Wear Leveling Count",
        [0xAE] = "Unexpected Power Loss Count",
        [0xB1] = "Wear Range Delta",
        [0xB3] = "Used Reserved Block Count",
        [0xB4] = "Unused Reserved Block Count",
        [0xB5] = "Program Fail Count",
        [0xB6] = "Erase Fail Count",
        [0xB7] = "SATA Downshift Error Count",
        [0xB8] = "End-to-End Error",
        [0xBB] = "Reported Uncorrectable Errors",
        [0xBC] = "Command Timeout",
        [0xBD] = "High Fly Writes",
        [0xBE] = "Airflow Temperature",
        [0xBF] = "G-Sense Error Rate",
        [0xC0] = "Power-Off Retract Count",
        [0xC1] = "Load/Unload Cycle Count",
        [0xC2] = "Temperature",
        [0xC3] = "Hardware ECC Recovered",
        [0xC4] = "Reallocation Event Count",
        [0xC5] = "Current Pending Sector Count",
        [0xC6] = "Uncorrectable Sector Count",
        [0xC7] = "UltraDMA CRC Error Count",
        [0xC8] = "Write Error Rate",
        [0xCA] = "Data Address Mark Errors",
        [0xDC] = "Disk Shift",
        [0xDF] = "Load/Unload Retry Count",
        [0xE0] = "Load Friction",
        [0xE2] = "Load-in Time",
        [0xE7] = "SSD Life Left / Temperature",
        [0xE8] = "Endurance Remaining",
        [0xE9] = "Media Wearout Indicator",
        [0xF0] = "Head Flying Hours",
        [0xF1] = "Total LBAs Written",
        [0xF2] = "Total LBAs Read",
        [0xFE] = "Free Fall Protection",
    };

    public static string Of(byte id) => Names.TryGetValue(id, out var n) ? n : "Vendor Specific";

    /// <summary>注意して見る属性（画像で強調する）。</summary>
    public static bool IsKey(byte id) => id is 0x05 or 0xC5 or 0xC6 or 0xC7 or 0x09 or 0x0C or 0xC2;
}
