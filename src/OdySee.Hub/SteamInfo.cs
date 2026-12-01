using System.IO;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Win32;

namespace OdySee.HubApp
{
    /// <summary>
    /// Cover art and user rating for Steam games on the tile view. Art comes from the Steam client's own library cache first,
    /// then from Steam's public CDN. The rating is SteamDB's formula applied to Steam's public review summary
    /// (SteamDB has no public API; the tile links to the game's SteamDB page). Everything is cached in %LOCALAPPDATA%\OdySee\cache\steam.
    /// </summary>
    public static class SteamInfo
    {
        public sealed class Rating { public int Positive { get; set; } public int Total { get; set; } public string Desc { get; set; } public DateTime Fetched { get; set; } }

        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(4);
        private static string CacheDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "cache", "steam");

        public static string SteamDbUrl(string appId) => "https://steamdb.info/app/" + appId + "/";
        public static string StoreUrl(string appId) => "https://store.steampowered.com/app/" + appId + "/";

        /// <summary>SteamDB's rating: the positive share pulled towards 50 % when there are few reviews.</summary>
        public static double SteamDbScore(int positive, int total)
        {
            if (total <= 0) return 0;
            double avg = positive / (double)total;
            return avg - (avg - 0.5) * Math.Pow(2, -Math.Log10(total + 1));
        }

        private static bool IsSteamId(string id) => !string.IsNullOrEmpty(id) && id.All(char.IsDigit);

        /// <summary>
        /// Local file of a portrait cover: the user's choice, then Steam (600×900, or the wide header), then SteamGridDB (with the
        /// user's key; by app id, or by <paramref name="title"/> for a game that is not on Steam). Null if there is none.
        /// </summary>
        public static async Task<string> CoverAsync(string appId, string title = null)
        {
            var custom = SteamArt.Custom(appId, ArtKind.Cover); if (custom != null) return custom;   // chosen by the user (also for games added by hand)
            string steam = IsSteamId(appId) ? await SteamCoverAsync(appId) : null;
            if (steam != null || !SteamGridDb.Enabled) return steam;
            return await Task.Run(() => SteamGridDb.DefaultFile(IsSteamId(appId) ? appId : null, title, ArtKind.Cover));
        }

        /// <summary>The background: the user's choice, Steam's key art, then SteamGridDB's top hero. Blocking.</summary>
        public static string HeroFile(string appId, string title = null)
        {
            var custom = SteamArt.Custom(appId, ArtKind.Hero); if (custom != null) return custom;
            return (IsSteamId(appId) ? SteamHeroFile(appId) : null) ?? SteamGridDb.DefaultFile(IsSteamId(appId) ? appId : null, title, ArtKind.Hero);
        }

        /// <summary>The title logo: the user's choice, Steam's logo, then SteamGridDB's top logo. Blocking.</summary>
        public static string LogoFile(string appId, string title = null)
        {
            var custom = SteamArt.Custom(appId, ArtKind.Logo); if (custom != null) return custom;
            return (IsSteamId(appId) ? SteamLogoFile(appId) : null) ?? SteamGridDb.DefaultFile(IsSteamId(appId) ? appId : null, title, ArtKind.Logo);
        }

        private static async Task<string> SteamCoverAsync(string appId)
        {
            Directory.CreateDirectory(CacheDir);
            string cached = Path.Combine(CacheDir, appId + ".jpg");
            if (File.Exists(cached) && new FileInfo(cached).Length > 0) return cached;
            string local = FromSteamClient(appId);
            if (local != null) { try { File.Copy(local, cached, true); return cached; } catch { return local; } }
            await Gate.WaitAsync();
            try
            {
                foreach (var url in new[]
                {
                    $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{appId}/library_600x900.jpg",
                    $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/library_600x900.jpg",
                    $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg",
                })
                {
                    try
                    {
                        using var r = await Http.GetAsync(url);
                        if (!r.IsSuccessStatusCode) continue;
                        var bytes = await r.Content.ReadAsByteArrayAsync();
                        if (bytes.Length < 1000) continue;
                        await File.WriteAllBytesAsync(cached, bytes);
                        return cached;
                    }
                    catch { }
                }
                return null;
            }
            finally { Gate.Release(); }
        }

