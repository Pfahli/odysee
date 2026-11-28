using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace OdySee.HubApp
{
    /// <summary>
    /// Update check against the project's GitHub releases and a one-click updater: downloads the release ZIP, checks GitHub's
    /// SHA-256 for it, then a small script waits for OdySee to close, copies the new files over the installation and starts
    /// it again. Settings live in %APPDATA% / %LOCALAPPDATA% and are not touched. Only the release list is requested; nothing
    /// about the user is sent.
    /// </summary>
    internal static class Updater
    {
        public const string Repo = "Pfahli/odysee";
        public const string ReleasesPage = "https://github.com/" + Repo + "/releases";
        private const string Api = "https://api.github.com/repos/" + Repo + "/releases?per_page=15";

        public sealed class Release
        {
            public Version Version;
            public string Tag, Name, Notes, ZipUrl, ZipName, Sha256, PageUrl;
            public long Size;
            public bool Prerelease;
        }

        public static Version Current
        {
            get
            {
                var v = Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0);
                return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            }
        }

        /// <summary>The installation folder (where OdySeeHub.exe runs from).</summary>
        public static string InstallDir => AppContext.BaseDirectory.TrimEnd('\\', '/');

        /// <summary>A developer build (inside the source tree): updates come from git, not from releases.</summary>
        public static bool IsDevBuild
        {
            get
            {
                for (var d = new DirectoryInfo(InstallDir); d != null; d = d.Parent)
                    if (File.Exists(Path.Combine(d.FullName, "OdySee.Hub.csproj")) || Directory.Exists(Path.Combine(d.FullName, ".git"))) return true;
                return false;
            }
        }

        private static HttpClient Http()
        {
            var h = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("OdySee-Updater/" + Current);
            h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return h;
        }

        private static Version ParseTag(string tag)
        {
            var t = (tag ?? "").TrimStart('v', 'V');
            int cut = t.IndexOfAny(new[] { '-', '+', ' ' }); if (cut > 0) t = t[..cut];
            return Version.TryParse(t, out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;
        }

        /// <summary>The newest release with a Windows ZIP that is newer than this build, or null.</summary>
        public static async Task<Release> CheckAsync(CancellationToken ct = default)
        {
            using var h = Http();
            using var doc = JsonDocument.Parse(await h.GetStringAsync(Api, ct));
            Release best = null;
            foreach (var r in doc.RootElement.EnumerateArray())
            {
                if (r.TryGetProperty("draft", out var dr) && dr.GetBoolean()) continue;
                var v = ParseTag(r.GetProperty("tag_name").GetString());
                if (v == null || (best != null && v <= best.Version)) continue;
                foreach (var a in r.GetProperty("assets").EnumerateArray())
                {
                    string name = a.GetProperty("name").GetString() ?? "";
                    if (!name.EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase)) continue;
                    string digest = a.TryGetProperty("digest", out var dg) && dg.ValueKind == JsonValueKind.String ? dg.GetString() : null;
                    best = new Release
                    {
                        Version = v, Tag = r.GetProperty("tag_name").GetString(),
                        Name = r.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null,
                        Notes = r.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() : "",
                        PageUrl = r.GetProperty("html_url").GetString(),
                        Prerelease = r.TryGetProperty("prerelease", out var pr) && pr.GetBoolean(),
                        ZipUrl = a.GetProperty("browser_download_url").GetString(), ZipName = name,
                        Size = a.GetProperty("size").GetInt64(),
                        Sha256 = digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..].ToLowerInvariant() : null,
                    };
                    break;
                }
            }
            return best != null && best.Version > Current ? best : null;
        }

        /// <summary>True if this process can write into the installation folder (else the user updates by hand).</summary>
        public static bool CanWriteInstallDir()
        {
            try { var f = Path.Combine(InstallDir, ".odysee-write-test"); File.WriteAllText(f, "x"); File.Delete(f); return true; }
            catch { return false; }
        }

        /// <summary>
        /// Downloads and checks the release, unpacks it next to the temp folder and starts the copy script. The caller then
        /// closes OdySee; the script waits for that, copies the files and starts the new version.
        /// </summary>
        public static async Task PrepareAndLaunchAsync(Release r, IProgress<double> progress, CancellationToken ct = default)
        {
            string work = Path.Combine(Path.GetTempPath(), "OdySee-update", r.Tag);
            if (Directory.Exists(work)) Directory.Delete(work, true);
            Directory.CreateDirectory(work);
            string zip = Path.Combine(work, r.ZipName);

            using (var h = Http())
            using (var resp = await h.GetAsync(r.ZipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? r.Size, done = 0;
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = File.Create(zip);
                var buf = new byte[1 << 16]; int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0) { await dst.WriteAsync(buf.AsMemory(0, n), ct); done += n; if (total > 0) progress?.Report((double)done / total); }
            }

            if (r.Sha256 != null)
            {
                string actual;
                await using (var fs = File.OpenRead(zip)) actual = System.Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
                if (actual != r.Sha256) throw new InvalidDataException("the downloaded file does not match GitHub's checksum (download damaged?): nothing was changed");
            }

            string unpack = Path.Combine(work, "files");
            ZipFile.ExtractToDirectory(zip, unpack);
            // the release ZIP holds an OdySee\ folder; use its content
            string source = File.Exists(Path.Combine(unpack, "OdySeeHub.exe")) ? unpack
                : Directory.EnumerateDirectories(unpack).FirstOrDefault(d => File.Exists(Path.Combine(d, "OdySeeHub.exe")));
            if (source == null) throw new InvalidDataException("the release does not contain OdySeeHub.exe: nothing was changed");

            string script = Path.Combine(work, "update.ps1");
            File.WriteAllText(script, string.Join("\r\n", new[]
            {
                "# OdySee update: wait for OdySee to close, copy the new version over the installation, start it again",
                "$ErrorActionPreference = 'Continue'",
                $"try {{ Wait-Process -Id {Environment.ProcessId} -Timeout 60 -ErrorAction SilentlyContinue }} catch {{ }}",
                "Start-Sleep -Milliseconds 500",
                $"robocopy '{Esc(source)}' '{Esc(InstallDir)}' /E /R:5 /W:1 /NFL /NDL /NJH /NJS /NP | Out-File -FilePath '{Esc(Path.Combine(work, "update.log"))}' -Encoding utf8",
                $"Start-Process -FilePath '{Esc(Path.Combine(InstallDir, "OdySeeHub.exe"))}' -WorkingDirectory '{Esc(InstallDir)}'",
            }));
            Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\"")
            { UseShellExecute = false, CreateNoWindow = true });
        }

        private static string Esc(string path) => path.Replace("'", "''");
    }
}
