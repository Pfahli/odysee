using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using OdySee.Ddc;
using OdySee.Diagnostics;
using OdySee.Hub;
using OdySee.Proxy;
using OdySee.Sr;

namespace OdySee.HubApp
{
    public partial class MainWindow : Window
    {
        private readonly HubConfig _cfg = HubConfig.Load();
        private ProxyClient _proxy;
        private SrPlatform _sr;
        private UdpTraceListener _udp;
        private readonly Win32Hooks _hooks = new Win32Hooks();
        private List<DdcMonitor> _monitors = new List<DdcMonitor>();
        private DdcMonitor _mon;
        private bool _loading = true;
        private bool? _last3D;
        private readonly DispatcherTimer _poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };

        private static readonly string HubSettingsFile = Path.Combine(HubInstallation.UserDataDir, "SettingsData", "SettingsInfo.json");

        public MainWindow()
        {
            InitializeComponent();
            Lang.Apply(this);
            SelectLanguage();
            ChkAskAfterGames.IsChecked = _cfg.AskAfterGames;
            InitAccounts();
            InitPanelChord();
            OdySee.Convert.UiSounds.Enabled = _cfg.UiSounds;
            Loaded += OnLoaded;
            Loaded += (_, _) => InitChrome();
            ContentRendered += (_, _) => Dispatcher.BeginInvoke(new Action(DumpPages3D), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Closed += OnClosed;
            Closing += OnClosing;
        }

        // ---------------------------------------------------------------- lifecycle
        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            ChkKeepAlive.IsChecked = _cfg.WatchdogKeepAlive;
            TxtWdPeriod.Text = _cfg.WatchdogPeriodMs.ToString();
            TxtWdTimeout.Text = _cfg.WatchdogTimeoutMs.ToString();
            ChkUseSr.IsChecked = _cfg.UseSrLensHint;
            ChkAutoProxy.IsChecked = _cfg.StartProxyIfMissing;
            ChkAuto3D.IsChecked = _cfg.Auto3DEnabled;
            ChkAutoOff.IsChecked = _cfg.Auto3DTurnOffOtherwise;
            TxtAutoProcs.Text = string.Join(Environment.NewLine, _cfg.Auto3DProcesses);
            TxtHotkey.Text = _cfg.Toggle3DHotkey;
            if (_cfg.ControlMethod == null) _cfg.ControlMethod = _cfg.UseSrLensHint ? "both" : "flag";
            (_cfg.ControlMethod == "sr" ? RbMethodSr : _cfg.ControlMethod == "both" ? RbMethodBoth : RbMethodFlag).IsChecked = true;
            try { using var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"); ChkAutoStart.IsChecked = run?.GetValue("OdySeeHub") != null; } catch { }
            ShowEnvironment();
            ShowState(new MonitorState());
            _loading = false;
            if (Environment.GetCommandLineArgs().Contains("--minimized") || _cfg.StartMinimizedToTray) Dispatcher.BeginInvoke(new Action(Hide));

            _hooks.Attach(new WindowInteropHelper(this).Handle);
            _hooks.HotkeyPressed += () => Toggle3D_Click(null, null);
            _hooks.ForegroundProcessChanged += p => Dispatcher.BeginInvoke(new Action(() => OnForeground(p)));
            ApplyHotkey_Click(null, null);
            InitBrightnessAndTray();
            InitHands();
            InitGamePanel();
            InitUsbWatch();
            InitSbsApp();
            InitUpdates();
            InitWorlds();
            InitDisc();
            InitOnboarding();
            InitHome();
            var argv = Environment.GetCommandLineArgs();
            ApplyExplanations();
            int playArg = Array.IndexOf(argv, "--play");
            if (playArg >= 0 && playArg + 1 < argv.Length)
            {
                foreach (var rb in NavButtons()) if ((rb.Tag as string) == "PagePlayer") rb.IsChecked = true;
                if (argv.Contains("--fullscreen") && CmbPlayerOutput.Items.Count > 1) CmbPlayerOutput.SelectedIndex = 1; // first monitor, borderless full screen
                if (argv.Contains("--loop")) ChkPlayerLoop.IsChecked = true;
                PlaySource(argv[playArg + 1]);
#if HAS_ONNX
                int snapArg = Array.IndexOf(argv, "--snapshot-after");
                if (snapArg >= 0 && snapArg + 1 < argv.Length && double.TryParse(argv[snapArg + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var snapSec))
                    _ = Task.Delay(TimeSpan.FromSeconds(snapSec)).ContinueWith(_ => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        var c = _playerConv; if (c == null) return;
                        var f = OdySee.Convert.StereoConverter.PlayerSnapshotPath();
                        c.SnapshotSaved += x => Dispatcher.BeginInvoke(new Action(() => Log("player: snapshot saved to " + x)));
                        c.RequestSnapshot(f);
                    })));
#endif
            }
            if (argv.Contains("--library-3d")) _ = Dispatcher.BeginInvoke(new Action(() => { _lib = MediaLibrary.Load(); if (argv.Contains("--library-scan")) { _lib.Scan(_cfg.LibraryFolders); _lib.Save(); } LibOpen3D_Click(null, null); if (argv.Contains("--snapshot-after")) _ = Task.Delay(4000).ContinueWith(_ => _libView?.RequestSnapshot(OdySee.Convert.StereoConverter.PlayerSnapshotPath().Replace("player-", "library-"))); }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            int set3dArg = Array.IndexOf(argv, "--settings3d");   // screenshots: a settings page in the 3D view (e.g. --settings3d PageGeneral)
            if (set3dArg >= 0 && set3dArg + 1 < argv.Length) { string sp3 = argv[set3dArg + 1]; _ = Task.Delay(7000).ContinueWith(_ => Dispatcher.BeginInvoke(new Action(() => _embed?.ShowPage(sp3)))); }
            int pageArg = Array.IndexOf(argv, "--page");
            string startPage = pageArg >= 0 && pageArg + 1 < argv.Length ? "Page" + argv[pageArg + 1] : argv.Contains("--convert-demo") ? "PageConvert" : null;
            if (startPage != null)
                foreach (var rb in NavButtons()) if (string.Equals(rb.Tag as string, startPage, StringComparison.OrdinalIgnoreCase)) rb.IsChecked = true;
            if (argv.Contains("--convert-demo")) { CmbConvFormat.SelectedIndex = 1; ConvStart_Click(null, null); }
            if (argv.Contains("--convert-sbs")) { foreach (var rb in NavButtons()) if ((rb.Tag as string) == "PageConvert") rb.IsChecked = true; CmbConvFormat.SelectedIndex = 0; if (argv.Contains("--fullscreen") && CmbConvOutput.Items.Count > 1) CmbConvOutput.SelectedIndex = 1; _ = Dispatcher.BeginInvoke(new Action(() => ConvStart_Click(null, null)), System.Windows.Threading.DispatcherPriority.ApplicationIdle); }
            if (argv.Contains("--scroll-end") && startPage != null && FindName(startPage) is ScrollViewer sv)
                Dispatcher.BeginInvoke(new Action(() => sv.ScrollToEnd()), DispatcherPriority.Loaded);
            int scrollArg = Array.IndexOf(argv, "--scroll-to");
            if (scrollArg >= 0 && scrollArg + 1 < argv.Length && double.TryParse(argv[scrollArg + 1], out double off) && startPage != null && FindName(startPage) is ScrollViewer sv2)
                Dispatcher.BeginInvoke(new Action(() => sv2.ScrollToVerticalOffset(off)), DispatcherPriority.ApplicationIdle);
            if (argv.Contains("--convert-head-sim"))
            {
                CmbConvHeadSource.SelectedIndex = 1; ChkConvHead.IsChecked = true;
                Dispatcher.BeginInvoke(new Action(() => PageConvert.ScrollToEnd()), DispatcherPriority.Loaded);
            }
            if (argv.Contains("--gesture-demo")) { CmbSimPose.SelectedIndex = 1; ChkSimTwoHands.IsChecked = true; }
            int simPoseArg = Array.IndexOf(argv, "--sim-pose");
            if (simPoseArg >= 0 && simPoseArg + 1 < argv.Length && int.TryParse(argv[simPoseArg + 1], out int sp)) CmbSimPose.SelectedIndex = sp;
            int holdArg = Array.IndexOf(argv, "--hold"); // demo only: not saved
            if (holdArg >= 0 && holdArg + 1 < argv.Length && double.TryParse(argv[holdArg + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double hold)) _gestures.Settings.HoldTime = hold;
#if HAS_ONNX
            if (argv.Contains("--eyetrack"))
            {
                // test aid: keep the LeiaSR eye tracker running (as 3D does) so its shared camera frames flow, then use them
                _testEyeTracker = new OdySee.Convert.SrEyeTrackerHead();
                Log("eye tracker: " + _testEyeTracker.Status);
                var et = _testEyeTracker;
                var poll = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                poll.Tick += (_, __) => { var h = et.Current; Log($"eye tracker: {et.Updates} updates · head {h} · shared camera live {OdySee.Camera.SrTrackerCamera.IsLive(200)}"); if (et.Updates > 30 && poll.Interval.TotalSeconds < 5) poll.Interval = TimeSpan.FromSeconds(5); };
                poll.Start();
                await Task.Delay(2500); // let the tracker start publishing frames before the camera list is built
            }
#endif
            if (argv.Contains("--hand-sim") || argv.Contains("--hand-model") || argv.Contains("--gesture-demo"))
            {
                foreach (var rb in NavButtons()) if ((rb.Tag as string) == "PageCamera") rb.IsChecked = true;
                CmbHandSource.SelectedIndex = argv.Contains("--hand-model") ? 2 : 1;
                if (argv.Contains("--hand-model")) { CamRescan_Click(null, null); CamStart_Click(null, null); }
            }
            if (argv.Contains("--flyout")) _ = Dispatcher.BeginInvoke(new Action(() => _flyout.ShowNearTray()), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (argv.Contains("--demo-osd"))
            {
                // demo/screenshot aid: keep re-showing the indicator for 20 s
                int n = 0; var demo = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
                demo.Tick += (_, __) => { ShowOsd(65); if (++n > 25) demo.Stop(); };
                demo.Start();
            }

            TxtSr.Text = SrPlatform.IsAvailable
                ? Lang.T("LeiaSR platform found at ") + SrPlatform.InstallDir
                : Lang.T("LeiaSR platform not installed (") + SrPlatform.LoadError + Lang.T("). The 3D flag path still works without it.");

            if (_cfg.StartProxyIfMissing && !HubInstallation.ProxyRunning && HubInstallation.ProxyExe != null)
            {
                try { HubInstallation.StartProxy(); Log("started mtkDeviceProxy.exe (production mode, no args)"); await Task.Delay(1500); }
                catch (Exception ex) { Log("could not start proxy: " + ex.Message); }
            }
            ConnectProxy();
            InitGames();
            RescanDdc_Click(null, null);
            HubReload_Click(null, null);
            _poll.Tick += async (_, __) => await RefreshAsync(quiet: true);
            _poll.Start();
            await RefreshAsync();
        }

        private void OnClosed(object sender, EventArgs e)
        {
            // undo what OdySee switched on for the 3D player: Samsung's weaver and the panel's 3D mode (not a 3D mode the user set)
            try
            {
#if HAS_ONNX
                var pc = _playerConv; _playerConv = null; pc?.Stop();
                var cc = _conv; _conv = null; cc?.Stop();
                (_testEyeTracker as IDisposable)?.Dispose();
#endif
                var w = _samsungWeaver; _samsungWeaver = null;
                if (w != null && !w.HasExited) w.Kill();
                if (_weaveSet3D && _proxy != null) { _weaveSet3D = false; _proxy.Set3DAsync(false).Wait(2500); }
            }
            catch { }
            _poll.Stop();
            _hooks.Dispose();
            _proxy?.Dispose();
            _sr?.Dispose();
            _udp?.Dispose();
            foreach (var m in _monitors) m.Dispose();
            DisposeTray();
            SaveCfg();
        }

        private void ConnectProxy()
        {
            try
            {
                _proxy?.Dispose();
                _proxy = new ProxyClient("OdySeeHub");
                _proxy.MessageReceived += ev => Dispatcher.BeginInvoke(new Action(() => Log("bus <- " + ev.Raw)));
                _proxy.StateChanged += st => Dispatcher.BeginInvoke(new Action(() => ShowState(st)));
                ApplyKeepAlive();
                Log("joined bus RHub2LFD as node 'OdySeeHub'");
            }
            catch (Exception ex) { Log("bus error: " + ex.Message); }
        }

        // ---------------------------------------------------------------- status
        private async Task RefreshAsync(bool quiet = false)
        {
            if (_proxy == null) return;
            bool proxyOk = await _proxy.CheckProxyAsync(800);
            if (!proxyOk)
            {
                RunProxy.Text = Lang.T("not running"); TxtDevice.Text = Lang.T("no proxy");
                ShowState(_proxy.State);
                if (!quiet) Log("proxy not answering; start it on the 3D Display page");
                return;
            }
            RunProxy.Text = Lang.T("ready");
            var dev = await _proxy.CheckDeviceAsync(800);
            if (dev == true) await _proxy.Get3DAsync(800);
            ShowState(_proxy.State);
        }

        private static string F(bool? b, string on = "yes", string off = "no") => b.HasValue ? (b.Value ? on : off) : "?";

        public sealed class ReadinessItem { public string Icon { get; set; } public string Text { get; set; } public System.Windows.Media.Brush Brush { get; set; } }

        private void ShowState(MonitorState s)
        {
            var ok = (System.Windows.Media.Brush)FindResource("Ok");
            var warn = (System.Windows.Media.Brush)FindResource("Warn");
            var muted = (System.Windows.Media.Brush)FindResource("Muted");
            var accent = (System.Windows.Media.Brush)FindResource("Accent");

            if (s.ProxyResponding.HasValue) RunProxy.Text = F(s.ProxyResponding, "ready", "down");
            bool connected = s.DeviceResponding == true;
            TxtDevice.Text = connected ? Lang.T("Connected") : s.DeviceResponding == false ? Lang.T("No USB link") : TxtDevice.Text; TxtDevice.Foreground = connected ? (System.Windows.Media.Brush)FindResource("AccentText") : warn;
            TxtSrc3D.Text = s.Source3DCapable == null ? "?" : s.Source3DCapable.Value ? Lang.T("3D-capable") : Lang.T("Not 3D");
            RunPip.Text = F(s.Pip, "on", "off");
            RunPivot.Text = F(s.Pivot, "portrait", "landscape");
            TxtFw.Text = s.FirmwareUpdatePending == true ? Lang.T("Update pending") : s.FirmwareUpdatePending == false ? Lang.T("Up to date") : "?";
            _last3D = s.ThreeD;

            RunHero3D.Text = s.ThreeD == true ? "ON" : s.ThreeD == false ? "OFF" : "—";
            RunHero3D.Foreground = s.ThreeD == true ? accent : muted;
            HeroFront.Opacity = s.ThreeD == true ? 1 : 0.35;
            Btn3D.Content = s.ThreeD == true ? "Switch to 2D" : "Switch to 3D";
            TxtHeroSub.Text = !connected
                ? Lang.T("The monitor's USB link is not answering. Connect the USB upstream cable and wake the monitor.")
                : s.ThreeD == true ? Lang.T("Lens active. ") + (_cfg.WatchdogKeepAlive ? Lang.T("The watchdog drops back to 2D if OdySee Hub stops.") : Lang.T("Turn on the watchdog to fall back to 2D automatically if the hub stops."))
                : Lang.T("Panel is in 2D. Switch on, use the hotkey, or let automation do it per app.");
            TxtConn.Text = connected ? Lang.T("Connected · USB") : s.ProxyResponding == true ? Lang.T("Proxy ready · monitor not answering") : Lang.T("Proxy not running");
            DotConn.Fill = connected ? accent : s.ProxyResponding == true ? warn : muted;

            var items = new List<ReadinessItem>();
            void Add(bool? good, string okText, string badText)
            {
                if (good == null) items.Add(new ReadinessItem { Icon = "?", Brush = muted, Text = okText + " (unknown)" });
                else items.Add(new ReadinessItem { Icon = good.Value ? "✓" : "!", Brush = good.Value ? ok : warn, Text = good.Value ? okText : badText });
            }
            Add(s.DeviceResponding, Lang.T("Monitor USB link answering"), Lang.T("USB upstream cable missing or monitor in standby"));
            Add(s.Source3DCapable, Lang.T("Current input supports 3D"), Lang.T("Switch to the 3D input at 3840×2160 with FreeSync on and HDR off"));
            Add(s.Pip.HasValue ? !s.Pip : null, Lang.T("PIP / PBP off"), Lang.T("PIP/PBP is on: 3D is blocked"));
            Add(s.Pivot.HasValue ? !s.Pivot : null, Lang.T("Landscape orientation"), Lang.T("Portrait (pivot) blocks 3D"));
            Add(s.FirmwareUpdatePending.HasValue ? !s.FirmwareUpdatePending : null, Lang.T("No firmware update pending"), Lang.T("Firmware update pending: 3D unavailable during updates"));
            Add(PrimaryIsUhd(), Lang.T("Primary display at 3840×2160"), Lang.T("Set the Odyssey as primary display at 3840×2160"));
            LstReadiness.ItemsSource = items;
            UpdateTray(s);
            if (_flyout?.IsVisible == true) _flyout.Refresh();
        }

        // ---------------------------------------------------------------- display mode helpers
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private struct DEVMODE
        {
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra; public int dmFields;
            public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels; public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
            public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
        }
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern bool EnumDisplaySettingsW(string device, int mode, ref DEVMODE dm);

        private static (int w, int h, int hz) PrimaryMode()
        {
            var dm = new DEVMODE { dmSize = (short)System.Runtime.InteropServices.Marshal.SizeOf<DEVMODE>() };
            return EnumDisplaySettingsW(null, -1, ref dm) ? (dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency) : (0, 0, 0);
        }
        private static bool? PrimaryIsUhd() { var m = PrimaryMode(); return m.w == 0 ? null : m.w == 3840 && m.h == 2160; }

        private void ShowEnvironment()
        {
            var m = PrimaryMode();
            TxtMode.Text = m.w == 0 ? Lang.T("display mode ?") : $"{m.w} × {m.h} · {m.hz} Hz";
            var mons = OdySee.Displays.MonitorIdentity.Enumerate();
            var odyssey = mons.FirstOrDefault(x => x.ManufacturerId == "SAM" && (x.FriendlyName ?? "").IndexOf("Odyssey", StringComparison.OrdinalIgnoreCase) >= 0);
            TxtDisplayName.Text = odyssey != null ? odyssey.FriendlyName : "Samsung Odyssey 3D";
            var rt = OdySee.Displays.SrRuntimeLocator.Find();
            TxtRuntimeShort.Text = (rt != null ? "LeiaSR " + (rt.Version ?? "?") : Lang.T("LeiaSR not installed")) + Environment.NewLine +
                                   "OdySee " + typeof(MainWindow).Assembly.GetName().Version?.ToString(3);
            BtnHotkeyHint.Content = Lang.T("Hotkey  ") + (string.IsNullOrWhiteSpace(_cfg.Toggle3DHotkey) ? "none" : _cfg.Toggle3DHotkey.Replace("+", " + "));
        }

        // ---------------------------------------------------------------- explanations ("?" in the title bar)
        private void Help_Click(object sender, RoutedEventArgs e) { _cfg.ShowExplanations = !_cfg.ShowExplanations; SaveCfg(); ApplyExplanations(); }

        private void ApplyExplanations()
        {
            Application.Current.Resources["ExplainVisibility"] = _cfg.ShowExplanations ? Visibility.Visible : Visibility.Collapsed;
            BtnHelp.Foreground = _cfg.ShowExplanations ? (System.Windows.Media.Brush)FindResource("Accent") : (System.Windows.Media.Brush)FindResource("Sub");
            BtnHelp.ToolTip = _cfg.ShowExplanations ? Lang.T("Hide explanations") : Lang.T("Show explanations");
        }

        // ---------------------------------------------------------------- navigation
#if HAS_ONNX
        private OdySee.Convert.SrEyeTrackerHead _testEyeTracker;
#endif

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (!(sender is RadioButton rb) || !(rb.Tag is string page) || PageDashboard == null) return;
            bool settings = SettingsPages.Contains(page);
            if (settings != (NavSettings.Visibility == Visibility.Visible)) SetNavMode(settings);
            foreach (var name in AllPages)
                if (FindName(name) is FrameworkElement fe) fe.Visibility = name == (page == "PageLibrarySetup" ? "PageLibrary" : page) ? Visibility.Visible : Visibility.Collapsed;   // the movie library's set-up is the classic Movies page
            if (page == "PageGlasses") TuneReload_Click(null, null);
            if (page == "PageCamera" && _cams.Count == 0) CamRescan_Click(null, null);
            if (page == "PageConvert" || page == "PageConvertSettings") ConvRefresh();
            OnPageShown(page);
            if (page == "PageDashboard") RefreshHome();
            if (page == "PageGlasses") { GlassesRefresh(); UpdateOdysseyDevice(); }
            if (page == "PagePlayer") PlayerRefresh();
            if (page == "PageLibrary" || page == "PageLibrarySetup") LibraryRefresh();
            if (page == "PageGameSetup") UpdateGameLibState();
            if (page == "PageAccounts") UpdateKeyStates();
        }

        private void Method_Checked(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            _cfg.ControlMethod = RbMethodSr.IsChecked == true ? "sr" : RbMethodBoth.IsChecked == true ? "both" : "flag";
            ChkUseSr.IsChecked = _cfg.ControlMethod != "flag";
            SaveCfg();
        }

        private void AutoStart_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                if (ChkAutoStart.IsChecked == true) k.SetValue("OdySeeHub", "\"" + Environment.ProcessPath + "\" --minimized");
                else k.DeleteValue("OdySeeHub", false);
                Log("start with Windows: " + (ChkAutoStart.IsChecked == true ? "on" : "off"));
            }
            catch (Exception ex) { Log("autostart: " + ex.Message); }
        }

