using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OdySee.Convert
{
    /// <summary>A subtitle track (SubRip .srt or WebVTT .vtt): cues with start / end time and up to a few lines of plain text.</summary>
    public sealed class SubtitleTrack
    {
        public readonly struct Cue { public readonly double Start, End; public readonly string Text; public Cue(double s, double e, string t) { Start = s; End = e; Text = t; } }
        public IReadOnlyList<Cue> Cues => _cues;
        public string Source { get; }
        private readonly List<Cue> _cues;
        private int _hint;

        private SubtitleTrack(List<Cue> cues, string source) { _cues = cues; Source = source; }

        public static readonly string[] Extensions = { ".srt", ".vtt" };
        public static bool IsSubtitleFile(string path) => Extensions.Contains(Path.GetExtension(path ?? "").ToLowerInvariant());

        /// <summary>Reads a file: UTF-8 (with or without BOM), else Latin-1 (old .srt files are often Windows-1252).</summary>
        public static SubtitleTrack Load(string path)
        {
            var bytes = File.ReadAllBytes(path);
            string text;
            try { text = new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(bytes); }
            return Parse(text.TrimStart('﻿'), path);
        }

        private static readonly Regex Time = new Regex(@"(?:(\d+):)?(\d{1,2}):(\d{2})[\.,](\d{1,3})\s*-->\s*(?:(\d+):)?(\d{1,2}):(\d{2})[\.,](\d{1,3})", RegexOptions.Compiled);
        private static readonly Regex Tags = new Regex(@"<[^>]*>|\{\\[^}]*\}", RegexOptions.Compiled);

        public static SubtitleTrack Parse(string text, string source = null)
        {
            var cues = new List<Cue>();
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var m = Time.Match(lines[i]);
                if (!m.Success) continue;
                double start = T(m, 1), end = T(m, 5);
                var sb = new StringBuilder();
                for (i++; i < lines.Length && lines[i].Trim().Length > 0; i++)
                {
                    var l = System.Net.WebUtility.HtmlDecode(Tags.Replace(lines[i], "")).Trim();
                    if (l.Length == 0) continue;
                    if (sb.Length > 0) sb.Append('\n');
                    sb.Append(l);
                }
                if (sb.Length > 0 && end > start) cues.Add(new Cue(start, end, sb.ToString()));
            }
            cues.Sort((a, b) => a.Start.CompareTo(b.Start));
            // YouTube's automatic captions repeat the previous line in every cue: keep only lines that are new
            for (int k = 1; k < cues.Count; k++)
            {
                var prev = cues[k - 1]; var cur = cues[k];
                if (cur.Text.StartsWith(prev.Text + "\n", StringComparison.Ordinal) && cur.Start < prev.End + 0.05)
                    cues[k] = new Cue(cur.Start, cur.End, cur.Text.Substring(prev.Text.Length + 1));
            }
            return new SubtitleTrack(cues, source);
        }

        private static double T(Match m, int g)
        {
            double h = m.Groups[g].Success ? double.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture) : 0;
            string ms = m.Groups[g + 3].Value.PadRight(3, '0');
            return h * 3600 + int.Parse(m.Groups[g + 1].Value) * 60 + int.Parse(m.Groups[g + 2].Value) + int.Parse(ms) / 1000.0;
        }

        /// <summary>The text shown at <paramref name="t"/> seconds (overlapping cues joined), or null.</summary>
        public string At(double t)
        {
            if (_cues.Count == 0) return null;
            int i = Math.Clamp(_hint, 0, _cues.Count - 1);
            if (_cues[i].Start > t) { int lo = 0, hi = _cues.Count - 1; while (lo < hi) { int mid = (lo + hi + 1) / 2; if (_cues[mid].Start <= t) lo = mid; else hi = mid - 1; } i = lo; }
            while (i + 1 < _cues.Count && _cues[i + 1].Start <= t) i++;
            _hint = i;
            string text = null;
            for (int k = i; k >= 0 && k > i - 4; k--)
                if (_cues[k].Start <= t && t < _cues[k].End) text = text == null ? _cues[k].Text : _cues[k].Text + "\n" + text;
            return text;
        }

        /// <summary>A subtitle file next to the video: name.srt, name.en.srt, name.de.vtt … (preferred languages first).</summary>
        public static string FindSidecar(string video, IEnumerable<string> languages)
        {
            try
            {
                if (string.IsNullOrEmpty(video) || video.Contains("://")) return null;
                string dir = Path.GetDirectoryName(video), name = Path.GetFileNameWithoutExtension(video);
                if (dir == null || !Directory.Exists(dir)) return null;
                var all = Directory.EnumerateFiles(dir, name + ".*").Where(IsSubtitleFile).ToList();
                foreach (var lang in languages ?? Array.Empty<string>())
                {
                    var f = all.FirstOrDefault(x => Path.GetFileNameWithoutExtension(x).EndsWith("." + lang, StringComparison.OrdinalIgnoreCase));
                    if (f != null) return f;
                }
                return all.FirstOrDefault(x => string.Equals(Path.GetFileNameWithoutExtension(x), name, StringComparison.OrdinalIgnoreCase)) ?? all.FirstOrDefault();
            }
            catch { return null; }
        }
    }
}
