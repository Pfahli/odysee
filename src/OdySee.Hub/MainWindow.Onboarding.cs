using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace OdySee.HubApp
{
    /// <summary>First-start setup: hardware check, what the user wants to do, libraries set up and prepared.</summary>
    public partial class MainWindow
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAY_DEVICE { public int cb; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString; public int StateFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID, DeviceKey; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevicesW(string dev, uint i, ref DISPLAY_DEVICE dd, uint flags);

        private static string GraphicsCardName()
        {
            var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            for (uint i = 0; EnumDisplayDevicesW(null, i, ref dd, 0); i++, dd.cb = Marshal.SizeOf<DISPLAY_DEVICE>())
                if ((dd.StateFlags & 0x4) != 0) return dd.DeviceString;   // primary device
            return null;
        }

        private void InitOnboarding()
        {
            if (Demo.On && Environment.GetEnvironmentVariable("ODYSEE_SETUP_SIM") == "1") { Dispatcher.BeginInvoke(new Action(() => { Log("setup test: simulated"); ShowOnboarding(); }), System.Windows.Threading.DispatcherPriority.Background); return; }   // test: simulated setup
            if (_cfg.OnboardingDone) return;
            Dispatcher.BeginInvoke(new Action(() => ShowOnboarding()), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        private void RunSetup_Click(object sender, RoutedEventArgs e) => ShowOnboarding();

        private void ShowOnboarding()
        {
            var w = new OnboardingWindow(_cfg.LibraryFolders, _cfg.TmdbApiKey, _cfg.LibraryWorld) { Owner = IsVisible ? this : null };
            w.DetectHardware = DetectHardware;
            w.Prepare = PrepareFromOnboardingAsync;
            if (Demo.On && Environment.GetEnvironmentVariable("ODYSEE_SETUP_SIM") == "1")   // test: simulated progress, straight to the preparing step (demo mode only)
            {
                w.Prepare = async (c, report) =>
                {
                    report("Scanning your movie folders and fetching posters (TMDB)", 0, null);
                    for (int i = 0; i < 60; i++) { w.ShowDetail("match", i, 60, "Film " + (i + 1)); report(null, i / 60.0 * 0.9, null); await Task.Delay(800); }
                    report(null, 1, true);
                    await Dispatcher.InvokeAsync(SetupFinished);
                };
                w.Loaded += (_, _) => w.StartAtPrepare();
            }
            _onboarding = w;
            w.Status += (line, p) => Dispatcher.BeginInvoke(new Action(() => SetSetupStatus(line, p)));
            w.ShowDialog();   // returns at once when it is sent to the background (Hide ends the dialog); the work goes on
            _cfg.OnboardingDone = true; _cfg.Save();
        }

        private List<(bool? ok, string title, string detail)> DetectHardware()
        {
            var l = new List<(bool?, string, string)>();
            bool ody = OdysseyConnected();
            l.Add((ody, Lang.T("Samsung Odyssey 3D monitor"), ody ? Lang.T("Connected over DisplayPort / HDMI") : Lang.T("Not found: connect the Odyssey 3D (G90XF) over DisplayPort or HDMI")));
            var usb = OdySee.Displays.OdysseyUsb.Connected();
            l.Add((usb, Lang.T("USB cable (eye tracking and 3D switch)"), usb == true ? Lang.T("Connected: the tracking camera is ready") : usb == false ? Lang.T("Not connected: plug the monitor's USB-B port into the PC (no eye tracking, no 3D without it)") : Lang.T("Unknown")));
            bool hub = OdySee.Proxy.HubInstallation.HubDir != null, sr = OdySee.Proxy.HubInstallation.SrPlatformInstalled;
            l.Add((hub && sr, Lang.T("Samsung Odyssey 3D Hub (LeiaSR runtime)"), hub && sr ? Lang.T("Installed") : Lang.T("Missing: install Samsung's free Odyssey 3D Hub from the Microsoft Store, then restart")));
            string gpu = GraphicsCardName();
            l.Add((gpu != null, Lang.T("Graphics card"), gpu ?? Lang.T("Unknown")));
            bool uhd = PrimaryIsUhd() == true;
            l.Add((uhd, Lang.T("Display mode"), uhd ? Lang.T("3840 × 2160 on the primary display") : Lang.T("Set the Odyssey to 3840 × 2160 (primary display) for 3D")));
            var pad = new OdySee.Convert.Gamepad(); pad.Poll();
            l.Add((pad.Connected ? true : null, Lang.T("Game controller"), pad.Connected ? Lang.T("Connected (use it in the 3D libraries)") : Lang.T("None (optional: an Xbox controller works in the 3D libraries)")));
            bool glasses = false; string gname = null; try { glasses = OdySee.Glasses.XrealAir.IsPresent(out gname); } catch { }
            l.Add((glasses ? true : null, Lang.T("AR glasses"), glasses ? gname + Lang.T(" connected") : Lang.T("None (optional)")));
            bool disc = DriveInfo.GetDrives().Any(d => d.DriveType == DriveType.CDRom);
            l.Add((disc ? true : null, Lang.T("Disc drive"), disc ? Lang.T("Found: Blu-rays and DVDs show on the start page") : Lang.T("None (optional)")));
            return l;
        }

        private OnboardingWindow _onboarding;
        private string _setupStatus; private double _setupProgress = -1;

        /// <summary>The background setup's line at the bottom right of the window's 3D view (kept for a view opened later).</summary>
        private void SetSetupStatus(string line, double progress)
        {
            _setupStatus = line; _setupProgress = progress;
            if (_embed != null) { _embed.StatusText = line; _embed.StatusProgress = (float)progress; }
        }

        /// <summary>Setup done: the rows show what was found; in the background, a short "done" at the bottom right.</summary>
        private async void SetupFinished()
        {
            var v = _embedV; _ = Task.Run(() => v?.Rebuild());
            if (_onboarding?.InBackground != true) return;
            SetSetupStatus(Lang.T("Your libraries are set up") + "  ✓", -1);
            try { _onboarding.Close(); } catch { }
            await Task.Delay(6000);
            if (_setupStatus?.EndsWith("✓") == true) SetSetupStatus(null, -1);
        }

        private async Task PrepareFromOnboardingAsync(OnboardingChoices c, Action<string, double, bool?> report)
        {
            if (c.Skipped) return;
            // settings first
            await Dispatcher.InvokeAsync(() =>
            {
                _cfg.LibraryFolders = c.Folders.ToList();
                if (!string.IsNullOrWhiteSpace(c.TmdbKey)) { _cfg.TmdbApiKey = c.TmdbKey; TxtTmdbKey.Password = c.TmdbKey; }
                _cfg.LibraryWorld = c.World; _cfg.Save();
                CmbLibraryWorld.SelectedIndex = c.World;
                LibraryRefresh();
            });
            double steps = (c.Movies ? 1 : 0) + (c.Games ? 2 : 0) + (c.DownloadLayerPack ? 1 : 0) + 1, done = 0;
            void Step(string text) { report(text, done / steps, null); done++; }

            if (c.Movies && c.Folders.Count > 0)
            {
                Step(string.IsNullOrWhiteSpace(c.TmdbKey) ? "Scanning your movie folders" : "Scanning your movie folders and fetching posters (TMDB)");
                double stepAt = (done - 1) / steps;
                // the bar moves inside this step: looking titles up is most of it, the pictures the rest
                var detail = new Progress<MediaLibrary.ScanProgress>(p =>
                {
                    double f = p.Total <= 0 ? 0 : Math.Clamp(p.Done / (double)p.Total, 0, 1);
                    report(null, stepAt + (p.Phase == "match" ? f * 0.75 : 0.75 + f * 0.25) / steps, null);
                    _onboarding?.ShowDetail(p.Phase, p.Done, p.Total, p.Title);
                });
                await Dispatcher.InvokeAsync(async () => await LibraryScanAsync(detail)).Task.Unwrap();
                report(null, -1, true);
            }
            if (c.Games)
            {
                Step("Finding your installed games");
                await Dispatcher.InvokeAsync(async () => await ScanGamesAsync()).Task.Unwrap();
                report(null, -1, _rows.Count > 0);
                Step(string.Format(Lang.T("Fetching game covers ({0} from Steam)"), _rows.Count(r => r.SteamId != null)));
                await GameCoversAsync(_rows);
                report(null, -1, true);
            }
            if (c.DownloadLayerPack)
            {
                Step("Downloading the 3D game layers (about 117 MB)");
                try { await OdySee.Games.Compatibility.LayerPack.DownloadAsync(new Progress<double>(p => report(null, (done - 1 + p) / steps, null))); report(null, -1, true); }
                catch (Exception ex) { report(null, -1, false); Log("setup: 3D game layers: " + ex.Message); }
            }
            Step("Preparing the 3D background");
            var w = (OdySee.Convert.LibraryWorld)c.World;
            if (w == OdySee.Convert.LibraryWorld.Moon) await EnsureWorldTexturesAsync();
            await Dispatcher.InvokeAsync(async () => await ShowWorldPreviewAsync(w)).Task.Unwrap();
            report(null, 1, true);
            await Dispatcher.InvokeAsync(SetupFinished);
            Log("setup done: " + string.Join(", ", new[] { c.Movies ? "movies" : null, c.Games ? "games" : null, c.Convert ? "3D Conversion" : null, c.Glasses ? "AR glasses" : null }.Where(x => x != null)));
        }
    }
}