        private void Refresh_Click(object sender, RoutedEventArgs e) => _ = RefreshAsync();

        // ---------------------------------------------------------------- 3D control
        private bool _switching3D;

        private async Task Set3D(bool on, string why)
        {
            if (_switching3D) return;             // a second click while the monitor is still switching would undo the first
            _switching3D = true;
            Btn3D.IsEnabled = false;
            _last3D = on;                         // so the hotkey/tray toggle the right way even before the monitor answers
            try
            {
                string method = _cfg.ControlMethod ?? "flag";
                Log($"3D {(on ? "ON" : "off")} ({why}, method {method})");
                bool hinted = false;
                if (method != "flag" && SrPlatform.IsAvailable)
                {
                    try { _sr ??= new SrPlatform(); if (on) _sr.EnableLens(); else _sr.DisableLens(); hinted = true; }
                    catch (Exception ex) { Log("SR lens hint failed: " + ex.Message + "; falling back to the 3D flag"); }
                }
                else if (method != "flag") Log("SR runtime not installed; using the monitor 3D flag");
                if (!(method == "sr" && hinted) && _proxy != null) // with "sr" the runtime (and Samsung's service) switch the panel
                {
                    var r = await _proxy.Set3DAsync(on);
                    Log("monitor confirmed 3D = " + F(r, "on", "off"));
                }
                // show the new state at once (the regular status poll runs only every 5 s)
                await RefreshAsync(quiet: true);
            }
            finally { _switching3D = false; Btn3D.IsEnabled = true; }
        }

