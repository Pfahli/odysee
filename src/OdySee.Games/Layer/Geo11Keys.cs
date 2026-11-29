using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace OdySee.Games.Layer
{
    /// <summary>
    /// Live depth / convergence for Geo-11 games. Geo-11 (3DMigoto direct mode) keeps both values in its own ini logic and
    /// its only live input is keys, so OdySee adds <c>ShaderFixesDM\OdySee\odysee.ini</c> for the session and sends the
    /// wanted value in one go: binary-coded on keys no keyboard has (F13–F24 and unassigned virtual keys), all pressed
    /// together for a few frames. A [Preset] (the only place Geo-11 applies separation / convergence) computes the value
    /// from the held keys, so every move is one exact, absolute step with nothing to drift.
    /// </summary>
    public sealed class Geo11Keys
    {
        public const string IniName = "odysee.ini";
        /// <summary>Own folder, included with include_recursive: a second "include =" line makes Geo-11 warn on screen.</summary>
        public const string IniDir = "OdySee";
        private const string HotkeysNs = @"$\ShaderFixesDM\hotkeys.ini\";

        // separation: 10 bits of 0.1 (0 … 102.3), F13–F22; F23 applies. convergence: 13 bits of 0.01 (0 … 81.91) on unassigned
        // virtual keys 0x88–0x8F, 0x97, 0x98, 0x9A–0x9C; 0x99 applies. F24 hides Geo-11's value display.
        private static readonly ushort[] SepBits = { 0x7C, 0x7D, 0x7E, 0x7F, 0x80, 0x81, 0x82, 0x83, 0x84, 0x85 };
        private const ushort SepApply = 0x86, HideKey = 0x87;
        private static readonly ushort[] ConvBits = { 0x88, 0x89, 0x8A, 0x8B, 0x8C, 0x8D, 0x8E, 0x8F, 0x97, 0x98, 0x9A, 0x9B, 0x9C };
        private const ushort ConvApply = 0x99;
        public const float SepStep = 0.1f, ConvStep = 0.01f, SepMax = 1023 * SepStep, ConvMax = 8191 * ConvStep;

        private static string KeyName(ushort vk) => vk >= 0x7C && vk <= 0x87 ? "VK_F" + (13 + vk - 0x7C) : "0x" + vk.ToString("X2");

        /// <summary>The bindings Geo-11 loads (written by the Geo-11 pipeline).</summary>
        public static string Ini
        {
            get
            {
                var l = new List<string>
                {
                    "; OdySee: depth and convergence from OdySee's 3D panel. Written by OdySee for this session (removed afterwards).",
                    "; The value is sent binary-coded on keys no keyboard has; they work whatever modifier keys are held.",
                    "[Constants]",
                };
                for (int i = 0; i < SepBits.Length; i++) l.Add($"global $os{i} = 0");
                for (int i = 0; i < ConvBits.Length; i++) l.Add($"global $oc{i} = 0");
                l.Add("global $os_go = 0");
                l.Add("global $oc_go = 0");
                for (int i = 0; i < SepBits.Length; i++) l.Add(Hold("Sep" + i, SepBits[i], $"$os{i} = 1"));
                l.Add(Hold("SepApply", SepApply, "$os_go = 1"));
                for (int i = 0; i < ConvBits.Length; i++) l.Add(Hold("Conv" + i, ConvBits[i], $"$oc{i} = 1"));
                l.Add(Hold("ConvApply", ConvApply, "$oc_go = 1"));
                l.Add($"\r\n[KeyOdySeeHideValues]\r\nkey = {KeyName(HideKey)}\r\ntype = activate\r\n{HotkeysNs}showoverlaystereoparams = 0");
                string sep = string.Join(" + ", Enumerable.Range(0, SepBits.Length).Select(i => $"$os{i} * {(SepStep * (1 << i)).ToString("0.###", CultureInfo.InvariantCulture)}"));
                string conv = string.Join(" + ", Enumerable.Range(0, ConvBits.Length).Select(i => $"$oc{i} * {(ConvStep * (1 << i)).ToString("0.####", CultureInfo.InvariantCulture)}"));
                l.Add("");
                l.Add("[PresetOdySeeSeparation]");
                l.Add("condition = ($os_go == 1)");
                l.Add("separation = " + sep);
                l.Add(HotkeysNs + "adj_sep = separation");    // keeps Geo-11's own save (Ctrl+F7) working
                l.Add("");
                l.Add("[PresetOdySeeConvergence]");
                l.Add("condition = ($oc_go == 1)");
                l.Add("convergence = " + conv);
                l.Add(HotkeysNs + "adj_conv = convergence");
                l.Add("");
                l.Add("[Present]");
                l.Add("preset = PresetOdySeeSeparation");
                l.Add("preset = PresetOdySeeConvergence");
                l.Add("");
                return string.Join("\r\n", l);
            }
        }

        // no modifier words: Geo-11 then ignores Ctrl/Alt/Shift, so the keys also work while the panel's hotkey is still held
        private static string Hold(string name, ushort vk, string assignment) =>
            $"\r\n[KeyOdySee{name}]\r\nkey = {KeyName(vk)}\r\ntype = hold\r\n{assignment}";

        /// <summary>d3dxdm.ini with OdySee's folder in its [Include] section (unchanged if it is already there).</summary>
        public static string AddInclude(string dmIni)
        {
            string line = @"include_recursive = ShaderFixesDM\" + IniDir;
            if (dmIni.Contains(line, StringComparison.OrdinalIgnoreCase)) return dmIni;
            var m = Regex.Match(dmIni, @"^\[Include\][^\r\n]*\r?\n", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            return m.Success ? dmIni.Insert(m.Index + m.Length, line + "\r\n") : "[Include]\r\n" + line + "\r\n" + dmIni;
        }

        private readonly string _gameDir;
        private readonly object _lock = new();
        private float? _wantSep, _wantConv;
        private bool _hide, _running;

        /// <summary>The values Geo-11 has (read from its files at the start, then what OdySee last set).</summary>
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

        /// <summary>The key codes that send <paramref name="value"/> (bits) plus the apply key.</summary>
        public static List<ushort> Encode(float value, float step, ushort[] bits, ushort apply)
        {
            int n = Math.Clamp((int)Math.Round(value / step), 0, (1 << bits.Length) - 1);
            var keys = new List<ushort>();
            for (int i = 0; i < bits.Length; i++) if ((n & (1 << i)) != 0) keys.Add(bits[i]);
            keys.Add(apply);
            return keys;
        }

        /// <summary>
        /// Sets Geo-11 to these values. Calls while a send is running only update the target, so dragging a slider sends the
        /// newest value about 8 times a second and the last one always arrives.
        /// </summary>
        public void Set(float separation, float convergence)
        {
            lock (_lock)
            {
                separation = Math.Clamp((float)Math.Round(separation / SepStep) * SepStep, 0, SepMax);
                convergence = Math.Clamp((float)Math.Round(convergence / ConvStep) * ConvStep, ConvStep, ConvMax);
                if (Math.Abs(separation - Separation) > SepStep / 2) _wantSep = separation;
                if (Math.Abs(convergence - Convergence) > ConvStep / 2) _wantConv = convergence;
                Separation = separation; Convergence = convergence;
                Kick();
            }
        }

        /// <summary>Hides Geo-11's green value display (Ctrl+F1).</summary>
        public void HideValues() { lock (_lock) { _hide = true; Kick(); } }

        private void Kick()
        {
            if (_running) return;
            _running = true;
            Task.Run(Worker);
        }

        private void Worker()
        {
            while (true)
            {
                float? s, c; bool hide;
                lock (_lock)
                {
                    s = _wantSep; c = _wantConv; hide = _hide;
                    _wantSep = null; _wantConv = null; _hide = false;
                    if (s == null && c == null && !hide) { _running = false; return; }
                }
                if (s != null) Chord(Encode(s.Value, SepStep, SepBits, SepApply));
                if (c != null) Chord(Encode(c.Value, ConvStep, ConvBits, ConvApply));
                if (hide) Chord(new List<ushort> { HideKey });
            }
        }

        /// <summary>Stores the current values where Geo-11 reads them at the next start.</summary>
        public void Save() { lock (_lock) WriteUserIni(Separation, Convergence); }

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

        // ---------------------------------------------------------------- SendInput
        [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)] private struct UNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public UNION u; }
        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint n, INPUT[] inputs, int size);

        /// <summary>All keys down together, held ~4 frames at 60 fps (Geo-11 reads the keys once per frame), then up.</summary>
        private static void Chord(List<ushort> keys)
        {
            Send(keys, false); Thread.Sleep(70);
            Send(keys, true); Thread.Sleep(40);
        }

        private static void Send(List<ushort> keys, bool up)
        {
            var arr = keys.Select(vk => new INPUT { type = 1, u = new UNION { ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? 2u : 0u } } }).ToArray();
            SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>());
        }
    }
}
