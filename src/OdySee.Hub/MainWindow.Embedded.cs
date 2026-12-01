using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using OdySee.Convert;

namespace OdySee.HubApp
{
    /// <summary>A plain child window inside the WPF window: the library view (its own thread and swap chain) lives in it.</summary>
    internal sealed class LibraryHost : HwndHost
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);

        protected override HandleRef BuildWindowCore(HandleRef parent)
        {
            // WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN: the view's window inside it is never painted over
            var h = CreateWindowExW(0, "static", "", 0x40000000 | 0x10000000 | 0x02000000, 0, 0, 100, 100, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            return new HandleRef(this, h);
        }

        protected override void DestroyWindowCore(HandleRef hwnd) => DestroyWindow(hwnd.Handle);
    }

    /// <summary>
    /// The window shows the full-screen library itself: Home, Movies and Games are the library view embedded in the window
    /// (flat, the normal pointer), with the same menu, layouts, artwork, logos, pages and hints as full screen. The other pages,
    /// and "Open in the window" on a page, show the classic WPF page. The full-screen button and the view's 3D switch open the
    /// same section full screen on the Odyssey.
    /// </summary>
    public partial class MainWindow
    {
        private static readonly HashSet<string> EmbedPages = new() { "PageDashboard", "PageLibrary", "PageGames" };
        private LibraryHost _host;
        private LibraryView _embed;
        private View3D _embedV;
        private string _embedPage;
        private int _embedGen;
        /// <summary>The next full-screen view starts in 3D (it was opened with the 3D switch / D).</summary>
        private bool _fullIn3D;

        /// <summary>A page was shown in the window: the library view for Home / Movies / Games, the WPF page otherwise.</summary>
        private void UpdateEmbedded(string page)
        {
            if (EmbedPages.Contains(page)) ShowEmbedded(page);
            else HideEmbedded();
        }

        private string CurrentNavPage() => NavButtons().FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? "PageDashboard";

        private async void ShowEmbedded(string page)
        {
            if (_embedPage == page && _embed != null) return;
            if (_embed != null && SwitchSectionInPlace(_embedV, page)) { _embedPage = page; return; }   // another section: the rows change, the view stays
            StopEmbedded();
            if (_gamesView != null || _libView != null) return;      // full screen is open: the window view comes back when it closes
            _embedPage = page;
            int gen = ++_embedGen;
            if (_host == null) { _host = new LibraryHost(); EmbedArea.Child = _host; }
            EmbedArea.Visibility = Visibility.Visible;
            PagesPanel.Visibility = Visibility.Hidden;
            WindowFrame.BorderThickness = new Thickness(0);         // the picture reaches every edge
            var v = new View3D();
            v.Build = page switch { "PageLibrary" => () => MovieRows3D(v), "PageGames" => () => GameRows3D(v), _ => () => HomeRows3D(v) };
            if (page != "PageGames") _lib ??= MediaLibrary.Load();
            List<LibraryRow> rows;
            try { rows = await Task.Run(() => v.Build()); }
            catch (Exception ex) { Log("window library: " + ex.Message); rows = new List<LibraryRow>(); }
            if (gen != _embedGen) return;
            if (rows.Count == 0) { HideEmbedded(); return; }        // nothing to show yet: the page with its set-up hints
            for (int i = 0; i < 50 && _host.Handle == IntPtr.Zero; i++) await Task.Delay(20);   // the host window is made when it is laid out
            if (gen != _embedGen || _host.Handle == IntPtr.Zero) return;
            var opt = new LibraryOptions
            {
                Title = page == "PageLibrary" ? "Movies" : page == "PageGames" ? "Games" : "OdySee",
                Section = page, Rows = rows, ParentWindow = _host.Handle,
                Hint = page == "PageGames" ? "Enter / A: play in 3D   ·   S / X: layout" : "Enter / A: play   ·   S / X: layout",
                Style = CurrentLibraryStyle, World = LibraryWorld.Classic, Worlds = false, Flat = true, SrWeave = false, HeadTracking = false,
            };
            opt.Sections = LibrarySections();
            opt.BackgroundClips = _cfg.LibraryAutoplay;
            opt.LoadPage = LoadPage3D; opt.PageAction = PageAction3D;
            opt.ItemPage = ItemPage3D; opt.ItemPageAction = ItemPageAction3D;
            v.Opt = opt;
            var view = new LibraryView(opt);
            v.View = view;
            view.StyleChanged += OnViewStyleChanged;
            view.SectionRequested += id => Dispatcher.BeginInvoke(new Action(() => NavigateTo(id)));
            view.ReportBugRequested += () => Dispatcher.BeginInvoke(new Action(OpenBugReport));     // another section, or "Open in the window"
            WireCorner(view);
            view.ThreeDChanged += on => Dispatcher.BeginInvoke(new Action(() => { if (on) { _fullIn3D = true; Open3D_Click(null, null); } }));   // 3D = full screen on the Odyssey, in 3D
            view.WindowCommand += cmd => Dispatcher.BeginInvoke(new Action(() =>
            {
                switch (cmd)
                {
                    case "full": Open3D_Click(null, null); break;
                    case "min": WindowState = WindowState.Minimized; break;
                    case "max": WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; break;
                    case "close": Close(); break;
                }
            }));
            view.PlayRequested += it => Dispatcher.BeginInvoke(new Action(() => EmbeddedPlay(it)));
            view.Failed += ex => Dispatcher.BeginInvoke(new Action(() => Log("window library: " + ex.Message)));
            _embed = view; _embedV = v; _v3 = v;
            view.StatusText = _setupStatus; view.StatusProgress = (float)_setupProgress;
            view.Start();
        }

        private void StopEmbedded()
        {
            var view = _embed;
            _embed = null; _embedPage = null; _embedGen++;
            if (_v3 == _embedV) _v3 = null;
            _embedV = null;
            view?.Stop();
        }

        private void HideEmbedded()
        {
            StopEmbedded();
            EmbedArea.Visibility = Visibility.Collapsed;
            PagesPanel.Visibility = Visibility.Visible;
            WindowFrame.BorderThickness = new Thickness(1);
            TxtEmbedTitle.Visibility = Visibility.Collapsed;
        }

        /// <summary>The game scan finished: the window view shows the games now (it fell back to the page while there were none).</summary>
        private void GamesChangedForWindowView()
        {
            var page = CurrentNavPage();
            if (!EmbedPages.Contains(page) || page == "PageLibrary") return;
            if (_embed != null && _embedPage == page) { var v = _embedV; Task.Run(() => v?.Rebuild()); }
            else UpdateEmbedded(page);
        }

        /// <summary>The window view comes back after a full-screen view closed.</summary>
        private void ResumeEmbedded() => Dispatcher.BeginInvoke(new Action(() => { if (_gamesView == null && _libView == null) UpdateEmbedded(CurrentNavPage()); }), System.Windows.Threading.DispatcherPriority.Background);

        /// <summary>Play from the window view: a game starts as on the Games page, a film in the player.</summary>
        private void EmbeddedPlay(LibraryItem it)
        {
            if (it.Tag is GameRow row)
            {
                LstGames.SelectedItem = row; LstGameTiles.SelectedItem = row;
                PlayGame_Click(null, null);
            }
            else if (it.File != null)
            {
                // the film switches the Hub to the classic player page; afterwards the window view comes back on the page it was on
                string page = CurrentNavPage();
                PlayFromLibrary(it.File, false);
                if (_playerConv != null) _embedReturnPage = page;
            }
        }

        /// <summary>The page whose window view started the film playing now (null: the film was started elsewhere).</summary>
        private string _embedReturnPage;
    }
}
