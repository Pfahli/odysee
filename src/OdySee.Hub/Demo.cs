using System.IO;
using System.Net.Http;
using System.Text.Json;
using OdySee.Games.Library;

namespace OdySee.HubApp
{
    /// <summary>
    /// Demo mode for screenshots (environment variable ODYSEE_DEMO=1): the libraries show placeholders instead of the user's
    /// own titles. Movies: well-known films released in 3D (Avatar first), matched on TMDB. Games: well-known Steam games
    /// (Red Dead Redemption 2, Crysis, Palworld …) with Steam's artwork and the layer their profile or the community list names. Nothing is started, the
    /// settings are not saved and the user's library file is not touched (the demo library lives in library\demo).
    /// </summary>
    public static class Demo
    {
        public static readonly bool On = Environment.GetEnvironmentVariable("ODYSEE_DEMO") == "1";

        public static string Dir => Path.Combine(MediaLibrary.Dir, "demo");
        public static string LibraryFile => Path.Combine(Dir, "library.json");
        private static string GamesFile => Path.Combine(Dir, "games.json");
        public static bool IsDemoFile(string f) => f != null && f.StartsWith(Dir, StringComparison.OrdinalIgnoreCase);

        // films with a 3D cinema / Blu-ray 3D release, in this order (Avatar first)
        private static readonly (string title, int year)[] Films =
        {
            ("Avatar", 2009), ("Avatar: The Way of Water", 2022), ("Avatar: Fire and Ash", 2025), ("Gravity", 2013), ("Life of Pi", 2012),
            ("Hugo", 2011), ("TRON: Legacy", 2010), ("How to Train Your Dragon", 2010), ("Toy Story 3", 2010), ("Up", 2009),
            ("Coraline", 2009), ("Avengers: Endgame", 2019), ("Avengers: Infinity War", 2018), ("Doctor Strange", 2016),
            ("Star Wars: The Force Awakens", 2015), ("Jurassic World", 2015), ("Mad Max: Fury Road", 2015), ("Dune", 2021),
            ("Dune: Part Two", 2024), ("Frozen", 2013), ("Inside Out", 2015), ("Prometheus", 2012), ("Pacific Rim", 2013),
            ("Alita: Battle Angel", 2019), ("The Martian", 2015), ("Ready Player One", 2018), ("Guardians of the Galaxy", 2014),
            ("The Hobbit: An Unexpected Journey", 2012), ("Spider-Man: Into the Spider-Verse", 2018),
        };

        // well-known games (Steam app ids), the ones OdySee is made for first; names come from Steam
        private static readonly string[] GameIds =
        {
            "1174180",  // Red Dead Redemption 2
            "17300",    // Crysis
            "1623730",  // Palworld
            "1091500",  // Cyberpunk 2077
            "292030",   // The Witcher 3: Wild Hunt
            "990080",   // Hogwarts Legacy
            "1086940",  // Baldur's Gate 3
            "264710",   // Subnautica
            "1066780",  // Transport Fever 2
            "1551360",  // Forza Horizon 5
            "782330",   // DOOM Eternal
            "2050650",  // Resident Evil 4
            "1593500",  // God of War
            "1151640",  // Horizon Zero Dawn
            "1190460",  // Death Stranding
            "870780",   // Control
            "489830",   // The Elder Scrolls V: Skyrim Special Edition
            "377160",   // Fallout 4
            "620",      // Portal 2
            "220",      // Half-Life 2
            "227300",   // Euro Truck Simulator 2
            "413150",   // Stardew Valley
            "367520",   // Hollow Knight
            "105600",   // Terraria
        };

        private sealed class DemoGame { public string AppId { get; set; } public string Name { get; set; } }

