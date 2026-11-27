using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace OdySee.Proxy
{
    /// <summary>Locates the official Odyssey 3D Hub and LeiaSR installs and manages their processes.</summary>
    public static class HubInstallation
    {
        public const string DefaultHubDir = @"C:\Program Files\Odyssey 3D Hub";
        public const string DefaultSrDir = @"C:\Program Files\LeiaSR\Platform\bin";
        public static readonly string UserDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "Samsung", "Odyssey3DHubUI");

        /// <summary>Process names of the official stack (without .exe).</summary>
        public static readonly string[] OfficialProcesses =
            { "Odyssey3DHubLauncher", "Odyssey3DHubService", "Odyssey3DHubUI", "mtkDeviceProxy" };

        public static string HubDir => Directory.Exists(DefaultHubDir) ? DefaultHubDir : null;
        public static string ProxyExe => HubDir == null ? null : Path.Combine(HubDir, "mtkDeviceProxy.exe");
        public static bool SrPlatformInstalled => File.Exists(Path.Combine(DefaultSrDir, "SRService.exe"));

        public static Process[] Running() =>
            OfficialProcesses.SelectMany(n => Process.GetProcessesByName(n)).ToArray();

        public static bool ProxyRunning => Process.GetProcessesByName("mtkDeviceProxy").Length > 0;

        /// <summary>
        /// Starts the official 32-bit proxy (needed because CLIBMTKUSB.dll is 32-bit only).
        /// With <b>no arguments</b> it runs the production path (device worker + command loop on bus RHub2LFD);
        /// argv modes (P2P, COMn, UDP …) are debug bridges to a monitor simulator (verified against the real proxy). A new instance kills older ones by itself.
        /// </summary>
        public static Process StartProxy(string args = "", bool showConsole = false)
        {
            string exe = ProxyExe;
            if (exe == null || !File.Exists(exe)) throw new FileNotFoundException("mtkDeviceProxy.exe not found; install the Odyssey 3D Hub.", exe ?? DefaultHubDir);
            var psi = new ProcessStartInfo(exe, args)
            {
                WorkingDirectory = Path.GetDirectoryName(exe),
                UseShellExecute = false,
                CreateNoWindow = !showConsole,
            };
            return Process.Start(psi);
        }

        public static int StopOfficialStack()
        {
            int n = 0;
            foreach (var p in Running()) { try { p.Kill(); n++; } catch { } }
            return n;
        }
    }
}

