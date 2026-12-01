using System.Diagnostics;
using System.IO;
using System.Net.Http;

namespace OdySee.HubApp
{
    /// <summary>
    /// Web video links for the 3D player (YouTube, Vimeo and any other page yt-dlp can read). yt-dlp (github.com/yt-dlp/yt-dlp, Unlicense) turns the page link into a direct
    /// stream URL (HLS or progressive MP4 with sound), which the Media Engine plays like a file. yt-dlp is downloaded on request
    /// into %LOCALAPPDATA%\OdySee\tools\yt-dlp, never bundled.
    /// </summary>
    internal static class WebVideo
    {
        private static readonly string[] Hosts = { "youtube.com", "youtu.be", "youtube-nocookie.com", "vimeo.com" };
        public const string DownloadUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
        public const string ProjectUrl = "https://github.com/yt-dlp/yt-dlp";
        public static string ToolDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "tools", "yt-dlp");
        public static string Exe => Path.Combine(ToolDir, "yt-dlp.exe");
        public static bool IsInstalled => File.Exists(Exe);
        /// <summary>Opt-in: the browser whose YouTube sign-in yt-dlp reads when YouTube asks for a bot check.</summary>
        public static string CookiesBrowser;
        private static IEnumerable<string> CookieArgs() => string.IsNullOrWhiteSpace(CookiesBrowser) ? Array.Empty<string>() : new[] { "--cookies-from-browser", CookiesBrowser };

        /// <summary>Start time of a link (?t=2762s, t=1h2m3s, t=90, #t=…) in seconds, or 0.</summary>
        public static double StartSeconds(string link)
        {
            var m = System.Text.RegularExpressions.Regex.Match(link ?? "", @"[?&#]t=((?:\d+h)?(?:\d+m)?(?:\d+s?)?)");
            if (!m.Success || m.Groups[1].Value.Length == 0) return 0;
            var v = m.Groups[1].Value; double t = 0;
            foreach (System.Text.RegularExpressions.Match g in System.Text.RegularExpressions.Regex.Matches(v, @"(\d+)([hms]?)"))
                t += double.Parse(g.Groups[1].Value) * (g.Groups[2].Value == "h" ? 3600 : g.Groups[2].Value == "m" ? 60 : 1);
            return t;
        }

        /// <summary>yt-dlp's message in plain words (bot check → how to allow the browser sign-in).</summary>
        public static string Explain(string err)
        {
            if (err.Contains("not a bot") || err.Contains("Sign in to confirm") || err.Contains("only works when logged-in") || err.Contains("logged-in"))
                return string.IsNullOrWhiteSpace(CookiesBrowser)
                    ? "The site asks for a sign-in for this video. Under Settings → Online services, choose the browser in which you are signed in on that site; OdySee then uses that sign-in."
                    : "The site still asks for a sign-in. Make sure you are signed in in " + CookiesBrowser + " (and close it if it is Chrome or Edge, which lock their cookies).";
            if (err.Contains("could not copy") && err.Contains("cookie")) return "The browser's cookie file is locked: close " + CookiesBrowser + " and try again.";
            return err;
        }

