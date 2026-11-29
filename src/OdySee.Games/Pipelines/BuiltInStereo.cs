using System.Diagnostics;
using System.Text.RegularExpressions;
using OdySee.Games.Library;
using OdySee.Games.Profiles;

namespace OdySee.Games.Pipelines
{
    /// <summary>
    /// Games that weave for the SR display themselves (Leia SR built in, side by side too): OdySee only starts them, nothing goes
    /// into the game folder and nothing is woven from outside. OpenCiM (ReGS): its Stereo 3D setting ($regsStereo in
    /// Documents\OpenCiM\settings.script) weaves with the Leia SR runtime's Direct3D 11 weaver.
    /// </summary>
    public static class BuiltInStereo
    {
        public static string OpenCimSettings => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "OpenCiM", "settings.script");

        /// <summary>True for a game with Leia SR built in (OpenCiM).</summary>
        public static bool Supports(InstalledGame g, string exe) =>
            g?.StoreId == "opencim" || string.Equals(Path.GetFileName(exe ?? ""), "regs.exe", StringComparison.OrdinalIgnoreCase);

        /// <summary>OpenCiM's stereo mode from its settings ($regsStereo; 0 = off), or null when the file or the line is missing.</summary>
        public static int? OpenCimStereoMode(string settingsFile = null)
        {
            try
            {
                var m = Regex.Match(File.ReadAllText(settingsFile ?? OpenCimSettings), @"\$regsStereo\s*=\s*(\d+)\s*;");
                return m.Success ? int.Parse(m.Groups[1].Value) : null;
            }
            catch { return null; }
        }
    }

    /// <summary>The game weaves itself (Leia SR built in): OdySee starts it with the SR runtime on the path and stays out of the way.</summary>
    public sealed class BuiltInPipeline : IStereoPipeline
    {
        public StereoModeType Type => StereoModeType.BuiltIn;
        public string Description => "The game has Leia SR built in and weaves for the SR display itself";

        public List<string> Check(PipelineContext c)
        {
            var p = new List<string>();
            if (!BuiltInStereo.Supports(c.Game, c.GameExe)) p.Add("This game has no built-in Leia SR support known to OdySee");
            if (c.SrRuntime == null) p.Add("No LeiaSR runtime found (install Samsung's Odyssey 3D Hub)");
            return p;
        }

        public InstallJournal Prepare(PipelineContext c)
        {
            if (BuiltInStereo.Supports(c.Game, c.GameExe) && BuiltInStereo.OpenCimStereoMode() == 0)
                c.Log("OpenCiM: Stereo 3D is off in its settings; turn it on in Settings > Graphics, OpenCiM then weaves for the Odyssey itself");
            return null;   // nothing goes into the game folder
        }

        public Process Launch(PipelineContext c) => GameRunner.StartWithSrPath(c);
    }
}
