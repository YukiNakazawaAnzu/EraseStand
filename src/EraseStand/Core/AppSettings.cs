using System.Reflection;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EraseStand.Core;

public enum MaskMode { All, KeepLast4 }

public sealed class ProtectedDisk
{
    public string Serial { get; set; } = "";
    public string Model { get; set; } = "";
    public DateTimeOffset AddedAt { get; set; }
}

/// <summary>PRT-02: 設定は exe と同じフォルダの settings.json だけに保存する（レジストリ・AppData は使わない）。</summary>
public sealed class AppSettings
{
    public string? Language { get; set; }
    public string? LogDirectory { get; set; }
    public List<ProtectedDisk> ProtectedDisks { get; set; } = new();

    /// <summary>証明書の「実施者」（名前または屋号）。空なら証明書には「未記入」と出す。</summary>
    public string? OperatorName { get; set; }

    /// <summary>公開用の証明書・SMART 画像での識別番号の伏せ方（SMT-06）。既定は全部伏せる。</summary>
    public MaskMode Mask { get; set; } = MaskMode.All;

#if DEV_GUARD
    /// <summary>
    /// 開発用ガード（4.1 章）。ここにシリアル番号があるディスクにだけ書き込みを許す。
    /// 空なら書き込みは一切できず、ドライランだけになる。DEV_GUARD を定義したビルドだけにある。
    /// </summary>
    public List<string> DevWriteAllowSerials { get; set; } = new();
#endif

    /// <summary>開発用ガードが入ったビルドか。</summary>
    public static bool DevGuardBuild =>
#if DEV_GUARD
        true;
#else
        false;
#endif

    static readonly JsonSerializerOptions JsonOpt = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Normalize(string? serial) => (serial ?? "").Trim().ToUpperInvariant();

    public bool IsProtected(string serial)
    {
        var s = Normalize(serial);
        return s.Length > 0 && ProtectedDisks.Any(p => Normalize(p.Serial) == s);
    }

    /// <summary>
    /// 開発用ガードの判定。DEV_GUARD のビルドでは許可リストにあるシリアルだけ true。
    /// 公開版では常に true（除外・保護登録・ドライラン既定・手入力の確認・直前の照合で守る）。
    /// </summary>
    public bool IsDevWriteAllowed(string serial)
    {
#if DEV_GUARD
        var s = Normalize(serial);
        return s.Length > 0 && DevWriteAllowSerials.Any(a => Normalize(a) == s);
#else
        return true;
#endif
    }

#if DEV_GUARD
    public int DevWriteAllowCount => DevWriteAllowSerials.Count;
#else
    public int DevWriteAllowCount => 0;
#endif

    /// <summary>settings.json が壊れている場合は例外にする（保護リストを黙って失わないため）。</summary>
    public static AppSettings Load()
    {
        var path = AppPaths.SettingsFile;
        if (!File.Exists(path)) return new AppSettings();
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<AppSettings>(json, JsonOpt) ?? throw new InvalidDataException("settings.json is empty.");
    }

    public void Save()
    {
        var path = AppPaths.SettingsFile;
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOpt));
        File.Move(tmp, path, overwrite: true);
    }
}

public static class AppPaths
{
    public static string BaseDir => AppContext.BaseDirectory;
    public static string SettingsFile => Path.Combine(BaseDir, "settings.json");
    /// <summary>PRT-02: 証明書・SMART 画像の出力先は exe と同じフォルダの output\。</summary>
    public static string OutputDir => Path.Combine(BaseDir, "output");

    public static string LogDir(AppSettings s) =>
        string.IsNullOrWhiteSpace(s.LogDirectory) ? Path.Combine(BaseDir, "logs") : s.LogDirectory!;

    /// <summary>アプリ本体とログのあるディスクは消去対象から外す。</summary>
    public static IEnumerable<string> CriticalPaths(AppSettings s) => new[] { BaseDir, LogDir(s) };

    /// <summary>PRT-05: exe のフォルダに書き込めるか。</summary>
    public static bool BaseDirWritable(out string error)
    {
        try
        {
            var p = Path.Combine(BaseDir, $".write_test_{Guid.NewGuid():N}");
            File.WriteAllText(p, "");
            File.Delete(p);
            error = "";
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool IsAdministrator()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

public static class AppInfo
{
    public static string Version =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0]
        ?? "0.0.0";

    public const string Name = "EraseStand";
    public const string Author = "Yuki Nakazawa";
    /// <summary>配布ページ（nkzw.jp の紹介記事）。証明書の URL と QR に使う。スラッグは記事の公開時に合わせる。</summary>
    public const string DistributionUrl = "https://nkzw.jp/erasestand/";
    public const string SourceUrl = "https://github.com/YukiNakazawaAnzu/EraseStand";
}

/// <summary>LOG-04: 操作の記録（確認入力の失敗、保護登録の変更など）を logs\operations.log に追記する。</summary>
public static class OpLog
{
    public static string? Dir { get; set; }
    static readonly object Gate = new();

    public static void Write(string message)
    {
        if (Dir is null) return;
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Dir);
                File.AppendAllText(Path.Combine(Dir, "operations.log"),
                    $"{DateTimeOffset.Now:yyyy-MM-ddTHH:mm:ss.fffzzz} {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // 操作ログの失敗で本処理は止めない
        }
    }
}
