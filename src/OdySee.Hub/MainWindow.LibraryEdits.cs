using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OdySee.Games.Library;

namespace OdySee.HubApp
{
    /// <summary>
    /// The user's own changes to the libraries: other artwork per title (Steam for games, TMDB for films and shows), games
    /// added by hand (an .exe), and titles hidden from the lists and the 3D views. In the window from the tiles' context menu;
    /// the 3D views have the same as a title page (MainWindow.ItemPage3D).
    /// </summary>
    public partial class MainWindow
    {
        private CheckBox _chkGamesHidden, _chkLibHidden;

        private bool IsHidden(GameRow r) => _cfg.HiddenGames.Contains(r.Game.Key);
        /// <summary>The games the lists and the 3D views show (not hidden).</summary>
        private List<GameRow> VisibleRows => _rows.Where(r => !IsHidden(r)).ToList();
        /// <summary>The films and episodes the library shows (not hidden).</summary>
        private IEnumerable<MediaLibrary.Entry> VisibleEntries => (_lib ??= MediaLibrary.Load()).Entries.Where(e => !e.Hidden);

        /// <summary>The Games page's extra controls and context menus (made here, so the page's XAML stays as it is).</summary>
        private void InitGameEdits()
        {
            if (_chkGamesHidden != null) return;
            if (ChkOnlyProfiled.Parent is Panel bar)
            {
                var add = new Button { Style = (Style)FindResource("GhostButton"), Content = Lang.T("Add game…"), MinHeight = 34, ToolTip = Lang.T("Add a game by its .exe (it shows in the list and the 3D library like the games found in your stores)") };
                add.Click += (s, e) => AddGame_Click();
                bar.Children.Insert(bar.Children.IndexOf(ChkOnlyProfiled), add);
                _chkGamesHidden = new CheckBox { Content = Lang.T("Show hidden"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), Visibility = Visibility.Collapsed, ToolTip = Lang.T("Show the hidden games too (right-click one to show it in the library again)") };
                _chkGamesHidden.Click += (s, e) => FilterGames_Changed(null, null);
                bar.Children.Insert(bar.Children.IndexOf(ChkOnlyProfiled) + 1, _chkGamesHidden);
            }
            foreach (var list in new ListBox[] { LstGameTiles, LstGames })
            {
                list.ContextMenu = DarkMenu();
                list.ContextMenuOpening += (s, e) =>
                {
                    // the item under the pointer becomes the selection, then the menu is about that game
                    if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement((ItemsControl)s, d) is ListBoxItem li) ((ListBox)s).SelectedItem = li.DataContext;
                    FillGameMenu(((FrameworkElement)s).ContextMenu, SelectedRow);
                };
            }
        }

