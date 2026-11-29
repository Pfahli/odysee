using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using OdySee.Games.Library;
using OdySee.Games.Pipelines;
using OdySee.Games.Profiles;

namespace OdySee.Games.Compatibility
{
    /// <summary>How a game gets 3D on the Odyssey, best first. AI (2D → 3D) is the last resort.</summary>
    public enum SupportLayer
    {
        /// <summary>Samsung supports the game natively (Odyssey 3D Hub game list).</summary>
        Native,
        /// <summary>The game has Leia SR built in and weaves itself (OpenCiM); OdySee only starts it.</summary>
        BuiltIn,
        /// <summary>wiz3D (Stereopticon): renders both eyes and weaves for SR itself; per-game profiles for 400+ games.</summary>
        Wiz3D,
        /// <summary>geo-11 (3DMigoto lineage) + SRWeave: DirectX 11, Unity, Unreal Engine 4 (DirectX 9 via dgVoodoo2).</summary>
        Geo11,
        /// <summary>OGL3D: stereo for OpenGL games (opengl32.dll proxy), weaves itself.</summary>
        Ogl3d,
        /// <summary>VK3D: stereo for Vulkan games (vulkan-1.dll proxy), weaves itself.</summary>
        Vk3d,
        /// <summary>DX12_3D: stereo for DirectX 12 games (d3d12.dll proxy), weaves itself.</summary>
        Dx12_3d,
        /// <summary>The game renders both eyes side by side through a mod (Minecraft Java: StereoCraft); OdySee weaves it.</summary>
        SbsMod,
        /// <summary>OdySee's real-time 2D → 3D converter (AI depth) — works with anything, but the depth is estimated.</summary>
        Ai,
        /// <summary>Not detected (no executable found).</summary>
        Unknown,
    }

    public sealed class SupportInfo
    {
        public SupportLayer Layer = SupportLayer.Unknown;
        /// <summary>Other layers that could work, in priority order.</summary>
        public List<SupportLayer> Alternatives = new List<SupportLayer>();
        /// <summary>Graphics API / engine as detected or listed (e.g. "Unity 6000.2", "Vulkan", "D3D 12").</summary>
        public string Api;
        /// <summary>What decided it: "Samsung list", "community list", "detected".</summary>
        public string Source;
        /// <summary>Why this layer (shown as tooltip).</summary>
        public string Reason;
        public bool AntiCheat;
        /// <summary>Started without its anti-cheat for 3D (GTA V: BattlEye off): Story Mode only, no online play.</summary>
        public bool StoryModeOnly;
        /// <summary>wiz3D's status for the game (working / mostly / partial / untested / profile) and its notes, or null.</summary>
        public string Wiz3dStatus, Wiz3dNotes;
        public string AntiCheatName;
        public string CommunityStatus;   // "untested" / "works" … from the candidate list
        public string TargetExe;

        public static string Label(SupportLayer l) => l switch
        {
            SupportLayer.Native => "Native",
            SupportLayer.BuiltIn => "Built-in 3D",
            SupportLayer.Wiz3D => "wiz3D",
            SupportLayer.Geo11 => "Geo-11",
            SupportLayer.Ogl3d => "OGL3D",
            SupportLayer.Vk3d => "VK3D",
            SupportLayer.Dx12_3d => "DX12_3D",
            SupportLayer.SbsMod => "StereoCraft",
            SupportLayer.Ai => "AI only (last resort)",
            _ => "Unknown",
        };
    }

    /// <summary>
    /// The 3D layer packages: the Geo Gaming Hub release (github.com/nautymac/GeoGamingHub) ships geo-11 (+ Unity / UE4
    /// Universal Fix, dgVoodoo2), OGL3D, VK3D, DX12_3D and DXVK in <c>Packages\</c>, plus a per-game candidate list. OdySee
    /// downloads it on request into the user's profile and never bundles it (the packages belong to their authors; OGL3D and
    /// DX12_3D are MIT, VK3D's licence is not stated).
    /// </summary>
    public static class LayerPack
    {
        public const string Version = "0.1.5";
        public const string ReleaseUrl = "https://github.com/nautymac/GeoGamingHub/releases/download/v0.1.5/GeoGamingHub_v0.1.5.zip";
        public const string Sha256 = "62cbf406847972255af4dbdf9ded19731d67a269fca8286df34e04c73cbf1daf";
        public const long SizeBytes = 116834816;
        public const string ProjectUrl = "https://github.com/nautymac/GeoGamingHub";

