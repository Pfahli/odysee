using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using System.Text.Json;
using OdySee.Displays;
using OdySee.Games.Pipelines;

namespace OdySee.Games.Tuning
{
    /// <summary>User-tunable LeiaSR values for one product (docs/re/06 §3). Null = leave unchanged.</summary>
    public sealed class SrTuningValues
    {
        public double? XfactorDc { get; set; }
        public double? XfactorA { get; set; }
        public bool? ShowLeftViewWhenNotTracking { get; set; }
        public double? PredictionTimeS { get; set; }
        public double? CameraLatencyS { get; set; }
        public int? MaxPosFrequency { get; set; }

        /// <summary>What Samsung's Launcher/runtime ship for the Odyssey 3D (product ET).</summary>
        public static SrTuningValues SamsungDefaults() => new SrTuningValues
        {
            XfactorDc = 0.0128535, XfactorA = 0.00, ShowLeftViewWhenNotTracking = false,
            PredictionTimeS = 0.0156, CameraLatencyS = 0.0207, MaxPosFrequency = 240,
        };

        /// <summary>
        /// Suggested eye-tracker prediction for a refresh rate. INFERRED (docs/re/06 §5), not hardware-validated:
        /// Samsung's 15.6 ms is about one 64 Hz frame; at higher Hz the weave latency shrinks, so less prediction is needed.
        /// </summary>
        public static double SuggestedPrediction(int hz) => hz switch
        {
            <= 75 => 0.0156,
            <= 120 => 0.0100,
            <= 144 => 0.0090,
            _ => 0.0080,
        };

        public override string ToString() => JsonSerializer.Serialize(this);
    }

    public sealed class SrTuningFiles
    {
        public string ProductCode { get; init; } = "ET";
        public string PlayerIni { get; init; }
        public string TrackerIni { get; init; }
        public bool PlayerExists => PlayerIni != null && File.Exists(PlayerIni);
        public bool TrackerExists => TrackerIni != null && File.Exists(TrackerIni);
    }

    /// <summary>Reads and writes the SR runtime's per-product tuning files, with backups and an elevated apply path.</summary>
    public static class SrTuning
    {
        public static string BackupRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OdySee", "sr-backups");

        /// <summary>Finds player.ini (Platform\products\CODE) and ft_user.ini (Tracker\products\CODE) for the installed runtime.</summary>
        public static SrTuningFiles Locate(string productCode = "ET", string runtimeRootOverride = null)
        {
            var roots = new List<string>();
            if (runtimeRootOverride != null) roots.Add(runtimeRootOverride);
            foreach (var r in SrRuntimeLocator.FindAll())
            {
                var platform = Directory.GetParent(r.BinDir)?.FullName;      // …\LeiaSR\Platform
                var top = platform == null ? null : Directory.GetParent(platform)?.FullName; // …\LeiaSR
                if (top != null) roots.Add(top);
            }
            roots.Add(@"C:\Program Files\LeiaSR");
            foreach (var top in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string player = new[] { Path.Combine(top, "Platform", "products", productCode, "player.ini"), Path.Combine(top, "products", productCode, "player.ini") }.FirstOrDefault(File.Exists);
                string tracker = new[] { Path.Combine(top, "Tracker", "products", productCode, "ft_user.ini"), Path.Combine(top, "EyeTracker", "products", productCode, "ft_user.ini") }.FirstOrDefault(File.Exists);
                if (player != null || tracker != null)
                    return new SrTuningFiles { ProductCode = productCode, PlayerIni = player, TrackerIni = tracker };
            }
            return new SrTuningFiles { ProductCode = productCode };
        }

        public static SrTuningValues Read(SrTuningFiles f)
        {
            var v = new SrTuningValues();
            if (f.PlayerExists)
            {
                var p = ParseFlat(File.ReadAllText(f.PlayerIni));
                v.XfactorDc = D(p, "xfactor_dc"); v.XfactorA = D(p, "xfactor_a");
                if (p.TryGetValue("show_left_view_when_not_tracking", out var s)) v.ShowLeftViewWhenNotTracking = s.Trim().StartsWith("yes", StringComparison.OrdinalIgnoreCase);
            }
            if (f.TrackerExists)
            {
                var t = ParseFlat(File.ReadAllText(f.TrackerIni), "ApplicationParameters");
                v.PredictionTimeS = D(t, "predictionTime_s"); v.CameraLatencyS = D(t, "cameraLatency_s");
                if (t.TryGetValue("maxPosFrequency", out var m) && int.TryParse(m, out int mi)) v.MaxPosFrequency = mi;
            }
            return v;
        }

