using System.Text.Json;

namespace OdySee.Games.Profiles
{
    /// <summary>
    /// Converts Samsung's GameInfo.json (Odyssey 3D Hub "GameAssets" module) into OdySee profiles with a
    /// <c>samsung-hub</c> mode. The output is written to the user's local profile folder only. Samsung's data is
    /// never committed to the OdySee repo.
    /// Format (observed, GameAssets 1.6.261105): { Version, Games:[{ Id, Status, GameInfo:{ Title, Tier, ExeName (comma list),
    /// SteamAppID:{Demo,Official}, RegistryInfo, … }, Parameters:[…] }] }. "Ultimate" titles carry "-Odyssey3DForceEnabled=true"
    /// (native in-game Odyssey 3D support); "Normal" titles use UEVR injection.
    /// </summary>
    public static class SamsungGameInfoImporter
    {
        public static readonly string[] DefaultLocations =
        {
            @"C:\Program Files\Odyssey 3D Hub\Odyssey3DHubUI_Data\StreamingAssets\GameInfo.json",
        };

        public static List<GameProfile> Import(string path)
        {
            var root = JsonDocument.Parse(File.ReadAllText(path).TrimStart('\uFEFF')).RootElement;
            string version = root.TryGetProperty("Version", out var v) ? v.ToString() : "?";
            var list = new List<GameProfile>();
            foreach (var g in root.GetProperty("Games").EnumerateArray())
            {
                if (!g.TryGetProperty("GameInfo", out var gi)) continue;
                string title = Str(gi, "Title");
                if (string.IsNullOrWhiteSpace(title)) continue;
                string status = Str(g, "Status");
                if (status == "Upcoming") continue;
                var p = new GameProfile
                {
                    Id = "samsung-" + ProfileDatabase.Slug(title),
                    Title = title,
                    Source = $"Samsung GameInfo {version} (imported locally from the Odyssey 3D Hub)",
                };
                if (gi.TryGetProperty("SteamAppID", out var sa) && int.TryParse(Str(sa, "Official"), out int appId)) p.Match.SteamAppId = appId;
                foreach (var e in (Str(gi, "ExeName") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) p.Match.Exe.Add(e);
                var args = g.TryGetProperty("Parameters", out var pa) && pa.ValueKind == JsonValueKind.Array
                    ? string.Join(" ", pa.EnumerateArray().Select(x => x.ToString())) : null;
                string tier = Str(gi, "Tier") ?? "Normal";
                p.Modes.Add(new StereoMode
                {
                    Type = StereoModeType.SamsungHub, Tier = tier, Args = string.IsNullOrEmpty(args) ? null : args,
                    Notes = tier == "Ultimate" ? "Native Odyssey 3D support in the game (launched with its 3D flag)" : "UEVR injection by Samsung's GameLauncher",
                });
                p.Notes = Str(gi, "Platform");
                p.TestedOn.Add("Samsung Odyssey 3D (per Samsung's list)");
                list.Add(p);
            }
            return list;
        }

        public static int ImportTo(string gameInfoPath, string userProfileDir)
        {
            string dir = Path.Combine(userProfileDir, "samsung");
            var profiles = Import(gameInfoPath);
            foreach (var p in profiles) ProfileDatabase.Save(p, dir);
            return profiles.Count;
        }

        private static string Str(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }
}