        /// <summary>Builds the demo libraries once (cached in library\demo). Blocking; call before the window loads them.</summary>
        public static void Prepare(string tmdbKey, Action<string> log)
        {
            // English everywhere (TMDB titles, overviews, logos follow the UI language): the screenshots are for everyone
            var en = System.Globalization.CultureInfo.GetCultureInfo("en-US");
            System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = en; System.Globalization.CultureInfo.CurrentUICulture = en;
            Directory.CreateDirectory(Dir);
            // on the thread pool: waiting on the UI thread for awaits that come back to it would never end
            try { if (!File.Exists(LibraryFile)) Task.Run(() => BuildMovies(tmdbKey?.Trim(), log)).GetAwaiter().GetResult(); } catch (Exception ex) { log("demo films: " + ex.Message); }
            try { if (!File.Exists(GamesFile)) Task.Run(() => BuildGames(log)).GetAwaiter().GetResult(); } catch (Exception ex) { log("demo games: " + ex.Message); }
            _topFilms = null;                                                    // read before the library existed (the key lookup loads the settings)
        }

        // online games with anti-cheat: OdySee puts no layer into those, so the demo does not either (none in the list now)
        private static readonly HashSet<string> AntiCheat = new()
        {
            "730", "570", "440", "1422450",                    // VAC: Counter-Strike 2, Dota 2, Team Fortress 2, Deadlock
            "578080", "271590", "3240220", "359550",            // BattlEye: PUBG, GTA V Legacy / Enhanced, Rainbow Six Siege
            "1172470", "252490", "381210", "236390", "230410",  // Easy Anti-Cheat: Apex, Rust, Dead by Daylight, War Thunder, Warframe
            "1938090", "2767030", "2357570",                    // Call of Duty (Ricochet), Marvel Rivals, Overwatch 2
        };

        /// <summary>The demo game's layer: none for games with anti-cheat, else the community list's.</summary>
        public static OdySee.Games.Compatibility.SupportInfo Support(InstalledGame g)
        {
            if (AntiCheat.Contains(g.StoreId))
                return new OdySee.Games.Compatibility.SupportInfo { Layer = OdySee.Games.Compatibility.SupportLayer.Ai, AntiCheat = true, AntiCheatName = "anti-cheat", Reason = "online game with anti-cheat: no in-game layer, 3D Conversion is safe" };
            var sup = OdySee.Games.Compatibility.LayerAdvisor.FromList(g);
            // wiz3D first, as for real games: a game its compatibility list rates working / mostly working
            var wz = OdySee.Games.Pipelines.Wiz3d.IsDownloaded ? OdySee.Games.Pipelines.Wiz3d.Find(g, null) : null;
            if (wz?.Recommended == true)
            {
                var alts = sup == null ? new List<OdySee.Games.Compatibility.SupportLayer>() : new[] { sup.Layer }.Concat(sup.Alternatives).ToList();
                alts.Remove(OdySee.Games.Compatibility.SupportLayer.Wiz3D); if (!alts.Contains(OdySee.Games.Compatibility.SupportLayer.Ai)) alts.Add(OdySee.Games.Compatibility.SupportLayer.Ai);
                return new OdySee.Games.Compatibility.SupportInfo { Layer = OdySee.Games.Compatibility.SupportLayer.Wiz3D, Alternatives = alts, Api = sup?.Api ?? wz.Api, Source = "wiz3D list", Wiz3dStatus = wz.Status, Reason = "wiz3D (listed as " + wz.Status + "): draws a picture for each eye, shown in 3D on the Odyssey" };
            }
            return sup ?? new OdySee.Games.Compatibility.SupportInfo { Layer = OdySee.Games.Compatibility.SupportLayer.Ai, Reason = "not on the community list" };
        }

