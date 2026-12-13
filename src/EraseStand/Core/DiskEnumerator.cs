using System.ComponentModel;
using System.Management;

using EraseStand;

namespace EraseStand.Core;

public enum ExcludeReason
{
    None,
    System,
    Boot,
    Critical,       // ページファイル・Windows・アプリ本体・ログのあるディスク
    BusType,        // iSCSI・仮想・記憶域スペース・RAID・未対応の接続方式
    StorageSpaces,
    Clustered,
    QueryFailed,
    ReadOnly,
    NoSerial,
    DuplicateSerial,
}

public enum IdentitySource
{
    /// <summary>ストレージの記述子（Windows が返す値）</summary>
    Descriptor,
    /// <summary>ATA IDENTIFY DEVICE（USB ブリッジ越しに読んだドライブ本来の値）</summary>
    Ata,
}

public sealed class VolumeInfo
{
    public string? DriveLetter { get; init; }
    public string? Label { get; init; }
    public string? FileSystem { get; init; }
    public long PartitionSize { get; init; }
    public long? TotalSize { get; init; }
    public long? FreeSpace { get; init; }
    public string PartitionType { get; init; } = "";
}

public sealed class DiskEntry
{
    public int Number { get; init; }
    public string FriendlyName { get; set; } = "";
    public string Vendor { get; set; } = "";
    public string Product { get; set; } = "";
    public string Revision { get; set; } = "";
    public string Serial { get; set; } = "";
    public long Size { get; set; }
    public int SectorSize { get; set; } = 512;
    public uint BusTypeCode { get; set; }
    public bool? IsHdd { get; set; }
    public bool Removable { get; set; }
    public bool IsSystem { get; set; }
    public bool IsBoot { get; set; }
    public bool IsOffline { get; set; }
    public bool IsReadOnly { get; set; }
    public List<VolumeInfo> Volumes { get; } = new();
    /// <summary>消去前にロックするボリュームのパス（\\?\Volume{GUID} など）</summary>
    public List<string> VolumePaths { get; } = new();
    public bool NasSignature { get; set; }
    public bool Protected { get; set; }
    public bool DevWriteAllowed { get; set; }
    public ExcludeReason Exclude { get; set; } = ExcludeReason.None;
    public string? ExcludeDetail { get; set; }

    /// <summary>識別情報（FriendlyName・Product・Serial・Revision）の出どころ。</summary>
    public IdentitySource IdentitySource { get; set; } = IdentitySource.Descriptor;
    /// <summary>USB ブリッジなどが返した値（IdentitySource が Ata のとき。照合ではこちらも比べる）。</summary>
    public string BridgeName { get; set; } = "";
    public string BridgeVendor { get; set; } = "";
    public string BridgeProduct { get; set; } = "";
    public string BridgeSerial { get; set; } = "";
    public int? RotationRate { get; set; }

    /// <summary>IOCTL_STORAGE_QUERY_PROPERTY（ストレージの記述子）が返す型番・シリアル。</summary>
    public string DescriptorProduct => IdentitySource == IdentitySource.Ata ? BridgeProduct : Product;
    public string DescriptorSerial => IdentitySource == IdentitySource.Ata ? BridgeSerial : Serial;

    public bool CanErase => Exclude == ExcludeReason.None && !Protected;

    /// <summary>SAF-03 で手入力してもらう型番。</summary>
    public string ExpectedModel => !string.IsNullOrWhiteSpace(Product) ? Product.Trim() : FriendlyName.Trim();
}

/// <summary>
/// 物理ディスクの一覧を作る。判定できないときは「除外」側に倒す（SAF-01）。
/// 表示用の情報は WMI（MSFT_Disk / MSFT_Partition）、識別情報（シリアル・型番・容量）は IOCTL から取り、
/// 消去直前の照合（SAF-04）でも同じ IOCTL で取り直して比べる。
/// </summary>
public static class DiskEnumerator
{
    // STORAGE_BUS_TYPE: 3 ATA, 7 USB, 10 SAS, 11 SATA, 12 SD, 13 MMC, 17 NVMe だけを対象にする。
    // 9 iSCSI（NAS の LUN の可能性）、14 Virtual、15 FileBackedVirtual（VHD）、16 Spaces、8 RAID、6 Fibre Channel、
    // 1 SCSI、0 Unknown などは対象外（SAF-02）。
    static readonly HashSet<uint> AllowedBus = new() { 3, 7, 10, 11, 12, 13, 17 };

