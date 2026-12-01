using Microsoft.Win32;

namespace OdySee.Convert
{
    public enum DepthModelSource { Bundled, Downloaded, SamsungInstall }
    public enum DepthModelKind { Single, VdaStream }

    /// <summary>A depth model the converter can run.</summary>
    public sealed class DepthModelInfo
    {
        public string Id, Name, License;
        public DepthModelSource Source;
        public DepthModelKind Kind;
        public string Path;            // .onnx file, encrypted .onnx.bin (Samsung), or a folder (VDA stream)
        public int FixedWidth, FixedHeight; // 0 = dynamic (choose by quality and aspect ratio)
        public bool Available;
        public bool NonCommercial;
        public string Note;
        public override string ToString() => Name + (NonCommercial ? " · non-commercial" : "") + (Available ? "" : " (" + Note + ")");
    }

    /// <summary>
    /// Finds depth models: the open Depth Anything V2 Small next to the app, and Samsung's Odyssey 3D Player models
    /// (mde_large/small/tiny) in the user's Samsung installation. Samsung's files are XOR-encrypted (229-byte key, docs/re/07)
    /// and padded after the protobuf; they are decrypted <b>in memory only</b>, with a key file the user keeps locally
    /// (%LOCALAPPDATA%\OdySee\samsung-convcfg.key.hex). Nothing of Samsung's is shipped or written to disk.
    /// </summary>
    public static class DepthModelCatalog
    {
        public const string OpenModelFile = "depth_anything_v2_small.fp16.onnx";
        private static readonly (string id, string file, string name, int w, int h)[] SamsungModels =
        {
            ("samsung-mde-large", "mde_large.fp16.onnx.bin", "Samsung MDE large (Odyssey 3D Player)", 518, 518),
            ("samsung-mde-small", "mde_small.fp16.onnx.bin", "Samsung MDE small (Odyssey 3D Player)", 518, 518),
            ("samsung-mde-tiny",  "mde_tiny.fp16.onnx.bin",  "Samsung MDE tiny (Odyssey 3D Player)", 256, 256),
        };

        /// <summary>Per-user folder for models downloaded through the hub (<see cref="ModelDownloader"/>).</summary>
        public static string UserModelDir => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "models");

        /// <summary>A model file in the app's models folder or the per-user download folder.</summary>
        private static string Locate(string rel)
        {
            foreach (var root in new[] { System.IO.Path.Combine(AppContext.BaseDirectory, "models"), UserModelDir })
            {
                string p = System.IO.Path.Combine(root, rel);
                if (File.Exists(p) || Directory.Exists(p)) return p;
            }
            return null;
        }

        public static List<DepthModelInfo> Find()
        {
            var list = new List<DepthModelInfo>();
            void Add(string id, string name, string license, string rel, bool nc = false, DepthModelKind kind = DepthModelKind.Single, int w = 0, int h = 0)
            {
                string p = Locate(rel);
                bool downloadable = ModelDownloader.Catalog.Any(d => d.Id == id);
                list.Add(new DepthModelInfo
                {
                    Id = id, Name = name, License = license, NonCommercial = nc, Kind = kind, FixedWidth = w, FixedHeight = h,
                    Source = p != null && p.StartsWith(UserModelDir, StringComparison.OrdinalIgnoreCase) ? DepthModelSource.Downloaded : DepthModelSource.Bundled,
                    Path = p, Available = p != null, Note = downloadable ? "not downloaded" : "model file missing",
                });
            }
            Add("da-v2-small", "Depth Anything V2 Small (open)", "Apache-2.0", OpenModelFile);
            Add("da-v2-small-int8", "Depth Anything V2 Small int8", "Apache-2.0", "depth_anything_v2_small.int8.onnx");
            Add("da-v2-small-q4f16", "Depth Anything V2 Small q4f16", "Apache-2.0", "depth_anything_v2_small.q4f16.onnx");
            Add("vda-small-stream", "Video Depth Anything Small (temporally stable)", "Apache-2.0", "vda-small-stream", kind: DepthModelKind.VdaStream, w: 266, h: 154);
            Add("da-v2-base", "Depth Anything V2 Base", "CC-BY-NC-4.0", "depth_anything_v2_base.fp16.onnx", nc: true);
            Add("da-v2-large", "Depth Anything V2 Large", "CC-BY-NC-4.0", "depth_anything_v2_large.fp16.onnx", nc: true);
            string dir = FindSamsungModelDir();
            string key = FindSamsungKeyFile();
            foreach (var (id, file, name, w, h) in SamsungModels)
            {
                string p = dir == null ? null : System.IO.Path.Combine(dir, file);
                bool have = p != null && File.Exists(p);
                list.Add(new DepthModelInfo
                {
                    Id = id, Name = name, License = "Samsung (local use only)", Source = DepthModelSource.SamsungInstall, Path = p,
                    FixedWidth = w, FixedHeight = h, Available = have && key != null,
                    Note = !have ? "Samsung Odyssey 3D Player not found" : key == null ? "key file missing: " + SamsungKeyPathHint : null,
                });
            }
            return list;
        }

