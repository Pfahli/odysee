using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace OdySee.HubApp
{
    /// <summary>
    /// Subtitle download from OpenSubtitles.com (REST API v1) with the user's own API key (Settings). Search by the file's
    /// OpenSubtitles hash (exact release match) and name, best match in the preferred languages, saved next to the video.
    /// </summary>
    internal static class OpenSubtitles
    {
        private const string Api = "https://api.opensubtitles.com/api/v1/";
        public const string KeyUrl = "https://www.opensubtitles.com/consumers";

        private static HttpClient Client(string key)
        {
            var h = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            h.DefaultRequestHeaders.Add("Api-Key", key);
            h.DefaultRequestHeaders.UserAgent.ParseAdd("OdySee v0.4");
            h.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            return h;
        }

        /// <summary>OpenSubtitles hash: file size + sum of the first and last 64 KB as 64-bit little-endian words.</summary>
        public static string Hash(string file)
        {
            using var fs = File.OpenRead(file);
            long size = fs.Length; ulong h = (ulong)size;
            var buf = new byte[65536];
            void Sum(long pos) { fs.Position = pos; int n = fs.Read(buf, 0, buf.Length); for (int i = 0; i + 8 <= n; i += 8) h += BitConverter.ToUInt64(buf, i); }
            Sum(0); Sum(Math.Max(0, size - 65536));
            return h.ToString("x16");
        }

        /// <summary>Finds and downloads the best subtitle. Returns the saved file and a short description.</summary>
        public static async Task<(string file, string info)> DownloadAsync(string key, string video, string title, IList<string> languages)
        {
            if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("enter your OpenSubtitles API key in Settings first");
            bool local = File.Exists(video);
            string query = (title ?? (local ? Path.GetFileNameWithoutExtension(video) : "")).Replace('.', ' ').Replace('_', ' ').Trim();
            var langs = string.Join(",", languages.Select(l => l.ToLowerInvariant()).Distinct());
            // parameters in alphabetical order, lower case (the API redirects otherwise)
            var qs = new List<string> { "languages=" + Uri.EscapeDataString(langs) };
            if (local) qs.Add("moviehash=" + Hash(video));
            qs.Add("query=" + Uri.EscapeDataString(query.ToLowerInvariant()));
            using var http = Client(key.Trim());
            using var doc = JsonDocument.Parse(await Get(http, Api + "subtitles?" + string.Join("&", qs)));
            var best = doc.RootElement.GetProperty("data").EnumerateArray()
                .Select(d => d.GetProperty("attributes"))
                .Where(a => a.TryGetProperty("files", out var f) && f.GetArrayLength() > 0)
                .Select(a => new
                {
                    Lang = a.TryGetProperty("language", out var l) ? l.GetString() ?? "" : "",
                    Hash = a.TryGetProperty("moviehash_match", out var m) && m.ValueKind == JsonValueKind.True,
                    Downloads = a.TryGetProperty("download_count", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt64() : 0,
                    FileId = a.GetProperty("files")[0].GetProperty("file_id").GetInt64(),
                    Name = a.TryGetProperty("release", out var r) ? r.GetString() : "",
                })
                .OrderBy(x => { int i = languages.Select(z => z.ToLowerInvariant()).ToList().IndexOf(x.Lang.ToLowerInvariant()); return i < 0 ? 99 : i; })
                .ThenByDescending(x => x.Hash).ThenByDescending(x => x.Downloads)
                .FirstOrDefault();
            if (best == null) throw new InvalidOperationException("no subtitles found for \"" + query + "\" in " + langs);

            var body = new StringContent("{\"file_id\":" + best.FileId + "}", Encoding.UTF8, "application/json");
            var resp = await http.PostAsync(Api + "download", body);
            var json = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(Message(json, resp));
            using var dl = JsonDocument.Parse(json);
            var link = dl.RootElement.GetProperty("link").GetString();
            var text = await new HttpClient().GetByteArrayAsync(link);

            string dir = local ? Path.GetDirectoryName(video) : null, name = local ? Path.GetFileNameWithoutExtension(video) : Safe(query);
            string target = Path.Combine(dir ?? "", name + "." + best.Lang + ".srt");
            try { if (dir == null) throw new IOException(); File.WriteAllBytes(target, text); }
            catch
            {
                var alt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "subtitles");
                Directory.CreateDirectory(alt); target = Path.Combine(alt, name + "." + best.Lang + ".srt"); File.WriteAllBytes(target, text);
            }
            string remaining = dl.RootElement.TryGetProperty("remaining", out var rem) ? " · " + rem + " downloads left today" : "";
            return (target, best.Lang + (best.Hash ? " · exact match" : "") + (string.IsNullOrEmpty(best.Name) ? "" : " · " + best.Name) + remaining);
        }

        private static async Task<string> Get(HttpClient http, string url)
        {
            var resp = await http.GetAsync(url);
            var s = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(Message(s, resp));
            return s;
        }

        private static string Message(string json, HttpResponseMessage resp)
        {
            try { using var d = JsonDocument.Parse(json); if (d.RootElement.TryGetProperty("message", out var m)) return m.GetString(); } catch { }
            return "OpenSubtitles: " + (int)resp.StatusCode + " " + resp.ReasonPhrase;
        }

        private static string Safe(string s) { foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_'); return s.Length > 80 ? s[..80] : s; }
    }
}
