using System.Runtime.InteropServices;

namespace OdySee.Convert
{
    /// <summary>
    /// Short interface sounds for the 3D library when it is driven by a controller or the keyboard: a light tick for moving,
    /// a soft knock at the end of a row, rising notes for select, falling notes for back, a whoosh for switching sections,
    /// a chord for the menu, a sparkle for 3D on/off. All synthesized here (no sound files, nothing taken from other
    /// products); played with PlaySound from memory, a new sound replacing the one still playing.
    /// </summary>
    public static class UiSounds
    {
        public enum Kind { Move, Bump, Select, Back, Section, Menu, Toggle3D }

        /// <summary>Set by the host (setting "Navigation sounds").</summary>
        public static volatile bool Enabled = true;

        private const int Rate = 44100;
        // pinned for the whole run: PlaySound reads the memory while the sound plays (SND_ASYNC)
        private static readonly Dictionary<Kind, GCHandle> Wavs = new();
        private static readonly object Gate = new();

        public static void Play(Kind k)
        {
            if (!Enabled) return;
            GCHandle h;
            lock (Gate) { if (!Wavs.TryGetValue(k, out h)) Wavs[k] = h = GCHandle.Alloc(Wav(Make(k)), GCHandleType.Pinned); }
            try { PlaySound(h.AddrOfPinnedObject(), IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT); } catch { }
        }

        /// <summary>Check: writes every sound as a WAV file into a folder (OdySeeHub.exe --sounds-test).</summary>
        public static void Export(string dir)
        {
            Directory.CreateDirectory(dir);
            foreach (Kind k in Enum.GetValues<Kind>()) File.WriteAllBytes(Path.Combine(dir, "odysee-" + k.ToString().ToLowerInvariant() + ".wav"), Wav(Make(k)));
        }

        // ---------------------------------------------------------------- the sounds
        private static float[] Make(Kind k)
        {
            switch (k)
            {
                case Kind.Move:      // a light, glassy tick
                {
                    var b = Buffer(0.035);
                    Tone(b, 0, 0.035, 2100, 1800, 0.20f, 0.0008, 0.009, 0.25f);
                    Noise(b, 0, 0.004, 0.05f, 0.5f);
                    return b;
                }
                case Kind.Bump:      // a soft knock: nothing further that way
                {
                    var b = Buffer(0.09);
                    Tone(b, 0, 0.09, 150, 95, 0.30f, 0.002, 0.03, 0.35f);
                    return b;
                }
                case Kind.Select:    // two rising notes
                {
                    var b = Buffer(0.16);
                    Tone(b, 0.000, 0.07, 784, 784, 0.20f, 0.002, 0.035, 0.3f);
                    Tone(b, 0.045, 0.11, 1175, 1175, 0.20f, 0.002, 0.05, 0.3f);
                    return b;
                }
                case Kind.Back:      // two falling notes
                {
                    var b = Buffer(0.16);
                    Tone(b, 0.000, 0.07, 1046, 1046, 0.18f, 0.002, 0.035, 0.3f);
                    Tone(b, 0.045, 0.11, 698, 698, 0.18f, 0.002, 0.05, 0.3f);
                    return b;
                }
                case Kind.Section:   // a short whoosh with a soft ping
                {
                    var b = Buffer(0.16);
                    Sweep(b, 0, 0.14, 500, 2600, 0.16f);
                    Tone(b, 0.06, 0.09, 1320, 1320, 0.07f, 0.004, 0.04, 0.2f);
                    return b;
                }
                case Kind.Menu:      // a warm chord, notes a little apart (C, E, G)
                {
                    var b = Buffer(0.34);
                    double[] f = { 523.25, 659.25, 783.99 };
                    for (int i = 0; i < 3; i++) Tone(b, i * 0.018, 0.30, f[i], f[i], 0.12f, 0.004, 0.12, 0.15f, bell: true);
                    return b;
                }
                default:             // 3D on/off: a quick rising sparkle
                {
                    var b = Buffer(0.22);
                    double[] f = { 880, 1318.5, 1760 };
                    for (int i = 0; i < 3; i++) Tone(b, i * 0.04, 0.12, f[i], f[i], 0.13f, 0.002, 0.05, 0.2f, bell: true);
                    return b;
                }
            }
        }

        private static float[] Buffer(double secs) => new float[(int)(secs * Rate)];

        /// <summary>A tone (frequency gliding from f0 to f1) with a quick attack and an exponential decay; a little 3rd harmonic for body, or a bell overtone.</summary>
        private static void Tone(float[] b, double start, double dur, double f0, double f1, float gain, double attack, double tau, float harm, bool bell = false)
        {
            int s0 = (int)(start * Rate), n = Math.Min((int)(dur * Rate), b.Length - s0);
            double phase = 0, phase2 = 0;
            for (int i = 0; i < n; i++)
            {
                double t = i / (double)Rate, f = f0 + (f1 - f0) * (i / (double)n);
                phase += 2 * Math.PI * f / Rate; phase2 += 2 * Math.PI * f * (bell ? 2.76 : 3) / Rate;
                double env = Math.Min(1, t / attack) * Math.Exp(-t / tau) * Math.Min(1, (n - i) / (0.004 * Rate));   // fade out at the end: no click
                b[s0 + i] += (float)((Math.Sin(phase) + harm * Math.Sin(phase2)) * env * gain);
            }
        }

        private static readonly Random Rng = new(7);

        /// <summary>A short click of noise.</summary>
        private static void Noise(float[] b, double start, double dur, float gain, float bright)
        {
            int s0 = (int)(start * Rate), n = Math.Min((int)(dur * Rate), b.Length - s0);
            double lp = 0;
            for (int i = 0; i < n; i++) { double w = Rng.NextDouble() * 2 - 1; lp += bright * (w - lp); b[s0 + i] += (float)(lp * gain * (1 - i / (double)n)); }
        }

        /// <summary>Noise through a band-pass whose centre rises from f0 to f1 (a whoosh), swelling in and out.</summary>
        private static void Sweep(float[] b, double start, double dur, double f0, double f1, float gain)
        {
            int s0 = (int)(start * Rate), n = Math.Min((int)(dur * Rate), b.Length - s0);
            double low = 0, band = 0;
            for (int i = 0; i < n; i++)
            {
                double x = i / (double)n, fc = f0 * Math.Pow(f1 / f0, x), F = 2 * Math.Sin(Math.PI * fc / Rate), q = 0.35;
                double w = Rng.NextDouble() * 2 - 1;
                low += F * band; double high = w - low - q * band; band += F * high;          // state-variable filter
                b[s0 + i] += (float)(band * gain * Math.Sin(Math.PI * x));
            }
        }

        /// <summary>16-bit mono PCM in a WAV container (soft-limited).</summary>
        private static byte[] Wav(float[] s)
        {
            int data = s.Length * 2;
            using var ms = new MemoryStream(44 + data);
            using var w = new BinaryWriter(ms);
            w.Write("RIFF"u8.ToArray()); w.Write(36 + data); w.Write("WAVE"u8.ToArray());
            w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write("data"u8.ToArray()); w.Write(data);
            foreach (var v in s) w.Write((short)(Math.Tanh(v * 1.2) * 30000));
            return ms.ToArray();
        }

        private const uint SND_ASYNC = 0x0001, SND_NODEFAULT = 0x0002, SND_MEMORY = 0x0004;
        [DllImport("winmm.dll")] private static extern bool PlaySound(IntPtr sound, IntPtr module, uint flags);
    }
}
