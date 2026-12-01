using System.IO;
using OdySee.Convert;

namespace OdySee.HubApp
{
    /// <summary>
    /// A film's or show's own page in the library view (opened by a click): Play / Continue, the info line (rating, 3D kind,
    /// picture, length, genre), the description (a few lines), for shows the seasons and their episodes, then the artwork and
    /// library tiles of the Options page.
    /// </summary>
    public partial class MainWindow
    {
        private const int IpPlay = 7, IpSeason = 8, IpEpisode = 200;
        private int _ipSeason = -1;
        private List<MediaLibrary.Entry> _ipEpisodes = new();
        private List<int> _ipSeasons = new();

        private PageModel DetailsPage(LibraryItem it, MediaLibrary.Entry e, PageModel options)
        {
            bool tv = e.Kind == "tv";
            if (_ipMode == "subs") return SubtitlePage(e);
            var m = new PageModel { Title = e.Title, Overline = (tv ? "SERIES" : "FILM") + (e.Year > 0 ? " · " + e.Year : "") };
            m.Items.Add(HeroItem(e, tv));
            m.FocusRow = 0;
            if (tv)
            {
                // the show's seasons and the chosen season's episodes
                var eps = Dispatcher.Invoke(() => (_lib ??= MediaLibrary.Load()).Entries
                    .Where(x => x.Kind == "tv" && !x.Hidden && (e.TmdbId > 0 ? x.TmdbId == e.TmdbId : string.Equals(x.Title, e.Title, StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(x => x.Season).ThenBy(x => x.Episode).ToList());
                _ipSeasons = eps.Select(x => x.Season).Distinct().ToList();
                if (!_ipSeasons.Contains(_ipSeason)) _ipSeason = _ipSeasons.Contains(e.Season) ? e.Season : _ipSeasons.FirstOrDefault();
                m.Items.Add(new PageItem { Kind = PageItemKind.Header, Label = "Episodes" });
                if (_ipSeasons.Count > 1)
                    m.Items.Add(new PageItem { Kind = PageItemKind.Choice, Label = "Season", Options = _ipSeasons.Select(s => "Season " + s).ToArray(), Selected = _ipSeasons.IndexOf(_ipSeason), Id = IpSeason });
                _ipEpisodes = eps.Where(x => x.Season == _ipSeason).ToList();
                for (int k = 0; k < _ipEpisodes.Count; k++)
                {
                    var x = _ipEpisodes[k];
                    float share = PlayProgress.Share(x.File);
                    string label = $"S{x.Season:00} E{x.Episode:00}" + (share > 0 ? "   ·   " + string.Format(Lang.T("{0} % watched"), (share * 100).ToString("0")) : "") + (x == e ? "   ·   " + Lang.T("selected") : "");
                    m.Items.Add(new PageItem { Kind = PageItemKind.Buttons, Options = new[] { label }, Id = IpEpisode + k });
                }
            }
            m.Items.AddRange(options.Items);                         // artwork and library tiles
            return m;
        }

        // ---------------------------------------------------------------- the page's head (like a streaming app's title page)
        private const int IpSubs = 9, IpSubChoice = 10, IpSubSearch = 11;
        /// <summary>The subtitles chosen on a film's page, by file: a subtitle file, or "" for none. Absent: automatic.</summary>
        private readonly Dictionary<string, string> _subChoice = new(StringComparer.OrdinalIgnoreCase);
        private string _subStatus;
        private List<string> _subFiles = new();

        /// <summary>The head: logo, info line, badges, Play / Continue, Subtitles, From the start, the description.</summary>
        private PageItem HeroItem(MediaLibrary.Entry e, bool tv)
        {
            double resume = PlayProgress.ResumeAt(e.File);
            var opts = new List<string> { resume > 0 ? Lang.T("Continue") : tv ? Lang.T("Play") + $" S{e.Season:00} E{e.Episode:00}" : Lang.T("Play") };
            var glyphs = new List<string> { "" };
            _ipHeroActions = new List<int> { IpPlay };
            if (!WebVideo.IsLink(e.File)) { opts.Add(Lang.T("Subtitles")); glyphs.Add(""); _ipHeroActions.Add(IpSubs); }
            if (resume > 0) { opts.Add(Lang.T("From the start")); glyphs.Add(""); _ipHeroActions.Add(-IpPlay); }

            // the info line: genre · year · length (the badges carry the rest)
            var meta = new List<string>();
            if (!string.IsNullOrEmpty(e.Genres)) meta.Add(string.Join(", ", e.Genres.Split(',').Select(g => g.Trim()).Where(g => g.Length > 0).Take(2)));
            if (e.Year > 0) meta.Add(e.Year.ToString());
            if (e.Seconds >= 60) { var d = TimeSpan.FromSeconds(e.Seconds); meta.Add(d.TotalHours >= 1 ? $"{(int)d.TotalHours} h {d.Minutes} min" : $"{(int)d.TotalMinutes} min"); }
            if (tv) meta.Add($"S{e.Season:00} E{e.Episode:00}");

            var chips = new List<string>();
            bool fullSbs = e.Format == "SBS" && e.Height > 0 && e.Width / (double)e.Height > 3, fullTb = e.Format == "TB" && e.Width > 0 && e.Height / (double)e.Width > 0.9;
            if (e.Format != null) chips.Add(e.Format == "SBS" ? (fullSbs ? "3D Full SBS" : "3D Half SBS") : (fullTb ? "3D Full TB" : "3D Half TB"));
            int eyeW = fullSbs ? e.Width / 2 : e.Width, eyeH = fullTb ? e.Height / 2 : e.Height, mx = Math.Max(eyeW, eyeH);
            if (mx > 0) chips.Add(mx >= 3800 ? "4K" : mx >= 2500 ? "1440p" : mx >= 1900 ? "1080p" : mx >= 1260 ? "720p" : "SD");
            if (e.Rating > 0) chips.Add("TMDB " + e.Rating.ToString("0.0"));
            if (SubtitleFiles(e.File).Count > 0) chips.Add("CC");

            float share = PlayProgress.Share(e.File);
            string left = null;
            if (resume > 0 && e.Seconds > resume)
            {
                var d = TimeSpan.FromSeconds(e.Seconds - resume);
                left = string.Format(Lang.T("{0} left"), d.TotalHours >= 1 ? $"{(int)d.TotalHours} h {d.Minutes} min" : $"{Math.Max(1, (int)d.TotalMinutes)} min");
            }
            return new PageItem
            {
                Kind = PageItemKind.Hero, Id = IpHero, Label = e.Title, ValueText = string.Join("  ·  ", meta), Chips = chips.ToArray(),
                Text = e.Overview, Options = opts.ToArray(), Glyphs = glyphs.ToArray(), Value = resume > 0 ? Math.Max(share, 0.01f) : 0, Caption = left,
            };
        }

        private const int IpHero = 12;
        private List<int> _ipHeroActions = new();

        /// <summary>The subtitles chosen on the page go with the next start of this film ("" = none; nothing chosen = automatic).</summary>
        private void PrepareSubtitles(MediaLibrary.Entry e)
        {
            if (e?.File == null || !_subChoice.TryGetValue(e.File, out var s)) return;
            Dispatcher.Invoke(() => _pendingSubs = s);
        }

        /// <summary>Subtitle files next to the film (name.srt, name.de.srt …).</summary>
        private static List<string> SubtitleFiles(string video)
        {
            try
            {
                if (string.IsNullOrEmpty(video) || WebVideo.IsLink(video)) return new List<string>();
                string dir = Path.GetDirectoryName(video), name = Path.GetFileNameWithoutExtension(video);
                if (dir == null || !Directory.Exists(dir)) return new List<string>();
                return Directory.EnumerateFiles(dir, name + ".*").Where(OdySee.Convert.SubtitleTrack.IsSubtitleFile).OrderBy(f => f).ToList();
            }
            catch { return new List<string>(); }
        }

        /// <summary>Subtitles for this film: off, automatic, one of the files next to it, or a search on OpenSubtitles.</summary>
        private PageModel SubtitlePage(MediaLibrary.Entry e)
        {
            var m = new PageModel { Title = e.Title, Overline = Lang.T("SUBTITLES"), BackId = IpBack };
            _subFiles = SubtitleFiles(e.File);
            string name = Path.GetFileNameWithoutExtension(e.File);
            var opts = new List<string> { Lang.T("Off"), Lang.T("Automatic") };
            opts.AddRange(_subFiles.Select(f => { string s = Path.GetFileNameWithoutExtension(f); s = s.Length > name.Length ? s.Substring(name.Length).Trim('.', ' ', '-', '_') : ""; return (s.Length > 0 ? s.ToUpperInvariant() + " · " : "") + Path.GetExtension(f).TrimStart('.').ToUpperInvariant(); }));
            int sel = !_subChoice.TryGetValue(e.File, out var c) ? 1 : c == "" ? 0 : Math.Max(1, _subFiles.FindIndex(f => string.Equals(f, c, StringComparison.OrdinalIgnoreCase)) + 2);
            m.Items.Add(new PageItem { Kind = PageItemKind.Choice, Label = Lang.T("Show"), Options = opts.ToArray(), Selected = sel, Id = IpSubChoice });
            m.Items.Add(new PageItem { Kind = PageItemKind.Note, Text = _subFiles.Count == 0
                ? Lang.T("No subtitle file next to this film. Automatic uses one when it is there (name.srt, name.de.srt).")
                : Lang.T("Automatic picks the file in your languages (Tools → Subtitles). In the player, C turns them on and off.") });
            bool key = !string.IsNullOrWhiteSpace(_cfg.OpenSubtitlesApiKey);
            m.Items.Add(new PageItem { Kind = PageItemKind.Buttons, Options = new[] { key ? Lang.T("Search on OpenSubtitles") : Lang.T("Back") }, Id = key ? IpSubSearch : IpBack });
            if (key) m.Items.Add(new PageItem { Kind = PageItemKind.Buttons, Options = new[] { Lang.T("Back") }, Id = IpBack });
            if (_subStatus != null) m.Items.Add(new PageItem { Kind = PageItemKind.Info, Text = _subStatus });
            m.FocusRow = 0;
            return m;
        }

        /// <summary>The subtitle page's actions. True when handled.</summary>
        private bool SubtitleAction(MediaLibrary.Entry e, int id, double value)
        {
            if (id == IpSubChoice)
            {
                int k = (int)value;
                if (k == 0) _subChoice[e.File] = "";
                else if (k == 1) _subChoice.Remove(e.File);
                else if (k - 2 < _subFiles.Count) _subChoice[e.File] = _subFiles[k - 2];
                _subStatus = null;
                return true;
            }
            if (id == IpSubSearch)
            {
                _subStatus = Lang.T("Searching OpenSubtitles …");
                try
                {
                    var (file, info) = OpenSubtitles.DownloadAsync(_cfg.OpenSubtitlesApiKey, e.File, null, SubLanguages).GetAwaiter().GetResult();
                    if (file != null) { _subChoice[e.File] = file; _subStatus = Lang.T("Found: ") + Path.GetFileName(file); }
                    else _subStatus = info ?? Lang.T("Nothing found.");
                }
                catch (Exception ex) { _subStatus = Lang.T("Subtitle download: ") + ex.Message; }
                return true;
            }
            return false;
        }

        /// <summary>The page's own actions: play / continue / from the start, a season, an episode. Null closes the page.</summary>
        private PageModel DetailsAction(LibraryItem it, int id, double value, out bool handled)
        {
            handled = true;
            var view = _v3?.View;
            var entry = it.Tag as MediaLibrary.Entry;
            if (id == IpHero)
            {
                // the head's buttons: Play / Continue, Subtitles, From the start
                int k = (int)value;
                int act = k >= 0 && k < _ipHeroActions.Count ? _ipHeroActions[k] : IpPlay;
                if (act == IpSubs) { _ipMode = "subs"; _subStatus = null; return BuildItemPage(it); }
                id = IpPlay; value = act == -IpPlay ? 1 : 0;
            }
            if (_ipMode == "subs" && entry != null && SubtitleAction(entry, id, value)) return BuildItemPage(it);
            if (id == IpPlay)
            {
                if ((int)value == 1) PlayProgress.Forget(entry?.File);   // from the start
                PrepareSubtitles(entry);
                Dispatcher.BeginInvoke(new Action(() => view?.PlayItem(it)));
                return null;
            }
            if (id == IpSeason) { int k = (int)value; if (k >= 0 && k < _ipSeasons.Count) _ipSeason = _ipSeasons[k]; return BuildItemPage(it); }
            if (id >= IpEpisode && id < IpEpisode + 1000)
            {
                int k = id - IpEpisode;
                if (k < 0 || k >= _ipEpisodes.Count) return BuildItemPage(it);
                var ep = _ipEpisodes[k];
                PrepareSubtitles(ep);
                var item = _v3?.Get(ep, () => ToItem(ep)) ?? ToItem(ep);
                Dispatcher.BeginInvoke(new Action(() => view?.PlayItem(item)));
                return null;
            }
            handled = false;
            return null;
        }
    }
}