        private void Toggle3D_Click(object sender, RoutedEventArgs e)
        {
            bool on = !(_last3D ?? false);
            if (on && !CheckOdysseyUsb("Switch 3D")) return;
            _ = Set3D(on, sender == null ? "hotkey" : "button");
        }
        private void On3D_Click(object sender, RoutedEventArgs e) { if (CheckOdysseyUsb("Switch 3D")) _ = Set3D(true, "button"); }
        private void Off3D_Click(object sender, RoutedEventArgs e) => _ = Set3D(false, "button");
        private async void Query3D_Click(object sender, RoutedEventArgs e) { var r = await _proxy.Get3DAsync(); Log("3D = " + F(r, "on", "off")); }

        private void KeepAlive_Changed(object sender, RoutedEventArgs e) { if (_loading) return; SaveCfg(); ApplyKeepAlive(); }

        private void ApplyKeepAlive()
        {
            if (_proxy == null) return;
            if (_cfg.WatchdogKeepAlive) { _proxy.SetKeepAlive(_cfg.WatchdogPeriodMs, _cfg.WatchdogTimeoutMs); Log($"watchdog keep-alive every {_cfg.WatchdogPeriodMs} ms"); }
            else _proxy.SetKeepAlive(0);
        }

        private void SendRaw_Click(object sender, RoutedEventArgs e)
        {
            string t = CmbRaw.Text?.Trim(); if (string.IsNullOrEmpty(t)) return;
            Log("bus -> " + t); _proxy?.SendRaw(t);
        }