        private void UpdateGamesHiddenBox()
        {
            if (_chkGamesHidden == null) return;
            int n = _rows.Count(IsHidden);
            _chkGamesHidden.Content = $"Show hidden ({n})";
            _chkGamesHidden.Visibility = n > 0 || _chkGamesHidden.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private ContextMenu DarkMenu() => new ContextMenu
        {
            Background = new SolidColorBrush(Color.FromRgb(0x13, 0x16, 0x1D)), Foreground = (Brush)FindResource("Text"),
            BorderBrush = (Brush)FindResource("CardBorder"), Padding = new Thickness(2, 4, 2, 4),
        };

        private MenuItem Item(string text, Action a, string glyph = null)
        {
            var mi = new MenuItem { Header = text, Foreground = (Brush)FindResource("Text"), Padding = new Thickness(6, 6, 18, 6) };
            if (glyph != null) mi.Icon = new TextBlock { FontFamily = (FontFamily)FindResource("Icons"), Text = glyph, FontSize = 14 };
            mi.Click += (s, e) => a();
            return mi;
        }

        private void FillGameMenu(ContextMenu m, GameRow r)
        {
            m.Items.Clear();
            if (r != null)
            {
                m.Items.Add(Item(Lang.T("Choose artwork…"), () => OpenArtPicker(GameArtSource(r), ArtKind.Cover), ""));
                m.Items.Add(IsHidden(r) ? Item(Lang.T("Show in the library again"), () => SetGameHidden(r, false), "") : Item(Lang.T("Hide from the library"), () => SetGameHidden(r, true), ""));
                if (r.IsManual)
                {
                    m.Items.Add(Item(Lang.T("Edit name and Steam id…"), () => EditManualGame(r), ""));
                    m.Items.Add(Item(Lang.T("Remove from the library"), () => RemoveManualGame(r), ""));
                }
                m.Items.Add(new Separator());
            }
            m.Items.Add(Item(Lang.T("Add a game…"), AddGame_Click, ""));
        }

        // ---------------------------------------------------------------- hiding
        private void SetGameHidden(GameRow r, bool hide)
        {
            _cfg.HiddenGames.Remove(r.Game.Key);
            if (hide) _cfg.HiddenGames.Add(r.Game.Key);
            _cfg.Save();
            Log("games: " + r.Title + (hide ? " hidden (Show hidden brings it back)" : " shows in the library again"));
            FilterGames_Changed(null, null);
            _homeGamesSig = null; _homeRecentSig = null; RefreshHome();
        }

        private void SetEntryHidden(MediaLibrary.Entry e, bool hide)
        {
            e.Hidden = hide;
            try { _lib.Save(); } catch { }
            Log("library: " + Label(e) + (hide ? " hidden" : " shows in the library again"));
            ShowLibraryGrid();
            _homeMoviesSig = null; _homeRecentSig = null; RefreshHome();
        }

        /// <summary>The movie page's "Show hidden" box (made here, beside the folder buttons).</summary>
        private void InitLibEdits()
        {
            if (_chkLibHidden != null || BtnLibScan.Parent is not Panel p) return;
            _chkLibHidden = new CheckBox { Content = Lang.T("Show hidden"), Margin = new Thickness(2, 10, 0, 0), Visibility = Visibility.Collapsed, ToolTip = Lang.T("Show the hidden titles too (right-click one to show it again)") };
            _chkLibHidden.Click += (s, e) => ShowLibraryGrid();
            p.Children.Add(_chkLibHidden);
        }

        private void UpdateLibHiddenBox()
        {
            InitLibEdits();
            if (_chkLibHidden == null || _lib == null) return;
            int n = _lib.Entries.Count(x => x.Hidden);
            _chkLibHidden.Content = $"Show hidden ({n})";
            _chkLibHidden.Visibility = n > 0 || _chkLibHidden.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>The context menu of a film's poster (library page and start page).</summary>
        private ContextMenu EntryMenu(MediaLibrary.Entry e)
        {
            var m = DarkMenu();
            m.Opened += (s, a) =>
            {
                m.Items.Clear();
                m.Items.Add(Item(Lang.T("Choose artwork…"), () => OpenArtPicker(MovieArtSource(e), ArtKind.Cover), ""));
                m.Items.Add(e.Hidden ? Item(Lang.T("Show in the library again"), () => SetEntryHidden(e, false), "") : Item(Lang.T("Hide from the library"), () => SetEntryHidden(e, true), ""));
            };
            m.Items.Add(new MenuItem());   // WPF opens a menu only with an item in it
            return m;
        }

        // ---------------------------------------------------------------- artwork
        private void OpenArtPicker(ArtSource src, ArtKind kind)
        {
            try { new ArtPickerWindow(src, kind) { Owner = this }.ShowDialog(); }
            catch (Exception ex) { Log("artwork: " + ex.Message); }
        }

        private readonly Dictionary<object, ArtSource> _artSources = new();

        private ArtSource GameArtSource(GameRow r)
        {
            if (_artSources.TryGetValue(r, out var s)) return s;
            return _artSources[r] = new ArtSource
            {
                Title = r.Title,
                List = k => r.ArtSteamId == null && !SteamGridDb.Enabled
                    ? Task.FromException<List<ArtOption>>(new InvalidOperationException(Lang.T(r.IsManual
                        ? "No Steam app id for this game: right-click it → Edit to set one, add a SteamGridDB key (Settings → Online services), or use a picture from a file."
                        : "This game is not on Steam: add a SteamGridDB key (Settings → Online services) for more pictures, or use a picture from a file.")))
                    : GameArtOptionsAsync(r, k),
                Thumb = SteamArt.Thumb,
                CurrentId = k => SteamArt.ChosenId(r.ArtKey, k),
                Choose = (k, o) => { if (o == null) { SteamArt.Reset(r.ArtKey, k); return true; } return SteamArt.Choose(r.ArtKey, k, o); },
                FromFile = (k, f) => SteamArt.SetFile(r.ArtKey, k, f),
                Changed = k => OnGameArtChanged(r, k),
            };
        }

        /// <summary>A game's pictures: Steam's (client and store) first, then SteamGridDB's (with the user's key).</summary>
        private static async Task<List<ArtOption>> GameArtOptionsAsync(GameRow r, ArtKind k)
        {
            var steam = r.ArtSteamId != null ? SteamArt.OptionsAsync(r.ArtSteamId, k) : Task.FromResult(new List<ArtOption>());
            var sgdb = SteamGridDb.OptionsAsync(r.ArtSteamId, r.Title, k);
            await Task.WhenAll(steam, sgdb);
            var list = steam.Result.Concat(sgdb.Result).ToList();
            if (list.Count == 0 && r.ArtSteamId == null) throw new InvalidOperationException(Lang.T("SteamGridDB has no pictures for this title (or the key is wrong). Use a picture from a file."));
            return list;
        }

        private ArtSource MovieArtSource(MediaLibrary.Entry e)
        {
            if (_artSources.TryGetValue(e, out var s)) return s;
            return _artSources[e] = new ArtSource
            {
                Title = e.Title + (e.Kind == "tv" ? Lang.T(" (all episodes)") : e.Year > 0 ? " (" + e.Year + ")" : ""),
                List = k => MediaLibrary.ImageOptionsAsync(_cfg.TmdbApiKey, e.Kind, e.TmdbId, k),
                Thumb = MediaLibrary.Thumb,
                CurrentId = k => k switch { ArtKind.Cover => e.PosterPath, ArtKind.Hero => e.BackdropPath, _ => e.LogoPath },
                HasDefault = k => k == ArtKind.Logo,                // TMDB's first logo; posters and backdrops are all TMDB's own
                Choose = (k, o) => { _lib.Choose(e, k, o); return true; },
                Changed = k => OnMovieArtChanged(e, k),
            };
        }

        private void OnGameArtChanged(GameRow r, ArtKind k)
        {
            Log("games: " + r.Title + ": " + ArtSource.KindLabel(k).ToLowerInvariant() + " changed");
            r.ArtVersion++;
            if (k == ArtKind.Cover) { r.Cover = null; _ = LoadGameArtAsync(new List<GameRow> { r }); }
            _homeGamesSig = null; _homeRecentSig = null;
            Dispatcher.BeginInvoke(new Action(RefreshHome), System.Windows.Threading.DispatcherPriority.Background);
            Refresh3DItems(r);
        }

        /// <summary>After a new SteamGridDB key: the games still without a cover try again; the start page and 3D view follow.</summary>
        private async void ReloadGameArt()
        {
            var rows = _rows.Where(r => r.Cover == null).ToList();
            if (rows.Count == 0) return;
            try { await LoadGameArtAsync(rows); } catch { }
            foreach (var r in rows.Where(r => r.Cover != null)) { r.ArtVersion++; Refresh3DItems(r); }
            _homeGamesSig = null; _homeRecentSig = null; RefreshHome();
        }

        private void OnMovieArtChanged(MediaLibrary.Entry e, ArtKind k)
        {
            Log("library: " + e.Title + ": " + ArtSource.KindLabel(k).ToLowerInvariant() + " changed");
            ShowLibraryGrid();
            _homeMoviesSig = null; _homeRecentSig = null; RefreshHome();
            foreach (var x in _lib.Same(e).ToList()) Refresh3DItems(x);
        }

        // ---------------------------------------------------------------- games added by hand
        private static InstalledGame ManualToGame(ManualGame m) => new InstalledGame
        {
            Store = GameStore.Manual, StoreId = m.Exe, LaunchExe = m.Exe, InstallDir = Path.GetDirectoryName(m.Exe),
            Title = string.IsNullOrWhiteSpace(m.Title) ? Path.GetFileNameWithoutExtension(m.Exe) : m.Title.Trim(),
        };

        private async void AddGame_Click()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = Lang.T("Add a game: its program file"), Filter = Lang.T("Programs|*.exe|All files|*.*") };
            if (dlg.ShowDialog(this) != true) return;
            string exe = dlg.FileName;
            if (_cfg.ManualGames.Any(m => string.Equals(m.Exe, exe, StringComparison.OrdinalIgnoreCase)) || _rows.Any(r => string.Equals(r.Exe, exe, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(this, Lang.T("This game is already in the library."), Lang.T("Add game"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            string name = null;
            try { var vi = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe); name = !string.IsNullOrWhiteSpace(vi.ProductName) ? vi.ProductName.Trim() : null; } catch { }
            var m = new ManualGame { Exe = exe, Title = name ?? Path.GetFileNameWithoutExtension(exe) };
            if (!new ManualGameWindow(m, true) { Owner = this }.ShowDialog().GetValueOrDefault()) return;
            _cfg.ManualGames.Add(m); _cfg.Save();
            Log("games: added " + m.Title + " (" + exe + ")");
            await ScanGamesAsync();
            var row = _rows.FirstOrDefault(r => r.IsManual && string.Equals(r.Game.LaunchExe, exe, StringComparison.OrdinalIgnoreCase));
            if (row != null) { NavigateTo("PageGames"); LstGames.SelectedItem = row; LstGameTiles.SelectedItem = row; LstGameTiles.ScrollIntoView(row); }
        }

        private async void EditManualGame(GameRow r)
        {
            var m = _cfg.ManualGames.FirstOrDefault(x => string.Equals(x.Exe, r.Game.LaunchExe, StringComparison.OrdinalIgnoreCase));
            if (m == null) return;
            var copy = new ManualGame { Exe = m.Exe, Title = m.Title, SteamAppId = m.SteamAppId };
            if (!new ManualGameWindow(copy, false) { Owner = this }.ShowDialog().GetValueOrDefault()) return;
            m.Title = copy.Title; m.SteamAppId = copy.SteamAppId; _cfg.Save();
            _artSources.Remove(r);
            await ScanGamesAsync();
        }

        private async void RemoveManualGame(GameRow r)
        {
            if (MessageBox.Show(this, string.Format(Lang.T("Remove {0} from the library? The game itself stays where it is."), r.Title), Lang.T("Remove game"), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            RemoveManual(r);
            await ScanGamesAsync();
        }

        /// <summary>Takes a hand-added game out of the library (the 3D view asks itself).</summary>
        private void RemoveManual(GameRow r)
        {
            _cfg.ManualGames.RemoveAll(x => string.Equals(x.Exe, r.Game.LaunchExe, StringComparison.OrdinalIgnoreCase));
            _cfg.HiddenGames.Remove(r.Game.Key);
            _cfg.RecentlyPlayed.Remove("game:" + r.Game.Key);
            _cfg.Save();
            Log("games: removed " + r.Title + " from the library");
        }
    }

    /// <summary>Name and (optional) Steam app id of a game added by hand; "Find on Steam" looks the name up in the store.</summary>
    public sealed class ManualGameWindow : Window
    {
        public ManualGameWindow(ManualGame m, bool adding)
        {
            Title = adding ? Lang.T("Add game") : Lang.T("Edit game");
            Width = 560; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            object R(string k) => Application.Current?.TryFindResource(k);
            Background = R("Bg") as Brush ?? Brushes.Black; Foreground = R("Text") as Brush ?? Brushes.White;
            var sp = new StackPanel { Margin = new Thickness(24) };
            sp.Children.Add(new TextBlock { Text = adding ? Lang.T("ADD GAME") : Lang.T("EDIT GAME"), Style = R("Overline") as Style });
            sp.Children.Add(new TextBlock { Text = m.Exe, Style = R("Hint") as Style, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 14) });
            sp.Children.Add(new TextBlock { Text = "Name", Margin = new Thickness(0, 0, 0, 4) });
            var name = new TextBox { Text = m.Title ?? "", MinHeight = 30, Padding = new Thickness(6, 4, 6, 4) };
            sp.Children.Add(name);
            sp.Children.Add(new TextBlock { Text = Lang.T("Steam app id (optional: the game's cover, background and logo come from Steam)"), Margin = new Thickness(0, 14, 0, 4), TextWrapping = TextWrapping.Wrap });
            var row = new DockPanel();
            var find = new Button { Content = Lang.T("Find on Steam"), Style = R("GhostButton") as Style, MinHeight = 30, Margin = new Thickness(8, 0, 0, 0) };
            DockPanel.SetDock(find, Dock.Right); row.Children.Add(find);
            var id = new TextBox { Text = m.SteamAppId ?? "", MinHeight = 30, Padding = new Thickness(6, 4, 6, 4) };
            row.Children.Add(id);
            sp.Children.Add(row);
            var found = new ListBox { MaxHeight = 160, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
            found.SelectionChanged += (s, e) => { if (found.SelectedItem is ListBoxItem li && li.Tag is string sid) id.Text = sid; };
            sp.Children.Add(found);
            var status = new TextBlock { Style = R("Hint") as Style, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
            sp.Children.Add(status);
            find.Click += async (s, e) =>
            {
                status.Text = Lang.T("Searching the Steam store …"); found.Items.Clear();
                var hits = await SteamArt.SearchAsync(name.Text);
                foreach (var (sid, n) in hits) found.Items.Add(new ListBoxItem { Content = n + "   (" + sid + ")", Tag = sid });
                found.Visibility = hits.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                status.Text = hits.Count == 0 ? Lang.T("Nothing found under this name.") : Lang.T("Pick the game to use its Steam artwork.");
            };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            var ok = new Button { Content = adding ? Lang.T("Add") : Lang.T("Save"), Style = R("AccentButton") as Style, MinWidth = 100, MinHeight = 34, IsDefault = true };
            var cancel = new Button { Content = "Cancel", Style = R("GhostButton") as Style, MinWidth = 100, MinHeight = 34, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
            ok.Click += (s, e) =>
            {
                string sid = id.Text.Trim();
                if (sid.Length > 0 && !sid.All(char.IsDigit)) { status.Text = Lang.T("The Steam app id is a number (the one in the game's store address)."); return; }
                m.Title = string.IsNullOrWhiteSpace(name.Text) ? Path.GetFileNameWithoutExtension(m.Exe) : name.Text.Trim();
                m.SteamAppId = sid.Length > 0 ? sid : null;
                DialogResult = true;
            };
            buttons.Children.Add(ok); buttons.Children.Add(cancel);
            sp.Children.Add(buttons);
            Content = sp;
        }
    }
}
