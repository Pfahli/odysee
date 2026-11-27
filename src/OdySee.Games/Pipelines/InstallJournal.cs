using System.Text.Json;

namespace OdySee.Games.Pipelines
{
    /// <summary>
    /// Crash-safe record of every file a pipeline adds or overwrites inside a game folder.
    /// Originals are backed up first; <see cref="Restore"/> puts the folder back exactly as it was.
    /// Journals are persisted, so an unfinished one (hub/game crash) is restored on the next hub start.
    /// </summary>
    public sealed class InstallJournal
    {
        public sealed class Entry
        {
            public string Target { get; set; }       // absolute path in the game folder
            public string Backup { get; set; }       // backup of the original, null if the file did not exist
            public bool CreatedDir { get; set; }     // Target is a directory we created
        }

        public string GameKey { get; set; }
        public string Pipeline { get; set; }
        public DateTime Created { get; set; } = DateTime.Now;
        public List<Entry> Entries { get; set; } = new();

        public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "journal");
        private string Dir => Path.Combine(Root, Sanitize(GameKey));
        private string FilePath => Path.Combine(Dir, "journal.json");

        public static InstallJournal Begin(string gameKey, string pipeline, string rootOverride = null)
        {
            var j = new InstallJournal { GameKey = gameKey, Pipeline = pipeline, _root = rootOverride };
            if (File.Exists(j.FilePathEff)) throw new InvalidOperationException("An install is already active for " + gameKey + "; restore it first.");
            Directory.CreateDirectory(j.DirEff);
            j.Save();
            return j;
        }

        private string _root;
        private string DirEff => _root == null ? Dir : Path.Combine(_root, Sanitize(GameKey));
        private string FilePathEff => Path.Combine(DirEff, "journal.json");

        /// <summary>Copies <paramref name="source"/> to <paramref name="target"/>, backing up an existing target.</summary>
        public void PlaceFile(string source, string target) => Write(target, () => File.Copy(source, target, true));

        /// <summary>Moves an existing file out of the way for the session (backed up, put back on restore).</summary>
        public void SetAside(string target) { if (File.Exists(target)) Write(target, () => File.Delete(target)); }

        public void WriteText(string target, string content) => Write(target, () => File.WriteAllText(target, content));

        /// <summary>Copies a whole directory tree (e.g. ShaderFixes) file by file.</summary>
        public void PlaceDirectory(string sourceDir, string targetDir)
        {
            EnsureDir(targetDir);
            foreach (var d in Directory.EnumerateDirectories(sourceDir, "*", SearchOption.AllDirectories))
                EnsureDir(Path.Combine(targetDir, Path.GetRelativePath(sourceDir, d)));
            foreach (var f in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
                PlaceFile(f, Path.Combine(targetDir, Path.GetRelativePath(sourceDir, f)));
        }

        private void EnsureDir(string dir)
        {
            if (Directory.Exists(dir)) return;
            Directory.CreateDirectory(dir);
            Entries.Add(new Entry { Target = dir, CreatedDir = true });
            Save();
        }

        private void Write(string target, Action write)
        {
            if (Entries.Any(e => !e.CreatedDir && string.Equals(e.Target, target, StringComparison.OrdinalIgnoreCase))) { write(); return; }
            string backup = null;
            if (File.Exists(target))
            {
                backup = Path.Combine(DirEff, "backup", Entries.Count.ToString("D4") + "_" + Path.GetFileName(target));
                Directory.CreateDirectory(Path.GetDirectoryName(backup));
                File.Copy(target, backup, true);
            }
            else EnsureDir(Path.GetDirectoryName(target));
            Entries.Add(new Entry { Target = target, Backup = backup });
            Save(); // persist BEFORE touching the game folder
            write();
        }

        /// <summary>Undo everything in reverse order and delete the journal.</summary>
        public List<string> Restore()
        {
            var problems = new List<string>();
            for (int i = Entries.Count - 1; i >= 0; i--)
            {
                var e = Entries[i];
                try
                {
                    if (e.CreatedDir) { if (Directory.Exists(e.Target) && !Directory.EnumerateFileSystemEntries(e.Target).Any()) Directory.Delete(e.Target); }
                    else if (e.Backup != null) File.Copy(e.Backup, e.Target, true);
                    else if (File.Exists(e.Target)) File.Delete(e.Target);
                }
                catch (Exception ex) { problems.Add(e.Target + ": " + ex.Message); }
            }
            if (problems.Count == 0) { try { Directory.Delete(DirEff, true); } catch (Exception ex) { problems.Add("journal cleanup: " + ex.Message); } }
            else Save();
            return problems;
        }

        public void Save() { Directory.CreateDirectory(DirEff); File.WriteAllText(FilePathEff, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }

        /// <summary>Journals left over from a crash.</summary>
        public static List<InstallJournal> FindOpen(string rootOverride = null)
        {
            string root = rootOverride ?? Root;
            var list = new List<InstallJournal>();
            if (!Directory.Exists(root)) return list;
            foreach (var f in Directory.EnumerateFiles(root, "journal.json", SearchOption.AllDirectories))
            {
                try { var j = JsonSerializer.Deserialize<InstallJournal>(File.ReadAllText(f)); j._root = rootOverride; list.Add(j); } catch { }
            }
            return list;
        }

        private static string Sanitize(string s) => string.Concat((s ?? "game").Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ':' ? '_' : c));
    }
}
