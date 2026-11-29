using System.Text.RegularExpressions;

namespace OdySee.Games.Pipelines
{
    /// <summary>
    /// GTA V Legacy in 3D on SR displays, as RAGEdemon's working setup of November 2026 (MTBS3D, "[geo-11] [HowTo] Grand Theft
    /// Auto V - perfect 3D with latest game version"): 3DJ's GTA V fix (geo-11 0.6.198, its INIs and shader fixes, nvapi64.dll,
    /// the 3DMigoto Loader) with Acer's SpatialLabs geo-11 build 0.6.197 (d3d11.dll + SpatialLabs3D.dll), which weaves for the SR
    /// display itself, so OdySee's weaver stays out of the game. The game's own Stereo 3D option does the stereo (geo-11 fakes
    /// 3D Vision for it). Downloaded with the player's consent into %LOCALAPPDATA%\OdySee\tools\gtav-3d (3dj\, sl\x64\).
    /// </summary>
    public static class GtaFix
    {
        public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "tools", "gtav-3d");
        private static string Fix => Path.Combine(Root, "3dj");
        private static string Sl => Path.Combine(Root, "sl", "x64");

        /// <summary>Both packages are there.</summary>
        public static bool Available => File.Exists(Path.Combine(Fix, "d3dx.ini")) && File.Exists(Path.Combine(Fix, "3DMigoto Loader.exe"))
            && File.Exists(Path.Combine(Sl, "d3d11.dll")) && File.Exists(Path.Combine(Sl, "SpatialLabs3D.dll"));

        /// <summary>Puts the fix into the game folder through the journal; returns the loader to start.</summary>
        public static string Install(InstallJournal j, string gameDir, Action<string> log)
        {
            // 3DJ's fix as shipped (no readme, uninstall script, link or its own start script)
            foreach (var f in Directory.EnumerateFiles(Fix))
            {
                string n = Path.GetFileName(f);
                if (n is "ReadMe.txt" or "uninstall.bat" or "Source.url" or "geo-11.txt" or "PlayGTAV.cmd" or "d3dx.ini") continue;
                if (n.Equals("d3d11.dll", StringComparison.OrdinalIgnoreCase)) continue;   // Acer's SpatialLabs build instead
                j.PlaceFile(f, Path.Combine(gameDir, n));
            }
            j.PlaceDirectory(Path.Combine(Fix, "ShaderFixes"), Path.Combine(gameDir, "ShaderFixes"));
            // Acer's SpatialLabs geo-11: native SR output (keep 3DJ's nvapi64.dll, INIs and shader fixes)
            j.PlaceFile(Path.Combine(Sl, "d3d11.dll"), Path.Combine(gameDir, "d3d11.dll"));
            j.PlaceFile(Path.Combine(Sl, "SpatialLabs3D.dll"), Path.Combine(gameDir, "SpatialLabs3D.dll"));
            // d3dx.ini: the loader must not start the game itself (launch = PlayGTAV.cmd starts it without Steam: "activation
            // required"); OdySee starts the loader, then the game through Steam with -nobattleye
            string ini = File.ReadAllText(Path.Combine(Fix, "d3dx.ini"));
            ini = Regex.Replace(ini, @"(?m)^(\s*)launch\s*=", "$1;launch =");
            ini = Regex.Replace(ini, @"(?m)^(\s*)calls\s*=\s*0", "${1}calls=1");   // Geo-11's log (d3d11_log.txt): what loaded, what asked for Direct3D 12
            j.WriteText(Path.Combine(gameDir, "d3dx.ini"), ini);
            log("GTA V: 3DJ's fix with Acer's SpatialLabs geo-11 (it weaves for the SR display itself), loaded by the 3DMigoto Loader");
            return Path.Combine(gameDir, "3DMigoto Loader.exe");
        }

        /// <summary>GTA V's graphics settings the fix needs, for the session (with the Odyssey's mode).</summary>
        public static string Settings(string xml, int w, int h, int hz, int adapter, int output)
        {
            xml = GtaSettings.ForStereoSession(xml, w, h, hz, adapter, output);   // Stereo 1, exclusive full screen, Odyssey mode
            foreach (var (key, value) in new[]
            {
                ("DX_Version", "2"),                 // DirectX 11
                ("TXAA_Enabled", "false"),           // TXAA makes the game 2D
                ("PostFX", "1"),                     // Post-FX High (0 Normal, 1 High, 2 Very High, 3 Ultra) or lower, else 3D breaks (oneup03)
                ("MotionBlurStrength", "0.000000"),
                ("DoF", "false"),
                ("Shadow_Distance", "1.000000"),     // extended shadow distance 0
            })
                xml = new Regex("(<" + key + @"\s+value="")([^""]*)("")").Replace(xml, "${1}" + value + "${3}", 1);
            return xml;
        }
    }
}
