using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace OdySee.HubApp
{
    /// <summary>
    /// SteamGridDB (steamgriddb.com): community covers, backgrounds and logos, also for games that are not on Steam (Minecraft,
    /// Battle.net, EA, hand-added games). Needs the user's own free API key (Tools → Online services; steamgriddb.com/profile/preferences/api).
    /// The game is found by its Steam app id when it has one, else by its title (an exact name first, else the first match; the
    /// picker lets the user choose another picture). Results are cached in %LOCALAPPDATA%\OdySee\cache\steam\sgdb.
    /// </summary>
    public static class SteamGridDb
    {
        private const string Api = "https://www.steamgriddb.com/api/v2/";
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(3);
        private static string CacheDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "cache", "steam", "sgdb");

        /// <summary>The user's API key (set from the Hub's settings); empty: SteamGridDB is not used.</summary>
        public static string ApiKey { get; set; }
        public static bool Enabled => !string.IsNullOrWhiteSpace(ApiKey);

        /// <summary>
        /// The "data" of an API answer (null when there is none) and whether the server answered at all: false for a wrong key,
        /// no connection or a server error, so that nothing is remembered as "not found".
        /// </summary>
        private static async Task<(JsonElement? data, bool answered)> GetAsync(string path)
        {
            if (!Enabled) return (null, false);
            await Gate.WaitAsync();
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Get, Api + path);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey.Trim());
                using var r = await Http.SendAsync(req);
                if (r.StatusCode == System.Net.HttpStatusCode.NotFound) return (null, true);
                if (!r.IsSuccessStatusCode) return (null, false);
                using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
                if (!d.RootElement.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.True || !d.RootElement.TryGetProperty("data", out var data)) return (null, true);
                return (data.Clone(), true);
            }
            catch { return (null, false); }
            finally { Gate.Release(); }
        }

        private static string Safe(string s) => string.Concat((s ?? "").Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_'));
        private static bool IsSteamId(string id) => !string.IsNullOrEmpty(id) && id.All(char.IsDigit);
        private static string CacheKey(string steamId, string title) => IsSteamId(steamId) ? "steam-" + steamId : string.IsNullOrWhiteSpace(title) ? null : "t-" + Safe(title.Trim().ToLowerInvariant());

        /// <summary>SteamGridDB's game id: by Steam app id, else by title (cached; "" = not found, asked again after a week).</summary>
        public static async Task<string> GameIdAsync(string steamId, string title)
        {
            string key = CacheKey(steamId, title);
            if (!Enabled || key == null) return null;
            string file = Path.Combine(CacheDir, key + ".id");
            try
            {
                if (File.Exists(file) && (new FileInfo(file).Length > 0 || DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < TimeSpan.FromDays(7)))
                { var c = File.ReadAllText(file).Trim(); return c.Length > 0 ? c : null; }
            }
            catch { }
            string id = null; bool answered = true;
            if (IsSteamId(steamId))
            {
                var (g, ok) = await GetAsync("games/steam/" + steamId); answered &= ok;
                if (g is JsonElement e && e.TryGetProperty("id", out var v)) id = v.GetRawText();
            }
            if (id == null && !string.IsNullOrWhiteSpace(title))
            {
                var (s, ok) = await GetAsync("search/autocomplete/" + Uri.EscapeDataString(title.Trim())); answered &= ok;
                if (s is JsonElement a && a.ValueKind == JsonValueKind.Array)
                {
                    var items = a.EnumerateArray().ToList();
                    var hit = items.FirstOrDefault(x => string.Equals(x.TryGetProperty("name", out var n) ? n.GetString() : null, title.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (hit.ValueKind == JsonValueKind.Undefined && items.Count > 0) hit = items[0];
                    if (hit.ValueKind == JsonValueKind.Object && hit.TryGetProperty("id", out var v)) id = v.GetRawText();
                }
            }
            if (id == null && !answered) return null;   // wrong key, offline: don't remember "not found"
            try { Directory.CreateDirectory(CacheDir); File.WriteAllText(file, id ?? ""); } catch { }
            return id;
        }

        private static string Endpoint(ArtKind kind) => kind switch
        {
            ArtKind.Cover => "grids/game/{0}?dimensions=600x900,342x482,660x930&types=static",
            ArtKind.Hero => "heroes/game/{0}?types=static",
            _ => "logos/game/{0}?types=static",
        };

        /// <summary>Every picture of this kind for the game, in SteamGridDB's order (most liked first). Never throws.</summary>
        public static async Task<List<ArtOption>> OptionsAsync(string steamId, string title, ArtKind kind) => (await OptionsCoreAsync(steamId, title, kind)).list;

        private static async Task<(List<ArtOption> list, bool answered)> OptionsCoreAsync(string steamId, string title, ArtKind kind)
        {
            var list = new List<ArtOption>();
            try
            {
                string id = await GameIdAsync(steamId, title);
                if (id == null) return (list, false);   // "not found" is cached by GameIdAsync itself
                var (data, answered) = await GetAsync(string.Format(Endpoint(kind), id));
                if (data is not JsonElement a || a.ValueKind != JsonValueKind.Array) return (list, answered);
                foreach (var x in a.EnumerateArray().Take(30))
                {
                    if (x.TryGetProperty("nsfw", out var nsfw) && nsfw.ValueKind == JsonValueKind.True) continue;
                    if (x.TryGetProperty("humor", out var humor) && humor.ValueKind == JsonValueKind.True) continue;
                    string url = x.TryGetProperty("url", out var u) ? u.GetString() : null;
                    if (string.IsNullOrEmpty(url)) continue;
                    string style = x.TryGetProperty("style", out var st) ? st.GetString() : null;
                    list.Add(new ArtOption
                    {
                        Id = "sgdb:" + x.GetProperty("id").GetRawText(),
                        Label = "SteamGridDB" + (string.IsNullOrEmpty(style) || style == "alternate" ? "" : " · " + style),
                        Source = url,
                        ThumbSource = x.TryGetProperty("thumb", out var t) ? t.GetString() : null,
                        W = x.TryGetProperty("width", out var w) && w.ValueKind == JsonValueKind.Number ? w.GetInt32() : 0,
                        H = x.TryGetProperty("height", out var h) && h.ValueKind == JsonValueKind.Number ? h.GetInt32() : 0,
                    });
                }
                return (list, true);
            }
            catch { return (list, false); }
        }

        /// <summary>
        /// The default picture of this kind from SteamGridDB (the top one), downloaded once; null when there is none or no key.
        /// Blocking: call it on a worker thread.
        /// </summary>
        public static string DefaultFile(string steamId, string title, ArtKind kind)
        {
            string key = CacheKey(steamId, title);
            if (!Enabled || key == null) return null;
            string name = key + "." + SteamArt.KindName(kind), baseName = Path.Combine(CacheDir, name), none = baseName + ".none";
            try
            {
                if (Directory.Exists(CacheDir))
                {
                    var have = Directory.EnumerateFiles(CacheDir, name + ".*").FirstOrDefault(f => !f.EndsWith(".none", StringComparison.OrdinalIgnoreCase) && new FileInfo(f).Length > 0);
                    if (have != null) return have;
                }
                if (File.Exists(none) && DateTime.UtcNow - File.GetLastWriteTimeUtc(none) < TimeSpan.FromDays(3)) return null;
                var (opts, answered) = OptionsCoreAsync(steamId, title, kind).GetAwaiter().GetResult();
                foreach (var o in opts.Take(3))
                {
                    try
                    {
                        using var r = Http.GetAsync(o.Source).GetAwaiter().GetResult();
                        if (!r.IsSuccessStatusCode) continue;
                        var bytes = r.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                        if (bytes.Length < 500) continue;
                        string ext = Path.GetExtension(new Uri(o.Source).AbsolutePath); if (string.IsNullOrEmpty(ext) || ext.Length > 5) ext = ".png";
                        Directory.CreateDirectory(CacheDir);
                        File.WriteAllBytes(baseName + ext, bytes);
                        return baseName + ext;
                    }
                    catch { }
                }
                if (answered) { Directory.CreateDirectory(CacheDir); File.WriteAllText(none, ""); }
            }
            catch { }
            return null;
        }
    }
}
