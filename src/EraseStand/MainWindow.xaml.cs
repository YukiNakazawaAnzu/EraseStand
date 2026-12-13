using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Media;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EraseStand.Core;

namespace EraseStand;

public abstract class Notifier : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class DiskRow : Notifier
{
    bool _checked, _running;

    public DiskRow(DiskEntry e, bool running) { Entry = e; _running = running; }
    public DiskEntry Entry { get; }
    public int Number => Entry.Number;
    public string Model => Entry.FriendlyName;
    public string Capacity => Fmt.Gb(Entry.Size);
    public string Bus => Fmt.BusName(Entry.BusTypeCode);
    public string Media => Fmt.Media(Entry.IsHdd);
    public string SystemDisk => Entry.IsSystem || Entry.IsBoot ? Loc.T("Yes") : Loc.T("No");
    public string Status => _running ? Loc.T("Status_Running") : Fmt.Status(Entry);
    public bool Selectable => Entry.CanErase && !_running;
    public bool CanCheck => Selectable;

    public bool IsChecked
    {
        get => _checked;
        set { if (_checked != value) { _checked = value && CanCheck; Raise(); } }
    }

    public bool Running
    {
        get => _running;
        set
        {
            if (_running == value) return;
            _running = value;
            if (value) _checked = false;
            Raise(); Raise(nameof(Status)); Raise(nameof(Selectable)); Raise(nameof(CanCheck)); Raise(nameof(IsChecked));
        }
    }
}

/// <summary>ディスク 1 台ぶんの実行（お立ち台の 1 スロット）。</summary>
public sealed class JobVm : Notifier
{
    static readonly Brush RunningBg = Frozen("#FAFAFA");
    static readonly Brush PassBg = Frozen("#E3F4E6");
    static readonly Brush BadBg = Frozen("#FDE7E7");
    static readonly Brush CancelBg = Frozen("#ECECEC");

    static Brush Frozen(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    public JobVm(DiskEntry d, EraseOptions o, EraseLog log)
    {
        Disk = d;
        Options = o;
        Log = log;
        // ドライランの印は先頭に置く（長い型番で末尾が切れても見えるように）
        Title = (o.DryRun ? Loc.T("Job_DryTag") + " " : "") + $"PhysicalDrive{d.Number}  {Fmt.Gb(d.Size)}  {d.FriendlyName}";
        _phase = Loc.T("Phase_Preparing");
    }

    public DiskEntry Disk { get; }
    public EraseOptions Options { get; }
    public EraseLog Log { get; }
    public CancellationTokenSource Cts { get; } = new();
    public string Title { get; }

    string _phase, _stats = "", _logPath = "";
    double _percent;
    bool _running = true;
    Brush _bg = RunningBg;

    public string Phase { get => _phase; set { _phase = value; Raise(); } }
    public string Stats { get => _stats; set { _stats = value; Raise(); } }
    public double Percent { get => _percent; set { _percent = value; Raise(); } }
    public Brush Background { get => _bg; private set { _bg = value; Raise(); } }
    public bool IsRunning { get => _running; private set { _running = value; Raise(); } }
    public bool HasLog => _logPath.Length > 0;
    public string LogPath => _logPath;
    public EraseOutcome? Outcome { get; private set; }
    /// <summary>証明書・SMART 画像を出せるか（消去が最後まで進んだ記録だけ）。</summary>
    public bool CanReport => Outcome is { Result: EraseResult.Passed or EraseResult.WrittenUnverified or EraseResult.Incomplete or EraseResult.DryRunCompleted, LogSha256.Length: > 0 };

    public void Complete(EraseOutcome o)
    {
        IsRunning = false;
        Outcome = o;
        _logPath = o.LogTextPath ?? Log.TextPath;
        Raise(nameof(HasLog));
        Raise(nameof(CanReport));
        Phase = Loc.T("Result_" + o.Result) + (o.Result == EraseResult.Failed && o.Detail is { Length: > 0 } det ? $"  ({o.FailCode}: {det.Split('\n')[0].Trim()})" : "")
              + (o.Result is EraseResult.Passed or EraseResult.WrittenUnverified ? "  " + Loc.T("Job_RemoveHint") : "");
        Stats = Loc.F("Result_Counts", o.WriteErrorSectors, o.ReadErrorSectors, o.MismatchSectors) + "   " + Loc.F("Result_Elapsed", Fmt.Duration(o.Elapsed));
        if (o.Result is EraseResult.Passed or EraseResult.WrittenUnverified or EraseResult.DryRunCompleted) Percent = 100;
        Background = o.Result switch
        {
            EraseResult.Passed or EraseResult.WrittenUnverified or EraseResult.DryRunCompleted => PassBg,
            EraseResult.Cancelled => CancelBg,
            _ => BadBg,
        };
    }
}

public partial class MainWindow : Window
{
    readonly AppSettings _settings;
    readonly bool _ready;
    readonly ObservableCollection<JobVm> _jobs = new();
    List<DiskRow> _rows = new();

