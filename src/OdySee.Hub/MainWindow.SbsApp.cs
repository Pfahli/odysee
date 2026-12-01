using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace OdySee.HubApp
{
    /// <summary>
    /// SBS for one app: while a chosen program (Firefox …) is full screen on the Odyssey and in front, its side-by-side picture
    /// is woven (screen capture of that monitor + click-through weave on top, no depth AI). Leave full screen or switch apps and
    /// the weave stops and the monitor goes back to 2D; other windows are never touched.
    /// </summary>
    public partial class MainWindow
    {
        private readonly DispatcherTimer _sbsAppTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        private readonly Dictionary<string, bool> _odysseyDevices = new(StringComparer.OrdinalIgnoreCase);
#if HAS_ONNX
        private OdySee.Convert.StereoConverter _sbsAppConv;
#endif
        private string _sbsAppName;
        /// <summary>App whose weave was switched off in the 3D panel: not restarted until it leaves full screen / the front.</summary>
        private string _sbsAppPaused;
        private bool _sbsAppTurned3DOn, _sbsAppSwap;
        private int _sbsWantTicks, _sbsStopTicks;

        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out SbsRect r);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr mon, ref SbsMonitorInfo mi);
        [StructLayout(LayoutKind.Sequential)] private struct SbsRect { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SbsMonitorInfo { public int cbSize; public SbsRect rcMonitor, rcWork; public uint dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice; }

        private void InitSbsApp()
        {
            ChkSbsApp.IsChecked = _cfg.SbsAppsEnabled;
            TxtSbsApps.Text = string.Join(", ", _cfg.SbsApps);
            _sbsAppTimer.Tick += (_, __) => SbsAppTick();
            if (_cfg.SbsAppsEnabled) _sbsAppTimer.Start();
            ShowSbsAppState();
        }

        private void SbsAppCfg_Changed(object sender, RoutedEventArgs e)
        {
            _cfg.SbsAppsEnabled = ChkSbsApp.IsChecked == true;
            _cfg.SbsApps = TxtSbsApps.Text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(n => n.Trim().EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n.Trim()[..^4] : n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            SaveCfg();
            if (_cfg.SbsAppsEnabled) _sbsAppTimer.Start(); else { _sbsAppTimer.Stop(); StopSbsApp("turned off"); }
            ShowSbsAppState();
        }

        private void SbsAppAdd_Click(object sender, RoutedEventArgs e)
        {
            TxtSbsAppState.Text = Lang.T("Switch to the app now (3 s) …");
            _ = Task.Delay(3000).ContinueWith(_ => Dispatcher.BeginInvoke(new Action(() =>
            {
                var p = Win32Hooks.CurrentForegroundProcess();
                if (string.IsNullOrEmpty(p) || p == Process.GetCurrentProcess().ProcessName) { TxtSbsAppState.Text = Lang.T("No other app was in front."); return; }
                if (!_cfg.SbsApps.Contains(p, StringComparer.OrdinalIgnoreCase)) _cfg.SbsApps.Add(p);
                TxtSbsApps.Text = string.Join(", ", _cfg.SbsApps);
                SaveCfg(); Log("SBS for one app: added " + p);
                ShowSbsAppState();
            })));
        }

        private void ShowSbsAppState()
        {
            if (TxtSbsAppState == null) return;
            TxtSbsAppState.Text = _sbsAppName != null ? string.Format(Lang.T("Showing {0} in 3D (left | right picture, full screen on the Odyssey)."), _sbsAppName)
                : _cfg.SbsAppsEnabled ? (_cfg.SbsApps.Count == 0 ? Lang.T("Add an app first.") : Lang.T("Waiting: put ") + string.Join(" / ", _cfg.SbsApps) + Lang.T(" in full screen on the Odyssey (F11 or the video's full-screen button)."))
                : Lang.T("Off.");
        }

        /// <summary>Is <paramref name="hwnd"/> covering a whole Odyssey 3D monitor? Returns that monitor's device name.</summary>
        private string FullScreenOdyssey(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return null;
            var mi = new SbsMonitorInfo { cbSize = Marshal.SizeOf<SbsMonitorInfo>() };
            IntPtr mon = MonitorFromWindow(hwnd, 2 /*NEAREST*/);
            if (mon == IntPtr.Zero || !GetMonitorInfoW(mon, ref mi)) return null;
            var m = mi.rcMonitor;
            if (r.L > m.L || r.T > m.T || r.R < m.R || r.B < m.B) return null;
            if (!_odysseyDevices.TryGetValue(mi.szDevice, out bool ody)) _odysseyDevices[mi.szDevice] = ody = IsOdyssey3D(mi.szDevice);
            return ody ? mi.szDevice : null;
        }

        private void SbsAppTick()
        {
            IntPtr fg = GetForegroundWindow();
            GetWindowThreadProcessId(fg, out uint pid);
            if (pid == (uint)Environment.ProcessId) return;   // our own 3D panel / window in front: keep the current state
            string name = null;
            try { name = Process.GetProcessById((int)pid).ProcessName; } catch { }
            bool listed = name != null && _cfg.SbsApps.Contains(name, StringComparer.OrdinalIgnoreCase);
            string device = listed ? FullScreenOdyssey(fg) : null;
#if HAS_ONNX
            bool busy = _conv != null || _playerConv != null || _gameConv != null;   // another 3D mode already owns the Odyssey
#else
            bool busy = true;
#endif
            if (_sbsAppPaused != null && device == null) _sbsAppPaused = null;   // left full screen: the next full screen weaves again
            bool want = device != null && !busy && _sbsAppPaused == null;
            if (_sbsAppName == null)
            {
                _sbsWantTicks = want ? _sbsWantTicks + 1 : 0;
                if (_sbsWantTicks >= 2) { _sbsWantTicks = 0; StartSbsApp(name, device); }   // 1 s: not while a window is just being resized
            }
            else
            {
                _sbsStopTicks = want ? 0 : _sbsStopTicks + 1;
                if (_sbsStopTicks >= 2) { _sbsStopTicks = 0; StopSbsApp(name == null ? "app closed" : listed ? "not full screen any more" : "another app in front"); }
            }
        }

        private void StartSbsApp(string app, string device)
        {
#if HAS_ONNX
            if (OdySee.Displays.OdysseyUsb.Connected() == false) { Log("SBS for one app: the Odyssey's USB cable is not connected (no eye tracking)"); }
            var opt = new OdySee.Convert.ConverterOptions { Input = OdySee.Convert.StereoInput.SideBySide, SourceMonitor = device, OutputMonitor = device, ClickThrough = true };
            if (!PrepareOwnWeave(opt, "SBS for one app")) { Log("SBS for one app: the LeiaSR weaver is not available"); _cfg.SbsAppsEnabled = false; ChkSbsApp.IsChecked = false; _sbsAppTimer.Stop(); ShowSbsAppState(); return; }
            var conv = new OdySee.Convert.StereoConverter(opt);
            conv.Settings.Output = OdySee.Convert.StereoOutput.SideBySide;
            conv.Settings.DrawCursor = false;
            conv.Settings.SwapEyes = _sbsAppSwap;
            conv.Failed += ex => Dispatcher.BeginInvoke(new Action(() => { Log("SBS for one app: " + ex.Message); StopSbsApp("error"); }));
            _sbsAppConv = conv; _sbsAppName = app;
            conv.Start();
            if (_last3D != true) { _sbsAppTurned3DOn = true; _ = Set3D(true, "SBS for one app: " + app); }
            Log($"SBS for one app: weaving {app} (full screen on {device})");
            ShowSbsAppState();
#endif
        }

        private void StopSbsApp(string why)
        {
#if HAS_ONNX
            var c = _sbsAppConv; _sbsAppConv = null;
            if (c == null) { _sbsAppName = null; return; }
            Task.Run(() => c.Stop());
            if (_conv == null && _playerConv == null && _gameConv == null) StopOdysseyWeave();
            if (_sbsAppTurned3DOn) { _sbsAppTurned3DOn = false; _ = Set3D(false, "SBS for one app: " + why); }
            Log($"SBS for one app: stopped ({_sbsAppName}: {why})");
            _sbsAppName = null;
            ShowSbsAppState();
#endif
        }
    }
}