    static readonly HashSet<string> NasGptTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "{a19d880f-05fc-4d3b-a006-743f0f84911e}", // Linux RAID（QNAP などの md RAID）
        "{e6d6d379-f507-44c2-a23c-238f2a3df928}", // Linux LVM
    };
    const string StorageSpacesGpt = "{e75caf8f-f680-4cee-afa3-b001e56efc2d}";
    static readonly HashSet<int> NasMbrTypes = new() { 0xFD, 0x8E };

    /// <summary>
    /// 一覧の作成は 1 本ずつ行う。2 台同時に消去を始めると、各ジョブが同時に一覧を取り直し（SAF-04）、
    /// 同じ USB ブリッジに IDENTIFY が重なって応答しない（タイムアウトする）ことがあったため（0.9.1 の 2 台用お立ち台）。
    /// </summary>
    static readonly object EnumerateGate = new();

    public static List<DiskEntry> Enumerate(AppSettings settings, IEnumerable<string> extraCriticalPaths)
    {
        lock (EnumerateGate) return EnumerateCore(settings, extraCriticalPaths);
    }

    static List<DiskEntry> EnumerateCore(AppSettings settings, IEnumerable<string> extraCriticalPaths)
    {
        var scope = new ManagementScope(@"\\.\ROOT\Microsoft\Windows\Storage");
        scope.Connect();

        var disks = new List<DiskEntry>();
        var clustered = new HashSet<int>();
        using (var s = new ManagementObjectSearcher(scope, new ObjectQuery(
                   "SELECT Number,FriendlyName,BusType,IsSystem,IsBoot,IsOffline,IsReadOnly,IsClustered,IsHighlyAvailable FROM MSFT_Disk")))
        {
            foreach (ManagementObject mo in s.Get())
            {
                using (mo)
                {
                    int n = Convert.ToInt32(mo["Number"]);
                    var d = new DiskEntry
                    {
                        Number = n,
                        FriendlyName = (mo["FriendlyName"] as string ?? "").Trim(),
                        BusTypeCode = Convert.ToUInt32(mo["BusType"] ?? 0),
                        IsSystem = mo["IsSystem"] as bool? ?? true,   // 取れなければ除外側
                        IsBoot = mo["IsBoot"] as bool? ?? true,
                        IsOffline = mo["IsOffline"] as bool? ?? false,
                        IsReadOnly = mo["IsReadOnly"] as bool? ?? false,
                    };
                    if ((mo["IsClustered"] as bool? ?? false) || (mo["IsHighlyAvailable"] as bool? ?? false)) clustered.Add(n);
                    disks.Add(d);
                }
            }
        }

        var critical = CriticalDiskNumbers(extraCriticalPaths);
        var spaces = new HashSet<int>();

        using (var s = new ManagementObjectSearcher(scope, new ObjectQuery(
                   "SELECT DiskNumber,DriveLetter,GptType,MbrType,Size,AccessPaths FROM MSFT_Partition")))
        {
            foreach (ManagementObject mo in s.Get())
            {
                using (mo)
                {
                    int n = Convert.ToInt32(mo["DiskNumber"]);
                    var d = disks.FirstOrDefault(x => x.Number == n);
                    if (d is null) continue;

                    string gpt = (mo["GptType"] as string ?? "").Trim();
                    int mbr = mo["MbrType"] is null ? 0 : Convert.ToInt32(mo["MbrType"]);
                    long size = mo["Size"] is null ? 0 : Convert.ToInt64(mo["Size"]);
                    char? letter = ToDriveLetter(mo["DriveLetter"]);
                    var paths = mo["AccessPaths"] as string[] ?? Array.Empty<string>();

                    if (NasGptTypes.Contains(gpt) || NasMbrTypes.Contains(mbr)) d.NasSignature = true;
                    if (string.Equals(gpt, StorageSpacesGpt, StringComparison.OrdinalIgnoreCase)) spaces.Add(n);

                    bool hasVolumePath = false;
                    foreach (var p in paths)
                    {
                        if (p.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase))
                        {
                            d.VolumePaths.Add(p.TrimEnd('\\'));
                            hasVolumePath = true;
                        }
                    }
                    if (!hasVolumePath && letter is char l1) d.VolumePaths.Add($@"\\.\{l1}:");

                    string? label = null, fs = null;
                    long? total = null, free = null;
                    if (letter is char l2)
                    {
                        try
                        {
                            var di = new DriveInfo($"{l2}:\\");
                            if (di.IsReady)
                            {
                                label = di.VolumeLabel;
                                fs = di.DriveFormat;
                                total = di.TotalSize;
                                free = di.TotalFreeSpace;
                            }
                        }
                        catch { /* 表示用なので無視 */ }
                    }

                    d.Volumes.Add(new VolumeInfo
                    {
                        DriveLetter = letter?.ToString(),
                        Label = label,
                        FileSystem = fs,
                        PartitionSize = size,
                        TotalSize = total,
                        FreeSpace = free,
                        PartitionType = gpt.Length > 0 ? gpt : (mbr != 0 ? $"MBR 0x{mbr:X2}" : ""),
                    });
                }
            }
        }

        foreach (var d in disks) QueryIdentity(d);

        var duplicated = DuplicateSerialDisks(disks);

        foreach (var d in disks)
        {
            // 0.9.0 までの保護登録はブリッジのシリアルで入っていることがあるので、両方で見る
            d.Protected = settings.IsProtected(d.Serial) || (d.BridgeSerial.Length > 0 && settings.IsProtected(d.BridgeSerial));
            d.DevWriteAllowed = settings.IsDevWriteAllowed(d.Serial);

            if (d.Exclude != ExcludeReason.None) continue; // QueryFailed は設定済み
            d.Exclude =
                d.IsSystem ? ExcludeReason.System :
                d.IsBoot ? ExcludeReason.Boot :
                critical.Contains(d.Number) ? ExcludeReason.Critical :
                !AllowedBus.Contains(d.BusTypeCode) ? ExcludeReason.BusType :
                spaces.Contains(d.Number) ? ExcludeReason.StorageSpaces :
                clustered.Contains(d.Number) ? ExcludeReason.Clustered :
                d.IsReadOnly ? ExcludeReason.ReadOnly :
                d.Serial.Length == 0 ? ExcludeReason.NoSerial :
                duplicated.Contains(d.Number) ? ExcludeReason.DuplicateSerial :
                ExcludeReason.None;
            if (d.Exclude == ExcludeReason.BusType) d.ExcludeDetail = Fmt.BusName(d.BusTypeCode);
        }

        // 除外の理由が System/Boot/Critical の場合も、上の順で先に決まるよう QueryFailed より優先させる
        foreach (var d in disks.Where(x => x.Exclude == ExcludeReason.QueryFailed))
        {
            if (d.IsSystem) d.Exclude = ExcludeReason.System;
            else if (d.IsBoot) d.Exclude = ExcludeReason.Boot;
            else if (critical.Contains(d.Number)) d.Exclude = ExcludeReason.Critical;
        }

        return disks.OrderBy(d => d.Number).ToList();
    }

    /// <summary>
    /// シリアルが重複していて見分けられないディスクの番号。
    /// １ 使うシリアル（IDENTIFY が取れたときは本来の値）が別のディスクと同じなら除外。
    /// ２ 記述子のシリアルが別のディスクと同じで、IDENTIFY が取れていないディスクも除外（同じ値を返すブリッジに 2 本入っている場合など）。
    ///    IDENTIFY が取れたディスクは、書き込み直前にも IDENTIFY で照合するので見分けられる。
    /// </summary>
    internal static HashSet<int> DuplicateSerialDisks(IReadOnlyCollection<DiskEntry> disks)
    {
        static HashSet<string> Shared(IEnumerable<string> values) => values
            .Select(AppSettings.Normalize)
            .Where(s => s.Length > 0)
            .GroupBy(s => s)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet();
        var dupSerials = Shared(disks.Select(d => d.Serial));
        var dupDescriptor = Shared(disks.Select(d => d.DescriptorSerial));
        return disks
            .Where(d => dupSerials.Contains(AppSettings.Normalize(d.Serial)) ||
                        (d.IdentitySource == IdentitySource.Descriptor && dupDescriptor.Contains(AppSettings.Normalize(d.Serial))))
            .Select(d => d.Number)
            .ToHashSet();
    }

    static void QueryIdentity(DiskEntry d)
    {
        var h = Native.OpenDisk(d.Number, Native.GENERIC_READ, 0, out int err);
        if (h.IsInvalid)
        {
            h.Dispose();
            d.Exclude = ExcludeReason.QueryFailed;
            d.ExcludeDetail = $"open error {err}";
            return;
        }
        try
        {
            var desc = Native.QueryDescriptor(h);
            d.Vendor = desc.Vendor;
            d.Product = desc.Product;
            d.Revision = desc.Revision;
            d.Serial = desc.Serial;
            d.Removable = desc.Removable;
            if (desc.BusType != d.BusTypeCode)
            {
                // WMI と IOCTL で接続方式が食い違うときは、対象外の方を採る
                if (!AllowedBus.Contains(desc.BusType)) d.BusTypeCode = desc.BusType;
            }
            d.Size = Native.GetLength(h);
            d.SectorSize = Native.GetSectorSize(h);
            d.IsHdd = Native.QuerySeekPenalty(h);
            int num = Native.GetDeviceNumber(h);
            if (num != d.Number)
            {
                d.Exclude = ExcludeReason.QueryFailed;
                d.ExcludeDetail = $"device number mismatch ({num})";
                return;
            }
        }
        catch (Win32Exception ex)
        {
            d.Exclude = ExcludeReason.QueryFailed;
            d.ExcludeDetail = ex.Message;
            return;
        }
        finally
        {
            h.Dispose();
        }

        ApplyAtaIdentity(d);
    }

    /// <summary>
    /// USB：ブリッジが返す型番・シリアルの代わりに、IDENTIFY で読んだドライブ本来の値を使う（容量が一致したときだけ）。
    /// SATA 直結：記述子の値をそのまま使い、HDD／SSD が判定できなかったときだけ回転数で決める。
    /// システム・ブートのディスクには送らない。
    /// </summary>
    static void ApplyAtaIdentity(DiskEntry d)
    {
        if (d.IsSystem || d.IsBoot || d.Exclude != ExcludeReason.None) return;
        bool usb = d.BusTypeCode == 7, sata = d.BusTypeCode is 3 or 11;
        if (!usb && !(sata && d.IsHdd is null)) return;

        var errors = new List<string>();
        var id = SmartReader.Identify(d.Number, sataDirect: sata, handle: null, errors);
        if (id is null) return;

        if (usb && id.Capacity == d.Size)
        {
            d.BridgeName = d.FriendlyName;
            d.BridgeVendor = d.Vendor;
            d.BridgeProduct = d.Product;
            d.BridgeSerial = d.Serial;
            d.FriendlyName = id.Model;
            d.Vendor = "";
            d.Product = id.Model;
            d.Serial = id.Serial;
            if (id.Firmware.Length > 0) d.Revision = id.Firmware;
            d.IdentitySource = IdentitySource.Ata;
        }
        if (id.IsHdd is bool hdd && (!usb || id.Capacity == d.Size))
        {
            d.IsHdd = hdd;
            d.RotationRate = id.RotationRate;
        }
    }

    /// <summary>Windows・システムフォルダ・ページファイル・アプリ本体・ログのあるディスク番号。判定に失敗したら例外（一覧を出さない）。</summary>
    static HashSet<int> CriticalDiskNumbers(IEnumerable<string> extraPaths)
    {
        var result = new HashSet<int>();
        var mustResolve = new List<string>
        {
            Environment.SystemDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        };

        using (var s = new ManagementObjectSearcher(@"\\.\root\cimv2", "SELECT Name FROM Win32_PageFileUsage"))
        {
            foreach (ManagementObject mo in s.Get())
            {
                using (mo)
                {
                    if (mo["Name"] is string name && name.Length > 0) mustResolve.Add(name);
                }
            }
        }

        foreach (var p in mustResolve)
        {
            var letter = DriveLetterOf(p);
            if (letter is null) continue;
            foreach (var n in Native.GetVolumeDiskNumbers($@"\\.\{letter}:")) result.Add(n); // 失敗は例外のまま上げる
        }

        foreach (var p in extraPaths)
        {
            var letter = DriveLetterOf(p);
            if (letter is null) continue; // UNC（ネットワーク）上なら物理ディスクではない
            try
            {
                foreach (var n in Native.GetVolumeDiskNumbers($@"\\.\{letter}:")) result.Add(n);
            }
            catch (Win32Exception)
            {
                // ログ用フォルダのドライブがまだ無い等。アプリ本体のドライブは BaseDir で必ず解決される
            }
        }
        return result;
    }

    static char? DriveLetterOf(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (root is { Length: >= 2 } && root[1] == ':' && char.IsLetter(root[0])) return char.ToUpperInvariant(root[0]);
        }
        catch { }
        return null;
    }

    static char? ToDriveLetter(object? v)
    {
        char c = v switch
        {
            char ch => ch,
            ushort u => (char)u,
            string str when str.Length > 0 => str[0],
            _ => '\0',
        };
        return char.IsLetter(c) ? char.ToUpperInvariant(c) : null;
    }
}
