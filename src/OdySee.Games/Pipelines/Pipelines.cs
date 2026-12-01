using System.Diagnostics;
using System.Text;
using OdySee.Displays;
using OdySee.Games.Layer;
using OdySee.Games.Library;
using OdySee.Games.Profiles;
using OdySee.Hub;

namespace OdySee.Games.Pipelines
{
    /// <summary>Locations of third-party tools the user installed themselves (the hub redistributes none of them).</summary>
    public sealed class ToolSettings
    {
        /// <summary>Folder with the Geo-11 x64 files (d3d11.dll, d3dx.ini, …) from an official Geo-11 release.</summary>
        public string Geo11Dir { get; set; }
        /// <summary>Folder containing one sub-folder per game fix (each with ShaderFixes\, d3dx.ini …).</summary>
        public string Geo11FixLibrary { get; set; }
        /// <summary>Folder with ReShade64.dll from the official reshade.me installer/package.</summary>
        public string ReShadeDir { get; set; }
        /// <summary>Folder with .fx/.fxh shaders (Rendepth, SuperDepth3D, ReShade standard shaders).</summary>
        public string ReShadeShaderDir { get; set; }
        /// <summary>Optional folder with ReShade add-ons (*.addon64), e.g. an SR weaver add-on such as 3DGameBridge.</summary>
        public string ReShadeAddonDir { get; set; }
        /// <summary>SR DLL file patterns copied next to the game for Geo-11 when <see cref="CopySrDlls"/> is on.</summary>
        public List<string> SrDllPatterns { get; set; } = new() { "SimulatedReality*.dll" };
        public bool CopySrDlls { get; set; } = false;
        /// <summary>
        /// Weave with OdySee's own in-game layer (dxgi.dll proxy: Direct3D 11/12 weaving, live settings panel) instead of the
        /// third-party SRWeave / ReShade weaver add-ons. 64-bit games only; off = the previous behaviour.
        /// </summary>
        public bool UseOdySeeLayer { get; set; } = true;
    }

    public sealed class PipelineContext
    {
        public InstalledGame Game;
        public GameProfile Profile;
        public StereoMode Mode;
        public ToolSettings Tools;
        public SrRuntimeInfo SrRuntime;
        public Action<string> Log = _ => { };
        public string GameExe;            // resolved executable
        public string JournalRoot;        // tests can redirect
        public string Geo11TargetExe;     // set by Geo11Pipeline.Source: the exe Geo-11 is installed next to
        public string LoaderExe;          // set by Geo11Pipeline.Prepare: 3DMigoto Loader in the game folder (games that ignore DLLs next to them)
        public string InjectDll;          // set by Geo11Pipeline.Prepare: OdySee's weaver, loaded into the game process
    }

    public interface IStereoPipeline
    {
        StereoModeType Type { get; }
        string Description { get; }
        /// <summary>Returns human-readable blocking problems. Empty = ready.</summary>
        List<string> Check(PipelineContext c);
        /// <summary>Installs whatever the mode needs into the game folder. Returns the journal (null if nothing was installed).</summary>
        InstallJournal Prepare(PipelineContext c);
        /// <summary>Starts the game. Returns the process to wait for, or null if launched externally (e.g. by Samsung's service).</summary>
        Process Launch(PipelineContext c);
    }

