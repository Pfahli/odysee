using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OdySee.Camera;
using OdySee.Games.Tuning;

namespace OdySee.HubApp
{
    /// <summary>Camera page: live view of the Odyssey 3D stereo eye-tracking camera (or any UVC camera).</summary>
    public partial class MainWindow
    {
        private List<CameraInfo> _cams = new List<CameraInfo>();
        private ICameraSource _cam;
        private WriteableBitmap _camBmp;
        private CameraFrame _lastFrame;
        private int _camFrames, _camUiBusy;
        private DateTime _camFpsT0 = DateTime.UtcNow;
        private double _camFps;
        private bool _pausedTracker;

        private void CamRescan_Click(object sender, RoutedEventArgs e)
        {
            try { _cams = MfCamera.Enumerate().OrderByDescending(c => c.IsOdysseyTracker).ToList(); }
            catch (Exception ex) { Log("camera: " + ex.Message); _cams = new List<CameraInfo>(); }
            // the eye tracker's own frames (shared memory): camera view + hand tracking while 3D stays on
            // Its section exists whenever the tracker service runs, but frames only flow during 3D: prefer it only when live.
            bool sharedExists = SrTrackerCamera.IsAvailable(out string sharedWhy);
            bool shared = sharedExists && SrTrackerCamera.IsLive();
            if (shared) _cams.Insert(0, SrTrackerCamera.Info);
            else if (sharedExists) { _cams.Add(SrTrackerCamera.Info); sharedWhy = Lang.T("eye tracker idle: its frames flow only while 3D runs"); }
            CmbCamera.ItemsSource = _cams.Select(c => c.ToString()).ToList();
            CmbCamera.SelectedIndex = _cams.Count > 0 ? 0 : -1;
            TxtCamInfo.Text = _cams.Count == 0 ? Lang.T("no cameras found")
                : shared ? Lang.T("Eye tracker frames available: the camera works while 3D and eye tracking stay on")
                : _cams.Any(c => c.IsOdysseyTracker) ? Lang.T("Odyssey tracking camera found (") + sharedWhy + ")"
                : Lang.T("Odyssey camera not found (monitor USB not connected?)");
        }

        private async void CamStart_Click(object sender, RoutedEventArgs e)
        {
            if (_cam != null) { StopCamera(); return; }
            if (CmbCamera.SelectedIndex < 0) { CamRescan_Click(null, null); if (CmbCamera.SelectedIndex < 0) return; }
            var dev = _cams[CmbCamera.SelectedIndex];
            if (!dev.IsSharedTracker && dev.IsOdysseyTracker && ChkCamPauseTracker.IsChecked == true && !_pausedTracker)
            {
                string cli = OdyseeCli();
                if (cli == null) { Log("camera: odysee.exe not found"); return; }
                var code = await Task.Run(() => SrTuning.RunElevated(cli, "tracker pause"));
                _pausedTracker = code == 0;
                Log(_pausedTracker ? "camera: SR eye tracker paused" : "camera: could not pause the eye tracker (" + (code?.ToString() ?? "UAC declined") + ")");
            }
            try
            {
                _cam = await Task.Run(() => dev.IsSharedTracker ? (ICameraSource)SrTrackerCamera.Open() : MfCamera.Open(dev));
                _cam.FrameArrived += OnCameraFrame;
                _cam.Failed += ex => Dispatcher.BeginInvoke(new Action(() => { Log("camera: " + ex.Message); StopCamera(); }));
                BtnCamStart.Content = Lang.T("Stop");
                if (_handMode == 2) _ = EnsureHandModel();
                TxtCamPlaceholder.Visibility = Visibility.Collapsed;
                Log($"camera: {dev.Name} {_cam.Width}×{_cam.Height} (native {_cam.NativeFormat})");
            }
            catch (Exception ex)
            {
                Log("camera: " + ex.Message + (dev.IsOdysseyTracker && !dev.IsSharedTracker && !_pausedTracker ? " (enable 'Pause the SR eye tracker' to free the camera, or use the shared tracker source)" : ""));
                _cam = null;
                await ResumeTrackerIfPaused();
            }
        }

        private readonly AutoGain _camGain = new AutoGain();

        private void OnCameraFrame(CameraFrame f)
        {
            _camGain.Apply(f); // the IR camera is very dim (short exposure for the eye tracker): brighten for view and hand model
            _lastFrame = f;
            _camFrames++;
            OnCameraFrameForHands(f);
            var now = DateTime.UtcNow;
            if ((now - _camFpsT0).TotalSeconds >= 1) { _camFps = _camFrames / (now - _camFpsT0).TotalSeconds; _camFrames = 0; _camFpsT0 = now; }
            if (Interlocked.Exchange(ref _camUiBusy, 1) == 1) return; // UI still drawing the previous frame: drop this one
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { DrawFrame(f); } finally { Interlocked.Exchange(ref _camUiBusy, 0); }
            }), System.Windows.Threading.DispatcherPriority.Render);
        }

        private void CamBrighten_Changed(object sender, RoutedEventArgs e) { if (_camGain != null) _camGain.Enabled = ChkCamBrighten.IsChecked == true; }

        private void DrawFrame(CameraFrame f)
        {
            // stereo frame = left | right halves; crop for single-eye views
            int x0 = 0, w = f.Width;
            if (RbCamLeft.IsChecked == true) w = f.Width / 2;
            else if (RbCamRight.IsChecked == true) { x0 = f.Width / 2; w = f.Width - x0; }
            if (_camBmp == null || _camBmp.PixelWidth != w || _camBmp.PixelHeight != f.Height)
            {
                _camBmp = new WriteableBitmap(w, f.Height, 96, 96, PixelFormats.Bgr32, null);
                ImgCamera.Source = _camBmp;
            }
            _camBmp.WritePixels(new Int32Rect(0, 0, w, f.Height), f.Bgra, f.Stride, x0 * 4);
            TxtCamInfo.Text = $"{f.Width}×{f.Height} · {_camFps:0} fps · {_cam?.NativeFormat}" + (_camGain.Enabled ? $" · brightened ×{_camGain.Gain:0.0}" : "");
        }

        private void CamSnap_Click(object sender, RoutedEventArgs e)
        {
            var f = _lastFrame;
            if (f == null) { Log("camera: no frame yet"); return; }
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "OdySee");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "camera-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png");
                var src = BitmapSource.Create(f.Width, f.Height, 96, 96, PixelFormats.Bgr32, null, f.Bgra, f.Stride);
                using var fs = File.Create(file);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(src)); enc.Save(fs);
                Log("camera: snapshot saved to " + file);
            }
            catch (Exception ex) { Log("camera: snapshot failed: " + ex.Message); }
        }

        private void StopCamera()
        {
            var c = _cam; _cam = null;
            if (c != null) { c.FrameArrived -= OnCameraFrame; Task.Run(() => c.Dispose()); }
            BtnCamStart.Content = Lang.T("Start");
            _ = ResumeTrackerIfPaused();
        }

        private async Task ResumeTrackerIfPaused()
        {
            if (!_pausedTracker) return;
            string cli = OdyseeCli(); if (cli == null) return;
            var code = await Task.Run(() => SrTuning.RunElevated(cli, "tracker resume"));
            if (code == 0) { _pausedTracker = false; Log("camera: SR eye tracker resumed"); }
            else Log("camera: please restart the 'SR Eye Tracker' service manually (resume failed)");
        }
    }
}
