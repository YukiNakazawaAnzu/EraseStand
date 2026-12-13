using EraseStand.Core;

namespace EraseStand.Reports;

/// <summary>
/// 証明書・SMART 画像・公開用の記録を output\{証明書番号}\ に書き出す（PRT-02）。
/// 公開用：PNG（1080px と 2 倍）・PDF・記録 JSON。控え用：PDF（全桁、ローカル保存のみ）。
/// </summary>
public static class ReportExport
{
    public static string Folder(ReportInput x) => Path.Combine(AppPaths.OutputDir, x.CertificateNo);

    public static string BaseName(ReportInput x)
    {
        var model = new string((x.Model.Length > 0 ? x.Model : "disk").Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        return $"{x.Outcome.StartedAt:yyyyMMdd_HHmmss}_{model}_{x.RecordId}";
    }

    public static List<string> Write(ReportInput x, byte[] record, string recordSha, DateSealedProof? proof)
    {
        var dir = Folder(x);
        Directory.CreateDirectory(dir);
        var name = BaseName(x);
        var lang = x.Culture.TwoLetterISOLanguageName == "ja" ? "ja" : "en";
        var files = new List<string>();
        string P(string suffix) { var p = Path.Combine(dir, name + suffix); files.Add(p); return p; }

        File.WriteAllBytes(P("_record_public.json"), record);
        File.WriteAllText(P("_record_public.sha256.txt"), $"{recordSha}  {name}_record_public.json\n");

        var r1 = new ReportRender(x.Culture);
        File.WriteAllBytes(P($"_certificate_{lang}.png"), r1.Certificate(x, recordSha, proof, full: false, scale: 1).Png);
        var c2 = r1.Certificate(x, recordSha, proof, full: false, scale: 2);
        File.WriteAllBytes(P($"_certificate_{lang}@2x.png"), c2.Png);
        PdfImage.Write(P($"_certificate_{lang}.pdf"), c2.Rgb, c2.Width, c2.Height, c2.Links, $"{AppInfo.Name} {x.CertificateNo}");

        var priv = r1.Certificate(x, recordSha, proof, full: true, scale: 2);
        PdfImage.Write(P($"_certificate_private_{lang}.pdf"), priv.Rgb, priv.Width, priv.Height, priv.Links, $"{AppInfo.Name} {x.CertificateNo} (private)");

        File.WriteAllBytes(P($"_smart_{lang}.png"), r1.SmartImage(x, 1).Png);
        File.WriteAllBytes(P($"_smart_{lang}@2x.png"), r1.SmartImage(x, 2).Png);

        if (proof is not null)
            File.WriteAllText(P("_datesealed.txt"), $"id: {proof.Id}\nurl: {proof.Url}\ntsa_time: {proof.TsaTime}\nsha256: {recordSha}\n");
        return files;
    }
}