        public static string SamsungKeyPathHint => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "samsung-convcfg.key.hex");

        /// <summary>Loads a model's ONNX bytes (decrypting Samsung models in memory).</summary>
        public static byte[] LoadBytes(DepthModelInfo m)
        {
            if (m.Source != DepthModelSource.SamsungInstall) return File.ReadAllBytes(m.Path); // bundled or downloaded: plain ONNX
            string keyFile = FindSamsungKeyFile() ?? throw new FileNotFoundException("Samsung key file not found", SamsungKeyPathHint);
            byte[] key = System.Convert.FromHexString(File.ReadAllText(keyFile).Trim());
            byte[] b = File.ReadAllBytes(m.Path);
            for (int i = 0; i < b.Length; i++) b[i] ^= key[i % key.Length];
            int end = ProtobufEnd(b);
            if (end < 1024) throw new InvalidDataException("decrypted Samsung model is not ONNX (wrong key?)");
            Array.Resize(ref b, end); // cut the padding Samsung appends after the model ("…[DUMMY_END]")
            return b;
        }

        /// <summary>Length of the leading valid ONNX ModelProto (top-level fields 1–20 with wire types 0/2).</summary>
        public static int ProtobufEnd(byte[] b)
        {
            int o = 0, lastGood = 0;
            while (o < b.Length)
            {
                if (!ReadVarint(b, ref o, out ulong key)) break;
                int field = (int)(key >> 3), wire = (int)(key & 7);
                if (field < 1 || field > 20) break;
                if (wire == 0) { if (!ReadVarint(b, ref o, out _)) break; }
                else if (wire == 2)
                {
                    if (!ReadVarint(b, ref o, out ulong len) || len > (ulong)(b.Length - o)) break;
                    o += (int)len;
                }
                else break;
                lastGood = o;
            }
            return lastGood;
        }

        private static bool ReadVarint(byte[] b, ref int o, out ulong v)
        {
            v = 0; int shift = 0;
            while (o < b.Length && shift < 64)
            {
                byte x = b[o++]; v |= (ulong)(x & 0x7F) << shift; shift += 7;
                if ((x & 0x80) == 0) return true;
            }
            return false;
        }

        private static string FindSamsungKeyFile()
        {
            if (File.Exists(SamsungKeyPathHint)) return SamsungKeyPathHint;
            string env = Environment.GetEnvironmentVariable("ODYSEE_SAMSUNG_KEY");
            if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
            // development checkout: <repo>/docs/re/local/samsung-convcfg.key.hex (git-ignored)
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            {
                string p = System.IO.Path.Combine(d.FullName, "docs", "re", "local", "samsung-convcfg.key.hex");
                if (File.Exists(p)) return p;
            }
            return null;
        }

        private static string FindSamsungModelDir()
        {
            var roots = new List<string>();
            string env = Environment.GetEnvironmentVariable("ODYSEE_SAMSUNG_MODELS");
            if (!string.IsNullOrEmpty(env)) roots.Add(env);
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                    using var k = hk.OpenSubKey(@"SOFTWARE\Samsung\Odyssey3DHub");
                    foreach (var name in new[] { "DataPath", "InstallPath" })
                        if (k?.GetValue(name) is string s && Directory.Exists(s)) roots.Add(s);
                }
                catch { }
            }
            roots.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Odyssey 3D Hub", "Conversion", "model"));   // where the Hub installs its player
            roots.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Samsung"));
            roots.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Samsung"));
            roots.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Samsung"));
            // development checkout: <repo>/downloads/samsung (git-ignored)
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            {
                string p = System.IO.Path.Combine(d.FullName, "downloads", "samsung");
                if (Directory.Exists(p)) { roots.Add(p); break; }
            }
            foreach (var r in roots)
            {
                string hit = Search(r, "mde_large.fp16.onnx.bin", 6);
                if (hit != null) return System.IO.Path.GetDirectoryName(hit);
            }
            return null;
        }

        private static string Search(string dir, string file, int depth)
        {
            try
            {
                if (!Directory.Exists(dir)) return null;
                string p = System.IO.Path.Combine(dir, file);
                if (File.Exists(p)) return p;
                if (depth == 0) return null;
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    var hit = Search(sub, file, depth - 1);
                    if (hit != null) return hit;
                }
            }
            catch { }
            return null;
        }
    }
}
