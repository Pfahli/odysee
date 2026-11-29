using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using OdySee.Games.Library;

namespace OdySee.Games.Pipelines
{
    /// <summary>
    /// wiz3D (Stereopticon, LGPL-2.1, github.com/Stereopticon-Org/wiz3D): a universal stereo wrapper (DirectX 7-11, OpenGL
    /// quad-buffer, AMD HD3D, 3D Vision, Vulkan) that renders both eyes itself and weaves for SR displays (OutputMode SRWeave,
    /// Samsung Odyssey 3D supported). OdySee's first choice for games it lists as working, before geo-11.
    /// Downloaded on request into %LOCALAPPDATA%\OdySee\tools\wiz3d: build\wiz3D\ (the newest nightly), games.json (the
    /// compatibility list from stereopticon.org: status, install folder, notes per game), version.txt. Not shipped with OdySee.
    /// </summary>
    public static class Wiz3d
    {
        public const string Repo = "Stereopticon-Org/wiz3D";
        public const string GamesUrl = "https://stereopticon.org/data/games.json";
        public static string ToolsRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "tools", "wiz3d");
        public static string BuildDir => Path.Combine(ToolsRoot, "build", "wiz3D");
        public static string GamesFile => Path.Combine(ToolsRoot, "games.json");
        public static bool IsDownloaded => Directory.Exists(Path.Combine(BuildDir, "Stereo-Injector"));
        /// <summary>The downloaded build (its asset name), or null.</summary>
        public static string Version { get { try { var f = Path.Combine(ToolsRoot, "version.txt"); return File.Exists(f) ? File.ReadAllText(f).Trim() : null; } catch { return null; } } }

        /// <summary>One game of the compatibility list.</summary>
        public sealed class Entry
        {
            public string Name, Api, Source, Status, Notes, Slug, Profile;
            public List<string> Install = new();
            /// <summary>"working" / "mostly" / "partial" / "untested" / "broken"; "profile" = only an exe profile matched.</summary>
            public bool Recommended => Status is "working" or "mostly";
        }

        private static List<Entry> s_games;
        private static HashSet<string> s_excluded;
        private static Dictionary<string, string> s_profiles;   // exe name -> profile name (BaseProfile.xml)
        private static readonly object s_lock = new();
        public static void Reset() { lock (s_lock) { s_games = null; s_excluded = null; s_profiles = null; } }

        private static string Norm(string s) => s == null ? "" : Regex.Replace(s.ToLowerInvariant().Replace("&", "and"), @"[^a-z0-9]", "");

