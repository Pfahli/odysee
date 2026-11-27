namespace OdySee.Hands
{
    /// <summary>Parses key combinations like "Ctrl+Shift+S", "Alt+F4", "Win+Shift+S", "Ctrl+Alt+Del", "MediaPlay" into virtual-key codes.</summary>
    public static class KeyCombo
    {
        private static readonly Dictionary<string, ushort> Names = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase)
        {
            ["ctrl"] = 0x11, ["control"] = 0x11, ["strg"] = 0x11, ["alt"] = 0x12, ["shift"] = 0x10, ["win"] = 0x5B, ["windows"] = 0x5B, ["meta"] = 0x5B,
            ["enter"] = 0x0D, ["return"] = 0x0D, ["esc"] = 0x1B, ["escape"] = 0x1B, ["tab"] = 0x09, ["space"] = 0x20, ["backspace"] = 0x08,
            ["delete"] = 0x2E, ["del"] = 0x2E, ["entf"] = 0x2E, ["insert"] = 0x2D, ["ins"] = 0x2D, ["home"] = 0x24, ["end"] = 0x23,
            ["pageup"] = 0x21, ["pgup"] = 0x21, ["pagedown"] = 0x22, ["pgdn"] = 0x22,
            ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
            ["printscreen"] = 0x2C, ["print"] = 0x2C, ["pause"] = 0x13, ["capslock"] = 0x14, ["menu"] = 0x5D, ["apps"] = 0x5D,
            ["volumeup"] = 0xAF, ["volumedown"] = 0xAE, ["mute"] = 0xAD, ["mediaplay"] = 0xB3, ["playpause"] = 0xB3, ["medianext"] = 0xB0, ["mediaprev"] = 0xB1, ["mediastop"] = 0xB2,
            ["browserback"] = 0xA6, ["browserforward"] = 0xA7,
            ["plus"] = 0xBB, ["minus"] = 0xBD, ["comma"] = 0xBC, ["period"] = 0xBE,
            ["numpad+"] = 0x6B, ["numpad-"] = 0x6D, ["numpad*"] = 0x6A, ["numpad/"] = 0x6F,
        };

        /// <summary>Virtual-key codes in press order (modifiers as written), or empty if any part is unknown.</summary>
        public static ushort[] Parse(string combo)
        {
            if (string.IsNullOrWhiteSpace(combo)) return Array.Empty<ushort>();
            var parts = combo.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).ToList();
            if (combo.TrimEnd().EndsWith("++")) parts.Add("plus");
            var vks = new List<ushort>();
            foreach (var p in parts)
            {
                if (Names.TryGetValue(p.Replace(" ", ""), out var vk)) vks.Add(vk);
                else if (p.Length == 1 && char.IsLetterOrDigit(p[0])) vks.Add(char.ToUpperInvariant(p[0]));
                else if ((p.StartsWith("F", StringComparison.OrdinalIgnoreCase)) && int.TryParse(p.Substring(1), out int f) && f >= 1 && f <= 24) vks.Add((ushort)(0x70 + f - 1));
                else if (p.StartsWith("numpad", StringComparison.OrdinalIgnoreCase) && int.TryParse(p.Substring(6), out int n) && n >= 0 && n <= 9) vks.Add((ushort)(0x60 + n));
                else return Array.Empty<ushort>();
            }
            return vks.ToArray();
        }

        public static bool IsValid(string combo) => Parse(combo).Length > 0;
    }

    /// <summary>
    /// A named set of gesture bindings, optionally linked to programs: when one of them is in the foreground the profile is
    /// used automatically (otherwise the default profile).
    /// </summary>
    public sealed class GestureProfile
    {
        public string Name { get; set; } = "Default";
        /// <summary>Process names without .exe (case-insensitive); empty = not linked.</summary>
        public List<string> Processes { get; set; } = new List<string>();
        public GestureBindings Bindings { get; set; } = new GestureBindings();

        public bool Matches(string process) =>
            !string.IsNullOrEmpty(process) && Processes.Any(p => string.Equals(p.Trim().Replace(".exe", ""), process, StringComparison.OrdinalIgnoreCase));

        /// <summary>The profile for the foreground process: the first linked match, else the default (first unlinked / first).</summary>
        public static GestureProfile Select(IList<GestureProfile> profiles, string foregroundProcess) =>
            profiles.FirstOrDefault(p => p.Matches(foregroundProcess)) ?? profiles.FirstOrDefault(p => p.Processes.Count == 0) ?? profiles.FirstOrDefault();

        /// <summary>Ready-made profiles that show what linking does (users edit or delete them).</summary>
        public static List<GestureProfile> Starter()
        {
            var video = new GestureProfile { Name = "Video players", Processes = new List<string> { "vlc", "mpc-hc64", "PotPlayerMini64", "mpv" } };
            video.Bindings.Set(GestureKind.SwipeLeft, GestureAction.KeyCombo, "Right");   // seek forward
            video.Bindings.Set(GestureKind.SwipeRight, GestureAction.KeyCombo, "Left");   // seek back
            video.Bindings.Set(GestureKind.PalmHold, GestureAction.Space);
            video.Bindings.Set(GestureKind.ThumbsUpHold, GestureAction.KeyCombo, "F");    // full screen (VLC/mpv)
            var browser = new GestureProfile { Name = "Web browser", Processes = new List<string> { "chrome", "msedge", "firefox", "brave", "opera" } };
            browser.Bindings.Set(GestureKind.SwipeLeft, GestureAction.BrowserForward);
            browser.Bindings.Set(GestureKind.SwipeRight, GestureAction.BrowserBack);
            browser.Bindings.Set(GestureKind.SwipeUp, GestureAction.PageUp);
            browser.Bindings.Set(GestureKind.SwipeDown, GestureAction.PageDown);
            browser.Bindings.Set(GestureKind.ThumbsUpHold, GestureAction.KeyCombo, "Ctrl+T");
            browser.Bindings.Set(GestureKind.ThumbsDownHold, GestureAction.KeyCombo, "Ctrl+W");
            return new List<GestureProfile> { new GestureProfile(), video, browser };
        }
    }
}
