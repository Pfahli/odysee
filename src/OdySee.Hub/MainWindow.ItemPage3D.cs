using System.IO;
using OdySee.Convert;

namespace OdySee.HubApp
{
    /// <summary>
    /// The 3D views' rows (built again when titles are hidden or shown, keeping the tiles that stay) and a title's own page in
    /// the view (I / controller Y / right click): other cover, logo and background as picture strips, hide / show again, remove a
    /// game added by hand, the hidden titles. The choices are the same as in the window (MainWindow.LibraryEdits).
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>The open 3D view: its tiles by title (game row, film entry, file), and how to build its rows again.</summary>
        private sealed class View3D
        {
            public LibraryView View;
            public LibraryOptions Opt;
            public Func<List<LibraryRow>> Build;
            private readonly Dictionary<object, LibraryItem> _items = new();
            /// <summary>The title's tile: the one made before, or a new one.</summary>
            public LibraryItem Get(object tag, Func<LibraryItem> make)
            {
                lock (_items) if (_items.TryGetValue(tag, out var it)) return it;
                var n = make();
                lock (_items) { if (_items.TryGetValue(tag, out var it)) return it; _items[tag] = n; return n; }
            }
            public LibraryItem Find(object tag) { lock (_items) return _items.TryGetValue(tag, out var it) ? it : null; }
            /// <summary>Puts the rows into the running view (after hiding or showing titles). Worker thread.</summary>
            public void Rebuild() { try { View?.SetRows(Build()); } catch { } }
        }
        private View3D _v3;

        /// <summary>Fetches the games' covers into the cache (the setup does it once, so the views open quickly).</summary>
        private static async Task GameCoversAsync(IEnumerable<GameRow> rows)
        {
            foreach (var r in rows.Distinct()) { try { await SteamInfo.CoverAsync(r.ArtKey, r.Title); } catch { } }
        }

        /// <summary>A background in its own resolution (up to 3840 wide, the Odyssey's width) instead of a 1280 px copy. Blocking.</summary>
        private static (byte[] bgra, int w, int h)? DecodeFull(string file)
        {
            if (file == null) return null;
            int w = SteamArt.ImageSize(file).w;
            return DecodeBgra(file, w > 0 ? Math.Min(w, 3840) : 1920);
        }

        private static bool Woven(GameRow r) => r.Support != null && r.Support.Layer is not (OdySee.Games.Compatibility.SupportLayer.Ai or OdySee.Games.Compatibility.SupportLayer.Unknown);

        private static void AddRow(List<LibraryRow> rows, string name, IEnumerable<LibraryItem> items)
        {
            var r = new LibraryRow { Name = name }; r.Items.AddRange(items);
            if (r.Items.Count > 0) rows.Add(r);
        }

        /// <summary>The game library's rows. Worker thread.</summary>
        private List<LibraryRow> GameRows3D(View3D v)
        {
            var games = Dispatcher.Invoke(() => VisibleRows);
            var rows = new List<LibraryRow>();
            AddRow(rows, "3D enabled Games", games.Where(Woven).OrderBy(r => r.Title).Select(r => v.Get(r, () => GameToItem(r))));
            AddRow(rows, "More games", games.Where(r => !Woven(r)).OrderBy(r => r.Title).Select(r => v.Get(r, () => GameToItem(r))));
            return rows;
        }