        /// <summary>
        /// True for a web video link: any http(s) page address. yt-dlp decides whether it can play it (it supports many video
        /// sites, and plain media addresses through its generic extractor); YouTube and Vimeo get extra handling below.
        /// </summary>
        public static bool IsLink(string s)
        {
            if (!Uri.TryCreate(s?.Trim(), UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return false;
            return !string.IsNullOrEmpty(u.Host);
        }

        private static readonly string[] Broadcasters =
        {
            "ardmediathek.de", "ard.de", "daserste.de", "tagesschau.de", "zdf.de", "arte.tv", "3sat.de", "br.de", "ndr.de", "wdr.de", "mdr.de", "swr.de",
            "hr.de", "rbb-online.de", "sr.de", "radiobremen.de", "kika.de", "phoenix.de", "funk.net", "dw.com", "srf.ch", "play.srf.ch", "orf.at", "tvthek.orf.at",
        };

        /// <summary>A public broadcaster's media library (ARD, ZDF, arte, 3sat, SRF, ORF …): its videos are films or shows, not web clips.</summary>
        public static bool IsBroadcaster(string link)
        {
            if (!IsLink(link) || !Uri.TryCreate(link.Trim(), UriKind.Absolute, out var u)) return false;
            string h = u.Host.ToLowerInvariant();
            return Broadcasters.Any(b => h == b || h.EndsWith("." + b));
        }

        /// <summary>YouTube or Vimeo (the sites with special handling: sign-in hints, Vimeo's embed fallback).</summary>
        public static bool IsKnownHost(string link) =>
            Uri.TryCreate(link, UriKind.Absolute, out var u) && Hosts.Any(x => u.Host.ToLowerInvariant() == x || u.Host.ToLowerInvariant().EndsWith("." + x));

        /// <summary>Finds a link in dropped or pasted text (first http(s) word).</summary>
        public static string FindLink(string text)
        {
            foreach (var w in (text ?? "").Split(new[] { ' ', '\n', '\r', '\t', '"', '<', '>' }, StringSplitOptions.RemoveEmptyEntries))
                if (IsLink(w)) return w.Trim();
            return null;
        }

        public static string HostName(string link)
        {
            if (!Uri.TryCreate(link, UriKind.Absolute, out var u)) return "the web";
            var h = u.Host.ToLowerInvariant();
            if (h.Contains("vimeo")) return "Vimeo";
            if (h.Contains("youtu")) return "YouTube";
            return h.StartsWith("www.") ? h[4..] : h;
        }

        public static async Task DownloadAsync(IProgress<double> progress)
        {
            Directory.CreateDirectory(ToolDir);
            var part = Exe + ".part";
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("OdySee");
                using var resp = await http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead);
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? 0, done = 0;
                await using (var src = await resp.Content.ReadAsStreamAsync())
                await using (var dst = File.Create(part))
                {
                    var buf = new byte[1 << 16]; int n;
                    while ((n = await src.ReadAsync(buf)) > 0) { await dst.WriteAsync(buf.AsMemory(0, n)); done += n; if (total > 0) progress?.Report((double)done / total); }
                }
            }
            if (new FileInfo(part).Length < 1_000_000) { File.Delete(part); throw new IOException("the download is too small to be yt-dlp"); }
            File.Move(part, Exe, true);
        }

