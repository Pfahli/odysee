using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace OdySee.Games.Library
{
    public enum GameStore { Manual, Steam, Epic, Gog, Xbox }

    /// <summary>An installed game found on this PC.</summary>
    public sealed class InstalledGame
    {
        public GameStore Store { get; set; }
        public string StoreId { get; set; }          // Steam appid, Epic AppName, GOG id
        public string Title { get; set; }
        public string InstallDir { get; set; }
        public string LaunchExe { get; set; }        // full path when known
        /// <summary>Started through the shell instead of the exe (Xbox app games: shell:AppsFolder\Family!App).</summary>
        public string LaunchUri { get; set; }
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

    /// <summary>
    /// Games from the Xbox app / Microsoft Store (GDK games: Minecraft, Flight Simulator …). The installed packages are listed
    /// in the app model repository; a package with a MicrosoftGame.config is a game, and that file names the real exe. They are
    /// started through their app link. Minecraft: Java Edition runs in the Java runtime the Minecraft Launcher keeps in its
    /// local cache, so that javaw.exe is the game exe (an OpenGL game).
    /// </summary>
    public sealed class XboxScanner : IGameScanner
    {
        public GameStore Store => GameStore.Xbox;
        private const string Repo = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
        private const string LauncherPackage = "Microsoft.4297127D64EC6";        // the Minecraft Launcher: a launcher, not a game

        public IEnumerable<InstalledGame> Scan()
        {
            using var k = Registry.CurrentUser.OpenSubKey(Repo);
            if (k == null) yield break;
            var best = new Dictionary<string, (Version v, InstalledGame g)>(StringComparer.OrdinalIgnoreCase);
            foreach (var full in k.GetSubKeyNames())
            {
                var parts = full.Split('_');
                if (parts.Length < 5 || parts[0].Equals(LauncherPackage, StringComparison.OrdinalIgnoreCase)) continue;
                InstalledGame g = null;
                try { g = Read(k, full, parts); } catch { }
                if (g == null) continue;
                Version.TryParse(parts[1], out var v);
                string family = parts[0] + "_" + parts[^1];
                if (!best.TryGetValue(family, out var old) || (v ?? new Version()) > (old.v ?? new Version())) best[family] = (v, g);
            }
            foreach (var x in best.Values) yield return x.g;
        }

        private static InstalledGame Read(RegistryKey repo, string full, string[] parts)
        {
            using var p = repo.OpenSubKey(full);
            string dir = p?.GetValue("PackageRootFolder") as string, name = p?.GetValue("DisplayName") as string;
            if (dir == null || !Directory.Exists(dir)) return null;
            string cfg = Path.Combine(dir, "MicrosoftGame.config");
            if (!File.Exists(cfg)) return null;                                   // not a game
            var doc = System.Xml.Linq.XDocument.Load(cfg);
            var exe = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Executable");
            string exeName = exe?.Attribute("Name")?.Value, appId = exe?.Attribute("Id")?.Value;
            if (string.IsNullOrEmpty(appId))                                     // the app id from the package manifest
            {
                string man = Path.Combine(dir, "AppxManifest.xml");
                if (File.Exists(man)) appId = System.Xml.Linq.XDocument.Load(man).Descendants().FirstOrDefault(e => e.Name.LocalName == "Application")?.Attribute("Id")?.Value;
            }
            if (string.IsNullOrEmpty(appId)) return null;
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) name = parts[0];
            string family = parts[0] + "_" + parts[^1];
            var g = new InstalledGame
            {
                Store = GameStore.Xbox, StoreId = family + "!" + appId, Title = name, InstallDir = dir,
                LaunchUri = "shell:AppsFolder\\" + family + "!" + appId,
            };
            string real = exeName != null ? Path.Combine(dir, exeName) : null;
            if (real != null && File.Exists(real) && !exeName.Contains("Placeholder", StringComparison.OrdinalIgnoreCase)) g.LaunchExe = real;
            if (parts[0].Equals("Microsoft.MinecraftJavaEdition", StringComparison.OrdinalIgnoreCase))
            {
                var java = MinecraftJava();
                if (java == null) return g;                                      // never played yet: the runtime comes with the first start
                g.LaunchExe = java; g.InstallDir = Path.GetDirectoryName(java);
                // the Java Edition app is only a stub that opens the download website: the game starts from the Minecraft Launcher
                g.LaunchUri = "shell:AppsFolder\\" + LauncherPackage + "_8wekyb3d8bbwe!Minecraft";
            }
            return g;
        }

        /// <summary>The newest javaw.exe of the Java runtimes the Minecraft Launcher downloaded.</summary>
        public static string MinecraftJava()
        {
            var roots = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", LauncherPackage + "_8wekyb3d8bbwe", "LocalCache", "Local", "runtime"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft", "runtime"),
            };
            // the Java the newest installed Minecraft version asks for (versions\<id>\<id>.json: javaVersion.component); the
            // launcher downloads a new runtime when a version needs one (26.x: java-runtime-epsilon), so the newest file is not it
            try
            {
                string versions = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft", "versions");
                var newest = Directory.Exists(versions) ? new DirectoryInfo(versions).GetDirectories().OrderByDescending(d => d.LastWriteTimeUtc)
                    .Select(d => Path.Combine(d.FullName, d.Name + ".json")).FirstOrDefault(File.Exists) : null;
                if (newest != null)
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(newest));
                    if (doc.RootElement.TryGetProperty("javaVersion", out var jv) && jv.TryGetProperty("component", out var comp) && comp.GetString() is string c)
                        foreach (var r in roots)
                        {
                            string javaw = Path.Combine(r, c, "windows-x64", c, "bin", "javaw.exe");
                            if (File.Exists(javaw)) return javaw;
                        }
                }
            }
            catch { }
            var opts = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 5, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
            return roots.Where(Directory.Exists).SelectMany(r => Directory.EnumerateFiles(r, "javaw.exe", opts))
                .OrderByDescending(f => File.GetLastWriteTimeUtc(f)).FirstOrDefault();
        }

        /// <summary>Inside the protected app folder (WindowsApps, XboxGames): nothing can be placed next to the exe there.</summary>
        public static bool Protected(string exe) =>
            exe != null && (exe.Contains("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) || exe.Contains("\\XboxGames\\", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Runs every scanner; one failing store never breaks the others.</summary>
    public sealed class GameLibrary
    {
        public List<IGameScanner> Scanners { get; } = new List<IGameScanner> { new SteamScanner(), new EpicScanner(), new GogScanner(), new XboxScanner() };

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
