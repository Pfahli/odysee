using System;
using System.Diagnostics;

namespace OdySee.Camera
{
    /// <summary>
    /// Controls the LeiaSR "SR Eye Tracker" Windows service, which owns the Odyssey 3D stereo camera while it runs.
    /// Pausing it frees the camera for viewing (3D eye tracking stops meanwhile). Stop/start need administrator rights.
    /// </summary>
    public static class EyeTrackerService
    {
        public const string DisplayName = "SR Eye Tracker";

        private static string Sc(string args)
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo("sc.exe", args) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
                string o = p.StandardOutput.ReadToEnd(); p.WaitForExit(15000); return o;
            }
            catch (Exception ex) { return "FAILED " + ex.Message; }
        }

        /// <summary>Known names: LeiaSR 1.36 (Odyssey 3D) uses key "SR Eye Tracker", display name "Simulated Reality Eye Tracker".</summary>
        private static readonly string[] Names = { "SR Eye Tracker", "Simulated Reality Eye Tracker" };

        /// <summary>Service key name, or null if the LeiaSR tracker is not installed.</summary>
        public static string ServiceKey()
        {
            foreach (var n in Names)
            {
                // the name may already be the key (sc query succeeds), otherwise resolve it as a display name
                string q = Sc("query \"" + n + "\"");
                if (q.Contains("STATE") && !q.Contains("1060")) return n;
                string o = Sc("GetKeyName \"" + n + "\"");
                int eq = o.LastIndexOf('=');
                if (eq < 0 || o.Contains("FAILED") || o.Contains("1060")) continue;
                string k = o.Substring(eq + 1).Trim();
                if (k.Length > 0) return k;
            }
            return null;
        }

        /// <summary>RUNNING / STOPPED / … as reported by sc query.</summary>
        public static string State()
        {
            string k = ServiceKey(); if (k == null) return "NOT INSTALLED";
            foreach (var line in Sc("query \"" + k + "\"").Split('\n'))
                if (line.Contains("STATE")) return line.Substring(line.IndexOf(':') + 1).Trim();
            return "UNKNOWN";
        }

        public static bool IsRunning => State().Contains("RUNNING");

        public static bool Stop()
        {
            string k = ServiceKey(); if (k == null) return false;
            Sc("stop \"" + k + "\"");
            for (int i = 0; i < 20 && IsRunning; i++) System.Threading.Thread.Sleep(250);
            return !IsRunning;
        }

        public static bool Start()
        {
            string k = ServiceKey(); if (k == null) return false;
            Sc("start \"" + k + "\"");
            for (int i = 0; i < 20 && !IsRunning; i++) System.Threading.Thread.Sleep(250);
            return IsRunning;
        }
    }
}
