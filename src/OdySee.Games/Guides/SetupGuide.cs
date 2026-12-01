using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OdySee.Games.Library;
using OdySee.Games.Pipelines;

namespace OdySee.Games.Guides
{
    /// <summary>One step of a setup guide: what to do, how OdySee checks it, what it can do for the player.</summary>
    public sealed class GuideStep
    {
        public string Title;
        public List<string> Text = new();
        /// <summary>Check id (GuideChecks), or null when the step cannot be checked.</summary>
        public string Check;
        public List<(string id, string label)> Actions = new();
    }

    /// <summary>
    /// A setup guide for a game that needs work before 3D (docs/guides/*.md in the repository): front matter with the title and
    /// which games it is for, an intro, then one "## " section per step. Inside a step, <c>&lt;!-- check: id --&gt;</c> names
    /// the check OdySee runs and <c>&lt;!-- action: id | Label --&gt;</c> a button. The Hub ships a copy and fetches the newest
    /// from GitHub, so a guide can be improved without a release.
    /// </summary>
    public sealed class SetupGuide
    {
        public string Id, Title;
        public List<string> Intro = new();
        public List<string> Match = new();
        public List<GuideStep> Steps = new();

        public const string RepoRaw = "https://raw.githubusercontent.com/Pfahli/odysee/main/docs/guides/";

        public static SetupGuide Parse(string id, string md)
        {
            var g = new SetupGuide { Id = id };
            var lines = md.Replace("\r\n", "\n").Split('\n');
            int i = 0;
            if (lines.Length > 0 && lines[0].Trim() == "---")
            {
                for (i = 1; i < lines.Length && lines[i].Trim() != "---"; i++)
                {
                    int c = lines[i].IndexOf(':'); if (c < 0) continue;
                    string k = lines[i][..c].Trim(), v = lines[i][(c + 1)..].Trim();
                    if (k == "title") g.Title = v;
                    else if (k == "match") g.Match = v.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
                }
                i++;
            }
            GuideStep step = null; var para = new List<string>();
            void Flush()
            {
                if (para.Count == 0) return;
                string t = Plain(string.Join(" ", para)); para.Clear();
                if (t.Length == 0) return;
                (step?.Text ?? g.Intro).Add(t);
            }
            for (; i < lines.Length; i++)
            {
                string l = lines[i].Trim();
                var cm = Regex.Match(l, @"^<!--\s*(check|action):\s*(.+?)\s*-->$");
                if (cm.Success && step != null)
                {
                    Flush();
                    if (cm.Groups[1].Value == "check") step.Check = cm.Groups[2].Value;
                    else { var p = cm.Groups[2].Value.Split('|', 2); step.Actions.Add((p[0].Trim(), p.Length > 1 ? p[1].Trim() : p[0].Trim())); }
                    continue;
                }
                if (l.StartsWith("## ")) { Flush(); step = new GuideStep { Title = Plain(l[3..]) }; g.Steps.Add(step); continue; }
                if (l.StartsWith("# ")) { Flush(); g.Title ??= Plain(l[2..]); continue; }
                if (l.Length == 0) { Flush(); continue; }
                if (l.StartsWith("- ") || l.StartsWith("* ")) { Flush(); para.Add("• " + l[2..]); Flush(); continue; }
                para.Add(l);
            }
            Flush();
            g.Title ??= id;
            return g;
        }

        /// <summary>Markdown inline marks taken out for the 3D page (bold, code, links keep their text).</summary>
        public static string Plain(string s)
        {
            s = Regex.Replace(s, @"\[([^\]]+)\]\([^)]+\)", "$1");
            s = s.Replace("**", "").Replace("__", "").Replace("`", "");
            return Regex.Replace(s, @"\s+", " ").Trim();
        }

        /// <summary>Whether the guide is for this game: steam:&lt;id&gt;, store:&lt;id&gt;, exe:&lt;file name&gt;, name:&lt;part of the title&gt;.</summary>
        public bool Matches(InstalledGame game, string exe)
        {
            foreach (var m in Match)
            {
                int c = m.IndexOf(':'); if (c < 0) continue;
                string k = m[..c], v = m[(c + 1)..];
                bool hit = k switch
                {
                    "steam" => game?.Store == GameStore.Steam && game.StoreId == v,
                    "store" => string.Equals(game?.StoreId, v, StringComparison.OrdinalIgnoreCase),
                    "exe" => string.Equals(Path.GetFileName(exe ?? game?.LaunchExe ?? ""), v, StringComparison.OrdinalIgnoreCase),
                    "name" => game?.Title?.Contains(v, StringComparison.OrdinalIgnoreCase) == true,
                    _ => false,
                };
                // javaw.exe alone would match every Java game: a name entry must also fit when the guide has one
                if (hit && k == "exe" && Match.Any(x => x.StartsWith("name:")) && !Match.Where(x => x.StartsWith("name:")).Any(x => game?.Title?.Contains(x[5..], StringComparison.OrdinalIgnoreCase) == true || game?.StoreId?.Contains(x[5..], StringComparison.OrdinalIgnoreCase) == true)) hit = false;
                if (hit) return true;
            }
            return false;
        }
    }

    /// <summary>The guides: the copy next to OdySee (guides\*.md), replaced by a newer one from GitHub when that loaded.</summary>
    public static class GuideLibrary
    {
        public static string BundledDir => Path.Combine(AppContext.BaseDirectory, "guides");
        public static string CacheDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "guides");
        private static List<SetupGuide> s_all;
        private static readonly object s_lock = new();

