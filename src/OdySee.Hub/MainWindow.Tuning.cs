using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using OdySee.Games.Tuning;

namespace OdySee.HubApp
{
    /// <summary>Eye tracking page: edits the LeiaSR product files through an elevated odysee.exe.</summary>
    public partial class MainWindow
    {
        private SrTuningFiles _tuneFiles;
        private bool _tuneLoading;
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private void TuneReload_Click(object sender, RoutedEventArgs e)
        {
            _tuneLoading = true;
            try
            {
                _tuneFiles = SrTuning.Locate("ET");
                TxtTrackerFile.Text = _tuneFiles.TrackerIni ?? Lang.T("ft_user.ini not found (LeiaSR runtime not installed?)");
                TxtPlayerFile.Text = _tuneFiles.PlayerIni ?? Lang.T("player.ini not found");
                var v = _tuneFiles.PlayerExists || _tuneFiles.TrackerExists ? SrTuning.Read(_tuneFiles) : SrTuningValues.SamsungDefaults();
                SldPredict.Value = v.PredictionTimeS ?? 0.0156;
                SldLatency.Value = v.CameraLatencyS ?? 0.0207;
                TxtMaxPos.Text = (v.MaxPosFrequency ?? 240).ToString(Inv);
                TxtXdc.Text = (v.XfactorDc ?? 0.0128535).ToString("0.#######", Inv);
                TxtXa.Text = (v.XfactorA ?? 0.0).ToString("0.###", Inv);
                CmbNotTracking.SelectedIndex = v.ShowLeftViewWhenNotTracking == true ? 1 : 0;
                bool found = _tuneFiles.PlayerExists || _tuneFiles.TrackerExists; BtnTuneApply.IsEnabled = found;
                TxtTuneState.Text = found ? Lang.T("Loaded current values. Changes are written after one UAC prompt; a backup goes to ") + SrTuning.BackupRoot
                                          : Lang.T("No LeiaSR runtime files found on this PC. Showing Samsung defaults; Apply is disabled until the runtime is installed.");
            }
            finally { _tuneLoading = false; Tune_Changed(null, null); }
        }

        private void Tune_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtPredict == null) return;
            TxtPredict.Text = (SldPredict.Value * 1000).ToString("0.0", Inv) + " ms";
            TxtLatency.Text = (SldLatency.Value * 1000).ToString("0.0", Inv) + " ms";
        }

        private void Hz_Checked(object sender, RoutedEventArgs e)
        {
            if (_tuneLoading || !(sender is RadioButton rb) || !int.TryParse(rb.Tag as string, out int hz)) return;
            SldPredict.Value = SrTuningValues.SuggestedPrediction(hz);
            Log($"tuning: {hz} Hz preset → prediction {SldPredict.Value * 1000:0.0} ms (suggested, unverified)");
        }

        private SrTuningValues CollectTuning()
        {
            double? Dbl(string s) => double.TryParse(s, NumberStyles.Float, Inv, out var d) ? d : null;
            return new SrTuningValues
            {
                PredictionTimeS = Math.Round(SldPredict.Value, 5),
                CameraLatencyS = Math.Round(SldLatency.Value, 5),
                MaxPosFrequency = int.TryParse(TxtMaxPos.Text, out int m) ? m : null,
                XfactorDc = Dbl(TxtXdc.Text),
                XfactorA = Dbl(TxtXa.Text),
                ShowLeftViewWhenNotTracking = CmbNotTracking.SelectedIndex == 1,
            };
        }

        private static string OdyseeCli()
        {
            string here = Path.Combine(AppContext.BaseDirectory, "odysee.exe");
            if (File.Exists(here)) return here;
            string dev = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\OdySee.Cli\bin\Debug\net10.0\odysee.exe"));
            return File.Exists(dev) ? dev : null;
        }

        private void RunTuneElevated(string args, string what)
        {
            if (_tuneFiles == null || (!_tuneFiles.PlayerExists && !_tuneFiles.TrackerExists)) { Log("tuning: LeiaSR runtime files not found; nothing to change"); return; }
            string cli = OdyseeCli();
            if (cli == null) { Log("tuning: odysee.exe not found next to the hub"); return; }
            var code = SrTuning.RunElevated(cli, args);
            Log(code == null ? "tuning: cancelled (UAC declined)" : code == 0 ? "tuning: " + what + " done, SR services restarted" : "tuning: " + what + " failed (exit " + code + ")");
            TuneReload_Click(null, null);
        }

        private void TuneApply_Click(object sender, RoutedEventArgs e)
        {
            var v = CollectTuning();
            string tmp = Path.Combine(Path.GetTempPath(), "odysee-srtune-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(tmp, JsonSerializer.Serialize(v));
            Log("tuning: applying " + v);
            RunTuneElevated("srtune apply \"" + tmp + "\"", "apply");
            try { File.Delete(tmp); } catch { }
        }

        private void TuneDefaults_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(Lang.T("Restore Samsung's default eye tracking and 3D values?"), "OdySee Hub", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            RunTuneElevated("srtune restore-defaults", "restore defaults");
        }

        private void TuneRestore_Click(object sender, RoutedEventArgs e)
        {
            var last = SrTuning.LatestBackup();
            if (last == null) { Log("tuning: no backup yet"); return; }
            RunTuneElevated("srtune restore-backup \"" + last + "\"", "restore backup " + Path.GetFileName(last));
        }
    }
}

