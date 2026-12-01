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

        /// <summary>The game's process while it runs (null before it is seen and after it has ended).</summary>
        public Process GameProcess { get; private set; }
        /// <summary>
        /// The game has ended and the session only waits whether its launcher starts it again (Steam, Rockstar). A new start of a
        /// game may end the session now (cancel it): nothing of the game runs any more.
        /// </summary>
        public bool WaitingForRelaunch { get; private set; }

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

            RecoverStale(Context.Game.Key, Context.JournalRoot, Context.Log);   // a session of this game that was not put back (Hub closed, file in use)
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
                bool viaLauncher = Context.Game.LaunchUri != null || OdySee.Games.Pipelines.GameRunner.StartExe(Context.GameExe) != Context.GameExe;
                if (proc == null) proc = await WaitForProcessAsync(exeName, TimeSpan.FromSeconds(viaLauncher ? 300 : 120), ct);   // Xbox app / Minecraft / Rockstar through Steam: the launcher first
                if (proc == null) { Context.Log("game process not seen"); return null; }

                // Launchers and Steam re-spawn the real game (e.g. Gw2-64.exe exits and Steam starts it again a few seconds
                // later): follow the game's exes by name, and only call it over when none has come back for a while.
                var names = GameExeNames(exeName);
                var started = DateTime.UtcNow;
                // through a launcher (Rockstar: sign-in, updates) the game can take minutes to appear
                var firstWait = OdySee.Games.Pipelines.GameRunner.StartExe(Context.GameExe) != Context.GameExe || Context.Game.LaunchUri != null ? TimeSpan.FromSeconds(180) : TimeSpan.FromSeconds(45);
                GameProcess = proc;
                await proc.WaitForExitAsync(ct);
                GameProcess = null;
                bool crashed = false;
                try { crashed = proc.ExitCode < 0; Context.Log($"game process {exeName} ended with code 0x{proc.ExitCode:X8} after {(DateTime.UtcNow - started).TotalSeconds:0.0} s"); } catch { }   // NTSTATUS (access violation …): no relaunch to wait for
                while (!crashed && !ct.IsCancellationRequested)
                {
                    WaitingForRelaunch = true;
                    Process again;
                    try { again = await WaitForAnyAsync(names, DateTime.UtcNow - started < TimeSpan.FromSeconds(60) ? firstWait : TimeSpan.FromSeconds(8), ct); }
                    catch (OperationCanceledException) { again = null; }   // a new start: the game is over
                    WaitingForRelaunch = false;
                    if (again == null) break;
                    Context.Log("game process " + again.ProcessName + " running (relaunched)");
                    GameProcess = again;
                    await again.WaitForExitAsync(ct);
                    GameProcess = null;
                    try { if (again.ExitCode < 0) { Context.Log("game process ended with 0x" + again.ExitCode.ToString("X8") + ": crashed, not waiting for a relaunch"); break; } } catch { }   // NTSTATUS (access violation …)
                }
                Context.Log("game exited");
                return proc.HasExited ? proc.ExitCode : (int?)null;
            }
            finally
            {
                GameProcess = null; WaitingForRelaunch = false;
                if (Display != null) { try { await Display.Set3DAsync(false); } catch { } }
                OdySee.Games.Pipelines.GameInjector.StopLoaders(Context.Log);   // a waiting 3DMigoto Loader keeps its exe in the folder locked
                if (_journal != null)
                {
                    var problems = _journal.Restore();
                    for (int attempt = 0; problems.Count > 0 && attempt < 5; attempt++)
                    {
                        await Task.Delay(2000);   // a file still in use (a closing game, a helper): again in a moment
                        problems = _journal.Restore();
                    }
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
                // the game still runs (the Hub was closed or restarted during a session): its files are in use and it still needs
                // them; restoring now would pull d3dx.ini and the 3D panel's files away under the running game. Later, once it quit
                string running = RunningIn(j);
                if (running != null) { var w = $"waiting for {j.GameKey}: {running} still runs, its folder is restored once it quits"; msgs.Add(w); log?.Invoke(w); continue; }
                var problems = j.Restore();
                var m = problems.Count == 0 ? $"recovered {j.GameKey} ({j.Pipeline})" : $"partial recovery {j.GameKey}: {string.Join("; ", problems)}";
                msgs.Add(m); log?.Invoke(m);
            }
            return msgs;
        }

        /// <summary>
        /// Before a start: an earlier session of the same game that was not put back. Restored now if nothing from its folder
        /// runs; if the game still runs, the start is refused with a clear reason.
        /// </summary>
        public static void RecoverStale(string gameKey, string journalRoot, Action<string> log)
        {
            foreach (var j in InstallJournal.FindOpen(journalRoot).Where(j => string.Equals(j.GameKey, gameKey, StringComparison.OrdinalIgnoreCase)))
            {
                string running = RunningIn(j);
                if (running != null) throw new InvalidOperationException($"{running} from the last session still runs: close it first, then start again.");
                var problems = j.Restore();
                log?.Invoke(problems.Count == 0 ? "the last session's files were still in the game folder: put back first" : "the last session could not be put back completely: " + string.Join("; ", problems));
            }
        }

        /// <summary>True while a journal is open whose game still runs (recovery has to wait for it).</summary>
        public static bool AnyWaiting(string journalRoot = null) => InstallJournal.FindOpen(journalRoot).Any(j => RunningIn(j) != null);

        /// <summary>The name of a running program inside the journal's game folder, or null.</summary>
        private static string RunningIn(InstallJournal j)
        {
            var dirs = j.Entries.Where(e => !string.IsNullOrEmpty(e.Target))
                .Select(e => e.CreatedDir ? e.Target : Path.GetDirectoryName(e.Target)).Where(d => d != null)
                .OrderBy(d => d.Length).ToList();
            if (dirs.Count == 0) return null;
            string root = dirs[0].TrimEnd('\\') + "\\";   // the shortest folder: the game folder (bin64 etc. are below it)
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    string exe = p.MainModule?.FileName;
                    if (exe != null && exe.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return Path.GetFileName(exe);
                }
                catch { }   // other users' or protected processes
                finally { p.Dispose(); }
            }
            return null;
        }
    }
}