        private void StartProxy_Click(object sender, RoutedEventArgs e)
        {
            try { var p = HubInstallation.StartProxy(); Log("started mtkDeviceProxy pid " + p.Id); ConnectProxy(); _ = Task.Delay(1500).ContinueWith(_ => Dispatcher.Invoke(() => RefreshAsync())); }
            catch (Exception ex) { Log(ex.Message); }
        }

        private void StopProxy_Click(object sender, RoutedEventArgs e)
        {
            foreach (var p in Process.GetProcessesByName("mtkDeviceProxy")) { try { p.Kill(); } catch { } }
            Log("mtkDeviceProxy stopped");
        }

        // ---------------------------------------------------------------- automation
        private void OnForeground(string process)
        {
            TxtFg.Text = Lang.T("  foreground: ") + process;
            GesturesForeground(process);
            if (!_cfg.Auto3DEnabled || string.IsNullOrEmpty(process) || process == Process.GetCurrentProcess().ProcessName) return;
            bool match = _cfg.Auto3DProcesses.Any(p => string.Equals(p, process, StringComparison.OrdinalIgnoreCase));
            if (match && _last3D != true) _ = Set3D(true, "auto: " + process);
            else if (!match && _cfg.Auto3DTurnOffOtherwise && _last3D == true) _ = Set3D(false, "auto: " + process + " not in list");
        }

