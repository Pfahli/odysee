using System.Text.Json;
using System.Text.Json.Serialization;
using OdySee.Games.Library;

namespace OdySee.Games.Profiles
{
    /// <summary>Stereo technique for a game. See docs/08-hub-architecture.md Â§3.</summary>
    public enum StereoModeType { Wiz3D, Geo11, ReshadeDepth, NativeSbs, SamsungHub, SbsPlayer, Ogl3d, Vk3d, Dx12_3d, Ai2D, BuiltIn }

    public sealed class ProfileMatch
    {
        public int? SteamAppId { get; set; }
        public string EpicAppName { get; set; }
        public string GogId { get; set; }
        /// <summary>Executable file names (case-insensitive), searched recursively under the install dir.</summary>
        public List<string> Exe { get; set; } = new();
    }

    public sealed class StereoMode
    {
        public StereoModeType Type { get; set; }
        /// <summary>Geo-11: name of a fix folder inside the user's fix library (Settings â†’ Tools â†’ Geo-11 fixes).</summary>
        public string Fix { get; set; }
        /// <summary>Geo-11: d3dx.ini overrides, section â†’ key â†’ value.</summary>
        public Dictionary<string, Dictionary<string, string>> IniOverrides { get; set; }
        /// <summary>ReShade: effect file name (must exist in the user's ReShade shader folder), e.g. Rendepth.fx.</summary>
        public string Shader { get; set; }
        /// <summary>ReShade: technique to enable, e.g. "Rendepth@Rendepth.fx".</summary>
        public string Technique { get; set; }
        /// <summary>ReShade: preset values for the effect section.</summary>
        public Dictionary<string, string> Preset { get; set; }
        /// <summary>ReShade/Geo-11 injection DLL name, e.g. dxgi.dll / d3d11.dll (default per pipeline).</summary>
        public string ProxyDll { get; set; }
        /// <summary>Samsung Hub: "Ultimate" or "Normal" (UEVR tier).</summary>
        public string Tier { get; set; }
        /// <summary>Extra command-line args for the game.</summary>
        public string Args { get; set; }
        public string Notes { get; set; }
    }

    public sealed class GraphicsHints
    {
        /// <summary>Null = don't touch. TrueGame forces 60 fps on UE4 profiles; we deliberately don't.</summary>
        public int? FpsCap { get; set; }
        public bool? Vsync { get; set; }
        /// <summary>"exclusive", "borderless" or null.</summary>
        public string Fullscreen { get; set; }
    }

    public sealed class GameProfile
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public ProfileMatch Match { get; set; } = new();
        public List<StereoMode> Modes { get; set; } = new();
        public GraphicsHints Graphics { get; set; } = new();
        /// <summary>Where the data came from (own testing, community list, Samsung GameInfo metadata â€¦).</summary>
        public string Source { get; set; }
        public string Notes { get; set; }
        /// <summary>Displays this profile was tested on, e.g. "Samsung Odyssey 3D G90XF".</summary>
        public List<string> TestedOn { get; set; } = new();

        public bool Matches(InstalledGame g)
        {
            if (Match == null) return false;
            if (g.Store == GameStore.Steam && Match.SteamAppId.HasValue && g.StoreId == Match.SteamAppId.Value.ToString()) return true;
            if (g.Store == GameStore.Epic && Match.EpicAppName != null && string.Equals(g.StoreId, Match.EpicAppName, StringComparison.OrdinalIgnoreCase)) return true;
            if (g.Store == GameStore.Gog && Match.GogId != null && g.StoreId == Match.GogId) return true;
            return false;
        }
    }

    /// <summary>Loads/saves the open profile database: one JSON file per game in a folder (built-in + user overrides).</summary>
    public sealed class ProfileDatabase
    {
        public static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
        };

        private readonly Dictionary<string, GameProfile> _byId = new(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyCollection<GameProfile> All => _byId.Values;
        public List<string> Errors { get; } = new();

        /// <summary>Later folders override earlier ones (built-in â†’ community â†’ user).</summary>
        public static ProfileDatabase Load(params string[] folders)
        {
            var db = new ProfileDatabase();
            foreach (var dir in folders.Where(Directory.Exists))
                foreach (var f in Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories))
                {
                    try
                    {
                        var p = JsonSerializer.Deserialize<GameProfile>(File.ReadAllText(f), Json);
                        if (p?.Id == null) { db.Errors.Add(f + ": missing id"); continue; }
                        db._byId[p.Id] = p;
                    }
                    catch (Exception ex) { db.Errors.Add(f + ": " + ex.Message); }
                }
            return db;
        }

        public GameProfile Find(InstalledGame g)
        {
            var hit = _byId.Values.FirstOrDefault(p => p.Matches(g));
            if (hit != null || !Directory.Exists(g.InstallDir)) return hit;
            // the game folder's exe names, listed once (not one folder walk per profile: 125 walks of a big game took a minute)
            HashSet<string> names = null;
            bool Has(string e)
            {
                string n = ExeName((e ?? "").Trim().TrimStart('\\', '/'));
                if (n.IndexOfAny(new[] { '\\', '/' }) >= 0) return FindExe(g.InstallDir, n) != null;   // relative path: one check
                names ??= ExeNames(g.InstallDir);
                return names.Contains(n);
            }
            return _byId.Values.FirstOrDefault(p => p.Match?.Exe?.Count > 0 && p.Match.Exe.Any(Has));
        }

        private static HashSet<string> ExeNames(string dir)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 5, MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true }))
                    set.Add(Path.GetFileName(f));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return set;
        }

        public static string ExeName(string e) => e.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? e : e + ".exe";

        /// <summary>Resolves a profile exe entry: a bare name (searched up to 5 levels deep) or a path relative to the install dir.</summary>
        public static string FindExe(string installDir, string entry)
        {
            if (string.IsNullOrWhiteSpace(entry) || string.IsNullOrEmpty(installDir) || !Directory.Exists(installDir)) return null;
            string e = ExeName(entry.Trim().TrimStart('\\', '/'));
            try
            {
                if (e.IndexOfAny(new[] { '\\', '/' }) >= 0)
                {
                    string full = Path.Combine(installDir, e.Replace('/', '\\'));
                    return File.Exists(full) ? full : null;
                }
                return Directory.EnumerateFiles(installDir, e, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 5, MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true }).FirstOrDefault();
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        public GameProfile Get(string id) => _byId.TryGetValue(id, out var p) ? p : null;

        public static void Save(GameProfile p, string folder)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, p.Id + ".json"), JsonSerializer.Serialize(p, Json));
        }

        public static string Slug(string title) =>
            new string((title ?? "game").ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-').Replace("--", "-");
    }
}

