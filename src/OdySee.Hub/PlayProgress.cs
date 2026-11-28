using System.IO;
using System.Text.Json;

namespace OdySee.HubApp
{
    /// <summary>
    /// How far each video was watched (position and length, per file or link), so the player continues where it stopped and the
    /// library tiles show a progress bar. Kept in %LOCALAPPDATA%\OdySee\library\progress.json. Finished videos (95 %) are dropped.
    /// </summary>
    public static class PlayProgress
    {
        public sealed class Entry { public double Position { get; set; } public double Duration { get; set; } public DateTime Updated { get; set; } }

        private static readonly object Gate = new();
        private static Dictionary<string, Entry> _map;
        private static string FilePath => Path.Combine(MediaLibrary.Dir, "progress.json");

        private static Dictionary<string, Entry> Map()
        {
            if (_map != null) return _map;
            try { _map = File.Exists(FilePath) ? JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(FilePath)) : null; } catch { }
            _map = new Dictionary<string, Entry>(_map ?? new Dictionary<string, Entry>(), StringComparer.OrdinalIgnoreCase);
            return _map;
        }

        /// <summary>Notes the position while a video plays (not saved to disk until <see cref="Save"/>).</summary>
        public static void Note(string key, double position, double duration)
        {
            if (string.IsNullOrEmpty(key) || duration < 60 || position < 0) return;   // short clips are not worth resuming
            lock (Gate)
            {
                if (position >= duration * 0.95) Map().Remove(key);            // watched to the end: finished
                else if (position >= 20) Map()[key] = new Entry { Position = position, Duration = duration, Updated = DateTime.Now };
            }
        }

        public static void Save()
        {
            lock (Gate)
            {
                if (_map == null) return;
                try { Directory.CreateDirectory(MediaLibrary.Dir); File.WriteAllText(FilePath, JsonSerializer.Serialize(_map)); } catch { }
            }
        }

        /// <summary>Forgets where a video stopped ("From the start").</summary>
        public static void Forget(string key) { if (string.IsNullOrEmpty(key)) return; lock (Gate) Map().Remove(key); Save(); }

        /// <summary>Where to continue (a few seconds before the stop), or 0.</summary>
        public static double ResumeAt(string key)
        {
            if (string.IsNullOrEmpty(key)) return 0;
            lock (Gate) return Map().TryGetValue(key, out var e) && e.Position >= 20 ? Math.Max(0, e.Position - 5) : 0;
        }

        /// <summary>The watched share 0..1 for the tile's bar (0: not started or finished).</summary>
        public static float Share(string key)
        {
            if (string.IsNullOrEmpty(key)) return 0;
            if (Demo.On) return Demo.IsDemoFile(key) ? Demo.Share(key) : 0;
            lock (Gate) return Map().TryGetValue(key, out var e) && e.Duration > 0 ? (float)Math.Clamp(e.Position / e.Duration, 0, 1) : 0;
        }
    }
}