        /// <summary>
        /// The game's wide key art (library_hero, the picture SteamDB and the Steam library show at the top): the Steam client's
        /// cache first, then Steam's CDN; cached. Blocking: call it on a worker thread. Null if the game has none.
        /// </summary>
        private static string SteamHeroFile(string appId)
        {
            Directory.CreateDirectory(CacheDir);
            // the high-resolution key art first (library_hero_2x, 3840×1240; the Steam client keeps only the 1920 one)
            string big = Path.Combine(CacheDir, appId + ".hero2x.jpg"), bigNone = big + ".none";
            if (File.Exists(big) && new FileInfo(big).Length > 0) return big;
            if (!File.Exists(bigNone) || DateTime.UtcNow - File.GetLastWriteTimeUtc(bigNone) > TimeSpan.FromDays(7))
            {
                foreach (var url in new[] { $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{appId}/library_hero_2x.jpg", $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/library_hero_2x.jpg" })
                {
                    try
                    {
                        using var r = Http.GetAsync(url).GetAwaiter().GetResult();
                        if (!r.IsSuccessStatusCode) continue;
                        var bytes = r.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                        if (bytes.Length < 1000) continue;
                        File.WriteAllBytes(big, bytes);
                        return big;
                    }
                    catch { }
                }
                try { File.WriteAllText(bigNone, ""); } catch { }
            }
            string cached = Path.Combine(CacheDir, appId + ".hero.jpg"), none = cached + ".none";
            if (File.Exists(cached) && new FileInfo(cached).Length > 0) return cached;
            if (File.Exists(none) && DateTime.UtcNow - File.GetLastWriteTimeUtc(none) < TimeSpan.FromDays(7)) return null;
            try
            {
                string steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
                if (steam != null)
                {
                    string lc = Path.Combine(steam.Replace('/', '\\'), "appcache", "librarycache"), dir = Path.Combine(lc, appId);
                    string local = File.Exists(Path.Combine(lc, appId + "_library_hero.jpg")) ? Path.Combine(lc, appId + "_library_hero.jpg")
                        : Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "library_hero*.jpg", SearchOption.AllDirectories).FirstOrDefault(f => !f.Contains("blur", StringComparison.OrdinalIgnoreCase)) : null;
                    if (local != null) { File.Copy(local, cached, true); return cached; }
                }
            }
            catch { }
            foreach (var url in new[]
            {
                $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{appId}/library_hero.jpg",
                $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/library_hero.jpg",
            })
            {
                try
                {
                    using var r = Http.GetAsync(url).GetAwaiter().GetResult();
                    if (!r.IsSuccessStatusCode) continue;
                    var bytes = r.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                    if (bytes.Length < 1000) continue;
                    File.WriteAllBytes(cached, bytes);
                    return cached;
                }
                catch { }
            }
            try { File.WriteAllText(none, ""); } catch { }
            return null;
        }

        /// <summary>The game's title logo (transparent PNG): Steam client cache first, then the CDN; cached. Blocking. Null if none.</summary>
        private static string SteamLogoFile(string appId)
        {
            Directory.CreateDirectory(CacheDir);
            string cached = Path.Combine(CacheDir, appId + ".logo.png"), none = cached + ".none";
            if (File.Exists(cached) && new FileInfo(cached).Length > 0) return cached;
            if (File.Exists(none) && DateTime.UtcNow - File.GetLastWriteTimeUtc(none) < TimeSpan.FromDays(7)) return null;
            try
            {
                string steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
                if (steam != null)
                {
                    string lc = Path.Combine(steam.Replace('/', '\\'), "appcache", "librarycache"), dir = Path.Combine(lc, appId);
                    string local = File.Exists(Path.Combine(lc, appId + "_logo.png")) ? Path.Combine(lc, appId + "_logo.png")
                        : Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "logo.png", SearchOption.AllDirectories).FirstOrDefault() : null;
                    if (local != null) { File.Copy(local, cached, true); return cached; }
                }
            }
            catch { }
            foreach (var url in new[]
            {
                $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{appId}/logo.png",
                $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/logo.png",
            })
            {
                try
                {
                    using var r = Http.GetAsync(url).GetAwaiter().GetResult();
                    if (!r.IsSuccessStatusCode) continue;
                    var bytes = r.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                    if (bytes.Length < 500) continue;
                    File.WriteAllBytes(cached, bytes);
                    return cached;
                }
                catch { }
            }
            try { File.WriteAllText(none, ""); } catch { }
            return null;
        }

        private static string FromSteamClient(string appId)
        {
            try
            {
                string steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
                if (steam == null) return null;
                string lc = Path.Combine(steam.Replace('/', '\\'), "appcache", "librarycache");
                string old = Path.Combine(lc, appId + "_library_600x900.jpg");      // older client layout
                if (File.Exists(old)) return old;
                string dir = Path.Combine(lc, appId);                                // newer layout: one folder per game
                if (Directory.Exists(dir))
                    return Directory.EnumerateFiles(dir, "library_600x900*.jpg", SearchOption.AllDirectories).FirstOrDefault()
                        ?? Directory.EnumerateFiles(dir, "library_capsule*.jpg", SearchOption.AllDirectories).FirstOrDefault();
            }
            catch { }
            return null;
        }

        /// <summary>
        /// The store's short description in the Hub's language (German when it is German, else English; cached for 30 days):
        /// plain text, entities decoded; null when there is none.
        /// </summary>
        public static async Task<string> DescriptionAsync(string appId, string lang)
        {
            if (string.IsNullOrEmpty(appId) || !appId.All(char.IsDigit)) return null;
            string l = lang == "de" ? "german" : "english";
            Directory.CreateDirectory(CacheDir);
            string file = Path.Combine(CacheDir, appId + ".desc." + l + ".txt");
            try { if (File.Exists(file) && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < TimeSpan.FromDays(30)) { var c = File.ReadAllText(file); return c.Length > 0 ? c : null; } } catch { }
            await Gate.WaitAsync();
            try
            {
                var json = await Http.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={appId}&l={l}&filters=basic");
                using var d = JsonDocument.Parse(json);
                string text = "";
                if (d.RootElement.TryGetProperty(appId, out var a) && a.TryGetProperty("data", out var data) && data.TryGetProperty("short_description", out var sd))
                    text = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(sd.GetString() ?? "", "<[^>]+>", " "));
                text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
                File.WriteAllText(file, text);
                return text.Length > 0 ? text : null;
            }
            catch { try { return File.Exists(file) ? File.ReadAllText(file) : null; } catch { return null; } }
            finally { Gate.Release(); }
        }

        /// <summary>Steam's review summary (cached for a week); null if it cannot be fetched.</summary>
        public static async Task<Rating> RatingAsync(string appId)
        {
            if (string.IsNullOrEmpty(appId) || !appId.All(char.IsDigit)) return null;
            Directory.CreateDirectory(CacheDir);
            string file = Path.Combine(CacheDir, appId + ".rating.json");
            Rating old = null;
            try { if (File.Exists(file)) old = JsonSerializer.Deserialize<Rating>(File.ReadAllText(file)); } catch { }
            if (old != null && DateTime.UtcNow - old.Fetched < TimeSpan.FromDays(7)) return old;
            await Gate.WaitAsync();
            try
            {
                // the review histogram (all languages, whole lifetime in monthly rollups); /appreviews now redirects to the store front
                var json = await Http.GetStringAsync($"https://store.steampowered.com/appreviewhistogram/{appId}?l=all&review_score_preference=0");
                using var d = JsonDocument.Parse(json);
                if (!d.RootElement.TryGetProperty("results", out var res) || !res.TryGetProperty("rollups", out var rolls)) return old;
                long up = 0, down = 0;
                foreach (var x in rolls.EnumerateArray())
                {
                    if (x.TryGetProperty("recommendations_up", out var u)) up += u.GetInt64();
                    if (x.TryGetProperty("recommendations_down", out var dn)) down += dn.GetInt64();
                }
                var r = new Rating { Positive = (int)Math.Min(int.MaxValue, up), Total = (int)Math.Min(int.MaxValue, up + down), Fetched = DateTime.UtcNow };
                File.WriteAllText(file, JsonSerializer.Serialize(r));
                return r;
            }
            catch { return old; }
            finally { Gate.Release(); }
        }
    }
}
