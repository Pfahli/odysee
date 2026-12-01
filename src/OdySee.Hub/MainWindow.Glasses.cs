using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OdySee.Glasses;

namespace OdySee.HubApp
{
    /// <summary>AR glasses page: detection, XREAL 3D mode, head sensors (XREAL IMU / OpenTrack / simulator), virtual screen.</summary>
    public partial class MainWindow
    {
        private IHeadPoseSource _glassPose;
        private XrealAir _xreal;
        private List<DetectedGlasses> _glasses = new List<DetectedGlasses>();
        private DispatcherTimer _poseTimer;
        private bool _glassesInit;

        private void GlassesRefresh()
        {
            if (!_glassesInit)
            {
                _glassesInit = true;
                TxtOpenTrackPort.Text = _cfg.OpenTrackPort.ToString();
                SldScreenDist.Value = _cfg.GlassesScreenDistance; SldScreenWidth.Value = _cfg.GlassesScreenWidth; SldGlassesFov.Value = _cfg.GlassesFov;
                CmbScreenMode.SelectedIndex = Math.Clamp(_cfg.GlassesScreenMode, 0, 2);
                CmbPoseSource.SelectedIndex = Math.Clamp(_cfg.GlassesPoseSource, 0, 3);
                ScreenSlider_Changed(null, null);
                _poseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                _poseTimer.Tick += (_, __) => { var s = _glassPose; TxtPoseLive.Text = s == null ? "—" : s.Current.HasOrientation || s.Current.HasPosition ? s.Current.ToString() : Lang.T("no data yet"); if (s != null) TxtPoseStatus.Text = s.Name + ": " + s.Status; };
                _poseTimer.Start();
            }
            GlassesRescan_Click(null, null);
        }

        private void GlassesRescan_Click(object sender, RoutedEventArgs e)
        {
            _glasses = GlassesCatalog.Detect();
            TxtGlassesList.Text = _glasses.Count == 0 ? Lang.T("No glasses detected. Plug them in (USB-C with DisplayPort); any SBS display can also be chosen as 3D Conversion output.") : string.Join("\n", _glasses.Select(g => "● " + g + "   (" + g.Evidence + ")"));
            TxtGlassesHint.Text = _glasses.Count == 0 ? Lang.T("Supported: ") + string.Join(" · ", GlassesCatalog.Models.Select(m => m.ToString())) : Lang.T("3D mode: ") + string.Join(" · ", _glasses.Select(g => g.Model.Vendor + ": " + g.Model.ThreeDHint).Distinct());
            bool xreal = _glasses.Any(g => g.UsbImuPresent);
            BtnXreal3D.IsEnabled = BtnXreal2D.IsEnabled = xreal;
            var withFov = _glasses.FirstOrDefault()?.Model; if (withFov != null && sender != null) SldGlassesFov.Value = withFov.DiagonalFov;
        }

        private void GlassesUseFor3D_Click(object sender, RoutedEventArgs e)
        {
            var g = _glasses.FirstOrDefault(x => x.Monitor != null);
            foreach (var rb in NavButtons()) if ((rb.Tag as string) == "PageConvert") rb.IsChecked = true;
            ConvRefresh();
            CmbConvFormat.SelectedIndex = 0; // SBS
            if (g != null)
            {
                int oi = _convMonitors.FindIndex(m => string.Equals(m, g.Monitor, StringComparison.OrdinalIgnoreCase));
                if (oi >= 0) CmbConvOutput.SelectedIndex = oi + 1;
                // capture a different monitor than the glasses when possible
                int si = _convMonitors.FindIndex(m => !string.Equals(m, g.Monitor, StringComparison.OrdinalIgnoreCase));
                if (si >= 0) CmbConvSource.SelectedIndex = si;
                TxtConvStats.Text = $"Output set to the {g.Model} ({g.Monitor}). Switch the glasses to 3D mode, then press Start.";
            }
            else TxtConvStats.Text = Lang.T("No glasses display found: pick the glasses' monitor under Output (full screen) and the SBS format.");
        }

