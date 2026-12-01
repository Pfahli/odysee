using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using OdySee.Games.Layer;

namespace OdySee.HubApp
{
    /// <summary>The in-game 3D settings panel: a user-defined hotkey opens it for the game in front (OdySee layer inside).</summary>
    public partial class MainWindow
    {
        private const int HotkeyGamePanel = 0x0C02;
        private GamePanel _gamePanel;
        /// <summary>The running Geo-11 game session (its folder holds Geo-11's ini files) and the key bridge for its depth.</summary>
        private OdySee.Games.GameSession _geo11Session;
        private OdySee.Games.GameSession _currentSession;   // the game session running now (any layer), for the panel
        private Geo11Keys _geo11Keys;

        private Geo11Keys Geo11KeysNow()
        {
            var ctx = _geo11Session?.Context;
            string exe = ctx?.Geo11TargetExe ?? ctx?.GameExe;
            if (exe == null) return null;
            return _geo11Keys ??= new Geo11Keys(Path.GetDirectoryName(exe));
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

        private int _hotkeyRetries;
        private string GamePanelHotkeyText => string.IsNullOrWhiteSpace(_cfg.GamePanelHotkey) ? Lang.T("(no hotkey set)") : _cfg.GamePanelHotkey.Replace("+", " + ");

        private void InitGamePanel()
        {
            TxtGamePanelHotkey.Text = _cfg.GamePanelHotkey;
            _hooks.HotkeyIdPressed += id => { if (id == HotkeyGamePanel) Dispatcher.BeginInvoke(new Action(ToggleGamePanel)); };
            RegisterGamePanelHotkey();
        }

        private bool RegisterGamePanelHotkey()
        {
            bool ok = _hooks.SetHotkey(HotkeyGamePanel, _cfg.GamePanelHotkey, allowRepeat: false);
            _hooks.WatchKey(HotkeyGamePanel, _cfg.GamePanelHotkey);   // also through the keyboard hook while a game runs (GTA V blocks registered hotkeys)
            if (!ok && _hotkeyRetries < 24)
            {
                // taken right now (often by the previous OdySee instance that is still closing): again in 5 s, for two minutes
                _hotkeyRetries++;
                var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                t.Tick += (_, _) => { t.Stop(); if (RegisterGamePanelHotkey()) { Log("in-game panel: hotkey " + GamePanelHotkeyText + " registered (retry " + _hotkeyRetries + ")"); _hotkeyRetries = 0; } };
                t.Start();
            }
            TxtGamePanelHint.Text = ok
                ? $"In the game: {GamePanelHotkeyText} opens OdySee's 3D settings (3D on/off, depth, convergence, eyes, ReShade shader settings)."
                : $"{GamePanelHotkeyText} could not be registered (taken by another app or not a valid combination): choose another one.";
            if (!ok) Log("in-game panel: hotkey " + GamePanelHotkeyText + " could not be registered");
            return ok;
        }

        private void ApplyGamePanelHotkey_Click(object sender, RoutedEventArgs e)
        {
            _cfg.GamePanelHotkey = TxtGamePanelHotkey.Text.Trim();
            if (RegisterGamePanelHotkey()) Log("in-game panel hotkey: " + GamePanelHotkeyText);
            SaveCfg();
        }

        private void ToggleGamePanel()
        {
            IntPtr fg = GetForegroundWindow();
            GetWindowThreadProcessId(fg, out uint pid);
            bool panelInFront = _gamePanel != null && _gamePanel.IsVisible && (_gamePanel.IsActive || _gamePanel.OverGame);   // over a full-screen game it never has the focus
            if (panelInFront) { _gamePanel.Close(); return; }

            // the game in front, else any running game with the layer (e.g. the panel was opened from the Hub)
            var link = LayerLink.Find((int)pid);
            var convSource = link == null ? ConverterSourceNow() : null;
            if (_gamePanel == null || !_gamePanel.IsLoaded)
            {
                _gamePanel = new GamePanel { Log = Log, SetDisplay3D = on => Set3D(on, "in-game panel") };
                _gamePanel.StartConversion = sbs => StartConversionFromPanel(sbs);
                _gamePanel.OpenConversionSettings = () => { ShowFromTray(); NavigateTo("PageConvert"); };
                _gamePanel.Closed += (_, __) => _gamePanel = null;
            }
            if (link == null && convSource == null && Wiz3dGameNow(pid, fg) is (string dir, string exe, IntPtr win))
            {
                // a wiz3D session (no OdySee layer in the game): wiz3D's own settings
                var entry = OdySee.Games.Pipelines.Wiz3d.Find(new OdySee.Games.Library.InstalledGame { Title = System.IO.Path.GetFileNameWithoutExtension(exe) }, System.IO.Path.Combine(dir, exe));
                Log("in-game panel: wiz3D settings for " + exe);
                _gamePanel.ShowForWiz3d(dir, exe, entry?.Profile, win, GamePanelHotkeyText);
                return;
            }
            if (link == null && convSource == null)
            {
                // Leia SR built into the game (OpenCiM): the game in front, or the running session's game
                string fexe = ImagePath((int)pid);
                var bctx = _currentSession?.Context;
                bool builtIn = OdySee.Games.Pipelines.BuiltInStereo.Supports(null, fexe) || bctx?.Mode.Type == OdySee.Games.Profiles.StereoModeType.BuiltIn;
                if (builtIn)
                {
                    string bname = bctx?.Mode.Type == OdySee.Games.Profiles.StereoModeType.BuiltIn ? bctx.Game?.Title ?? "OpenCiM" : "OpenCiM";
                    Log("in-game panel: " + bname + " has its own 3D options (built-in Leia SR)");
                    _gamePanel.ShowForBuiltIn(bname, Lang.T("Settings > Graphics > Stereo 3D"), fg, GamePanelHotkeyText);
                    return;
                }
            }
            if (link == null && convSource == null && _currentSession?.Context is { } wctx && wctx.Mode.Type is OdySee.Games.Profiles.StereoModeType.Vk3d or OdySee.Games.Profiles.StereoModeType.Ogl3d or OdySee.Games.Profiles.StereoModeType.Dx12_3d)
            {
                // VK3D / OGL3D / DX12_3D weave themselves: their own keys, sent to the game
                string wname = wctx.Mode.Type switch { OdySee.Games.Profiles.StereoModeType.Vk3d => "VK3D", OdySee.Games.Profiles.StereoModeType.Ogl3d => "OGL3D", _ => "DX12_3D" };
                IntPtr wwin = fg;
                try { foreach (var p in System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(wctx.GameExe))) using (p) if (p.MainWindowHandle != IntPtr.Zero) wwin = p.MainWindowHandle; } catch { }
                Log("in-game panel: " + wname + " settings for " + Path.GetFileName(wctx.GameExe));
                _gamePanel.ShowForWrapper(wname, wctx.Game?.Title ?? Path.GetFileNameWithoutExtension(wctx.GameExe), wwin, GamePanelHotkeyText);
                return;
            }
            if (link == null && convSource == null && Geo11KeysNow() is Geo11Keys geoKeys)
            {
                // Geo-11 woven by SRWeave (a 32-bit game: OdySee's layer is not inside): depth and convergence through the key bindings
                var ctx = _geo11Session.Context;
                string gexe = ctx.Geo11TargetExe ?? ctx.GameExe;
                IntPtr gwin = fg;
                try { foreach (var p in System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(gexe))) using (p) if (p.MainWindowHandle != IntPtr.Zero && p.Id != pid) gwin = p.MainWindowHandle; } catch { }
                Log("in-game panel: Geo-11 settings for " + Path.GetFileName(gexe) + " (woven by SRWeave)");
                _gamePanel.Geo11 = geoKeys;
                _gamePanel.ShowForGeo11(ctx.Game?.Title ?? Path.GetFileNameWithoutExtension(gexe), gwin, GamePanelHotkeyText);
                return;
            }
            if (link == null && convSource == null) { Log("in-game panel: no 3D game in front (pid " + pid + "): offering 3D Conversion"); _gamePanel.ShowOffer(fg, GamePanelHotkeyText); return; }   // nothing in 3D: offer 2D -> 3D
            if (convSource != null) { _gamePanel.ShowForConverter(convSource, fg, GamePanelHotkeyText); return; }
            if (link.Pid != pid)
            {
                // the game is not in front: put the panel on the game's monitor anyway
                try { fg = System.Diagnostics.Process.GetProcessById(link.Pid).MainWindowHandle; } catch { }
            }
            _gamePanel.Geo11 = Geo11KeysNow();
            _gamePanel.ShowFor(link, fg, GamePanelHotkeyText);
        }