    public static class GameExeResolver
    {
        public static string Resolve(InstalledGame g, GameProfile p)
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 5, MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true };
            if (p?.Match?.Exe != null)
                foreach (var e in p.Match.Exe)
                {
                    var hit = ProfileDatabase.FindExe(g.InstallDir, e);
                    if (hit != null) return hit;
                }
            var exes = Directory.Exists(g.InstallDir) ? Directory.EnumerateFiles(g.InstallDir, "*.exe", opts)
                .Where(f => !Regex(f, "unins|setup|redist|crash|vc_|dxsetup|launcherhelper|easyanticheat|benchmark") && !InSupportFolder(g.InstallDir, f)).ToList() : new List<string>();
            // an exe named like the game (Cities In Motion.exe) beats a store launch entry that is only a config tool (Config.exe)
            string Norm(string t) => new string((t ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
            string title = Norm(g.Title), folder = Norm(Path.GetFileName(g.InstallDir?.TrimEnd('\\', '/')));
            var named = exes.FirstOrDefault(f => { var n = Norm(Path.GetFileNameWithoutExtension(f)); return n.Length > 2 && (n == title || n == folder); });
            bool tool(string f) => Regex(f, "^(config|configuration|settings|setup|launcher|configtool)\\.exe$");
            if (g.LaunchExe != null && File.Exists(g.LaunchExe) && !(tool(g.LaunchExe) && named != null)) return g.LaunchExe;
            if (named != null) return named;
            // UE games: prefer *-Win64-Shipping.exe, else the biggest exe that isn't an installer/crash reporter
            // else the game folder's own exe first (the biggest there), then deeper ones
            return exes.FirstOrDefault(f => f.EndsWith("-Win64-Shipping.exe", StringComparison.OrdinalIgnoreCase))
                ?? exes.Where(f => !tool(f)).OrderBy(f => Depth(g.InstallDir, f)).ThenByDescending(f => new FileInfo(f).Length).FirstOrDefault();
        }
        /// <summary>Inside an installer / runtime folder (Redistributables, _CommonRedist, Installer, DirectX …): never the game.</summary>
        private static bool InSupportFolder(string root, string f)
        {
            var rel = Path.GetRelativePath(root ?? "", Path.GetDirectoryName(f) ?? "");
            return rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(seg => System.Text.RegularExpressions.Regex.IsMatch(seg,
                "^(_?commonredist|redist|redistributables?|installers?|install|setup|support|directx|dxsetup|vcredist|prereq(uisite)?s?|__installer|easyanticheat|battleye)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        }

        private static int Depth(string root, string f) => Path.GetRelativePath(root ?? "", Path.GetDirectoryName(f) ?? "").Split(Path.DirectorySeparatorChar).Count(x => x != ".");

        private static bool Regex(string f, string pat) => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), pat, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    /// <summary>Tiny INI editor that keeps comments/order and only touches the keys it is asked to set.</summary>
    public static class IniEditor
    {
        public static string Apply(string ini, Dictionary<string, Dictionary<string, string>> changes)
        {
            var lines = (ini ?? "").Replace("\r\n", "\n").Split('\n').ToList();
            foreach (var (sectionRaw, kv) in changes)
            {
                string section = sectionRaw.Trim('[', ']');
                int start = lines.FindIndex(l => l.Trim().Equals("[" + section + "]", StringComparison.OrdinalIgnoreCase));
                if (start < 0) { if (lines.Count > 0 && lines[^1] != "") lines.Add(""); lines.Add("[" + section + "]"); start = lines.Count - 1; }
                int end = lines.FindIndex(start + 1, l => l.TrimStart().StartsWith("["));
                if (end < 0) end = lines.Count;
                foreach (var (key, val) in kv)
                {
                    int idx = -1;
                    for (int i = start + 1; i < end; i++)
                    {
                        string t = lines[i].TrimStart(';', ' ', '\t');   // also re-enable commented-out keys
                        int eq = t.IndexOf('=');
                        if (eq > 0 && t.Substring(0, eq).Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) { idx = i; if (!lines[i].TrimStart().StartsWith(";")) break; }
                    }
                    string line = key + " = " + val;
                    if (idx >= 0)
                    {
                        // keep a trailing "; comment" on uncommented lines
                        string old = lines[idx]; int sc = old.TrimStart().StartsWith(";") ? -1 : old.IndexOf(';');
                        lines[idx] = sc > 0 ? line + " " + old.Substring(sc) : line;
                    }
                    else { lines.Insert(end, line); end++; }
                }
            }
            return string.Join("\r\n", lines);
        }
    }

    /// <summary>True geometry stereo: Geo-11 (3Dmigoto fork) weaving through the SR SDK inside the game.</summary>
    public sealed class Geo11Pipeline : IStereoPipeline
    {
        public StereoModeType Type => StereoModeType.Geo11;
        public string Description => "Geo-11 (3Dmigoto) true stereo, shown in 3D from inside the game (LeiaSR SDK)";

        /// <summary>
        /// The Geo-11 folder to install: the user's own folder if set (Tools: Geo-11 folder), otherwise the downloaded
        /// geo-11_SR package that matches the game (<see cref="Geo11Setup"/>). Null with a reason when nothing fits.
        /// </summary>
        public static (string dir, Geo11Setup.Kind kind, string unityVersion, string problem) Source(PipelineContext c)
        {
            if (!string.IsNullOrEmpty(c.Tools.Geo11Dir))
                return File.Exists(Path.Combine(c.Tools.Geo11Dir, "d3d11.dll")) ? (c.Tools.Geo11Dir, Geo11Setup.Kind.Unknown, null, null)
                    : (null, Geo11Setup.Kind.Unknown, null, "the Geo-11 folder set in Tools has no d3d11.dll");
            if (!Geo11Setup.IsDownloaded) return (null, Geo11Setup.Kind.Unknown, null, "Geo-11 is not set up yet: Games, Geo-11, Download (geo-11_SR)");
            if (c.GameExe == null) return (null, Geo11Setup.Kind.Unknown, null, null);
            var (kind, bits, uv, gameExe) = Geo11Setup.Detect(c.GameExe);
            c.Geo11TargetExe = gameExe;
            var dir = Geo11Setup.PackageDir(kind, bits);
            if (dir == null)
                return (null, kind, uv, kind switch
                {
                    Geo11Setup.Kind.Dx9 => "DirectX 9 game: dgVoodoo2 is missing from the package",
                    Geo11Setup.Kind.Ue4 => "32-bit Unreal Engine game: not supported by the UE4 fix",
                    Geo11Setup.Kind.Ue5 => "Unreal Engine 5 game: the Geo-11 UE fix covers Unreal Engine 4 only",
                    Geo11Setup.Kind.Other => "not a DirectX 11 game (Geo-11 needs DirectX 11, or DirectX 9 via geo-11_SR's installer)",
                    _ => "no Geo-11 package for this game",
                });
            return (dir, kind, uv, null);
        }

        /// <summary>The game's own DLL folders the game loads dxgi.dll from instead of the exe folder (relative to it).</summary>
        public static IEnumerable<string> WeaverSubdirs(string gameDir)
        {
            foreach (var sub in new[] { "bin64", Path.Combine("bin64", "cef") })
                if (Directory.Exists(Path.Combine(gameDir, sub))) yield return sub;
        }

        /// <summary>A small proxy DLL that forwards to the GW2 add-on loader (it names addonLoader.dll inside).</summary>
        private static bool IsAddonLoaderProxy(string file)
        {
            try
            {
                var fi = new FileInfo(file); if (fi.Length > 512 * 1024) return false;
                var b = File.ReadAllBytes(file); var needle = System.Text.Encoding.ASCII.GetBytes("addonLoader");
                for (int i = 0; i + needle.Length <= b.Length; i++)
                {
                    int k = 0; while (k < needle.Length && b[i + k] == needle[k]) k++;
                    if (k == needle.Length) return true;
                }
            }
            catch { }
            return false;
        }

        public List<string> Check(PipelineContext c)
        {
            var p = new List<string>();
            var (srcDir, kind, uv, problem) = Source(c);
            if (problem != null) p.Add(problem);
            if (kind == Geo11Setup.Kind.Unity && Geo11Setup.UnityIncludeFor(uv) == null)
                p.Add("Unity version " + (uv ?? "unknown") + ": not covered by the Unity Universal Fix (needs Unity 5 or newer)");
            if (c.SrRuntime == null) p.Add("No LeiaSR runtime found (Samsung: install via the Odyssey 3D Hub; Acer: SpatialLabs platform)");
            if (c.Mode.Fix != null && (c.Tools.Geo11FixLibrary == null || !Directory.Exists(Path.Combine(c.Tools.Geo11FixLibrary, c.Mode.Fix))))
                p.Add($"Fix '{c.Mode.Fix}' not found in the Geo-11 fix library");
            if (c.GameExe == null) p.Add("Game executable not found");
            else if (OdySee.Games.Library.XboxScanner.Protected(c.GameExe)) p.Add("The game is in the protected Xbox app folder: no 3D layer can be placed next to it");
            else if (OdySee.Games.Compatibility.AntiCheat.Detect(c.GameExe) is string ac && OdySee.Games.Compatibility.AntiCheat.BlocksDlls(ac) && !OdySee.Games.Compatibility.StoryMode.Applies(c.GameExe))
                p.Add(ac + " blocks DLLs in the game folder: the game would not start with a 3D layer (and it is a risk for online accounts). Use 3D Conversion");
            return p;
        }

        public InstallJournal Prepare(PipelineContext c)
        {
            // GTA V with the downloaded GTA V fix: that recipe instead of the generic package (its own geo-11, shader fixes, SR output)
            if (GameInjector.Needed(c.GameExe) && GtaFix.Available) return PrepareGtaFix(c);
            var (srcDir, kind, uv, problem) = Source(c);
            string gameDir = Path.GetDirectoryName(c.Geo11TargetExe ?? c.GameExe); // Unreal: next to the shipping exe, not the launcher stub
            if (srcDir == null) throw new InvalidOperationException(problem ?? "Geo-11 not available");
            // other mods' API wrappers (addon loaders, ReShade, overlays) are set aside while 3D runs and put back afterwards
            var setAside = Directory.EnumerateFiles(srcDir).Select(Path.GetFileName)
                .Where(n => n.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(gameDir, n))).ToList();
            if (setAside.Count > 0) c.Log("your own " + string.Join(", ", setAside) + " (another mod) is set aside while 3D runs and restored afterwards; those mods are off during the session");
            var j = InstallJournal.Begin(c.Game.Key, "geo11", c.JournalRoot);
            GameRunner.StoryModePrepare(j, c);
            // OdySee's own in-game layer replaces the package's SRWeave (same role: a dxgi.dll proxy that weaves Geo-11's SBS)
            string layerDll = LayerFor(c, c.Geo11TargetExe ?? c.GameExe);
            bool noDxgi = GameInjector.NoDxgiProxy(c.Geo11TargetExe ?? c.GameExe);   // Planet Zoo: any dxgi.dll next to it ends the game at once
            try
            {
                foreach (var f in Directory.EnumerateFiles(srcDir))
                {
                    string name = Path.GetFileName(f);
                    if (name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || name.Contains("Loader", StringComparison.OrdinalIgnoreCase) || Geo11Setup.SkipFile(name)) continue;
                    if ((layerDll != null || noDxgi) && (name.Equals("dxgi.dll", StringComparison.OrdinalIgnoreCase) || name.Equals("SRWeave.ini", StringComparison.OrdinalIgnoreCase))) continue;
                    j.PlaceFile(f, Path.Combine(gameDir, name));
                }
                if (layerDll != null && noDxgi)
                {
                    // loaded into the running game instead (it hooks DXGI from inside); Geo-11's d3d11.dll stays next to the exe
                    string injected = Path.Combine(gameDir, "OdySeeLayer.dll");
                    j.PlaceFile(layerDll, injected);
                    j.WriteText(Path.Combine(gameDir, OdySeeLayer.IniName), OdySeeLayer.LocalIni());
                    c.InjectDll = injected;
                    c.Log("OdySee in-game layer placed: loaded into the game once it runs (" + Path.GetFileName(c.Geo11TargetExe ?? c.GameExe) + " ends at once with a dxgi.dll next to it)");
                }
                else if (layerDll != null)
                {
                    j.PlaceFile(layerDll, Path.Combine(gameDir, OdySeeLayer.DllName));
                    j.WriteText(Path.Combine(gameDir, OdySeeLayer.IniName), OdySeeLayer.LocalIni());
                    c.Log("OdySee in-game layer placed (shows Geo-11's picture in 3D from inside the game; settings panel: see the Games page)");
                }
                else if (noDxgi) c.Log("Geo-11 without the SR weaver: " + Path.GetFileName(c.Geo11TargetExe ?? c.GameExe) + " ends at once with a dxgi.dll next to it, and OdySee's own layer (which can be loaded into the game) is off");
                foreach (var d in Directory.EnumerateDirectories(srcDir))
                    j.PlaceDirectory(d, Path.Combine(gameDir, Path.GetFileName(d)));
                if (kind == Geo11Setup.Kind.Unity)
                {
                    // enable the Universal Fix include that matches the game's Unity version (what UnitySwitch.ps1 does)
                    string ini = Path.Combine(gameDir, "d3dx.ini"), inc = Geo11Setup.UnityIncludeFor(uv);
                    if (inc != null && File.Exists(ini)) { j.WriteText(ini, Geo11Setup.ApplyUnityInclude(File.ReadAllText(ini), inc)); c.Log($"Geo-11: Unity {uv} → ShaderFixes\\{inc}"); }
                }
                if (kind == Geo11Setup.Kind.Dx9)
                {
                    // DirectX 9: dgVoodoo2 turns it into D3D11 for geo-11
                    int bits = Geo11Setup.ExeBits(c.Geo11TargetExe ?? c.GameExe);
                    j.PlaceFile(Geo11Setup.DgVoodooDll(bits), Path.Combine(gameDir, "D3D9.dll"));
                    string conf = Path.Combine(gameDir, "dgVoodoo.conf");
                    if (!File.Exists(conf)) j.WriteText(conf, Geo11Setup.DgVoodooConf);
                    c.Log("Geo-11: DirectX 9 through dgVoodoo2 2.79.1 (D3D11 output, desktop resolution, 4 GB VRAM)");
                }
                if (kind == Geo11Setup.Kind.Ue4 && (c.Mode.Args ?? "").IndexOf("-dx11", StringComparison.OrdinalIgnoreCase) < 0)
                    c.Mode.Args = ((c.Mode.Args ?? "") + " -dx11").Trim(); // the UE4 Universal Fix needs DirectX 11
                if (kind != Geo11Setup.Kind.Unknown) c.Log($"Geo-11 package: {Path.GetFileName(Path.GetDirectoryName(srcDir)) ?? ""}\\{Path.GetFileName(srcDir)} ({kind})");
                if (c.Mode.Fix != null)
                {
                    j.PlaceDirectory(Path.Combine(c.Tools.Geo11FixLibrary, c.Mode.Fix), gameDir);
                    c.Log("Geo-11 fix applied: " + c.Mode.Fix);
                }
                // no hunting overlay: the generic DirectX 11 package ships hunting=1, which draws 3DMigoto's green shader-hunting
                // text over the game (Guild Wars 2). A profile's own IniOverrides below can still turn it back on
                string huntIni = Path.Combine(gameDir, "d3dx.ini");
                if (File.Exists(huntIni)) j.WriteText(huntIni, IniEditor.Apply(File.ReadAllText(huntIni), new() { ["Hunting"] = new() { ["hunting"] = "0" } }));
                if (c.Mode.IniOverrides?.Count > 0)
                {
                    string ini = Path.Combine(gameDir, "d3dx.ini");
                    j.WriteText(ini, IniEditor.Apply(File.Exists(ini) ? File.ReadAllText(ini) : "", c.Mode.IniOverrides));
                }
                // live depth / convergence from OdySee's 3D panel: Geo-11 key bindings on F13-F22 (keys no keyboard has), and
                // Geo-11 reacting to keys while the panel (not the game) has the focus
                string dmIni = Path.Combine(gameDir, "d3dxdm.ini"), dmDir = Path.Combine(gameDir, "ShaderFixesDM");
                if (File.Exists(dmIni) && Directory.Exists(dmDir))
                {
                    j.WriteText(Path.Combine(dmDir, Geo11Keys.IniDir, Geo11Keys.IniName), Geo11Keys.Ini);   // own folder: include_recursive, no duplicate "include"
                    j.WriteText(dmIni, Geo11Keys.AddInclude(File.ReadAllText(dmIni)));
                    string mainIni = Path.Combine(gameDir, "d3dx.ini");
                    if (File.Exists(mainIni))
                        j.WriteText(mainIni, IniEditor.Apply(File.ReadAllText(mainIni), new() { ["System"] = new() { ["check_foreground_window"] = "0" } }));
                    c.Log("Geo-11: depth and convergence can be changed from OdySee's 3D panel");
                }
                if (c.Tools.CopySrDlls && c.SrRuntime != null)
                    foreach (var pat in c.Tools.SrDllPatterns)
                        foreach (var f in Directory.EnumerateFiles(c.SrRuntime.BinDir, pat))
                            j.PlaceFile(f, Path.Combine(gameDir, Path.GetFileName(f)));
                // mod loaders that load the system dxgi.dll themselves (GW2 addon loader's d3d9_wrapper) bypass the SR weaver's
                // dxgi proxy: no weaving, the lens never switches. Off for the session, back afterwards.
                string loaderDll = Path.Combine(gameDir, "addonLoader.dll");
                if (File.Exists(loaderDll))
                {
                    j.SetAside(loaderDll);
                    c.Log("addonLoader.dll (add-on loader: arcdps, gw2radial, …) set aside for the session: it bypasses the 3D weaver");
                    // its proxy DLLs elsewhere in the game (GW2: bin64\cef\dxgi.dll) would call into the missing loader and crash the game
                    foreach (var sub in new[] { "bin64", Path.Combine("bin64", "cef"), "bin" })
                        foreach (var n in new[] { "dxgi.dll", "d3d11.dll", "d3d9.dll" })
                        {
                            string f = Path.Combine(gameDir, sub, n);
                            if (File.Exists(f) && IsAddonLoaderProxy(f)) { j.SetAside(f); c.Log(Path.Combine(sub, n) + " (add-on loader proxy) set aside for the session"); }
                        }
                }
                // Games that load dxgi.dll only from their own DLL folders and System32 (Guild Wars 2: bin64 and bin64\cef) never
                // pick up the weaver next to the exe. Put the SR weaver (SRWeave dxgi proxy + its ini) there too, so the game's own
                // swap chain is woven in the game.
                string weaver = Path.Combine(srcDir, "dxgi.dll"), weaverIni = Path.Combine(srcDir, "SRWeave.ini");
                if (layerDll != null)
                    foreach (var sub in WeaverSubdirs(gameDir))
                    {
                        j.PlaceFile(layerDll, Path.Combine(gameDir, sub, OdySeeLayer.DllName));
                        j.WriteText(Path.Combine(gameDir, sub, OdySeeLayer.IniName), OdySeeLayer.LocalIni());
                        c.Log("OdySee in-game layer also placed in " + sub + " (the game loads dxgi.dll from there)");
                    }
                else if (File.Exists(weaver))
                    foreach (var sub in WeaverSubdirs(gameDir))
                    {
                        j.PlaceFile(weaver, Path.Combine(gameDir, sub, "dxgi.dll"));
                        if (File.Exists(weaverIni)) j.PlaceFile(weaverIni, Path.Combine(gameDir, sub, "SRWeave.ini"));
                        c.Log("SR weaver also placed in " + sub + " (the game loads dxgi.dll from there)");
                    }
                // games that load d3d11.dll / dxgi.dll only from System32 (GTA V): the files next to the game are never loaded.
                // Geo-11 goes in through the 3DMigoto Loader (hook mode), OdySee's weaver is loaded into the game process.
                if (GameInjector.Needed(c.Geo11TargetExe ?? c.GameExe))
                {
                    string target = Path.GetFileName(c.Geo11TargetExe ?? c.GameExe);
                    string loader = GameInjector.LoaderFor(srcDir, Geo11Setup.ExeBits(c.Geo11TargetExe ?? c.GameExe));
                    string mainIni = Path.Combine(gameDir, "d3dx.ini");
                    if (loader != null && File.Exists(mainIni))
                    {
                        string placed = Path.Combine(gameDir, "3DMigoto Loader.exe");
                        j.PlaceFile(loader, placed);
                        j.WriteText(mainIni, IniEditor.Apply(File.ReadAllText(mainIni), new()
                        {
                            ["Loader"] = new() { ["target"] = target, ["module"] = "d3d11.dll", ["delay"] = "20" },
                            // skip_dxgi_factory: in hook mode Geo-11 would catch every swap chain of the process and end the game
                            // ("FATAL: Unsupported DirectX Version") when an overlay creates a Direct3D 12 one (GTA V after the
                            // loading screen). The game's own swap chain comes through D3D11CreateDeviceAndSwapChain, hooked anyway.
                            ["System"] = new() { ["hook"] = "recommended skip_dxgi_factory" },
                        }));
                        c.LoaderExe = placed;
                        c.Log($"Geo-11: {target} loads Direct3D only from Windows, so Geo-11 is loaded into the game (3DMigoto Loader, hook mode)");
                    }
                    else c.Log("Geo-11: the 3DMigoto Loader is missing from the package: Geo-11 cannot reach this game");
                    // GTA V's own stereo option on and exclusive full screen for this session (put back afterwards)
                    string od = OdySee.Displays.OdysseyMode.Device();
                    var (mw, mh, mhz) = OdySee.Displays.OdysseyMode.Mode(od);
                    var (ma, mo) = OdySee.Displays.OdysseyMode.OutputIndex(od);
                    foreach (var sx in GtaSettings.Files())
                    {
                        string before = File.ReadAllText(sx);
                        string after = GtaSettings.ForStereoSession(before, mw > 0 ? mw : -1, mh > 0 ? mh : -1, mhz, ma, mo);
                        if (after != before) { j.WriteText(sx, after); c.Log($"GTA V: stereo option on, exclusive full screen{(mw > 0 ? $", {mw}×{mh} {mhz} Hz" : "")} for this session ({Path.GetFileName(Path.GetDirectoryName(sx))}\\settings.xml, put back afterwards)"); }
                    }
                    if (layerDll != null)
                    {
                        string injected = Path.Combine(gameDir, "OdySeeLayer.dll");
                        j.PlaceFile(layerDll, injected);
                        c.InjectDll = injected;
                    }
                }
                c.Log($"Geo-11 installed into {gameDir} ({j.Entries.Count} changes, journal kept for restore)");
                return j;
            }
            catch { j.Restore(); throw; }
        }

        /// <summary>GTA V: 3DJ's fix + Acer's SpatialLabs geo-11 (see GtaFix), BattlEye off, the game's settings for the session.</summary>
        private InstallJournal PrepareGtaFix(PipelineContext c)
        {
            string gameDir = Path.GetDirectoryName(c.GameExe);
            var j = InstallJournal.Begin(c.Game.Key, "geo11", c.JournalRoot);
            try
            {
                GameRunner.StoryModePrepare(j, c);
                // other API wrappers in the folder (an old geo-11, ReShade) are set aside for the session
                foreach (var n in new[] { "dxgi.dll", "d3d9.dll", "d3d10.dll", "dinput8.dll" })
                    if (File.Exists(Path.Combine(gameDir, n))) { j.SetAside(Path.Combine(gameDir, n)); c.Log("your own " + n + " is set aside while 3D runs"); }
                c.LoaderExe = GtaFix.Install(j, gameDir, c.Log);
                // Rockstar's new Social Club overlay (-scEnableOverlayV3, added by the launcher since November 2026) draws with
                // Direct3D 12; beside geo-11 its hook fails and GTA V waits on "Initialisierung" forever (refusing Direct3D 12
                // altogether stalls it even earlier: Social Club must report ready). OdySee's layer goes into the game only to remove
                // that switch from the command line before Social Club reads it, so the older Direct3D 11 overlay is used. No weaving:
                // the SpatialLabs build weaves itself.
                c.InjectDll = null;
                if (OdySee.Games.Layer.OdySeeLayer.DllPath is string layer && File.Exists(layer))
                {
                    string injected = Path.Combine(gameDir, "OdySeeLayer.dll");
                    j.PlaceFile(layer, injected);
                    j.WriteText(Path.Combine(gameDir, OdySee.Games.Layer.OdySeeLayer.IniName), "[Layer]\r\nweave=0\r\nblock_d3d12=0\r\nstrip_overlay_v3=1\r\nlog=1\r\n");
                    c.InjectDll = injected;
                    c.Log("GTA V: Rockstar's new Direct3D 12 overlay is switched back to the older Direct3D 11 one for this session (the new one stalls the loading screen beside geo-11)");
                }
                string od = OdySee.Displays.OdysseyMode.Device();
                var (mw, mh, mhz) = OdySee.Displays.OdysseyMode.Mode(od);
                var (ma, mo) = OdySee.Displays.OdysseyMode.OutputIndex(od);
                foreach (var sx in GtaSettings.Files())
                {
                    string before = File.ReadAllText(sx);
                    string after = GtaFix.Settings(before, mw > 0 ? mw : -1, mh > 0 ? mh : -1, mhz, ma, mo);
                    if (after != before) { j.WriteText(sx, after); c.Log($"GTA V: DirectX 11, Stereo 3D on, TXAA off, exclusive full screen, Post-FX High, no depth of field, shadow distance 0{(mw > 0 ? $", {mw}×{mh} {mhz} Hz" : "")} for this session ({Path.GetFileName(Path.GetDirectoryName(sx))}\\settings.xml, put back afterwards)"); }
                }
                c.Log($"Geo-11 installed into {gameDir} ({j.Entries.Count} changes, journal kept for restore)");
                return j;
            }
            catch { j.Restore(); throw; }
        }

        public Process Launch(PipelineContext c)
        {
            if (c.LoaderExe != null) GameInjector.StartLoader(c.LoaderExe, c.Log);
            if (c.InjectDll != null) GameInjector.InjectWhenRunning(Path.GetFileNameWithoutExtension(c.Geo11TargetExe ?? c.GameExe), c.InjectDll, c.Log);
            return GameRunner.StartWithSrPath(c);
        }

        /// <summary>The OdySee layer dll to place for this game, or null (turned off, not in this build, or a 32-bit game).</summary>
        internal static string LayerFor(PipelineContext c, string exe)
        {
            if (c.Tools?.UseOdySeeLayer != true || OdySeeLayer.DllPath == null || exe == null) return null;
            return Geo11Setup.ExeBits(exe) == 64 ? OdySeeLayer.DllPath : null;
        }
    }

    /// <summary>Depth-based 3D: ReShade + a depth→SBS shader (Rendepth / SuperDepth3D) + an SR weaver add-on.</summary>
    public sealed class ReShadePipeline : IStereoPipeline
    {
        public StereoModeType Type => StereoModeType.ReshadeDepth;
        public string Description => "ReShade depth 3D (Rendepth/SuperDepth3D) + SR weaver add-on";

        public List<string> Check(PipelineContext c)
        {
            var p = new List<string>();
            if (string.IsNullOrEmpty(c.Tools.ReShadeDir) || !File.Exists(Path.Combine(c.Tools.ReShadeDir, "ReShade64.dll")))
                p.Add("ReShade not configured: set Settings → Game library → ReShade folder (must contain ReShade64.dll from reshade.me)");
            if (string.IsNullOrEmpty(c.Tools.ReShadeShaderDir) || !Directory.Exists(c.Tools.ReShadeShaderDir))
                p.Add("ReShade shader folder not configured");
            else if (c.Mode.Shader != null && !File.Exists(Path.Combine(c.Tools.ReShadeShaderDir, c.Mode.Shader)))
                p.Add($"Shader {c.Mode.Shader} not found in the shader folder");
            if (UsesLayer(c)) { }   // OdySee's layer weaves ReShade's side-by-side output: no weaver add-on needed
            else if (string.IsNullOrEmpty(c.Tools.ReShadeAddonDir) || !Directory.EnumerateFiles(c.Tools.ReShadeAddonDir, "*.addon64").Any())
                p.Add("No ReShade SR weaver add-on configured: the game will show plain SBS (fine for testing, not woven for the lens)");
            if (c.GameExe == null) p.Add("Game executable not found");
            else if (OdySee.Games.Library.XboxScanner.Protected(c.GameExe)) p.Add("The game is in the protected Xbox app folder: no 3D layer can be placed next to it");
            else if (OdySee.Games.Compatibility.AntiCheat.Detect(c.GameExe) is string ac && OdySee.Games.Compatibility.AntiCheat.BlocksDlls(ac) && !OdySee.Games.Compatibility.StoryMode.Applies(c.GameExe))
                p.Add(ac + " blocks DLLs in the game folder: the game would not start with a 3D layer (and it is a risk for online accounts). Use 3D Conversion");
            return p;
        }

        public InstallJournal Prepare(PipelineContext c)
        {
            string gameDir = Path.GetDirectoryName(c.GameExe);
            var j = InstallJournal.Begin(c.Game.Key, "reshade-depth", c.JournalRoot);
            GameRunner.StoryModePrepare(j, c);
            try
            {
                string proxy = c.Mode.ProxyDll ?? "dxgi.dll";
                if (UsesLayer(c))
                {
                    // the layer is dxgi.dll and loads ReShade behind it: ReShade's effects (depth -> SBS) run first, then the
                    // layer weaves the result and shows the shader's settings in the in-game panel
                    j.PlaceFile(Path.Combine(c.Tools.ReShadeDir, "ReShade64.dll"), Path.Combine(gameDir, "ReShade64.dll"));
                    j.PlaceFile(Geo11Pipeline.LayerFor(c, c.GameExe), Path.Combine(gameDir, OdySeeLayer.DllName));
                    j.WriteText(Path.Combine(gameDir, OdySeeLayer.IniName), OdySeeLayer.LocalIni("ReShade64.dll", c.Mode.Shader ?? "Rendepth.fx"));
                    c.Log("OdySee in-game layer placed in front of ReShade (SR weaver add-ons are not needed and stay out)");
                }
                else
                {
                    j.PlaceFile(Path.Combine(c.Tools.ReShadeDir, "ReShade64.dll"), Path.Combine(gameDir, proxy));
                    if (!string.IsNullOrEmpty(c.Tools.ReShadeAddonDir))
                        foreach (var a in Directory.EnumerateFiles(c.Tools.ReShadeAddonDir, "*.addon64"))
                            j.PlaceFile(a, Path.Combine(gameDir, Path.GetFileName(a)));
                }
                string technique = c.Mode.Technique ?? (Path.GetFileNameWithoutExtension(c.Mode.Shader ?? "Rendepth.fx") + "@" + (c.Mode.Shader ?? "Rendepth.fx"));
                var preset = new StringBuilder();
                preset.AppendLine("Techniques=" + technique).AppendLine("TechniqueSorting=" + technique).AppendLine();
                if (c.Mode.Preset?.Count > 0)
                {
                    preset.AppendLine("[" + (c.Mode.Shader ?? "Rendepth.fx") + "]");
                    foreach (var (k, v) in c.Mode.Preset) preset.AppendLine(k + "=" + v);
                }
                j.WriteText(Path.Combine(gameDir, "OdySee-ReShadePreset.ini"), preset.ToString());
                string iniPath = Path.Combine(gameDir, "ReShade.ini");
                var ini = IniEditor.Apply(File.Exists(iniPath) ? File.ReadAllText(iniPath) : "", new()
                {
                    ["GENERAL"] = new()
                    {
                        ["EffectSearchPaths"] = c.Tools.ReShadeShaderDir + @"\**",
                        ["TextureSearchPaths"] = c.Tools.ReShadeShaderDir + @"\**",
                        ["PresetPath"] = @".\OdySee-ReShadePreset.ini",
                        ["PerformanceMode"] = "1",
                    },
                    ["OVERLAY"] = new() { ["TutorialProgress"] = "4" },
                });
                j.WriteText(iniPath, ini);
                c.Log($"ReShade ({(UsesLayer(c) ? "ReShade64.dll behind the OdySee layer" : proxy)}) + {technique} installed into {gameDir}");
                return j;
            }
            catch { j.Restore(); throw; }
        }

        /// <summary>The layer fronts ReShade only where ReShade would be dxgi.dll anyway (Direct3D 10/11/12), 64-bit.</summary>
        private static bool UsesLayer(PipelineContext c) =>
            string.Equals(c.Mode.ProxyDll ?? "dxgi.dll", "dxgi.dll", StringComparison.OrdinalIgnoreCase) && Geo11Pipeline.LayerFor(c, c.GameExe) != null;

        public Process Launch(PipelineContext c) => GameRunner.StartWithSrPath(c);
    }

    /// <summary>Hands the launch to Samsung's own service (UEVR-based titles from Samsung's GameInfo DB).</summary>
    public sealed class SamsungHubPipeline : IStereoPipeline
    {
        public StereoModeType Type => StereoModeType.SamsungHub;
        public string Description => "Samsung Odyssey 3D Hub launcher (UEVR), via \\\\.\\pipe\\Odyssey3DHubPipe";

        public List<string> Check(PipelineContext c)
        {
            var p = new List<string>();
            if (!Process.GetProcessesByName("Odyssey3DHubService").Any()) p.Add("Samsung Odyssey3DHubService is not running");
            if (c.GameExe == null) p.Add("Game executable not found");
            return p;
        }

        public InstallJournal Prepare(PipelineContext c) => null;

        public Process Launch(PipelineContext c)
        {
            using var pipe = new HubPipeClient(2000);
            pipe.LaunchGame(c.Profile?.Title ?? c.Game.Title, c.GameExe, c.Mode.Tier ?? "Normal",
                string.IsNullOrEmpty(c.Mode.Args) ? null : c.Mode.Args.Split(' '));
            c.Log("sent OH/1/1 launch request to Samsung's service");
            Thread.Sleep(500);
            return null; // the service owns the process; GameRunner watches for the exe by name
        }
    }

    public static class GameRunner
    {
        /// <summary>
        /// What to start for a game exe: Rockstar games refuse to start on their own ("start through the Rockstar launcher") and
        /// ship a small Play….exe next to the game (PlayGTAV.exe, PlayRDR2.exe) that goes through the launcher; that one is
        /// started while the stereo layer stays next to the game exe and the session follows the game exe by name.
        /// </summary>
        public static string StartExe(string gameExe)
        {
            try
            {
                string dir = Path.GetDirectoryName(gameExe), name = Path.GetFileName(gameExe);
                if (name.StartsWith("Play", StringComparison.OrdinalIgnoreCase)) return gameExe;
                var play = Directory.EnumerateFiles(dir, "Play*.exe").FirstOrDefault(p => !string.Equals(p, gameExe, StringComparison.OrdinalIgnoreCase));
                bool rockstar = File.Exists(Path.Combine(dir, "PlayGTAV.exe")) || File.Exists(Path.Combine(dir, "PlayRDR2.exe")) || name.StartsWith("GTA", StringComparison.OrdinalIgnoreCase) || name.StartsWith("RDR", StringComparison.OrdinalIgnoreCase);
                if (play != null && rockstar) return play;
            }
            catch { }
            return gameExe;
        }

        /// <summary>
        /// GTA V under BattlEye: -nobattleye in commandline.txt for this session (put back on restore), so BattlEye does not block the
        /// 3D layer. Story Mode only while 3D runs; GTA Online works again once the session has ended.
        /// </summary>
        public static void StoryModePrepare(InstallJournal j, PipelineContext c)
        {
            FrontierBorderless(j, c);
            StoryModeArgs(j, c);
        }

        /// <summary>
        /// Frontier games (Planet Zoo, Planet Coaster) in exclusive full screen hide every other window, OdySee's Ctrl+Alt+O panel
        /// too: borderless for the session (Graphics.config.xml, put back afterwards). The weave works the same on the borderless window.
        /// </summary>
        private static void FrontierBorderless(InstallJournal j, PipelineContext c)
        {
            try
            {
                if (c.GameExe == null || c.Game?.Title == null) return;
                string cfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Frontier Developments", c.Game.Title, "Config_Local", "Graphics.config.xml");
                if (!File.Exists(cfg)) return;
                string xml = File.ReadAllText(cfg);
                if (!xml.Contains("<ScreenMode>Fullscreen</ScreenMode>")) return;
                j.WriteText(cfg, xml.Replace("<ScreenMode>Fullscreen</ScreenMode>", "<ScreenMode>Borderless</ScreenMode>"));
                c.Log(c.Game.Title + ": borderless instead of exclusive full screen for this session (so OdySee's panel can show over it; put back afterwards)");
            }
            catch (Exception ex) { c.Log("borderless setting not changed: " + ex.Message); }
        }

        private static void StoryModeArgs(InstallJournal j, PipelineContext c)
        {
            if (c.GameExe == null || !OdySee.Games.Compatibility.StoryMode.Applies(c.GameExe)) return;
            string file = Path.Combine(Path.GetDirectoryName(c.GameExe), "commandline.txt");
            string text = File.Exists(file) ? File.ReadAllText(file) : "";
            if (!text.Contains(OdySee.Games.Compatibility.StoryMode.Arg, StringComparison.OrdinalIgnoreCase))
                j.WriteText(file, (text.TrimEnd().Length > 0 ? text.TrimEnd() + "\r\n" : "") + OdySee.Games.Compatibility.StoryMode.Arg + "\r\n");
            // the Rockstar Games Launcher also reads args.txt in the game folder (it passes "@args.txt"): there too, for the session
            string argsFile = Path.Combine(Path.GetDirectoryName(c.GameExe), "args.txt");
            string argsText = File.Exists(argsFile) ? File.ReadAllText(argsFile) : "";
            if (!argsText.Contains(OdySee.Games.Compatibility.StoryMode.Arg, StringComparison.OrdinalIgnoreCase))
                j.WriteText(argsFile, (argsText.TrimEnd().Length > 0 ? argsText.TrimEnd() + "\r\n" : "") + OdySee.Games.Compatibility.StoryMode.Arg + "\r\n");
            c.Log("BattlEye off for this session: Story Mode only (GTA Online needs BattlEye; it is back on after the session)");
        }

        /// <summary>Starts the exe directly, with the SR runtime bin dir prepended to PATH so injected stereo DLLs find the SR SDK.</summary>
        /// <summary>Steam's exe from the registry (HKCU\Software\Valve\Steam SteamExe); null when not found.</summary>
        private static string SteamExePath()
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                string p = (k?.GetValue("SteamExe") as string)?.Replace('/', '\\');
                return p != null && File.Exists(p) ? p : null;
            }
            catch { return null; }
        }

        public static Process StartWithSrPath(PipelineContext c)
        {
            if (c.Game.LaunchUri != null)
            {
                // Xbox app games start through their app link (the SR runtime's bin is on the system PATH); the session then
                // follows the game exe by name
                c.Log("starting " + c.Game.LaunchUri + " (it starts " + Path.GetFileName(c.GameExe) + ")");
                Process.Start(new ProcessStartInfo(c.Game.LaunchUri) { UseShellExecute = true })?.Dispose();
                return null;
            }
            GtaSettings.FitToOdyssey(c);   // GTA V: the Odyssey's resolution and output, else SR refuses the picture
            if (c.Game.Store == GameStore.Steam && !string.IsNullOrEmpty(c.Game.StoreId) && c.Game.StoreId.All(char.IsDigit) && StartExe(c.GameExe) != c.GameExe)
            {
                // Rockstar games bought on Steam: only a start by Steam itself counts as the Steam purchase. Started by OdySee
                // (PlayGTAV.exe, even with Steam's environment and the same -useSteam -steamAppId arguments) the game says it is
                // not activated. steam://rungameid alone lets the launcher start the BattlEye launcher (it does not read
                // commandline.txt for that). So: steam://run with the arguments, exactly like Steam's own launch options
                // (Steam may ask once whether to start the game with them). The SR runtime's bin is on the system PATH.
                string steamArgs = c.Mode.Args ?? "";
                if (OdySee.Games.Compatibility.StoryMode.Applies(c.GameExe) && !steamArgs.Contains(OdySee.Games.Compatibility.StoryMode.Arg)) steamArgs = (steamArgs + " " + OdySee.Games.Compatibility.StoryMode.Arg).Trim();
                // Started as "steam.exe -applaunch <id> <args>" Steam passes the arguments on without asking; a steam://run link
                // with arguments makes Steam ask the player first ("start the game with custom arguments?").
                string steamExe = SteamExePath();
                if (steamExe != null)
                {
                    c.Log("starting " + Path.GetFileName(c.GameExe) + " through Steam (steam.exe -applaunch " + c.Game.StoreId + (steamArgs.Length > 0 ? " " + steamArgs : "") + "; only Steam's own start counts as the Steam purchase)");
                    Process.Start(new ProcessStartInfo(steamExe, "-applaunch " + c.Game.StoreId + (steamArgs.Length > 0 ? " " + steamArgs : "")) { UseShellExecute = false })?.Dispose();
                    return null;
                }
                string uri = "steam://run/" + c.Game.StoreId + (steamArgs.Length > 0 ? "//" + Uri.EscapeDataString(steamArgs) + "/" : "");
                c.Log("starting " + uri + " through Steam (only Steam's own start counts as the Steam purchase; it starts " + Path.GetFileName(c.GameExe) + ")");
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
                return null;
            }
            string args = c.Mode.Args ?? "";
            if (OdySee.Games.Compatibility.StoryMode.Applies(c.GameExe) && !args.Contains(OdySee.Games.Compatibility.StoryMode.Arg)) args = (args + " " + OdySee.Games.Compatibility.StoryMode.Arg).Trim();   // as the launcher's "BattlEye off"
            var psi = new ProcessStartInfo(StartExe(c.GameExe), args)
            {
                WorkingDirectory = Path.GetDirectoryName(c.GameExe),
                UseShellExecute = false,
            };
            if (c.SrRuntime != null) psi.Environment["PATH"] = c.SrRuntime.BinDir + ";" + Environment.GetEnvironmentVariable("PATH");
            if (c.Game.Store == GameStore.Steam && c.Game.StoreId != null)
            {
                // the environment Steam gives a game it starts: without it the Rockstar Games Launcher logs "Steam not detected as
                // parent process", starts GTA5.exe without -useSteam -steamAppId and the game says it is not activated
                psi.Environment["SteamAppId"] = c.Game.StoreId;
                psi.Environment["SteamGameId"] = c.Game.StoreId;
                psi.Environment["SteamOverlayGameId"] = c.Game.StoreId;
                psi.Environment["SteamClientLaunch"] = "1";
                psi.Environment["SteamEnv"] = "1";
                try
                {
                    using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                    if (k?.GetValue("SteamPath") is string sp) psi.Environment["SteamPath"] = sp.Replace('/', '\\');
                }
                catch { }
            }
            if (OldDpiUnaware(c.GameExe))
            {
                // old 32-bit games know nothing of display scaling: at 150 % Windows hands RollerCoaster Tycoon 3 a 1280x960 "screen"
                // and puts its picture into a corner (also under wiz3D / dgVoodoo). For this start only, as if the player had ticked
                // "high DPI: application" in its compatibility settings (nothing is written to the registry).
                string layers = Environment.GetEnvironmentVariable("__COMPAT_LAYER");
                psi.Environment["__COMPAT_LAYER"] = string.IsNullOrWhiteSpace(layers) ? "HighDpiAware" : layers + " HighDpiAware";
                c.Log(Path.GetFileName(c.GameExe) + ": started as DPI-aware (an old game that does not know display scaling)");
            }
            c.Log("starting " + psi.FileName + (psi.FileName != c.GameExe ? " (it starts " + Path.GetFileName(c.GameExe) + ")" : ""));
            return Process.Start(psi);
        }

        /// <summary>A 32-bit exe whose manifest says nothing about DPI awareness (old games); false when it cannot be read.</summary>
        public static bool OldDpiUnaware(string exe)
        {
            try
            {
                if (exe == null || Geo11Setup.ExeBits(exe) != 32) return false;
                var t = System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(exe));
                return t.IndexOf("dpiAware", StringComparison.OrdinalIgnoreCase) < 0;
            }
            catch { return false; }
        }
    }

    /// <summary>
    /// OGL3D (OpenGL), VK3D (Vulkan) and DX12_3D (DirectX 12) from the Geo Gaming Hub layer pack: a proxy DLL plus its .ini
    /// (and for DX12_3D the DXC compiler) next to the game exe; the wrapper renders both eyes and weaves for the SR panel
    /// itself through the installed LeiaSR runtime. Never installed into a game with anti-cheat.
    /// </summary>
    public sealed class WrapperPipeline : IStereoPipeline
    {
        public StereoModeType Type { get; }
        public WrapperPipeline(StereoModeType t) { Type = t; }
        private string Name => Type switch { StereoModeType.Ogl3d => "OGL3D", StereoModeType.Vk3d => "VK3D", _ => "DX12_3D" };
        private string Dll => Type switch { StereoModeType.Ogl3d => "opengl32.dll", StereoModeType.Vk3d => "vulkan-1.dll", _ => "d3d12.dll" };
        public string Description => Name + " (" + Dll + " proxy), woven in-game via the LeiaSR runtime";

        private string PackageDir => OdySee.Games.Compatibility.LayerPack.PackagesDir is string p ? Path.Combine(p, Name) : null;

        public List<string> Check(PipelineContext c)
        {
            var p = new List<string>();
            if (PackageDir == null || !Directory.Exists(PackageDir)) p.Add("3D layer pack not downloaded: Tools, 3D layers, Download");
            if (c.GameExe == null) { p.Add("Game executable not found"); return p; }
            if (OdySee.Games.Library.XboxScanner.Protected(c.GameExe)) p.Add("The game is in the protected Xbox app folder: no 3D layer can be placed next to it");
            if (Type == StereoModeType.Ogl3d && MinecraftSetup.IsMinecraft(c) && MinecraftSetup.LauncherOpen) p.Add("Close the Minecraft Launcher first: it reads the 3D settings only when it starts");
            int bits = Geo11Setup.ExeBits(c.GameExe);
            if (bits == 32 && Type != StereoModeType.Ogl3d) p.Add(Name + " supports 64-bit games only");
            var ac = OdySee.Games.Compatibility.AntiCheat.Detect(c.GameExe);
            if (ac != null) p.Add(ac + " found: " + Name + " is not installed into games with anti-cheat (account ban risk)");
            if (c.SrRuntime == null) p.Add("No LeiaSR runtime found (install Samsung's Odyssey 3D Hub)");
            return p;
        }

        public InstallJournal Prepare(PipelineContext c)
        {
            string gameDir = Path.GetDirectoryName(c.GameExe), pkg = PackageDir;
            int bits = Geo11Setup.ExeBits(c.GameExe);
            string arch = Path.Combine(pkg, bits == 32 ? "x86" : "x64");
            var j = InstallJournal.Begin(c.Game.Key, Name.ToLowerInvariant(), c.JournalRoot);
            try
            {
                j.PlaceFile(Path.Combine(arch, Dll), Path.Combine(gameDir, Dll));
                j.PlaceFile(Path.Combine(pkg, Name + ".ini"), Path.Combine(gameDir, Name + ".ini"));
                if (Type == StereoModeType.Ogl3d && MinecraftSetup.IsMinecraft(c)) MinecraftSetup.PointLwjgl(j, Path.Combine(gameDir, Dll), c.Log);
                // per-game settings from OdySee (e.g. [Display] stereo_cursor = 0: keep the Windows cursor)
                if (c.Mode.IniOverrides?.Count > 0)
                {
                    string ini = Path.Combine(gameDir, Name + ".ini");
                    j.WriteText(ini, IniEditor.Apply(File.ReadAllText(ini), c.Mode.IniOverrides));
                    c.Log(Name + ": " + string.Join(", ", c.Mode.IniOverrides.SelectMany(s => s.Value.Select(kv => kv.Key + " = " + kv.Value))));
                }
                if (Type == StereoModeType.Dx12_3d && Directory.Exists(Path.Combine(pkg, "DX12_3D")))
                    j.PlaceDirectory(Path.Combine(pkg, "DX12_3D"), Path.Combine(gameDir, "DX12_3D"));
                // a per-game fix shipped in the pack (profiles<name>…), matched by exe or folder name
                var profiles = Path.Combine(pkg, "profiles");
                if (Directory.Exists(profiles))
                    foreach (var d in Directory.EnumerateDirectories(profiles))
                    {
                        var n = Path.GetFileName(d);
                        if (!Path.GetFileNameWithoutExtension(c.GameExe).Equals(n, StringComparison.OrdinalIgnoreCase)) continue;
                        foreach (var f in Directory.EnumerateFileSystemEntries(d))
                            if (Directory.Exists(f)) j.PlaceDirectory(f, Path.Combine(gameDir, Path.GetFileName(f))); else j.PlaceFile(f, Path.Combine(gameDir, Path.GetFileName(f)));
                        c.Log(Name + " fix applied: " + n);
                    }
                c.Log($"{Name} installed into {gameDir} ({j.Entries.Count} changes, journal kept for restore)");
                return j;
            }
            catch { j.Restore(); throw; }
        }

        public Process Launch(PipelineContext c) => GameRunner.StartWithSrPath(c);
    }

    public static class PipelineRegistry
    {
        public static readonly IReadOnlyList<IStereoPipeline> All = new IStereoPipeline[]
        {
            new Wiz3dPipeline(), new Geo11Pipeline(), new ReShadePipeline(), new SamsungHubPipeline(),
            new WrapperPipeline(StereoModeType.Ogl3d), new WrapperPipeline(StereoModeType.Vk3d), new WrapperPipeline(StereoModeType.Dx12_3d),
            new NativeSbsPipeline(), new BuiltInPipeline(),
        };
        public static IStereoPipeline For(StereoModeType t) => All.FirstOrDefault(p => p.Type == t);
    }
}


