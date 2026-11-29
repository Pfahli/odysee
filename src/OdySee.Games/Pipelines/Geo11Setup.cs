using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace OdySee.Games.Pipelines
{
    /// <summary>
    /// Automatic Geo-11 setup with <b>geo-11_SR</b> (github.com/nautymac/geo-11_SR, MIT): geo-11 (3DMigoto lineage) renders
    /// the game side by side and SRWeave (a dxgi.dll next to it) weaves that frame for the SR panel through the installed
    /// LeiaSR runtime, which it finds in Samsung's folder (C:\Program Files\LeiaSR\Platform\bin). The packages inside the
    /// release belong to their authors (geo-11 team, UE4 Universal Fix 2 by LOSTI, dgVoodoo2 by Dege): OdySee downloads the
    /// release on request into the user's profile and never bundles it.
    /// <para>Per game: the kind (Unity, Unreal Engine 4, generic DirectX 11, DirectX 9) and the bitness are detected from the
    /// exe and its folder; the matching package is copied next to the exe (journalled by <see cref="Geo11Pipeline"/>), and
    /// for Unity the right Universal Fix include is enabled in d3dx.ini (what the package's UnitySwitch.ps1 does).</para>
    /// </summary>
    public static class Geo11Setup
    {
        public const string Version = "0.2.2";
        public const string ReleaseUrl = "https://github.com/nautymac/geo-11_SR/releases/download/v0.2.2/geo-11_SR_all-in-one.zip";
        public const string Sha256 = "216abe7a74ad5607aa2117f224e96c79dd937ce6e1ff0f1ee95d0e609ee9e6c5";
        public const long SizeBytes = 74574055;
        public const string ProjectUrl = "https://github.com/nautymac/geo-11_SR";

        public enum Kind { Unknown, Dx11, Unity, Ue4, Ue5, Dx9, Other }

        /// <summary>%LOCALAPPDATA%\OdySee\tools\geo-11_SR (the unpacked release).</summary>
        public static string ToolsRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "tools", "geo-11_SR");

        /// <summary>The folder that holds Geo-11_DX11, Geo-11_Unity …, or null if not downloaded.</summary>
        public static string PackageRoot
        {
            get
            {
                var pack = OdySee.Games.Compatibility.LayerPack.PackagesDir; // Geo Gaming Hub: same Geo-11_* layout, plus the other wrappers
                if (pack != null && Directory.Exists(Path.Combine(pack, "Geo-11_DX11"))) return pack;
                if (!Directory.Exists(ToolsRoot)) return null;
                if (Directory.Exists(Path.Combine(ToolsRoot, "Geo-11_DX11"))) return ToolsRoot;
                foreach (var d in Directory.EnumerateDirectories(ToolsRoot))
                    if (Directory.Exists(Path.Combine(d, "Geo-11_DX11"))) return d;
                return null;
            }
        }

        public static bool IsDownloaded => PackageRoot != null;

        /// <summary>Downloads the pinned release, checks its SHA-256 and unpacks it to <see cref="ToolsRoot"/>.</summary>
        public static async Task DownloadAsync(IProgress<double> progress = null, CancellationToken ct = default)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ToolsRoot));
            string zip = ToolsRoot + ".zip.part";
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(20) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("OdySee-Hub");
                using var resp = await http.GetAsync(ReleaseUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? SizeBytes, done = 0;
                using var src = await resp.Content.ReadAsStreamAsync(ct);
                using var dst = File.Create(zip);
                var buf = new byte[1 << 16]; int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0) { await dst.WriteAsync(buf.AsMemory(0, n), ct); done += n; progress?.Report((double)done / total); }
            }
            string hash;
            using (var fs = File.OpenRead(zip)) hash = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
            if (hash != Sha256) { File.Delete(zip); throw new InvalidDataException("geo-11_SR download is damaged (SHA-256 mismatch)"); }
            string tmp = ToolsRoot + ".tmp";
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            ZipFile.ExtractToDirectory(zip, tmp);
            if (Directory.Exists(ToolsRoot)) Directory.Delete(ToolsRoot, true);
            Directory.Move(tmp, ToolsRoot);
            File.Delete(zip);
        }

        /// <summary>64 or 32 from the exe's PE header, 0 if unknown.</summary>
        public static int ExeBits(string exe)
        {
            try
            {
                using var fs = File.OpenRead(exe); using var br = new BinaryReader(fs);
                fs.Position = 0x3C; fs.Position = br.ReadInt32() + 4;
                ushort m = br.ReadUInt16();
                return m == 0x8664 ? 64 : m == 0x014C ? 32 : 0;
            }
            catch { return 0; }
        }

        /// <summary>
        /// Detects what kind of game the exe belongs to. <c>gameExe</c> is the exe the files must go next to: for Unreal games
        /// started through a launcher stub (Palworld.exe → Pal\Binaries\Win64\Palworld-Win64-Shipping.exe) the shipping exe.
        /// </summary>
        public static (Kind kind, int bits, string unityVersion, string gameExe) Detect(string exe)
        {
            string dir = Path.GetDirectoryName(exe), name = Path.GetFileNameWithoutExtension(exe);
            // Unity: UnityPlayer.dll or <exe>_Data next to the exe
            if (File.Exists(Path.Combine(dir, "UnityPlayer.dll")) || Directory.Exists(Path.Combine(dir, name + "_Data")))
                return (Kind.Unity, ExeBits(exe), UnityVersion(exe), exe);
            // Unreal: the shipping exe itself, or a launcher stub next to <Project>\Binaries\Win64\*-Shipping.exe
            string shipping = UnrealShippingExe(exe);
            if (shipping != null)
            {
                var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(shipping);
                int major = v.FileMajorPart;
                return (major >= 5 ? Kind.Ue5 : Kind.Ue4, ExeBits(shipping), null, shipping);
            }
            var imports = GraphicsApis(exe);
            if (imports.Contains("d3d11.dll") || imports.Contains("dxgi.dll")) return (Kind.Dx11, ExeBits(exe), null, exe);
            // games that load the API at run time (Guild Wars 2: LoadLibrary("d3d11.dll")) only mention it as a string. Checked
            // before a d3d9 import: DirectX 11 games often import d3d9.dll only for the D3DPERF debug markers (GTA V)
            var text = MentionedDlls(exe);
            if (text.Contains("d3d11.dll") || text.Contains("dxgi.dll")) return (Kind.Dx11, ExeBits(exe), null, exe);
            if (imports.Contains("d3d9.dll")) return (Kind.Dx9, ExeBits(exe), null, exe);
            if (text.Contains("d3d9.dll")) return (Kind.Dx9, ExeBits(exe), null, exe);
            return (imports.Count > 0 ? Kind.Other : Kind.Unknown, ExeBits(exe), null, exe);
        }

        /// <summary>The Unreal shipping exe for an exe (itself, or the one a launcher stub starts), or null.</summary>
        public static string UnrealShippingExe(string exe)
        {
            string dir = Path.GetDirectoryName(exe), name = Path.GetFileNameWithoutExtension(exe);
            if (name.EndsWith("-Shipping", StringComparison.OrdinalIgnoreCase) && dir.EndsWith(Path.Combine("Binaries", "Win64"), StringComparison.OrdinalIgnoreCase)) return exe;
            try
            {
                foreach (var proj in Directory.EnumerateDirectories(dir))
                {
                    var bin = Path.Combine(proj, "Binaries", "Win64");
                    if (!Directory.Exists(bin)) continue;
                    var hit = Directory.EnumerateFiles(bin, "*-Win64-Shipping.exe").FirstOrDefault() ?? Directory.EnumerateFiles(bin, "*-Shipping.exe").FirstOrDefault();
                    if (hit != null) return hit;
                }
            }
            catch { }
            return null;
        }

        /// <summary>The package folder to copy next to the exe, or null when the kind is not handled automatically.</summary>
        public static string PackageDir(Kind kind, int bits)
        {
            var root = PackageRoot; if (root == null) return null;
            string arch = bits == 32 ? "x32" : "x64";
            return kind switch
            {
                Kind.Unity => Path.Combine(root, "Geo-11_Unity", arch),
                Kind.Dx11 => Path.Combine(root, "Geo-11_DX11", arch),
                Kind.Dx9 => File.Exists(DgVoodooDll(bits) ?? "") ? Path.Combine(root, "Geo-11_DX11", arch) : null, // + dgVoodoo2 D3D9 → D3D11
                Kind.Ue4 => bits == 32 ? null : Path.Combine(root, "Geo-11_UE4"),
                _ => null, // DirectX 9 needs dgVoodoo2 settings (geo-11_SR's own installer); UE5 and other APIs: not covered
            };
        }

        /// <summary>Files of the package that are tools for manual use and are not copied into the game.</summary>
        public static bool SkipFile(string fileName) =>
            fileName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) && !fileName.Equals("Uninstall.bat", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);

        // ------------------------------------------------------------------ Unity
        private static readonly (string key, string ini)[] UnityIncludes =
        {
            ("55", "Unity55_DHR.ini"), ("56", "Unity56_DHR.ini"), ("2017", "Unity20171_DHR.ini"), ("2019", "Unity_2019_1.ini"),
        };

        /// <summary>Unity version such as "2019.4.31" (UnityPlayer.dll version, else the data files' header), or null.</summary>
        public static string UnityVersion(string exe)
        {
            string dir = Path.GetDirectoryName(exe), name = Path.GetFileNameWithoutExtension(exe);
            try
            {
                var dll = Path.Combine(dir, "UnityPlayer.dll");
                if (File.Exists(dll))
                {
                    var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(dll).FileVersion;
                    var m = Regex.Match(v ?? "", @"^(\d+\.\d+\.\d+)"); if (m.Success) return m.Groups[1].Value;
                }
                var data = Path.Combine(dir, name + "_Data");
                foreach (var n in new[] { "globalgamemanagers", "mainData", "data.unity3d" })
                {
                    var f = Path.Combine(data, n); if (!File.Exists(f)) continue;
                    var buf = new byte[4096]; int len;
                    using (var fs = File.OpenRead(f)) len = fs.Read(buf, 0, buf.Length);
                    var m = Regex.Match(Encoding.ASCII.GetString(buf, 0, len), @"(\d{1,4}\.\d+\.\d+)[abfp]\d+"); if (m.Success) return m.Groups[1].Value;
                }
                var ev = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileVersion;
                var em = Regex.Match(ev ?? "", @"^(\d+\.\d+\.\d+)"); if (em.Success) return em.Groups[1].Value;
            }
            catch { }
            return null;
        }

        /// <summary>Universal Fix include file for a Unity version (null if older than 5.x or unknown).</summary>
        public static string UnityIncludeFor(string unityVersion)
        {
            if (unityVersion == null) return null;
            var p = unityVersion.Split('.');
            if (p.Length < 2 || !int.TryParse(p[0], out int major) || !int.TryParse(p[1], out int minor)) return null;
            string key = major >= 2019 ? "2019" : major >= 2017 ? "2017" : major == 5 && minor >= 6 ? "56" : major == 5 ? "55" : null;
            return key == null ? null : UnityIncludes.First(u => u.key == key).ini;
        }

        /// <summary>d3dx.ini with exactly one Unity Universal Fix include enabled (the others commented out), like UnitySwitch.ps1.</summary>
        public static string ApplyUnityInclude(string ini, string target)
        {
            var names = string.Join("|", UnityIncludes.Select(u => Regex.Escape(u.ini)));
            var rx = new Regex(@"^\s*;*\s*include\s*=\s*ShaderFixes\\(" + names + @")\s*$", RegexOptions.IgnoreCase);
            var lines = ini.Replace("\r\n", "\n").Split('\n').ToList();
            bool found = false;
            for (int i = 0; i < lines.Count; i++)
            {
                var m = rx.Match(lines[i]); if (!m.Success) continue;
                bool isTarget = m.Groups[1].Value.Equals(target, StringComparison.OrdinalIgnoreCase);
                lines[i] = isTarget && !found ? "include = ShaderFixes\\" + target : ";include = ShaderFixes\\" + m.Groups[1].Value;
                if (isTarget) found = true;
            }
            if (!found)
            {
                int k = lines.FindIndex(l => l.Trim().Equals("[Include]", StringComparison.OrdinalIgnoreCase));
                if (k < 0) throw new InvalidDataException("no [Include] section in d3dx.ini");
                lines.Insert(k + 1, "include = ShaderFixes\\" + target);
            }
            return string.Join("\r\n", lines);
        }

        /// <summary>dgVoodoo2 D3D9.dll (D3D9 → D3D11) from the package, version 2.79.1 (the packages' default), or null.</summary>
        public static string DgVoodooDll(int bits)
        {
            var root = PackageRoot; if (root == null) return null;
            var f = Path.Combine(root, "Geo-11_DX9", "2.79.1", bits == 64 ? "x64" : "x86", "D3D9.dll");
            return File.Exists(f) ? f : null;
        }

        /// <summary>
        /// dgVoodoo.conf for DirectX 9 games under geo-11 (options not listed keep dgVoodoo's defaults): D3D11 output (so geo-11
        /// sees it), desktop resolution (the lenticular pattern must line up with the panel), 4 GB video memory (the 256 MB default
        /// crashes games at 4K), no watermark.
        /// </summary>
        public const string DgVoodooConf =
            "; written by OdySee for geo-11 (DirectX 9 via dgVoodoo2); options not listed keep dgVoodoo's defaults\r\n" +
            "[General]\r\nOutputAPI = d3d11_fl11_0\r\nFullScreenMode = true\r\n\r\n" +
            "[DirectX]\r\nResolution = desktop\r\nVRAM = 4GB\r\ndgVoodooWatermark = false\r\nAppControlledScreenMode = true\r\nDisableAltEnterToToggleScreenMode = true\r\n";

        private static readonly string[] GraphicsDlls = { "d3d9.dll", "d3d11.dll", "d3d12.dll", "dxgi.dll", "opengl32.dll", "vulkan-1.dll" };

        /// <summary>
        /// Graphics APIs the game imports: the exe's import tables, or, when the exe imports none (engine in a DLL, e.g.
        /// Cities in Motion: GSystem.dll → OPENGL32.dll), the import tables of the DLLs next to it.
        /// </summary>
        public static HashSet<string> GraphicsApis(string exe)
        {
            var r = new HashSet<string>(ImportNames(exe).Where(d => GraphicsDlls.Contains(d, StringComparer.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase);
            if (r.Count > 0) return r;
            try
            {
                foreach (var dll in Directory.EnumerateFiles(Path.GetDirectoryName(exe), "*.dll").Take(60))
                {
                    var n = Path.GetFileName(dll).ToLowerInvariant();
                    // proxies and API wrappers (GOG's ddraw.dll for RollerCoaster Tycoon draws through D3D9 but the game is 2D DirectDraw)
                    if (GraphicsDlls.Contains(n) || n.StartsWith("d3dcompiler") || n.StartsWith("steam_api") || n is "ddraw.dll" or "dinput.dll" or "dinput8.dll" or "dsound.dll" or "winmm.dll" or "version.dll" or "xinput1_3.dll") continue;
                    foreach (var i in ImportNames(dll)) if (GraphicsDlls.Contains(i, StringComparer.OrdinalIgnoreCase)) r.Add(i);
                }
            }
            catch { }
            return r;
        }

        /// <summary>Graphics DLL names mentioned anywhere in the exe (for APIs loaded at run time).</summary>
        public static HashSet<string> MentionedDlls(string exe)
        {
            var r = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var text = Encoding.ASCII.GetString(File.ReadAllBytes(exe));
                foreach (var dll in new[] { "d3d9.dll", "d3d11.dll", "d3d12.dll", "dxgi.dll", "opengl32.dll", "vulkan-1.dll" })
                    if (text.IndexOf(dll, StringComparison.OrdinalIgnoreCase) >= 0) r.Add(dll);
            }
            catch { }
            return r;
        }

        /// <summary>DLL names in the exe's import and delay-import tables (PE32 and PE32+).</summary>
        public static HashSet<string> ImportNames(string exe)
        {
            var r = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var b = File.ReadAllBytes(exe);
                int pe = BitConverter.ToInt32(b, 0x3C);
                if (BitConverter.ToUInt32(b, pe) != 0x00004550) return r; // "PE\0\0"
                int coff = pe + 4, nSections = BitConverter.ToUInt16(b, coff + 2), optSize = BitConverter.ToUInt16(b, coff + 16);
                int opt = coff + 20; bool plus = BitConverter.ToUInt16(b, opt) == 0x20B;
                int dataDir = opt + (plus ? 112 : 96);
                int sec = opt + optSize;
                int ToOff(uint rva)
                {
                    for (int i = 0; i < nSections; i++)
                    {
                        int h = sec + i * 40;
                        uint va = BitConverter.ToUInt32(b, h + 12), size = Math.Max(BitConverter.ToUInt32(b, h + 8), BitConverter.ToUInt32(b, h + 16)), raw = BitConverter.ToUInt32(b, h + 20);
                        if (rva >= va && rva < va + size) return (int)(rva - va + raw);
                    }
                    return -1;
                }
                string Str(int off) { int e = off; while (e < b.Length && b[e] != 0) e++; return Encoding.ASCII.GetString(b, off, e - off); }
                // import directory (index 1): 20-byte descriptors, name RVA at +12
                uint imp = BitConverter.ToUInt32(b, dataDir + 8);
                for (int o = ToOff(imp); imp != 0 && o > 0 && o + 20 <= b.Length; o += 20)
                {
                    uint nameRva = BitConverter.ToUInt32(b, o + 12); if (nameRva == 0) break;
                    int n = ToOff(nameRva); if (n > 0) r.Add(Str(n));
                }
                // delay import directory (index 13): 32-byte descriptors, name RVA at +4
                uint dly = BitConverter.ToUInt32(b, dataDir + 13 * 8);
                for (int o = ToOff(dly); dly != 0 && o > 0 && o + 32 <= b.Length; o += 32)
                {
                    uint nameRva = BitConverter.ToUInt32(b, o + 4); if (nameRva == 0) break;
                    int n = ToOff(nameRva); if (n > 0) r.Add(Str(n));
                }
            }
            catch { }
            return r;
        }
    }
}