        public static string ToolsRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "tools", "GeoGamingHub");

        /// <summary>The release's <c>Packages</c> folder, or null if not downloaded.</summary>
        public static string PackagesDir => Find("Packages");
        /// <summary><c>data\game_candidates.json</c>, or null.</summary>
        public static string CandidatesFile { get { var d = Find("data"); var f = d == null ? null : Path.Combine(d, "game_candidates.json"); return f != null && File.Exists(f) ? f : null; } }
        public static bool IsDownloaded => PackagesDir != null;

        private static string Find(string sub)
        {
            if (!Directory.Exists(ToolsRoot)) return null;
            if (Directory.Exists(Path.Combine(ToolsRoot, sub))) return Path.Combine(ToolsRoot, sub);
            foreach (var d in Directory.EnumerateDirectories(ToolsRoot))
                if (Directory.Exists(Path.Combine(d, sub))) return Path.Combine(d, sub);
            return null;
        }

        /// <summary>Downloads the pinned release, checks its SHA-256 and unpacks it to <see cref="ToolsRoot"/>.</summary>
        public static async Task DownloadAsync(IProgress<double> progress = null, CancellationToken ct = default)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ToolsRoot));
            string zip = ToolsRoot + ".zip.part";
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) })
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
            if (hash != Sha256) { File.Delete(zip); throw new InvalidDataException("Geo Gaming Hub download is damaged (SHA-256 mismatch)"); }
            string tmp = ToolsRoot + ".tmp";
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            ZipFile.ExtractToDirectory(zip, tmp);
            if (Directory.Exists(ToolsRoot)) Directory.Delete(ToolsRoot, true);
            Directory.Move(tmp, ToolsRoot);
            File.Delete(zip);
            CandidateList.Reset();
        }
    }

    /// <summary>One entry of the community candidate list (Geo Gaming Hub, built from PCGamingWiki data).</summary>
    public sealed class Candidate
    {
        public string Title, Method, Api, Bits, Status, Note, PcgwPage;
        public int? SteamAppId;
        public List<string> Alts = new List<string>();
        public List<string> Engine = new List<string>();
    }

    /// <summary>The candidate list, loaded at run time from the downloaded layer pack (not shipped with OdySee).</summary>
    public static class CandidateList
    {
        private static List<Candidate> _all;
        private static Dictionary<int, Candidate> _bySteam;
        private static Dictionary<string, Candidate> _byTitle;

        public static void Reset() { _all = null; _bySteam = null; _byTitle = null; }

        public static IReadOnlyList<Candidate> All { get { Load(); return _all; } }

        public static Candidate Find(InstalledGame g)
        {
            Load();
            if (_all.Count == 0 || g == null) return null;
            if (g.Store == GameStore.Steam && int.TryParse(g.StoreId, out int id) && _bySteam.TryGetValue(id, out var c)) return c;
            return g.Title != null && _byTitle.TryGetValue(Norm(g.Title), out var t) ? t : null;
        }

        private static void Load()
        {
            if (_all != null) return;
            _all = new List<Candidate>(); _bySteam = new Dictionary<int, Candidate>(); _byTitle = new Dictionary<string, Candidate>();
            var f = LayerPack.CandidatesFile; if (f == null) return;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(f));
                foreach (var e in doc.RootElement.GetProperty("games").EnumerateArray())
                {
                    string S(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    List<string> L(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).ToList() : new List<string>();
                    var c = new Candidate
                    {
                        Title = S("title"), Method = S("method"), Api = S("api"), Bits = S("bits"), Status = S("status"), Note = S("note"), PcgwPage = S("pcgw_page"),
                        SteamAppId = e.TryGetProperty("steam_appid", out var sid) && sid.ValueKind == JsonValueKind.Number ? sid.GetInt32() : (int?)null,
                        Alts = L("alts"), Engine = L("engine"),
                    };
                    _all.Add(c);
                    if (c.SteamAppId is int s && !_bySteam.ContainsKey(s)) _bySteam[s] = c;
                    foreach (var t in new[] { c.Title, c.PcgwPage }) if (t != null && !_byTitle.ContainsKey(Norm(t))) _byTitle[Norm(t)] = c;
                }
            }
            catch { }
        }

        private static string Norm(string t) => new string(t.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    }

    /// <summary>
    /// GTA V (Legacy and Enhanced) can run without BattlEye: Rockstar's launcher offers "BattlEye off" for Story Mode, and the
    /// game takes the same as -nobattleye (start argument / commandline.txt). OdySee does that only for its own 3D sessions
    /// (commandline.txt is put back afterwards), so the game folder may get a 3D layer; GTA Online is not reachable then.
    /// </summary>
    public static class StoryMode
    {
        public const string Arg = "-nobattleye";

        public static bool Applies(string gameExe)
        {
            try
            {
                var dir = Path.GetDirectoryName(gameExe);
                bool gta = File.Exists(Path.Combine(dir, "PlayGTAV.exe")) || Directory.EnumerateFiles(dir, "GTA5*.exe").Any();
                return gta && AntiCheat.Detect(gameExe) == "BattlEye";
            }
            catch { return false; }
        }
    }

    /// <summary>Anti-cheat in a game folder: DLL wrappers there can get an online account banned.</summary>
    public static class AntiCheat
    {
        private static readonly (string pattern, string name)[] Markers =
        {
            ("EasyAntiCheat", "Easy Anti-Cheat"), ("BattlEye", "BattlEye"), ("BEService", "BattlEye"), ("GameGuard", "nProtect GameGuard"),
            ("nProtect", "nProtect GameGuard"), ("xigncode", "XIGNCODE3"), ("vgk", "Riot Vanguard"), ("EAAntiCheat", "EA Anti-Cheat"),
            ("anti_cheat", "anti-cheat"), ("AntiCheat", "anti-cheat"),
        };

        /// <summary>
        /// Anti-cheat that blocks unsigned DLLs in the game folder (BattlEye: "loading of the file was blocked: D3D9.dll", then
        /// the game fails to start, GTA V: 0xc000009a). No DLL layer at all there, Geo-11 and ReShade included.
        /// </summary>
        public static bool BlocksDlls(string name) => name is "BattlEye" or "Easy Anti-Cheat" or "Riot Vanguard" or "EA Anti-Cheat" or "nProtect GameGuard" or "XIGNCODE3";

        /// <summary>The anti-cheat found in or next to the game folder, or null.</summary>
        public static string Detect(string exe)
        {
            try
            {
                var dir = Path.GetDirectoryName(exe);
                var dirs = new List<string> { dir };
                var up = Directory.GetParent(dir)?.FullName; if (up != null) dirs.Add(up);
                var up2 = up == null ? null : Directory.GetParent(up)?.FullName; if (up2 != null && Path.GetFileName(dir).Equals("Win64", StringComparison.OrdinalIgnoreCase)) dirs.Add(up2);
                foreach (var d in dirs)
                    foreach (var entry in Directory.EnumerateFileSystemEntries(d))
                    {
                        var n = Path.GetFileName(entry);
                        foreach (var (p, name) in Markers)
                            if (n.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0) return name;
                        if (n.EndsWith("_BE.exe", StringComparison.OrdinalIgnoreCase)) return "BattlEye";   // GTA5_BE.exe, DayZ_BE.exe
                    }
            }
            catch { }
            return null;
        }
    }

    /// <summary>
    /// Picks the 3D layer for a game, best first: Native (Samsung) → Geo-11 → OGL3D / VK3D / DX12_3D → AI 2D → 3D.
    /// The community candidate list decides the API when it knows the game; otherwise the exe is inspected (engine files,
    /// PE imports, APIs loaded at run time). Games with anti-cheat never get a DLL wrapper (AI instead; Geo-11 only with a
    /// warning, as Geo Gaming Hub does).
    /// </summary>
    public static class LayerAdvisor
    {
        public static SupportInfo Advise(InstalledGame g, GameProfile profile, string exe)
        {
            var r = new SupportInfo { TargetExe = exe };
            if (profile?.Modes?.Any(m => m.Type == StereoModeType.SamsungHub) == true)
            {
                r.Layer = SupportLayer.Native; r.Source = "Samsung list"; r.Reason = "Samsung supports this game natively in the Odyssey 3D Hub";
                r.Alternatives.Add(SupportLayer.Ai);
                return r;
            }
            if (exe == null) { r.Layer = SupportLayer.Unknown; r.Reason = "game executable not found"; return r; }
            if (OdySee.Games.Pipelines.BuiltInStereo.Supports(g, exe))
            {
                // Leia SR built in (OpenCiM): the game weaves itself, a wrapper would only get in its way
                r.Layer = SupportLayer.BuiltIn; r.Source = "built in"; r.Api = "Vulkan / OpenGL";
                r.Reason = "Leia SR built into the game: it renders both eyes and weaves for the Odyssey itself (Stereo 3D in its graphics settings)";
                r.Alternatives.Add(SupportLayer.Ai);
                return r;
            }
            if (XboxScanner.Protected(exe))
            {
                // no layer can be placed there anyway; reading these exes (several GB for Flight Simulator) made the scan take a minute
                r.Layer = SupportLayer.Ai; r.Source = "detected";
                r.Reason = "installed in the protected Xbox app folder: no in-game 3D layer can be placed next to it, the 2D → 3D converter works";
                return r;
            }

            var cand = CandidateList.Find(g);
            var (kind, bits, uv, target) = Geo11Setup.Detect(exe);
            r.TargetExe = target;
            var imports = Geo11Setup.GraphicsApis(target);
            var mentioned = Geo11Setup.MentionedDlls(target);
            r.AntiCheatName = AntiCheat.Detect(target); r.AntiCheat = r.AntiCheatName != null;

            // API candidates in priority order
            var layers = new List<SupportLayer>();
            void Add(SupportLayer l) { if (!layers.Contains(l)) layers.Add(l); }
            string method = cand?.Method;
            if (method != null)
            {
                r.Source = "community list"; r.CommunityStatus = cand.Status; r.Api = cand.Api;
                foreach (var m in new[] { method }.Concat(cand.Alts)) Add(FromMethod(m, kind));
            }
            else r.Source = "detected";
            // what the exe itself says
            switch (kind)
            {
                case Geo11Setup.Kind.Unity: Add(SupportLayer.Geo11); r.Api ??= "Unity " + uv; break;
                case Geo11Setup.Kind.Ue4: Add(SupportLayer.Geo11); r.Api ??= "Unreal Engine 4"; break;
                case Geo11Setup.Kind.Ue5: Add(SupportLayer.Dx12_3d); r.Api ??= "Unreal Engine 5 (DirectX 12)"; break;
                case Geo11Setup.Kind.Dx11: Add(SupportLayer.Geo11); r.Api ??= "DirectX 11"; break;
                case Geo11Setup.Kind.Dx9: Add(SupportLayer.Geo11); r.Api ??= "DirectX 9"; break;
            }
            bool Uses(string dll) => imports.Contains(dll) || mentioned.Contains(dll);
            // Java games (Minecraft: Java Edition): LWJGL loads OpenGL at run time, javaw.exe itself names no graphics API
            if (string.Equals(Path.GetFileName(target), "javaw.exe", StringComparison.OrdinalIgnoreCase))
            {
                // Minecraft: Java Edition: true stereo from the StereoCraft mod in OdySee's own launcher profile (OGL3D stays on the loading screen with 26.x)
                if (OdySee.Games.Pipelines.MinecraftStereo.IsMinecraftJava(g, target) && OdySee.Games.Pipelines.MinecraftStereo.IsSetUp) Add(SupportLayer.SbsMod);
                Add(SupportLayer.Ogl3d); r.Api ??= "OpenGL (Java)";
            }
            if (Uses("vulkan-1.dll")) { Add(SupportLayer.Vk3d); r.Api ??= "Vulkan"; }
            if (Uses("opengl32.dll")) { Add(SupportLayer.Ogl3d); r.Api ??= "OpenGL"; }
            if (Uses("d3d12.dll")) { Add(SupportLayer.Dx12_3d); r.Api ??= "DirectX 12"; }
            layers.RemoveAll(l => l == SupportLayer.Unknown || l == SupportLayer.Ai);

            // drop what cannot work here
            layers.RemoveAll(l => (l == SupportLayer.Vk3d || l == SupportLayer.Dx12_3d) && bits == 32);  // 64-bit only
            if (r.AntiCheat) layers.RemoveAll(l => l == SupportLayer.Ogl3d || l == SupportLayer.Vk3d || l == SupportLayer.Dx12_3d);
            r.StoryModeOnly = r.AntiCheat && StoryMode.Applies(target);   // GTA V: started without BattlEye, Story Mode only
            if (r.AntiCheat && AntiCheat.BlocksDlls(r.AntiCheatName) && !r.StoryModeOnly) layers.RemoveAll(l => l == SupportLayer.Geo11);   // blocked anyway: the game would not start
            bool sealedDir = XboxScanner.Protected(target);                     // Xbox app folder: nothing can be placed next to the exe
            if (sealedDir) layers.Clear();
            // order: geo-11 first; among the wrappers, the API the exe uses most (Transport Fever 3: Vulkan main, OpenGL fallback)
            var weight = ApiWeights(target);
            // wiz3D first: for a game its compatibility list rates working / mostly working (or a profile for the exe); with
            // anti-cheat only where the game has an offline Story Mode (GTA V)
            var wz = OdySee.Games.Pipelines.Wiz3d.IsDownloaded ? OdySee.Games.Pipelines.Wiz3d.Find(g, target) : null;
            bool wizOk = wz != null && (wz.Recommended || wz.Status == "profile") && OdySee.Games.Pipelines.Wiz3d.InstallDir(wz, target, r.Api) != null
                && (!r.AntiCheat || r.StoryModeOnly) && !sealedDir;
            if (wizOk) { Add(SupportLayer.Wiz3D); r.Wiz3dStatus = wz.Status; r.Wiz3dNotes = wz.Notes; }
            else if (wz != null && wz.Status is "partial" or "untested") r.Wiz3dStatus = wz.Status;   // offered as an alternative below
            layers = layers.OrderBy(l => l == SupportLayer.Wiz3D || l == SupportLayer.SbsMod ? 0 : l == SupportLayer.Geo11 ? 1 : 2)
                           .ThenByDescending(l => l == SupportLayer.Vk3d ? weight.vk : l == SupportLayer.Ogl3d ? weight.gl : l == SupportLayer.Dx12_3d ? weight.dx12 : 0)
                           .ThenBy(l => (int)l).ToList();
            if (layers.Count > 0 && layers[0] == SupportLayer.Vk3d) r.Api = r.Api == "OpenGL" ? "Vulkan (OpenGL fallback)" : r.Api;

            r.Layer = layers.Count > 0 ? layers[0] : SupportLayer.Ai;
            r.Alternatives = layers.Skip(1).Append(SupportLayer.Ai).Distinct().Where(l => l != r.Layer).ToList();
            if (!wizOk && r.Wiz3dStatus != null && OdySee.Games.Pipelines.Wiz3d.InstallDir(wz, target, r.Api) != null && (!r.AntiCheat || r.StoryModeOnly) && !sealedDir)
                r.Alternatives.Insert(0, SupportLayer.Wiz3D);   // listed, not confirmed: the player can pick it
            r.Reason = r.Layer switch
            {
                SupportLayer.Wiz3D => "wiz3D (" + (r.Wiz3dStatus == "profile" ? "profile for this game" : "listed as " + r.Wiz3dStatus) + "): renders both eyes and weaves for the Odyssey"
                    + (string.IsNullOrEmpty(r.Wiz3dNotes) ? "" : " — " + r.Wiz3dNotes.Replace("`", "")),
                SupportLayer.Geo11 => kind switch
                {
                    Geo11Setup.Kind.Unity => $"Unity {uv}: geo-11 with the Unity Universal Fix",
                    Geo11Setup.Kind.Ue4 => "Unreal Engine 4: geo-11 with the UE4 Universal Fix 2 (-dx11)",
                    Geo11Setup.Kind.Dx9 => "DirectX 9: geo-11 through dgVoodoo2",
                    _ => "DirectX 11: geo-11 (generic)",
                } + (r.StoryModeOnly ? " — Story Mode only: OdySee starts it without BattlEye (GTA Online needs BattlEye)" : r.AntiCheat ? $" — {r.AntiCheatName} found: risk for online accounts" : ""),
                SupportLayer.Ogl3d => r.Api == "OpenGL (Java)" ? "OpenGL: OGL3D wrapper (Minecraft 26: the picture stays on the loading screen, not working yet)" : "OpenGL: OGL3D wrapper",
                SupportLayer.Vk3d => "Vulkan: VK3D wrapper (generic stereo without a game fix)",
                SupportLayer.SbsMod => "Minecraft: the StereoCraft mod renders both eyes side by side (launcher profile \"OdySee 3D\"), OdySee weaves them for the Odyssey",
                SupportLayer.Dx12_3d => "DirectX 12: DX12_3D wrapper (DLSS reaches only one eye: use FSR/XeSS)",
                _ when sealedDir => "installed in the protected Xbox app folder: no in-game 3D layer can be placed next to it, the 2D → 3D converter works",
                _ => r.AntiCheat && AntiCheat.BlocksDlls(r.AntiCheatName) ? $"{r.AntiCheatName} blocks DLLs in the game folder: no in-game 3D layer, the 2D → 3D converter is safe"
                   : r.AntiCheat ? $"{r.AntiCheatName} found: no DLL wrappers, the 2D → 3D converter is safe" : "no stereo layer fits this game: the 2D → 3D converter (AI depth) works with anything",
            };
            return r;
        }

        /// <summary>How often the exe names each API (case-insensitive): a rough measure of which renderer is the main one.</summary>
        private static (int vk, int gl, int dx12) ApiWeights(string exe)
        {
            try
            {
                var t = System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(exe)).ToLowerInvariant();
                int Count(string w) { int n = 0, i = 0; while ((i = t.IndexOf(w, i, StringComparison.Ordinal)) >= 0) { n++; i += w.Length; } return n; }
                return (Count("vulkan"), Count("opengl"), Count("d3d12"));
            }
            catch { return (0, 0, 0); }
        }

        /// <summary>The layer the community list names for a game that is not installed (no exe to look at); null when unlisted.</summary>
        public static SupportInfo FromList(InstalledGame g)
        {
            var c = CandidateList.Find(g);
            if (c?.Method == null) return null;
            var l = FromMethod(c.Method, Geo11Setup.Kind.Unknown);
            return new SupportInfo { Layer = l == SupportLayer.Unknown ? SupportLayer.Ai : l, Source = "community list", Api = c.Api, CommunityStatus = c.Status, Reason = l is SupportLayer.Unknown or SupportLayer.Ai ? "community list: no stereo layer named, the 2D → 3D converter works" : "community list: " + SupportInfo.Label(l) + " should give true stereo (" + (c.Api ?? c.Method) + ")" };
        }

        private static SupportLayer FromMethod(string m, Geo11Setup.Kind kind) => (m ?? "").ToLowerInvariant() switch
        {
            "unity" or "ue4" or "dx11" or "dx9" => SupportLayer.Geo11,
            "opengl" => SupportLayer.Ogl3d,
            "vulkan" => SupportLayer.Vk3d,
            "dx12" => SupportLayer.Dx12_3d,
            _ => SupportLayer.Unknown, // tridef (needs TriDef 3D), old, none, unknown
        };
    }
}