    public MainWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        LangBox.SelectedIndex = Loc.IsJapanese ? 0 : 1;
        JobList.ItemsSource = _jobs;
        _ready = true;
        Loaded += (_, _) => { RefreshDisks(); UpdateControls(); };
    }

    DiskEntry? Highlighted => (DiskGrid.SelectedItem as DiskRow)?.Entry;
    int RunningCount => _jobs.Count(j => j.IsRunning);
    bool IsRunningSerial(string serial)
    {
        var key = AppSettings.Normalize(serial);
        return key.Length > 0 && _jobs.Any(j => j.IsRunning && AppSettings.Normalize(j.Disk.Serial) == key);
    }

    List<DiskEntry> Enumerate() => DiskEnumerator.Enumerate(_settings, AppPaths.CriticalPaths(_settings));

    void RefreshDisks()
    {
        var keepChecked = _rows.Where(r => r.IsChecked).Select(r => AppSettings.Normalize(r.Entry.Serial)).ToHashSet();
        List<DiskEntry> disks;
        try
        {
            disks = Enumerate();
        }
        catch (Exception ex)
        {
            disks = new List<DiskEntry>();
            OpLog.Write($"enumerate_failed {ex.GetType().Name}: {ex.Message}");
            MessageBox.Show(this, Loc.F("Err_Enumerate", ex.Message), Loc.T("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        _rows = disks.Select(d => new DiskRow(d, IsRunningSerial(d.Serial))).ToList();
        foreach (var r in _rows)
            if (keepChecked.Contains(AppSettings.Normalize(r.Entry.Serial))) r.IsChecked = true;
        DiskGrid.ItemsSource = _rows;
        DetailsBox.Text = Loc.T("Details_None");
        GuardText.Text = AppSettings.DevGuardBuild
            ? Loc.F("DevGuard_Status", _settings.DevWriteAllowCount, AppPaths.SettingsFile)
            : Loc.F("Footer_Release", AppInfo.Version, AppInfo.DistributionUrl);
    }

    void DiskGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowDetails();

    void ShowDetails()
    {
        var d = Highlighted;
        if (d is null)
        {
            DetailsBox.Text = Loc.T("Details_None");
            return;
        }
        var sb = new StringBuilder();
        sb.AppendLine($"PhysicalDrive{d.Number}  {d.FriendlyName}");
        sb.AppendLine($"{Loc.T("Details_Product")}: {d.Product}   {Loc.T("Details_Vendor")}: {d.Vendor}   {Loc.T("Details_Revision")}: {d.Revision}");
        sb.AppendLine($"{Loc.T("Details_Serial")}: {(d.Serial.Length > 0 ? d.Serial : Loc.T("Unknown"))}");
        if (d.IdentitySource == IdentitySource.Ata)
            sb.AppendLine(Loc.F("Details_Bridge", d.BridgeName, d.BridgeSerial.Length > 0 ? d.BridgeSerial : Loc.T("Unknown")));
        if (d.RotationRate is int rpm) sb.AppendLine(Loc.F("Details_Rotation", rpm == 0 ? Loc.T("Details_NonRotating") : $"{rpm} rpm"));
        sb.AppendLine($"{Loc.T("Details_Capacity")}: {Fmt.Capacity(d.Size)}   {Loc.T("Details_Sector")}: {d.SectorSize} B");
        sb.AppendLine($"{Loc.T("Col_Bus")}: {Fmt.BusName(d.BusTypeCode)}   {Loc.T("Col_Media")}: {Fmt.Media(d.IsHdd)}   {Loc.T("Details_Offline")}: {(d.IsOffline ? Loc.T("Yes") : Loc.T("No"))}");
        sb.AppendLine($"{Loc.T("Col_Status")}: {(DiskGrid.SelectedItem as DiskRow)?.Status}");
        if (d.NasSignature) sb.AppendLine(Loc.T("Details_NasNote"));
        sb.AppendLine();
        sb.AppendLine(Loc.T("Details_Volumes"));
        if (d.Volumes.Count == 0) sb.AppendLine("  " + Loc.T("Details_NoVolumes"));
        foreach (var v in d.Volumes)
        {
            var letter = v.DriveLetter is null ? "-" : v.DriveLetter + ":";
            var used = v.TotalSize is long t && v.FreeSpace is long f
                ? Loc.F("Details_VolumeUsed", Fmt.Gb(t - f), Fmt.Gb(t))
                : Fmt.Gb(v.PartitionSize);
            sb.AppendLine($"  {letter}  {v.Label ?? ""}  {v.FileSystem ?? ""}  {used}  {v.PartitionType}");
        }
        DetailsBox.Text = sb.ToString();
    }

    void Refresh_Click(object sender, RoutedEventArgs e) => RefreshDisks();

    void LangBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || RunningCount > 0) return;
        var lang = (LangBox.SelectedItem as ComboBoxItem)?.Tag as string;
        if (lang is null || lang == Loc.Culture.TwoLetterISOLanguageName) return;
        _settings.Language = lang;
        TrySaveSettings();
        Loc.SetLanguage(lang);
        var w = new MainWindow(_settings);
        Application.Current.MainWindow = w;
        w.Show();
        Close();
    }

    bool TrySaveSettings()
    {
        try
        {
            _settings.Save();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, Loc.F("Err_SaveSettings", ex.Message), Loc.T("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    void Protect_Click(object sender, RoutedEventArgs e)
    {
        var d = Highlighted;
        if (d is null) { Info(Loc.T("Msg_SelectDisk")); return; }
        if (IsRunningSerial(d.Serial)) { Info(Loc.T("Msg_AlreadyRunning")); return; }
        if (d.Serial.Length == 0) { Info(Loc.T("Msg_NoSerialProtect")); return; }
        if (d.Protected) { Info(Loc.T("Msg_AlreadyProtected")); return; }
        if (MessageBox.Show(this, Loc.F("Protect_Confirm", d.FriendlyName, d.Serial), Loc.T("AppTitle"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _settings.ProtectedDisks.Add(new ProtectedDisk { Serial = d.Serial, Model = d.FriendlyName, AddedAt = DateTimeOffset.Now });
        if (TrySaveSettings()) OpLog.Write($"protect_add disk={d.Number} model=\"{d.FriendlyName}\" serial={d.Serial}");
        RefreshDisks();
    }

    void Unprotect_Click(object sender, RoutedEventArgs e)
    {
        var d = Highlighted;
        if (d is null) { Info(Loc.T("Msg_SelectDisk")); return; }
        if (!d.Protected) { Info(Loc.T("Msg_NotProtected")); return; }
        if (MessageBox.Show(this, Loc.F("Unprotect_Confirm", d.FriendlyName, d.Serial), Loc.T("AppTitle"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        // 0.9.0 までにブリッジのシリアルで登録した保護も外す
        var keys = new[] { d.Serial, d.BridgeSerial }.Select(AppSettings.Normalize).Where(k => k.Length > 0).ToHashSet();
        _settings.ProtectedDisks.RemoveAll(p => keys.Contains(AppSettings.Normalize(p.Serial)));
        if (TrySaveSettings()) OpLog.Write($"protect_remove disk={d.Number} model=\"{d.FriendlyName}\" serial={d.Serial} bridgeSerial={d.BridgeSerial}");
        RefreshDisks();
    }

    void Erase_Click(object sender, RoutedEventArgs e)
    {
        var picked = _rows.Where(r => r.IsChecked).Select(r => r.Entry).ToList();
        if (picked.Count == 0) { Info(Loc.T("Msg_SelectDisks")); return; }

        foreach (var d in picked)
        {
            var label = $"PhysicalDrive{d.Number} {d.FriendlyName}";
            if (IsRunningSerial(d.Serial)) { Info(Loc.T("Msg_AlreadyRunning") + "\n\n" + label); return; }
            if (d.Exclude != ExcludeReason.None) { Info(Loc.F("Msg_Excluded", $"{label}: {Fmt.Status(d)}")); return; }
            if (d.Protected) { Info(Loc.T("Msg_Protected") + "\n\n" + label); return; }
        }
        if (RunningCount + picked.Count > EraseEngine.MaxConcurrent)
        {
            Info(Loc.F("Msg_TooMany", EraseEngine.MaxConcurrent, RunningCount, picked.Count));
            return;
        }

        var dry = DryRunBox.IsChecked != false;
        if (!dry)
        {
            var refused = picked.Where(d => !d.DevWriteAllowed).ToList();
            if (refused.Count > 0)
            {
                OpLog.Write($"dev_guard_refused serials={string.Join(",", refused.Select(d => d.Serial))}");
                MessageBox.Show(this, Loc.F("DevGuard_Refused", string.Join("\n", refused.Select(d => $"PhysicalDrive{d.Number} {d.FriendlyName}"))),
                    Loc.T("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Stop);
                return;
            }
        }

        var pattern = PatZero.IsChecked == true ? PatternKind.Zero : PatternKind.Random;
        var verify = VerFull.IsChecked == true ? VerifyMode.Full : VerSample.IsChecked == true ? VerifyMode.Sample10 : VerifyMode.None;
        var preview = new EraseOptions { Pattern = pattern, Verify = verify, DryRun = dry };

        var dlg = new ConfirmWindow(picked, preview) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        // 終わったスロットを片付けてから始める
        foreach (var done in _jobs.Where(j => !j.IsRunning).ToList()) _jobs.Remove(done);

        foreach (var d in picked)
        {
            // ディスクごとに別のシード（同じ乱数列を複数台に書かない）
            var opt = new EraseOptions { Pattern = pattern, Verify = verify, DryRun = dry, Seed = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)) };
            StartErase(d, opt);
        }
        foreach (var r in _rows) r.Running = IsRunningSerial(r.Entry.Serial);
        ShowDetails();
        UpdateControls();
    }

    void StartErase(DiskEntry d, EraseOptions opt)
    {
        EraseLog log;
        try
        {
            log = new EraseLog(AppPaths.LogDir(_settings), d, opt.DryRun);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, Loc.F("Err_Log", ex.Message) + $"\n\nPhysicalDrive{d.Number} {d.FriendlyName}", Loc.T("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        OpLog.Write($"erase_start disk={d.Number} serial={d.Serial} dryRun={opt.DryRun} pattern={opt.Pattern} verify={opt.Verify} record={log.RecordId}");
        var job = new JobVm(d, opt, log);
        _jobs.Add(job);

        var ct = job.Cts.Token;
        var thread = new Thread(() =>
        {
            EraseOutcome outcome;
            try
            {
                var engine = new EraseEngine(d, opt, log, p => Dispatcher.BeginInvoke(() => ShowProgress(job, p)), ct);
                outcome = engine.Run(Enumerate, _settings.IsDevWriteAllowed);
            }
            catch (Exception ex)
            {
                outcome = new EraseOutcome { Result = EraseResult.Failed, FailCode = "exception", Detail = ex.Message, LogTextPath = log.TextPath };
                log.Dispose();
            }
            Dispatcher.BeginInvoke(() => Finished(job, outcome));
        })
        {
            IsBackground = false,
            Name = $"EraseWorker-{d.Number}",
        };
        thread.Start();
    }

    static void ShowProgress(JobVm job, EraseProgress p)
    {
        if (!job.IsRunning) return;
        job.Phase = Loc.T("Phase_" + p.Phase);
        double pct = p.OverallTotal > 0 ? p.OverallDone * 100.0 / p.OverallTotal : 0;
        job.Percent = pct;
        job.Stats = Loc.F("Prog_Stats",
            pct.ToString("F1", Loc.Culture),
            Fmt.Speed(p.BytesPerSecond),
            Fmt.Duration(p.Elapsed),
            Fmt.Duration(p.Remaining),
            p.WriteErrors, p.ReadErrors, p.Mismatches);
    }

    void Finished(JobVm job, EraseOutcome o)
    {
        job.Complete(o);
        job.Cts.Dispose();
        var d = job.Disk;
        OpLog.Write($"erase_end disk={d.Number} serial={d.Serial} result={o.Result} code={o.FailCode} log=\"{o.LogTextPath}\"");
        if (o.Result is EraseResult.Passed or EraseResult.WrittenUnverified or EraseResult.DryRunCompleted) SystemSounds.Asterisk.Play();
        else SystemSounds.Hand.Play();
        RefreshDisks();
        UpdateControls();
    }

    void UpdateControls()
    {
        int running = RunningCount;
        LangBox.IsEnabled = running == 0;
        EraseBtn.IsEnabled = running < EraseEngine.MaxConcurrent;
        SlotText.Text = Loc.F("Jobs_Slots", running, EraseEngine.MaxConcurrent);
        JobsEmpty.Visibility = _jobs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void JobCancel_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not JobVm job || !job.IsRunning) return;
        if (MessageBox.Show(this, Loc.F("Msg_ConfirmCancel", job.Title), Loc.T("AppTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        if (!job.IsRunning) return;
        OpLog.Write($"erase_cancel_requested disk={job.Disk.Number} serial={job.Disk.Serial}");
        job.Cts.Cancel();
    }

    void JobLog_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not JobVm { HasLog: true } job || !File.Exists(job.LogPath)) return;
        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{job.LogPath}\"") { UseShellExecute = true });
    }

    void JobReport_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not JobVm { CanReport: true } job) return;
        var w = new CertificateWindow(job.Disk, job.Options, job.Outcome!, job.Log.RecordId, _settings, TrySaveSettings) { Owner = this };
        w.ShowDialog();
    }

    /// <summary>USB-01：選んだディスクの SMART を実際に読んでみて、取れるかどうかと要約を詳細欄に出す（読み取りコマンドだけ）。</summary>
    async void Smart_Click(object sender, RoutedEventArgs e)
    {
        var d = Highlighted;
        if (d is null) { Info(Loc.T("Msg_SelectDisk")); return; }
        if (!d.CanErase) { Info(Loc.T("Msg_SmartNotAllowed")); return; }
        if (IsRunningSerial(d.Serial)) { Info(Loc.T("Msg_AlreadyRunning")); return; }
        SmartBtn.IsEnabled = false;
        try
        {
            var r = await Task.Run(() => SmartReader.Read(d));
            OpLog.Write($"smart_query disk={d.Number} serial={d.Serial} available={r.Available} method=\"{r.Method}\" error=\"{r.Error}\"");
            if (Highlighted?.Number != d.Number) return;
            var sb = new StringBuilder(DetailsBox.Text);
            sb.AppendLine();
            if (!r.Available)
            {
                sb.AppendLine(Loc.T("Smart_Unavailable"));
                if (r.Error is { Length: > 0 }) sb.AppendLine("  " + r.Error);
            }
            else
            {
                sb.AppendLine(Loc.F("Smart_Summary", r.Method, Loc.T("Rep_Health_" + r.Health),
                    r.PowerOnHours?.ToString("N0", Loc.Culture) ?? "-", r.PowerCycles?.ToString("N0", Loc.Culture) ?? "-",
                    r.TemperatureC?.ToString() ?? "-"));
                if (r.Kind == SmartKind.Ata)
                    sb.AppendLine(Loc.F("Smart_SummaryAta", r.Reallocated?.ToString() ?? "-", r.Pending?.ToString() ?? "-", r.Uncorrectable?.ToString() ?? "-", r.CrcErrors?.ToString() ?? "-"));
                else
                    sb.AppendLine(Loc.F("Smart_SummaryNvme", r.PercentageUsed?.ToString() ?? "-", r.AvailableSpare?.ToString() ?? "-", r.MediaErrors?.ToString() ?? "-"));
                sb.AppendLine(Loc.T("Smart_Reference"));
            }
            DetailsBox.Text = sb.ToString();
        }
        finally
        {
            SmartBtn.IsEnabled = true;
        }
    }

    void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        var dir = AppPaths.LogDir(_settings);
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (RunningCount > 0)
        {
            e.Cancel = true;
            Info(Loc.T("Msg_CloseWhileRunning"));
            return;
        }
        base.OnClosing(e);
    }

    void Info(string text) => MessageBox.Show(this, text, Loc.T("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
}
