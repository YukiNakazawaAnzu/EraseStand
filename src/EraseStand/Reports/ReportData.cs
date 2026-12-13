using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EraseStand.Core;

namespace EraseStand.Reports;

/// <summary>DateSealed に登録した結果（8.2 DS-04）。</summary>
public sealed record DateSealedProof(string Id, string Url, string? TsaTime);

/// <summary>証明書・SMART 画像を作るのに必要なもの一式。</summary>
public sealed class ReportInput
{
    public required DiskEntry Disk { get; init; }
    public required EraseOptions Options { get; init; }
    public required EraseOutcome Outcome { get; init; }
    public required string RecordId { get; init; }
    public string? OperatorName { get; init; }
    public MaskMode Mask { get; init; } = MaskMode.All;
    public required CultureInfo Culture { get; init; }

    public string CertificateNo => $"ES-{Outcome.StartedAt:yyyyMMdd}-{RecordId}";

    /// <summary>識別番号（シリアル・WWN）の見せ方。full=true は控え用（全桁）。</summary>
    /// <param name="invariant">true：公開用記録（JSON）用。言語によらず同じ値にする（指紋を言語で変えない）</param>
    public string MaskId(string? value, bool full, bool invariant = false)
    {
        var v = (value ?? "").Trim();
        if (v.Length == 0) return "";
        if (full) return v;
        if (Mask == MaskMode.KeepLast4 && v.Length > 4) return new string('*', v.Length - 4) + v[^4..];
        return invariant ? "hidden" : Loc.T(Culture, "Rep_Hidden");
    }

    public string MediaType(bool forLog = false)
    {
        bool? hdd = Outcome.SmartBefore?.IsHdd ?? Disk.IsHdd;
        if (forLog) return hdd switch { true => "HDD", false => "SSD/Flash", null => "Unknown" };
        return hdd switch { true => Loc.T(Culture, "Media_HDD"), false => Loc.T(Culture, "Media_Flash"), null => Loc.T(Culture, "Unknown") };
    }

    public string Vendor => Disk.Vendor.Length > 0 ? Disk.Vendor : "";
    public string Model => Outcome.SmartBefore is { Available: true, Model.Length: > 0 } s ? s.Model : Disk.ExpectedModel;
    public string Firmware => Outcome.SmartBefore is { Available: true, Firmware.Length: > 0 } s ? s.Firmware : Disk.Revision;
    public string Serial => Outcome.SmartBefore is { Available: true, Serial.Length: > 0 } s ? s.Serial : Disk.Serial;
    public string Wwn => Outcome.SmartBefore?.Wwn ?? "";
}

