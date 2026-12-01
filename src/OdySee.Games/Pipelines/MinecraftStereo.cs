using System.Diagnostics;
using System.Runtime.InteropServices;
using OdySee.Games.Library;
using OdySee.Games.Profiles;

namespace OdySee.Games.Pipelines
{
    /// <summary>
    /// Minecraft: Java Edition in true stereo through the Fabric mod StereoCraft (MitchellMarx, LGPL-3.0; needs Sodium): the game
    /// renders both eyes side by side (SBS_HALF) and OdySee weaves that picture for the lens. It lives in its own launcher
    /// profile "OdySee 3D" with its own game folder (%APPDATA%\.minecraft\odysee-3d: mods, config, a copy of options.txt, saves
    /// linked to the player's), so the player's normal Minecraft stays untouched. OdySee's OGL3D wrapper does not work with
    /// Minecraft 26 (the picture stays on the loading screen).
    /// </summary>
    public static class MinecraftStereo
    {
        public const string ProfileId = "odysee-3d", ProfileName = "OdySee 3D";
        public static string MinecraftDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft");
        public static string GameDir => Path.Combine(MinecraftDir, ProfileId);
        public static string ModsDir => Path.Combine(GameDir, "mods");
        public static string ConfigFile => Path.Combine(GameDir, "config", "stereoscopic-options.json");

        /// <summary>True for Minecraft: Java Edition (it runs in the javaw.exe of the launcher's Java runtime).</summary>
        public static bool IsMinecraftJava(InstalledGame g, string exe) =>
            string.Equals(Path.GetFileName(exe ?? ""), "javaw.exe", StringComparison.OrdinalIgnoreCase)
            && ((g?.StoreId?.Contains("Minecraft", StringComparison.OrdinalIgnoreCase) ?? false) || (g?.Title?.Contains("Minecraft", StringComparison.OrdinalIgnoreCase) ?? false));

        /// <summary>The OdySee 3D profile is set up: StereoCraft and Sodium in its mods folder and the profile in the launcher.</summary>
        public static bool IsSetUp { get { var (s, o) = ModsPresent(); return s && o && ProfileExists; } }

        private static string ProfilesFile => Path.Combine(MinecraftDir, "launcher_profiles.json");

        /// <summary>StereoCraft's and Sodium's jars in the profile's mods folder.</summary>
        public static (bool stereo, bool sodium) ModsPresent()
        {
            try
            {
                if (!Directory.Exists(ModsDir)) return (false, false);
                var jars = Directory.GetFiles(ModsDir, "*.jar").Select(Path.GetFileName).ToList();
                return (jars.Any(j => j.StartsWith("stereoscopic-", StringComparison.OrdinalIgnoreCase)), jars.Any(j => j.StartsWith("sodium-", StringComparison.OrdinalIgnoreCase)));
            }
            catch { return (false, false); }
        }

        public static bool ProfileExists { get { try { return File.Exists(ProfilesFile) && File.ReadAllText(ProfilesFile).Contains("\"" + ProfileId + "\""); } catch { return false; } } }

        public static bool IsSbsHalf { get { try { return File.Exists(ConfigFile) && System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(ConfigFile), "\"mode\"\\s*:\\s*\"SBS_HALF\""); } catch { return false; } } }

        /// <summary>The Fabric Loader versions installed in the launcher (versions\fabric-loader-*), newest first.</summary>
        public static List<string> FabricVersions()
        {
            try
            {
                var dir = Path.Combine(MinecraftDir, "versions");
                if (!Directory.Exists(dir)) return new();
                return Directory.GetDirectories(dir, "fabric-loader-*").Where(d => File.Exists(Path.Combine(d, Path.GetFileName(d) + ".json")))
                    .OrderByDescending(Directory.GetLastWriteTimeUtc).Select(Path.GetFileName).ToList();
            }
            catch { return new(); }
        }

