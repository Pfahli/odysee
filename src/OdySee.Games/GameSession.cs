using System.Diagnostics;
using OdySee.Displays;
using OdySee.Games.Library;
using OdySee.Games.Pipelines;
using OdySee.Games.Profiles;

namespace OdySee.Games
{
    /// <summary>
    /// One "Play in 3D" run: check → install (journaled) → display 3D on → launch → wait → restore files → display 2D.
    /// </summary>
    public sealed class GameSession
    {
        public PipelineContext Context { get; }
        public IStereoPipeline Pipeline { get; }
        public IStereoDisplay Display { get; }
        private InstallJournal _journal;

        public GameSession(InstalledGame game, GameProfile profile, StereoMode mode, ToolSettings tools, IStereoDisplay display, Action<string> log)
        {
            Display = display;
            Pipeline = PipelineRegistry.For(mode.Type) ?? throw new NotSupportedException("No pipeline for " + mode.Type);
            Context = new PipelineContext
            {
                Game = game, Profile = profile, Mode = mode, Tools = tools ?? new ToolSettings(),
                SrRuntime = SrRuntimeLocator.Find(), Log = log ?? (_ => { }),
                GameExe = GameExeResolver.Resolve(game, profile),
            };
        }

        public List<string> Check() => Pipeline.Check(Context);

        public async Task<int?> RunAsync(CancellationToken ct = default, bool ignoreWarnings = false)
        {
            var issues = Check();
            var hard = issues.Where(i => !i.Contains("fine for testing")).ToList();
            if (hard.Count > 0 && !ignoreWarnings) throw new InvalidOperationException(string.Join("\n", hard));
            foreach (var i in issues) Context.Log("warning: " + i);

            _journal = Pipeline.Prepare(Context);
            try
            {
                if (Display != null)
                {
                    foreach (var b in Display.Blockers) Context.Log("display: " + b);
                    var r = await Display.Set3DAsync(true);
                    Context.Log("display 3D: " + (r == null ? "requested" : r.Value ? "on" : "off (not confirmed)"));
                }
                var proc = Pipeline.Launch(Context);
                string exeName = Path.GetFileNameWithoutExtension(Context.GameExe);
                if (proc == null) proc = await WaitForProcessAsync(exeName, TimeSpan.FromSeconds(Context.Game.LaunchUri != null ? 300 : 120), ct);   // Xbox app / Minecraft: the launcher first
                if (proc == null) { Context.Log("game process not seen"); return null; }

                // Launchers and Steam re-spawn the real game (e.g. Gw2-64.exe exits and Steam starts it again a few seconds
                // later): follow the game's exes by name, and only call it over when none has come back for a while.
                var names = GameExeNames(exeName);
                var started = DateTime.UtcNow;
                // through a launcher (Rockstar: sign-in, updates) the game can take minutes to appear
                var firstWait = OdySee.Games.Pipelines.GameRunner.StartExe(Context.GameExe) != Context.GameExe || Context.Game.LaunchUri != null ? TimeSpan.FromSeconds(180) : TimeSpan.FromSeconds(45);
                await proc.WaitForExitAsync(ct);
                while (!ct.IsCancellationRequested)
                {
                    var again = await WaitForAnyAsync(names, DateTime.UtcNow - started < TimeSpan.FromSeconds(60) ? firstWait : TimeSpan.FromSeconds(8), ct);
                    if (again == null) break;
                    Context.Log("game process " + again.ProcessName + " running (relaunched)");
                    await again.WaitForExitAsync(ct);
                }
                Context.Log("game exited");
                return proc.HasExited ? proc.ExitCode : (int?)null;
            }
            finally
            {
                if (Display != null) { try { await Display.Set3DAsync(false); } catch { } }
                if (_journal != null)
                {
                    var problems = _journal.Restore();
                    Context.Log(problems.Count == 0 ? "game folder restored" : "restore problems: " + string.Join("; ", problems));
                }
            }
        }

        private static async Task<Process> WaitForProcessAsync(string name, TimeSpan timeout, CancellationToken ct)
        {
            var until = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < until && !ct.IsCancellationRequested)
            {
                var p = Process.GetProcessesByName(name).FirstOrDefault();
                if (p != null) return p;
                await Task.Delay(500, ct);
            }
            return null;
        }

        /// <summary>The launched exe plus the other executables in the game's folder (launcher → game hand-offs).</summary>
        private List<string> GameExeNames(string exeName)
        {
            var names = new List<string> { exeName };
            try
            {
                string dir = Path.GetDirectoryName(Context.GameExe);
                foreach (var f in Directory.EnumerateFiles(dir, "*.exe"))
                {
                    string n = Path.GetFileNameWithoutExtension(f);
                    if (n.Contains("unins", StringComparison.OrdinalIgnoreCase) || n.Contains("crash", StringComparison.OrdinalIgnoreCase) || n.Contains("redist", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!names.Contains(n, StringComparer.OrdinalIgnoreCase)) names.Add(n);
                }
            }
            catch { }
            return names;
        }

        private static async Task<Process> WaitForAnyAsync(List<string> names, TimeSpan timeout, CancellationToken ct)
        {
            var until = DateTime.UtcNow + timeout;
            while (!ct.IsCancellationRequested)
            {
                foreach (var n in names) { var p = Process.GetProcessesByName(n).FirstOrDefault(); if (p != null) return p; }
                if (DateTime.UtcNow >= until) return null;
                await Task.Delay(500, ct);
            }
            return null;
        }

        /// <summary>Restores journals left over from a crash. Call on hub start.</summary>
        public static List<string> RecoverCrashedSessions(Action<string> log = null, string journalRoot = null)
        {
            var msgs = new List<string>();
            foreach (var j in InstallJournal.FindOpen(journalRoot))
            {
                var problems = j.Restore();
                var m = problems.Count == 0 ? $"recovered {j.GameKey} ({j.Pipeline})" : $"partial recovery {j.GameKey}: {string.Join("; ", problems)}";
                msgs.Add(m); log?.Invoke(m);
            }
            return msgs;
        }
    }
}