        private static void Load()
        {
            if (s_games != null) return;
            var games = new List<Entry>(); var excluded = new HashSet<string>(); var profiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(GamesFile))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(GamesFile));
                    if (doc.RootElement.TryGetProperty("games", out var arr))
                        foreach (var x in arr.EnumerateArray())
                        {
                            var e = new Entry
                            {
                                Name = Str(x, "name"), Api = Str(x, "api"), Source = Str(x, "source"), Status = Str(x, "status"),
                                Notes = Str(x, "notes"), Slug = Str(x, "slug"),
                            };
                            if (x.TryGetProperty("install", out var ins) && ins.ValueKind == JsonValueKind.Array)
                                foreach (var i in ins.EnumerateArray()) if (i.GetString() is string p) e.Install.Add(p);
                            games.Add(e);
                        }
                    if (doc.RootElement.TryGetProperty("excluded", out var ex))
                        foreach (var x in ex.EnumerateArray()) excluded.Add(Norm(Str(x, "name")));
                }
            }
            catch { }
            // exe names per profile from every BaseProfile.xml of the build (one per install folder; the same list)
            try
            {
                if (IsDownloaded)
                    foreach (var f in Directory.EnumerateFiles(BuildDir, "BaseProfile.xml", SearchOption.AllDirectories))
                    {
                        string name = null;
                        foreach (var line in File.ReadLines(f))
                        {
                            var m = Regex.Match(line, @"<Profile\s+Name=""([^""]+)""");
                            if (m.Success) { name = m.Groups[1].Value; continue; }
                            var fm = Regex.Match(line, @"<File\s+Name=""([^""]+)""");
                            if (fm.Success && name != null) profiles.TryAdd(fm.Groups[1].Value, name);
                        }
                    }
            }
            catch { }
            s_games = games; s_excluded = excluded; s_profiles = profiles;
        }

        private static string Str(JsonElement x, string k) => x.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        /// <summary>
        /// wiz3D's entry for a game: by its title in the compatibility list (punctuation, case and "™" ignored; "Grand Theft Auto
        /// V Legacy" = "Grand Theft Auto V (Legacy)"), else a profile for its exe. Null when wiz3D does not know it or excludes it.
        /// </summary>
        public static Entry Find(InstalledGame g, string exe)
        {
            lock (s_lock)
            {
                Load();
                string t = Norm(g?.Title);
                if (t.Length > 0 && s_excluded.Contains(t)) return null;
                var hit = t.Length > 0 ? s_games.FirstOrDefault(e => Norm(e.Name) == t) : null;
                string exeName = exe != null ? Path.GetFileName(exe) : null;
                // a profile by exe name only for distinctive names: Game.exe, Launcher.exe … would hit unrelated games
                bool generic = exeName != null && Regex.IsMatch(exeName, @"^(game|launcher|start|play|main|app|client|run)(x64|64|_x64)?.exe$", RegexOptions.IgnoreCase);
                string profile = exeName != null && !generic && s_profiles.TryGetValue(exeName, out var p) ? p : null;
                if (hit != null) { hit.Profile ??= profile; return hit; }
                if (profile == null) return null;
                return new Entry { Name = g?.Title, Status = "profile", Profile = profile, Notes = "wiz3D has a profile for " + exeName };
            }
        }

        /// <summary>
        /// The build folder to copy next to the game for <paramref name="e"/> (matching the exe's 32/64-bit), or null. The list
        /// writes some folders short ("64-bit" for Vulkan games, "DX9/32-bit"); a profile-only match goes by the detected API.
        /// </summary>
        public static string InstallDir(Entry e, string exe, string detectedApi = null)
        {
            if (!IsDownloaded) return null;
            int bits = exe != null ? Geo11Setup.ExeBits(exe) : 64;
            string arch = bits == 32 ? "32-bit" : "64-bit";
            var tries = new List<string>();
            foreach (var p in e.Install.OrderBy(p => p.EndsWith(arch) ? 0 : 1))
            {
                tries.Add(p); tries.Add("Stereo-Injector/" + p);
                if (p == "64-bit" || p == "32-bit")
                    tries.Add((e.Api ?? "").Contains("Vulkan", StringComparison.OrdinalIgnoreCase) ? "Stereo-Injector/Vulkan/64-bit" : "Stereo-Injector/DX10-11/" + p);
            }
            string api = (e.Api ?? detectedApi ?? "").ToUpperInvariant();
            if (api.Contains("VULKAN")) tries.Add("Stereo-Injector/Vulkan/64-bit");
            else if (api.Contains("DX9") || api.Contains("DIRECTX 9")) tries.Add("Stereo-Injector/DX9/" + arch);
            else if (api.Contains("DX10") || api.Contains("DX11") || api.Contains("DIRECTX 11") || api.Contains("D3D 11") || api.Contains("D3D11")) tries.Add("Stereo-Injector/DX10-11/" + arch);
            foreach (var t in tries)
            {
                string d = Path.Combine(BuildDir, t.Replace('/', Path.DirectorySeparatorChar));
                if (Directory.Exists(d) && Directory.EnumerateFiles(d, "*.dll").Any())
                    return UsesGtaFix(exe) && d.EndsWith(Path.Combine("DX10-11", "64-bit"), StringComparison.OrdinalIgnoreCase) ? GtaFixDir : d;
            }
            return null;
        }

        // ------------------------------------------------------------------ GTA V fix
        // GTA V's Social Club overlay creates its own Direct3D 11 device; the stock build wraps it too and the game crashes. OdySee's
        // build of wiz3D (tools/wiz3d-patches: overlay modules stay unwrapped, socialclub.dll listed for GTA5.exe in BaseProfile.xml)
        // lives in its own folder and is used for GTA V only, so the normal wiz3D keeps updating. Gone once the fix is upstream.
        public const string GtaFixAsset = "wiz3D-gtafix-578b571-DX10-11-x64.zip";
        public const string GtaFixUrl = "https://github.com/Pfahli/odysee/releases/download/v0.5.2/" + GtaFixAsset;
        public static string GtaFixRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "tools", "wiz3d-gtafix");
        public static string GtaFixDir => Path.Combine(GtaFixRoot, "DX10-11", "64-bit");
        public static bool GtaFixInstalled => File.Exists(Path.Combine(GtaFixDir, "S3DWrapperD3D10.dll")) && File.Exists(Path.Combine(GtaFixDir, "BaseProfile.xml"));
        /// <summary>GTA V (Legacy, DirectX 11) with the fix installed: wiz3D comes from the fix's folder.</summary>
        public static bool UsesGtaFix(string exe) => GtaFixInstalled && string.Equals(Path.GetFileName(exe ?? ""), "GTA5.exe", StringComparison.OrdinalIgnoreCase);

        /// <summary>Downloads OdySee's GTA V build of wiz3D (DirectX 10/11, 64-bit) into its own folder.</summary>
        public static async Task DownloadGtaFixAsync(IProgress<double> progress = null, CancellationToken ct = default)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(GtaFixRoot));
            string zip = GtaFixRoot + ".zip.part", tmp = GtaFixRoot + ".tmp";
            using (var http = Http())
            {
                using var resp = await http.GetAsync(GtaFixUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? 10_000_000, done = 0;
                using var src = await resp.Content.ReadAsStreamAsync(ct);
                using var dst = File.Create(zip);
                var buf = new byte[1 << 16]; int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0) { await dst.WriteAsync(buf.AsMemory(0, n), ct); done += n; progress?.Report(0.95 * done / total); }
            }
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            ZipFile.ExtractToDirectory(zip, tmp);
            File.Delete(zip);
            if (!File.Exists(Path.Combine(tmp, "DX10-11", "64-bit", "S3DWrapperD3D10.dll"))) { Directory.Delete(tmp, true); throw new InvalidDataException("the GTA V fix download has an unexpected layout"); }
            if (Directory.Exists(GtaFixRoot)) Directory.Delete(GtaFixRoot, true);
            Directory.Move(tmp, GtaFixRoot);
            progress?.Report(1);
        }

        /// <summary>wiz3D_Config.xml for a session: SR weaving for the Odyssey, stereo on, no statistics.</summary>
        public static string Config(string xml)
        {
            string Set(string s, string key, string value)
            {
                var rx = new Regex("(<" + key + @"\s+Value="")[^""]*("")");
                return rx.IsMatch(s) ? rx.Replace(s, "${1}" + value + "${2}") : s;
            }
            xml = Set(xml, "OutputMode", "SRWeave");
            xml = Set(xml, "EnableStereo", "1");
            xml = Set(xml, "SendStatistics", "0");
            xml = Set(xml, "ParticipateInStatistics", "0");
            xml = Set(xml, "ShowUpdates", "0");
            return xml;
        }

        // ------------------------------------------------------------------ download
        private static HttpClient Http()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("OdySee-Hub");
            return http;
        }

        /// <summary>The newest nightly build: (asset name, download url), or null.</summary>
        public static async Task<(string name, string url)?> LatestAsync(CancellationToken ct = default)
        {
            using var http = Http();
            var json = await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/tags/nightly-latest", ct);
            using var doc = JsonDocument.Parse(json);
            (string, string, DateTime)? best = null;
            foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
            {
                string n = a.GetProperty("name").GetString(), u = a.GetProperty("browser_download_url").GetString();
                var t = a.GetProperty("created_at").GetDateTime();
                if (n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && (best == null || t > best.Value.Item3)) best = (n, u, t);
            }
            return best == null ? null : (best.Value.Item1, best.Value.Item2);
        }

        /// <summary>True when a newer nightly than the downloaded one exists.</summary>
        public static async Task<bool> UpdateAvailableAsync(CancellationToken ct = default)
        {
            var l = await LatestAsync(ct);
            return l != null && l.Value.name != Version;
        }

        /// <summary>Downloads the newest nightly and the compatibility list (on the player's request).</summary>
        public static async Task DownloadAsync(IProgress<double> progress = null, CancellationToken ct = default)
        {
            var latest = await LatestAsync(ct) ?? throw new InvalidOperationException("no wiz3D build found on GitHub");
            Directory.CreateDirectory(ToolsRoot);
            string zip = Path.Combine(ToolsRoot, "download.zip.part");
            using (var http = Http())
            {
                using var resp = await http.GetAsync(latest.url, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? 45_000_000, done = 0;
                using var src = await resp.Content.ReadAsStreamAsync(ct);
                using var dst = File.Create(zip);
                var buf = new byte[1 << 16]; int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0) { await dst.WriteAsync(buf.AsMemory(0, n), ct); done += n; progress?.Report(0.95 * done / total); }
            }
            string tmp = Path.Combine(ToolsRoot, "build.tmp");
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            ZipFile.ExtractToDirectory(zip, tmp);
            if (!Directory.Exists(Path.Combine(tmp, "wiz3D", "Stereo-Injector"))) { Directory.Delete(tmp, true); File.Delete(zip); throw new InvalidDataException("the wiz3D download has an unexpected layout"); }
            string build = Path.Combine(ToolsRoot, "build");
            if (Directory.Exists(build)) Directory.Delete(build, true);
            Directory.Move(tmp, build);
            File.Delete(zip);
            File.WriteAllText(Path.Combine(ToolsRoot, "version.txt"), latest.name);
            await DownloadGamesAsync(ct);
            progress?.Report(1);
            Reset();
        }

        /// <summary>The compatibility list from stereopticon.org (also refreshed on its own, it changes more often than builds).</summary>
        public static async Task DownloadGamesAsync(CancellationToken ct = default)
        {
            using var http = Http();
            var json = await http.GetStringAsync(GamesUrl, ct);
            using (JsonDocument.Parse(json)) { }   // only a valid list replaces the old one
            Directory.CreateDirectory(ToolsRoot);
            File.WriteAllText(GamesFile, json);
            Reset();
        }
    }
}