        /// <summary>
        /// The Sodium version (Modrinth version_number) a StereoCraft release works with, where the newest Sodium does not.
        /// StereoCraft 0.3.0 hooks UniformBufferManager.update(ChunkRenderMatrices, FogParameters); Sodium 0.9.3-beta.2 and later
        /// added a CameraTransform parameter, and entering a world then crashes (mixin apply fails, then a NullPointerException).
        /// </summary>
        public static string SodiumFor(string stereoCraft, string mc) => (stereoCraft, mc) switch
        {
            ("0.3.0", "26.3") => "mc26.3-0.9.3-beta.1-fabric",
            _ => null,
        };

        /// <summary>The installed StereoCraft version from its jar name (stereoscopic-fabric-26.3-0.3.0.jar → 0.3.0), or null.</summary>
        public static string InstalledStereoVersion()
        {
            try
            {
                if (!Directory.Exists(ModsDir)) return null;
                var jar = Directory.GetFiles(ModsDir, "stereoscopic-*.jar").Select(Path.GetFileNameWithoutExtension).FirstOrDefault();
                return jar?[(jar.LastIndexOf('-') + 1)..];
            }
            catch { return null; }
        }

        /// <summary>True when the mods folder holds a Sodium newer than the one the installed StereoCraft works with.</summary>
        public static bool SodiumMismatch(string mc)
        {
            try
            {
                string want = SodiumFor(InstalledStereoVersion(), mc);
                if (want == null || !Directory.Exists(ModsDir)) return false;
                string core = want.Replace("mc" + mc + "-", "").Replace("-fabric", "");   // 0.9.3-beta.1
                return Directory.GetFiles(ModsDir, "sodium-*.jar").Any(f => !Path.GetFileName(f).Contains(core + "+", StringComparison.OrdinalIgnoreCase));
            }
            catch { return false; }
        }

        /// <summary>The Minecraft version of a Fabric Loader version id (fabric-loader-0.20.1-26.3 → 26.3).</summary>
        public static string GameVersionOf(string fabricId) => fabricId?[(fabricId.LastIndexOf('-') + 1)..];