        /// <summary>Subtitles of a web video (uploaded ones, else automatic captions) as WebVTT, best of the preferred languages; null if none.</summary>
        public static async Task<string> DownloadSubtitlesAsync(string link, IList<string> languages)
        {
            var dir = Path.Combine(Path.GetTempPath(), "OdySee", "subs", Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            var psi = new ProcessStartInfo(Exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var a in CookieArgs()) psi.ArgumentList.Add(a);
            foreach (var a in new[] { "--no-playlist", "--no-warnings", "--skip-download", "--write-subs", "--write-auto-subs",
                "--sub-langs", string.Join(",", languages.Select(l => l + ".*")), "--sub-format", "vtt/best", "-o", Path.Combine(dir, "sub.%(ext)s"), link })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            _ = p.StandardOutput.ReadToEndAsync(); _ = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try { await p.WaitForExitAsync(cts.Token); } catch (OperationCanceledException) { try { p.Kill(); } catch { } return null; }
            var files = Directory.GetFiles(dir).Where(f => f.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".srt", StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var l in languages)
            {
                var f = files.FirstOrDefault(x => Path.GetFileName(x).StartsWith("sub." + l, StringComparison.OrdinalIgnoreCase) && !x.Contains("-orig")) ?? files.FirstOrDefault(x => Path.GetFileName(x).StartsWith("sub." + l, StringComparison.OrdinalIgnoreCase));
                if (f != null) return f;
            }
            return files.FirstOrDefault();
        }

        /// <summary>Direct stream URL and title: HLS up to 2160p (video and sound in one stream), else a progressive MP4.</summary>
        public static async Task<(string url, string title)> ResolveAsync(string link, CancellationToken ct = default)
        {
            try { return await ResolveWith(link, Array.Empty<string>(), ct); }
            catch (InvalidOperationException first) when (HostName(link) == "Vimeo")
            {
                // vimeo.com/<id>/<hash> wants a login for its web client; the embed player address (player.vimeo.com/video/<id>?h=<hash>) does not
                var m = System.Text.RegularExpressions.Regex.Match(link, @"vimeo\.com/(?:video/)?(\d+)(?:/([0-9a-f]+))?");
                if (!m.Success || link.Contains("player.vimeo.com")) throw;
                var player = "https://player.vimeo.com/video/" + m.Groups[1].Value + (m.Groups[2].Success ? "?h=" + m.Groups[2].Value : "");
                try { return await ResolveWith(player, Array.Empty<string>(), ct); } catch (InvalidOperationException) { throw first; }
            }
        }

        private static async Task<(string url, string title)> ResolveWith(string link, string[] extra, CancellationToken ct)
        {
            var psi = new ProcessStartInfo(Exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var a in CookieArgs()) psi.ArgumentList.Add(a);
            foreach (var a in extra) psi.ArgumentList.Add(a);
            // YouTube / Vimeo: HLS first (their progressive files stop at 360p). Other sites: a progressive MP4 first; many serve
            // HLS in MPEG-TS segments, which the Media Engine does not open, and their MP4s need the site's headers (relay below).
            string formats = (IsKnownHost(link) ? "" : "best[height<=2160][protocol^=http][protocol!*=dash][ext=mp4]/")
                + "best[height<=2160][vcodec!=none][acodec!=none][protocol^=m3u8]/best[height<=2160][vcodec!=none][acodec!=none][protocol^=http]/bv*[protocol^=m3u8][height<=2160]/best";
            foreach (var a in new[] { "--no-playlist", "--no-warnings", "-f", formats,
                "--print", "%(title)s", "--print", "acodec=%(acodec)s", "--print", "%(url)s", "--print", "manifest=%(manifest_url)s",
                "--print", "headers=%(http_headers)j", "--print", "protocol=%(protocol)s", link })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            var outTask = p.StandardOutput.ReadToEndAsync(ct);
            var errTask = p.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(60));
            try { await p.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { try { p.Kill(); } catch { } throw new TimeoutException("yt-dlp did not answer within 60 s"); }
            var lines = (await outTask).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            string url = lines.LastOrDefault(l => l.StartsWith("http", StringComparison.OrdinalIgnoreCase));
            // a video-only HLS variant (Vimeo): play the master playlist, which carries the sound as its audio group
            string manifest = lines.FirstOrDefault(l => l.StartsWith("manifest=http", StringComparison.OrdinalIgnoreCase))?.Substring(9);
            if (lines.Contains("acodec=none") && manifest != null) url = manifest;
            if (p.ExitCode != 0 || url == null)
            {
                var err = (await errTask).Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "no stream found";
                throw new InvalidOperationException(Explain(err.Replace("ERROR: ", "")));
            }
            string title = lines.FirstOrDefault(l => !l.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !l.StartsWith("acodec=") && !l.StartsWith("manifest=")
                && !l.StartsWith("headers=") && !l.StartsWith("protocol=")) ?? link;
            // a progressive file from a site that wants its own headers: play it through the local relay that adds them
            string protocol = lines.FirstOrDefault(l => l.StartsWith("protocol="))?.Substring(9) ?? "";
            if (!IsKnownHost(link) && protocol.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                var headers = new Dictionary<string, string>();
                try
                {
                    var json = lines.FirstOrDefault(l => l.StartsWith("headers="))?.Substring(8);
                    if (!string.IsNullOrEmpty(json))
                        foreach (var kv in System.Text.Json.JsonDocument.Parse(json).RootElement.EnumerateObject())
                            if (kv.Value.ValueKind == System.Text.Json.JsonValueKind.String) headers[kv.Name] = kv.Value.GetString();
                }
                catch { }
                url = StreamRelay.Register(url, headers);
            }
            return (url, title);
        }
    }
}