/// <summary>
/// 公開用の記録（決まった形の JSON）。証明書に載る値と同じものを、決まった順番・空白なし・UTF-8 で書き、
/// その SHA-256 を「記録の指紋」として証明書に載せ、DateSealed に登録する（8.2 DS-02/04/07）。
/// </summary>
public static class PublicRecord
{
    public static byte[] Build(ReportInput x)
    {
        var o = x.Outcome;
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("format", "EraseStand-public-record-1");
            w.WriteString("certificateNo", x.CertificateNo);
            w.WriteString("tool", $"{AppInfo.Name} {AppInfo.Version}");
            w.WriteString("operator", (x.OperatorName ?? "").Trim());
            w.WriteString("startedAt", Iso(o.StartedAt));
            w.WriteString("endedAt", Iso(o.EndedAt));
            w.WriteBoolean("dryRun", x.Options.DryRun);

            w.WriteStartObject("media");
            w.WriteString("vendor", x.Vendor);
            w.WriteString("model", x.Model);
            w.WriteString("firmware", x.Firmware);
            w.WriteNumber("capacityBytes", x.Disk.Size);
            w.WriteString("type", x.MediaType(forLog: true));
            w.WriteString("bus", Fmt.BusName(x.Disk.BusTypeCode));
            w.WriteString("serial", x.MaskId(x.Serial, full: false, invariant: true));
            w.WriteString("wwn", x.MaskId(x.Wwn, full: false, invariant: true));
            w.WriteEndObject();

            w.WriteStartObject("method");
            w.WriteString("reference", "NIST SP 800-88 Rev.2");
            w.WriteString("technique", x.Options.DryRun ? "none (dry run)" : "Clear: single overwrite pass");
            w.WriteString("pattern", x.Options.Pattern == PatternKind.Random ? "random" : "0x00");
            w.WriteString("seed", x.Options.Pattern == PatternKind.Random ? x.Options.Seed.ToString("X16") : "");
            w.WriteString("verification", x.Options.DryRun ? "read test (dry run)" : x.Options.Verify switch { VerifyMode.Full => "full read-back", VerifyMode.Sample10 => "sampled (about 10%)", _ => "none" });
            w.WriteString("hpaDco", "not checked");
            w.WriteEndObject();

            w.WriteStartObject("result");
            w.WriteString("status", o.Result.ToString());
            w.WriteNumber("bytesWritten", o.BytesWritten);
            w.WriteNumber("bytesVerified", o.BytesVerified);
            w.WriteNumber("writeErrorSectors", o.WriteErrorSectors);
            w.WriteNumber("readErrorSectors", o.ReadErrorSectors);
            w.WriteNumber("mismatchSectors", o.MismatchSectors);
            w.WriteEndObject();

            w.WriteStartObject("smart");
            Smart(w, "before", o.SmartBefore);
            Smart(w, "after", o.SmartAfter);
            w.WriteEndObject();

            w.WriteString("logSha256", o.LogSha256);
            w.WriteEndObject();
        }
        return ms.ToArray();
    }

    static void Smart(Utf8JsonWriter w, string name, SmartReport? r)
    {
        w.WriteStartObject(name);
        w.WriteBoolean("available", r?.Available == true);
        if (r is { Available: true })
        {
            w.WriteString("health", r.Health.ToString());
            Num(w, "powerOnHours", r.PowerOnHours);
            Num(w, "powerCycles", r.PowerCycles);
            Num(w, "temperatureC", r.TemperatureC);
            if (r.Kind == SmartKind.Ata)
            {
                Num(w, "reallocated", r.Reallocated);
                Num(w, "pending", r.Pending);
                Num(w, "uncorrectable", r.Uncorrectable);
                Num(w, "crcErrors", r.CrcErrors);
            }
            else
            {
                Num(w, "percentageUsed", r.PercentageUsed);
                Num(w, "availableSpare", r.AvailableSpare);
                Num(w, "mediaErrors", r.MediaErrors is ulong m ? (long)Math.Min(m, long.MaxValue) : null);
            }
        }
        w.WriteEndObject();
    }

    static void Num(Utf8JsonWriter w, string name, long? v)
    {
        if (v is long n) w.WriteNumber(name, n);
        else w.WriteNull(name);
    }

    static string Iso(DateTimeOffset t) => t.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);

    public static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}

/// <summary>証明書・SMART 画像で使う書式（I18N-04：言語に合わせる）。</summary>
public static class RFmt
{
    public static string Date(CultureInfo c, DateTimeOffset t) =>
        c.TwoLetterISOLanguageName == "ja"
            ? t.ToString("yyyy年M月d日 H:mm:ss", c) + $"（UTC{t:zzz}）"
            : t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + $" (UTC{t:zzz})";

    public static string Capacity(CultureInfo c, long bytes)
    {
        bool ja = c.TwoLetterISOLanguageName == "ja";
        string main = bytes >= 1_000_000_000_000 ? $"{(bytes / 1e12).ToString("N2", c)} TB" : $"{(bytes / 1e9).ToString("N1", c)} GB";
        return ja ? $"{main}（{bytes.ToString("N0", c)} バイト）" : $"{main} ({bytes.ToString("N0", c)} bytes)";
    }

    public static string Duration(TimeSpan t) => $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";

    public static string N(CultureInfo c, long? v) => v is long n ? n.ToString("N0", c) : "—";
    public static string N(CultureInfo c, ulong? v) => v is ulong n ? n.ToString("N0", c) : "—";
    public static string N(CultureInfo c, int? v) => v is int n ? n.ToString("N0", c) : "—";
}
