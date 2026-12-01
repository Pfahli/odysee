using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OdySee.Games.Layer;

namespace OdySee.HubApp
{
    /// <summary>
    /// In-game 3D settings for the game in front, opened with the user's hotkey: talks to the OdySee layer inside the game
    /// (LayerLink) and changes 3D, eyes, Geo-11 depth/convergence, ReShade shader settings and weaving live.
    /// </summary>
    /// <summary>The panel's view of OdySee's own 3D (2D → 3D, SBS for one app, 3D player): the Hub wires it to its converter.</summary>
    public sealed class ConverterPanelSource
    {
        public string Title = "3D Conversion", Head = "DEPTH · 3D CONVERSION";
        public Func<string> Status = () => "";
        public Func<bool> Get3D = () => true; public Action<bool> Set3D = _ => { };
        public Func<bool> GetSwap = () => false; public Action<bool> SetSwap = _ => { };
        /// <summary>Depth/convergence of the depth AI; null for SBS input (the picture already carries its depth).</summary>
        public Func<(double strength, double convergence)> GetDepth;
        public Action<double, double> SetDepth = (_, __) => { };
        /// <summary>The sliders' ranges and how their values read (the library uses 0..2 and −10..10).</summary>
        public (double min, double max) DepthRange = (0, 0.06), ConvRange = (0, 1);
        public Func<double, string> DepthText = v => v.ToString("0.000"), ConvText = v => v.ToString("0.00");
        /// <summary>False: no "Swap eyes" (the library has none).</summary>
        public bool HasSwap = true;
    }

    public partial class GamePanel : Window
    {
        private LayerLink _link;
        private ConverterPanelSource _conv;
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        private bool _updating;
        private int _lastSeq = -1, _staleTicks;
        private string _uniformSignature;
        private readonly Dictionary<int, (Slider slider, TextBlock value, CheckBox check)> _uniformRows = new();
        public Action<string> Log = _ => { };
        /// <summary>Switches the monitor's own 3D mode (the Hub's 3D switch) together with the game's 3D.</summary>
        public Func<bool, Task> SetDisplay3D = _ => Task.CompletedTask;

        public GamePanel()
        {
            InitializeComponent();
            Lang.Apply(this);
            _timer.Tick += (_, __) => Refresh();
            Closed += (_, __) => { _timer.Stop(); _link?.Dispose(); _link = null; };
        }

        /// <summary>Test (OdySeeHub.exe --panel-test): the Geo-11 depth section without a game, convergence 3.49, the number field focused.</summary>
        internal void ShowTest()
        {
            PnlOffer.Visibility = PnlGeoKeys.Visibility = PnlReShade.Visibility = PnlConv.Visibility = Visibility.Collapsed;
            PnlGeo11.Visibility = Visibility.Visible; TxtGame.Text = "Guild Wars 2 (test)";
            _updating = true; SldSep.Value = SepToPos(8); SldConv.Value = ConvToPos(3.49f); _updating = false;
            TxtSep.Text = SepText(8); ShowConv(3.49f);
            Show(); Activate(); TxtConv.Focus();
        }
        internal string TestState => $"field {TxtConv.Text}, slider {PosToConv(SldConv.Value):0.00}, focused {TxtConv.IsKeyboardFocusWithin}";

        public bool IsConnectedTo(int pid) => _link != null && _link.Pid == pid;

        /// <summary>Shows the panel for <paramref name="link"/> (takes ownership) next to the game window.</summary>
        /// <summary>Called from the offer: start 2D -> 3D (sbs = the screen is already side by side) or open its settings.</summary>
        public Action<bool> StartConversion = _ => { };
        public Action OpenConversionSettings = () => { };

        /// <summary>Nothing is in 3D: offer OdySee's own 2D -> 3D conversion.</summary>
        public void ShowOffer(IntPtr window, string hotkeyText)
        {
            _link?.Dispose(); _link = null; _conv = null;
            PnlOffer.Visibility = Visibility.Visible;
            PnlSwitches.Visibility = PnlGeo11.Visibility = PnlGeoKeys.Visibility = PnlReShade.Visibility = PnlWeave.Visibility = PnlConv.Visibility = PnlWiz3d.Visibility = Visibility.Collapsed; _wiz = null;
            BtnSave.Visibility = Visibility.Collapsed;
            TxtGame.Text = Lang.T("Not in 3D");
            TxtStatus.Text = "";
            TxtHint.Text = hotkeyText + " or Esc closes.";
            Present(window);
        }

        // ---------------------------------------------------------------- over a full-screen game: shown without taking the focus
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int index, int value);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        private const int GWL_EXSTYLE = -20, WS_EX_NOACTIVATE = 0x08000000;

        /// <summary>True while the panel is open over a full-screen game without the focus (the hotkey then closes it).</summary>
        public bool OverGame { get; private set; }

        /// <summary>
        /// Puts the panel on screen next to <paramref name="target"/>. Over a window that fills its monitor (a game in full screen) the
        /// panel never takes the focus: an exclusive full-screen game minimizes as soon as another window is activated (Planet Zoo,
        /// RollerCoaster Tycoon 3). The mouse still works on it; the hotkey closes it.
        /// </summary>
        private bool _wrapperMode;

