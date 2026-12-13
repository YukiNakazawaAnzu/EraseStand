using System.Windows;
using EraseStand.Core;

namespace EraseStand;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        AppSettings settings;
        try
        {
            settings = AppSettings.Load();
        }
        catch (Exception ex)
        {
            // 保護リストを黙って失わないよう、壊れた settings.json では起動しない
            Loc.SetLanguage(null);
            MessageBox.Show(Loc.F("Err_Settings", AppPaths.SettingsFile, ex.Message), Loc.T("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        Loc.SetLanguage(settings.Language);

        if (!AppPaths.IsAdministrator())
        {
            MessageBox.Show(Loc.T("Err_NotAdmin"), Loc.T("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        // PRT-05: exe のフォルダに書き込めなければ止まる（別の場所へ勝手に保存しない）
        if (!AppPaths.BaseDirWritable(out var err))
        {
            MessageBox.Show(Loc.F("Err_BaseDirNotWritable", AppPaths.BaseDir, err), Loc.T("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        OpLog.Dir = AppPaths.LogDir(settings);

        // SAF-08: 起動のたびに免責事項への同意を求める
        var agree = MessageBox.Show(Loc.T("Disclaimer_Body"), Loc.T("Disclaimer_Title"),
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (agree != MessageBoxResult.Yes)
        {
            Shutdown(0);
            return;
        }

        OpLog.Write($"app_start version={AppInfo.Version} lang={Loc.Culture.Name}");
        var w = new MainWindow(settings);
        MainWindow = w;
        w.Show();
        ShutdownMode = ShutdownMode.OnLastWindowClose;
    }
}
