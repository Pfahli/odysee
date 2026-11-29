using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace OdySee.Games.Pipelines
{
    /// <summary>
    /// For games that load d3d11.dll / dxgi.dll only from System32 (GTA V): files next to the game are never loaded, so
    /// Geo-11 goes in through the 3DMigoto Loader (when the game opens its window) and OdySee's weaver is loaded into the
    /// game process as soon as it appears (LoadLibraryW on a thread in the game). Single-player only: never for a game whose
    /// anti-cheat is active (GTA V runs without BattlEye in these sessions, Story Mode only).
    /// </summary>
    public static class GameInjector
    {
        /// <summary>Games that need it. For now GTA V (Legacy / Enhanced); later from the game rules.</summary>
        public static bool Needed(string gameExe) => gameExe != null && GtaSettings.IsGtaV(gameExe);

        /// <summary>
        /// Games that end at once (access violation, before their window opens) when any dxgi.dll sits next to the exe, OdySee's
        /// layer or SRWeave alike, but load Geo-11's d3d11.dll from there fine (Planet Zoo). Geo-11 stays next to the exe; the
        /// weaver is loaded into the game as OdySeeLayer.dll once it runs.
        /// </summary>
        public static bool NoDxgiProxy(string gameExe) => gameExe != null && s_noDxgiProxy.Contains(Path.GetFileName(gameExe));

        private static readonly HashSet<string> s_noDxgiProxy = new(StringComparer.OrdinalIgnoreCase) { "PlanetZoo.exe" };

        /// <summary>The 3DMigoto Loader next to the Geo-11 package folder (…\Geo-11_DX11\loader\x64), or null.</summary>
        public static string LoaderFor(string packageDir, int bits)
        {
            try
            {
                string f = Path.Combine(Path.GetDirectoryName(packageDir.TrimEnd('\\', '/')), "loader", bits == 32 ? "x32" : "x64", "3DMigoto Loader.exe");
                return File.Exists(f) ? f : null;
            }
            catch { return null; }
        }

        /// <summary>Starts the 3DMigoto Loader (it waits for the target named in d3dx.ini); ends it after 6 minutes if it still waits.</summary>
        public static void StartLoader(string loaderExe, Action<string> log)
        {
            var p = Process.Start(new ProcessStartInfo(loaderExe) { WorkingDirectory = Path.GetDirectoryName(loaderExe), UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Minimized });
            if (p == null) { log("3DMigoto Loader did not start"); return; }
            log($"3DMigoto Loader started (pid {p.Id}): it loads Geo-11 into the game when its window opens");
            int pid = p.Id;
            lock (s_loaders) s_loaders.Add(pid);
            Task.Run(async () =>
            {
                using (p)
                {
                    if (await Task.WhenAny(p.WaitForExitAsync(), Task.Delay(TimeSpan.FromMinutes(6))) is Task t && !p.HasExited)
                    {
                        try { p.Kill(); log($"3DMigoto Loader (pid {pid}) still waited after 6 minutes: ended"); } catch { }
                    }
                }
            });
        }

        private static readonly List<int> s_loaders = new();

        /// <summary>
        /// Ends the loaders OdySee started (by their pid) before the session puts the game folder back: a running loader keeps
        /// its exe in the folder locked, the restore stops halfway and the next start is refused.
        /// </summary>
        public static void StopLoaders(Action<string> log)
        {
            List<int> pids; lock (s_loaders) { pids = s_loaders.ToList(); s_loaders.Clear(); }
            foreach (int pid in pids)
            {
                try
                {
                    using var p = Process.GetProcessById(pid);
                    if (p.HasExited || !p.ProcessName.Contains("3DMigoto", StringComparison.OrdinalIgnoreCase)) continue;   // pid reused by something else: not ours
                    p.Kill(); p.WaitForExit(3000);
                    log($"3DMigoto Loader (pid {pid}) ended with the session");
                }
                catch { }   // already gone
            }
        }

        /// <summary>Waits up to 5 minutes for <paramref name="exeName"/> and loads <paramref name="dll"/> into it once.</summary>
        public static void InjectWhenRunning(string exeName, string dll, Action<string> log)
        {
            Task.Run(async () =>
            {
                var until = DateTime.UtcNow.AddMinutes(5);
                while (DateTime.UtcNow < until)
                {
                    var p = Process.GetProcessesByName(exeName).FirstOrDefault();
                    if (p != null)
                    {
                        using (p)
                        {
                            await Task.Delay(150);   // its own start-up first (kernel32 and the loader are ready); early, before Social Club reads the command line
                            string r = Inject(p.Id, dll);
                            log(r == null ? $"OdySee weaver loaded into {exeName}.exe (pid {p.Id})" : $"OdySee weaver not loaded into {exeName}.exe: {r}");
                        }
                        return;
                    }
                    await Task.Delay(100);
                }
                log($"OdySee weaver: {exeName}.exe did not appear within 5 minutes");
            });
        }

        /// <summary>LoadLibraryW(<paramref name="dll"/>) on a new thread in process <paramref name="pid"/>; null on success, else why not.</summary>
        public static string Inject(int pid, string dll)
        {
            const uint Rights = 0x0002 | 0x0008 | 0x0010 | 0x0020 | 0x0400;   // create thread, vm operation/read/write, query information
            IntPtr h = OpenProcess(Rights, false, pid);
            if (h == IntPtr.Zero) return "process not opened (" + Marshal.GetLastWin32Error() + ")";
            IntPtr mem = IntPtr.Zero;
            try
            {
                byte[] path = Encoding.Unicode.GetBytes(dll + "\0");
                mem = VirtualAllocEx(h, IntPtr.Zero, (UIntPtr)path.Length, 0x3000, 0x04);
                if (mem == IntPtr.Zero) return "no memory in the process (" + Marshal.GetLastWin32Error() + ")";
                if (!WriteProcessMemory(h, mem, path, (UIntPtr)path.Length, out _)) return "path not written (" + Marshal.GetLastWin32Error() + ")";
                IntPtr loadLibrary = GetProcAddress(GetModuleHandleW("kernel32.dll"), "LoadLibraryW");   // same address in every process of a boot
                IntPtr t = CreateRemoteThread(h, IntPtr.Zero, UIntPtr.Zero, loadLibrary, mem, 0, out _);
                if (t == IntPtr.Zero) return "thread not created (" + Marshal.GetLastWin32Error() + ")";
                try
                {
                    if (WaitForSingleObject(t, 15000) != 0) return "LoadLibrary did not finish within 15 s";
                    GetExitCodeThread(t, out uint module);
                    return module != 0 ? null : "LoadLibrary failed in the game";
                }
                finally { CloseHandle(t); }
            }
            finally
            {
                if (mem != IntPtr.Zero) VirtualFreeEx(h, mem, UIntPtr.Zero, 0x8000);
                CloseHandle(h);
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr VirtualAllocEx(IntPtr h, IntPtr addr, UIntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool VirtualFreeEx(IntPtr h, IntPtr addr, UIntPtr size, uint type);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, UIntPtr size, out UIntPtr written);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateRemoteThread(IntPtr h, IntPtr attr, UIntPtr stack, IntPtr start, IntPtr param, uint flags, out uint id);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll")] private static extern bool GetExitCodeThread(IntPtr h, out uint code);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
    }
}
