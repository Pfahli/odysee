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
            var m = new PageModel { Title = e.Title, Overline = (tv ? "SERIES" : "FILM") + (e.Year > 0 ? " · " + e.Year : "") };
            double resume = PlayProgress.ResumeAt(e.File);
            var play = new List<string> { resume > 0 ? "Continue at " + Fmt(resume) : tv ? $"Play S{e.Season:00} E{e.Episode:00}" : "Play" };
            var glyphs = new List<string> { "" };
            if (resume > 0) { play.Add("From the start"); glyphs.Add(""); }
            m.Items.Add(new PageItem { Kind = PageItemKind.Buttons, Options = play.ToArray(), Glyphs = glyphs.ToArray(), Id = IpPlay });
            var tags = Tags(e);
            if (tags.Count > 0) m.Items.Add(new PageItem { Kind = PageItemKind.Info, Text = string.Join("   ·   ", tags) });
            if (!string.IsNullOrWhiteSpace(e.Overview)) m.Items.Add(new PageItem { Kind = PageItemKind.Paragraph, Text = e.Overview });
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
                    string label = $"S{x.Season:00} E{x.Episode:00}" + (share > 0 ? $"   ·   {share * 100:0} % watched" : "") + (x == e ? "   ·   selected" : "");
                    m.Items.Add(new PageItem { Kind = PageItemKind.Buttons, Options = new[] { label }, Id = IpEpisode + k });
                }
            }
            m.Items.AddRange(options.Items);                         // artwork and library tiles
            return m;
        }

        /// <summary>The page's own actions: play / continue / from the start, a season, an episode. Null closes the page.</summary>
        private PageModel DetailsAction(LibraryItem it, int id, double value, out bool handled)
        {
            handled = true;
            var view = _v3?.View;
            if (id == IpPlay)
            {
                if ((int)value == 1) PlayProgress.Forget((it.Tag as MediaLibrary.Entry)?.File);   // from the start
                Dispatcher.BeginInvoke(new Action(() => view?.PlayItem(it)));
                return null;
            }
            if (id == IpSeason) { int k = (int)value; if (k >= 0 && k < _ipSeasons.Count) _ipSeason = _ipSeasons[k]; return BuildItemPage(it); }
            if (id >= IpEpisode && id < IpEpisode + 1000)
            {
                int k = id - IpEpisode;
                if (k < 0 || k >= _ipEpisodes.Count) return BuildItemPage(it);
                var ep = _ipEpisodes[k];
                var item = _v3?.Get(ep, () => ToItem(ep)) ?? ToItem(ep);
                Dispatcher.BeginInvoke(new Action(() => view?.PlayItem(item)));
                return null;
            }
            handled = false;
            return null;
        }
    }
}
