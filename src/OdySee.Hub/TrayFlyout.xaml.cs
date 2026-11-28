using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OdySee.HubApp
{
    /// <summary>Quick panel opened from the tray icon: 3D toggle, brightness, picture mode.</summary>
    public partial class TrayFlyout : Window
    {
        private readonly MainWindow _main;
        private bool _updating;

        public TrayFlyout(MainWindow main) {
            _main = main;
            // the 3D button's texts live in its template (switched by triggers): resources, so they can be translated
            Resources["Tr3dOff"] = Lang.T("3D is off"); Resources["TrClickOn"] = Lang.T("Click to switch on");
            Resources["Tr3dOn"] = Lang.T("3D is ON"); Resources["TrClick2D"] = Lang.T("Click to switch to 2D");
            InitializeComponent(); Lang.Apply(this);
        }

        /// <summary>Shows the panel above the notification area.</summary>
        public void ShowNearTray()
        {
            Refresh();
            Opacity = 0; Show(); UpdateLayout();
            var wa = SystemParameters.WorkArea;
            Left = wa.Right - ActualWidth - 4;
            Top = wa.Bottom - ActualHeight - 4;
            Opacity = 1;
            Activate();
        }

        public void Refresh()
        {
            _updating = true;
            try
            {
                var s = _main.CurrentState;
                bool linked = s.DeviceResponding == true;
                Btn3D.Tag = s.ThreeD == true ? "on" : "off";
                Btn3D.IsEnabled = linked;
                TxtStatus.Text = linked ? "Odyssey 3D connected" : s.ProxyResponding == true ? "monitor not answering" : "proxy not running";
                Dot.Fill = linked ? (Brush)FindResource("Accent") : (Brush)FindResource(s.ProxyResponding == true ? "Warn" : "Muted");
                var b = _main.BrightnessPercent;
                SldBright.IsEnabled = b.HasValue;
                if (b.HasValue) { SldBright.Value = b.Value; TxtBright.Text = b.Value + " %"; } else TxtBright.Text = "n/a";
                var pm = _main.ReadPictureMode();
                ModeGrid.IsEnabled = pm.HasValue;
                RbStandard.IsChecked = pm == 0x00; RbMixed.IsChecked = pm == 0x02; RbMovie.IsChecked = pm == 0x03; RbGames.IsChecked = pm == 0x05;
            }
            finally { _updating = false; }
        }

        private void OnDeactivated(object sender, EventArgs e) => Hide();
        private async void Toggle3D_Click(object sender, RoutedEventArgs e) { await _main.Toggle3DAsync("tray"); Refresh(); }

        private void Bright_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtBright == null) return;
            TxtBright.Text = (int)SldBright.Value + " %";
            if (!_updating) _main.SetBrightness((int)SldBright.Value, showOsd: false);
        }

        private void Mode_Checked(object sender, RoutedEventArgs e)
        {
            if (_updating) return;
            byte v = sender == RbMixed ? (byte)0x02 : sender == RbMovie ? (byte)0x03 : sender == RbGames ? (byte)0x05 : (byte)0x00;
            _main.SetPictureMode(v);
        }

        private void Open_Click(object sender, RoutedEventArgs e) { Hide(); _main.ShowFromTray(); }
        private void Quit_Click(object sender, RoutedEventArgs e) { Hide(); _main.QuitApp(); }
    }
}