        private void Present(IntPtr target, bool wrapper = false)
        {
            _wrapperMode = wrapper;
            _gameWindow = GetForegroundWindow() == target ? target : IntPtr.Zero;   // focus back on close only to a game that had it
            PnlWrapper.Visibility = wrapper ? Visibility.Visible : Visibility.Collapsed;
            // Only exclusive full screen (Direct3D owns the screen) needs the panel without focus. Over a game in a window (also a
            // frameless one at the screen's size, like GTA V with wiz3D) the panel takes the focus, so mouse, keyboard and the
            // controller work the panel and not the game; closing it gives the focus back to the game.
            OverGame = FillsMonitor(target) && ExclusiveFullScreen();
            if (!OverGame) StartPad();
            ShowActivated = !OverGame;
            var h = new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();
            int ex = GetWindowLong(h, GWL_EXSTYLE);
            SetWindowLong(h, GWL_EXSTYLE, OverGame ? ex | WS_EX_NOACTIVATE : ex & ~WS_EX_NOACTIVATE);
            if (!IsVisible) Show();
            Place(target);
            Topmost = false; Topmost = true;   // back on top of the game
            if (!OverGame) TakeFocus();
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attach, uint to, bool on);
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr h);

        /// <summary>
        /// The hotkey reaches OdySee through the keyboard hook in games that block registered hotkeys (GTA V), and then Windows does
        /// not let a background program take the focus (Activate does nothing; the game kept mouse and keyboard). Joined to the
        /// foreground window's input for a moment, the panel may take it.
        /// </summary>
        private void TakeFocus()
        {
            var h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero), me = GetCurrentThreadId();
            bool joined = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
            try { BringWindowToTop(h); SetForegroundWindow(h); Activate(); }
            finally { if (joined) AttachThreadInput(me, fgThread, false); }
            Focus();
        }

        [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
        /// <summary>A Direct3D game in exclusive full screen (QUNS_RUNNING_D3D_FULL_SCREEN): any window activated over it minimizes it.</summary>
        private static bool ExclusiveFullScreen() { try { return SHQueryUserNotificationState(out int s) == 0 && s == 3; } catch { return false; } }

        // ---------------------------------------------------------------- the controller works the panel while it has the focus
        private IntPtr _gameWindow;
        private bool _closingActive;
        private readonly OdySee.Convert.Gamepad _pad = new OdySee.Convert.Gamepad();
        private DispatcherTimer _padTimer;
        private FrameworkElement _padFocus;

        private void StartPad()
        {
            if (_padTimer == null)
            {
                _padTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
                _padTimer.Tick += (_, __) => PadTick();
                Closing += (_, __) => _closingActive = IsActive && !OverGame;
                Closed += (_, __) =>
                {
                    _padTimer.Stop();
                    if (_closingActive && _gameWindow != IntPtr.Zero) SetForegroundWindow(_gameWindow);   // back to the game
                };
            }
            _pad.Poll();   // forget presses from before the panel opened (the button that is still down)
            _padTimer.Start();
        }

        private void PadTick()
        {
            if (!IsVisible || !IsActive) return;   // the game has the focus (wiz3D's reload) or the panel is behind something
            foreach (var a in _pad.Poll())
            {
                var focused = Keyboard.FocusedElement as FrameworkElement;
                bool inside = focused != null && IsAncestorOf(focused);
                if (!inside && a is OdySee.Convert.Gamepad.Action.Up or OdySee.Convert.Gamepad.Action.Down or OdySee.Convert.Gamepad.Action.Left or OdySee.Convert.Gamepad.Action.Right)
                {
                    MoveFocus(new TraversalRequest(FocusNavigationDirection.First)); MarkPadFocus(); continue;
                }
                switch (a)
                {
                    case OdySee.Convert.Gamepad.Action.Up: focused.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous)); break;
                    case OdySee.Convert.Gamepad.Action.Down: focused.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)); break;
                    case OdySee.Convert.Gamepad.Action.Left:
                    case OdySee.Convert.Gamepad.Action.Right:
                        int dir = a == OdySee.Convert.Gamepad.Action.Right ? 1 : -1;
                        if (focused is Slider s) s.Value = Math.Clamp(s.Value + dir * Math.Max(s.SmallChange, (s.Maximum - s.Minimum) / 50), s.Minimum, s.Maximum);
                        else focused.MoveFocus(new TraversalRequest(dir > 0 ? FocusNavigationDirection.Right : FocusNavigationDirection.Left));
                        break;
                    case OdySee.Convert.Gamepad.Action.Accept:
                        if (inside && focused is System.Windows.Controls.Primitives.ButtonBase b && b.IsEnabled)
                        {
                            if (b is System.Windows.Controls.Primitives.ToggleButton t) t.IsChecked = t.IsChecked != true;
                            b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, b));
                        }
                        break;
                    case OdySee.Convert.Gamepad.Action.Back:
                    case OdySee.Convert.Gamepad.Action.OpenMenu:
                        Close(); return;
                }
                MarkPadFocus();
            }
        }

        /// <summary>WPF draws its focus frame only after keyboard input: the controller's choice gets a glow of its own.</summary>
        private void MarkPadFocus()
        {
            if (_padFocus != null) _padFocus.Effect = null;
            _padFocus = Keyboard.FocusedElement as FrameworkElement;
            if (_padFocus != null && IsAncestorOf(_padFocus))
                _padFocus.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Color.FromRgb(0x4D, 0xA3, 0xFF), BlurRadius = 14, ShadowDepth = 0, Opacity = 1 };
        }

        private static bool FillsMonitor(IntPtr w)
        {
            if (w == IntPtr.Zero || !GetWindowRect(w, out var r)) return false;
            var mon = MonitorFromWindow(w, 2);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(mon, ref mi)) return false;
            return r.L <= mi.rcMonitor.L && r.T <= mi.rcMonitor.T && r.R >= mi.rcMonitor.R && r.B >= mi.rcMonitor.B;
        }

        // ---------------------------------------------------------------- games with Leia SR built in (OpenCiM): their own 3D options
        /// <summary>The game weaves for the Odyssey itself: a note where its 3D options are, no controls.</summary>
        public void ShowForBuiltIn(string gameName, string whereOptions, IntPtr gameWindow, string hotkeyText)
        {
            _link?.Dispose(); _link = null; _conv = null; _wiz = null;
            PnlOffer.Visibility = PnlSwitches.Visibility = PnlGeo11.Visibility = PnlGeoKeys.Visibility = PnlReShade.Visibility = PnlWeave.Visibility = PnlConv.Visibility = PnlWiz3d.Visibility = Visibility.Collapsed;
            BtnSave.Visibility = Visibility.Collapsed;
            TxtGame.Text = gameName + " · " + Lang.T("Built-in 3D");
            TxtStatus.Text = string.Format(Lang.T("{0} brings its own 3D for the Odyssey and has its own 3D options: {1}. OdySee does not change them."), gameName, whereOptions);
            TxtHint.Text = hotkeyText + " " + Lang.T("or Esc closes.");
            Present(gameWindow);
        }

        // ---------------------------------------------------------------- VK3D / OGL3D / DX12_3D (the wrapper weaves; no OdySee layer inside)
        private IntPtr _wrapperWindow;

        /// <summary>The wrapper's settings through its own hotkeys (read by the wrapper while the game has the focus).</summary>
        public void ShowForWrapper(string wrapperName, string gameName, IntPtr gameWindow, string hotkeyText)
        {
            _link?.Dispose(); _link = null; _conv = null; _wiz = null;
            _wrapperWindow = gameWindow;
            PnlOffer.Visibility = PnlSwitches.Visibility = PnlGeo11.Visibility = PnlGeoKeys.Visibility = PnlReShade.Visibility = PnlWeave.Visibility = PnlConv.Visibility = PnlWiz3d.Visibility = Visibility.Collapsed;
            BtnSave.Visibility = Visibility.Collapsed;   // the wrapper's own save (Ctrl+F7) writes into the game folder, which OdySee puts back after the session
            TxtWrapperHead.Text = Lang.T("DEPTH · ") + wrapperName;
            TxtGame.Text = gameName + " · " + wrapperName;
            TxtStatus.Text = string.Format(Lang.T("{0} draws a picture for each eye and shows them in 3D on the Odyssey."), wrapperName);
            TxtHint.Text = hotkeyText + " " + Lang.T("or Esc closes. Changes apply at once and hold until the game ends.");
            Present(gameWindow, wrapper: true);
        }

        private async void Wrapper_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement fe) return;
            byte vk = (fe.Tag as string) switch { "sep-" => 0x72, "sep+" => 0x73, "conv-" => 0x74, "conv+" => 0x75, "auto" => 0x71, "toggle" => 0x54, "values" => 0x70, _ => 0 };   // F3 F4 F5 F6 F2 T F1
            if (vk != 0) await SendToWrapper(vk);
        }

        /// <summary>Ctrl + <paramref name="vk"/> to the game (the wrapper polls its keys while the game has the focus).</summary>
        private async Task SendToWrapper(byte vk)
        {
            if (_wrapperWindow == IntPtr.Zero) return;
            const byte VK_CONTROL = 0x11; const uint KEYUP = 0x0002;
            if (!OverGame) { SetForegroundWindow(_wrapperWindow); await Task.Delay(90); }   // over a full-screen game it has the focus already
            keybd_event(VK_CONTROL, 0x1D, 0, UIntPtr.Zero);
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            await Task.Delay(100);   // a few frames
            keybd_event(vk, 0, KEYUP, UIntPtr.Zero);
            keybd_event(VK_CONTROL, 0x1D, KEYUP, UIntPtr.Zero);
            await Task.Delay(60);
            if (OverGame) { Topmost = false; Topmost = true; } else TakeFocus();
        }

        // ---------------------------------------------------------------- Geo-11 woven by SRWeave (32-bit games: no OdySee layer inside)
        /// <summary>Depth and convergence of a Geo-11 game without OdySee's layer, through OdySee's Geo-11 key bindings.</summary>
        public void ShowForGeo11(string gameName, IntPtr gameWindow, string hotkeyText)
        {
            _link?.Dispose(); _link = null; _conv = null; _wiz = null;
            PnlOffer.Visibility = PnlSwitches.Visibility = PnlGeoKeys.Visibility = PnlReShade.Visibility = PnlWeave.Visibility = PnlConv.Visibility = PnlWiz3d.Visibility = Visibility.Collapsed;
            PnlGeo11.Visibility = Visibility.Visible; BtnSave.Visibility = Visibility.Visible;
            TxtGame.Text = gameName + " · Geo-11";
            TxtStatus.Text = Lang.T("Geo-11 draws a picture for each eye; OdySee shows them in 3D on the Odyssey.");
            TxtHint.Text = hotkeyText + " " + Lang.T("or Esc closes. Changes apply at once; “Save” keeps them for the next start.");
            if (Geo11 != null)
            {
                SldConv.Maximum = 8; Geo11.HideValues();
                _updating = true; SldSep.Value = SepToPos(Geo11.Separation); SldConv.Value = ConvToPos(Geo11.Convergence); _updating = false;
                TxtSep.Text = SepText(Geo11.Separation); ShowConv(Geo11.Convergence);
            }
            Present(gameWindow);
        }

        // ---------------------------------------------------------------- wiz3D (no OdySee layer in the game: wiz3D renders and weaves)
        private sealed class WizTarget { public string Dir, Exe, Profile; public IntPtr Window; public OdySee.Games.Pipelines.Wiz3dProfile Values; }
        private WizTarget _wiz;
        private readonly DispatcherTimer _wizApply = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };

        /// <summary>
        /// Shows wiz3D's settings for the game in <paramref name="gameDir"/> (a running wiz3D session): depth, convergence, a fine trim,
        /// its three presets, 3D on/off and swap eyes. Changes go into wiz3D's UserProfile.xml and are applied with wiz3D's own profile
        /// reload (Ctrl+F5, read only while the game has the focus), the same way wiz3D picks up edits of that file.
        /// </summary>
        public void ShowForWiz3d(string gameDir, string exeName, string profileName, IntPtr gameWindow, string hotkeyText)
        {
            _link?.Dispose(); _link = null; _conv = null;
            _wiz = new WizTarget { Dir = gameDir, Exe = exeName, Profile = profileName, Window = gameWindow, Values = OdySee.Games.Pipelines.Wiz3dProfile.Read(gameDir) };
            PnlOffer.Visibility = PnlGeo11.Visibility = PnlGeoKeys.Visibility = PnlReShade.Visibility = PnlWeave.Visibility = PnlConv.Visibility = Visibility.Collapsed;
            PnlSwitches.Visibility = PnlWiz3d.Visibility = Visibility.Visible;
            BtnSave.Visibility = Visibility.Collapsed;   // wiz3D's file is the save: kept for the next sessions
            TxtGame.Text = System.IO.Path.GetFileNameWithoutExtension(exeName) + " · wiz3D";
            TxtStatus.Text = Lang.T("wiz3D draws a picture for each eye and shows them in 3D on the Odyssey. Settings are kept for this game.");
            TxtHint.Text = hotkeyText + " " + Lang.T("or Esc closes.");
            ShowWizValues();
            Present(gameWindow);
        }

        private void ShowWizValues()
        {
            var v = _wiz.Values; int p = v.ActivePreset;
            _updating = true;
            Tgl3D.IsChecked = v.StereoActive; Txt3D.Text = v.StereoActive ? "3D on" : "3D off";
            TglSwap.IsChecked = v.SwapEyes;
            TglWizP1.IsChecked = p == 0; TglWizP2.IsChecked = p == 1; TglWizP3.IsChecked = p == 2;
            SldWizDepth.Value = Math.Clamp(v.StereoBase[p], 0, 1); SldWizConv.Value = Math.Clamp(v.OneDivZps[p], 0, 1); SldWizShift.Value = Math.Clamp(v.ConvergenceShift, -0.5, 0.5);
            _updating = false;
            ShowWizTexts();
        }

        private void ShowWizTexts()
        {
            TxtWizDepth.Text = Math.Round(SldWizDepth.Value * 100) + " %";
            TxtWizConv.Text = SldWizConv.Value.ToString("0.000");
            TxtWizShift.Text = (SldWizShift.Value >= 0 ? "+" : "") + SldWizShift.Value.ToString("0.000");
        }

        private void Wiz_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtWizDepth == null || TxtWizConv == null || TxtWizShift == null) return;
            ShowWizTexts();
            if (_updating || _wiz == null) return;
            int p = _wiz.Values.ActivePreset;
            _wiz.Values.StereoBase[p] = (float)Math.Round(SldWizDepth.Value, 3);
            _wiz.Values.OneDivZps[p] = (float)Math.Round(SldWizConv.Value, 3);
            _wiz.Values.ConvergenceShift = (float)Math.Round(SldWizShift.Value, 3);
            QueueWizApply();
        }

        private void WizPreset_Click(object sender, RoutedEventArgs e)
        {
            if (_wiz == null || sender is not FrameworkElement fe || !int.TryParse(fe.Tag?.ToString(), out int p)) return;
            _wiz.Values.ActivePreset = p;
            ShowWizValues();
            QueueWizApply();
        }

        /// <summary>Applied once the player stops moving a slider (not on every step: each apply briefly focuses the game).</summary>
        private void QueueWizApply()
        {
            _wizApply.Stop();
            _wizApply.Tick -= WizApplyTick; _wizApply.Tick += WizApplyTick;
            _wizApply.Start();
        }

        private async void WizApplyTick(object sender, EventArgs e)
        {
            _wizApply.Stop();
            if (_wiz == null || Mouse.LeftButton == MouseButtonState.Pressed) { if (_wiz != null) _wizApply.Start(); return; }   // still dragging
            var t = _wiz;
            try { t.Values.Save(t.Dir, t.Profile, t.Exe); }
            catch (Exception ex) { TxtWizNote.Text = Lang.T("wiz3D's profile could not be written:") + " " + ex.Message; return; }
            bool ok = await Wiz3dReload(t.Window);
            Log($"wiz3D panel: depth {t.Values.StereoBase[t.Values.ActivePreset]:0.000}, convergence {t.Values.OneDivZps[t.Values.ActivePreset]:0.000}, trim {t.Values.ConvergenceShift:0.000}, preset {t.Values.ActivePreset + 1}, 3D {(t.Values.StereoActive ? "on" : "off")}{(ok ? "" : " (reload key not delivered)")}");
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        /// <summary>
        /// wiz3D reads its keys once per frame with GetAsyncKeyState, only while the game has the focus (KeyboardHook::KeyboardProcedure,
        /// IsFocusInCurrentProcess): the game comes to the front, Ctrl+F5 is held for a few frames, then the panel is back on top.
        /// </summary>
        private async Task<bool> Wiz3dReload(IntPtr game)
        {
            if (game == IntPtr.Zero) return false;
            const byte VK_CONTROL = 0x11, VK_F5 = 0x74; const uint KEYUP = 0x0002;
            bool focused = SetForegroundWindow(game);
            await Task.Delay(90);
            keybd_event(VK_CONTROL, 0x1D, 0, UIntPtr.Zero);
            keybd_event(VK_F5, 0x3F, 0, UIntPtr.Zero);
            await Task.Delay(120);   // a few frames: wiz3D polls once per frame
            keybd_event(VK_F5, 0x3F, KEYUP, UIntPtr.Zero);
            keybd_event(VK_CONTROL, 0x1D, KEYUP, UIntPtr.Zero);
            await Task.Delay(80);
            if (OverGame) { Topmost = false; Topmost = true; } else TakeFocus();   // over a full-screen game the game keeps the focus
            return focused;
        }

        private void Offer2D_Click(object sender, RoutedEventArgs e) { Close(); StartConversion(false); }
        private void OfferSbs_Click(object sender, RoutedEventArgs e) { Close(); StartConversion(true); }
        private void OfferSettings_Click(object sender, RoutedEventArgs e) { Close(); OpenConversionSettings(); }

        /// <summary>Shows the panel for OdySee's own conversion / SBS weaving (no game layer).</summary>
        public void ShowForConverter(ConverterPanelSource source, IntPtr window, string hotkeyText)
        {
            _link?.Dispose(); _link = null; _wiz = null; PnlWiz3d.Visibility = Visibility.Collapsed;
            _conv = source;
            PnlOffer.Visibility = Visibility.Collapsed; PnlSwitches.Visibility = Visibility.Visible;
            PnlGeo11.Visibility = PnlGeoKeys.Visibility = PnlReShade.Visibility = PnlWeave.Visibility = Visibility.Collapsed;
            BtnSave.Visibility = Visibility.Collapsed;
            PnlConv.Visibility = source.GetDepth != null ? Visibility.Visible : Visibility.Collapsed;
            TxtConvHead.Text = source.Head;
            TxtGame.Text = source.Title;
            TxtHint.Text = hotkeyText + " or Esc closes. Changes apply at once (the same settings as on the 3D Conversion page).";
            _updating = true;
            Tgl3D.IsChecked = source.Get3D(); Txt3D.Text = Tgl3D.IsChecked == true ? "3D on" : "3D off";
            TglSwap.IsChecked = source.GetSwap();
            TglSwap.Visibility = source.HasSwap ? Visibility.Visible : Visibility.Collapsed;
            if (source.GetDepth != null)
            {
                SldCStrength.Minimum = source.DepthRange.min; SldCStrength.Maximum = source.DepthRange.max; SldCConv.Minimum = source.ConvRange.min; SldCConv.Maximum = source.ConvRange.max;
                SldCStrength.SmallChange = (source.DepthRange.max - source.DepthRange.min) / 60; SldCConv.SmallChange = (source.ConvRange.max - source.ConvRange.min) / 60;
                var (s, c) = source.GetDepth(); SldCStrength.Value = s; SldCConv.Value = c; TxtCStrength.Text = source.DepthText(s); TxtCConv.Text = source.ConvText(c);
            }
            _updating = false;
            Refresh();
            Present(window);
            _timer.Start();
        }

        private void Conv_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtCStrength == null || TxtCConv == null) return;
            TxtCStrength.Text = _conv?.DepthText(SldCStrength.Value) ?? SldCStrength.Value.ToString("0.000"); TxtCConv.Text = _conv?.ConvText(SldCConv.Value) ?? SldCConv.Value.ToString("0.00");
            if (!_updating && _conv != null) _conv.SetDepth(SldCStrength.Value, SldCConv.Value);
        }

        public void ShowFor(LayerLink link, IntPtr gameWindow, string hotkeyText)
        {
            _link?.Dispose();
            _conv = null;
            PnlOffer.Visibility = Visibility.Collapsed; PnlSwitches.Visibility = Visibility.Visible;
            PnlConv.Visibility = Visibility.Collapsed; PnlWeave.Visibility = Visibility.Visible; BtnSave.Visibility = Visibility.Visible;
            if (Geo11 != null) { SldConv.Maximum = 8; Geo11.HideValues(); }   // Geo-11's own green value display off: the panel shows the values
            _link = link; _lastSeq = -1; _staleTicks = 0; _uniformSignature = null;
            TxtHint.Text = hotkeyText + " or Esc closes. Changes apply at once; “Save” keeps them for the next start.";
            LoadControl();
            Refresh();
            Present(gameWindow);
            _timer.Start();
        }

        // ---------------------------------------------------------------- placement: right side of the game's monitor
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

        private void Place(IntPtr gameWindow)
        {
            UpdateLayout();
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            var mon = MonitorFromWindow(gameWindow, 2 /*NEAREST*/);
            if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref mi)) { var wa = SystemParameters.WorkArea; Left = wa.Right - ActualWidth - 24; Top = wa.Top + 80; return; }
            var dpi = VisualTreeHelper.GetDpi(this);
            double l = mi.rcWork.L / dpi.DpiScaleX, t = mi.rcWork.T / dpi.DpiScaleY, r = mi.rcWork.R / dpi.DpiScaleX, b = mi.rcWork.B / dpi.DpiScaleY;
            Left = r - ActualWidth - 24;
            Top = Math.Max(t + 24, t + (b - t - ActualHeight) / 2);
        }

        // ---------------------------------------------------------------- layer -> panel
        private void LoadControl()
        {
            if (_link == null) return;
            var c = _link.ReadControl();
            _updating = true;
            Tgl3D.IsChecked = c.Enable3D; Txt3D.Text = c.Enable3D ? "3D on" : "3D off";
            TglSwap.IsChecked = c.SwapEyes;
            ChkLens.IsChecked = c.Lens;
            ChkReShadeFx.IsChecked = c.ReShadeEffects;
            SldLatency.Value = c.LatencyFrames; TxtLatency.Text = c.LatencyFrames.ToString();
            if (c.Separation >= 0) { SldSep.Value = SepToPos(c.Separation); TxtSep.Text = SepText(c.Separation); }
            if (c.Convergence >= 0) { SldConv.Value = ConvToPos(c.Convergence); ShowConv(c.Convergence); }
            _updating = false;
        }

        private void Refresh()
        {
            if (_conv != null) { TxtStatus.Text = _conv.Status(); return; }
            if (_link == null) return;
            LayerStatus s;
            try { s = _link.ReadStatus(); } catch { Close(); return; }
            if (s.Seq == _lastSeq) { if (++_staleTicks > 16) { TxtStatus.Text = Lang.T("The game does not respond (closed or paused in the background)."); } }
            else _staleTicks = 0;
            _lastSeq = s.Seq;
            TxtGame.Text = string.IsNullOrEmpty(s.ExeName) ? "Game" : System.IO.Path.GetFileNameWithoutExtension(s.ExeName);
            if (_staleTicks <= 16)
            {
                string api = s.Api == 12 ? "Direct3D 12" : s.Api == 11 ? "Direct3D 11" : "waiting for the first frame";
                string weave = s.Weaving ? "3D in the game" : s.SrStateText;
                TxtStatus.Text = $"{api} · {weave}" + (s.Width > 0 ? $" · {s.Width}×{s.Height}" : "") + (s.Fps > 0 ? $" · {s.Fps:0} fps" : "")
                    + (s.Weaving ? (s.LensOn ? " · lens 3D" : " · lens 2D") : "");
            }

            _updating = true;
            // Geo-11's values: through the layer (nvapi) when Geo-11 accepts that, else through OdySee's Geo-11 key bindings
            bool viaKeys = !s.Geo11 && Geo11 != null;
            PnlGeo11.Visibility = s.Geo11 || viaKeys ? Visibility.Visible : Visibility.Collapsed;
            PnlGeoKeys.Visibility = !s.Geo11 && !viaKeys && s.Api == 11 && s.ReShade == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (viaKeys)
            {
                if (!SldSep.IsMouseCaptureWithin && !SldSep.IsKeyboardFocusWithin) SldSep.Value = SepToPos(Geo11.Separation);
                if (!SldConv.IsMouseCaptureWithin && !SldConv.IsKeyboardFocusWithin) SldConv.Value = ConvToPos(Geo11.Convergence);
                TxtSep.Text = SepText(Geo11.Separation); ShowConv(Geo11.Convergence);
            }
            else if (s.Geo11)
            {
                if (!SldSep.IsMouseCaptureWithin && !SldSep.IsKeyboardFocusWithin) { SldSep.Value = SepToPos(s.Separation); }
                if (!SldConv.IsMouseCaptureWithin && !SldConv.IsKeyboardFocusWithin) { SldConv.Value = ConvToPos(s.Convergence); }
                TxtSep.Text = SepText(s.Separation); ShowConv(s.Convergence);
            }
            PnlReShade.Visibility = s.ReShade == 2 && s.Uniforms.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (s.ReShade == 2) BuildUniforms(s.Uniforms);
            _updating = false;
        }

        private void BuildUniforms(List<LayerUniform> list)
        {
            string sig = string.Join("|", list.Select(u => u.Effect + ":" + u.Name));
            if (sig != _uniformSignature)
            {
                _uniformSignature = sig;
                PnlUniforms.Children.Clear(); _uniformRows.Clear();
                var effects = list.Select(u => u.Effect).Distinct().ToList();
                TxtReShadeHead.Text = Lang.T("DEPTH SHADER · ") + (effects.Count == 1 && effects[0].Length > 0 ? System.IO.Path.GetFileNameWithoutExtension(effects[0]).ToUpperInvariant() : "RESHADE");
                foreach (var u in list)
                {
                    int index = u.Index;
                    if (u.Kind == 2)
                    {
                        var chk = new CheckBox { Content = u.Label, Margin = new Thickness(0, 6, 0, 0), IsChecked = u.Value >= 0.5f, ToolTip = u.Name };
                        chk.Click += (_, __) => { if (!_updating) _link?.SetUniform(index, chk.IsChecked == true ? 1 : 0); };
                        PnlUniforms.Children.Add(chk);
                        _uniformRows[index] = (null, null, chk);
                        continue;
                    }
                    var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
                    var label = new TextBlock { Text = u.Label, Width = 120, ToolTip = u.Name, Style = (Style)FindResource("RowLabel") };
                    var val = new TextBlock { Style = (Style)FindResource("RowValue") };
                    DockPanel.SetDock(val, Dock.Right);
                    var sld = new Slider
                    {
                        Minimum = u.Min, Maximum = u.Max > u.Min ? u.Max : u.Min + 1, Value = u.Value, VerticalAlignment = VerticalAlignment.Center,
                        SmallChange = u.Step > 0 ? u.Step : 0.01, LargeChange = (u.Max - u.Min) / 10,
                        IsSnapToTickEnabled = u.Kind == 1, TickFrequency = u.Kind == 1 ? 1 : (u.Step > 0 ? u.Step : 0.001),
                    };
                    int kind = u.Kind;
                    sld.ValueChanged += (_, e) =>
                    {
                        val.Text = Format(kind, (float)e.NewValue);
                        if (!_updating) _link?.SetUniform(index, (float)e.NewValue);
                    };
                    val.Text = Format(u.Kind, u.Value);
                    row.Children.Add(label); row.Children.Add(val); row.Children.Add(sld);
                    PnlUniforms.Children.Add(row);
                    _uniformRows[index] = (sld, val, null);
                }
            }
            else
                foreach (var u in list)
                    if (_uniformRows.TryGetValue(u.Index, out var r))
                    {
                        if (r.slider != null && !r.slider.IsMouseCaptureWithin && !r.slider.IsKeyboardFocusWithin) r.slider.Value = u.Value;
                        if (r.check != null) r.check.IsChecked = u.Value >= 0.5f;
                    }
        }

        private static string Format(int kind, float v) => kind == 1 ? Math.Round(v).ToString("0") : Math.Abs(v) >= 100 ? v.ToString("0") : Math.Abs(v) >= 10 ? v.ToString("0.0") : v.ToString("0.00");

        // ---------------------------------------------------------------- panel -> layer
        private void Write(Action<LayerControl> change)
        {
            if (_link == null || _updating) return;
            var c = _link.ReadControl();
            change(c);
            _link.WriteControl(c);
        }

        private void Control_Changed(object sender, RoutedEventArgs e)
        {
            Txt3D.Text = Tgl3D.IsChecked == true ? "3D on" : "3D off";
            if (_wiz != null)
            {
                if (_updating) return;
                _wiz.Values.StereoActive = Tgl3D.IsChecked == true;
                _wiz.Values.SwapEyes = TglSwap.IsChecked == true;
                QueueWizApply();
                return;
            }
            if (_conv != null)
            {
                if (_updating) return;
                if (sender == Tgl3D) _conv.Set3D(Tgl3D.IsChecked == true);
                if (sender == TglSwap) _conv.SetSwap(TglSwap.IsChecked == true);
                return;
            }
            // 3D off: the game shows one view AND the monitor leaves its 3D mode (on: back into it)
            if (sender == Tgl3D && !_updating) _ = SetDisplay3D(Tgl3D.IsChecked == true);
            Write(c =>
            {
                c.Enable3D = Tgl3D.IsChecked == true;
                c.SwapEyes = TglSwap.IsChecked == true;
                c.Lens = ChkLens.IsChecked == true;
                c.ReShadeEffects = ChkReShadeFx.IsChecked == true;
            });
        }

        private void Geo_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtSep == null || TxtConv == null) return;
            float sep = PosToSep(SldSep.Value), conv = PosToConv(SldConv.Value);
            TxtSep.Text = SepText(sep); ShowConv(conv);
            if (_updating) return;
            ApplyGeo(sep, conv, sender == SldSep);
        }

        private void ApplyGeo(float sep, float conv, bool sepChanged)
        {
            if (Geo11 != null && (_link == null || !_link.ReadStatus().Geo11))
            {
                // key bridge: sent at once; while a send runs only the newest value is kept, so dragging stays smooth
                Geo11.Set(sep, conv);
                return;
            }
            if (sepChanged) Write(c => c.Separation = (float)Math.Round(sep, 1));
            else Write(c => c.Convergence = (float)Math.Round(conv, 3));
        }

        // convergence slider: position 0..1, convergence = 80 * position² — the first quarter covers 0 … 5, the end 80
        private const double ConvSliderMax = 80;
        private static double ConvToPos(float conv) => Math.Sqrt(Math.Clamp(conv, 0, ConvSliderMax) / ConvSliderMax);
        private static float PosToConv(double pos) => (float)Math.Round(ConvSliderMax * pos * pos, 2);

        /// <summary>Shows the convergence in the number field, unless the player is typing there.</summary>
        private void ShowConv(float conv) { if (!TxtConv.IsKeyboardFocusWithin) TxtConv.Text = conv.ToString("0.00", System.Globalization.CultureInfo.CurrentCulture); }

        private string _convBeforeEdit;
        private void ConvBox_GotFocus(object sender, KeyboardFocusChangedEventArgs e) { _convBeforeEdit = TxtConv.Text; TxtConv.SelectAll(); }

        private void ConvBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { ApplyTypedConv(); Keyboard.ClearFocus(); e.Handled = true; }
            else if (e.Key == Key.Escape) { TxtConv.Text = _convBeforeEdit; Keyboard.ClearFocus(); e.Handled = true; }   // Esc here: back, the panel stays open
        }

        private void ConvBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => ApplyTypedConv();

        /// <summary>The typed convergence ("3.5" or "3,5"), 0.01 … 81.91; anything else puts the old value back.</summary>
        private void ApplyTypedConv()
        {
            string t = (TxtConv.Text ?? "").Trim().Replace(',', '.');
            if (!float.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) || float.IsNaN(v)) { TxtConv.Text = _convBeforeEdit; return; }
            v = (float)Math.Round(Math.Clamp(v, Geo11Keys.ConvStep, Geo11Keys.ConvMax), 2);
            TxtConv.Text = v.ToString("0.00", System.Globalization.CultureInfo.CurrentCulture);
            if (TxtConv.Text == _convBeforeEdit) return;
            _convBeforeEdit = TxtConv.Text;
            _updating = true; SldConv.Value = ConvToPos(v); _updating = false;   // the slider follows (stops at its end for values above 80)
            ApplyGeo(PosToSep(SldSep.Value), v, false);
        }

        // depth slider: position 0..1, depth = 100 * position² — the first third of the slider covers 0 … 11 %
        private static double SepToPos(float sep) => Math.Sqrt(Math.Clamp(sep, 0, 100) / 100.0);
        private static float PosToSep(double pos) => (float)Math.Round(100 * pos * pos, 1);
        private static string SepText(float sep) => (sep < 10 ? sep.ToString("0.0") : sep.ToString("0")) + " %";

        /// <summary>Geo-11 key bridge for the running Geo-11 game (null otherwise).</summary>
        public Geo11Keys Geo11 { get; set; }

        private void Latency_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtLatency == null) return;
            TxtLatency.Text = ((int)SldLatency.Value).ToString();
            Write(c => c.LatencyFrames = (int)SldLatency.Value);
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            _link?.SaveDefaults();
            Geo11?.Save();   // Geo-11 reads depth / convergence from d3dx_user.ini at the next start
            Log("in-game 3D settings saved for " + TxtGame.Text);
            TxtHint.Text = Lang.T("Saved: these settings are used the next time the game starts.");
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
        private void Window_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) Close(); }
    }
}
