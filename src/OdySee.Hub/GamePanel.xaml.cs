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
        public string Title = "2D → 3D", Head = "DEPTH · 2D → 3D";
        public Func<string> Status = () => "";
        public Func<bool> Get3D = () => true; public Action<bool> Set3D = _ => { };
        public Func<bool> GetSwap = () => false; public Action<bool> SetSwap = _ => { };
        /// <summary>Depth/convergence of the depth AI; null for SBS input (the picture already carries its depth).</summary>
        public Func<(double strength, double convergence)> GetDepth;
        public Action<double, double> SetDepth = (_, __) => { };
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
            PnlSwitches.Visibility = PnlGeo11.Visibility = PnlGeoKeys.Visibility = PnlReShade.Visibility = PnlWeave.Visibility = PnlConv.Visibility = Visibility.Collapsed;
            BtnSave.Visibility = Visibility.Collapsed;
            TxtGame.Text = Lang.T("Not in 3D");
            TxtStatus.Text = "";
            TxtHint.Text = hotkeyText + " or Esc closes.";
            if (!IsVisible) Show();
            Place(window);
            Activate();
        }

        private void Offer2D_Click(object sender, RoutedEventArgs e) { Close(); StartConversion(false); }
        private void OfferSbs_Click(object sender, RoutedEventArgs e) { Close(); StartConversion(true); }
        private void OfferSettings_Click(object sender, RoutedEventArgs e) { Close(); OpenConversionSettings(); }

        /// <summary>Shows the panel for OdySee's own conversion / SBS weaving (no game layer).</summary>
        public void ShowForConverter(ConverterPanelSource source, IntPtr window, string hotkeyText)
        {
            _link?.Dispose(); _link = null;
            _conv = source;
            PnlOffer.Visibility = Visibility.Collapsed; PnlSwitches.Visibility = Visibility.Visible;
            PnlGeo11.Visibility = PnlGeoKeys.Visibility = PnlReShade.Visibility = PnlWeave.Visibility = Visibility.Collapsed;
            BtnSave.Visibility = Visibility.Collapsed;
            PnlConv.Visibility = source.GetDepth != null ? Visibility.Visible : Visibility.Collapsed;
            TxtConvHead.Text = source.Head;
            TxtGame.Text = source.Title;
            TxtHint.Text = hotkeyText + " or Esc closes. Changes apply at once (the same settings as on the 2D → 3D page).";
            _updating = true;
            Tgl3D.IsChecked = source.Get3D(); Txt3D.Text = Tgl3D.IsChecked == true ? "3D on" : "3D off";
            TglSwap.IsChecked = source.GetSwap();
            if (source.GetDepth != null) { var (s, c) = source.GetDepth(); SldCStrength.Value = s; SldCConv.Value = c; TxtCStrength.Text = s.ToString("0.000"); TxtCConv.Text = c.ToString("0.00"); }
            _updating = false;
            Refresh();
            if (!IsVisible) Show();
            Place(window);
            Activate();
            _timer.Start();
        }

        private void Conv_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtCStrength == null || TxtCConv == null) return;
            TxtCStrength.Text = SldCStrength.Value.ToString("0.000"); TxtCConv.Text = SldCConv.Value.ToString("0.00");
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
            if (!IsVisible) Show();
            Place(gameWindow);
            Activate();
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
            if (c.Convergence >= 0) { SldConv.Value = c.Convergence; TxtConv.Text = c.Convergence.ToString("0.00"); }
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
                string weave = s.Weaving ? "woven in the game" : s.SrStateText;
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
                if (!SldConv.IsMouseCaptureWithin && !SldConv.IsKeyboardFocusWithin) SldConv.Value = Math.Min(SldConv.Maximum, Geo11.Convergence);
                TxtSep.Text = SepText(Geo11.Separation); TxtConv.Text = Geo11.Convergence.ToString("0.00");
            }
            else if (s.Geo11)
            {
                if (!SldSep.IsMouseCaptureWithin && !SldSep.IsKeyboardFocusWithin) { SldSep.Value = SepToPos(s.Separation); }
                if (!SldConv.IsMouseCaptureWithin && !SldConv.IsKeyboardFocusWithin) { SldConv.Value = Math.Min(SldConv.Maximum, s.Convergence); }
                TxtSep.Text = SepText(s.Separation); TxtConv.Text = s.Convergence.ToString("0.00");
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
            float sep = PosToSep(SldSep.Value);
            TxtSep.Text = SepText(sep); TxtConv.Text = SldConv.Value.ToString("0.00");
            if (_updating) return;
            if (Geo11 != null && _link != null && !_link.ReadStatus().Geo11)
            {
                // key bridge: sent at once; while a send runs only the newest value is kept, so dragging stays smooth
                Geo11.Set(sep, (float)SldConv.Value);
                return;
            }
            if (sender == SldSep) Write(c => c.Separation = (float)Math.Round(sep, 1));
            else Write(c => c.Convergence = (float)Math.Round(SldConv.Value, 3));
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
