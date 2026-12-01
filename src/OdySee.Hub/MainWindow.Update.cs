using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace OdySee.HubApp
{
    /// <summary>Update check (startup + every 12 h) and the one-click updater.</summary>
    public partial class MainWindow
    {
        private readonly DispatcherTimer _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(12) };
        private Updater.Release _update;
        private bool _updating;

        private void InitUpdates()
        {
            ChkCheckUpdates.IsChecked = _cfg.CheckUpdates;
            TxtUpdateState.Text = Updater.IsDevBuild
                ? $"OdySee {Updater.Current} (developer build from the source folder: updates come from git)."
                : $"OdySee {Updater.Current}.";
            _updateTimer.Tick += async (_, __) => await CheckForUpdateAsync(manual: false);
            if (_cfg.CheckUpdates) { _updateTimer.Start(); _ = Task.Delay(TimeSpan.FromSeconds(8)).ContinueWith(_ => Dispatcher.BeginInvoke(new Action(async () => await CheckForUpdateAsync(manual: false)))); }
        }

        private void UpdateCfg_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            _cfg.CheckUpdates = ChkCheckUpdates.IsChecked == true; SaveCfg();
            if (_cfg.CheckUpdates) _updateTimer.Start(); else _updateTimer.Stop();
        }

        private async void UpdateCheck_Click(object sender, RoutedEventArgs e) => await CheckForUpdateAsync(manual: true);

        private async Task CheckForUpdateAsync(bool manual)
        {
            if (_updating) return;
            try
            {
                if (manual) TxtUpdateState.Text = Lang.T("Looking for a new version …");
                var r = await Updater.CheckAsync();
                if (r == null)
                {
                    TxtUpdateState.Text = $"OdySee {Updater.Current} is the newest version.";
                    BannerUpdate.Visibility = Visibility.Collapsed;
                    return;
                }
                _update = r;
                TxtUpdateState.Text = $"OdySee {r.Version} is available (you have {Updater.Current}).";
                if (!manual && _cfg.UpdateSkipped == r.Tag) return;   // "Later" for this one
                TxtUpdateTitle.Text = $"OdySee {r.Version} is available";
                TxtUpdateSub.Text = Updater.IsDevBuild
                    ? $"You have {Updater.Current}. This is a developer build: update with git, or download the release."
                    : $"You have {Updater.Current}. “Update now” downloads it ({r.Size / 1048576.0:0} MB), checks it and restarts OdySee; your settings stay.";
                BtnUpdateNow.Content = Updater.IsDevBuild ? Lang.T("Download page") : Lang.T("Update now");
                BannerUpdate.Visibility = Visibility.Visible;
                Log($"update: OdySee {r.Version} is available ({r.Tag})");
            }
            catch (Exception ex)
            {
                if (manual) TxtUpdateState.Text = Lang.T("Could not check for updates: ") + ex.Message;
                else Log("update check: " + ex.Message);
            }
        }

        private void ExitForUpdate() { QuitApp(); System.Windows.Application.Current?.Shutdown(); }

        private void UpdateNotes_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo(_update?.PageUrl ?? Updater.ReleasesPage) { UseShellExecute = true }); } catch { }
        }

        private void UpdateLater_Click(object sender, RoutedEventArgs e)
        {
            if (_update != null) { _cfg.UpdateSkipped = _update.Tag; SaveCfg(); }
            BannerUpdate.Visibility = Visibility.Collapsed;
        }

        private async void UpdateNow_Click(object sender, RoutedEventArgs e)
        {
            var r = _update; if (r == null || _updating) return;
            if (Updater.IsDevBuild || !Updater.CanWriteInstallDir()) { UpdateNotes_Click(sender, e); return; }
            if (_sessionRunning)
            {
                System.Windows.MessageBox.Show(this, Lang.T("A game is running in 3D. Close it first: OdySee puts the game folder back when the game ends."), Lang.T("OdySee update"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            _updating = true; BtnUpdateNow.IsEnabled = false;
            try
            {
                var progress = new Progress<double>(p => TxtUpdateSub.Text = $"Downloading OdySee {r.Version} … {p * 100:0} %");
                await Updater.PrepareAndLaunchAsync(r, progress);
                TxtUpdateSub.Text = Lang.T("Installing: OdySee closes and starts again in a moment …");
                Log($"update: installing OdySee {r.Version}, restarting");
                await Task.Delay(600);
                ExitForUpdate();
            }
            catch (Exception ex)
            {
                TxtUpdateSub.Text = Lang.T("The update failed: ") + ex.Message;
                Log("update: " + ex.Message);
                _updating = false; BtnUpdateNow.IsEnabled = true;
            }
        }
    }
}