        private void AddForeground_Click(object sender, RoutedEventArgs e)
        {
            // The foreground app is this window while clicking, so wait 3 s for the user to switch.
            Log("switch to the target app within 3 s…");
            _ = Task.Delay(3000).ContinueWith(_ => Dispatcher.Invoke(() =>
            {
                var p = Win32Hooks.CurrentForegroundProcess();
                if (p == null || p == Process.GetCurrentProcess().ProcessName) { Log("no other app in front"); return; }
                if (!_cfg.Auto3DProcesses.Contains(p, StringComparer.OrdinalIgnoreCase)) _cfg.Auto3DProcesses.Add(p);
                TxtAutoProcs.Text = string.Join(Environment.NewLine, _cfg.Auto3DProcesses);
                SaveCfg(); Log("auto-3D: added " + p);
            }));
        }

        private void ApplyHotkey_Click(object sender, RoutedEventArgs e)
        {
            _cfg.Toggle3DHotkey = TxtHotkey.Text.Trim();
            bool ok = _hooks.SetHotkey(_cfg.Toggle3DHotkey);
            TxtHotkeyState.Text = ok ? Lang.T("registered") : Lang.T("could not register (taken or invalid)");
            SaveCfg();
        }

        private void Cfg_Changed(object sender, RoutedEventArgs e) { if (!_loading) SaveCfg(); }