        private XrealAir EnsureXreal()
        {
            if (_xreal != null && _xreal.IsAvailable) return _xreal;
            _xreal = XrealAir.Open();
            Log("glasses: " + _xreal.Name + ": " + _xreal.Status);
            return _xreal;
        }

        private void Xreal3D_Click(object sender, RoutedEventArgs e) { var x = EnsureXreal(); if (x.IsAvailable) Log("glasses: " + (x.SetDisplayMode(XrealDisplayMode.Sbs3D60) ? "3D SBS mode requested" : x.Status)); }
        private void Xreal2D_Click(object sender, RoutedEventArgs e) { var x = EnsureXreal(); if (x.IsAvailable) Log("glasses: " + (x.SetDisplayMode(XrealDisplayMode.Mirror1080p60) ? "2D mode requested" : x.Status)); }

        private void PoseSource_Changed(object sender, RoutedEventArgs e)
        {
            if (!_glassesInit) return;
            int i = CmbPoseSource.SelectedIndex;
            if (int.TryParse(TxtOpenTrackPort.Text, out int port) && port > 0 && port < 65536) _cfg.OpenTrackPort = port;
            _cfg.GlassesPoseSource = i; _cfg.Save();
            var old = _glassPose; _glassPose = null;
            if (old != null && old != _xreal) old.Dispose();
            _glassPose = i switch
            {
                1 => EnsureXreal(),
                2 => new OpenTrackReceiver(_cfg.OpenTrackPort),
                3 => new MouseHeadPose(),
                _ => null,
            };
            TxtPoseStatus.Text = _glassPose == null ? Lang.T("Head sensors off.") : _glassPose.Name + ": " + _glassPose.Status;
            ConvApplyLive();
        }

        private void PoseRecenter_Click(object sender, RoutedEventArgs e) { _glassPose?.Recenter(); Log("glasses: recentred"); }

        private void Screen_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_glassesInit) return;
            _cfg.GlassesScreenMode = CmbScreenMode.SelectedIndex; _cfg.Save();
            ConvApplyLive();
        }

        private void ScreenSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtScreenDist == null || TxtScreenWidth == null || TxtGlassesFov == null) return;
            TxtScreenDist.Text = SldScreenDist.Value.ToString("0.0") + " m";
            double diagIn = SldScreenWidth.Value / 0.0254 * Math.Sqrt(1 + 0.5625 * 0.5625) / 1; // 16:9 diagonal in inches
            TxtScreenWidth.Text = SldScreenWidth.Value.ToString("0.0") + " m";
            SldScreenWidth.ToolTip = $"≈ {diagIn:0}\" diagonal at {SldScreenDist.Value:0.0} m";
            TxtGlassesFov.Text = SldGlassesFov.Value.ToString("0") + "°";
            if (!_glassesInit) return;
            _cfg.GlassesScreenDistance = SldScreenDist.Value; _cfg.GlassesScreenWidth = SldScreenWidth.Value; _cfg.GlassesFov = SldGlassesFov.Value;
            ConvApplyLive();
        }

#if HAS_ONNX
        /// <summary>Copies the glasses settings into a running conversion (called from ConvApplyLive).</summary>
        private void ApplyGlassesToConverter(OdySee.Convert.StereoSettings s)
        {
            s.HeadPoseSource = _glassPose;
            s.VirtualScreen = !_glassesInit ? OdySee.Convert.VirtualScreenMode.Off : (OdySee.Convert.VirtualScreenMode)Math.Max(0, CmbScreenMode.SelectedIndex);
            s.ScreenDistance = (float)(SldScreenDist?.Value ?? 2); s.ScreenWidth = (float)(SldScreenWidth?.Value ?? 1.4); s.GlassesFov = (float)(SldGlassesFov?.Value ?? 46);
        }
#endif
    }
}
