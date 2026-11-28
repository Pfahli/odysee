using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OdySee.Games.Pipelines
{
    /// <summary>
    /// Minecraft: Java Edition draws through LWJGL, which loads Windows' own opengl32.dll from the system folder, so a proxy next
    /// to javaw.exe is never used. LWJGL takes the OpenGL library to load from -Dorg.lwjgl.opengl.libname; the launcher passes
    /// each profile's JVM arguments (launcher_profiles.json, "javaArgs"), so the session adds it there for its run and the
    /// journal puts the file back afterwards. The launcher reads the profiles when it starts: it must not be open already.
    /// Status (Minecraft 26.3): the layer loads and the weaver starts, but the woven picture stays on the first loading frame
    /// (left eye) with an empty right eye while the game runs on; the new renderer's way to the window is not seen by OGL3D.
    /// </summary>
    public static class MinecraftSetup
    {
        // the launcher's own arguments for a profile without any
        private const string DefaultArgs = "-Xmx2G -XX:+UnlockExperimentalVMOptions -XX:+UseG1GC -XX:G1NewSizePercent=20 -XX:G1ReservePercent=20 -XX:MaxGCPauseMillis=50 -XX:G1HeapRegionSize=32M";
        private const string Flag = "-Dorg.lwjgl.opengl.libname=";

        public static bool IsMinecraft(PipelineContext c) =>
            c.Game?.StoreId?.StartsWith("Microsoft.MinecraftJavaEdition", StringComparison.OrdinalIgnoreCase) == true &&
            string.Equals(Path.GetFileName(c.GameExe), "javaw.exe", StringComparison.OrdinalIgnoreCase);

        public static string ProfilesFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft", "launcher_profiles.json");

        /// <summary>The launcher runs (also hidden in the tray after starting a game): it would not read the changed profiles.</summary>
        public static bool LauncherOpen => Process.GetProcessesByName("Minecraft").Any(p =>
        {
            try { return p.MainModule?.FileName?.Contains("Microsoft.4297127D64EC6", StringComparison.OrdinalIgnoreCase) == true; }
            catch { return true; }                                               // cannot look inside: assume it is the launcher
        });

        /// <summary>
        /// Points every profile's LWJGL at the OpenGL proxy (journaled: the original file comes back after the game). The proxy
        /// and its .ini are copied to .minecraft\odysee-3d for the run.
        /// </summary>
        public static void PointLwjgl(InstallJournal j, string proxyDll, Action<string> log)
        {
            // inside .minecraft: the launcher is a packaged app, and its game sees %LOCALAPPDATA% through the package's
            // redirection, where loading the DLL fails ("no OpenGL context management API"); .minecraft is read directly
            // (LWJGL's own natives load from .minecraft\bin)
            string dir = Path.Combine(Path.GetDirectoryName(ProfilesFile), "odysee-3d");
            Directory.CreateDirectory(dir);                                      // an empty folder may stay
            j.PlaceFile(proxyDll, Path.Combine(dir, Path.GetFileName(proxyDll)));
            j.PlaceFile(Path.Combine(Path.GetDirectoryName(proxyDll), "OGL3D.ini"), Path.Combine(dir, "OGL3D.ini"));
            proxyDll = Path.Combine(dir, Path.GetFileName(proxyDll));
            if (!File.Exists(ProfilesFile)) { log("Minecraft: launcher_profiles.json not found, the OpenGL layer may not be used"); return; }
            var root = JsonNode.Parse(File.ReadAllText(ProfilesFile));
            if (root?["profiles"] is not JsonObject profiles) return;
            int n = 0;
            foreach (var (_, p) in profiles)
            {
                if (p is not JsonObject o) continue;
                string args = o["javaArgs"]?.GetValue<string>() ?? DefaultArgs;
                args = string.Join(" ", args.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(a => !a.StartsWith(Flag, StringComparison.Ordinal)));
                o["javaArgs"] = args + " " + Flag + proxyDll;
                n++;
            }
            j.WriteText(ProfilesFile, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            log($"Minecraft: {n} launcher profiles load OpenGL from the 3D layer (put back after the game)");
        }
    }
}