        private void SaveCfg()
        {
            _cfg.WatchdogKeepAlive = ChkKeepAlive.IsChecked == true;
            if (int.TryParse(TxtWdPeriod.Text, out int p) && p >= 250) _cfg.WatchdogPeriodMs = p;
            if (int.TryParse(TxtWdTimeout.Text, out int t) && t >= 500) _cfg.WatchdogTimeoutMs = t;
            _cfg.UseSrLensHint = ChkUseSr.IsChecked == true;
            _cfg.StartProxyIfMissing = ChkAutoProxy.IsChecked == true;
            _cfg.Auto3DEnabled = ChkAuto3D.IsChecked == true;
            _cfg.Auto3DTurnOffOtherwise = ChkAutoOff.IsChecked == true;
            _cfg.Auto3DProcesses = TxtAutoProcs.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                                    .Select(s => s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s).Distinct().ToList();
            _cfg.DdcMonitorIndex = CmbMonitor.SelectedIndex;
            try { _cfg.Save(); } catch (Exception ex) { Log("save failed: " + ex.Message); }
        }

        // ---------------------------------------------------------------- DDC/CI
        private static readonly (byte code, string label)[] DdcControls =
        {
            (Vcp.Contrast, Lang.T("Contrast")), (Vcp.RedGain, Lang.T("Red gain")),
            (Vcp.GreenGain, Lang.T("Green gain")), (Vcp.BlueGain, Lang.T("Blue gain")),
        };

        private void RescanDdc_Click(object sender, RoutedEventArgs e)
        {
            foreach (var m in _monitors) m.Dispose();
            _monitors = DdcMonitor.Enumerate();
            CmbMonitor.ItemsSource = _monitors.Select(m => m.ToString()).ToList();
            int idx = _cfg.DdcMonitorIndex >= 0 && _cfg.DdcMonitorIndex < _monitors.Count ? _cfg.DdcMonitorIndex : (_monitors.Count > 0 ? 0 : -1);
            CmbMonitor.SelectedIndex = idx;
        }

        private void Monitor_Changed(object sender, SelectionChangedEventArgs e)
        {
            _mon = CmbMonitor.SelectedIndex >= 0 ? _monitors[CmbMonitor.SelectedIndex] : null;
            BuildDdcPanel();
            if (!_loading) SaveCfg();
        }

