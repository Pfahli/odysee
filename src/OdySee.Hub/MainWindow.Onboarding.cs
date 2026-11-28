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
            if (_cfg.OnboardingDone) return;
            Dispatcher.BeginInvoke(new Action(() => ShowOnboarding()), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        private void RunSetup_Click(object sender, RoutedEventArgs e) => ShowOnboarding();

        private void ShowOnboarding()
        {
            var w = new OnboardingWindow(_cfg.LibraryFolders, _cfg.TmdbApiKey, _cfg.LibraryWorld) { Owner = IsVisible ? this : null };
            w.DetectHardware = DetectHardware;
            w.Prepare = PrepareFromOnboardingAsync;
            w.ShowDialog();
            _cfg.OnboardingDone = true; _cfg.Save();
        }

        private List<(bool? ok, string title, string detail)> DetectHardware()
        {
            var l = new List<(bool?, string, string)>();
            bool ody = OdysseyConnected();
            l.Add((ody, "Samsung Odyssey 3D monitor", ody ? "Connected over DisplayPort / HDMI" : "Not found: connect the Odyssey 3D (G90XF) over DisplayPort or HDMI"));
            var usb = OdySee.Displays.OdysseyUsb.Connected();
            l.Add((usb, "USB cable (eye tracking and 3D switch)", usb == true ? "Connected: the tracking camera is ready" : usb == false ? "Not connected: plug the monitor's USB-B port into the PC (no eye tracking, no 3D without it)" : "Unknown"));
            bool hub = OdySee.Proxy.HubInstallation.HubDir != null, sr = OdySee.Proxy.HubInstallation.SrPlatformInstalled;
            l.Add((hub && sr, "Samsung Odyssey 3D Hub (LeiaSR runtime)", hub && sr ? "Installed" : "Missing: install Samsung's free Odyssey 3D Hub from the Microsoft Store, then restart"));
            string gpu = GraphicsCardName();
            l.Add((gpu != null, "Graphics card", gpu ?? "Unknown"));
            bool uhd = PrimaryIsUhd() == true;
            l.Add((uhd, "Display mode", uhd ? "3840 × 2160 on the primary display" : "Set the Odyssey to 3840 × 2160 (primary display) for 3D"));
            var pad = new OdySee.Convert.Gamepad(); pad.Poll();
            l.Add((pad.Connected ? true : null, "Game controller", pad.Connected ? "Connected (use it in the 3D libraries)" : "None (optional: an Xbox controller works in the 3D libraries)"));
            bool glasses = false; string gname = null; try { glasses = OdySee.Glasses.XrealAir.IsPresent(out gname); } catch { }
            l.Add((glasses ? true : null, "AR glasses", glasses ? gname + " connected" : "None (optional)"));
            bool disc = DriveInfo.GetDrives().Any(d => d.DriveType == DriveType.CDRom);
            l.Add((disc ? true : null, "Disc drive", disc ? "Found: Blu-rays and DVDs show on the start page" : "None (optional)"));
            return l;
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
                await Dispatcher.InvokeAsync(async () => await LibraryScanAsync()).Task.Unwrap();
                report(null, -1, true);
            }
            if (c.Games)
            {
                Step("Finding your installed games");
                await Dispatcher.InvokeAsync(async () => await ScanGamesAsync()).Task.Unwrap();
                report(null, -1, _rows.Count > 0);
                Step($"Fetching game covers ({_rows.Count(r => r.SteamId != null)} from Steam)");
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
            Log("setup done: " + string.Join(", ", new[] { c.Movies ? "movies" : null, c.Games ? "games" : null, c.Convert ? "2D → 3D" : null, c.Glasses ? "AR glasses" : null }.Where(x => x != null)));
        }
    }
}