        /// <summary>The movie library's rows. Worker thread.</summary>
        private List<LibraryRow> MovieRows3D(View3D v)
        {
            var (entries, recent) = Dispatcher.Invoke(() => (VisibleEntries.ToList(), _cfg.RecentlyPlayed.Where(r => r.StartsWith("media:")).Select(r => r[6..]).ToList()));
            // new tiles first, in parallel (video frames take a moment the first time)
            Parallel.ForEach(entries.Where(x => v.Find(x) == null), new ParallelOptions { MaxDegreeOfParallelism = 4 }, x => v.Get(x, () => ToItem(x)));
            LibraryItem I(MediaLibrary.Entry x) => v.Get(x, () => ToItem(x));
            var rows = new List<LibraryRow>();
            void Row(string name, IEnumerable<MediaLibrary.Entry> list) => AddRow(rows, name, list.Select(I));
            var byFile = entries.GroupBy(x => x.File, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            Row("Recently played", recent.Select(f => byFile.TryGetValue(f, out var x) ? x : null).Where(x => x != null).Take(20));
            Row("Recently added", entries.OrderByDescending(x => x.Added).Take(20));
            Row("Native 3D", entries.Where(x => x.Format != null).OrderBy(x => x.Title));
            // films and shows: found on TMDB, or from a public broadcaster's media library; the rest are videos (unmatched files, web clips)
            bool known(MediaLibrary.Entry x) => x.TmdbId > 0 || WebVideo.IsBroadcaster(x.File);
            Row("Movies", entries.Where(x => x.Kind == "movie" && known(x)).OrderBy(x => x.Title));
            Row("Shows", entries.Where(x => x.Kind == "tv" && known(x)).OrderBy(x => x.Title).ThenBy(x => x.Season).ThenBy(x => x.Episode));
            Row("Videos", entries.Where(x => !known(x)).OrderByDescending(x => x.Added));
            Row("4K UHD", entries.Where(x => Math.Max(x.Format == "SBS" && x.Width > 3 * x.Height ? x.Width / 2 : x.Width, x.Height) >= 3800).OrderBy(x => x.Title));
            foreach (var g in entries.Where(x => !string.IsNullOrEmpty(x.Genres)).SelectMany(x => x.Genres.Split(',').Select(n => (n: n.Trim(), x))).GroupBy(p => p.n)
                                     .Where(g => g.Count() >= 2).OrderByDescending(g => g.Count()).Take(5))
                Row(g.Key, g.Select(p => p.x).OrderBy(x => x.Title));
            Row("2D", entries.Where(x => x.Format == null).OrderBy(x => x.Title));
            if (_libProbed) { _libProbed = false; try { _lib.Save(); } catch { } }   // sizes, lengths and found 3D layouts are kept
            VideoFrame.SaveBars();   // the films' black bars too (measuring them is the slow part of a first start)
            return rows;
        }

        /// <summary>The start page's rows: recently played, films, games woven in the game. Worker thread.</summary>
        private List<LibraryRow> HomeRows3D(View3D v)
        {
            var (recent, movies, games) = Dispatcher.Invoke(() => (RecentItems(), VisibleEntries.OrderByDescending(x => x.Added).Take(30).ToList(), VisibleRows.Where(Woven).OrderBy(r => r.Title).ToList()));
            var rows = new List<LibraryRow>();
            AddRow(rows, "Recently played", recent.Select(x =>
                x.game != null ? v.Get(x.game, () => GameToItem(x.game))
                : x.entry != null ? v.Get(x.entry, () => ToItem(x.entry))
                : v.Get(x.media, () => new LibraryItem
                {
                    Title = WebVideo.IsLink(x.media) ? WebVideo.HostName(x.media) : Path.GetFileNameWithoutExtension(x.media), File = x.media,
                    Meta = WebVideo.IsLink(x.media) ? "Web video" : "Video", Progress = PlayProgress.Share(x.media), Clip = WebVideo.IsLink(x.media) ? null : x.media, ClipBars = WebVideo.IsLink(x.media) ? 0 : VideoFrame.Bars(x.media),
                })));
            AddRow(rows, "Movies & shows", movies.Select(x => v.Get(x, () => ToItem(x))));
            AddRow(rows, "Games", games.Select(g => v.Get(g, () => GameToItem(g))));
            return rows;
        }

        /// <summary>A title's pictures changed: its tile in the open 3D view loads them again.</summary>
        private void Refresh3DItems(object tag)
        {
            var v = _v3; var it = v?.Find(tag);
            if (it == null) return;
            Task.Run(() =>
            {
                var p = tag is GameRow r ? GamePoster(r) : tag is MediaLibrary.Entry e ? EntryPoster(e) : null;
                if (p != null) { it.Poster = p.Value.bgra; it.PosterW = p.Value.w; it.PosterH = p.Value.h; }
                v.View?.RefreshItem(it);
            });
        }

        // ---------------------------------------------------------------- the title's page
        // handles of the page rows
        private const int IpLibrary = 6;
        private List<int> _ipLibActions = new();                      // the library row's tiles: which action each one runs
        private const int IpArt = 1, IpHide = 2, IpRemove = 3, IpHiddenList = 4, IpAddGame = 5, IpBack = 20, IpPick = 21, IpDefault = 22, IpUnhide = 100;
        private LibraryItem _ipItem;
        private string _ipMode = "main";          // main | cover | hero | logo | hidden
        private string _ipStatus;

        private static ArtKind? ModeKind(string mode) => mode switch { "cover" => ArtKind.Cover, "hero" => ArtKind.Hero, "logo" => ArtKind.Logo, _ => null };

        /// <summary>The page for a title (called by the view on a worker thread); null: this tile has none.</summary>
        private PageModel ItemPage3D(LibraryItem it)
        {
            if (it?.Tag is not (GameRow or MediaLibrary.Entry)) return null;
            if (_ipItem != it) { _ipItem = it; _ipMode = "main"; _ipStatus = null; _ipSeason = -1; }
            try { return BuildItemPage(it); }
            catch (Exception ex) { return new PageModel { Title = it.Title, Items = { new PageItem { Kind = PageItemKind.Info, Text = ex.Message } } }; }
        }

        private PageModel ItemPageAction3D(LibraryItem it, int id, double value)
        {
            var v = _v3;
            try
            {
                var dp = DetailsAction(it, id, value, out bool done); if (done) return dp;   // play, a season, an episode
                if (id == IpLibrary) { int k = (int)value; if (k < 0 || k >= _ipLibActions.Count) return BuildItemPage(it); id = _ipLibActions[k]; value = 0; }   // a tile of the library row
                if (_ipMode == "guide" && it.Tag is GameRow gr && (id == IpGuideCheck || id >= IpGuideStep))
                    return GuideAction(it, gr, id, value) ? ItemPage3D(it) : null;
                switch (id)
                {
                    case IpGuide: _ipMode = "guide"; _guideStatus = null; break;
                    case IpArt: _ipMode = (int)value switch { 0 => "cover", 1 => "logo", _ => "hero" }; _ipStatus = null; break;
                    case IpBack: _ipMode = "main"; _ipStatus = null; break;
                    case IpHiddenList: _ipMode = "hidden"; break;
                    case IpHide:
                    {
                        bool hide = Dispatcher.Invoke(() =>
                        {
                            if (it.Tag is GameRow r) { bool h = !IsHidden(r); SetGameHidden(r, h); return h; }
                            var e = (MediaLibrary.Entry)it.Tag; SetEntryHidden(e, !e.Hidden); return e.Hidden;
                        });
                        v?.Rebuild();
                        if (hide) return null;            // the title left the view: back to the library
                        break;
                    }
                    case IpRemove when it.Tag is GameRow r:
                        Dispatcher.Invoke(() => { RemoveManual(r); _rows = _rows.Where(x => x != r).ToList(); FilterGames_Changed(null, null); _homeGamesSig = null; _homeRecentSig = null; RefreshHome(); });
                        v?.Rebuild();
                        return null;
                    case IpAddGame:
                        Dispatcher.BeginInvoke(new Action(() => { LeaveFullScreenTo("PageGames"); AddGame_Click(); }));   // the file dialog needs the window
                        return null;
                    case IpPick or IpDefault when ModeKind(_ipMode) is ArtKind k:
                    {
                        var src = ItemArtSource(it);
                        var t = src.Options(k);
                        if (!t.IsCompletedSuccessfully) break;
                        ArtOption o = id == IpPick && (int)value >= 0 && (int)value < t.Result.Count ? t.Result[(int)value] : null;
                        if (id == IpPick && o == null) break;
                        _ipStatus = "Using this picture …";
                        bool ok = src.Choose(k, o);
                        _ipStatus = ok ? null : "That picture could not be downloaded; try another one.";
                        if (ok) Dispatcher.Invoke(() => src.Changed?.Invoke(k));
                        break;
                    }
                    default:
                        if (id >= IpUnhide && _ipMode == "hidden")
                        {
                            Dispatcher.Invoke(() =>
                            {
                                if (it.Tag is GameRow) { var h = _rows.Where(IsHidden).OrderBy(r => r.Title).ToList(); if (id - IpUnhide < h.Count) SetGameHidden(h[id - IpUnhide], false); }
                                else { var h = HiddenEntries(); if (id - IpUnhide < h.Count) foreach (var e in _lib.Same(h[id - IpUnhide]).Where(x => x.Hidden).ToList()) SetEntryHidden(e, false); }
                            });
                            v?.Rebuild();
                        }
                        break;
                }
            }
            catch (Exception ex) { _ipStatus = ex.Message; }
            return ItemPage3D(it);
        }

        private ArtSource ItemArtSource(LibraryItem it) => Dispatcher.Invoke(() => it.Tag is GameRow r ? GameArtSource(r) : MovieArtSource((MediaLibrary.Entry)it.Tag));

        /// <summary>Hidden films: one per title (a show's episodes together).</summary>
        private List<MediaLibrary.Entry> HiddenEntries() => (_lib ??= MediaLibrary.Load()).Entries.Where(e => e.Hidden).GroupBy(e => e.TmdbId > 0 ? e.Kind + e.TmdbId : e.File).Select(g => g.First()).OrderBy(e => e.Title).ToList();

        /// <summary>A film or show: its own page (details, play, episodes) with the options below; a game: the options.</summary>
        private PageModel BuildItemPage(LibraryItem it)
        {
            var opts = BuildOptionsPage(it);
            return it.Tag is MediaLibrary.Entry e && _ipMode is "main" or "subs" ? DetailsPage(it, e, opts) : opts;   // subs: the film's subtitle page
        }

        private PageModel BuildOptionsPage(LibraryItem it)
        {
            bool game = it.Tag is GameRow;
            var row = it.Tag as GameRow; var entry = it.Tag as MediaLibrary.Entry;
            string name = row?.Title ?? entry.Title;
            var m = new PageModel();
            if (ModeKind(_ipMode) is ArtKind k) return PickerPage(it, k, name);
            if (_ipMode == "guide" && row != null) return GuidePage(row);
            if (_ipMode == "hidden")
            {
                m.Title = game ? "Hidden games" : "Hidden titles"; m.Overline = "LIBRARY"; m.BackId = IpBack;
                var list = Dispatcher.Invoke(() => game ? _rows.Where(IsHidden).OrderBy(r => r.Title).Select(r => r.Title).ToList() : HiddenEntries().Select(e => e.Title + (e.Kind == "tv" ? " (series)" : "")).ToList());
                if (list.Count == 0) m.Items.Add(new PageItem { Kind = PageItemKind.Note, Text = "Nothing is hidden." });
                else m.Items.Add(new PageItem { Kind = PageItemKind.Note, Text = "Switch one off to show it in the library again." });
                for (int i = 0; i < list.Count; i++) m.Items.Add(new PageItem { Kind = PageItemKind.Toggle, Label = list[i], On = true, Id = IpUnhide + i });
                m.Items.Add(new PageItem { Kind = PageItemKind.Buttons, Options = new[] { "Back" }, Id = IpBack });
                return m;
            }
            var (hidden, hiddenCount, manual) = Dispatcher.Invoke(() => game ? (IsHidden(row), _rows.Count(IsHidden), row.IsManual) : (entry.Hidden, HiddenEntries().Count, false));
            m.Title = name; m.Overline = game ? (manual ? "GAME · ADDED BY HAND" : "GAME") : entry.Kind == "tv" ? "SERIES" : "FILM";
            m.Items.Add(new PageItem { Kind = PageItemKind.Header, Label = "Artwork" });
            m.Items.Add(new PageItem { Kind = PageItemKind.Buttons, Options = new[] { game ? "Cover" : "Poster", "Logo", "Background" }, Glyphs = new[] { "\uE8B9", "\uE8D2", "\uE91B" }, Id = IpArt });
            m.Items.Add(new PageItem { Kind = PageItemKind.Note, Text = game
                ? (row.ArtSteamId != null
                    ? (SteamGridDb.Enabled ? "Pictures from the Steam client, Steam's store and SteamGridDB. The choice shows everywhere: tiles, this view, the start page." : "Pictures from the Steam client and Steam's store. The choice shows everywhere: tiles, this view, the start page.")
                    : SteamGridDb.Enabled ? "This game is not on Steam: pictures from SteamGridDB. The choice shows everywhere: tiles, this view, the start page."
                    : row.IsManual ? "This game has no Steam app id: set one in the window (right-click it → Edit), or add a SteamGridDB key (Settings → Online services) for more pictures."
                    : "This game is not on Steam: add a SteamGridDB key in the window (Settings → Online services) for its pictures.")
                : string.IsNullOrWhiteSpace(_cfg.TmdbApiKey) ? "No TMDB API key: add yours in the window (Settings → Online services) to choose other pictures." : entry.TmdbId <= 0 ? "Not matched on TMDB yet (Scan and match in the window)." : Lang.T("Pictures from The Movie Database (TMDB).") + (entry.Kind == "tv" ? " " + Lang.T("The choice is for every episode.") : "") });
            m.Items.Add(new PageItem { Kind = PageItemKind.Header, Label = "Library" });
            // one row of tiles: hide / show, remove (games added by hand), the hidden list, add a game
            var acts = new List<(int id, string label, string glyph)> { (IpHide, hidden ? "Show again" : "Hide", hidden ? "\uE7B3" : "\uED1A") };
            if (game && GuideFor(row) != null) acts.Insert(0, (IpGuide, "Setup guide", "\uE7BE"));   // games that need work before 3D
            if (manual) acts.Add((IpRemove, "Remove", "\uE74D"));
            if (hiddenCount > 0) acts.Add((IpHiddenList, Lang.T(game ? "Hidden games" : "Hidden") + " (" + hiddenCount + ")", "\uE8FD"));
            if (game) acts.Add((IpAddGame, "Add a game", "\uE710"));
            _ipLibActions = acts.Select(a => a.id).ToList();
            m.Items.Add(new PageItem { Kind = PageItemKind.Buttons, Options = acts.Select(a => a.label).ToArray(), Glyphs = acts.Select(a => a.glyph).ToArray(), Id = IpLibrary });
            if (_ipStatus != null) m.Items.Add(new PageItem { Kind = PageItemKind.Info, Text = _ipStatus });
            m.FocusRow = 1;
            return m;
        }

        /// <summary>Every picture of one kind as a strip; the one in use is framed; A / Enter / a click uses one.</summary>
        private PageModel PickerPage(LibraryItem it, ArtKind k, string name)
        {
            var src = ItemArtSource(it);
            var m = new PageModel { Title = (k == ArtKind.Cover && it.Tag is MediaLibrary.Entry ? "Poster" : ArtSource.KindLabel(k)) + " · " + name, Overline = "CHOOSE ARTWORK", BackId = IpBack };
            var t = src.Options(k);
            if (!t.IsCompleted) m.Items.Add(new PageItem { Kind = PageItemKind.Note, Text = "Looking for pictures …" });
            else if (!t.IsCompletedSuccessfully) m.Items.Add(new PageItem { Kind = PageItemKind.Info, Text = t.Exception?.InnerException is InvalidOperationException io ? io.Message : Lang.T("Could not load the pictures: ") + t.Exception?.InnerException?.Message });
            else if (t.Result.Count == 0) m.Items.Add(new PageItem { Kind = PageItemKind.Info, Text = "No other pictures found for this title." });
            else
            {
                var list = t.Result;
                string cur = src.CurrentId(k);
                int width = k == ArtKind.Hero ? 480 : 300;
                m.Items.Add(new PageItem
                {
                    Kind = PageItemKind.Images, Label = string.Format(Lang.T("{0} pictures"), list.Count) + (cur == null ? " · " + Lang.T("the default is in use") : ""), Id = IpPick,
                    Options = list.Select(o => o.Caption).ToArray(), ImageKeys = list.Select(o => o.Id).ToArray(),
                    Selected = list.FindIndex(o => o.Id == cur),
                    ImageAspect = k == ArtKind.Cover ? 2f / 3 : k == ArtKind.Hero ? 16f / 9 : 2.6f,
                    LoadImage = i => { var f = i < list.Count ? src.Thumb(list[i]) : null; return f == null ? null : DecodeBgra(f, width); },
                });
                m.FocusRow = 0;
            }
            if (_ipStatus != null) m.Items.Add(new PageItem { Kind = PageItemKind.Info, Text = _ipStatus });
            m.Items.Add(new PageItem { Kind = PageItemKind.Buttons, Options = src.HasDefault(k) ? new[] { "Use the default" } : new[] { "Back" }, Id = src.HasDefault(k) ? IpDefault : IpBack });
            if (src.HasDefault(k)) m.Items.Add(new PageItem { Kind = PageItemKind.Buttons, Options = new[] { "Back" }, Id = IpBack });
            return m;
        }
    }
}
