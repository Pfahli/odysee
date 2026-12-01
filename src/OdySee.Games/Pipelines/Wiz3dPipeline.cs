using System.Diagnostics;
using OdySee.Games.Profiles;

namespace OdySee.Games.Pipelines
{
    /// <summary>
    /// wiz3D (see <see cref="Wiz3d"/>): the build folder that fits the game (API, 32/64-bit, the compatibility list's install
    /// path, or the player's chosen render path) goes next to the game's exe for the session, through the journal; the config
    /// is written for the Odyssey just before the start (SR weaving, stereo on, no statistics), the game's own notes are
    /// applied (GTA V: -nobattleye, Story Mode, its Stereo 3D option). Afterwards only the added files go and replaced game files
    /// come back, as Stereopticon does it.
    /// </summary>
    public sealed class Wiz3dPipeline : IStereoPipeline
    {
        public StereoModeType Type => StereoModeType.Wiz3D;
        public string Description => "wiz3D (Stereopticon): renders both eyes and weaves for the SR display";

        private static Wiz3d.Entry EntryFor(PipelineContext c) => Wiz3d.Find(c.Game, c.GameExe);

        /// <summary>The folder to install: the profile's render path override (Mode.Fix = folder below the build) or the list's.</summary>
        private static string SourceDir(PipelineContext c, Wiz3d.Entry e)
        {
            if (!string.IsNullOrEmpty(c.Mode.Fix))
            {
                string own = Path.Combine(Wiz3d.BuildDir, c.Mode.Fix.Replace('/', Path.DirectorySeparatorChar));
                if (Directory.Exists(own)) return own;
            }
            return e == null ? null : Wiz3d.InstallDir(e, c.GameExe);
        }

        public List<string> Check(PipelineContext c)
        {
            var p = new List<string>();
            if (!Wiz3d.IsDownloaded) { p.Add("wiz3D is not downloaded yet: Games, wiz3D, Download"); return p; }
            if (c.GameExe == null) { p.Add("Game executable not found"); return p; }
            if (OdySee.Games.Library.XboxScanner.Protected(c.GameExe)) p.Add("The game is in the protected Xbox app folder: wiz3D cannot be placed next to it");
            var e = EntryFor(c);
            if (e == null && string.IsNullOrEmpty(c.Mode.Fix)) p.Add("wiz3D has no entry for this game");
            else if (SourceDir(c, e) == null) p.Add("no wiz3D build folder fits this game (API / 32-64-bit)");
            if (OdySee.Games.Compatibility.AntiCheat.Detect(c.GameExe) is string ac && !OdySee.Games.Compatibility.StoryMode.Applies(c.GameExe))
                p.Add(ac + " found: wiz3D is not used in games with anti-cheat (account ban risk)");
            if (c.SrRuntime == null) p.Add("No LeiaSR runtime found (install Samsung's Odyssey 3D Hub)");
            return p;
        }

        public InstallJournal Prepare(PipelineContext c)
        {
            var e = EntryFor(c);
            string src = SourceDir(c, e) ?? throw new InvalidOperationException("no wiz3D build folder fits this game");
            string gameDir = Path.GetDirectoryName(c.GameExe);
            var j = InstallJournal.Begin(c.Game.Key, "wiz3d", c.JournalRoot);
            try
            {
                GameRunner.StoryModePrepare(j, c);   // GTA V: -nobattleye (Story Mode only)
                foreach (var f in Directory.EnumerateFiles(src))
                {
                    string n = Path.GetFileName(f);
                    if (n.StartsWith("Uninstall", StringComparison.OrdinalIgnoreCase)) continue;
                    if (n.Equals("wiz3D_Config.xml", StringComparison.OrdinalIgnoreCase)) continue;   // written below
                    j.PlaceFile(f, Path.Combine(gameDir, n));
                }
                foreach (var d in Directory.EnumerateDirectories(src))
                    j.PlaceDirectory(d, Path.Combine(gameDir, Path.GetFileName(d)));   // OutputMethods\ (SimulatedRealityWeaveOutput.dll …)
                string cfg = Path.Combine(src, "wiz3D_Config.xml");
                if (File.Exists(cfg)) j.WriteText(Path.Combine(gameDir, "wiz3D_Config.xml"), Wiz3d.Config(File.ReadAllText(cfg)));
                string from = src.StartsWith(Wiz3d.GtaFixRoot, StringComparison.OrdinalIgnoreCase) ? "OdySee's GTA V build (Social Club overlay fix)" : Path.GetRelativePath(Wiz3d.BuildDir, src);
                c.Log($"wiz3D ({Wiz3d.Version ?? "?"}): {from} next to {Path.GetFileName(c.GameExe)}, output SR weave"
                    + (e?.Status != null ? $" — listed as {e.Status}" : "") + (e?.Profile != null ? $", profile \"{e.Profile}\"" : ""));
                if (!string.IsNullOrEmpty(e?.Notes)) c.Log("wiz3D note for this game: " + e.Notes.Replace("`", ""));
                GameNotes(j, c);
                c.Log($"wiz3D installed into {gameDir} ({j.Entries.Count} changes, journal kept for restore)");
                return j;
            }
            catch { j.Restore(); throw; }
        }

        /// <summary>Per-game settings wiz3D's notes ask for (GTA V: its own Stereo 3D option, DirectX 11, TXAA off, the Odyssey's mode).</summary>
        private static void GameNotes(InstallJournal j, PipelineContext c)
        {
            if (!GtaSettings.IsGtaV(c.GameExe)) return;
            // Social Club's overlay hooks the game's Direct3D 11 and, beside wiz3D's wrapped device, crashed GTA V in every wiz3D run of
            // 2026-11-29 (socialclub.dll -> d3d11). Neither its older overlay (-scEnableOverlayV3 removed) nor -scOfflineOnly avoided it.
            string od = OdySee.Displays.OdysseyMode.Device();
            var (w, h, hz) = OdySee.Displays.OdysseyMode.Mode(od);
            var (a, o) = OdySee.Displays.OdysseyMode.OutputIndex(od);
            foreach (var sx in GtaSettings.Files())
            {
                string before = File.ReadAllText(sx);
                string after = GtaSettings.ForWiz3d(before, w > 0 ? w : -1, h > 0 ? h : -1, hz, a, o);
                if (after != before) { j.WriteText(sx, after); c.Log($"GTA V: Stereo 3D option on, DirectX 11, TXAA off, full screen requested (wiz3D makes a window of it, which OdySee makes frameless at the screen's size; GTA's own borderless window crashes beside wiz3D){(w > 0 ? $", {w}×{h} {hz} Hz" : "")} for this session (put back afterwards)"); }
            }
        }

        public Process Launch(PipelineContext c)
        {
            var p = GameRunner.StartWithSrPath(c);
            // wiz3D makes a framed window of GTA V's full screen, which shrinks the woven picture: frameless at the screen's size
            if (GtaSettings.IsGtaV(c.GameExe)) WindowFit.Watch(Path.GetFileNameWithoutExtension(c.GameExe), c.Log);
            return p;
        }
    }
}