        private void BuildDdcPanel()
        {
            DdcPanel.Children.Clear(); TxtCaps.Text = "";
            if (_mon == null) return;
            Capabilities caps = null;
            try { caps = _mon.GetCapabilities(); TxtCaps.Text = caps.Raw; }
            catch (Exception ex) { TxtCaps.Text = Lang.T("capabilities unavailable: ") + ex.Message + Lang.T(" (enable DDC/CI in the monitor OSD)"); }

            foreach (var (code, label) in DdcControls)
            {
                if (caps != null && caps.VcpCodes.Count > 0 && !caps.VcpCodes.ContainsKey(code)) continue;
                if (!_mon.TryGet(code, out var v)) continue;
                var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                var name = new TextBlock { Text = label, Width = 120 };
                var val = new TextBlock { Text = v.Current.ToString(), Width = 40, TextAlignment = TextAlignment.Right };
                DockPanel.SetDock(name, Dock.Left); DockPanel.SetDock(val, Dock.Right);
                var s = new Slider { Minimum = 0, Maximum = Math.Max(1, v.Maximum), Value = v.Current, IsSnapToTickEnabled = true, TickFrequency = 1, Margin = new Thickness(8, 0, 8, 0) };
                var mon = _mon; byte c = code;
                s.ValueChanged += (_, a) => val.Text = ((int)a.NewValue).ToString();
                s.PreviewMouseUp += (_, __) => { try { mon.Set(c, (uint)s.Value); Log($"DDC 0x{c:X2} = {(uint)s.Value}"); } catch (Exception ex) { Log(ex.Message); } };
                row.Children.Add(name); row.Children.Add(val); row.Children.Add(s);
                DdcPanel.Children.Add(row);
            }

            AddDiscrete(caps, Vcp.InputSource, Lang.T("Input source"), new Dictionary<byte, string> { { 0x0F, "DisplayPort 1" }, { 0x10, "DisplayPort 2" }, { 0x11, "HDMI 1" }, { 0x12, "HDMI 2" }, { 0x1B, "USB-C" } });
            AddDiscrete(caps, Vcp.ColorPreset, Lang.T("Color preset"), new Dictionary<byte, string> { { 0x05, "6500K" }, { 0x08, "9300K" }, { 0x0B, Lang.T("User 1") }, { 0x0C, Lang.T("User 2") } });
            AddDiscrete(caps, Vcp.PowerMode, Lang.T("Power"), new Dictionary<byte, string> { { 0x01, Lang.T("On") }, { 0x04, Lang.T("Off (DPM)") }, { 0x05, Lang.T("Off (hard)") } });
            if (DdcPanel.Children.Count == 0)
                DdcPanel.Children.Add(new TextBlock
                {
                    Text = Lang.T("This monitor does not answer DDC/CI. On the Odyssey 3D, enable DDC/CI in the OSD (System menu). Other TVs and monitors may not support it at all."),
                    TextWrapping = TextWrapping.Wrap, Foreground = (System.Windows.Media.Brush)FindResource("Muted"), FontSize = 15,
                });
        }

        private void AddDiscrete(Capabilities caps, byte code, string label, Dictionary<byte, string> names)
        {
            List<byte> values = null;
            if (caps != null && caps.VcpCodes.TryGetValue(code, out var vs) && vs.Count > 0) values = vs;
            else if (caps != null && caps.VcpCodes.Count > 0) return;
            if (caps == null && !_mon.TryGet(code, out _)) return; // monitor does not answer DDC/CI for this code
            values ??= names.Keys.ToList();
            _mon.TryGet(code, out var cur);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
            row.Children.Add(new TextBlock { Text = label, Width = 120 });
            var cb = new ComboBox { Width = 220 };
            foreach (var b in values) cb.Items.Add(new ComboBoxItem { Content = (names.TryGetValue(b, out var n) ? n : "0x" + b.ToString("X2")) + $"  (0x{b:X2})", Tag = b });
            if (cur != null) foreach (ComboBoxItem it in cb.Items) if ((byte)it.Tag == (byte)(cur.Current & 0xFF)) cb.SelectedItem = it;
            var mon = _mon;
            cb.SelectionChanged += (_, __) =>
            {
                if (cb.SelectedItem is ComboBoxItem it)
                {
                    if (code == Vcp.PowerMode && (byte)it.Tag != 1 && MessageBox.Show(Lang.T("Turn the monitor off via DDC/CI?"), "OdySee", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                    try { mon.Set(code, (byte)it.Tag); Log($"DDC 0x{code:X2} = 0x{(byte)it.Tag:X2}"); } catch (Exception ex) { Log(ex.Message); }
                }
            };
            row.Children.Add(cb);
            DdcPanel.Children.Add(row);
        }

        private void ReadAllDdc_Click(object sender, RoutedEventArgs e)
        {
            if (_mon == null) return;
            try
            {
                foreach (var code in _mon.GetCapabilities().VcpCodes.Keys)
                    Log(_mon.TryGet(code, out var v) ? "DDC " + v : $"DDC 0x{code:X2} {Vcp.Name(code)}: no reply");
            }
            catch (Exception ex) { Log(ex.Message); }
        }

        // ---------------------------------------------------------------- official Hub settings
        private void HubReload_Click(object sender, RoutedEventArgs e)
        {
            TxtHubFile.Text = "  " + HubSettingsFile;
            TxtHubJson.Text = File.Exists(HubSettingsFile) ? File.ReadAllText(HubSettingsFile)
                : "// SettingsInfo.json does not exist yet (the official UI creates it on first run).\n// Defaults recovered from the UI binary:\n" +
                  "{\n  \"CursorType\": 0,\n  \"IsConvertVideoTo3D\": 1,\n  \"IsAutoGameScan\": 1,\n  \"IsAutoRun\": 1,\n  \"IsAutoConvert\": 0,\n  \"IsStandardVideo\": 1,\n" +
                  "  \"CurrOverlayKey\": \"Ctrl+Shift+1\",\n  \"Curr3DModeKey\": \"Ctrl+Shift+2\",\n  \"Curr3DDepthNegKey\": \"Ctrl+Shift+3\",\n  \"Curr3DDepthPosKey\": \"Ctrl+Shift+4\",\n" +
                  "  \"Curr3DPopoutNegKey\": \"Ctrl+Shift+5\",\n  \"Curr3DPopoutPosKey\": \"Ctrl+Shift+6\",\n  \"Language\": \"en-US\"\n}";
        }

        private void HubSave_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var txt = TxtHubJson.Text;
                if (txt.TrimStart().StartsWith("//")) txt = string.Join("\n", txt.Split('\n').Where(l => !l.TrimStart().StartsWith("//")));
                System.Text.Json.JsonDocument.Parse(txt); // validate
                Directory.CreateDirectory(Path.GetDirectoryName(HubSettingsFile));
                if (File.Exists(HubSettingsFile)) File.Copy(HubSettingsFile, HubSettingsFile + ".bak", true);
                File.WriteAllText(HubSettingsFile, txt);
                Log("saved " + HubSettingsFile + " (backup .bak)");
            }
            catch (Exception ex) { Log("not saved: " + ex.Message); }
        }

