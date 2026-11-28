using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Text;

namespace OdySee.Games.Layer
{
    /// <summary>
    /// The OdySee in-game layer (src/OdySee.Layer, a dxgi.dll proxy placed in the game folder): where its binary lives in
    /// the app and how a pipeline sets it up.
    /// </summary>
    public static class OdySeeLayer
    {
        public const string DllName = "dxgi.dll";
        public const string IniName = "OdySeeLayer.ini";
        /// <summary>One log per program that loaded the layer: OdySeeLayer-&lt;exe&gt;.log (a game can have helper processes).</summary>
        public const string LogPattern = "OdySeeLayer-*.log";

        /// <summary>The layer logs in <paramref name="dir"/> (empty if none).</summary>
        public static IEnumerable<string> Logs(string dir)
        {
            try { return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, LogPattern).ToList() : new List<string>(); }
            catch { return new List<string>(); }
        }
        /// <summary>Line the layer logs once the SR weaver runs on the game's frames.</summary>
        public const string WovenMarker = "weaving started";

        /// <summary>The 64-bit layer next to the app (layer\x64\dxgi.dll), or null when this build has none.</summary>
        public static string DllPath
        {
            get
            {
                string p = Path.Combine(AppContext.BaseDirectory, "layer", "x64", DllName);
                return File.Exists(p) ? p : null;
            }
        }