        /// <summary>
        /// The game running with wiz3D: the program in front if wiz3D sits in its folder, else the game of the running wiz3D session.
        /// (folder, exe name, its window) or null.
        /// </summary>
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, System.Text.StringBuilder name, ref int size);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

        /// <summary>A process's exe path with only PROCESS_QUERY_LIMITED_INFORMATION (games like GTA V refuse the memory read MainModule needs).</summary>
        private static string ImagePath(int pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero) return null;
            try { var sb = new System.Text.StringBuilder(1024); int n = sb.Capacity; return QueryFullProcessImageNameW(h, 0, sb, ref n) ? sb.ToString(0, n) : null; }
            finally { CloseHandle(h); }
        }

        private static (string, string, IntPtr)? Wiz3dGameNow(uint pid, IntPtr fg)
        {
            static (string, string, IntPtr)? Of(System.Diagnostics.Process p)
            {
                try
                {
                    string path = ImagePath(p.Id); string dir = path != null ? System.IO.Path.GetDirectoryName(path) : null;
                    return OdySee.Games.Pipelines.Wiz3dProfile.IsWiz3dFolder(dir) ? (dir, System.IO.Path.GetFileName(path), p.MainWindowHandle) : null;
                }
                catch { return null; }
            }
            try { using var front = System.Diagnostics.Process.GetProcessById((int)pid); if (Of(front) is var f && f != null) return (f.Value.Item1, f.Value.Item2, fg); } catch { }
            foreach (var p in System.Diagnostics.Process.GetProcesses())
                using (p) if (p.MainWindowHandle != IntPtr.Zero && Of(p) is var r && r != null) return r;
            return null;
        }

        /// <summary>The panel's view of whatever OdySee itself is weaving right now (no game layer), or null.</summary>
        private ConverterPanelSource ConverterSourceNow()
        {
#if HAS_ONNX
            string Stats(OdySee.Convert.StereoConverter c) =>
                (c.Stats.OutputFps > 0 ? $"{c.Stats.OutputFps:0} fps" : Lang.T("starting")) + (string.IsNullOrEmpty(c.Stats.Weaver) ? "" : " · " + c.Stats.Weaver) + (_last3D == true ? Lang.T(" · monitor 3D") : Lang.T(" · monitor 2D"));

            // SBS sources (the picture already carries its depth): 3D off = stop weaving and the monitor to 2D
            if (_sbsAppConv != null || _sbsAppPaused != null)
            {
                string app = _sbsAppName ?? _sbsAppPaused;
                return new ConverterPanelSource
                {
                    Title = "SBS · " + app, Head = "",
                    Status = () => _sbsAppConv != null ? Lang.T("Left | right picture in 3D while full screen · ") + Stats(_sbsAppConv) : Lang.T("3D off: the side-by-side picture is shown as it is"),
                    Get3D = () => _sbsAppConv != null,
                    Set3D = on => { if (on) { _sbsAppPaused = null; } else { _sbsAppPaused = _sbsAppName; StopSbsApp("3D off in the panel"); _ = Set3D(false, "3D panel"); } },
                    GetSwap = () => _sbsAppConv?.Settings.SwapEyes ?? _sbsAppSwap,
                    SetSwap = s => { _sbsAppSwap = s; if (_sbsAppConv != null) _sbsAppConv.Settings.SwapEyes = s; },
                };
            }
            if (_gameConv != null)
            {
                var g = _gameConv;
                return new ConverterPanelSource
                {
                    Title = Lang.T("Game (side by side)"), Head = "",
                    Status = () => Lang.T("Geo-11's left | right picture, shown in 3D by OdySee · ") + Stats(g),
                    Get3D = () => _gameConv != null,
                    Set3D = on => { if (!on) { StopGameWeave(); _ = Set3D(false, "3D panel"); } else { StartGameWeave(); _ = Set3D(true, "3D panel"); } },
                    GetSwap = () => g.Settings.SwapEyes,
                    SetSwap = s => { if (g.Settings.SwapEyes != s) ToggleGameSwap(); },
                };
            }
            // depth AI (2D -> 3D page, 3D player): the 2D -> 3D page's effect settings, so page and panel stay in step
            var c = _conv ?? _playerConv;
            if (c == null) return LibrarySourceNow();
            bool player = _conv == null;
            return new ConverterPanelSource
            {
                Title = player ? Lang.T("3D player") : "3D Conversion", Head = player ? Lang.T("DEPTH · 3D PLAYER") : Lang.T("DEPTH · 3D CONVERSION"),
                Status = () => (_convFlat ? Lang.T("3D off (flat picture) · ") : "") + Stats(c),
                Get3D = () => !_convFlat,
                Set3D = on =>
                {
                    _convFlat = !on;
                    if (on) ConvApplyLive(); else { if (_conv != null) _conv.Settings.Strength = 0; if (_playerConv != null) _playerConv.Settings.Strength = 0; }
                    _ = Set3D(on, "3D panel");
                },
                GetSwap = () => ChkConvSwap.IsChecked == true,
                SetSwap = s => ChkConvSwap.IsChecked = s,
                GetDepth = () => (SldConvStrength.Value, SldConvConvergence.Value),
                SetDepth = (s, v) => { SldConvStrength.Value = s; SldConvConvergence.Value = v; if (_convFlat) { if (_conv != null) _conv.Settings.Strength = 0; if (_playerConv != null) _playerConv.Settings.Strength = 0; } },
            };
#else
            return LibrarySourceNow();
#endif
        }

        /// <summary>The 3D library (start page, Movies, Games) as the 3D panel's source: its depth and screen plane, 3D on / off.</summary>
        private ConverterPanelSource LibrarySourceNow()
        {
            var v = _v3?.View; var o = _v3?.Opt;
            if (v == null || o == null) return null;
            return new ConverterPanelSource
            {
                Title = Lang.T("3D library"), Head = Lang.T("DEPTH · LIBRARY"), HasSwap = false,
                Status = () => o.Flat ? Lang.T("3D off (flat)") : Lang.T("3D on"),
                Get3D = () => !o.Flat,
                Set3D = on => v.Set3D(on),
                GetDepth = () => (SldLibDepth.Value, SldLibConv.Value),
                SetDepth = (d, cv) => { SldLibDepth.Value = d; SldLibConv.Value = cv; },
                DepthRange = (SldLibDepth.Minimum, SldLibDepth.Maximum), ConvRange = (SldLibConv.Minimum, SldLibConv.Maximum),
                DepthText = d => (d * 100).ToString("0") + " %", ConvText = cv => cv.ToString("0.0"),
            };
        }

        /// <summary>The controller chord (View + Menu held together): the 3D panel, like Ctrl+Alt+O. Checked ten times a second.</summary>
        private readonly System.Windows.Threading.DispatcherTimer _chordTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
        private bool _chordDown;
        private void InitPanelChord()
        {
            _chordTimer.Tick += (_, __) =>
            {
                bool down = OdySee.Convert.Gamepad.PanelChord();
                if (down && !_chordDown) { Log("3D panel: controller View + Menu"); ToggleGamePanel(); }
                _chordDown = down;
            };
            _chordTimer.Start();
        }

        private bool _convFlat;

        /// <summary>2D -> 3D from the 3D panel's offer, with the settings of the 2D -> 3D page (now under Settings).</summary>
        private void StartConversionFromPanel(bool sbs)
        {
#if HAS_ONNX
            if (_conv != null) return;
            ConvRefresh();                     // monitors and models (filled when the page opens; it may never have been opened)
            ChkConvSbsInput.IsChecked = sbs;
            CmbConvFormat.SelectedIndex = 0;   // side by side for the Odyssey weaver
            // capture the Odyssey and show the 3D picture full screen on it, click-through (the app stays usable underneath)
            int ody = _convMonitors.FindIndex(IsOdyssey3D);
            if (ody >= 0)
            {
                if (CmbConvSource.Items.Count > ody) CmbConvSource.SelectedIndex = ody;
                if (CmbConvOutput.Items.Count > ody + 1) CmbConvOutput.SelectedIndex = ody + 1;
                ChkConvClickThrough.IsChecked = true;
            }
            ConvStart_Click(null, null);
            if (_conv != null) Log("3D panel: " + (sbs ? "weaving the side-by-side screen" : "3D Conversion started") + "; " + GamePanelHotkeyText + " again for its settings");
#endif
        }

        private void ShowTrayBalloonSafe(string title, string text)
        {
            try { _tray?.ShowBalloonTip(3000, title, text, System.Windows.Forms.ToolTipIcon.Info); } catch { }
        }
    }
}
