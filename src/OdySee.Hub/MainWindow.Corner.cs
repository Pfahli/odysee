using System.Threading.Tasks;
using System.Windows;
using OdySee.Convert;

namespace OdySee.HubApp
{
    /// <summary>
    /// The 3D views' corner buttons (bottom right): Games "Reload" (scan the stores again, e.g. after installing a game) and
    /// "Add game" (a program file by hand); Movies "Reload" (scan the film folders again) and "Add folder".
    /// </summary>
    public partial class MainWindow
    {
        private CornerButton[] _gameCorner, _movieCorner;

        private void WireCorner(LibraryView view)
        {
            _gameCorner ??= new[] { new CornerButton("games-reload", "", Lang.T("Reload")), new CornerButton("games-add", "", Lang.T("Add game")) };
            _movieCorner ??= new[] { new CornerButton("movies-reload", "", Lang.T("Reload")), new CornerButton("movies-add", "", Lang.T("Add folder")) };
            var games = _gameCorner; var movies = _movieCorner;
            view.CornerButtons = section => section == "PageGames" ? games : section == "PageLibrary" ? movies : null;
            view.CornerAction += id => Dispatcher.BeginInvoke(new Action(() => CornerAction(view, id)));
        }

        private bool _cornerBusy;

        private async void CornerAction(LibraryView view, string id)
        {
            bool fullScreen = view == _libView || view == _gamesView;
            switch (id)
            {
                case "games-reload":
                case "movies-reload":
                    if (_cornerBusy) return;
                    _cornerBusy = true;
                    view.StatusText = Lang.T(id == "games-reload" ? "Looking for games …" : "Looking for films …");
                    try
                    {
                        if (id == "games-reload") await ScanGamesAsync();
                        else if (_libBusy) { Log("library: a film scan is already running"); return; }
                        else await LibraryScanAsync();
                        var v = _v3;
                        if (v?.View == view) await Task.Run(() => v.Rebuild());
                        Log("library: reloaded from the 3D view (" + (id == "games-reload" ? "games" : "films") + ")");
                    }
                    catch (Exception ex) { Log("library: reload failed: " + ex.Message); }   // async void: an escaping exception would end the Hub
                    finally { _cornerBusy = false; view.StatusText = _setupStatus; }
                    break;
                case "games-add":
                    // the file dialog belongs to the window: full screen goes back to the window first
                    if (fullScreen) LeaveFullScreenTo("PageGames");
                    AddGame_Click();
                    break;
                case "movies-add":
                    if (fullScreen) LeaveFullScreenTo("PageLibrary");
                    LibAddFolder_Click(null, null);
                    break;
            }
        }

        /// <summary>
        /// Closes the full-screen 3D view and shows <paramref name="page"/> in the window (for a dialog of the window).
        /// SwitchFromLibraryView keeps full screen for Home, Movies and Games (it only swaps the rows).
        /// </summary>
        private void LeaveFullScreenTo(string page)
        {
            var g = _gamesView; var l = _libView;
            if (l != null) { _cfg.LibraryFocusRow = l.FocusRow; _cfg.LibraryFocusIndex = l.FocusIndex; _cfg.Save(); }
            _gamesView = null; _libView = null;                       // their Closed handlers then leave the 3D state alone
            g?.Stop(); l?.Stop();
            if (l != null) HandMediaStop();
            StopOdysseyWeave();
            NavigateTo(page);
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }
    }
}
