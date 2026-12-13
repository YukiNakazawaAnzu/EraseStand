using System.Globalization;
using System.Resources;
using System.Windows.Markup;
using EraseStand.Core;

namespace EraseStand;

/// <summary>I18N-01/02: 文言はすべて Resources/Strings*.resx から引く。言語は resx を 1 つ足せば増やせる。</summary>
public static class Loc
{
    static readonly ResourceManager Rm = new("EraseStand.Resources.Strings", typeof(Loc).Assembly);

    public static CultureInfo Culture { get; private set; } = CultureInfo.CurrentUICulture;
    public static bool IsJapanese => Culture.TwoLetterISOLanguageName == "ja";

    public static void SetLanguage(string? lang)
    {
        Culture = lang switch
        {
            "ja" => new CultureInfo("ja-JP"),
            "en" => new CultureInfo("en-US"),
            _ => CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "ja" ? new CultureInfo("ja-JP") : new CultureInfo("en-US"),
        };
        CultureInfo.CurrentUICulture = Culture;
        CultureInfo.CurrentCulture = Culture;
        CultureInfo.DefaultThreadCurrentUICulture = Culture;
        CultureInfo.DefaultThreadCurrentCulture = Culture;
    }

    public static string T(string key) => Rm.GetString(key, Culture) ?? $"[{key}]";

    public static string F(string key, params object?[] args) => string.Format(Culture, T(key), args);

    /// <summary>I18N-03：画面の言語とは別に、証明書・SMART 画像の言語を選ぶとき用。</summary>
    public static string T(CultureInfo c, string key) => Rm.GetString(key, c) ?? $"[{key}]";

    public static string F(CultureInfo c, string key, params object?[] args) => string.Format(c, T(c, key), args);

    public static CultureInfo CultureOf(string lang) => lang == "ja" ? new CultureInfo("ja-JP") : new CultureInfo("en-US");
}

[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension() { }
    public LocExtension(string key) { Key = key; }

    [ConstructorArgument("key")]
    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.T(Key);
}

/// <summary>表示用の書式。</summary>
public static class Fmt
{
    public static string BusName(uint code) => code switch
    {
        1 => "SCSI", 2 => "ATAPI", 3 => "ATA", 4 => "IEEE 1394", 5 => "SSA", 6 => "Fibre Channel",
        7 => "USB", 8 => "RAID", 9 => "iSCSI", 10 => "SAS", 11 => "SATA", 12 => "SD", 13 => "MMC",
        14 => "Virtual", 15 => "File Backed Virtual", 16 => "Storage Spaces", 17 => "NVMe", 18 => "SCM", 19 => "UFS",
        _ => $"Unknown ({code})",
    };

    public static string Gb(long bytes) => (bytes / 1e9).ToString("N1", Loc.Culture) + " GB";

    public static string Capacity(long bytes) =>
        bytes >= 1_000_000_000_000
            ? $"{(bytes / 1e12).ToString("N2", Loc.Culture)} TB ({bytes.ToString("N0", Loc.Culture)} bytes)"
            : $"{(bytes / 1e9).ToString("N1", Loc.Culture)} GB ({bytes.ToString("N0", Loc.Culture)} bytes)";

    public static string Duration(TimeSpan? t) =>
        t is TimeSpan v ? $"{(int)v.TotalHours}:{v.Minutes:00}:{v.Seconds:00}" : "--:--:--";

    public static string Speed(double bytesPerSec) => (bytesPerSec / 1e6).ToString("N1", Loc.Culture) + " MB/s";

    public static string Media(bool? isHdd) => isHdd switch
    {
        true => Loc.T("Media_HDD"),
        false => Loc.T("Media_Flash"),
        null => Loc.T("Unknown"),
    };

    public static string Status(DiskEntry d)
    {
        if (d.Exclude != ExcludeReason.None)
        {
            var reason = Loc.T("Ex_" + d.Exclude);
            if (d.ExcludeDetail is { Length: > 0 } detail && d.Exclude is ExcludeReason.BusType or ExcludeReason.QueryFailed)
                reason += $" ({detail})";
            return Loc.F("Status_Excluded", reason);
        }
        if (d.Protected) return Loc.T("Status_Protected");
        var s = d.NasSignature ? Loc.T("Status_NasLocked") : Loc.T("Status_Selectable");
        if (AppSettings.DevGuardBuild && d.DevWriteAllowed) s += " / " + Loc.T("Status_DevAllowed");
        return s;
    }
}
