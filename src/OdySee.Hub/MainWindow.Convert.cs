using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace OdySee.HubApp
{
    /// <summary>2D → 3D page: real-time depth-based stereo conversion of a monitor (OdySee.Convert).</summary>
    public partial class MainWindow
    {
#if HAS_ONNX
        private OdySee.Convert.StereoConverter _conv;
        private OdySee.Convert.IHeadSource _convHead;
        private List<OdySee.Convert.DepthModelInfo> _depthModels = new List<OdySee.Convert.DepthModelInfo>();
#endif
        private DispatcherTimer _convTimer;
        private List<string> _convMonitors = new List<string>();
        private bool _convInit;

        private void ConvRefresh()
        {
            if (!_convInit)
            {
                _convInit = true;
                CmbDepthQuality.SelectedIndex = 0; CmbConvFormat.SelectedIndex = 0; CmbConvHeadSource.SelectedIndex = 0;
                ConvSlider_Changed(null, null);
                _convTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                _convTimer.Tick += (_, __) => ConvShowStats();
                DlRefresh();
            }
            // monitors (DXGI uses the same \\.\DISPLAYn names as WinForms)
            var screens = System.Windows.Forms.Screen.AllScreens.OrderByDescending(s => s.Primary).ToList();
            _convMonitors = screens.Select(s => s.DeviceName).ToList();
            var names = screens.Select(s => $"{s.DeviceName.Replace(@"\\.\", "")}  {s.Bounds.Width}×{s.Bounds.Height}{(s.Primary ? "  (primary)" : "")}").ToList();
            int src = Math.Max(0, CmbConvSource.SelectedIndex), outp = Math.Max(0, CmbConvOutput.SelectedIndex);
            CmbConvSource.ItemsSource = names; CmbConvSource.SelectedIndex = Math.Min(src, names.Count - 1);
            CmbConvOutput.ItemsSource = new[] { Lang.T("Preview window") }.Concat(names.Select(n => Lang.T("Full screen on ") + n)).ToList();
            CmbConvOutput.SelectedIndex = Math.Min(outp, names.Count);
#if HAS_ONNX
            int sel = Math.Max(0, CmbDepthModel.SelectedIndex);
            _depthModels = OdySee.Convert.DepthModelCatalog.Find();
            CmbDepthModel.ItemsSource = _depthModels.Select(m => m.ToString()).ToList();
            CmbDepthModel.SelectedIndex = Math.Min(sel, _depthModels.Count - 1);
            if (_conv == null) TxtConvStats.Text = Lang.T("Stopped. Models: ") + _depthModels.Count(m => m.Available) + " of " + _depthModels.Count + " available.";
            TxtModelAdvice.Text = OdySee.Convert.ModelAdvice.Short(_depthModels);
            TxtModelAdvice.ToolTip = OdySee.Convert.ModelAdvice.Guide(_depthModels);
            ConvModel_Changed(null, null);
#else
            CmbDepthModel.ItemsSource = new[] { Lang.T("No depth runtime in this build (ONNX Runtime not downloaded; see docs/11-2d-to-3d.md)") };
            CmbDepthModel.SelectedIndex = 0; BtnConvStart.IsEnabled = false;
#endif
        }

        // ---------------------------------------------------------------- model downloads
        private CancellationTokenSource _dlCts;

        private void DlRefresh()
        {
#if HAS_ONNX
            int sel = Math.Max(0, CmbDlModel.SelectedIndex);
            CmbDlModel.ItemsSource = OdySee.Convert.ModelDownloader.Catalog
                .Select(m => (OdySee.Convert.ModelDownloader.IsInstalled(m) ? "✓ " : "") + m.ToString()).ToList();
            CmbDlModel.SelectedIndex = Math.Min(sel, OdySee.Convert.ModelDownloader.Catalog.Length - 1);
#endif
        }

        private void DlModel_Changed(object sender, SelectionChangedEventArgs e)
        {
#if HAS_ONNX
            int i = CmbDlModel.SelectedIndex; if (i < 0 || _dlCts != null) return;
            var m = OdySee.Convert.ModelDownloader.Catalog[i];
            bool have = OdySee.Convert.ModelDownloader.IsInstalled(m);
            TxtDl.Text = (have ? Lang.T("Installed. ") : "") + $"{m.Name}: {m.License}{(m.NonCommercial ? Lang.T(" (non-commercial use only)") : "")}. " + (m.Note ?? "") + $" Source: huggingface.co/{m.Repo}";
            BtnDlModel.Content = have ? Lang.T("Installed") : Lang.T("Download"); BtnDlModel.IsEnabled = !have;
#endif
        }

        private async void DlModel_Click(object sender, RoutedEventArgs e)
        {
#if HAS_ONNX
            if (_dlCts != null) { _dlCts.Cancel(); return; }
            int i = CmbDlModel.SelectedIndex; if (i < 0) return;
            var m = OdySee.Convert.ModelDownloader.Catalog[i];
            if (m.NonCommercial && MessageBox.Show(this,
                    $"{m.Name} is licensed {m.License}: personal and other non-commercial use only. OdySee does not ship it; you download it from huggingface.co/{m.Repo} ({m.TotalBytes / 1e6:0} MB).\n\nAccept the licence and download?",
                    Lang.T("Non-commercial model licence"), MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return;
            _dlCts = new CancellationTokenSource();
            BtnDlModel.Content = Lang.T("Cancel"); PrgDl.Visibility = Visibility.Visible; PrgDl.Value = 0; CmbDlModel.IsEnabled = false;
            var prog = new Progress<(long done, long total)>(p => { PrgDl.Value = p.total > 0 ? (double)p.done / p.total : 0; TxtDl.Text = $"Downloading {m.Name}: {p.done / 1e6:0} / {p.total / 1e6:0} MB"; });
            try
            {
                await OdySee.Convert.ModelDownloader.DownloadAsync(m, prog, _dlCts.Token);
                Log($"models: {m.Name} downloaded and verified");
                TxtDl.Text = m.Name + Lang.T(" installed (SHA-256 verified).");
            }
            catch (OperationCanceledException) { TxtDl.Text = Lang.T("Download cancelled."); }
            catch (Exception ex) { TxtDl.Text = Lang.T("Download failed: ") + ex.Message; Log("models: " + ex.Message); }
            finally
            {
                _dlCts = null; PrgDl.Visibility = Visibility.Collapsed; CmbDlModel.IsEnabled = true;
                DlRefresh(); ConvRefresh(); DlModel_Changed(null, null);
            }
#endif
        }

        private void ConvModel_Changed(object sender, SelectionChangedEventArgs e)
        {
#if HAS_ONNX
            int i = CmbDepthModel.SelectedIndex;
            if (i < 0 || i >= _depthModels.Count) return;
            var m = _depthModels[i];
            CmbDepthQuality.IsEnabled = m.FixedWidth == 0; // Samsung's models have a fixed input size
            if (!m.Available) TxtConvStats.Text = m.Name + ": " + m.Note;
            if (TxtModelProfile != null)
            {
                int h = new[] { 294, 392, 518 }[Math.Max(0, CmbDepthQuality.SelectedIndex)];
                var p = OdySee.Convert.ModelAdvice.Profile(m.Id, h);
                bool exact = p != null && (p.Height == 0 || p.Height == h || m.FixedWidth > 0);
                TxtModelProfile.Text = p == null ? Lang.T("Not measured yet.") : (exact ? Lang.T("Measured: ") : $"Measured at {p.Height} p: ") + p.Summary;
            }
#endif
        }

        private void ConvRecommendGames_Click(object sender, RoutedEventArgs e) => ConvApplyRecommendation(OdySee.Convert.UseCase.Games);
        private void ConvRecommendMovies_Click(object sender, RoutedEventArgs e) => ConvApplyRecommendation(OdySee.Convert.UseCase.Movies);

        /// <summary>Selects the recommended model and resolution for the use case (applies on the next Start).</summary>
        private void ConvApplyRecommendation(OdySee.Convert.UseCase use)
        {
#if HAS_ONNX
            var (m, h, why) = OdySee.Convert.ModelAdvice.Recommend(use, _depthModels);
            if (m == null) { TxtConvStats.Text = Lang.T("No depth model available."); return; }
            CmbDepthModel.SelectedIndex = _depthModels.IndexOf(m);
            if (m.FixedWidth == 0) CmbDepthQuality.SelectedIndex = h >= 518 ? 2 : h >= 392 ? 1 : 0;
            if (use == OdySee.Convert.UseCase.Games) ChkConvVsync.IsChecked = true;
            TxtConvStats.Text = $"{(use == OdySee.Convert.UseCase.Games ? "Games" : "Movies")} setting selected: {m.Name}{(m.FixedWidth == 0 ? $" at {h} p" : "")}: {why}." +
                                (_conv != null ? Lang.T(" Press Stop and Start to switch the running conversion.") : "");
            Log("2D→3D: recommended " + use + " setting → " + m.Name);
#endif
        }

        private void ConvSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtConvStrength == null || TxtConvConvergence == null) return;
            TxtConvStrength.Text = (SldConvStrength.Value * 100).ToString("0.0") + " %";
            TxtConvConvergence.Text = SldConvConvergence.Value.ToString("0.00");
            if (TxtConvLook != null) TxtConvLook.Text = (SldConvLook.Value * 100).ToString("0.0") + " %";
            ConvApplyLive();
        }

        private void ConvLive_Changed(object sender, RoutedEventArgs e) => ConvApplyLive();

        private void ConvApplyLive()
        {
#if HAS_ONNX
            if (_conv != null) ApplyEffectSettings(_conv);
            if (_playerConv != null) { ApplyEffectSettings(_playerConv); ApplyPlayerView(); }
#endif
        }

#if HAS_ONNX
        /// <summary>3D effect settings of the 2D → 3D page (shared by the desktop conversion and the 3D player).</summary>
        private void ApplyEffectSettings(OdySee.Convert.StereoConverter c)
        {
            c.Settings.Strength = _convFlat ? 0f : (float)SldConvStrength.Value;   // 3D off in the 3D panel: flat until switched on
            c.Settings.Convergence = (float)SldConvConvergence.Value;
            c.Settings.SwapEyes = ChkConvSwap.IsChecked == true;
            c.Settings.DrawCursor = ChkConvCursor.IsChecked == true;
            c.Settings.VSync = ChkConvVsync.IsChecked == true;
            c.Settings.Output = (OdySee.Convert.StereoOutput)Math.Max(0, CmbConvFormat.SelectedIndex);
            c.Settings.LookAround = (float)SldConvLook.Value;
            c.Settings.LookAroundVertical = ChkConvLookVertical.IsChecked == true;
            c.Settings.HeadSource = _convHead;
            c.Settings.HeadTracking = ChkConvHead.IsChecked == true && _convHead != null;
            ApplyGlassesToConverter(c.Settings);
        }
#endif

        /// <summary>Head tracking is optional: the source is only created while the option is on.</summary>
        private void ConvHead_Changed(object sender, RoutedEventArgs e)
        {
#if HAS_ONNX
            if (CmbConvHeadSource == null || ChkConvHead == null) return;
            bool on = ChkConvHead.IsChecked == true;
            var old = _convHead; _convHead = null;
            if (_conv != null) { _conv.Settings.HeadTracking = false; _conv.Settings.HeadSource = null; }
            old?.Dispose();
            if (on)
            {
                _convHead = CmbConvHeadSource.SelectedIndex switch
                {
                    1 => new OdySee.Convert.MouseHead(),
                    2 => _glassPose != null ? new OdySee.Convert.PoseHeadSource(_glassPose) : (OdySee.Convert.IHeadSource)new OdySee.Convert.MouseHead(),
                    _ => new OdySee.Convert.SrEyeTrackerHead(),
                };
                if (CmbConvHeadSource.SelectedIndex == 2 && _glassPose == null) Log("2D→3D head tracking: choose a head-sensor source on the Devices page first (using the mouse meanwhile)");
                if (!_convHead.IsAvailable) Log("2D→3D head tracking: " + _convHead.Name + ": " + _convHead.Status);
            }
            TxtConvHeadState.Text = !on ? "off" : _convHead.IsAvailable ? _convHead.Status : "unavailable: " + _convHead.Status;
            ConvApplyLive();
#endif
        }

        private void ConvRecenter_Click(object sender, RoutedEventArgs e)
        {
#if HAS_ONNX
            _conv?.RecenterHead();
#endif
        }

        private void ConvStart_Click(object sender, RoutedEventArgs e)
        {
#if HAS_ONNX
            if (_conv != null) { ConvStop(); return; }
            if (!CheckOdysseyUsb("3D Conversion")) return;
            bool sbsInput = ChkConvSbsInput.IsChecked == true;
            int mi = CmbDepthModel.SelectedIndex;
            bool haveModel = mi >= 0 && mi < _depthModels.Count && _depthModels[mi].Available;
            if (!sbsInput && !haveModel) { TxtConvStats.Text = Lang.T("Pick an available depth model."); return; }
            int oi = CmbConvOutput.SelectedIndex;
            var opt = new OdySee.Convert.ConverterOptions
            {
                // SBS mode: the captured screen is already left | right, it is only woven (no depth model runs)
                Input = sbsInput ? OdySee.Convert.StereoInput.SideBySide : OdySee.Convert.StereoInput.Mono2D,
                Model = haveModel ? _depthModels[mi] : null,
                DynamicHeight = new[] { 294, 392, 518 }[Math.Max(0, CmbDepthQuality.SelectedIndex)],
                SourceMonitor = CmbConvSource.SelectedIndex >= 0 && CmbConvSource.SelectedIndex < _convMonitors.Count ? _convMonitors[CmbConvSource.SelectedIndex] : null,
                OutputMonitor = oi > 0 && oi - 1 < _convMonitors.Count ? _convMonitors[oi - 1] : null,
                ClickThrough = ChkConvClickThrough.IsChecked == true,
            };
            // Only one monitor and it is the Odyssey: a preview window would just show the shrunk desktop again (looks like a
            // repeating picture). Cover the desktop instead (click-through), so the desktop itself is shown in 3D.
            if (opt.OutputMonitor == null && _convMonitors.Count == 1 && CmbConvFormat.SelectedIndex == 0 && IsOdyssey3D(_convMonitors[0]))
            {
                opt.OutputMonitor = _convMonitors[0]; opt.ClickThrough = true;
                Log("2D→3D: only the Odyssey is connected, showing the desktop in 3D full screen (click-through)");
            }
            // side-by-side output on an Odyssey 3D: weave it ourselves (glasses-free 3D in the window or full screen)
            bool ownWeave = CmbConvFormat.SelectedIndex == 0 && PrepareOwnWeave(opt, "3D Conversion");
            var conv = new OdySee.Convert.StereoConverter(opt);
            conv.Failed += ex => Dispatcher.BeginInvoke(new Action(() => { Log("2D→3D: " + ex.Message); TxtConvStats.Text = Lang.T("Error: ") + ex.Message; }));
            conv.Stopped += () => Dispatcher.BeginInvoke(new Action(() => { if (_conv == conv) ConvStop(); }));
            conv.SnapshotSaved += p => Dispatcher.BeginInvoke(new Action(() => Log("2D→3D: snapshot saved to " + p)));
            _conv = conv;
            ConvApplyLive();
            conv.Start();
            if (ownWeave) _ = Task.Delay(3000).ContinueWith(_ => Dispatcher.BeginInvoke(new Action(() => { if (conv.Stats.Weaver != null) Log("2D→3D: " + conv.Stats.Weaver); })));
            BtnConvStart.Content = Lang.T("Stop");
            _convTimer.Start();
            Log($"2D→3D: started ({(sbsInput ? "SBS mode, weave only" : opt.Model.Name)}, source {opt.SourceMonitor ?? "primary"}, output {opt.OutputMonitor ?? "preview window"})");
#endif
        }

        private void ConvStop()
        {
#if HAS_ONNX
            var c = _conv; _conv = null; _convFlat = false;
            _convTimer?.Stop();
            BtnConvStart.Content = Lang.T("Start");
            if (c != null) { Task.Run(() => c.Stop()); TxtConvStats.Text = Lang.T("Stopped."); Log("2D→3D: stopped"); }
            if (_playerConv == null) StopOdysseyWeave(); // back to 2D if we switched 3D on for weaving
#endif
        }

        private void ConvShowStats()
        {
#if HAS_ONNX
            var c = _conv ?? _playerConv;
            if (c == null) { TxtPipeIn.Text = TxtPipeDepth.Text = TxtPipeOut.Text = "—"; return; }
            var s = c.Stats;
            string nl = Environment.NewLine;
            TxtPipeIn.Text = $"{s.SourceWidth}×{s.SourceHeight}{nl}{s.CaptureFps:0} fps";
            TxtPipeDepth.Text = s.ModelWidth == 0 ? (c.Player != null && s.Backend != null ? Lang.T("not needed") + nl + Lang.T("(stereo video)") : Lang.T("starting …")) : $"{s.DepthMs:0} ms · {s.DepthFps:0} fps{nl}{s.ModelWidth}×{s.ModelHeight}";
            TxtPipeOut.Text = $"{s.OutputFps:0} fps{nl}{c.Settings.Output}";
            if (c != _conv) return;
            TxtConvStats.Text = s.ModelWidth == 0 ? Lang.T("Starting …") : $"{s}\n{s.Adapter} · source {s.SourceWidth}×{s.SourceHeight}";
            if (ChkConvHead.IsChecked == true && _convHead != null)
                TxtConvHeadState.Text = !_convHead.IsAvailable ? "unavailable: " + _convHead.Status : s.HeadActive ? $"head {s.HeadX:+0.00;-0.00} / {s.HeadY:+0.00;-0.00}" : "no head detected";
#endif
        }

        private void ConvSnap_Click(object sender, RoutedEventArgs e)
        {
#if HAS_ONNX
            if (_conv == null) { Log("2D→3D: start the conversion first"); return; }
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "OdySee");
            Directory.CreateDirectory(dir);
            _conv.RequestSnapshot(Path.Combine(dir, "3d-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".bmp"));
#endif
        }
    }
}
