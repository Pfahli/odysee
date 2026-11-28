using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace OdySee.HubApp
{
    /// <summary>The three pictures of a title: box art / poster, background (hero / key art / backdrop), title logo.</summary>
    public enum ArtKind { Cover, Hero, Logo }

    /// <summary>One picture to choose from: where it comes from (a local file or a URL), a caption, a stable id.</summary>
    public sealed class ArtOption
    {
        public string Id, Label, Source, ThumbSource;
        /// <summary>The picture's own size when known (0 otherwise).</summary>
        public int W, H;
        /// <summary>The caption with the picture's size ("Steam store · 3840×1240").</summary>
        public string Caption => (Label ?? "") + (W > 0 && H > 0 ? $" · {W}×{H}" : "");
        public bool IsLocal => Source != null && !Source.StartsWith("http", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Other artwork for games: everything the Steam client keeps for the game (appcache\librarycache\{appid}\, the user's own
    /// grid pictures in userdata\*\config\grid), and Steam's public store assets (library capsule, hero, logo, page background,
    /// screenshots; no key). The choice is a copy in %LOCALAPPDATA%\OdySee\cache\steam\custom\{key}.{kind}.*, which
    /// <see cref="SteamInfo"/> prefers everywhere; "default" deletes it. Keys: the Steam app id, or "manual-…" for added games.
    /// </summary>
    public static class SteamArt
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        private static string CacheDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "cache", "steam");
        public static string CustomDir => Path.Combine(CacheDir, "custom");
        private static string AltDir => Path.Combine(CacheDir, "alt");
        private const string Cdn = "https://shared.cloudflare.steamstatic.com/store_item_assets/";

        public static string KindName(ArtKind k) => k switch { ArtKind.Cover => "cover", ArtKind.Hero => "hero", _ => "logo" };

        /// <summary>The chosen picture of a title (null: none chosen, the default is used).</summary>
        public static string Custom(string key, ArtKind kind)
        {
            if (string.IsNullOrEmpty(key) || !Directory.Exists(CustomDir)) return null;
            try { return Directory.EnumerateFiles(CustomDir, Safe(key) + "." + KindName(kind) + ".*").FirstOrDefault(f => !f.EndsWith(".src", StringComparison.OrdinalIgnoreCase) && new FileInfo(f).Length > 0); }
            catch { return null; }
        }

        /// <summary>The id of the chosen option (to mark it in the picker), "file" for a picture from disk, null for the default.</summary>
        public static string ChosenId(string key, ArtKind kind)
        {
            string f = Custom(key, kind);
            if (f == null) return null;
            try { string src = Path.Combine(CustomDir, Safe(key) + "." + KindName(kind) + ".src"); return File.Exists(src) ? File.ReadAllText(src).Trim() : "file"; } catch { return "file"; }
        }

        public static void Reset(string key, ArtKind kind)
        {
            if (string.IsNullOrEmpty(key) || !Directory.Exists(CustomDir)) return;
            foreach (var f in Directory.EnumerateFiles(CustomDir, Safe(key) + "." + KindName(kind) + ".*").ToList()) try { File.Delete(f); } catch { }
        }

        /// <summary>Uses this option for the title from now on (downloads it if needed). Blocking.</summary>
        public static bool Choose(string key, ArtKind kind, ArtOption o)
        {
            string file = Fetch(o.Source, kind == ArtKind.Logo ? 500 : 1000);
            if (file == null) return false;
            return SetFile(key, kind, file, o.Id);
        }

        /// <summary>Uses a picture from disk (or a fetched one) for the title.</summary>
        public static bool SetFile(string key, ArtKind kind, string file, string id = "file")
        {
            if (string.IsNullOrEmpty(key) || file == null || !File.Exists(file)) return false;
            try
            {
                Directory.CreateDirectory(CustomDir);
                Reset(key, kind);
                string ext = Path.GetExtension(file); if (string.IsNullOrEmpty(ext) || ext.Length > 5) ext = ".img";
                File.Copy(file, Path.Combine(CustomDir, Safe(key) + "." + KindName(kind) + ext), true);
                File.WriteAllText(Path.Combine(CustomDir, Safe(key) + "." + KindName(kind) + ".src"), id ?? "file");
                return true;
            }
            catch { return false; }
        }

        /// <summary>A small local copy for the picker (the local file itself, or downloaded once into the cache). Blocking.</summary>
        public static string Thumb(ArtOption o) => Fetch(o.ThumbSource ?? o.Source, 500);

        /// <summary>A local file for a source: the file itself, or the URL downloaded into cache\steam\alt. Null when it fails.</summary>
        private static string Fetch(string source, int minBytes)
        {
            if (source == null) return null;
            if (!source.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return File.Exists(source) ? source : null;
            string ext = Path.GetExtension(new Uri(source).AbsolutePath); if (string.IsNullOrEmpty(ext) || ext.Length > 5) ext = ".jpg";
            string file = Path.Combine(AltDir, Hash(source) + ext), none = file + ".none";
            if (File.Exists(file) && new FileInfo(file).Length > 0) return file;
            if (File.Exists(none) && DateTime.UtcNow - File.GetLastWriteTimeUtc(none) < TimeSpan.FromDays(3)) return null;
            try
            {
                Directory.CreateDirectory(AltDir);
                using var r = Http.GetAsync(source).GetAwaiter().GetResult();
                var bytes = r.IsSuccessStatusCode ? r.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult() : null;
                if (bytes == null || bytes.Length < Math.Min(minBytes, 200)) { File.WriteAllText(none, ""); return null; }
                File.WriteAllBytes(file, bytes);
                return file;
            }
            catch { return null; }
        }

        private static string Hash(string s) => System.Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)))[..20].ToLowerInvariant();
        private static string Safe(string key) => string.Concat(key.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_'));

        /// <summary>A stable art key for a game that is not on Steam (added by hand).</summary>
        public static string ManualKey(string exe) => "manual-" + Hash((exe ?? "").ToLowerInvariant());

        /// <summary>Every picture of this kind for a Steam game: the Steam client's files first, then the store's. Never throws.</summary>
        public static async Task<List<ArtOption>> OptionsAsync(string appId, ArtKind kind)
        {
            var list = new List<ArtOption>();
            if (string.IsNullOrEmpty(appId) || !appId.All(char.IsDigit)) return list;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string id, string label, string src, string thumb = null)
            {
                if (src == null) return;
                string same = src.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? new Uri(src).AbsolutePath : id;   // the same store file under another host or ?t=
                if (seen.Add(same)) list.Add(new ArtOption { Id = id.StartsWith("store:") || id.StartsWith("cdn:") ? "url:" + same : id, Label = label, Source = src, ThumbSource = thumb });
            }
            try { await Task.Run(() => AddLocal(appId, kind, Add)); } catch { }
            try { await AddStoreAsync(appId, kind, Add); } catch { }
            // every picture's real size (shown with it); backgrounds: the largest first
            await Task.WhenAll(list.Select(async o =>
            {
                var (w, h) = o.IsLocal ? SteamArt.ImageSize(o.Source) : await RemoteSizeAsync(o.Source);
                o.W = w; o.H = h;
            }));
            if (kind == ArtKind.Hero) list = list.OrderByDescending(o => (long)o.W * o.H).ToList();   // OrderBy is stable: same size keeps its place
            return list;
        }

        private static void AddLocal(string appId, ArtKind kind, Action<string, string, string, string> add)
        {
            string steam = (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string)?.Replace('/', '\\');
            if (steam == null) return;
            // the user's own pictures for the game in Steam (Library → Manage → Set custom artwork)
            string ud = Path.Combine(steam, "userdata");
            if (Directory.Exists(ud))
                foreach (var grid in Directory.EnumerateDirectories(ud).Select(d => Path.Combine(d, "config", "grid")).Where(Directory.Exists))
                {
                    string pattern = kind switch { ArtKind.Cover => appId + "p.*", ArtKind.Hero => appId + "_hero.*", _ => appId + "_logo.*" };
                    foreach (var f in Directory.EnumerateFiles(grid, pattern)) add("grid:" + f, "Your Steam artwork", f, null);
                }
            // the Steam client's library cache (every version it kept, sorted out by name and shape)
            string lc = Path.Combine(steam, "appcache", "librarycache");
            var files = new List<string>();
            foreach (var old in new[] { "_library_600x900.jpg", "_library_hero.jpg", "_logo.png" }) { var f = Path.Combine(lc, appId + old); if (File.Exists(f)) files.Add(f); }
            string dir = Path.Combine(lc, appId);
            if (Directory.Exists(dir)) files.AddRange(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories));
            foreach (var f in files)
            {
                string n = Path.GetFileName(f).ToLowerInvariant();
                if (n.Contains("blur") || !(n.EndsWith(".jpg") || n.EndsWith(".png") || n.EndsWith(".jpeg"))) continue;
                ArtKind? k = n.Contains("600x900") || n.Contains("library_capsule") ? ArtKind.Cover
                    : n.Contains("library_hero") ? ArtKind.Hero
                    : n.StartsWith("logo") || n.Contains("_logo") ? ArtKind.Logo
                    : null;
                if (k == null && n.Length > 30)                            // hashed names: by the picture's shape
                {
                    var (w, h) = ImageSize(f);
                    if (w > 0 && h > 0) k = h > w * 1.2 ? ArtKind.Cover : w >= h * 2.6 ? ArtKind.Hero : null;
                }
                if (k == kind) add("local:" + n + ":" + new FileInfo(f).Length, "Steam library", f, null);
            }
        }

        private static async Task AddStoreAsync(string appId, ArtKind kind, Action<string, string, string, string> add)
        {
            // the store's asset list (localized versions in the UI language, then English)
            string ui = System.Globalization.CultureInfo.CurrentUICulture.EnglishName.Split(' ')[0].ToLowerInvariant();
            foreach (var lang in new[] { ui, "english" }.Distinct())
            {
                try
                {
                    string q = "{\"ids\":[{\"appid\":" + appId + "}],\"context\":{\"language\":\"" + lang + "\",\"country_code\":\"US\"},\"data_request\":{\"include_assets\":true}}";
                    using var d = JsonDocument.Parse(await Http.GetStringAsync("https://api.steampowered.com/IStoreBrowseService/GetItems/v1?input_json=" + Uri.EscapeDataString(q)));
                    var item = d.RootElement.GetProperty("response").GetProperty("store_items")[0];
                    if (!item.TryGetProperty("assets", out var a) || !a.TryGetProperty("asset_url_format", out var fmt)) continue;
                    string Url(string name) => a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? Cdn + fmt.GetString().Replace("${FILENAME}", v.GetString()) : null;
                    string tag = lang == "english" ? "Steam store" : "Steam store (" + lang + ")";
                    switch (kind)
                    {
                        case ArtKind.Cover: add("store:" + Url("library_capsule_2x"), tag + ", large", Url("library_capsule_2x"), Url("library_capsule")); add("store:" + Url("library_capsule"), tag, Url("library_capsule"), null); break;
                        case ArtKind.Hero:
                            add("store:" + Url("library_hero"), tag, Url("library_hero_2x") ?? Url("library_hero"), Url("library_hero"));
                            add("store:" + Url("page_background"), tag + ", page background", Url("page_background"), null);
                            add("store:" + Url("raw_page_background"), tag + ", page background (raw)", Url("raw_page_background"), null);
                            add("store:" + Url("hero_capsule"), tag + ", capsule", Url("hero_capsule"), null);
                            break;
                    }
                }
                catch { }
            }
            switch (kind)
            {
                case ArtKind.Cover:
                    if (await ExistsAsync(Cdn + $"steam/apps/{appId}/library_600x900_2x.jpg"))   // guessed names: only the ones the store has
                        add("cdn:600x900_2x", "Steam store, large", Cdn + $"steam/apps/{appId}/library_600x900_2x.jpg", Cdn + $"steam/apps/{appId}/library_600x900.jpg");
                    break;
                case ArtKind.Logo:
                    if (await ExistsAsync(Cdn + $"steam/apps/{appId}/logo_2x.png")) add("cdn:logo_2x", "Steam store, large", Cdn + $"steam/apps/{appId}/logo_2x.png", Cdn + $"steam/apps/{appId}/logo.png");
                    if (await ExistsAsync(Cdn + $"steam/apps/{appId}/logo.png")) add("cdn:logo", "Steam store", Cdn + $"steam/apps/{appId}/logo.png", null);
                    break;
                case ArtKind.Hero:
                    // screenshots make good backgrounds too
                    try
                    {
                        using var d = JsonDocument.Parse(await Http.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={appId}&filters=screenshots,background"));
                        var data = d.RootElement.GetProperty(appId).GetProperty("data");
                        if (data.TryGetProperty("screenshots", out var ss))
                        {
                            int i = 0;
                            foreach (var s in ss.EnumerateArray().Take(16))
                                add("shot:" + s.GetProperty("id").GetInt32(), "Screenshot " + ++i, s.GetProperty("path_full").GetString(), s.GetProperty("path_thumbnail").GetString());
                        }
                    }
                    catch { }
                    break;
            }
        }

        private static async Task<bool> ExistsAsync(string url)
        {
            try { using var r = await Http.SendAsync(new HttpRequestMessage(HttpMethod.Head, url)); return r.IsSuccessStatusCode && (r.Content.Headers.ContentLength ?? 1000) > 200; }
            catch { return false; }
        }

        /// <summary>Steam store search by name (public, no key): the best matches as (app id, name).</summary>
        public static async Task<List<(string id, string name)>> SearchAsync(string term)
        {
            var list = new List<(string, string)>();
            if (string.IsNullOrWhiteSpace(term)) return list;
            try
            {
                using var d = JsonDocument.Parse(await Http.GetStringAsync("https://store.steampowered.com/api/storesearch/?l=english&cc=US&term=" + Uri.EscapeDataString(term.Trim())));
                foreach (var x in d.RootElement.GetProperty("items").EnumerateArray().Take(8))
                    list.Add((x.GetProperty("id").GetRawText().Trim('"'), x.GetProperty("name").GetString()));
            }
            catch { }
            return list;
        }

        /// <summary>Width and height from a JPEG or PNG header (0, 0 if unknown).</summary>
        public static (int w, int h) ImageSize(string file)
        {
            try
            {
                using var fs = File.OpenRead(file);
                var b = new byte[Math.Min(65536, (int)fs.Length)]; int n = fs.Read(b, 0, b.Length);
                return HeaderSize(b, n);
            }
            catch { return (0, 0); }
        }

        /// <summary>The size of a picture on the web from its first 64 KB (a range request; the header is at the start). (0, 0) if unknown.</summary>
        public static async Task<(int w, int h)> RemoteSizeAsync(string url)
        {
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 65535);
                using var r = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
                if (!r.IsSuccessStatusCode) return (0, 0);
                using var s = await r.Content.ReadAsStreamAsync();
                var b = new byte[65536]; int n = 0, k;
                while (n < b.Length && (k = await s.ReadAsync(b.AsMemory(n))) > 0) n += k;
                return HeaderSize(b, n);
            }
            catch { return (0, 0); }
        }

        private static (int w, int h) HeaderSize(byte[] b, int n)
        {
            try
            {
                if (n > 24 && b[0] == 0x89 && b[1] == 'P') return ((b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19], (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23]);
                if (n > 4 && b[0] == 0xFF && b[1] == 0xD8)
                    for (int i = 2; i + 9 < n;)
                    {
                        if (b[i] != 0xFF) { i++; continue; }
                        int m = b[i + 1], len = (b[i + 2] << 8) | b[i + 3];
                        if (m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC) return ((b[i + 7] << 8) | b[i + 8], (b[i + 5] << 8) | b[i + 6]);
                        i += 2 + len;
                    }
            }
            catch { }
            return (0, 0);
        }
    }
}
