using System.Globalization;
using System.Text.RegularExpressions;

namespace OdySee.Games.Pipelines
{
    /// <summary>
    /// wiz3D's per-game settings in UserProfile.xml next to the game's exe, the file its own hotkeys write (about 5 s after the
    /// last change) and that Ctrl+F5 re-reads (RELOAD_BASE_PROFILE: re-parse BaseProfile.xml + UserProfile.xml, then apply the
    /// loaded values). OdySee's panel edits exactly these values in place, so anything else in the file (ShaderHunter's
    /// &lt;Mono&gt; entries) stays as it is:
    /// StereoActive, SwapEyes, ConvergenceShift, Presets Active="n", Preset[n]: StereoBase (depth), One_div_ZPS (convergence),
    /// AutoFocusEnable.
    /// </summary>
    public sealed class Wiz3dProfile
    {
        public bool StereoActive = true, SwapEyes;
        public float ConvergenceShift;
        public int ActivePreset = 1;
        public float[] StereoBase = { 0.15f, 0.20f, 0.30f };       // wiz3D's presets: comfort / default / strong
        public float[] OneDivZps = { 0.10f, 0.10f, 0.10f };
        public bool[] AutoFocus = { false, false, false };

        public const string FileName = "UserProfile.xml";
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>The profile in <paramref name="gameDir"/>, or wiz3D's defaults when there is none yet.</summary>
        public static Wiz3dProfile Read(string gameDir)
        {
            var p = new Wiz3dProfile();
            string f = Path.Combine(gameDir, FileName);
            if (!File.Exists(f)) return p;
            string x;
            try { x = File.ReadAllText(f); } catch { return p; }
            p.StereoActive = Num(x, "StereoActive", 1) != 0;
            p.SwapEyes = Num(x, "SwapEyes", 0) != 0;
            p.ConvergenceShift = (float)Num(x, "ConvergenceShift", 0);
            var act = Regex.Match(x, @"<Presets\s+Active=""(\d+)""");
            if (act.Success) p.ActivePreset = Math.Clamp(int.Parse(act.Groups[1].Value), 0, 2);
            for (int i = 0; i < 3; i++)
            {
                var m = Regex.Match(x, @"<Preset\s+Index=""" + i + @"""\s*>(.*?)</Preset>", RegexOptions.Singleline);
                if (!m.Success) continue;
                p.StereoBase[i] = (float)Num(m.Groups[1].Value, "StereoBase", p.StereoBase[i]);
                p.OneDivZps[i] = (float)Num(m.Groups[1].Value, "One_div_ZPS", p.OneDivZps[i]);
                p.AutoFocus[i] = Num(m.Groups[1].Value, "AutoFocusEnable", 0) != 0;
            }
            return p;
        }

        private static double Num(string x, string key, double def)
        {
            var m = Regex.Match(x, "<" + key + @"\s+Value=""([^""]*)""");
            return m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, Inv, out var v) ? v : def;
        }

        /// <summary>The file's text with these values: changed in place when it exists, else a new profile for the game.</summary>
        public string Apply(string existing, string profileName, string exeName)
        {
            if (string.IsNullOrWhiteSpace(existing) || !existing.Contains("<Presets"))
                return New(profileName, exeName);
            string x = existing;
            x = Set(x, "StereoActive", StereoActive ? "1" : "0");
            x = Set(x, "SwapEyes", SwapEyes ? "1" : "0");
            x = Set(x, "ConvergenceShift", F(ConvergenceShift));
            x = Regex.Replace(x, @"(<Presets\s+Active="")\d+("")", "${1}" + ActivePreset + "${2}");
            for (int i = 0; i < 3; i++)
            {
                int k = i;
                x = Regex.Replace(x, @"(<Preset\s+Index=""" + k + @"""\s*>)(.*?)(</Preset>)", m =>
                {
                    string body = m.Groups[2].Value;
                    body = Set(body, "StereoBase", F(StereoBase[k]));
                    body = Set(body, "One_div_ZPS", F(OneDivZps[k]));
                    body = Set(body, "AutoFocusEnable", AutoFocus[k] ? "1" : "0");
                    return m.Groups[1].Value + body + m.Groups[3].Value;
                }, RegexOptions.Singleline);
            }
            return x;
        }

        private static string Set(string x, string key, string value)
        {
            var rx = new Regex("(<" + key + @"\s+Value="")[^""]*("")");
            return rx.IsMatch(x) ? rx.Replace(x, "${1}" + value + "${2}", 1) : x;
        }

        private static string F(float v) => v.ToString("0.000000", Inv);

        private string New(string profileName, string exeName)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" ?>\r\n<Profiles Version=\"1\">\r\n");
            sb.Append($"    <Profile Name=\"{System.Security.SecurityElement.Escape(profileName ?? exeName)}\">\r\n");
            sb.Append($"        <File Name=\"{System.Security.SecurityElement.Escape(exeName)}\" />\r\n");
            sb.Append("        <ShowWizardAtStartup Value=\"0\" />\r\n");
            sb.Append($"        <SwapEyes Value=\"{(SwapEyes ? 1 : 0)}\" />\r\n");
            sb.Append($"        <StereoActive Value=\"{(StereoActive ? 1 : 0)}\" />\r\n");
            sb.Append($"        <ConvergenceShift Value=\"{F(ConvergenceShift)}\" />\r\n");
            sb.Append($"        <Presets Active=\"{ActivePreset}\">\r\n");
            for (int i = 0; i < 3; i++)
                sb.Append($"            <Preset Index=\"{i}\">\r\n                <One_div_ZPS Value=\"{F(OneDivZps[i])}\" />\r\n                <StereoBase Value=\"{F(StereoBase[i])}\" />\r\n                <AutoFocusEnable Value=\"{(AutoFocus[i] ? 1 : 0)}\" />\r\n            </Preset>\r\n");
            sb.Append("        </Presets>\r\n    </Profile>\r\n</Profiles>\r\n");
            return sb.ToString();
        }

        /// <summary>Writes the values into the profile in <paramref name="gameDir"/> (kept after the session: wiz3D's own file).</summary>
        public void Save(string gameDir, string profileName, string exeName)
        {
            string f = Path.Combine(gameDir, FileName);
            string existing = File.Exists(f) ? File.ReadAllText(f) : null;
            File.WriteAllText(f, Apply(existing, profileName, exeName));
        }

        /// <summary>A folder with wiz3D in it (a running wiz3D session).</summary>
        public static bool IsWiz3dFolder(string dir) =>
            dir != null && File.Exists(Path.Combine(dir, "wiz3D_Config.xml"))
            && (File.Exists(Path.Combine(dir, "S3DWrapperD3D10.dll")) || File.Exists(Path.Combine(dir, "S3DWrapperD3D9.dll")) || File.Exists(Path.Combine(dir, "S3DWrapperVK.dll")));
    }
}