        private static async Task BuildMovies(string key, Action<string> log)
        {
            var lib = new MediaLibrary();
            int i = 0;
            foreach (var (title, year) in Films)
            {
                bool full = i % 3 != 2;                                       // a mix of the 3D layouts a collection has
                lib.Entries.Add(new MediaLibrary.Entry
                {
                    File = Path.Combine(Dir, $"film{i++:00}.mkv"), Title = title, Year = year, Kind = "movie",
                    Format = i % 4 == 0 ? "TB" : "SBS", FormatSource = "name", Width = full ? 3840 : 1920, Height = 1080,
                    Seconds = 2 * 3600, Probed = DateTime.Now, Added = DateTime.Now,
                });
            }
            if (string.IsNullOrWhiteSpace(key)) { lib.Save(); log("demo films: no TMDB key, titles only"); return; }
            await lib.MatchAsync(key, null);                                   // posters, backdrops, overview, rating, genres
            // the runtime from TMDB gives the length; the list order is the order ("Recently added" starts with Avatar)
            using var http = MediaLibrary.Client(key);
            foreach (var e in lib.Entries.Where(e => e.TmdbId > 0))
                try
                {
                    using var d = JsonDocument.Parse(await http.GetStringAsync(MediaLibrary.Q(key, $"https://api.themoviedb.org/3/movie/{e.TmdbId}")));
                    if (d.RootElement.TryGetProperty("runtime", out var rt) && rt.ValueKind == JsonValueKind.Number && rt.GetInt32() > 0) e.Seconds = rt.GetInt32() * 60;
                    await Task.Delay(60);
                }
                catch { }
            for (int k = 0; k < lib.Entries.Count; k++) lib.Entries[k].Added = DateTime.Now.AddHours(-k);
            lib.Save();
            log($"demo films: {lib.Entries.Count(e => e.TmdbId > 0)} of {lib.Entries.Count} found on TMDB");
        }

        private static async Task BuildGames(Action<string> log)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("OdySee");
            var games = new List<DemoGame>();
            foreach (var id in GameIds)
            {
                try
                {
                    using var d = JsonDocument.Parse(await http.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={id}&filters=basic"));
                    var a = d.RootElement.GetProperty(id);
                    if (!a.GetProperty("success").GetBoolean()) continue;
                    var data = a.GetProperty("data");
                    // only games with Steam library art (very new ones have none yet: blank tiles)
                    using (var art = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/library_600x900.jpg")))
                        if (!art.IsSuccessStatusCode) continue;
                    games.Add(new DemoGame { AppId = id, Name = data.GetProperty("name").GetString() });
                    await Task.Delay(150);                                           // the store API's rate limit
                }
                catch { }
            }
            File.WriteAllText(GamesFile, JsonSerializer.Serialize(games, new JsonSerializerOptions { WriteIndented = true }));
            log($"demo games: {games.Count} of {GameIds.Length}");
        }

        /// <summary>The demo games as installed Steam games without a folder (artwork comes by app id).</summary>
        public static List<InstalledGame> Games()
        {
            try
            {
                var list = JsonSerializer.Deserialize<List<DemoGame>>(File.ReadAllText(GamesFile)) ?? new();
                return list.Select(g => new InstalledGame { Store = GameStore.Steam, StoreId = g.AppId, Title = g.Name }).ToList();
            }
            catch { return new List<InstalledGame>(); }
        }

        /// <summary>"Recently played" for the demo: the first games and films, mixed.</summary>
        private static List<string> _topFilms;
        private static List<string> TopFilms => _topFilms ??= MediaLibrary.Load().Entries.OrderByDescending(e => e.Added)
            .Where((e, k) => k is 0 or 3 or 4).Select(e => e.File).ToList();   // Avatar, Gravity, Life of Pi (not three Avatars)

        public static List<string> Recent()
        {
            var films = TopFilms.Select(f => "media:" + f).ToList();
            var games = Games().Take(3).Select(g => "game:" + g.Key).ToList();   // games with a 3D layer first
            var r = new List<string>();
            for (int k = 0; k < 3; k++) { if (k < games.Count) r.Add(games[k]); if (k < films.Count) r.Add(films[k]); }
            return r;
        }

        /// <summary>A watched share for the recently played demo films, so the tiles show their progress bar.</summary>
        public static float Share(string file)
        {
            int k = TopFilms.FindIndex(f => string.Equals(f, file, StringComparison.OrdinalIgnoreCase));
            return k switch { 0 => 0.62f, 1 => 0.28f, 2 => 0.85f, _ => 0 };
        }
    }
}
