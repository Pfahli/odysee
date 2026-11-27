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

        /// <summary>Local file of a portrait cover (600×900), or of the wide header as a fallback; null if there is none.</summary>
        public static async Task<string> CoverAsync(string appId)
        {
            if (string.IsNullOrEmpty(appId) || !appId.All(char.IsDigit)) return null;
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
