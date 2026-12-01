using System.IO;
using System.Text.Json;

namespace OdySee.HubApp
{
    /// <summary>OdySee Hub's own settings (%APPDATA%\OdySee\hub.json). Independent of the official Hub.</summary>
    public sealed class HubConfig
    {
        public bool StartProxyIfMissing { get; set; } = true;
        /// <summary>Keep Samsung's Odyssey 3D Hub on OdySee's settings: no full-screen auto detection, no auto convert, video type Standard.</summary>
        public bool ManageSamsungHub { get; set; } = true;
        public bool WatchdogKeepAlive { get; set; } = false;
        public int WatchdogPeriodMs { get; set; } = 2000;
        public int WatchdogTimeoutMs { get; set; } = 5000;
        public bool Auto3DEnabled { get; set; } = false;
        /// <summary>Process names (without .exe) that switch 3D on while they are in the foreground.</summary>
        public List<string> Auto3DProcesses { get; set; } = new List<string>();
        public bool Auto3DTurnOffOtherwise { get; set; } = true;
        public bool UseSrLensHint { get; set; } = false;
        /// <summary>"flag" (MTK 3D flag), "sr" (LeiaSR lens hint), "both".</summary>
        public string ControlMethod { get; set; }
        public string Toggle3DHotkey { get; set; } = "Ctrl+Alt+D";
        /// <summary>Opens/closes the in-game 3D settings panel for the game in front (OdySee in-game layer).</summary>
        public string GamePanelHotkey { get; set; } = "Ctrl+Alt+O";
        /// <summary>Weave these programs' side-by-side picture while they are full screen on the Odyssey (and only then).</summary>
        public bool SbsAppsEnabled { get; set; }
        /// <summary>Look for new releases on GitHub (only the project's release list is requested).</summary>
        public bool CheckUpdates { get; set; } = true;
        /// <summary>Games (keys) where VK3D / OGL3D / DX12_3D keep the Windows cursor instead of drawing their own 3D cursor.</summary>
        public List<string> GamesWindowsCursor { get; set; } = new List<string>();
        /// <summary>Background world of the 3D library views (OdySee.Convert.LibraryWorld).</summary>
        public int LibraryWorld { get; set; }
        /// <summary>Layout of the 3D library views (OdySee.Convert.LibraryStyle: rows, tiles, PS3-style cross bar).</summary>
        public int LibraryStyle { get; set; }
        /// <summary>3D library views: the background world follows the head (SR eye tracking).</summary>
        public bool LibraryHeadTracking { get; set; } = true;
        /// <summary>wiz3D: fetch new builds and the compatibility list by itself (at start, at most every 12 hours).</summary>
        public bool Wiz3dAutoUpdate { get; set; } = true;
        public DateTime Wiz3dLastCheck { get; set; }
        /// <summary>3D views: how strongly the interface stands out (1 = as designed) and the screen plane (0 = as designed).</summary>
        public double LibraryDepth { get; set; } = 1.0;
        public double LibraryConvergence { get; set; } = 0.0;
        public bool LibraryBackdrop3D { get; set; } = true;
        /// <summary>Movies: the selected video plays silently in the background of the library views.</summary>
        public bool LibraryAutoplay { get; set; } = true;
        /// <summary>The first-start setup has run (or was skipped).</summary>
        public bool OnboardingDone { get; set; }
        /// <summary>Newest first: "media:" + file or link, and "game:" + key (the start page's "Recently played").</summary>
        public List<string> RecentlyPlayed { get; set; } = new List<string>();
        /// <summary>A release the user chose "Later" for: not shown again until a newer one appears.</summary>
        public string UpdateSkipped { get; set; }
        public List<string> SbsApps { get; set; } = new List<string> { "firefox" };
        public int DdcMonitorIndex { get; set; } = -1;

