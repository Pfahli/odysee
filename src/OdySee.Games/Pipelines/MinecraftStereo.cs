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
        public static bool IsSetUp
        {
            get
            {
                try
                {
                    if (!Directory.Exists(ModsDir)) return false;
                    var jars = Directory.GetFiles(ModsDir, "*.jar").Select(Path.GetFileName).ToList();
                    if (!jars.Any(j => j.StartsWith("stereoscopic-", StringComparison.OrdinalIgnoreCase))) return false;
                    if (!jars.Any(j => j.StartsWith("sodium-", StringComparison.OrdinalIgnoreCase))) return false;
                    string profiles = Path.Combine(MinecraftDir, "launcher_profiles.json");
                    return File.Exists(profiles) && File.ReadAllText(profiles).Contains("\"" + ProfileId + "\"");
                }
                catch { return false; }
            }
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
        public string Description => "The game renders side by side itself (Minecraft: StereoCraft); OdySee weaves it for the SR display";

        public List<string> Check(PipelineContext c)
        {
            var p = new List<string>();
            if (!MinecraftStereo.IsMinecraftJava(c.Game, c.GameExe)) p.Add("Side by side from the game itself is set up for Minecraft: Java Edition only");
            else if (!MinecraftStereo.IsSetUp) p.Add("The \"" + MinecraftStereo.ProfileName + "\" Minecraft profile with StereoCraft is not set up");
            if (c.SrRuntime == null) p.Add("No LeiaSR runtime found (install Samsung's Odyssey 3D Hub)");
            return p;
        }

        public InstallJournal Prepare(PipelineContext c)
        {
            MinecraftStereo.EnsureSbsHalf(c.Log);
            c.Log("Minecraft: in the launcher choose \"" + MinecraftStereo.ProfileName + "\" (Installationen) and Spielen; OdySee weaves the side-by-side picture as soon as it is up");
            return null;   // nothing goes into a game folder
        }

        public Process Launch(PipelineContext c) => GameRunner.StartWithSrPath(c);   // the Minecraft Launcher (LaunchUri)
    }
}
