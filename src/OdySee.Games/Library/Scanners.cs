using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace OdySee.Games.Library
{
    public enum GameStore { Manual, Steam, Epic, Gog }

    /// <summary>An installed game found on this PC.</summary>
    public sealed class InstalledGame
    {
        public GameStore Store { get; set; }
        public string StoreId { get; set; }          // Steam appid, Epic AppName, GOG id
        public string Title { get; set; }
        public string InstallDir { get; set; }
        public string LaunchExe { get; set; }        // full path when known
        public string Key => Store + ":" + (StoreId ?? InstallDir);
        public override string ToString() => $"[{Store}] {Title} ({StoreId}) {InstallDir}";
    }

    public interface IGameScanner { GameStore Store { get; } IEnumerable<InstalledGame> Scan(); }

    /// <summary>Minimal Valve KeyValues (VDF/ACF) reader: enough for libraryfolders.vdf and appmanifest_*.acf.</summary>
    public static class Vdf
    {
        public sealed class Node : Dictionary<string, object>
        {
            public Node() : base(StringComparer.OrdinalIgnoreCase) { }
            public string Str(string k) => TryGetValue(k, out var v) ? v as string : null;
            public Node Obj(string k) => TryGetValue(k, out var v) ? v as Node : null;
        }

        private static readonly Regex Tok = new Regex("\"((?:[^\"\\\\]|\\\\.)*)\"|([{}])", RegexOptions.Compiled);

        public static Node Parse(string text)
        {
            var root = new Node(); var stack = new Stack<Node>(); stack.Push(root); string pendingKey = null;
            foreach (Match m in Tok.Matches(text))
            {
                if (m.Groups[2].Success)
                {
                    if (m.Groups[2].Value == "{") { var n = new Node(); if (pendingKey != null) stack.Peek()[pendingKey] = n; stack.Push(n); pendingKey = null; }
                    else if (stack.Count > 1) stack.Pop();
                    continue;
                }
                string s = Regex.Unescape(m.Groups[1].Value);
                if (pendingKey == null) pendingKey = s; else { stack.Peek()[pendingKey] = s; pendingKey = null; }
            }
            return root;
        }
    }

    public sealed class SteamScanner : IGameScanner
    {
        public GameStore Store => GameStore.Steam;
        public string SteamRootOverride { get; set; }

        public static string FindSteamRoot()
        {
            foreach (var path in new[] { @"SOFTWARE\WOW6432Node\Valve\Steam", @"SOFTWARE\Valve\Steam" })
                using (var k = Registry.LocalMachine.OpenSubKey(path))
                    if (k?.GetValue("InstallPath") is string p && Directory.Exists(p)) return p;
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                if (k?.GetValue("SteamPath") is string p && Directory.Exists(p)) return p.Replace('/', '\\');
            return null;
        }

        public IEnumerable<InstalledGame> Scan()
        {
            string root = SteamRootOverride ?? FindSteamRoot();
            if (root == null) yield break;
            var libs = new List<string> { root };
            string lf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (File.Exists(lf))
            {
                var folders = Vdf.Parse(File.ReadAllText(lf)).Obj("libraryfolders");
                if (folders != null)
                    foreach (var kv in folders)
                        if (kv.Value is Vdf.Node n && n.Str("path") is string p) libs.Add(p);
                        else if (kv.Value is string s && Directory.Exists(s)) libs.Add(s); // old format
            }
            foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string apps = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(apps)) continue;
                foreach (var acf in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
                {
                    Vdf.Node st;
                    try { st = Vdf.Parse(File.ReadAllText(acf)).Obj("AppState"); } catch { continue; }
                    if (st == null) continue;
                    string dir = Path.Combine(apps, "common", st.Str("installdir") ?? "");
                    if (!Directory.Exists(dir)) continue;
                    string id = st.Str("appid");
                    if (id == "228980") continue; // Steamworks Common Redistributables
                    yield return new InstalledGame { Store = GameStore.Steam, StoreId = id, Title = st.Str("name"), InstallDir = dir };
                }
            }
        }
    }

    public sealed class EpicScanner : IGameScanner
    {
        public GameStore Store => GameStore.Epic;
        public string ManifestDirOverride { get; set; }

        public IEnumerable<InstalledGame> Scan()
        {
            string dir = ManifestDirOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");
            if (!Directory.Exists(dir)) yield break;
            foreach (var f in Directory.EnumerateFiles(dir, "*.item"))
            {
                JsonElement r;
                try { r = JsonDocument.Parse(File.ReadAllText(f)).RootElement; } catch { continue; }
                string S(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                string loc = S("InstallLocation");
                if (loc == null || !Directory.Exists(loc)) continue;
                // Skip engines, plugins and tools: real games carry "games" in AppCategories.
                if (r.TryGetProperty("AppCategories", out var cats) && cats.ValueKind == JsonValueKind.Array &&
                    !cats.EnumerateArray().Any(c => string.Equals(c.GetString(), "games", StringComparison.OrdinalIgnoreCase))) continue;
                string exe = S("LaunchExecutable");
                yield return new InstalledGame
                {
                    Store = GameStore.Epic, StoreId = S("AppName"), Title = S("DisplayName"), InstallDir = loc,
                    LaunchExe = exe != null ? Path.Combine(loc, exe) : null,
                };
            }
        }
    }

    public sealed class GogScanner : IGameScanner
    {
        public GameStore Store => GameStore.Gog;
        public IEnumerable<InstalledGame> Scan()
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games") ?? Registry.LocalMachine.OpenSubKey(@"SOFTWARE\GOG.com\Games");
            if (k == null) yield break;
            foreach (var id in k.GetSubKeyNames())
            {
                using var g = k.OpenSubKey(id);
                string path = g?.GetValue("path") as string;
                if (path == null || !Directory.Exists(path)) continue;
                string exe = g.GetValue("exe") as string;
                yield return new InstalledGame
                {
                    Store = GameStore.Gog, StoreId = id, Title = g.GetValue("gameName") as string ?? id, InstallDir = path,
                    LaunchExe = exe != null && File.Exists(exe) ? exe : null,
                };
            }
        }
    }

    /// <summary>Runs every scanner; one failing store never breaks the others.</summary>
    public sealed class GameLibrary
    {
        public List<IGameScanner> Scanners { get; } = new List<IGameScanner> { new SteamScanner(), new EpicScanner(), new GogScanner() };

        public List<InstalledGame> ScanAll(Action<string> log = null)
        {
            var all = new List<InstalledGame>();
            foreach (var s in Scanners)
            {
                try { var found = s.Scan().ToList(); all.AddRange(found); log?.Invoke($"{s.Store}: {found.Count} games"); }
                catch (Exception ex) { log?.Invoke($"{s.Store}: scan failed: {ex.Message}"); }
            }
            return all.OrderBy(g => g.Title, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
