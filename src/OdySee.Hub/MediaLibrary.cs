using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OdySee.HubApp
{
    /// <summary>
    /// The media library: video files in the user's folders, matched by name to The Movie Database (TMDB, the user's own API key),
    /// with posters, backdrops, summaries and ratings cached in %LOCALAPPDATA%\OdySee\library. Works without a key too (titles only).
    /// </summary>
    internal sealed class MediaLibrary
    {
        public sealed class Entry
        {
            public string File { get; set; }
            public string Title { get; set; }
            public int Year { get; set; }
            public string Kind { get; set; } = "movie";   // movie | tv
            public int Season { get; set; }
            public int Episode { get; set; }
            public int TmdbId { get; set; }
            public string Overview { get; set; }
            public double Rating { get; set; }
            public string Genres { get; set; }
            public string PosterPath { get; set; }
            public string BackdropPath { get; set; }
            public string Format { get; set; }            // SBS | TB | null (from the name)
            public DateTime Added { get; set; }
            // from the file (MediaProbe): picture size, length, where the 3D layout came from (name | picture), when it was looked at
            public int Width { get; set; }
            public int Height { get; set; }
            public double Seconds { get; set; }
            public string FormatSource { get; set; }
            public DateTime Probed { get; set; }
            /// <summary>How the 3D layout was looked at: 2 = a picture 20 % into the film (older entries are looked at again).</summary>
            public int ProbeVersion { get; set; }
            /// <summary>Added by hand (a web video link or a file outside the folders): a scan keeps it.</summary>
            public bool Pinned { get; set; }
            public DateTime Matched { get; set; }
            // the user's choices: a TMDB logo other than the first one (file path on TMDB), kept out of the library views
            public string LogoPath { get; set; }
            public bool Hidden { get; set; }
        }

        public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "library");
        private static string DbFile => Demo.On ? Demo.LibraryFile : Path.Combine(Dir, "library.json");   // demo mode: its own file
        private static string ImgDir => Path.Combine(Demo.On ? Demo.Dir : Dir, "img");
        public static readonly string[] VideoExt = { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".m4v", ".webm", ".ts", ".m2ts" };

        public List<Entry> Entries { get; private set; } = new();

        public static MediaLibrary Load()
        {
            var l = new MediaLibrary();
            try { if (File.Exists(DbFile)) l.Entries = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(DbFile)) ?? new(); } catch { }
            return l;
        }
        /// <summary>Adds a web video link or a file by hand (kept by scans); the existing entry when it is already there.</summary>
        public Entry AddByHand(string source)
        {
            var e = Entries.FirstOrDefault(x => string.Equals(x.File, source, StringComparison.OrdinalIgnoreCase));
            if (e != null) { e.Pinned = true; Save(); return e; }
            e = new Entry { File = source, Title = WebVideo.IsLink(source) ? WebVideo.HostName(source) : Path.GetFileNameWithoutExtension(source), Kind = "movie", Added = DateTime.Now, Pinned = true };
            Entries.Add(e);
            Save();
            return e;
        }

        public void Save() { Directory.CreateDirectory(Dir); File.WriteAllText(DbFile, JsonSerializer.Serialize(Entries, new JsonSerializerOptions { WriteIndented = true })); }

        // ---------------------------------------------------------------- names
        private static readonly Regex Tags = new(@"\b(2160p|1080p|720p|576p|480p|4k|uhd|bluray|blu-ray|bdrip|brrip|web-?dl|webrip|hdrip|dvdrip|hdtv|x264|x265|h\.?264|h\.?265|hevc|avc|hdr10?|dv|dts(-hd)?|truehd|atmos|aac|ac3|dd5\.?1|remux|proper|repack|extended|unrated|directors\.?cut|german|english|dl|multi|3d|sbs|hsbs|half-?sbs|full-?sbs|tab|htab|ou|hou|top-?bottom)\b.*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Episode = new(@"^(.*?)[\s._-]+s(\d{1,2})[\s._-]?e(\d{1,3})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex YearRx = new(@"^(.*?)[\s._(\[-]+((?:19|20)\d{2})(?:[\s._)\]-]|$)", RegexOptions.Compiled);

        /// <summary>Title, year, episode and 3D format from a release-style file name.</summary>
        public static Entry Parse(string file)
        {
            var e = new Entry { File = file, Added = File.GetCreationTime(file) };
            // separators first: "_" and "." count as letters for \b, so "movie_SBS" would hide its tag
            string n = Regex.Replace(Path.GetFileNameWithoutExtension(file), @"[._]+", " ");
            var up = n.ToUpperInvariant();
            if (Regex.IsMatch(up, @"\b(H?SBS|HALF-SBS|FULL-SBS|SIDE-?BY-?SIDE)\b")) e.Format = "SBS";
            else if (Regex.IsMatch(up, @"\b(H?TAB|H?OU|TOP-?BOTTOM|OVER-?UNDER)\b")) e.Format = "TB";
            var ep = Episode.Match(n);
            if (ep.Success) { e.Kind = "tv"; e.Season = int.Parse(ep.Groups[2].Value); e.Episode = int.Parse(ep.Groups[3].Value); n = ep.Groups[1].Value; }
            var y = YearRx.Match(n);
            if (y.Success && y.Groups[1].Value.Trim().Length > 0) { e.Year = int.Parse(y.Groups[2].Value); n = y.Groups[1].Value; }
            n = Tags.Replace(n, "");
            n = Regex.Replace(n, @"\s+", " ").Trim(' ', '-', '(', '[');
            e.Title = n.Length > 0 ? n : Path.GetFileNameWithoutExtension(file);
            return e;
        }

        /// <summary>Finds video files in the folders (recursive), keeps known matches, drops files that are gone.</summary>
        public int Scan(IEnumerable<string> folders)
        {
            var known = Entries.ToDictionary(x => x.File, StringComparer.OrdinalIgnoreCase);
            var found = new List<Entry>();
            foreach (var dir in folders.Where(Directory.Exists))
            {
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }); } catch { continue; }
                foreach (var f in files)
                {
                    if (!VideoExt.Contains(Path.GetExtension(f).ToLowerInvariant())) continue;
                    if (Path.GetFileName(f).Contains("sample", StringComparison.OrdinalIgnoreCase)) continue;
                    if (Path.GetFileName(f).StartsWith("._")) continue;   // macOS resource-fork leftovers, not videos
                    found.Add(known.TryGetValue(f, out var k) ? k : Parse(f));
                }
            }
            found.AddRange(Entries.Where(x => x.Pinned && !found.Contains(x)));   // links and files added by hand stay
            Entries = found;
            return found.Count;
        }

        // ---------------------------------------------------------------- TMDB
        internal static HttpClient Client(string key)
        {
            var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("OdySee");
            if (key.Length > 40) h.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key); // v4 read access token
            return h;
        }
        internal static string Q(string key, string url) => key.Length > 40 ? url : url + (url.Contains('?') ? "&" : "?") + "api_key=" + Uri.EscapeDataString(key);

        /// <summary>Matches unmatched entries on TMDB (search by title and year), downloads posters and backdrops. Reports progress.</summary>
        /// <summary>Where a scan stands: phase ("match" = looking titles up on TMDB, "images" = posters and backgrounds), done of total, the title.</summary>
        public sealed record ScanProgress(string Phase, int Done, int Total, string Title);

        public async Task MatchAsync(string key, IProgress<string> progress, CancellationToken ct = default, IProgress<ScanProgress> detail = null)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            key = key.Trim();
            string lang = System.Globalization.CultureInfo.CurrentUICulture.Name;
            using var http = Client(key);
            var genres = new Dictionary<int, string>();
            foreach (var kind in new[] { "movie", "tv" })
                try
                {
                    using var g = JsonDocument.Parse(await http.GetStringAsync(Q(key, $"https://api.themoviedb.org/3/genre/{kind}/list?language={lang}"), ct));
                    foreach (var x in g.RootElement.GetProperty("genres").EnumerateArray()) genres[x.GetProperty("id").GetInt32()] = x.GetProperty("name").GetString();
                }
                catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized) { throw new InvalidOperationException("TMDB does not accept the API key"); }
            // one lookup per distinct title (episodes of a show share it)
            var groups = Entries.Where(e => e.TmdbId == 0 && !WebVideo.IsLink(e.File) && (DateTime.Now - e.Matched).TotalDays > 7).GroupBy(e => (e.Kind, e.Title.ToLowerInvariant(), e.Kind == "tv" ? 0 : e.Year)).ToList();
            int i = 0;
            foreach (var grp in groups)
            {
                ct.ThrowIfCancellationRequested();
                var first = grp.First();
                progress?.Report($"TMDB {++i}/{groups.Count}: {first.Title}");
                detail?.Report(new ScanProgress("match", i - 1, groups.Count, first.Title + (first.Year > 0 ? $" ({first.Year})" : "") + (first.Kind == "tv" ? " · " + "TV" : "")));
                try
                {
                    string url = first.Kind == "tv"
                        ? $"https://api.themoviedb.org/3/search/tv?query={Uri.EscapeDataString(first.Title)}&language={lang}"
                        : $"https://api.themoviedb.org/3/search/movie?query={Uri.EscapeDataString(first.Title)}&language={lang}" + (first.Year > 0 ? "&year=" + first.Year : "");
                    using var doc = JsonDocument.Parse(await http.GetStringAsync(Q(key, url), ct));
                    var res = doc.RootElement.GetProperty("results");
                    if (res.GetArrayLength() == 0 && first.Year > 0 && first.Kind == "movie")
                    {
                        using var d2 = JsonDocument.Parse(await http.GetStringAsync(Q(key, $"https://api.themoviedb.org/3/search/movie?query={Uri.EscapeDataString(first.Title)}&language={lang}"), ct));
                        Apply(grp, d2.RootElement.GetProperty("results"), genres);
                    }
                    else Apply(grp, res, genres);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { progress?.Report("TMDB: " + first.Title + ": " + ex.Message); }
                foreach (var e in grp) e.Matched = DateTime.Now;
                await Task.Delay(60, ct); // stay well below TMDB's rate limit
            }
            // images
            var paths = Entries.SelectMany(e => new[] { ("w342", e.PosterPath), ("w1280", e.BackdropPath) }).Where(x => x.Item2 != null).Distinct().ToList();
            int k = 0, idx = 0;
            var titleOf = Entries.SelectMany(e => new[] { (e.PosterPath, e.Title), (e.BackdropPath, e.Title) }).Where(x => x.Item1 != null).GroupBy(x => x.Item1).ToDictionary(g => g.Key, g => g.First().Title);
            foreach (var (size, path) in paths)
            {
                ct.ThrowIfCancellationRequested();
                detail?.Report(new ScanProgress("images", idx++, paths.Count, titleOf.TryGetValue(path, out var tt) ? tt : null));
                var local = ImageFile(size, path);
                if (File.Exists(local)) continue;
                progress?.Report($"Images {++k}/{paths.Count}");
                try { Directory.CreateDirectory(ImgDir); File.WriteAllBytes(local, await http.GetByteArrayAsync($"https://image.tmdb.org/t/p/{size}{path}", ct)); } catch { }
            }
            detail?.Report(new ScanProgress("images", paths.Count, paths.Count, null));
            Save();
        }

        private static void Apply(IEnumerable<Entry> grp, JsonElement results, Dictionary<int, string> genres)
        {
            if (results.GetArrayLength() == 0) return;
            var r = results[0];
            string S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            string title = S("title") ?? S("name"), date = S("release_date") ?? S("first_air_date");
            var g = r.TryGetProperty("genre_ids", out var gi) ? string.Join(", ", gi.EnumerateArray().Select(x => genres.TryGetValue(x.GetInt32(), out var n) ? n : null).Where(n => n != null).Take(3)) : null;
            foreach (var e in grp)
            {
                e.TmdbId = r.GetProperty("id").GetInt32();
                if (title != null) e.Title = title;
                if (date != null && date.Length >= 4 && int.TryParse(date[..4], out var y)) e.Year = y;
                e.Overview = S("overview");
                e.Rating = r.TryGetProperty("vote_average", out var va) && va.ValueKind == JsonValueKind.Number ? va.GetDouble() : 0;
                e.Genres = g;
                e.PosterPath = S("poster_path"); e.BackdropPath = S("backdrop_path");
            }
        }

        /// <summary>
        /// The title logo of a film or show (transparent PNG from TMDB, in the UI language, else English, else without text language);
        /// cached in the image folder. Blocking: call it on a worker thread. Null if there is none (retried after a week).
        /// </summary>
        public static string LogoFile(string key, string kind, int tmdbId, string chosen = null)
        {
            if (chosen != null) { var c = Download("w500", chosen); if (c != null) return c; }   // the user's pick
            if (tmdbId <= 0) return null;
            string file = Path.Combine(ImgDir, $"logo_{(kind == "tv" ? "tv" : "movie")}_{tmdbId}.png"), none = file + ".none";
            if (File.Exists(file) && new FileInfo(file).Length > 0) return file;
            if (string.IsNullOrWhiteSpace(key) || (File.Exists(none) && DateTime.UtcNow - File.GetLastWriteTimeUtc(none) < TimeSpan.FromDays(7))) return null;
            key = key.Trim();
            try
            {
                using var http = Client(key);
                string lang = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
                using var d = JsonDocument.Parse(http.GetStringAsync(Q(key, $"https://api.themoviedb.org/3/{(kind == "tv" ? "tv" : "movie")}/{tmdbId}/images?include_image_language={lang},en,null")).GetAwaiter().GetResult());
                var logos = d.RootElement.TryGetProperty("logos", out var l) ? l.EnumerateArray().ToList() : new List<JsonElement>();
                string Lang(JsonElement e) => e.TryGetProperty("iso_639_1", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                string Path_(JsonElement e) => e.TryGetProperty("file_path", out var v) ? v.GetString() : null;
                var pick = logos.Where(e => Path_(e)?.EndsWith(".png", StringComparison.OrdinalIgnoreCase) == true)
                                .OrderBy(e => Lang(e) == lang ? 0 : Lang(e) == "en" ? 1 : 2).FirstOrDefault();
                if (pick.ValueKind == JsonValueKind.Object)
                {
                    var bytes = http.GetByteArrayAsync("https://image.tmdb.org/t/p/w500" + Path_(pick)).GetAwaiter().GetResult();
                    Directory.CreateDirectory(ImgDir); File.WriteAllBytes(file, bytes);
                    return file;
                }
            }
            catch { return null; }   // offline: try again next time
            try { Directory.CreateDirectory(ImgDir); File.WriteAllText(none, ""); } catch { }
            return null;
        }

        public static string ImageFile(string size, string path) => path == null ? null : Path.Combine(ImgDir, size + "_" + path.TrimStart('/'));

        private static readonly HttpClient ImgHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };

        /// <summary>A TMDB picture in this size, downloaded into the image folder once (no key needed). Blocking; null on failure.</summary>
        public static string Download(string size, string path)
        {
            var local = ImageFile(size, path);
            if (local == null) return null;
            if (File.Exists(local) && new FileInfo(local).Length > 0) return local;
            try { var b = ImgHttp.GetByteArrayAsync($"https://image.tmdb.org/t/p/{size}{path}").GetAwaiter().GetResult(); Directory.CreateDirectory(ImgDir); File.WriteAllBytes(local, b); return local; }
            catch { return null; }
        }

        /// <summary>
        /// Every poster, backdrop or logo TMDB has for a film or show (/movie|tv/{id}/images), the UI language and pictures without
        /// text first, then English, then the rest; best voted first. Throws InvalidOperationException with a message for the user.
        /// </summary>
        public static async Task<List<ArtOption>> ImageOptionsAsync(string key, string kind, int tmdbId, ArtKind art)
        {
            if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("No TMDB API key: add yours under Settings → Online services to choose other pictures.");
            if (tmdbId <= 0) throw new InvalidOperationException("This title is not matched on TMDB (Scan and match with a TMDB key first).");
            key = key.Trim();
            using var http = Client(key);
            string lang = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            string json;
            try { json = await http.GetStringAsync(Q(key, $"https://api.themoviedb.org/3/{(kind == "tv" ? "tv" : "movie")}/{tmdbId}/images")); }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized) { throw new InvalidOperationException("TMDB does not accept the API key."); }
            catch (Exception ex) { throw new InvalidOperationException("TMDB: " + ex.Message); }
            using var d = JsonDocument.Parse(json);
            string prop = art switch { ArtKind.Cover => "posters", ArtKind.Hero => "backdrops", _ => "logos" };
            var list = new List<ArtOption>();
            if (!d.RootElement.TryGetProperty(prop, out var arr)) return list;
            string thumb = art switch { ArtKind.Cover => "w185", _ => "w300" };
            foreach (var x in arr.EnumerateArray()
                .Select(x => (x, l: x.TryGetProperty("iso_639_1", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null,
                                 vote: x.TryGetProperty("vote_average", out var va) && va.ValueKind == JsonValueKind.Number ? va.GetDouble() : 0))
                .OrderByDescending(t => art == ArtKind.Hero && t.x.TryGetProperty("width", out var bw) ? bw.GetInt32() : 0)   // backgrounds: the largest first
                .ThenBy(t => t.l == lang ? 0 : t.l == null && art != ArtKind.Logo ? 0 : t.l == "en" ? 1 : 2).ThenByDescending(t => t.vote).Take(60))
            {
                string p = x.x.GetProperty("file_path").GetString();
                if (art == ArtKind.Logo && !p.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;   // the SVG logos cannot be drawn here
                int w = x.x.TryGetProperty("width", out var ww) ? ww.GetInt32() : 0, h = x.x.TryGetProperty("height", out var hh) ? hh.GetInt32() : 0;
                list.Add(new ArtOption { Id = p, Source = p, ThumbSource = thumb, W = w, H = h, Label = x.l == null ? "No text" : x.l.ToUpperInvariant() });
            }
            return list;
        }

        /// <summary>The picker's small copy of a TMDB option. Blocking.</summary>
        public static string Thumb(ArtOption o) => Download(o.ThumbSource ?? "w300", o.Source);

        /// <summary>Uses a TMDB picture for every entry of this title (all episodes of a show); null option = back to TMDB's first one.</summary>
        public void Choose(Entry e, ArtKind art, ArtOption o, string firstPoster = null, string firstBackdrop = null)
        {
            foreach (var x in Same(e))
                switch (art)
                {
                    case ArtKind.Cover: x.PosterPath = o?.Source ?? firstPoster ?? x.PosterPath; break;
                    case ArtKind.Hero: x.BackdropPath = o?.Source ?? firstBackdrop ?? x.BackdropPath; break;
                    default: x.LogoPath = o?.Source; break;
                }
            if (o != null) Download(art == ArtKind.Cover ? "w342" : art == ArtKind.Hero ? "original" : "w500", o.Source);
            Save();
        }

        /// <summary>The entries of the same title (one film, or every episode of a show).</summary>
        public IEnumerable<Entry> Same(Entry e) => e.TmdbId > 0 ? Entries.Where(x => x.TmdbId == e.TmdbId && x.Kind == e.Kind) : new[] { e };
    }
}
