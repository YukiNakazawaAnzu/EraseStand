using System.Diagnostics;
using System.Windows;
using System.Windows.Media.Imaging;
using EraseStand.Core;
using EraseStand.Reports;

namespace EraseStand;

/// <summary>
/// 消去証明書と SMART 画像の出力（8 章・7 章）。DateSealed への登録は、チェックを入れ、
/// 送る値を確認したときだけ行う（8.2 DS-01〜03）。
/// </summary>
public partial class CertificateWindow : Window
{
    readonly DiskEntry _disk;
    readonly EraseOptions _opt;
    readonly EraseOutcome _out;
    readonly string _recordId;
    readonly AppSettings _settings;
    readonly Func<bool> _saveSettings;
    readonly bool _ready;
    bool _busy;

    public CertificateWindow(DiskEntry disk, EraseOptions opt, EraseOutcome outcome, string recordId, AppSettings settings, Func<bool> saveSettings)
    {
        _disk = disk;
        _opt = opt;
        _out = outcome;
        _recordId = recordId;
        _settings = settings;
        _saveSettings = saveSettings;
        InitializeComponent();

        HeadText.Text = $"PhysicalDrive{disk.Number}  {Fmt.Gb(disk.Size)}  {disk.FriendlyName}\n{Loc.T("Result_" + outcome.Result)}";
        OperatorBox.Text = settings.OperatorName ?? "";
        (settings.Mask == MaskMode.KeepLast4 ? MaskLast4 : MaskAll).IsChecked = true;
        (Loc.IsJapanese ? LangJa : LangEn).IsChecked = true;

        // ドライランの記録は DateSealed に登録しない（消去していない記録を残さない）
        if (opt.DryRun)
        {
            DateSealedBox.IsEnabled = false;
            DateSealedNote.Text = Loc.T("Cert_DateSealedDry");
        }
        _ready = true;
        Loaded += (_, _) => UpdatePreview();
    }

    ReportInput Input() => new()
    {
        Disk = _disk,
        Options = _opt,
        Outcome = _out,
        RecordId = _recordId,
        OperatorName = OperatorBox.Text.Trim(),
        Mask = MaskLast4.IsChecked == true ? MaskMode.KeepLast4 : MaskMode.All,
        Culture = Loc.CultureOf(LangJa.IsChecked == true ? "ja" : "en"),
    };

    void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (_ready && IsLoaded) UpdatePreview();
    }

    void UpdatePreview()
    {
        try
        {
            var x = Input();
            var r = new ReportRender(x.Culture);
            var img = ShowSmart.IsChecked == true
                ? r.SmartImage(x, 1)
                : r.Certificate(x, PublicRecord.Sha256Hex(PublicRecord.Build(x)), null, full: false, scale: 1);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(img.Png);
            bmp.EndInit();
            bmp.Freeze();
            Preview.Source = bmp;
        }
        catch (Exception ex)
        {
            ResultBox.Text = Loc.F("Cert_PreviewFailed", ex.Message);
        }
    }

    async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        ExportBtn.IsEnabled = false;
        try
        {
            var x = Input();
            _settings.OperatorName = x.OperatorName;
            _settings.Mask = x.Mask;
            _saveSettings();

            var record = PublicRecord.Build(x);
            var sha = PublicRecord.Sha256Hex(record);
            DateSealedProof? proof = null;

            if (DateSealedBox.IsChecked == true && !_opt.DryRun)
            {
                // DS-03：送る値・送り先・IP の記録を示して同意を取る
                var ok = MessageBox.Show(this, Loc.F("DS_Confirm", sha, DateSealedClient.Endpoint), Loc.T("Cert_Title"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
                if (ok == MessageBoxResult.Yes)
                {
                    ResultBox.Text = Loc.T("DS_Sending");
                    try
                    {
                        proof = await DateSealedClient.RegisterAsync(sha, CancellationToken.None);
                        OpLog.Write($"datesealed_registered record={_recordId} sha256={sha} id={proof.Id}");
                    }
                    catch (Exception ex)
                    {
                        OpLog.Write($"datesealed_failed record={_recordId} {ex.GetType().Name}: {ex.Message}");
                        // DS-06：失敗しても画像出力だけで続けられる
                        if (MessageBox.Show(this, Loc.F("DS_Failed", ex.Message), Loc.T("Cert_Title"),
                                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes) != MessageBoxResult.Yes)
                        {
                            ResultBox.Text = "";
                            return;
                        }
                    }
                }
                else
                {
                    OpLog.Write($"datesealed_declined record={_recordId}");
                }
            }

            var files = ReportExport.Write(x, record, sha, proof);
            OpLog.Write($"report_exported record={_recordId} dir=\"{ReportExport.Folder(x)}\" files={files.Count} datesealed={(proof is null ? "no" : proof.Id)}");
            ResultBox.Text = Loc.F("Cert_Done", ReportExport.Folder(x)) + "\n" +
                             string.Join("\n", files.Select(Path.GetFileName)) +
                             (proof is null ? "" : "\n\n" + Loc.F("DS_Done", proof.Url));
            UpdatePreviewWith(x, sha, proof);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, Loc.F("Cert_ExportFailed", ex.Message), Loc.T("Cert_Title"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _busy = false;
            ExportBtn.IsEnabled = true;
        }
    }

    void UpdatePreviewWith(ReportInput x, string sha, DateSealedProof? proof)
    {
        if (ShowSmart.IsChecked == true) return;
        var img = new ReportRender(x.Culture).Certificate(x, sha, proof, full: false, scale: 1);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = new MemoryStream(img.Png);
        bmp.EndInit();
        bmp.Freeze();
        Preview.Source = bmp;
    }

    void Open_Click(object sender, RoutedEventArgs e)
    {
        var dir = ReportExport.Folder(Input());
        if (!Directory.Exists(dir)) dir = AppPaths.OutputDir;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }
}