        private void HubPush_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(string.Join("\n", TxtHubJson.Text.Split('\n').Where(l => !l.TrimStart().StartsWith("//"))));
                var r = doc.RootElement;
                string S(string k, string d) => r.TryGetProperty(k, out var v) ? v.ToString() : d;
                bool B(string k, bool d) => r.TryGetProperty(k, out var v) ? v.ToString() == "1" || v.ToString().Equals("true", StringComparison.OrdinalIgnoreCase) : d;
                var s = new HubSettings
                {
                    OverlayKey = S("CurrOverlayKey", "Ctrl+Shift+1"), ThreeDModeKey = S("Curr3DModeKey", "Ctrl+Shift+2"),
                    DepthMinusKey = S("Curr3DDepthNegKey", "Ctrl+Shift+3"), DepthPlusKey = S("Curr3DDepthPosKey", "Ctrl+Shift+4"),
                    PopoutMinusKey = S("Curr3DPopoutNegKey", "Ctrl+Shift+5"), PopoutPlusKey = S("Curr3DPopoutPosKey", "Ctrl+Shift+6"),
                    Language = S("Language", "en-US"), CursorType = int.TryParse(S("CursorType", "0"), out var ct) ? ct : 0,
                    ConvertVideoTo3D = B("IsConvertVideoTo3D", true), AutoGameScan = B("IsAutoGameScan", true), AutoRun = B("IsAutoRun", true),
                    AutoConvert = B("IsAutoConvert", false), StandardVideo = B("IsStandardVideo", true),
                };
                using var pipe = new HubPipeClient(1500);
                pipe.ApplySettings(s);
                Log("sent OH/4/11/" + s.ToPayload());
            }
            catch (TimeoutException) { Log("service pipe not available (is Odyssey3DHubService running and the official UI closed?)"); }
            catch (Exception ex) { Log("push failed: " + ex.Message); }
        }

        private void HubFolder_Click(object sender, RoutedEventArgs e)
        {
            if (Directory.Exists(HubInstallation.UserDataDir)) Process.Start("explorer.exe", HubInstallation.UserDataDir);
        }

        // ---------------------------------------------------------------- log
        private void Udp_Changed(object sender, RoutedEventArgs e)
        {
            _udp?.Dispose(); _udp = null;
            if (ChkUdp.IsChecked == true)
            {
                try { _udp = new UdpTraceListener(); _udp.Line += (ts, l) => Dispatcher.BeginInvoke(new Action(() => Log("udp  " + l))); }
                catch (Exception ex) { Log("udp listener: " + ex.Message); }
            }
        }

        private void ClearLog_Click(object sender, RoutedEventArgs e) => TxtLog.Clear();

        private void Log(string s)
        {
            string line = $"{DateTime.Now:HH:mm:ss.fff}  {s}{Environment.NewLine}";
            TxtLog.AppendText(line);
            try
            {
                // also on disk (%LOCALAPPDATA%\OdySee\hub.log, restarted when > 2 MB) for diagnostics without the window
                string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee");
                string file = System.IO.Path.Combine(dir, "hub.log");
                System.IO.Directory.CreateDirectory(dir);
                if (System.IO.File.Exists(file) && new System.IO.FileInfo(file).Length > 2_000_000) System.IO.File.Delete(file);
                System.IO.File.AppendAllText(file, line);
            }
            catch { }
            if (TxtLog.LineCount > 3000) TxtLog.Text = TxtLog.Text[^60000..];
            TxtLog.ScrollToEnd();
        }
    }
}



