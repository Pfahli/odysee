using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using OdySee.Ddc;
using OdySee.Displays;
using OdySee.Proxy;
using WinForms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace OdySee.HubApp
{
    /// <summary>Brightness (Windows-integrated), picture mode, tray icon/flyout, OSD and close-to-tray.</summary>
    public partial class MainWindow
    {
        private BrightnessService _bright;
        private BrightnessOsd _osd;
        private TrayFlyout _flyout;
        private WinForms.NotifyIcon _tray;
        private WinForms.ToolStripMenuItem _tray3D;
        private IntPtr _trayIconHandle;
        private string _trayIconKey;
        private bool _quitting, _brightUpdating, _pmUpdating;

        // ------------------------------------------------------------- public surface for the tray flyout
        public MonitorState CurrentState => _proxy?.State ?? new MonitorState();
        public int? BrightnessPercent => _bright?.Percent;
        public Task Toggle3DAsync(string why)
        {
            bool on = !(_last3D ?? false);
            if (on && !CheckOdysseyUsb("Switch 3D")) return Task.CompletedTask;   // tray, flyout, gesture: the warning first
            return Set3D(on, why);
        }

        public void SetBrightness(int percent, bool showOsd)
        {
            if (_bright?.Current == null) return;
            _bright.Set(percent);
            if (showOsd && _cfg.BrightnessOsd) ShowOsd(percent);
        }

        /// <summary>The DDC monitor used for picture settings: the brightness target if it is DDC, else the Picture page selection.</summary>
        private DdcMonitor PictureMonitor => (_bright?.Current as DdcBrightnessTarget)?.Monitor ?? _mon;

        /// <summary>
        /// Whether the monitor takes a picture mode (VCP 0xDC) at all: from its DDC/CI capability list, read once. The Odyssey 3D's current
        /// firmware ("LEMON25") no longer lists 0xDC (the 2025 firmware did: DC(00 02 03 05)); writes are then ignored without an error.
        /// </summary>
        private bool? _pictureModeSupported;
        public bool PictureModeSupported
        {
            get
            {
                if (_pictureModeSupported == null)
                {
                    var m = PictureMonitor;
                    if (m == null) return false;
                    try { var caps = m.GetCapabilities(); _pictureModeSupported = caps.VcpCodes.ContainsKey(Vcp.DisplayApplication); Log("picture mode: " + (_pictureModeSupported == true ? "supported (VCP 0xDC in the capability list)" : "not offered by this monitor's firmware (no VCP 0xDC): set it in the monitor's own menu")); }
                    catch { _pictureModeSupported = false; }
                }
                return _pictureModeSupported == true;
            }
        }

        public byte? ReadPictureMode()
        {
            if (!PictureModeSupported) return null;
            var m = PictureMonitor;
            return m != null && m.TryGet(Vcp.DisplayApplication, out var v) ? (byte)(v.Current & 0xFF) : (byte?)null;
        }

        public void SetPictureMode(byte value)
        {
            var m = PictureMonitor;
            if (m == null) { Log("picture mode: no DDC/CI monitor"); return; }
            if (!PictureModeSupported) { Log("picture mode: this monitor's firmware does not take it over DDC/CI"); return; }
            try { m.Set(Vcp.DisplayApplication, value); Log($"picture mode → 0x{value:X2}"); SyncPictureModeTiles(value); }
            catch (Exception ex) { Log("picture mode: " + ex.Message); }
        }

        // ------------------------------------------------------------- init
        private void InitBrightnessAndTray()
        {
            TxtBrightUpKey.Text = _cfg.BrightnessUpHotkey; TxtBrightDownKey.Text = _cfg.BrightnessDownHotkey;
            TxtBrightStep.Text = _cfg.BrightnessStep.ToString();
            ChkBrightOsd.IsChecked = _cfg.BrightnessOsd; ChkCloseToTray.IsChecked = _cfg.CloseToTray; ChkStartInTray.IsChecked = _cfg.StartMinimizedToTray;

            _osd = new BrightnessOsd();
            _flyout = new TrayFlyout(this);
            CreateTray();

            _hooks.HotkeyIdPressed += id =>
            {
                if (id == Win32Hooks.HotkeyBrightnessUp || id == Win32Hooks.HotkeyBrightnessDown)
                {
                    if (_bright?.Current == null) { Log("brightness hotkey: no brightness-capable display"); return; }
                    int v = _bright.Step(id == Win32Hooks.HotkeyBrightnessUp ? _cfg.BrightnessStep : -_cfg.BrightnessStep);
                    if (_cfg.BrightnessOsd) ShowOsd(v);
                    ShowBrightness(v);
                }
            };
            BrightKeys_Changed(null, null);

            Task.Run(() => new BrightnessService()).ContinueWith(t => Dispatcher.Invoke(() =>
            {
                if (t.IsFaulted) { Log("brightness: " + t.Exception?.GetBaseException().Message); return; }
                _bright = t.Result;
                if (_cfg.BrightnessTargetId != null) _bright.Select(_cfg.BrightnessTargetId);
                _bright.Changed += (v, external) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    ShowBrightness(v);
                    if (external) { Log($"brightness changed outside OdySee (Windows / monitor OSD) → {v} %"); if (_cfg.BrightnessOsd && IsActive == false) ShowOsd(v); }
                }));
                FillBrightTargets();
                SyncPictureModeTiles(ReadPictureMode());
            }));
        }

        private void FillBrightTargets()
        {
            _brightUpdating = true;
            try
            {
                CmbBrightTarget.ItemsSource = _bright.Targets.Select(t => t.Kind + " · " + t.Name).ToList();
                CmbBrightTarget.SelectedIndex = _bright.Current == null ? -1 : _bright.Targets.ToList().IndexOf(_bright.Current);
                CmbBrightTarget.IsEnabled = SldBright.IsEnabled = _bright.Targets.Count > 0;
                TxtBrightInfo.Text = _bright.Current == null
                    ? Lang.T("No display reports brightness. External monitors need DDC/CI enabled in their OSD; built-in laptop panels use Windows brightness.")
                    : _bright.Current.Kind == "DDC/CI"
                        ? Lang.T("Uses DDC/CI, the same channel Windows 11's brightness setting uses for external monitors. Changes made in Windows Settings or with the monitor buttons are picked up automatically.")
                        : Lang.T("Uses Windows' own brightness control (same as the quick-settings slider and laptop Fn keys).");
                var p = _bright.Current?.GetPercent();
                if (p.HasValue) ShowBrightness(p.Value); else TxtBright.Text = "—";
            }
            finally { _brightUpdating = false; }
        }

        private void ShowBrightness(int v)
        {
            _brightUpdating = true;
            try { SldBright.Value = v; TxtBright.Text = v + " %"; }
            finally { _brightUpdating = false; }
            if (_flyout?.IsVisible == true) _flyout.Refresh();
            UpdateTrayTooltip();
        }

        private void ShowOsd(int v) { try { _osd.ShowValue(v); } catch { } }

        // ------------------------------------------------------------- Picture page handlers
        private void BrightTarget_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_brightUpdating || _bright == null || CmbBrightTarget.SelectedIndex < 0) return;
            var t = _bright.Targets[CmbBrightTarget.SelectedIndex];
            _bright.Select(t.Id); _cfg.BrightnessTargetId = t.Id; SaveCfg();
            FillBrightTargets(); SyncPictureModeTiles(ReadPictureMode());
        }

        private void Bright_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtBright == null) return;
            TxtBright.Text = (int)SldBright.Value + " %";
            if (!_brightUpdating) _bright?.Set((int)SldBright.Value);
        }

        private void SyncPictureModeTiles(byte? v)
        {
            _pmUpdating = true;
            try
            {
                bool supported = PictureMonitor != null && PictureModeSupported;
                PicModeGrid.IsEnabled = supported && v.HasValue;
                PicModeGrid.Visibility = supported || PictureMonitor == null ? Visibility.Visible : Visibility.Collapsed;
                RbPmStandard.IsChecked = v == 0x00; RbPmMixed.IsChecked = v == 0x02; RbPmMovie.IsChecked = v == 0x03; RbPmGames.IsChecked = v == 0x05;
                TxtPmHint.Text = supported && v.HasValue ? $"MCCS display application (VCP 0xDC) = 0x{v.Value:X2}."
                    : PictureMonitor != null && !supported ? Lang.T("This monitor's firmware does not take a picture mode from the PC (the Odyssey 3D's current firmware no longer offers it over DDC/CI). Set the picture mode in the monitor's own menu.")
                    : Lang.T("Picture mode needs DDC/CI (enable it in the monitor's OSD).");
            }
            finally { _pmUpdating = false; }
        }

        private void PictureMode_Checked(object sender, RoutedEventArgs e)
        {
            if (_pmUpdating) return;
            byte v = sender == RbPmMixed ? (byte)0x02 : sender == RbPmMovie ? (byte)0x03 : sender == RbPmGames ? (byte)0x05 : (byte)0x00;
            SetPictureMode(v);
        }

        // ------------------------------------------------------------- settings handlers
        private void BrightKeys_Changed(object sender, RoutedEventArgs e)
        {
            if (TxtBrightUpKey == null) return;
            _cfg.BrightnessUpHotkey = TxtBrightUpKey.Text.Trim(); _cfg.BrightnessDownHotkey = TxtBrightDownKey.Text.Trim();
            if (int.TryParse(TxtBrightStep.Text, out int st) && st >= 1 && st <= 50) _cfg.BrightnessStep = st;
            bool up = _hooks.SetHotkey(Win32Hooks.HotkeyBrightnessUp, _cfg.BrightnessUpHotkey, allowRepeat: true);
            bool down = _hooks.SetHotkey(Win32Hooks.HotkeyBrightnessDown, _cfg.BrightnessDownHotkey, allowRepeat: true);
            TxtBrightKeyState.Text = (up && down) ? Lang.T("Brightness hotkeys registered.") : Lang.T("Could not register: ") + (up ? "" : _cfg.BrightnessUpHotkey + " ") + (down ? "" : _cfg.BrightnessDownHotkey) + Lang.T(" (taken or invalid).");
            if (sender != null) SaveCfg();
        }

        private void TrayCfg_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading || ChkBrightOsd == null) return;
            _cfg.BrightnessOsd = ChkBrightOsd.IsChecked == true;
            _cfg.CloseToTray = ChkCloseToTray.IsChecked == true;
            _cfg.StartMinimizedToTray = ChkStartInTray.IsChecked == true;
            SaveCfg();
        }

        // ------------------------------------------------------------- tray icon
        private void CreateTray()
        {
            _tray = new WinForms.NotifyIcon { Text = "OdySee Hub", Visible = true };
            var menu = new WinForms.ContextMenuStrip { ShowImageMargin = false, BackColor = Drawing.Color.FromArgb(19, 22, 29), ForeColor = Drawing.Color.FromArgb(232, 235, 240), Renderer = new DarkRenderer() };
            menu.Items.Add("Open OdySee Hub", null, (_, __) => ShowFromTray());
            _tray3D = new WinForms.ToolStripMenuItem(Lang.T("3D mode"), null, async (_, __) => await Toggle3DAsync("tray menu"));
            menu.Items.Add(_tray3D);
            var bright = new WinForms.ToolStripMenuItem("Brightness");
            foreach (var p in new[] { 0, 25, 50, 75, 100 }) { int v = p; bright.DropDownItems.Add(v + " %", null, (_, __) => SetBrightness(v, showOsd: true)); }
            bright.DropDown.BackColor = menu.BackColor; bright.DropDown.ForeColor = menu.ForeColor;
            menu.Items.Add(bright);
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("Quit", null, (_, __) => QuitApp());
            // right click: OdySee's own menu in the in-game panel's look (the WinForms menu stays as the keyboard fallback: Shift+F10 / menu key)
            _tray.MouseUp += (_, e) => { if (e.Button == WinForms.MouseButtons.Right) Dispatcher.BeginInvoke(new Action(ShowTrayMenu)); };
            _tray.MouseClick += (_, e) =>
            {
                if (e.Button != WinForms.MouseButtons.Left) return;
                Dispatcher.BeginInvoke(new Action(ShowFromTray));   // left click: the Hub (the right-click menu has 3D, brightness, picture mode …)
            };
            _tray.MouseDoubleClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) Dispatcher.BeginInvoke(new Action(ShowFromTray)); };
            UpdateTray(new MonitorState());
        }

        private TrayMenu _trayMenu;

        /// <summary>The tray's right-click menu (TrayMenu): 3D, 2D → 3D / SBS for the active window, brightness, the Hub, quit.</summary>
        private void ShowTrayMenu()
        {
            try { _trayMenu?.Close(); } catch { }
            _flyout?.Hide();
            var a = new TrayMenu.Actions
            {
                // the Hub's own view: an Odyssey 3D attached (not only Samsung's proxy answering) and OdySee's 3D state
                Is3D = () => OdysseyConnected() || CurrentState.DeviceResponding == true ? (_last3D ?? CurrentState.ThreeD) == true : (bool?)null,
                PictureModes = () => PictureModeSupported, PictureMode = ReadPictureMode, SetPictureMode = SetPictureMode,
                Toggle3D = () => Toggle3DAsync("tray menu"),
#if HAS_ONNX
                ConversionRunning = () => _conv != null,
                StopConversion = () => { ConvStop(); Log("tray menu: 3D for the window stopped"); },
#endif
                StartConversion = () => StartConversionFromPanel(false),
                StartSbs = () => StartConversionFromPanel(true),
                Brightness = () => BrightnessPercent, SetBrightness = v => SetBrightness(v, showOsd: true),
                OpenHub = ShowFromTray, Quit = QuitApp,
                OpenPanelHelp = () => { ShowFromTray(); NavigateTo("PageGames"); },
                PanelHotkey = _cfg.GamePanelHotkey,
            };
            _trayMenu = new TrayMenu(a);
            _trayMenu.Closed += (_, _) => _trayMenu = null;
            _trayMenu.ShowAtCursor();
        }

        /// <summary>Redraws the tray icon: logo + status badge (cyan = 3D on, white = connected 2D, orange = monitor not answering).</summary>
        private void UpdateTray(MonitorState s)
        {
            if (_tray == null) return;
            string key = s.DeviceResponding != true ? (s.ProxyResponding == true ? "warn" : "off") : s.ThreeD == true ? "3d" : "2d";
            if (_tray3D != null) { _tray3D.Text = s.ThreeD == true ? "Switch to 2D" : "Switch to 3D"; _tray3D.Enabled = s.DeviceResponding == true; }
            UpdateTrayTooltip();
            if (key == _trayIconKey) return;
            _trayIconKey = key;
            try
            {
                var res = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/odysee.ico"));
                using var baseIcon = new Drawing.Icon(res.Stream, 32, 32);
                using var bmp = baseIcon.ToBitmap();
                using (var g = Drawing.Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    var c = key == "3d" ? Drawing.Color.FromArgb(0, 229, 240) : key == "2d" ? Drawing.Color.FromArgb(232, 235, 240) : key == "warn" ? Drawing.Color.FromArgb(253, 186, 116) : Drawing.Color.FromArgb(120, 128, 140);
                    g.FillEllipse(new Drawing.SolidBrush(Drawing.Color.FromArgb(14, 20, 27)), 19, 19, 13, 13);
                    g.FillEllipse(new Drawing.SolidBrush(c), 21, 21, 9, 9);
                }
                IntPtr h = bmp.GetHicon();
                var old = _trayIconHandle;
                _tray.Icon = Drawing.Icon.FromHandle(h);
                _trayIconHandle = h;
                if (old != IntPtr.Zero) DestroyIcon(old);
            }
            catch (Exception ex) { Log("tray icon: " + ex.Message); }
        }

        private void UpdateTrayTooltip()
        {
            if (_tray == null) return;
            var s = CurrentState;
            string t = "OdySee Hub · " + (s.DeviceResponding != true ? Lang.T("monitor not connected") : s.ThreeD == true ? Lang.T("3D on") : "2D")
                       + (_bright?.Percent is int b ? " · " + b + " %" : "");
            _tray.Text = t.Length > 63 ? t.Substring(0, 63) : t; // NotifyIcon limit
        }

        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr h);

        public void ShowFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        public void QuitApp() { _quitting = true; Close(); }

        // ------------------------------------------------------------- borderless window caption
        private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void Max_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        /// <summary>The close button follows the close-to-tray setting (same as Alt+F4).</summary>
        private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_StateChanged(object sender, EventArgs e)
        {
            bool max = WindowState == WindowState.Maximized;
            // a maximized borderless window extends past the screen by the resize border; pad it back in
            WindowFrame.Margin = max ? new Thickness(7) : new Thickness(0);
            WindowFrame.BorderThickness = max || EmbedArea.Visibility == Visibility.Visible ? new Thickness(0) : new Thickness(1);   // no frame line while the window view shows
            BtnMax.Content = max ? "" : "";
            BtnMax.ToolTip = max ? Lang.T("Restore") : Lang.T("Maximize");
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            if (!_quitting && _cfg.CloseToTray)
            {
                e.Cancel = true;
                Hide();
                if (!_trayHintShown) { _trayHintShown = true; _tray?.ShowBalloonTip(3000, "OdySee Hub", Lang.T("Still running in the tray. Right-click the icon to quit."), WinForms.ToolTipIcon.None); }
            }
        }
        private bool _trayHintShown;

        private void DisposeTray()
        {
            try { ReleaseHandButton(); _cam?.Dispose(); _handModel?.Dispose(); } catch { }
#if HAS_ONNX
            try { _conv?.Stop(); _convHead?.Dispose(); _playerConv?.Stop(); } catch { }
#endif
            _bright?.Dispose();
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            if (_trayIconHandle != IntPtr.Zero) DestroyIcon(_trayIconHandle);
            try { _osd?.Close(); _flyout?.Close(); } catch { }
        }

        /// <summary>Dark colours for the WinForms tray menu.</summary>
        private sealed class DarkRenderer : WinForms.ToolStripProfessionalRenderer
        {
            public DarkRenderer() : base(new DarkColors()) { }
            protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? Drawing.Color.FromArgb(232, 235, 240) : Drawing.Color.FromArgb(110, 118, 130);
                base.OnRenderItemText(e);
            }
        }
        private sealed class DarkColors : WinForms.ProfessionalColorTable
        {
            private static readonly Drawing.Color Bg = Drawing.Color.FromArgb(19, 22, 29), Hi = Drawing.Color.FromArgb(16, 54, 62), Line = Drawing.Color.FromArgb(40, 46, 56);
            public override Drawing.Color ToolStripDropDownBackground => Bg;
            public override Drawing.Color MenuBorder => Line;
            public override Drawing.Color MenuItemBorder => Hi;
            public override Drawing.Color MenuItemSelected => Hi;
            public override Drawing.Color MenuItemSelectedGradientBegin => Hi;
            public override Drawing.Color MenuItemSelectedGradientEnd => Hi;
            public override Drawing.Color SeparatorDark => Line;
            public override Drawing.Color SeparatorLight => Line;
            public override Drawing.Color ImageMarginGradientBegin => Bg;
            public override Drawing.Color ImageMarginGradientMiddle => Bg;
            public override Drawing.Color ImageMarginGradientEnd => Bg;
        }
    }
}
