using System.Text.RegularExpressions;

namespace OdySee.Games.Pipelines
{
    /// <summary>
    /// GTA V keeps its resolution and display in Documents\Rockstar Games\GTA V\settings.xml. A resolution from an earlier
    /// monitor (3440×1440 from an ultrawide) makes Simulated Reality refuse the picture ("incorrect display resolution").
    /// Before a 3D start the Odyssey's current mode and output are written there; only values that differ are touched, the
    /// rest (graphics settings) stays. Not undone afterwards: the Odyssey is the monitor in 2D as well, and putting the old
    /// file back would also throw away graphics settings changed in the game. The original is kept once next to it.
    /// </summary>
    public static class GtaSettings
    {
        public static bool IsGtaV(string gameExe)
        {
            try
            {
                var dir = Path.GetDirectoryName(gameExe);
                return File.Exists(Path.Combine(dir, "PlayGTAV.exe")) || Directory.EnumerateFiles(dir, "GTA5*.exe").Any();
            }
            catch { return false; }
        }

        /// <summary>settings.xml files of GTA V (Legacy, Enhanced) in the user's Documents.</summary>
        /// <summary>Tests: a fake Documents folder instead of the user's own.</summary>
        public static string DocumentsOverride;

        public static IEnumerable<string> Files(string documents = null)
        {
            string root = Path.Combine(documents ?? DocumentsOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Rockstar Games");
            if (!Directory.Exists(root)) yield break;
            foreach (var d in Directory.EnumerateDirectories(root, "GTA*"))
            {
                string f = Path.Combine(d, "settings.xml");
                if (File.Exists(f)) yield return f;
            }
        }

        /// <summary>Puts the given mode into a settings.xml text; returns the new text and what changed (empty: nothing to do).</summary>
        public static (string text, List<string> changes) Apply(string xml, int w, int h, int hz, int adapter, int output)
        {
            var changes = new List<string>();
            string Set(string s, string key, int value)
            {
                if (value < 0) return s;
                var rx = new Regex("(<" + key + @"\s+value="")([^""]*)("")");
                var m = rx.Match(s);
                if (!m.Success || m.Groups[2].Value == value.ToString()) return s;
                changes.Add($"{key} {m.Groups[2].Value} → {value}");
                return rx.Replace(s, "${1}" + value + "${3}", 1);
            }
            xml = Set(xml, "ScreenWidth", w);
            xml = Set(xml, "ScreenHeight", h);
            if (hz > 1) xml = Set(xml, "RefreshRate", hz);
            xml = Set(xml, "AdapterIndex", adapter);
            xml = Set(xml, "OutputIndex", output);
            return (xml, changes);
        }

        /// <summary>
        /// For a 3D session only (through the journal, put back afterwards): GTA V's own stereo option on and exclusive full
        /// screen, as the geo-11 HowTo for the current game version says (MTBS3D, "Grand Theft Auto V - perfect 3D with latest
        /// game version"); with it the Odyssey's mode. 2D starts keep the player's own settings.
        /// </summary>
        public static string ForStereoSession(string xml, int w, int h, int hz, int adapter, int output)
        {
            xml = Apply(xml, w, h, hz, adapter, output).text;
            foreach (var (key, value) in new[] { ("Stereo", "1"), ("Windowed", "0") })
                xml = new Regex("(<" + key + @"\s+value="")([^""]*)("")").Replace(xml, "${1}" + value + "${3}", 1);
            return xml;
        }

        /// <summary>For a wiz3D session: GTA V's own Stereo 3D option (its 3D Vision-aware rendering, which wiz3D takes over), DirectX
        /// 11, TXAA off (it makes the game 2D), a borderless window at the Odyssey's mode.</summary>
        public static string ForWiz3d(string xml, int w, int h, int hz, int adapter, int output)
        {
            xml = ForStereoSession(xml, w, h, hz, adapter, output);
            // exclusive full screen stays requested (ForStereoSession: Windowed 0): wiz3D turns it into a window at the panel size
            // itself. GTA V set to its borderless window instead makes Social Club open its own overlay window with its own swap
            // chain, and that crashed every start beside wiz3D (socialclub.dll -> d3d11, wiz3D log 2026-11-29: the crash follows
            // the second CreateSwapChain at 0x0); with Windowed 0 the game ran for minutes
            foreach (var (key, value) in new[] { ("DX_Version", "2"), ("TXAA_Enabled", "false") })
                xml = new Regex("(<" + key + @"\s+value="")([^""]*)("")").Replace(xml, "${1}" + value + "${3}", 1);
            return xml;
        }

        /// <summary>Before a 3D start of GTA V: the Odyssey's resolution, refresh rate and output into settings.xml.</summary>
        public static void FitToOdyssey(PipelineContext c)
        {
            if (c.GameExe == null || !IsGtaV(c.GameExe)) return;
            string device = OdySee.Displays.OdysseyMode.Device();
            if (device == null) return;
            var (w, h, hz) = OdySee.Displays.OdysseyMode.Mode(device);
            if (w == 0) return;
            var (adapter, output) = OdySee.Displays.OdysseyMode.OutputIndex(device);
            foreach (var f in Files())
            {
                try
                {
                    var (text, changes) = Apply(File.ReadAllText(f), w, h, hz, adapter, output);
                    if (changes.Count == 0) { c.Log($"GTA V: resolution already {w}×{h} on the Odyssey"); continue; }
                    string backup = f + ".before-odysee";
                    if (!File.Exists(backup)) File.Copy(f, backup);
                    File.WriteAllText(f, text);
                    c.Log($"GTA V: set to the Odyssey's {w}×{h} {hz} Hz ({string.Join(", ", changes)}; the original is kept as {Path.GetFileName(backup)})");
                }
                catch (Exception ex) { c.Log("GTA V: settings.xml not changed: " + ex.Message); }
            }
        }
    }
}
