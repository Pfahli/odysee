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

        private string GamePanelHotkeyText => string.IsNullOrWhiteSpace(_cfg.GamePanelHotkey) ? "(no hotkey set)" : _cfg.GamePanelHotkey.Replace("+", " + ");

        private void InitGamePanel()
        {
            TxtGamePanelHotkey.Text = _cfg.GamePanelHotkey;
            _hooks.HotkeyIdPressed += id => { if (id == HotkeyGamePanel) Dispatcher.BeginInvoke(new Action(ToggleGamePanel)); };
            RegisterGamePanelHotkey();
        }

        private bool RegisterGamePanelHotkey()
        {
            bool ok = _hooks.SetHotkey(HotkeyGamePanel, _cfg.GamePanelHotkey, allowRepeat: false);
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
            bool panelInFront = _gamePanel != null && _gamePanel.IsVisible && _gamePanel.IsActive;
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
            if (link == null && convSource == null) { _gamePanel.ShowOffer(fg, GamePanelHotkeyText); return; }   // nothing in 3D: offer 2D -> 3D
            if (convSource != null) { _gamePanel.ShowForConverter(convSource, fg, GamePanelHotkeyText); return; }
            if (link.Pid != pid)
            {
                // the game is not in front: put the panel on the game's monitor anyway
                try { fg = System.Diagnostics.Process.GetProcessById(link.Pid).MainWindowHandle; } catch { }
            }
            _gamePanel.Geo11 = Geo11KeysNow();
            _gamePanel.ShowFor(link, fg, GamePanelHotkeyText);
        }

        /// <summary>The panel's view of whatever OdySee itself is weaving right now (no game layer), or null.</summary>
        private ConverterPanelSource ConverterSourceNow()
        {
#if HAS_ONNX
            string Stats(OdySee.Convert.StereoConverter c) =>
                (c.Stats.OutputFps > 0 ? $"{c.Stats.OutputFps:0} fps" : "starting") + (string.IsNullOrEmpty(c.Stats.Weaver) ? "" : " · " + c.Stats.Weaver) + (_last3D == true ? " · monitor 3D" : " · monitor 2D");

            // SBS sources (the picture already carries its depth): 3D off = stop weaving and the monitor to 2D
            if (_sbsAppConv != null || _sbsAppPaused != null)
            {
                string app = _sbsAppName ?? _sbsAppPaused;
                return new ConverterPanelSource
                {
                    Title = "SBS · " + app, Head = "",
                    Status = () => _sbsAppConv != null ? "Side by side, woven while full screen · " + Stats(_sbsAppConv) : "3D off: the side-by-side picture is shown as it is",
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
                    Title = "Game (side by side)", Head = "",
                    Status = () => "Geo-11's side-by-side picture, woven from outside · " + Stats(g),
                    Get3D = () => _gameConv != null,
                    Set3D = on => { if (!on) { StopGameWeave(); _ = Set3D(false, "3D panel"); } else { StartGameWeave(); _ = Set3D(true, "3D panel"); } },
                    GetSwap = () => g.Settings.SwapEyes,
                    SetSwap = s => { if (g.Settings.SwapEyes != s) ToggleGameSwap(); },
                };
            }
            // depth AI (2D -> 3D page, 3D player): the 2D -> 3D page's effect settings, so page and panel stay in step
            var c = _conv ?? _playerConv;
            if (c == null) return null;
            bool player = _conv == null;
            return new ConverterPanelSource
            {
                Title = player ? "3D player" : "2D → 3D", Head = player ? "DEPTH · 3D PLAYER" : "DEPTH · 2D → 3D",
                Status = () => (_convFlat ? "3D off (flat picture) · " : "") + Stats(c),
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
            return null;
#endif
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
            if (_conv != null) Log("3D panel: " + (sbs ? "weaving the side-by-side screen" : "2D → 3D started") + "; " + GamePanelHotkeyText + " again for its settings");
#endif
        }

        private void ShowTrayBalloonSafe(string title, string text)
        {
            try { _tray?.ShowBalloonTip(3000, title, text, System.Windows.Forms.ToolTipIcon.Info); } catch { }
        }
    }
}