        /// <summary>OdySeeLayer.ini for one launch. chain: the next dxgi layer in the same folder (ReShade64.dll) or null.</summary>
        public static string LocalIni(string chain = null, string reshadeEffectFiles = null)
        {
            var sb = new StringBuilder();
            sb.AppendLine("; OdySee in-game layer, written by OdySee for this session (removed afterwards).");
            sb.AppendLine("; The player's own settings per game live in %LOCALAPPDATA%\\OdySee\\games\\<exe>.layer.ini (saved from the in-game panel).");
            sb.AppendLine("[Layer]");
            sb.AppendLine("log=1");
            if (!string.IsNullOrEmpty(chain)) sb.AppendLine("chain=" + chain);
            if (!string.IsNullOrEmpty(reshadeEffectFiles)) sb.AppendLine("reshade_effect_files=" + reshadeEffectFiles);
            return sb.ToString();
        }
    }

    public sealed class LayerUniform
    {
        public int Index;
        public string Effect, Name, Label;
        public float Value, Min, Max, Step;
        /// <summary>0 float, 1 int, 2 bool.</summary>
        public int Kind;
    }

    public sealed class LayerStatus
    {
        public int Seq, Api, SrState, Width, Height, Format, ReShade, UniformCount;
        public bool Weaving, Geo11, ReShadeEffects, LensOn;
        public float Fps, Separation, Convergence;
        public string ExeName, Message;
        public List<LayerUniform> Uniforms = new List<LayerUniform>();

        public string SrStateText => SrState switch
        {
            1 => "connecting to the SR service",
            2 => "SR service connected",
            3 => "LeiaSR runtime missing",
            4 => "SR weaver failed",
            _ => "starting",
        };
    }

    public sealed class LayerControl
    {
        public bool Enable3D = true, SwapEyes, Lens = true, ReShadeEffects = true;
        public int LatencyFrames = 1;
        /// <summary>Geo-11 separation in percent; negative = leave unchanged.</summary>
        public float Separation = -1;
        /// <summary>Geo-11 convergence; negative = leave unchanged.</summary>
        public float Convergence = -1;
    }

    /// <summary>
    /// Live connection to the layer inside a running game: shared memory <c>Local\OdySeeLayer_&lt;pid&gt;</c> with the layout of
    /// src/OdySee.Layer/LayerShared.h (packed to 4 bytes). The Hub writes the control block and bumps its sequence number;
    /// the layer applies it on its next frame and publishes its status a few times per second.
    /// </summary>
    public sealed class LayerLink : IDisposable
    {
        public const uint Magic = 0x314C534F, Version = 1;
        public const int MaxUniforms = 32, UniformSize = 216, Size = 7480;
        // offsets (bytes) — keep in sync with LayerShared.h
        private const int OffControl = 16, OffStatus = 96;
        private const int CSeq = 0, CEnable3D = 4, CSwap = 8, CLens = 12, CLatency = 16, CSep = 20, CConv = 24, CReShadeFx = 28,
            CUniformSeq = 32, CUniformIndex = 36, CUniformValue = 40, CSaveSeq = 44;
        private const int SSeq = 0, SApi = 4, SWeaving = 8, SSrState = 12, SWidth = 16, SHeight = 20, SFormat = 24, SFps = 28,
            SGeo11 = 32, SSep = 36, SConv = 40, SReShade = 44, SReShadeFx = 48, SUniformCount = 52, SUniforms = 56,
            SLensOn = 56 + MaxUniforms * UniformSize, SExe = SLensOn + 32, SMessage = SExe + 128;

        private readonly MemoryMappedFile _map;
        private readonly MemoryMappedViewAccessor _view;
        public int Pid { get; }

        private LayerLink(MemoryMappedFile map, MemoryMappedViewAccessor view, int pid) { _map = map; _view = view; Pid = pid; }

        public static string MappingName(int pid) => @"Local\OdySeeLayer_" + pid;

        /// <summary>Connects to the layer in process <paramref name="pid"/>; null if that process has none (or another version).</summary>
        public static LayerLink Open(int pid)
        {
            MemoryMappedFile map = null;
            try
            {
                map = MemoryMappedFile.OpenExisting(MappingName(pid), MemoryMappedFileRights.ReadWrite);
                var view = map.CreateViewAccessor(0, Size, MemoryMappedFileAccess.ReadWrite);
                if (view.ReadUInt32(0) != Magic || view.ReadUInt32(4) != Version || view.ReadUInt32(8) != Size) { view.Dispose(); map.Dispose(); return null; }
                return new LayerLink(map, view, pid);
            }
            catch { map?.Dispose(); return null; }
        }

        /// <summary>Finds a running game with the layer: the given process first, then every process.</summary>
        public static LayerLink Find(int preferredPid = 0)
        {
            if (preferredPid > 0) { var l = Open(preferredPid); if (l != null) return l; }
            foreach (var p in Process.GetProcesses())
            {
                int id; try { id = p.Id; } catch { continue; } finally { p.Dispose(); }
                if (id == preferredPid || id <= 4) continue;
                var l = Open(id); if (l != null) return l;
            }
            return null;
        }

        private string Str(long off, int len)
        {
            var b = new byte[len]; _view.ReadArray(off, b, 0, len);
            int n = Array.IndexOf(b, (byte)0); return Encoding.UTF8.GetString(b, 0, n < 0 ? len : n);
        }

        public LayerStatus ReadStatus()
        {
            long s = OffStatus;
            var st = new LayerStatus
            {
                Seq = _view.ReadInt32(s + SSeq), Api = _view.ReadInt32(s + SApi), Weaving = _view.ReadInt32(s + SWeaving) != 0,
                SrState = _view.ReadInt32(s + SSrState), Width = _view.ReadInt32(s + SWidth), Height = _view.ReadInt32(s + SHeight),
                Format = _view.ReadInt32(s + SFormat), Fps = _view.ReadSingle(s + SFps), Geo11 = _view.ReadInt32(s + SGeo11) != 0,
                Separation = _view.ReadSingle(s + SSep), Convergence = _view.ReadSingle(s + SConv), ReShade = _view.ReadInt32(s + SReShade),
                ReShadeEffects = _view.ReadInt32(s + SReShadeFx) != 0, UniformCount = Math.Clamp(_view.ReadInt32(s + SUniformCount), 0, MaxUniforms),
                LensOn = _view.ReadInt32(s + SLensOn) != 0, ExeName = Str(s + SExe, 128), Message = Str(s + SMessage, 256),
            };
            for (int i = 0; i < st.UniformCount; i++)
            {
                long u = s + SUniforms + i * UniformSize;
                st.Uniforms.Add(new LayerUniform
                {
                    Index = i, Effect = Str(u, 64), Name = Str(u + 64, 64), Label = Str(u + 128, 64),
                    Value = _view.ReadSingle(u + 192), Min = _view.ReadSingle(u + 196), Max = _view.ReadSingle(u + 200), Step = _view.ReadSingle(u + 204),
                    Kind = _view.ReadInt32(u + 208),
                });
            }
            return st;
        }

        public LayerControl ReadControl()
        {
            long c = OffControl;
            return new LayerControl
            {
                Enable3D = _view.ReadInt32(c + CEnable3D) != 0, SwapEyes = _view.ReadInt32(c + CSwap) != 0, Lens = _view.ReadInt32(c + CLens) != 0,
                LatencyFrames = _view.ReadInt32(c + CLatency), Separation = _view.ReadSingle(c + CSep), Convergence = _view.ReadSingle(c + CConv),
                ReShadeEffects = _view.ReadInt32(c + CReShadeFx) != 0,
            };
        }

        public void WriteControl(LayerControl v)
        {
            long c = OffControl;
            _view.Write(c + CEnable3D, v.Enable3D ? 1 : 0);
            _view.Write(c + CSwap, v.SwapEyes ? 1 : 0);
            _view.Write(c + CLens, v.Lens ? 1 : 0);
            _view.Write(c + CLatency, Math.Clamp(v.LatencyFrames, 0, 4));
            _view.Write(c + CSep, v.Separation);
            _view.Write(c + CConv, v.Convergence);
            _view.Write(c + CReShadeFx, v.ReShadeEffects ? 1 : 0);
            Bump(c + CSeq);
        }

        public void SetUniform(int index, float value)
        {
            long c = OffControl;
            _view.Write(c + CUniformIndex, index);
            _view.Write(c + CUniformValue, value);
            Bump(c + CUniformSeq);
        }

        /// <summary>Asks the layer to store the current settings as the game's defaults (and save the ReShade preset).</summary>
        public void SaveDefaults() => Bump(OffControl + CSaveSeq);

        private void Bump(long off) { System.Threading.Thread.MemoryBarrier(); _view.Write(off, _view.ReadInt32(off) + 1); }

        /// <summary>Test helper: creates a layer-like mapping for <paramref name="pid"/> (the self-test plays the layer's part).</summary>
        public static MemoryMappedFile CreateForTest(int pid)
        {
            var map = MemoryMappedFile.CreateNew(MappingName(pid), Size);
            using var v = map.CreateViewAccessor(0, Size);
            v.Write(0, Magic); v.Write(4, Version); v.Write(8, (uint)Size); v.Write(12, (uint)pid);
            return map;
        }

        /// <summary>Test helper: writes one uniform the way the layer does.</summary>
        public static void WriteTestUniform(MemoryMappedFile map, int index, string label, float value, float min, float max)
        {
            using var v = map.CreateViewAccessor(0, Size);
            long u = OffStatus + SUniforms + index * UniformSize;
            var b = new byte[64]; Encoding.UTF8.GetBytes(label, 0, Math.Min(label.Length, 63), b, 0);
            v.WriteArray(u + 128, b, 0, 64);
            v.Write(u + 192, value); v.Write(u + 196, min); v.Write(u + 200, max); v.Write(u + 204, (max - min) / 100);
            v.Write(OffStatus + SUniformCount, index + 1);
        }

        public void Dispose() { _view.Dispose(); _map.Dispose(); }
    }
}
