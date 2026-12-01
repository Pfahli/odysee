using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace OdySee.HubApp
{
    /// <summary>
    /// The game library (and the start page) full screen in 3D on the Odyssey — the same view as the movie library: covers,
    /// rows, keyboard, mouse or controller. A game starts with "Play in 3D", a film in the 3D player.
    /// </summary>
    public partial class MainWindow
    {
        private OdySee.Convert.LibraryView _gamesView;

        /// <summary>The Odyssey 3D's monitor device name, or null (asks Windows; the 2D -> 3D page's list may be empty).</summary>
        private static string OdysseyMonitor() => System.Windows.Forms.Screen.AllScreens.Select(s => s.DeviceName).FirstOrDefault(IsOdyssey3D);

        private OdySee.Convert.BackdropDepth _backDepth;

        /// <summary>The game's cover (the chosen one, else Steam's), decoded for a tile; null without one. Blocking.</summary>
        private static (byte[] bgra, int w, int h)? GamePoster(GameRow r)
        {
            string f = null;
            try { f = SteamInfo.CoverAsync(r.ArtKey, r.Title).GetAwaiter().GetResult(); } catch { }
            return f != null && File.Exists(f) ? DecodeBgra(f, 342) : null;
        }

        /// <summary>A game as a tile of the 3D views. Blocking (the cover may be fetched): call it on a worker thread.</summary>
        private static OdySee.Convert.LibraryItem GameToItem(GameRow r)
        {
            var poster = GamePoster(r);
            var meta = new List<string> { r.LayerLabel };
            if (r.Support?.StoryModeOnly == true) meta.Add(Lang.T("Story Mode only"));   // GTA V: started without BattlEye for 3D
            if (!string.IsNullOrEmpty(r.RatingText)) meta.Add(r.RatingText.Replace("★ ", "SteamDB "));   // the label font has no star
            meta.Add(r.Store);
            return new OdySee.Convert.LibraryItem
            {
                Title = r.Title, Meta = string.Join("   ·   ", meta), Overview = GameOverview(r), Tag = r,
                Poster = poster?.bgra, PosterW = poster?.w ?? 0, PosterH = poster?.h ?? 0,
                // Steam key art behind the focused game (turned into 3D by the depth AI when that option is on)
                LoadBackdrop = () => DecodeFull(SteamInfo.HeroFile(r.ArtKey, r.Title)),   // the chosen picture first, in its full size
                LoadLogo = () => { var logo = SteamInfo.LogoFile(r.ArtKey, r.Title); return logo == null ? null : DecodeBgra(logo, 800); },
            };
        }

        /// <summary>
        /// The text under a game's title in the 3D views: what the game is (Steam's short description) and, in one plain
        /// sentence, how OdySee brings it into 3D. Blocking (the description may be fetched).
        /// </summary>
        private static string GameOverview(GameRow r)
        {
            string desc = null;
            try { desc = SteamInfo.DescriptionAsync(r.ArtKey, Lang.Code).GetAwaiter().GetResult(); } catch { }
            desc ??= r.Game.Description == null ? null : Lang.T(r.Game.Description);   // games without a Steam page (OpenCiM)
            if (desc is { Length: > 320 }) { int cut = desc.LastIndexOf(' ', 320); desc = desc[..(cut > 200 ? cut : 320)].TrimEnd(',', ';', ' ') + " …"; }
            string td = ThreeDLine(r);
            return string.IsNullOrWhiteSpace(desc) ? td : desc.TrimEnd() + " " + td;   // one paragraph: DrawText ignores a bare \n, and a break would push the 3D line out of the two lines   // the rows show about two lines: a short description still leaves room for the 3D line
        }

        /// <summary>How the game comes into 3D, said for players (the technical reason stays in the list's tooltip).</summary>
        private static string ThreeDLine(GameRow r)
        {
            var s = r.Support;
            if (s == null) return "";
            string line = s.Layer switch
            {
                OdySee.Games.Compatibility.SupportLayer.Native => Lang.T("3D: Samsung supports this game natively in the Odyssey 3D Hub."),
                OdySee.Games.Compatibility.SupportLayer.BuiltIn => Lang.T("3D: built into the game. It draws a picture for each eye and shows them in 3D on the Odyssey itself."),
                OdySee.Games.Compatibility.SupportLayer.Wiz3D => Lang.T("3D: true stereo with wiz3D. The game draws its own picture for each eye."),
                OdySee.Games.Compatibility.SupportLayer.Geo11 => Lang.T("3D: true stereo with geo-11 (3Dmigoto). The game draws its own picture for each eye."),
                OdySee.Games.Compatibility.SupportLayer.SbsMod => Lang.T("3D: true stereo with the StereoCraft mod. Minecraft draws a picture for each eye, OdySee shows them in 3D."),
                OdySee.Games.Compatibility.SupportLayer.Vk3d or OdySee.Games.Compatibility.SupportLayer.Ogl3d or OdySee.Games.Compatibility.SupportLayer.Dx12_3d
                    => Lang.T("3D: true stereo through the {0} wrapper. Generic, without a fix made for this game.").Replace("{0}", r.LayerLabel),
                _ when s.AntiCheat => Lang.T("3D: depth from the 2D picture by AI. Safe with anti-cheat: nothing is placed in the game folder."),
                _ => Lang.T("3D: depth from the 2D picture by AI. Works with any game."),
            };
            if (s.StoryModeOnly) line += " " + Lang.T("Story Mode only: OdySee starts it without BattlEye.");
            // a game that needs work first: point to its guide while a step OdySee can check is still open
            var guide = GuideFor(r);
            if (guide != null && guide.Steps.Any(st => st.Check is not (null or "odyssey.usb") && OdySee.Games.Guides.GuideChecks.Run(st.Check).Ok == false))
                line = Lang.T("Needs setup: the step-by-step guide is on the game's page (I, controller Y or right click).") + " " + line;
            return line;
        }

        private async void GamesOpen3D_Click(object sender, RoutedEventArgs e)
        {
            if (_gamesView != null || _libView != null) return;
            if (_rows.Count == 0) { Log("games: no games found yet"); return; }
            if (!CheckOdysseyUsb("3D game library")) return;
            var v = new View3D();
            v.Build = () => GameRows3D(v);
            var opt = await Task.Run(() =>
            {
                var o = new OdySee.Convert.LibraryOptions { Title = "Games", Section = "PageGames", Hint = "Enter / A: play in 3D   ·   Esc / B: back   ·   S / X: layout" };
                o.Rows = v.Build();
                return o;
            });
            OpenLibraryView(opt, "game library", v);
        }

        /// <summary>Opens a 3D library view on the Odyssey: games start with "Play in 3D", films play full screen in the 3D player.</summary>
        private void OpenLibraryView(OdySee.Convert.LibraryOptions opt, string what, View3D v)
        {
            _v3 = v; v.Opt = opt;
            opt.Monitor = OdysseyMonitor();
            opt.SrWeave = OdySee.Convert.Native.SrWeaver.IsInstalled && OdysseyConnected();
            opt.World = CurrentWorld;
            if (opt.World == OdySee.Convert.LibraryWorld.Moon) EnsureWorldTexturesAsync().Wait(15000);   // real earth / moon maps (cached after the first time)
            opt.Style = CurrentLibraryStyle; opt.HeadTracking = _cfg.LibraryHeadTracking; ApplyLibDepth(opt);
            PrepareLibrary(opt, what);
            var view = new OdySee.Convert.LibraryView(opt);
            v.View = view;
            WireLibrary3D(view, opt);
            view.WorldChanged += OnViewWorldChanged;
            view.StyleChanged += OnViewStyleChanged;
            view.PlayRequested += it => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (it.Tag is GameRow row) { PlayGameFromView(view, row); return; }
                _gamesView = null; view.Stop();
                if (it.File != null) { _playerNextFull = true; PlayFromLibrary(it.File, false); }
            }));
            view.Failed += ex => Dispatcher.BeginInvoke(new Action(() => Log(what + ": " + ex.Message)));
            view.Closed += () => Dispatcher.BeginInvoke(new Action(() => { if (_v3?.View == view) _v3 = null; if (_gamesView != view) return; _gamesView = null; StopOdysseyWeave(); ResumeEmbedded(); }));
            _gamesView = view;
            view.Start();
            Log($"{what}: open in 3D, {opt.Rows.Sum(r => r.Items.Count)} tiles in {opt.Rows.Count} rows");
        }
        /// <summary>Shared by every 3D library view: 3D backdrops (depth AI), the remembered 3D / flat state, the lens.</summary>
        private void PrepareLibrary(OdySee.Convert.LibraryOptions opt, string what)
        {
            if (_cfg.LibraryBackdrop3D) { _backDepth ??= OdySee.Convert.BackdropDepth.TryCreate(); if (_backDepth != null) opt.BackdropDepth = _backDepth.Run; else Log("3D backgrounds: no depth model installed (Settings → 3D Conversion)"); }
            opt.Flat = !_fullIn3D; _fullIn3D = false;                 // the libraries start in 2D (in 3D when the window view's 3D switch opened them)
            opt.Sections = LibrarySections();
            opt.BackgroundClips = _cfg.LibraryAutoplay;
            opt.Worlds = WorldsEnabled;
            opt.LoadPage = LoadPage3D; opt.PageAction = PageAction3D;   // the window's pages inside the full-screen view
            opt.ItemPage = ItemPage3D; opt.ItemPageAction = ItemPageAction3D;   // a title's own page: artwork, hide, remove
            if (opt.SrWeave) { _weaveSet3D = true; _ = Set3D(!opt.Flat, what + (opt.Flat ? " (flat)" : " (LeiaSR weaver)")); }
        }

        /// <summary>The 3D switch in the view: the lens follows it (the view weaves while 3D is on; flat = the panel in 2D, sharp).</summary>
        private void WireLibrary3D(OdySee.Convert.LibraryView view, OdySee.Convert.LibraryOptions opt)
        {
            view.ThreeDChanged += on => Dispatcher.BeginInvoke(new Action(() =>
            {
                Log("library: " + (on ? "3D" : "flat"));
                if (on && !CheckOdysseyUsb("3D library")) { opt.Flat = true; return; }   // cancelled: the view stays flat
                if (opt.SrWeave) ApplyLibraryLens(on);
            }));
            view.SectionRequested += id => Dispatcher.BeginInvoke(new Action(() => SwitchFromLibraryView(id)));
            view.ReportBugRequested += () => Dispatcher.BeginInvoke(new Action(OpenBugReport));
            view.DepthPanelRequested += () => Dispatcher.BeginInvoke(new Action(ToggleGamePanel));   // right click on the 3D switch
            WireCorner(view);
        }

        /// <summary>Settings pages opened from another page (its "Open …" button), not listed themselves.</summary>
        private static string SubPageParent(string page) => page switch
        {
            "PageLog" => "PageAdvanced",
            "PageHub" => "Sub.SamsungHub",
            _ => SettingSubPages.FirstOrDefault(s => s.id == page).parent,
        };

        /// <summary>The window's sidebar as the 3D view's menu: same order, names and icons; Home, Movies and Games are 3D views.</summary>
        private List<OdySee.Convert.LibrarySection> LibrarySections()
        {
            var list = new List<OdySee.Convert.LibrarySection>();
            foreach (var rb in NavButtons())
            {
                if (rb.GroupName != "nav" || rb.Tag is not string page) continue;
                bool sub = rb.Visibility != Visibility.Visible && SubPageParent(page) != null;   // hidden in the menu, opened from its parent page
                if (rb.Visibility != Visibility.Visible && !sub) continue;
                string glyph = (rb.Content as StackPanel)?.Children.OfType<TextBlock>().FirstOrDefault()?.Text;
                string label = System.Windows.Automation.AutomationProperties.GetName(rb);
                list.Add(new OdySee.Convert.LibrarySection { Id = page, Label = label, Glyph = glyph, InWindow = page is not ("PageDashboard" or "PageLibrary" or "PageGames"), HasPage = page is not ("PageDashboard" or "PageLibrary" or "PageGames"), IsSetting = IsInside(rb, NavSettings), Hidden = sub, ParentId = sub ? SubPageParent(page) : null });
            }
            foreach (var (id, parent, label, glyph) in SettingSubPages)
                list.Add(new OdySee.Convert.LibrarySection { Id = id, Label = Lang.T(label), Glyph = glyph, InWindow = true, HasPage = true, IsSetting = true, Hidden = true, ParentId = parent });
            return list;                                              // the window's order: apps, then the settings (behind one "Settings" entry)
        }

        /// <summary>A section picked in a 3D view's menu: another 3D view opens in its place, a page opens in the window (3D off).</summary>
        /// <summary>Leaves a full-screen view and starts the game the way the Games page does.</summary>
        private void PlayGameFromView(OdySee.Convert.LibraryView view, GameRow row)
        {
            if (Demo.On) { Log("demo mode: no game is started"); return; }
            if (_gamesView == view) _gamesView = null;
            if (_libView == view) { _libView = null; HandMediaStop(); }
            view.Stop();
            StopOdysseyWeave();
            NavigateTo("PageGames");
            LstGames.SelectedItem = row; LstGameTiles.SelectedItem = row;
            PlayGame_Click(null, null);
        }

        /// <summary>Home, Movies and Games in the running view: only the rows change (no new window, no reload).</summary>
        private bool SwitchSectionInPlace(View3D v, string id)
        {
            if (v?.View == null || v.Opt == null || !EmbedPages.Contains(id)) return false;
            if (id != "PageGames") _lib ??= MediaLibrary.Load();
            v.Build = id switch { "PageLibrary" => () => MovieRows3D(v), "PageGames" => () => GameRows3D(v), _ => () => HomeRows3D(v) };
            v.Opt.Section = id;
            v.Opt.Title = id == "PageLibrary" ? "Movies" : id == "PageGames" ? "Games" : "OdySee";
            Task.Run(() => v.Rebuild());
            Log("library: " + id + " in place");
            return true;
        }

        private void SwitchFromLibraryView(string id)
        {
            while (id != null && id.StartsWith("Sub.")) id = SubPageParent(id);   // a sub-page of the 3D settings: its page in the window
            if (id == null) return;
            if ((_gamesView != null || _libView != null) && SwitchSectionInPlace(_v3, id)) return;   // full screen: switch the rows, keep the view
            var g = _gamesView; var l = _libView;
            if (l != null) { _cfg.LibraryFocusRow = l.FocusRow; _cfg.LibraryFocusIndex = l.FocusIndex; _cfg.Save(); }
            _gamesView = null; _libView = null;                       // their Closed handlers then leave the 3D state alone
            g?.Stop(); l?.Stop();
            if (l != null) HandMediaStop();
            Log("library: menu -> " + id);
            switch (id)
            {
                case "PageDashboard": HomeOpen3D_Click(null, null); break;
                case "PageLibrary": LibOpen3D_Click(null, null); break;
                case "PageGames": GamesOpen3D_Click(null, null); break;
                default:
                    StopOdysseyWeave();
                    NavigateTo(id);
                    if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                    Activate();
                    break;
            }
        }

        private static bool IsInside(DependencyObject d, DependencyObject panel) { for (; d != null; d = LogicalTreeHelper.GetParent(d)) if (d == panel) return true; return false; }

        private bool _lensWant, _lensBusy;
        /// <summary>Set3D ignores calls while the monitor is switching; quick toggles end on the last state.</summary>
        private async void ApplyLibraryLens(bool on)
        {
            _lensWant = on;
            if (_lensBusy) return;
            _lensBusy = true;
            try
            {
                bool w;
                do { w = _lensWant; while (_switching3D) await Task.Delay(100); await Set3D(w, "library 3D switch"); }
                while (w != _lensWant);
            }
            finally { _lensBusy = false; }
        }
    }
}
