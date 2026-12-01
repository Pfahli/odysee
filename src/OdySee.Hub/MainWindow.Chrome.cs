using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace OdySee.HubApp
{
    /// <summary>
    /// The window in the full-screen library's look: a top bar with the ≡ menu button and the main
    /// sections as tabs, and the former sidebar as a menu that slides in over the page (app sections and settings together,
    /// as in the 3D view's menu).
    /// </summary>
    public partial class MainWindow
    {
        private void InitChrome()
        {
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && MenuPanel.Visibility == Visibility.Visible) { ShowMenu(false); e.Handled = true; } };
            SyncTopTabs("PageDashboard");
            UpdateEmbedded(CurrentNavPage());
        }

        /// <summary>
        /// The section buttons, in order, from the logical tree: the menu starts hidden and WPF builds its scroll area only when it
        /// is first shown, so a visual-tree search would find nothing before that.
        /// </summary>
        private IEnumerable<RadioButton> NavButtons(DependencyObject root = null)
        {
            foreach (var c in LogicalTreeHelper.GetChildren(root ?? MenuPanel).OfType<DependencyObject>())
            {
                if (c is RadioButton rb && rb.GroupName == "nav") yield return rb;
                foreach (var d in NavButtons(c)) yield return d;
            }
        }

        /// <summary>The title bar's full-screen button: the 3D view of the section shown (Movies, Games), else the 3D start page.</summary>
        private void Open3D_Click(object sender, RoutedEventArgs e)
        {
            StopEmbedded();                                           // one view at a time; it comes back when full screen closes
            switch (CurrentNavPage())
            {
                case "PageLibrary": LibOpen3D_Click(sender, e); break;
                case "PageGames": GamesOpen3D_Click(sender, e); break;
                default: HomeOpen3D_Click(sender, e); break;
            }
        }

        private void MenuToggle_Click(object sender, RoutedEventArgs e) => ShowMenu(MenuPanel.Visibility != Visibility.Visible);
        private void MenuScrim_MouseDown(object sender, MouseButtonEventArgs e) => ShowMenu(false);
        private bool _syncingTabs;
        private void TopTab_Click(object sender, RoutedEventArgs e) { if (!_syncingTabs && (sender as FrameworkElement)?.Tag is string p) NavigateTo(p); }

        private void ShowMenu(bool open)
        {
            if (open == (MenuPanel.Visibility == Visibility.Visible)) return;
            if (open)
            {
                SetNavMode(true); BtnNavMode.Visibility = Visibility.Collapsed;   // the gear opens the settings; the sections are the tabs
                MenuPanel.Visibility = MenuScrim.Visibility = Visibility.Visible;
                MenuSlide.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, new DoubleAnimation(-MenuPanel.Width, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                NavButtons().FirstOrDefault(r => r.IsChecked == true)?.Focus();
            }
            else
            {
                var a = new DoubleAnimation(0, -MenuPanel.Width, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
                a.Completed += (_, _) => { MenuPanel.Visibility = MenuScrim.Visibility = Visibility.Collapsed; };
                MenuSlide.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, a);
            }
        }

        /// <summary>A page was shown: the menu closes, the tab row marks it (pages without a tab show their name as the last tab).</summary>
        private void OnPageShown(string page)
        {
            ShowMenu(false);
            SyncTopTabs(page);
            UpdateEmbedded(page);
        }

        private void SyncTopTabs(string page)
        {
            _syncingTabs = true;
            try { SyncTopTabsCore(page); } finally { _syncingTabs = false; }
        }

        private void SyncTopTabsCore(string page)
        {
            if (page is "PagePlayer" or "PageLibrarySetup") page = "PageLibrary";   // the 3D Player and the library set-up belong to Movies
            if (page == "PageGameSetup") page = "PageGames";
            bool found = false;
            foreach (var t in TopTabs.Children.OfType<RadioButton>())
                if (t != TabOther && (t.Tag as string) == page) { t.IsChecked = true; found = true; }
            if (found) { TabOther.Visibility = Visibility.Collapsed; return; }
            var rb = NavButtons().FirstOrDefault(r => r.GroupName == "nav" && (r.Tag as string) == page);
            TabOther.Content = (rb != null ? System.Windows.Automation.AutomationProperties.GetName(rb) : page).ToUpperInvariant();
            TabOther.Visibility = Visibility.Visible; TabOther.IsChecked = true;
        }
    }
}
