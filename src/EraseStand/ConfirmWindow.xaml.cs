using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EraseStand.Core;

namespace EraseStand;

/// <summary>
/// SAF-03/05/07: 選んだディスクをすべて並べ（番号・容量を大きく、型番・シリアル・ボリューム）、
/// 「消去」または「erase」の手入力（貼り付け不可）で確認する。NAS の署名があるディスクはチェックを追加で求める。
/// </summary>
public partial class ConfirmWindow : Window
{
    /// <summary>どの言語の画面でも受け付ける確認語（I18N-05：同じ厳しさ）。</summary>
    static readonly string[] Words = { "消去", "erase" };

    readonly IReadOnlyList<DiskEntry> _disks;
    readonly EraseOptions _o;
    readonly bool _anyNas;

    public ConfirmWindow(IReadOnlyList<DiskEntry> disks, EraseOptions o)
    {
        _disks = disks;
        _o = o;
        _anyNas = disks.Any(d => d.NasSignature);
        InitializeComponent();

        DiskList.ItemsSource = disks.Select(d => new ConfirmItem(
            $"PhysicalDrive{d.Number}",
            Fmt.Gb(d.Size),
            d.FriendlyName,
            $"{Fmt.BusName(d.BusTypeCode)} / {Fmt.Media(d.IsHdd)} / {Loc.T("Details_Serial")}: {d.Serial}",
            d.Volumes.Count == 0
                ? Loc.T("Details_NoVolumes")
                : string.Join("   ", d.Volumes.Select(v =>
                    $"{(v.DriveLetter is null ? "-" : v.DriveLetter + ":")} {v.Label} {v.FileSystem} " +
                    (v.TotalSize is long t && v.FreeSpace is long f ? Loc.F("Details_VolumeUsed", Fmt.Gb(t - f), Fmt.Gb(t)) : Fmt.Gb(v.PartitionSize)))),
            d.NasSignature ? Loc.T("Status_NasLocked") : "")).ToList();

        WarnText.Text = Loc.F("Confirm_WarningN", disks.Count);
        MethodText.Text = Loc.F("Confirm_Method",
            o.Pattern == PatternKind.Random ? Loc.T("Opt_PatternRandom") : Loc.T("Opt_PatternZero"),
            o.Verify switch { VerifyMode.Full => Loc.T("Opt_VerifyFull"), VerifyMode.Sample10 => Loc.T("Opt_VerifySample"), _ => Loc.T("Opt_VerifyNone") });

        DryBanner.Visibility = o.DryRun ? Visibility.Visible : Visibility.Collapsed;
        WarnBanner.Visibility = o.DryRun ? Visibility.Collapsed : Visibility.Visible;
        // SSD と判定できたディスクには SSD 向けの注意、種別が判定できないディスクには別の文を出す（HDD を SSD 扱いしない）
        bool anyFlash = disks.Any(d => d.IsHdd == false), anyUnknown = disks.Any(d => d.IsHdd is null);
        SsdWarnText.Text = anyFlash ? Loc.T("Confirm_SsdWarning") : Loc.T("Confirm_UnknownMediaWarning");
        SsdWarn.Visibility = anyFlash || anyUnknown ? Visibility.Visible : Visibility.Collapsed;
        NasCheck.Visibility = _anyNas ? Visibility.Visible : Visibility.Collapsed;
        NasText.Text = Loc.T("Confirm_NasCheck");

        BlockPaste(WordBox);
        Loaded += (_, _) => WordBox.Focus();
    }

    static void BlockPaste(TextBox box)
    {
        DataObject.AddPastingHandler(box, (_, e) => e.CancelCommand());
        box.CommandBindings.Add(new CommandBinding(ApplicationCommands.Paste, (_, _) => { }, (_, e) => { e.CanExecute = false; e.Handled = true; }));
        ContextMenuService.SetIsEnabled(box, false);
        box.PreviewDragOver += (_, e) => { e.Effects = DragDropEffects.None; e.Handled = true; };
        box.PreviewDrop += (_, e) => e.Handled = true;
    }

    bool WordOk => Words.Any(w => string.Equals(WordBox.Text.Trim(), w, StringComparison.OrdinalIgnoreCase));
    bool NasOk => !_anyNas || NasCheck.IsChecked == true;

    void Input_Changed(object sender, RoutedEventArgs e)
    {
        if (ExecuteBtn is not null) ExecuteBtn.IsEnabled = WordOk && NasOk;
    }

    void Execute_Click(object sender, RoutedEventArgs e)
    {
        var serials = string.Join(",", _disks.Select(d => d.Serial));
        if (!WordOk || !NasOk)
        {
            OpLog.Write($"confirm_failed serials={serials} wordOk={WordOk} nasOk={NasOk} dryRun={_o.DryRun}");
            MessageBox.Show(this, Loc.T("Confirm_Mismatch"), Loc.T("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Stop);
            return;
        }
        OpLog.Write($"confirm_ok disks={string.Join(",", _disks.Select(d => d.Number))} serials={serials} nasChecked={_anyNas} dryRun={_o.DryRun}");
        DialogResult = true;
    }
}

/// <summary>確認画面の 1 行（WPF のバインド用に公開型にする）。</summary>
public sealed record ConfirmItem(string Number, string Capacity, string Model, string Info, string Volumes, string Notes);