        /// <summary>Applies values in-process (requires admin). Backs up both files first. Returns the backup folder.</summary>
        public static string ApplyDirect(SrTuningFiles f, SrTuningValues v, Action<string> log = null)
        {
            string backup = Backup(f);
            log?.Invoke("backup: " + backup);
            var inv = CultureInfo.InvariantCulture;
            if (f.PlayerExists)
            {
                var kv = new Dictionary<string, string>();
                if (v.XfactorDc.HasValue) kv["xfactor_dc"] = v.XfactorDc.Value.ToString("0.#######", inv);
                if (v.XfactorA.HasValue) kv["xfactor_a"] = v.XfactorA.Value.ToString("0.#######", inv);
                if (v.ShowLeftViewWhenNotTracking.HasValue) kv["show_left_view_when_not_tracking"] = v.ShowLeftViewWhenNotTracking.Value ? "yes" : "no";
                if (kv.Count > 0) File.WriteAllText(f.PlayerIni, WriteFlat(File.ReadAllText(f.PlayerIni), kv));
            }
            if (f.TrackerExists)
            {
                var kv = new Dictionary<string, string>();
                if (v.PredictionTimeS.HasValue) kv["predictionTime_s"] = v.PredictionTimeS.Value.ToString("0.#####", inv);
                if (v.CameraLatencyS.HasValue) kv["cameraLatency_s"] = v.CameraLatencyS.Value.ToString("0.#####", inv);
                if (v.MaxPosFrequency.HasValue) kv["maxPosFrequency"] = v.MaxPosFrequency.Value.ToString(inv);
                if (kv.Count > 0) File.WriteAllText(f.TrackerIni, IniEditor.Apply(File.ReadAllText(f.TrackerIni), new() { ["ApplicationParameters"] = kv }));
            }
            log?.Invoke("written; restarting SR services");
            RestartServices(log);
            return backup;
        }

        /// <summary>Copies the current files into a timestamped backup folder (ProgramData\OdySee\sr-backups).</summary>
        public static string Backup(SrTuningFiles f)
        {
            string dir = Path.Combine(BackupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + f.ProductCode);
            Directory.CreateDirectory(dir);
            if (f.PlayerExists) File.Copy(f.PlayerIni, Path.Combine(dir, "player.ini"), true);
            if (f.TrackerExists) File.Copy(f.TrackerIni, Path.Combine(dir, "ft_user.ini"), true);
            File.WriteAllText(Path.Combine(dir, "origin.json"), JsonSerializer.Serialize(f));
            return dir;
        }

        public static string LatestBackup() => Directory.Exists(BackupRoot) ? Directory.GetDirectories(BackupRoot).OrderByDescending(d => d).FirstOrDefault() : null;

        public static void RestoreBackup(string dir, SrTuningFiles f, Action<string> log = null)
        {
            if (f.PlayerExists && File.Exists(Path.Combine(dir, "player.ini"))) File.Copy(Path.Combine(dir, "player.ini"), f.PlayerIni, true);
            if (f.TrackerExists && File.Exists(Path.Combine(dir, "ft_user.ini"))) File.Copy(Path.Combine(dir, "ft_user.ini"), f.TrackerIni, true);
            log?.Invoke("restored " + dir);
            RestartServices(log);
        }

        public static void RestartServices(Action<string> log = null)
        {
            foreach (var svc in new[] { "SR Eye Tracker", "SR Service" })
            {
                // Service *display* names from the runtime installer; sc wants the key name, so resolve it via sc GetKeyName.
                string key = RunSc("GetKeyName \"" + svc + "\"").Split('=').LastOrDefault()?.Trim();
                if (string.IsNullOrEmpty(key) || key.Contains("FAILED")) { log?.Invoke("service not found: " + svc); continue; }
                RunSc("stop \"" + key + "\""); Thread.Sleep(1500); RunSc("start \"" + key + "\"");
                log?.Invoke("restarted " + svc);
            }
        }

        private static string RunSc(string args)
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo("sc.exe", args) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
                string o = p.StandardOutput.ReadToEnd(); p.WaitForExit(10000); return o;
            }
            catch (Exception ex) { return "FAILED " + ex.Message; }
        }

        public static bool IsAdmin()
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        /// <summary>
        /// Runs "odysee.exe srtune apply|restore …" elevated (one UAC prompt). Returns the exit code, or null if the user declined UAC.
        /// </summary>
        public static int? RunElevated(string odyseeExe, string args)
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo(odyseeExe, args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
                p.WaitForExit(60000);
                return p.HasExited ? p.ExitCode : (int?)null;
            }
            catch (System.ComponentModel.Win32Exception) { return null; } // UAC cancelled
        }

        // -------- flat ini helpers (player.ini has no sections; ft_user.ini is sectioned)
        public static Dictionary<string, string> ParseFlat(string text, string section = null)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string cur = null;
            foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                string l = raw.Trim();
                if (l.StartsWith("[")) { cur = l.Trim('[', ']'); continue; }
                if (l.Length == 0 || l.StartsWith(";")) continue;
                if (section != null && !string.Equals(cur, section, StringComparison.OrdinalIgnoreCase)) continue;
                int eq = l.IndexOf('='); if (eq <= 0) continue;
                string val = l.Substring(eq + 1); int sc = val.IndexOf(';'); if (sc >= 0) val = val.Substring(0, sc);
                d[l.Substring(0, eq).Trim()] = val.Trim();
            }
            return d;
        }

        public static string WriteFlat(string text, Dictionary<string, string> kv)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
            foreach (var (k, v) in kv)
            {
                int i = lines.FindIndex(l => { int eq = l.IndexOf('='); return eq > 0 && l.Substring(0, eq).Trim().Equals(k, StringComparison.OrdinalIgnoreCase); });
                if (i >= 0) lines[i] = k + "=" + v; else { if (lines.Count > 0 && lines[^1] == "") lines.Insert(lines.Count - 1, k + "=" + v); else lines.Add(k + "=" + v); }
            }
            return string.Join("\r\n", lines);
        }

        private static double? D(Dictionary<string, string> d, string k) =>
            d.TryGetValue(k, out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }
}