        // tray + brightness (0.3)
        public bool CloseToTray { get; set; } = true;
        public bool StartMinimizedToTray { get; set; } = false;
        public string BrightnessTargetId { get; set; }
        public string BrightnessUpHotkey { get; set; } = "Ctrl+Alt+PageUp";
        public string BrightnessDownHotkey { get; set; } = "Ctrl+Alt+PageDown";
        public int BrightnessStep { get; set; } = 10;
        public bool BrightnessOsd { get; set; } = true;
        public bool GesturesEnabled { get; set; }
        /// <summary>Gesture profiles (name, linked processes, bindings); empty = starter profiles.</summary>
        public List<GestureProfileDto> GestureProfiles { get; set; } = new List<GestureProfileDto>();
        public bool GestureAutoSwitch { get; set; } = true;
        public double GestureHoldTime { get; set; } = 0.8;
        public double GestureTwoHandHoldTime { get; set; } = 1.0;
        /// <summary>Per-gesture hold time overrides in seconds (gesture name → s).</summary>
        public Dictionary<string, double> GestureHoldTimes { get; set; } = new Dictionary<string, double>();
        public bool GestureIndicator { get; set; } = true;
        public List<string> PlayerRecent { get; set; } = new List<string>();
        public double PlayerVolume { get; set; } = 0.8;
        /// <summary>Preferred subtitle languages (ISO 639-1, comma separated), first = best.</summary>
        public string SubtitleLanguages { get; set; } = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en" ? "en" : System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName + ",en";
        /// <summary>Load subtitles automatically (file next to the video, YouTube / Vimeo subtitles).</summary>
        public bool SubtitlesAuto { get; set; } = true;
        /// <summary>The user's own OpenSubtitles.com API key (subtitle download).</summary>
        public string OpenSubtitlesApiKey { get; set; }
        /// <summary>Browser whose YouTube sign-in yt-dlp may use (firefox, edge, chrome, brave); empty = never (opt-in).</summary>
        public string YtCookiesBrowser { get; set; } = "";
        /// <summary>The user's own TMDB API key (v3 key or v4 read access token) for the media library.</summary>
        public string TmdbApiKey { get; set; }
        /// <summary>The user's own SteamGridDB API key: covers, backgrounds and logos, also for games that are not on Steam.</summary>
        public string SteamGridDbApiKey { get; set; }
        /// <summary>UI language: "auto" (Windows' language when translated), "en", "de".</summary>
        public string Language { get; set; } = "auto";
        /// <summary>After a 3D game session: ask for a rating (and on a crash, what happened).</summary>
        public bool AskAfterGames { get; set; } = true;
        /// <summary>Short sounds when the 3D library is driven by a controller or the keyboard.</summary>
        public bool UiSounds { get; set; } = true;
        /// <summary>The report relay (Cloudflare Worker) that files reports as GitHub issues; empty: the built-in address, if any.</summary>
        public string ReportRelayUrl { get; set; }
        public List<string> LibraryFolders { get; set; } = new List<string>();
        public int LibraryFocusRow { get; set; }
        // 3D player depth AI (separate from desktop 2D → 3D)
        public string PlayerDepthModel { get; set; }
        public int PlayerDepthHeight { get; set; } = 392;
        public double PlayerDepthBuffer { get; set; } = 1.0;
        public double PlayerStrength { get; set; } = 0.025;
        public double PlayerConvergence { get; set; } = 0.35;
        public bool PlayerEdgeProtect { get; set; } = true;
        public double PlayerSmoothing { get; set; } = 3;
        /// <summary>Hand pointer drives the cursor while the 3D player or the 3D library runs (eye tracker camera).</summary>
        public bool HandControlMedia { get; set; } = true;
        // games page: tiles (cover art, Steam rating) instead of the list
        public bool GamesTileView { get; set; } = true;
        // games woven from outside (Geo-11 SBS): games whose eyes are swapped (Ctrl+Alt+S while playing), by game key
        public List<string> GameSwapEyes { get; set; } = new List<string>();
        /// <summary>Games kept out of the lists and the 3D views (game keys); "Show hidden" brings them back to unhide.</summary>
        public List<string> HiddenGames { get; set; } = new List<string>();
        /// <summary>Games added by hand (an .exe, a name, optionally a Steam app id for the artwork).</summary>
        public List<ManualGame> ManualGames { get; set; } = new List<ManualGame>();
        public int LibraryFocusIndex { get; set; }
        /// <summary>Show the longer explanation texts (title bar "?").</summary>
        public bool ShowExplanations { get; set; }
        public bool AirWritingSpace { get; set; } = true;
        public string AirWritingHotkey { get; set; } = "Ctrl+Alt+W";
        // glasses
        public int GlassesPoseSource { get; set; }
        public int GlassesScreenMode { get; set; }
        public double GlassesScreenDistance { get; set; } = 2.0;
        public double GlassesScreenWidth { get; set; } = 1.4;
        public double GlassesFov { get; set; } = 46;
        public int OpenTrackPort { get; set; } = 4242;
        /// <summary>Gesture → action names (OdySee.Hands.GestureBindings); null = defaults.</summary>
        public Dictionary<string, string> GestureBindings { get; set; }

        public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OdySee");
        public static string FilePath => Path.Combine(Dir, "hub.json");
        private static readonly JsonSerializerOptions Opts = new JsonSerializerOptions { WriteIndented = true };

        public static HubConfig Load()
        {
            HubConfig c = null;
            try { if (File.Exists(FilePath)) c = JsonSerializer.Deserialize<HubConfig>(File.ReadAllText(FilePath)); }
            catch { }
            c ??= new HubConfig();
            if (Demo.On) { c.RecentlyPlayed = Demo.Recent(); c.PlayerRecent = new List<string>(); c.LibraryFolders = new List<string> { @"D:\Movies", @"D:\Series" }; }   // demo: placeholders, no own history or folders
            return c;
        }

        public void Save()
        {
            if (Demo.On) return;                                                // demo mode never changes the user's settings
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Opts));
        }
    }
}

namespace OdySee.HubApp
{
    /// <summary>A game added by hand on the Games page.</summary>
    public sealed class ManualGame
    {
        public string Exe { get; set; }
        public string Title { get; set; }
        /// <summary>Steam app id whose artwork (and rating) the game uses; empty = none.</summary>
        public string SteamAppId { get; set; }
    }

    /// <summary>Serialised gesture profile (OdySee.Hands.GestureProfile).</summary>
    public sealed class GestureProfileDto
    {
        public string Name { get; set; }
        public List<string> Processes { get; set; } = new List<string>();
        public Dictionary<string, string> Bindings { get; set; } = new Dictionary<string, string>();
    }
}
