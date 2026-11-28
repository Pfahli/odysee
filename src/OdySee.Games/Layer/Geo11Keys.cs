using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace OdySee.Games.Layer
{
    /// <summary>
    /// Live depth / convergence for Geo-11 games. Geo-11 (3DMigoto direct mode) keeps both values in its own ini logic; the
    /// only live input it has is keys. For the session OdySee adds <c>ShaderFixesDM\odysee.ini</c> with bindings on F13–F22
    /// (keys no keyboard has, so they never clash with the game) that change the values in exact steps; the 3D panel presses
    /// them. Geo-11 keeps persisting the values in <c>d3dx_user.ini</c> as usual.
    /// </summary>
    public sealed class Geo11Keys
    {
        public const string IniName = "odysee.ini";

        // F13 sep +1, F14 sep -1, F15 conv +0.01, F16 conv -0.01, F17 conv +0.1, F18 conv -0.1, F19 sep +10, F20 sep -10,
        // F22 hide Geo-11's value display
        private const ushort F13 = 0x7C, F14 = 0x7D, F15 = 0x7E, F16 = 0x7F, F17 = 0x80, F18 = 0x81, F19 = 0x82, F20 = 0x83, F22 = 0x85;
        private const string HotkeysNs = @"$\ShaderFixesDM\hotkeys.ini\";

        /// <summary>
        /// The bindings Geo-11 loads from ShaderFixesDM\odysee.ini (written by the Geo-11 pipeline). Built like Geo-11's own
        /// hotkeys.ini, because Geo-11 changes separation / convergence only inside a [Preset] run from [Present] (an
        /// assignment in a key's command list is accepted but has no effect): a key sets a step, the preset applies it once.
        /// Verified against Geo-11 0.6.109 with its input log (separation 80 -> 81 -> 82, convergence 3.0 -> 2.9).
        /// </summary>
        public static string Ini => string.Join("\r\n", new[]
        {
            "; OdySee: depth and convergence from OdySee's 3D panel. Written by OdySee for this session (removed afterwards).",
            "; Keys F13-F22 exist on no keyboard, so they never clash with the game.",
            "[Constants]",
            "global $odysee_sep = 0",
            "global $odysee_conv = 0",
            Step("SepUp1", "VK_F13", "$odysee_sep = 1"),
            Step("SepDown1", "VK_F14", "$odysee_sep = -1"),
            Step("ConvUp001", "VK_F15", "$odysee_conv = 0.01"),
            Step("ConvDown001", "VK_F16", "$odysee_conv = -0.01"),
            Step("ConvUp01", "VK_F17", "$odysee_conv = 0.1"),
            Step("ConvDown01", "VK_F18", "$odysee_conv = -0.1"),
            Step("SepUp10", "VK_F19", "$odysee_sep = 10"),
            Step("SepDown10", "VK_F20", "$odysee_sep = -10"),
            Step("HideValues", "VK_F22", HotkeysNs + "showoverlaystereoparams = 0"),
            "",
            "[PresetOdySeeSeparation]",
            "condition = ($odysee_sep != 0)",
            // Geo-11's own save (Ctrl+F7) stores a value only if it equals $adj_sep / $adj_conv: keep them in step
            HotkeysNs + "adj_sep = separation + $odysee_sep",
            "separation = separation + $odysee_sep",
            "$odysee_sep = 0",
            "",
            "[PresetOdySeeConvergence]",
            "condition = ($odysee_conv != 0)",
            HotkeysNs + "adj_conv = convergence + $odysee_conv",
            "convergence = convergence + $odysee_conv",
            "$odysee_conv = 0",
            "",
            "[Present]",
            "preset = PresetOdySeeSeparation",
            "preset = PresetOdySeeConvergence",
            "",
        });

        private static string Step(string name, string key, string assignment) =>
            $"\r\n[KeyOdySee{name}]\r\nkey = no_modifiers {key}\r\ntype = activate\r\n{assignment}";

        /// <summary>d3dxdm.ini with odysee.ini added to its [Include] section (unchanged if it is already there).</summary>
        public static string AddInclude(string dmIni)
        {
            if (dmIni.Contains(IniName, StringComparison.OrdinalIgnoreCase)) return dmIni;
            var m = Regex.Match(dmIni, @"^\[Include\][^\r\n]*\r?\n", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            string line = "include = ShaderFixesDM\\" + IniName + "\r\n";
            return m.Success ? dmIni.Insert(m.Index + m.Length, line) : "[Include]\r\n" + line + dmIni;
        }

        private readonly string _gameDir;
        private readonly object _lock = new();
        private Task _queue = Task.CompletedTask;

        /// <summary>Current values as OdySee knows them (read from Geo-11's files, then followed step by step).</summary>
        public float Separation { get; private set; }
        public float Convergence { get; private set; }

        public Geo11Keys(string gameDir) { _gameDir = gameDir; Reload(); }

        /// <summary>Reads the values Geo-11 starts with: d3dx_user.ini (saved values) over d3dxdm.ini (defaults).</summary>
        public void Reload()
        {
            float sep = 80, conv = 3;
            string dm = Path.Combine(_gameDir, "d3dxdm.ini"), user = Path.Combine(_gameDir, "d3dx_user.ini");
            if (File.Exists(dm))
            {
                var t = SafeRead(dm);
                sep = Num(t, @"^\s*dm_separation\s*=\s*([-\d.]+)", sep);
                conv = Num(t, @"^\s*dm_convergence\s*=\s*([-\d.]+)", conv);
            }
            if (File.Exists(user))
            {
                var t = SafeRead(user);
                sep = Num(t, @"^\s*(?:pre\s+)?persist\s+separation\s*=\s*([-\d.]+)", sep);
                conv = Num(t, @"^\s*(?:pre\s+)?persist\s+convergence\s*=\s*([-\d.]+)", conv);
            }
            Separation = sep; Convergence = conv;
        }

        private static string SafeRead(string f)
        {
            try { using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var r = new StreamReader(fs); return r.ReadToEnd(); }
            catch { return ""; }
        }

        private static float Num(string text, string pattern, float def)
        {
            var m = Regex.Match(text, pattern, RegexOptions.Multiline | RegexOptions.IgnoreCase);
            return m.Success && float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : def;
        }

        /// <summary>Moves Geo-11 to these values in key steps (queued; each press is held for a few frames so Geo-11 sees it).</summary>
        public Task SetAsync(float separation, float convergence)
        {
            lock (_lock)
            {
                separation = Math.Clamp(separation, 0, 100);
                convergence = Math.Clamp(convergence, 0.01f, 8f);
                int sepSteps = (int)Math.Round(separation - Separation);
                int convSteps = (int)Math.Round((convergence - Convergence) / 0.01f);
                Separation += sepSteps; Convergence += convSteps * 0.01f;
                var keys = new List<ushort>();
                keys.AddRange(Enumerable.Repeat(sepSteps > 0 ? F19 : F20, Math.Abs(sepSteps) / 10));
                keys.AddRange(Enumerable.Repeat(sepSteps > 0 ? F13 : F14, Math.Abs(sepSteps) % 10));
                keys.AddRange(Enumerable.Repeat(convSteps > 0 ? F17 : F18, Math.Abs(convSteps) / 10));
                keys.AddRange(Enumerable.Repeat(convSteps > 0 ? F15 : F16, Math.Abs(convSteps) % 10));
                return Enqueue(keys);
            }
        }

        /// <summary>Asks Geo-11 to store the current values in d3dx_user.ini (used at the next start).</summary>
        public Task SaveAsync()
        {
            // after the queued steps: write the values the way Geo-11 persists them; it reads them at the next start
            lock (_lock) return _queue = _queue.ContinueWith(_ => WriteUserIni(Separation, Convergence), TaskScheduler.Default);
        }

        /// <summary>d3dx_user.ini with these values (other persisted entries are kept).</summary>
        public static string UserIniWith(string existing, float separation, float convergence)
        {
            var lines = (existing ?? "").Replace("\r\n", "\n").Split('\n').Where(l => l.Length > 0).ToList();
            if (!lines.Any(l => l.Trim().Equals("[Constants]", StringComparison.OrdinalIgnoreCase)))
            {
                lines.Insert(0, "; AUTOMATICALLY GENERATED FILE - DO NOT EDIT (3DMigoto / Geo-11 persistent settings, values set by OdySee)");
                lines.Add("[Constants]");
            }
            void Put(string name, float v)
            {
                string line = "pre persist " + name + " = " + v.ToString("0.########", CultureInfo.InvariantCulture);
                int i = lines.FindIndex(l => Regex.IsMatch(l, @"^\s*(?:pre\s+)?persist\s+" + name + @"\s*=", RegexOptions.IgnoreCase));
                if (i >= 0) lines[i] = line; else lines.Add(line);
            }
            Put("separation", separation);
            Put("convergence", convergence);
            return string.Join("\r\n", lines) + "\r\n";
        }

        private void WriteUserIni(float separation, float convergence)
        {
            string f = Path.Combine(_gameDir, "d3dx_user.ini");
            try { File.WriteAllText(f, UserIniWith(File.Exists(f) ? SafeRead(f) : "", separation, convergence)); } catch { }
        }

        /// <summary>Hides Geo-11's green value display (Ctrl+F1).</summary>
        public Task HideValuesAsync() { lock (_lock) return Enqueue(new List<ushort> { F22 }); }

        private Task Enqueue(List<ushort> keys)
        {
            if (keys.Count == 0) return _queue;
            _queue = _queue.ContinueWith(_ => { foreach (var k in keys) Press(k); }, TaskScheduler.Default);
            return _queue;
        }

        // ---------------------------------------------------------------- SendInput
        [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)] private struct UNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public UNION u; }
        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint n, INPUT[] inputs, int size);

        private static void Press(ushort vk)
        {
            // held ~4 frames at 60 fps: Geo-11 polls the keys once per frame
            Send(vk, false); Thread.Sleep(70);
            Send(vk, true); Thread.Sleep(45);
        }

        private static void Send(ushort vk, bool up)
        {
            var i = new INPUT { type = 1, u = new UNION { ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? 2u : 0u } } };
            SendInput(1, new[] { i }, Marshal.SizeOf<INPUT>());
        }
    }
}