        /// <summary>
        /// StereoCraft and Sodium for the installed Fabric Loader's Minecraft version from Modrinth into the profile's mods folder
        /// (the guide's button is the player's go-ahead). Older versions of the two are replaced.
        /// </summary>
        public static async Task<string> DownloadModsAsync(Action<string> log)
        {
            string fabric = FabricVersions().FirstOrDefault();
            if (fabric == null) return "Install the Fabric Loader first.";
            string mc = GameVersionOf(fabric);
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("OdySee-Hub");
            Directory.CreateDirectory(ModsDir);
            var got = new List<string>();
            string stereoVersion = null;
            foreach (var (slug, prefix) in new[] { ("stereocraft-stereoscopic-3d", "stereoscopic-"), ("sodium", "sodium-") })
            {
                string q = "https://api.modrinth.com/v2/project/" + slug + "/version?loaders=" + Uri.EscapeDataString("[\"fabric\"]") + "&game_versions=" + Uri.EscapeDataString("[\"" + mc + "\"]");
                using var doc = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync(q));
                var all = doc.RootElement.EnumerateArray().ToList();
                static string Num(System.Text.Json.JsonElement v) => v.TryGetProperty("version_number", out var n) ? n.GetString() : null;
                static bool Release(System.Text.Json.JsonElement v) => v.TryGetProperty("version_type", out var t) && t.GetString() == "release";
                System.Text.Json.JsonElement ver;
                if (slug == "sodium" && SodiumFor(stereoVersion, mc) is string pin && all.FirstOrDefault(v => Num(v) == pin) is { ValueKind: System.Text.Json.JsonValueKind.Object } pinned)
                    ver = pinned;   // the Sodium this StereoCraft was built against (a newer one breaks its mixins)
                else
                    ver = all.FirstOrDefault(Release) is { ValueKind: System.Text.Json.JsonValueKind.Object } rel ? rel : all.FirstOrDefault();   // a release before betas
                if (slug == "stereocraft-stereoscopic-3d" && ver.ValueKind == System.Text.Json.JsonValueKind.Object) stereoVersion = Num(ver);
                if (ver.ValueKind == System.Text.Json.JsonValueKind.Undefined) return slug + " has no version for Minecraft " + mc + " yet.";
                var file = ver.GetProperty("files").EnumerateArray().OrderByDescending(f => f.TryGetProperty("primary", out var p) && p.GetBoolean()).First();
                string name = file.GetProperty("filename").GetString(), url = file.GetProperty("url").GetString();
                if (!url.StartsWith("https://cdn.modrinth.com/", StringComparison.OrdinalIgnoreCase)) return "Unexpected download address for " + slug + ".";
                string dest = Path.Combine(ModsDir, name);
                if (!File.Exists(dest))
                {
                    var bytes = await http.GetByteArrayAsync(url);
                    foreach (var old in Directory.GetFiles(ModsDir, prefix + "*.jar")) File.Delete(old);
                    File.WriteAllBytes(dest, bytes);
                    log?.Invoke("Minecraft: downloaded " + name + " from Modrinth");
                }
                got.Add(name);
            }
            return "Downloaded for Minecraft " + mc + ": " + string.Join(", ", got) + ".";
        }

        /// <summary>
        /// Adds the "OdySee 3D" profile to the Minecraft Launcher (its own game folder with mods, config, a copy of options.txt and
        /// the worlds linked in); launcher_profiles.json is copied once to launcher_profiles.json.odysee-backup first.
        /// </summary>
        public static string CreateProfile(Action<string> log)
        {
            string fabric = FabricVersions().FirstOrDefault();
            if (fabric == null) return "Install the Fabric Loader first.";
            if (!File.Exists(ProfilesFile)) return "The Minecraft Launcher's profile list was not found: start the launcher once.";
            Directory.CreateDirectory(ModsDir);
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigFile));
            string opts = Path.Combine(MinecraftDir, "options.txt"), myOpts = Path.Combine(GameDir, "options.txt");
            if (File.Exists(opts) && !File.Exists(myOpts)) File.Copy(opts, myOpts);
            // the player's worlds in the 3D profile too: a junction (no admin rights needed), only when the profile has none yet
            string saves = Path.Combine(MinecraftDir, "saves"), mySaves = Path.Combine(GameDir, "saves");
            if (Directory.Exists(saves) && !Directory.Exists(mySaves))
                try { using var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + mySaves + "\" \"" + saves + "\"") { CreateNoWindow = true, UseShellExecute = false }); p?.WaitForExit(5000); } catch { }
            string backup = ProfilesFile + ".odysee-backup";
            if (!File.Exists(backup)) File.Copy(ProfilesFile, backup);
            var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(ProfilesFile))?.AsObject() ?? throw new InvalidDataException("launcher_profiles.json is not readable");
            var profiles = root["profiles"] as System.Text.Json.Nodes.JsonObject ?? new System.Text.Json.Nodes.JsonObject();
            root["profiles"] = profiles;
            string now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            profiles[ProfileId] = new System.Text.Json.Nodes.JsonObject
            {
                ["name"] = ProfileName, ["type"] = "custom", ["lastVersionId"] = fabric, ["gameDir"] = GameDir, ["icon"] = "Furnace",
                ["created"] = now, ["lastUsed"] = now,
            };
            File.WriteAllText(ProfilesFile, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            log?.Invoke("Minecraft: launcher profile \"" + ProfileName + "\" (" + fabric + ") written");
            return "The \"" + ProfileName + "\" profile is in the launcher (" + fabric + ").";
        }

        /// <summary>StereoCraft's mode set to side by side at half width (what OdySee weaves); other settings are kept.</summary>
        public static void EnsureSbsHalf(Action<string> log, string configFile = null)
        {
            configFile ??= ConfigFile;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(configFile));
                string json = File.Exists(configFile) ? File.ReadAllText(configFile) : "{}";
                var mode = System.Text.RegularExpressions.Regex.Match(json, "\"mode\"\\s*:\\s*\"([A-Z_]+)\"");
                if (mode.Success && mode.Groups[1].Value == "SBS_HALF") return;
                json = mode.Success
                    ? json.Replace(mode.Value, "\"mode\": \"SBS_HALF\"")
                    : json.TrimEnd().TrimEnd('}').TrimEnd() is var head && head.Length > 1 ? head + ",\n  \"mode\": \"SBS_HALF\"\n}\n" : "{\n  \"mode\": \"SBS_HALF\"\n}\n";
                File.WriteAllText(configFile, json);
                log?.Invoke("Minecraft: StereoCraft set to side by side (SBS_HALF) for OdySee's weaving");
            }
            catch (Exception ex) { log?.Invoke("Minecraft: StereoCraft settings not written: " + ex.Message); }
        }

        [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr h, int cls, IntPtr buf, int len, out int ret);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

        /// <summary>A process's command line (ProcessCommandLineInformation, limited query rights); null when unavailable.</summary>
        public static string CommandLine(int pid)
        {
            IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                NtQueryInformationProcess(h, 60, IntPtr.Zero, 0, out int need);
                if (need <= 0) return null;
                IntPtr buf = Marshal.AllocHGlobal(need);
                try
                {
                    if (NtQueryInformationProcess(h, 60, buf, need, out _) != 0) return null;
                    int len = Marshal.ReadInt16(buf);                                  // UNICODE_STRING.Length (bytes)
                    IntPtr text = Marshal.ReadIntPtr(buf, IntPtr.Size);                // UNICODE_STRING.Buffer
                    return Marshal.PtrToStringUni(text, len / 2);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch { return null; }
            finally { CloseHandle(h); }
        }

        /// <summary>The running Minecraft of the OdySee 3D profile with its window up (not the player's normal Minecraft), or null.</summary>
        public static Process FindModdedWindow()
        {
            foreach (var p in Process.GetProcessesByName("javaw"))
            {
                try
                {
                    if (p.MainWindowHandle == IntPtr.Zero) continue;
                    string cl = CommandLine(p.Id);
                    if (cl != null && cl.Contains(Path.DirectorySeparatorChar + ProfileId, StringComparison.OrdinalIgnoreCase)) return p;
                }
                catch { }
            }
            return null;
        }
    }

    /// <summary>
    /// The game renders both eyes side by side itself (Minecraft with StereoCraft); OdySee opens the game's launcher and the Hub
    /// weaves the side-by-side window once it is up (MainWindow.WatchSbsGameAsync).
    /// </summary>
    public sealed class NativeSbsPipeline : IStereoPipeline
    {
        public StereoModeType Type => StereoModeType.NativeSbs;
        public string Description => "The game draws left | right itself (Minecraft: StereoCraft); OdySee shows it in 3D on the Odyssey";

        public List<string> Check(PipelineContext c)
        {
            var p = new List<string>();
            if (!MinecraftStereo.IsMinecraftJava(c.Game, c.GameExe)) p.Add("Side by side from the game itself is set up for Minecraft: Java Edition only");
            else if (!MinecraftStereo.IsSetUp) p.Add("The \"" + MinecraftStereo.ProfileName + "\" Minecraft profile with StereoCraft is not set up");
            else if (MinecraftStereo.SodiumMismatch(MinecraftStereo.GameVersionOf(MinecraftStereo.FabricVersions().FirstOrDefault())))
                p.Add("The Sodium mod is too new for StereoCraft: Minecraft crashes when a world loads. Open the setup guide and download the mods again");
            if (c.SrRuntime == null) p.Add("No LeiaSR runtime found (install Samsung's Odyssey 3D Hub)");
            return p;
        }

        public InstallJournal Prepare(PipelineContext c)
        {
            MinecraftStereo.EnsureSbsHalf(c.Log);
            c.Log("Minecraft: in the launcher choose \"" + MinecraftStereo.ProfileName + "\" (Installationen) and Spielen; OdySee shows it in 3D as soon as it is up");
            return null;   // nothing goes into a game folder
        }

        public Process Launch(PipelineContext c) => GameRunner.StartWithSrPath(c);   // the Minecraft Launcher (LaunchUri)
    }
}
