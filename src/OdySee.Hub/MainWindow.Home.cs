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
            "PageDashboard", "PageGeneral", "PageAdvanced", "Page3D", "PageConvert", "PageConvertSettings", "PagePlayer", "PageLibrary", "PagePicture", "PageTracking", "PageCamera",
            "PageGestures", "PageGestureSettings", "PageGlasses", "PageAutomation", "PageGames", "PageGameSetup", "PageAccounts", "PageTools", "PageHub", "PageLog",
        };
        private static readonly HashSet<string> SettingsPages = new HashSet<string>
        {
            "PageGeneral", "PageAdvanced", "PageLibrarySetup", "PageGameSetup", "PageConvert", "Page3D", "PagePicture", "PageTracking", "PageGlasses", "PageConvertSettings", "PageGestureSettings", "PageAutomation", "PageAccounts", "PageTools", "PageHub", "PageLog",
        };

        private void InitHome()
        {
            _apps.Clear();
            _apps.Add(new AppEntry
            {
                Page = "PagePlayer", Icon = "", Title = Lang.T("3D Player"), Subtitle = Lang.T("Play 3D videos, or 2D videos in 3D"),
#if HAS_ONNX
                Status = () => _playerConv != null ? (Lang.T("Playing"), true) : (Lang.T("Ready"), false),
#endif
            });
            // Gestures, Camera and 2D -> 3D are off the start page for now (2D -> 3D: Settings, and offered by the 3D panel)
            _apps.Add(new AppEntry { Page = "PageLibrary", Icon = "", Title = Lang.T("Movies"), Subtitle = Lang.T("Your 3D and 2D videos") });
            _apps.Add(new AppEntry { Page = "PageGames", Icon = "", Title = Lang.T("Games"), Subtitle = Lang.T("Play in 3D"), Status = () => _sessionRunning ? (Lang.T("Playing"), true) : (Lang.T("Ready"), false) });
            _apps.Add(new AppEntry
            {
                Page = "PageGlasses", Icon = "", Title = Lang.T("Devices"), Subtitle = Lang.T("Odyssey 3D, XR glasses, monitors"),
                Status = GlassesStatus,
            });
            _apps.Add(new AppEntry
            {
                Page = "Page3D", Icon = "", Title = Lang.T("3D Display"), Subtitle = Lang.T("Odyssey 3D mode and hotkey"),
                Status = () => RunHero3D.Text is "ON" or "on" or "On" ? (Lang.T("3D on"), true) : (RunHero3D.Text == "—" ? Lang.T("Monitor not answering") : "3D " + RunHero3D.Text.ToLowerInvariant(), false),
            });
            _apps.Add(new AppEntry { Page = "Settings", Icon = "", Title = "Settings", Subtitle = Lang.T("Display, tracking, models, profiles") });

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
            try { _glassesStatus = OdySee.Glasses.XrealAir.IsPresent(out var n) ? (n + Lang.T(" connected"), true) : (Lang.T("Not connected"), false); }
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
            icon.FontSize = 24; icon.Margin = new Thickness(0, 0, 0, 8); title.FontSize = 16; sub.Margin = new Thickness(0, 2, 0, 8);   // compact: content comes first
            var card = new Border
            {
                Style = (Style)FindResource("CardStyle"), Margin = new Thickness(6, 0, 6, 12), Cursor = Cursors.Hand, Child = grid, MinHeight = 120,
                ToolTip = a.Page == "Settings" ? Lang.T("Open the settings") : Lang.T("Open ") + a.Title,
            };
            System.Windows.Automation.AutomationProperties.SetName(card, a.Title);
            var normal = card.BorderBrush;
            card.MouseEnter += (_, __) => { card.BorderBrush = accent; open.Foreground = accent; };
            card.MouseLeave += (_, __) => { card.BorderBrush = normal; open.Foreground = (Brush)FindResource("Muted"); };
            card.MouseLeftButtonUp += (_, __) => { if (a.Page == "Settings") SetNavMode(true, openFirst: true); else NavigateTo(a.Page); };
            return card;
        }

        // ---------------------------------------------------------------- content rows (movies, games)
        private string _homeMoviesSig, _homeGamesSig;

        private void RefreshHomeContent()
        {
            _lib ??= MediaLibrary.Load();
            var movies = VisibleEntries.OrderByDescending(x => x.Added).Take(14).ToList();
            string ms = string.Join("|", movies.Select(m => m.File + m.PosterPath));
            if (ms != _homeMoviesSig)
            {
                _homeMoviesSig = ms;
                PnlHomeMovies.Children.Clear();
                foreach (var e in movies) PnlHomeMovies.Children.Add(PosterButton(e, 132));
                TxtHomeMoviesEmpty.Visibility = movies.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            // games that can be woven in the game first, then the rest; covers arrive a little later (Steam)
            var games = VisibleRows.OrderBy(r => r.Support?.Layer == OdySee.Games.Compatibility.SupportLayer.Ai ? 1 : 0).ThenBy(r => r.Title).Take(14).ToList();
            string gs = string.Join("|", games.Select(g => g.Game.Key + (g.Cover != null) + g.ArtVersion));
            if (gs != _homeGamesSig)
            {
                _homeGamesSig = gs;
                PnlHomeGames.Children.Clear();
                foreach (var g in games) PnlHomeGames.Children.Add(GameCard(g));
                TxtHomeGamesEmpty.Visibility = games.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private FrameworkElement GameCard(GameRow g)
        {
            var b = new Button { Style = (Style)FindResource("GhostButton"), Margin = new Thickness(0, 0, 12, 6), Padding = new Thickness(0), Width = 132, ToolTip = g.Title + "\n" + g.LayerLabel, Tag = g };
            var sp = new StackPanel();
            if (g.Cover != null) sp.Children.Add(RoundedCover(g.Cover, 132, 198));
            else sp.Children.Add(new Border { Width = 132, Height = 198, CornerRadius = new CornerRadius(13), Background = (Brush)FindResource("CardBorder"), Child = new TextBlock { Text = g.Initials, FontSize = 30, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Muted"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
            sp.Children.Add(new TextBlock { Text = g.Title, FontSize = 12, Margin = new Thickness(2, 6, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(new TextBlock { Text = g.LayerLabel, FontSize = 11, Foreground = g.LayerBrush, Margin = new Thickness(2, 1, 2, 2) });
            b.Content = sp;
            // open the game on the Games page, selected (Play in 3D is one click from there)
            b.Click += (s, a) => { var row = (GameRow)((Button)s).Tag; NavigateTo("PageGames"); LstGames.SelectedItem = row; LstGameTiles.SelectedItem = row; LstGameTiles.ScrollIntoView(row); };
            return b;
        }

        private void HomeRow_Wheel(object sender, MouseWheelEventArgs e)
        {
            // the mouse wheel scrolls the page, not the row (the rows scroll sideways with their scrollbar or Shift+wheel)
            if (Keyboard.Modifiers == ModifierKeys.Shift && sender is ScrollViewer sv) { sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta); e.Handled = true; return; }
            e.Handled = true;
            var parent = (UIElement)VisualTreeHelper.GetParent((DependencyObject)sender);
            parent?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = sender });
        }

        private void RefreshHome()
        {
            try { RefreshHomeRecent(); RefreshHomeContent(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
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
            foreach (var rb in NavButtons())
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
            if (!OdySee.Hub.SamsungHubSettings.Exists) { TxtManageSamsung.Text = Lang.T("Samsung's Odyssey 3D Hub settings not found (is the Hub installed and was it started once?)"); return; }
            var diff = OdySee.Hub.SamsungHubSettings.Differences(OdySee.Hub.SamsungHubSettings.OdySeeDefaults);
            TxtManageSamsung.Text = diff.Count == 0 ? Lang.T("Samsung's Hub: full-screen auto detection off, auto convert off, video type Standard.") + (_samsungPendingRestart ? Lang.T(" Takes effect after the Samsung Hub restarts: press Apply now (administrator prompt).") : "")
                : Lang.T("Differs from OdySee's settings: ") + string.Join(", ", diff) + (_cfg.ManageSamsungHub ? "" : Lang.T(" (not managed)"));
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
            // one "Settings" entry: it switches the menu to the settings list ("Back to apps" returns)
            NavApps.Visibility = settings ? Visibility.Collapsed : Visibility.Visible;
            NavSettings.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
            BtnNavMode.Visibility = Visibility.Visible;
            TxtNavMode.Text = settings ? Lang.T("Back to apps") : Lang.T("Settings");
            TxtNavModeIcon.Text = settings ? "" : "";
            System.Windows.Automation.AutomationProperties.SetName(BtnNavMode, TxtNavMode.Text);
            if (!openFirst) return;
            var panel = settings ? NavSettings : NavApps;
            var current = NavButtons(panel).FirstOrDefault(r => r.IsChecked == true);
            if (current == null) NavButtons(panel).FirstOrDefault()?.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, true);
        }
    }
}
