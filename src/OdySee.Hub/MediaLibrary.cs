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
            public DateTime Matched { get; set; }
        }

        public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "library");
        private static string DbFile => Path.Combine(Dir, "library.json");
        private static string ImgDir => Path.Combine(Dir, "img");
        public static readonly string[] VideoExt = { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".m4v", ".webm", ".ts", ".m2ts" };

        public List<Entry> Entries { get; private set; } = new();

        public static MediaLibrary Load()
        {
            var l = new MediaLibrary();
            try { if (File.Exists(DbFile)) l.Entries = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(DbFile)) ?? new(); } catch { }
            return l;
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
                    found.Add(known.TryGetValue(f, out var k) ? k : Parse(f));
                }
            }
            Entries = found;
            return found.Count;
        }

        // ---------------------------------------------------------------- TMDB
        private static HttpClient Client(string key)
        {
            var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("OdySee");
            if (key.Length > 40) h.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key); // v4 read access token
            return h;
        }
        private static string Q(string key, string url) => key.Length > 40 ? url : url + (url.Contains('?') ? "&" : "?") + "api_key=" + Uri.EscapeDataString(key);

        /// <summary>Matches unmatched entries on TMDB (search by title and year), downloads posters and backdrops. Reports progress.</summary>
        public async Task MatchAsync(string key, IProgress<string> progress, CancellationToken ct = default)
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
            var groups = Entries.Where(e => e.TmdbId == 0 && (DateTime.Now - e.Matched).TotalDays > 7).GroupBy(e => (e.Kind, e.Title.ToLowerInvariant(), e.Kind == "tv" ? 0 : e.Year)).ToList();
            int i = 0;
            foreach (var grp in groups)
            {
                ct.ThrowIfCancellationRequested();
                var first = grp.First();
                progress?.Report($"TMDB {++i}/{groups.Count}: {first.Title}");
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
            int k = 0;
            foreach (var (size, path) in paths)
            {
                ct.ThrowIfCancellationRequested();
                var local = ImageFile(size, path);
                if (File.Exists(local)) continue;
                progress?.Report($"Images {++k}/{paths.Count}");
                try { Directory.CreateDirectory(ImgDir); File.WriteAllBytes(local, await http.GetByteArrayAsync($"https://image.tmdb.org/t/p/{size}{path}", ct)); } catch { }
            }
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

        public static string ImageFile(string size, string path) => path == null ? null : Path.Combine(ImgDir, size + "_" + path.TrimStart('/'));
    }
}
