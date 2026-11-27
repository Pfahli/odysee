using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace OdySee.HubApp
{
    /// <summary>
    /// Home page app overview and the two-mode navigation: "Apps" (things you use) and "Settings" (how they are set up).
    /// </summary>
    public partial class MainWindow
    {
        private sealed class AppEntry
        {
            public string Page, Icon, Title, Subtitle;
            public Func<(string text, bool active)> Status;
            public TextBlock StatusText; public Ellipse Dot;
        }

        private readonly List<AppEntry> _apps = new List<AppEntry>();
        private DispatcherTimer _homeTimer;

        internal static readonly string[] AllPages =
        {
            "PageDashboard", "Page3D", "PageConvert", "PageConvertSettings", "PagePlayer", "PageLibrary", "PagePicture", "PageTracking", "PageCamera",
            "PageGestures", "PageGestureSettings", "PageGlasses", "PageAutomation", "PageGames", "PageTools", "PageHub", "PageLog",
        };
        private static readonly HashSet<string> SettingsPages = new HashSet<string>
        {
            "Page3D", "PagePicture", "PageTracking", "PageGlasses", "PageConvertSettings", "PageGestureSettings", "PageAutomation", "PageTools", "PageHub", "PageLog",
        };

        private void InitHome()
        {
            _apps.Clear();
            _apps.Add(new AppEntry
            {
                Page = "PagePlayer", Icon = "", Title = "3D Player", Subtitle = "Play 3D videos, or 2D videos in 3D",
#if HAS_ONNX
                Status = () => _playerConv != null ? ("Playing", true) : ("Ready", false),
#endif
            });
            _apps.Add(new AppEntry
            {
                Page = "PageConvert", Icon = "", Title = "2D → 3D", Subtitle = "Any window, video or game in 3D",
#if HAS_ONNX
                Status = () => _conv != null ? ("Running", true) : ("Off", false),
#endif
            });
            _apps.Add(new AppEntry { Page = "PageGames", Icon = "", Title = "Games", Subtitle = "3D game library (preview)" });
            _apps.Add(new AppEntry
            {
                Page = "PageGestures", Icon = "", Title = "Gestures", Subtitle = "Control apps with your hands",
                Status = () => ChkGestures.IsChecked == true ? ("On", true) : ("Off", false),
            });
            _apps.Add(new AppEntry
            {
                Page = "PageCamera", Icon = "", Title = "Camera", Subtitle = "Stereo camera and hand tracking",
                Status = () => _cam != null ? ("Live", true) : ("Off", false),
            });
            _apps.Add(new AppEntry
            {
                Page = "PageGlasses", Icon = "", Title = "AR glasses", Subtitle = "XREAL, RayNeo, VITURE, Rokid",
                Status = GlassesStatus,
            });
            _apps.Add(new AppEntry
            {
                Page = "Page3D", Icon = "", Title = "3D Display", Subtitle = "Odyssey 3D mode and hotkey",
                Status = () => RunHero3D.Text is "ON" or "on" or "On" ? ("3D on", true) : (RunHero3D.Text == "—" ? "Monitor not answering" : "3D " + RunHero3D.Text.ToLowerInvariant(), false),
            });
            _apps.Add(new AppEntry { Page = "Settings", Icon = "", Title = "Settings", Subtitle = "Display, tracking, models, profiles" });

            CardNeedSamsungHub.Visibility = OdySee.Proxy.HubInstallation.HubDir == null || !OdySee.Proxy.HubInstallation.SrPlatformInstalled ? Visibility.Visible : Visibility.Collapsed;
            AppGrid.Children.Clear();
            foreach (var a in _apps) AppGrid.Children.Add(AppTile(a));
            RefreshHome();
            _loading = true; ChkManageSamsung.IsChecked = _cfg.ManageSamsungHub; _loading = false; // no Changed event during init
            ApplySamsungHubSettings(false);
            _homeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _homeTimer.Tick += (_, __) => { if (PageDashboard.Visibility == Visibility.Visible) RefreshHome(); };
            _homeTimer.Start();
        }

        private DateTime _glassesChecked; private (string, bool) _glassesStatus = ("—", false);
        private (string text, bool active) GlassesStatus()
        {
            if ((DateTime.UtcNow - _glassesChecked).TotalSeconds < 5) return _glassesStatus;
            _glassesChecked = DateTime.UtcNow;
            try { _glassesStatus = OdySee.Glasses.XrealAir.IsPresent(out var n) ? (n + " connected", true) : ("Not connected", false); }
            catch { _glassesStatus = ("—", false); }
            return _glassesStatus;
        }

        private FrameworkElement AppTile(AppEntry a)
        {
            var accent = (Brush)FindResource("Accent");
            var icon = new TextBlock { FontFamily = (FontFamily)FindResource("Icons"), Text = a.Icon, FontSize = 30, Foreground = accent, Margin = new Thickness(0, 0, 0, 14) };
            var title = new TextBlock { Text = a.Title, FontSize = 18, FontWeight = FontWeights.SemiBold };
            var sub = new TextBlock { Text = a.Subtitle, Foreground = (Brush)FindResource("Sub"), FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12) };
            a.Dot = new Ellipse { Width = 8, Height = 8, Fill = (Brush)FindResource("Muted"), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            a.StatusText = new TextBlock { Foreground = (Brush)FindResource("Sub"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            var status = new StackPanel { Orientation = Orientation.Horizontal, Children = { a.Dot, a.StatusText }, Visibility = a.Status == null ? Visibility.Collapsed : Visibility.Visible };
            var open = new TextBlock { FontFamily = (FontFamily)FindResource("Icons"), Text = "", Foreground = (Brush)FindResource("Muted"), FontSize = 14, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
            var grid = new Grid();
            grid.Children.Add(new StackPanel { Children = { icon, title, sub, status } });
            grid.Children.Add(open);
            var card = new Border
            {
                Style = (Style)FindResource("CardStyle"), Margin = new Thickness(6, 0, 6, 12), Cursor = Cursors.Hand, Child = grid, MinHeight = 170,
                ToolTip = a.Page == "Settings" ? "Open the settings" : "Open " + a.Title,
            };
            System.Windows.Automation.AutomationProperties.SetName(card, a.Title);
            var normal = card.BorderBrush;
            card.MouseEnter += (_, __) => { card.BorderBrush = accent; open.Foreground = accent; };
            card.MouseLeave += (_, __) => { card.BorderBrush = normal; open.Foreground = (Brush)FindResource("Muted"); };
            card.MouseLeftButtonUp += (_, __) => { if (a.Page == "Settings") SetNavMode(true, openFirst: true); else NavigateTo(a.Page); };
            return card;
        }

        private void RefreshHome()
        {
            foreach (var a in _apps)
            {
                if (a.Status == null || a.StatusText == null) continue;
                var (text, active) = a.Status();
                a.StatusText.Text = text;
                a.Dot.Fill = (Brush)FindResource(active ? "Accent" : "Muted");
                a.StatusText.Foreground = (Brush)FindResource(active ? "Accent" : "Sub");
            }
        }

        /// <summary>Shows a page and switches the navigation to the group that contains it.</summary>
        internal void NavigateTo(string page)
        {
            foreach (var rb in FindVisualChildren<RadioButton>(this))
                if ((rb.Tag as string) == page && rb.GroupName == "nav") { rb.IsChecked = true; return; }
        }

        private void OpenLink_Click(object sender, RoutedEventArgs e)
        {
            var url = (sender as FrameworkElement)?.Tag as string ?? (sender as System.Windows.Documents.Hyperlink)?.NavigateUri?.ToString();
            if (url != null)
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch (Exception ex) { Log("open link: " + ex.Message); }
        }

        private bool _samsungPendingRestart;

        /// <summary>
        /// Keeps Samsung's Hub on OdySee's settings (no full-screen auto detection etc.): writes its settings file at start-up
        /// and when switched on. A running Hub only reads it at its next start; "Apply now" restarts it (administrator prompt).
        /// </summary>
        private void ApplySamsungHubSettings(bool userAction)
        {
            if (!_cfg.ManageSamsungHub || !OdySee.Hub.SamsungHubSettings.Exists) { UpdateManageSamsungText(); return; }
            try
            {
                var changed = OdySee.Hub.SamsungHubSettings.EnsureOdySeeDefaults();
                if (changed.Count > 0)
                {
                    _samsungPendingRestart = System.Diagnostics.Process.GetProcessesByName("Odyssey3DHubUI").Length > 0;
                    Log("Samsung Hub settings written: " + string.Join(", ", changed) + (_samsungPendingRestart ? " (used after the Samsung Hub restarts: Settings, Official Hub, Apply now)" : ""));
                }
                else if (userAction) Log("Samsung Hub settings already as wanted");
            }
            catch (Exception ex) { Log("Samsung Hub settings: " + ex.Message); }
            UpdateManageSamsungText();
        }

        private void SamsungApplyNow_Click(object sender, RoutedEventArgs e)
        {
            ApplySamsungHubSettings(true);
            var err = OdySee.Hub.SamsungHubSettings.RestartOfficialHub();
            if (err == null) { _samsungPendingRestart = false; Log("Samsung Hub restarted with OdySee's settings"); }
            else Log("Samsung Hub restart: " + err);
            UpdateManageSamsungText();
        }

        private void UpdateManageSamsungText()
        {
            if (TxtManageSamsung == null) return;
            if (!OdySee.Hub.SamsungHubSettings.Exists) { TxtManageSamsung.Text = "Samsung's Odyssey 3D Hub settings not found (is the Hub installed and was it started once?)"; return; }
            var diff = OdySee.Hub.SamsungHubSettings.Differences(OdySee.Hub.SamsungHubSettings.OdySeeDefaults);
            TxtManageSamsung.Text = diff.Count == 0 ? "Samsung's Hub: full-screen auto detection off, auto convert off, video type Standard." + (_samsungPendingRestart ? " Takes effect after the Samsung Hub restarts: press Apply now (administrator prompt)." : "")
                : "Differs from OdySee's settings: " + string.Join(", ", diff) + (_cfg.ManageSamsungHub ? "" : " (not managed)");
        }

        private void ManageSamsung_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading || ChkManageSamsung == null) return;
            _cfg.ManageSamsungHub = ChkManageSamsung.IsChecked == true; SaveCfg();
            ApplySamsungHubSettings(true);
        }

        private void NavLink_Click(object sender, RoutedEventArgs e) { if ((sender as FrameworkElement)?.Tag is string p) NavigateTo(p); }

        private void NavMode_Click(object sender, RoutedEventArgs e) => SetNavMode(NavSettings.Visibility != Visibility.Visible, openFirst: true);

        private void SetNavMode(bool settings, bool openFirst = false)
        {
            NavApps.Visibility = settings ? Visibility.Collapsed : Visibility.Visible;
            NavSettings.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
            TxtNavMode.Text = settings ? "Back to apps" : "Settings";
            TxtNavModeIcon.Text = settings ? "" : "";
            System.Windows.Automation.AutomationProperties.SetName(BtnNavMode, TxtNavMode.Text);
            if (!openFirst) return;
            var panel = settings ? NavSettings : NavApps;
            var current = FindVisualChildren<RadioButton>(panel).FirstOrDefault(r => r.IsChecked == true);
            if (current == null) FindVisualChildren<RadioButton>(panel).FirstOrDefault()?.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, true);
        }
    }
}