        public static List<SetupGuide> All
        {
            get
            {
                lock (s_lock)
                {
                    if (s_all != null) return s_all;
                    var list = new List<SetupGuide>();
                    try
                    {
                        foreach (var f in Directory.Exists(BundledDir) ? Directory.GetFiles(BundledDir, "*.md") : Array.Empty<string>())
                        {
                            string id = Path.GetFileNameWithoutExtension(f), cached = Path.Combine(CacheDir, id + ".md");
                            string md = File.ReadAllText(f);
                            try { if (File.Exists(cached)) { var c = File.ReadAllText(cached); if (SetupGuide.Parse(id, c).Steps.Count > 0) md = c; } } catch { }
                            list.Add(SetupGuide.Parse(id, md));
                        }
                    }
                    catch { }
                    return s_all = list;
                }
            }
        }

        public static SetupGuide For(InstalledGame g, string exe) => All.FirstOrDefault(x => x.Matches(g, exe));

        /// <summary>Fetches the newest version of each guide from GitHub into the cache (quietly; the copy stays when offline).</summary>
        public static async Task RefreshAsync(CancellationToken ct = default)
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("OdySee-Hub");
                Directory.CreateDirectory(CacheDir);
                foreach (var g in All.ToList())
                {
                    try
                    {
                        string md = await http.GetStringAsync(SetupGuide.RepoRaw + g.Id + ".md", ct);
                        if (SetupGuide.Parse(g.Id, md).Steps.Count > 0) File.WriteAllText(Path.Combine(CacheDir, g.Id + ".md"), md);
                    }
                    catch { }
                }
                lock (s_lock) s_all = null;
            }
            catch { }
        }
    }

    /// <summary>A check's result: true done, false not yet, null cannot tell; with a short line for the player.</summary>
    public readonly record struct CheckResult(bool? Ok, string Detail);

    /// <summary>The checks the guides name. Each one looks at this PC only (files, devices), nothing is changed.</summary>
    public static class GuideChecks
    {
        public static CheckResult Run(string id)
        {
            try
            {
                switch (id)
                {
                    case "odyssey.usb":
                    {
                        var c = OdySee.Displays.OdysseyUsb.Connected();
                        return new(c, c == true ? "The eye tracker is connected." : c == false ? "The eye tracker is not found: check the USB cable (and that the monitor is on)." : "Could not check the USB devices.");
                    }
                    case "wiz3d.downloaded":
                        return Wiz3d.IsDownloaded ? new(true, "wiz3D is set up (" + Wiz3d.Version + ").") : new(false, "wiz3D is not downloaded yet.");
                    case "wiz3d.gtafix":
                        return Wiz3d.GtaFixInstalled ? new(true, "The GTA V build of wiz3D is installed.") : new(false, "Not installed yet.");
                    case "minecraft.fabric":
                    {
                        var v = MinecraftStereo.FabricVersions().FirstOrDefault();
                        return v != null ? new(true, "Fabric Loader found (" + v + ").") : new(false, "No Fabric Loader in the Minecraft Launcher yet.");
                    }
                    case "minecraft.mods":
                    {
                        var (stereo, sodium) = MinecraftStereo.ModsPresent();
                        string mc = MinecraftStereo.GameVersionOf(MinecraftStereo.FabricVersions().FirstOrDefault());
                        if (stereo && sodium && MinecraftStereo.SodiumMismatch(mc))
                            return new(false, "This Sodium version is too new for StereoCraft (Minecraft crashes when a world loads). Download the mods again: OdySee then takes the Sodium version that matches.");
                        return stereo && sodium ? new(true, "StereoCraft and Sodium are in the profile's mods folder.")
                            : new(false, (stereo ? "" : "StereoCraft ") + (!stereo && !sodium ? "and " : "") + (sodium ? "" : "Sodium ") + "missing in " + MinecraftStereo.ModsDir);
                    }
                    case "minecraft.profile":
                        return MinecraftStereo.ProfileExists ? new(true, "The \"" + MinecraftStereo.ProfileName + "\" profile is in the launcher.") : new(false, "The launcher has no \"" + MinecraftStereo.ProfileName + "\" profile yet.");
                    case "minecraft.sbs":
                        return MinecraftStereo.IsSbsHalf ? new(true, "StereoCraft draws side by side at half width.") : new(false, "StereoCraft is not set to side by side yet.");
                    case "opencim.stereo":
                    {
                        var m = BuiltInStereo.OpenCimStereoMode();
                        return m switch { null => new(null, "OpenCiM's settings were not found (start it once)."), 0 => new(false, "Stereo 3D is off in OpenCiM."), _ => new(true, "Stereo 3D is on in OpenCiM.") };
                    }
                }
            }
            catch (Exception ex) { return new(null, ex.Message); }
            return new(null, "");
        }
    }

    /// <summary>The guide buttons OdySee.Games can carry out itself (the Hub handles the ones that need it: downloads with progress, Play).</summary>
    public static class GuideActions
    {
        /// <summary>Runs a button; returns a line for the player, or null when the id is not one of these.</summary>
        public static async Task<string> RunAsync(string id, Action<string> log)
        {
            if (id.StartsWith("url:"))
            {
                Process.Start(new ProcessStartInfo(id[4..]) { UseShellExecute = true });
                return "Opened in your browser.";
            }
            if (id.StartsWith("folder:"))
            {
                string dir = id[7..] switch { "minecraft.mods" => MinecraftStereo.ModsDir, _ => null };
                if (dir == null) return "Unknown folder.";
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
                return "Folder opened.";
            }
            switch (id)
            {
                case "minecraft.mods": return await MinecraftStereo.DownloadModsAsync(log);
                case "minecraft.profile": return MinecraftStereo.CreateProfile(log);
                case "minecraft.sbs": MinecraftStereo.EnsureSbsHalf(log); return MinecraftStereo.IsSbsHalf ? "Set to side by side." : "Could not write StereoCraft's settings.";
            }
            return null;
        }
    }
}
