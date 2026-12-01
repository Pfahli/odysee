using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using OdySee.Displays;
using OdySee.Games;
using OdySee.Games.Library;
using OdySee.Games.Pipelines;
using OdySee.Games.Profiles;

namespace OdySee.HubApp
{
    /// <summary>Games + Tools tabs: library scan, open profiles, "Play in 3D" sessions.</summary>
    public partial class MainWindow
    {
        public sealed class GameRow : System.ComponentModel.INotifyPropertyChanged
        {
            public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
            private void Changed(string n) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(n));
            // tile view: cover art and SteamDB rating (filled in asynchronously)
            private System.Windows.Media.ImageSource _cover; private string _rating;
            public System.Windows.Media.ImageSource Cover { get => _cover; set { _cover = value; Changed(nameof(Cover)); Changed(nameof(PlaceholderVisibility)); } }
            public Visibility PlaceholderVisibility => _cover == null ? Visibility.Visible : Visibility.Collapsed;
            public string RatingText { get => _rating; set { _rating = value; Changed(nameof(RatingText)); Changed(nameof(RatingVisibility)); } }
            public Visibility RatingVisibility => string.IsNullOrEmpty(_rating) ? Visibility.Collapsed : Visibility.Visible;
            public string SteamId => Game.Store == GameStore.Steam ? Game.StoreId : null;
            /// <summary>Added by hand on the Games page (can be removed again).</summary>
            public bool IsManual => Game.Store == GameStore.Manual;
            /// <summary>A hand-added game's Steam app id for artwork and rating (may be empty).</summary>
            public string ManualSteamId { get; init; }
            /// <summary>The Steam app id whose pictures and rating this game shows (null: none).</summary>
            public string ArtSteamId => SteamId ?? (string.IsNullOrWhiteSpace(ManualSteamId) ? Game.ArtSteamId : ManualSteamId.Trim());
            /// <summary>Where the chosen pictures are kept (SteamArt): the app id, or a key of its own for a game without one.</summary>
            public string ArtKey => ArtSteamId ?? (IsManual ? SteamArt.ManualKey(Game.LaunchExe) : SteamArt.ManualKey(Game.Key));
            /// <summary>Counts picture changes (the start page rebuilds its cards then).</summary>
            public int ArtVersion { get; set; }
            public string Initials => string.Concat(Title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).Take(2).Select(w => char.ToUpperInvariant(w[0])));
            public InstalledGame Game { get; init; }
            public GameProfile Profile { get; init; }
            public string Exe { get; init; }
            public OdySee.Games.Compatibility.SupportInfo Support { get; init; }
            public string Title => Game.Title;
            public string Store => Game.Store.ToString();
            public string Modes => Profile == null ? Lang.T("(no profile: generic modes)") : string.Join(", ", Profile.Modes.Select(m => m.Type));
            public string Source => Profile?.Source ?? "";
            // support badge
            public string LayerLabel => Lang.T(OdySee.Games.Compatibility.SupportInfo.Label(Support?.Layer ?? OdySee.Games.Compatibility.SupportLayer.Unknown));
            public string LayerGlyph => (Support?.Layer) switch
            {
                OdySee.Games.Compatibility.SupportLayer.Native or OdySee.Games.Compatibility.SupportLayer.BuiltIn => "\uE735",
                OdySee.Games.Compatibility.SupportLayer.Wiz3D => "\uE7B3",
                OdySee.Games.Compatibility.SupportLayer.Geo11 => "\uF158",
                OdySee.Games.Compatibility.SupportLayer.Ogl3d or OdySee.Games.Compatibility.SupportLayer.Vk3d or OdySee.Games.Compatibility.SupportLayer.Dx12_3d => "\uE81E",
                OdySee.Games.Compatibility.SupportLayer.Ai => "\uE82F",
                _ => "\uE7BA",
            };
            public System.Windows.Media.Brush LayerBrush => Brush((Support?.Layer) switch
            {
                OdySee.Games.Compatibility.SupportLayer.Native or OdySee.Games.Compatibility.SupportLayer.BuiltIn => "#F5C542",
                OdySee.Games.Compatibility.SupportLayer.Wiz3D => "#7CF29C",
                OdySee.Games.Compatibility.SupportLayer.Geo11 => "#00E5F0",
                OdySee.Games.Compatibility.SupportLayer.Ogl3d or OdySee.Games.Compatibility.SupportLayer.Vk3d or OdySee.Games.Compatibility.SupportLayer.Dx12_3d => "#A98BFF",
                OdySee.Games.Compatibility.SupportLayer.Ai => "#8A94A6",
                _ => "#5A6170",
            });
            public System.Windows.Media.Brush LayerBack => Brush((Support?.Layer) switch
            {
                OdySee.Games.Compatibility.SupportLayer.Native or OdySee.Games.Compatibility.SupportLayer.BuiltIn => "#2AF5C542",
                OdySee.Games.Compatibility.SupportLayer.Wiz3D => "#227CF29C",
                OdySee.Games.Compatibility.SupportLayer.Geo11 => "#2200E5F0",
                OdySee.Games.Compatibility.SupportLayer.Ogl3d or OdySee.Games.Compatibility.SupportLayer.Vk3d or OdySee.Games.Compatibility.SupportLayer.Dx12_3d => "#26A98BFF",
                _ => "#1A8A94A6",
            });
            public string Api => Support?.Api ?? "";
            public string Reason => Support == null ? "" : Support.Reason + (Support.Source != null ? "  (" + Support.Source + ")" : "")
                + (Support.Alternatives.Count > 0 ? "\nAlternatives: " + string.Join(", ", Support.Alternatives.Select(OdySee.Games.Compatibility.SupportInfo.Label)) : "");
            public string ReasonShort => Support?.Reason ?? "";
            public Visibility AntiCheatVisibility => Support?.AntiCheat == true ? Visibility.Visible : Visibility.Collapsed;
            public string AntiCheatName => Support?.AntiCheatName ?? "";
            public Visibility StoryModeVisibility => Support?.StoryModeOnly == true ? Visibility.Visible : Visibility.Collapsed;
            public Visibility AntiCheatIconVisibility => Support?.AntiCheat == true && Support?.StoryModeOnly != true ? Visibility.Visible : Visibility.Collapsed;
            private static System.Windows.Media.Brush Brush(string hex) { var b = (System.Windows.Media.SolidColorBrush)new System.Windows.Media.BrushConverter().ConvertFromString(hex); b.Freeze(); return b; }
        }

        private sealed class ModeItem
        {
            public StereoMode Mode; public string Label;
            public override string ToString() => Label;
        }

        private static string OdyDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OdySee");
        private static string ToolsFile => Path.Combine(OdyDir, "tools.json");
        private static string UserProfiles => Path.Combine(OdyDir, "profiles");
        private static string BuiltInProfiles
        {
            get
            {
                string p = Path.Combine(AppContext.BaseDirectory, "profiles");
                return Directory.Exists(p) ? p : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\..\profiles"));
            }
        }

        private ToolSettings _tools = new ToolSettings();
        private List<GameRow> _rows = new List<GameRow>();
        private ProfileDatabase _db;
        private bool _sessionRunning;

        private void InitGames()
        {
            InitGameEdits();
            try { if (File.Exists(ToolsFile)) _tools = JsonSerializer.Deserialize<ToolSettings>(File.ReadAllText(ToolsFile)) ?? new ToolSettings(); } catch { }
            RefreshGeo11Status();
            ChkWiz3dAuto.IsChecked = _cfg.Wiz3dAutoUpdate;
            _ = Wiz3dAutoUpdateAsync();
            if (!Demo.On) _ = OdySee.Games.Guides.GuideLibrary.RefreshAsync();   // the newest setup guides from GitHub (the shipped copy stays offline)
            TxtGeo11Dir.Text = _tools.Geo11Dir; TxtGeo11Fixes.Text = _tools.Geo11FixLibrary; ChkCopySr.IsChecked = _tools.CopySrDlls;
            TxtReShadeDir.Text = _tools.ReShadeDir; TxtShaderDir.Text = _tools.ReShadeShaderDir; TxtAddonDir.Text = _tools.ReShadeAddonDir;

            foreach (var m in GameSession.RecoverCrashedSessions()) Log("crash recovery: " + m);
            if (GameSession.AnyWaiting())
            {
                // a game from an interrupted session still runs: restore its folder once it has quit
                var wait = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
                wait.Tick += async (_, _) =>
                {
                    if (await Task.Run(() => GameSession.AnyWaiting())) return;
                    wait.Stop();
                    foreach (var m in await Task.Run(() => GameSession.RecoverCrashedSessions())) Log("crash recovery: " + m);
                };
                wait.Start();
            }
            ShowRuntime();
            ApplyGamesView();
            ScanGames_Click(null, null);
        }

        private void ShowRuntime()
        {
            var lines = new List<string>();
            foreach (var m in MonitorIdentity.Enumerate()) lines.Add("monitor  " + m);
            var rts = SrRuntimeLocator.FindAll();
            foreach (var r in rts) lines.Add("runtime  " + r);
            if (rts.Count == 0) lines.Add("runtime  none found (Samsung: the Odyssey 3D Hub installs LeiaSR after its setup)");
            TxtRuntime.Text = string.Join(Environment.NewLine, lines);
        }

        private async void ScanGames_Click(object sender, RoutedEventArgs e) => await ScanGamesAsync();

        /// <summary>Finds the installed games (Steam, Epic, GOG …) and their 3D layers; awaitable (onboarding).</summary>
        private async Task ScanGamesAsync()
        {
            Log("scanning game library…");
            var manual = _cfg.ManualGames.ToList();
            var (rows, db) = await Task.Run(() =>
            {
                var lib = Demo.On ? Demo.Games() : new GameLibrary().ScanAll().ToList();   // demo: Steam's most played as placeholders
                var d = ProfileDatabase.Load(BuiltInProfiles, UserProfiles);
                // games added by hand: their .exe is the game (skipped when that .exe is gone or already found in a store)
                var ids = new Dictionary<InstalledGame, string>();
                foreach (var m in manual.Where(m => !Demo.On && File.Exists(m.Exe)))
                {
                    if (lib.Any(g => string.Equals(g.LaunchExe, m.Exe, StringComparison.OrdinalIgnoreCase))) continue;
                    var g = ManualToGame(m); lib.Add(g); ids[g] = m.SteamAppId;
                }
                // the 3D layer for every game (Native > Geo-11 > OGL3D / VK3D / DX12_3D > AI), best support first in the list
                return (lib.Select(g =>
                {
                    var prof = d.Find(g);
                    string exe = null; OdySee.Games.Compatibility.SupportInfo sup = null;
                    if (Demo.On) sup = prof?.Modes?.Any(m => m.Type == StereoModeType.SamsungHub) == true   // Palworld: Samsung's own support
                        ? new OdySee.Games.Compatibility.SupportInfo { Layer = OdySee.Games.Compatibility.SupportLayer.Native, Source = "Samsung list", Reason = "Samsung supports this game natively in the Odyssey 3D Hub" }
                        : Demo.Support(g);
                    else try { exe = GameExeResolver.Resolve(g, prof); sup = OdySee.Games.Compatibility.LayerAdvisor.Advise(g, prof, exe); } catch { }
                    if (g.Store == GameStore.Manual && exe == null) exe = g.LaunchExe;
                    return new GameRow { Game = g, Profile = prof, Exe = exe, Support = sup, ManualSteamId = ids.TryGetValue(g, out var sid) ? sid : null };
                }).OrderBy(r => r.Support?.Layer ?? OdySee.Games.Compatibility.SupportLayer.Unknown).ThenBy(r => r.Title).ToList(), d);
            });
            _db = db; _rows = rows;
            foreach (var err in db.Errors) Log("profile error: " + err);
            Log($"{rows.Count} games, {db.All.Count} profiles, {rows.Count(r => r.Profile != null)} matched; 3D: " +
                string.Join(", ", rows.GroupBy(r => r.LayerLabel).Select(g => g.Count() + " " + g.Key)));
            FilterGames_Changed(null, null);
            GamesChangedForWindowView();
            PlayFromCommandLine();
        }

        /// <summary>
        /// --play-game "title": after the first scan, select the first game whose title contains it and start it as the Play button
        /// would (the chosen layer, the session log, restore afterwards). For unattended checks of a game's 3D path.
        /// </summary>
        private async void PlayFromCommandLine()
        {
            string want = App.PlayOnStart; App.PlayOnStart = null;
            if (string.IsNullOrWhiteSpace(want)) return;
            var row = _rows.FirstOrDefault(r => r.Title?.Contains(want, StringComparison.OrdinalIgnoreCase) == true);
            if (row == null) { Log("--play-game: no game matches \"" + want + "\""); return; }
            LstGames.SelectedItem = row; LstGameTiles.SelectedItem = row;
            await Task.Delay(1500);   // the selection fills the mode list
            string modeWant = App.PlayModeOnStart; App.PlayModeOnStart = null;
            if (!string.IsNullOrWhiteSpace(modeWant))
            {
                // --mode "text": the first entry of the game's layer list whose label contains it (e.g. "Stereo Injector, DirectX 9")
                var item = CmbMode.Items.OfType<ModeItem>().FirstOrDefault(m => m.Label?.Contains(modeWant, StringComparison.OrdinalIgnoreCase) == true);
                if (item == null) { Log("--mode: no layer of " + row.Title + " matches \"" + modeWant + "\""); return; }
                CmbMode.SelectedItem = item;
                await Task.Delay(500);
                Log("--mode: " + item.Label);
            }
            Log("--play-game: starting " + row.Title);
            PlayGame_Click(null, null);
        }

        private void FilterGames_Changed(object sender, RoutedEventArgs e)
        {
            var list = (_chkGamesHidden?.IsChecked == true ? _rows : VisibleRows).Where(r => ChkOnlyProfiled.IsChecked != true || r.Profile != null).ToList();
            LstGames.ItemsSource = list; LstGameTiles.ItemsSource = list;
            UpdateGamesHiddenBox();
            ApplyGamesView();
            _ = LoadGameArtAsync(list);
        }

        // ---------------------------------------------------------------- tile view
        private bool TilesShown => _cfg.GamesTileView;

        private void ApplyGamesView()
        {
            LstGameTiles.Visibility = TilesShown ? Visibility.Visible : Visibility.Collapsed;
            LstGames.Visibility = TilesShown ? Visibility.Collapsed : Visibility.Visible;
            BtnGamesTiles.IsChecked = TilesShown; BtnGamesList.IsChecked = !TilesShown;
            BtnGamesTiles.Background = TilesShown ? (System.Windows.Media.Brush)FindResource("AccentSoft") : System.Windows.Media.Brushes.Transparent;
            BtnGamesList.Background = !TilesShown ? (System.Windows.Media.Brush)FindResource("AccentSoft") : System.Windows.Media.Brushes.Transparent;
        }

        private void GamesView_Click(object sender, RoutedEventArgs e)
        {
            var sel = SelectedRow;
            _cfg.GamesTileView = (sender as FrameworkElement)?.Tag as string == "tiles"; _cfg.Save();
            ApplyGamesView();
            // keep the selection when switching
            _syncingSelection = true;
            LstGames.SelectedItem = sel; LstGameTiles.SelectedItem = sel;
            _syncingSelection = false;
            if (sel != null) (TilesShown ? (ListBox)LstGameTiles : LstGames).ScrollIntoView(sel);
        }

        private void GameTile_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if ((e.OriginalSource as DependencyObject) is DependencyObject d && ItemsControl.ContainerFromElement(LstGameTiles, d) is ListBoxItem)
                PlayGame_Click(null, null);
        }

        private int _artGeneration;
        private async Task LoadGameArtAsync(List<GameRow> rows)
        {
            int gen = ++_artGeneration;
            var tasks = rows.Where(r => r.Cover == null || (r.ArtSteamId != null && r.RatingText == null)).Select(async r =>
            {
                string file = await SteamInfo.CoverAsync(r.ArtKey, r.Title);
                if (file != null && r.Cover == null)
                {
                    try
                    {
                        var bmp = new System.Windows.Media.Imaging.BitmapImage();
                        bmp.BeginInit(); bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; bmp.DecodePixelWidth = 336;
                        bmp.UriSource = new Uri(file); bmp.EndInit(); bmp.Freeze();
                        r.Cover = bmp;
                    }
                    catch { }
                }
                if (r.RatingText != null || r.ArtSteamId == null) return;
                var rating = await SteamInfo.RatingAsync(r.ArtSteamId);
                if (rating != null && rating.Total > 0) r.RatingText = "★ " + (SteamInfo.SteamDbScore(rating.Positive, rating.Total) * 100).ToString("0.0") + " %";
                else if (rating != null) r.RatingText = "";
            });
            try { await Task.WhenAll(tasks); } catch { }
        }

        private void SteamLink_Click(object sender, RoutedEventArgs e)
        {
            var id = SelectedRow?.SteamId; if (id == null) return;
            string url = (sender as FrameworkElement)?.Tag as string == "steamdb" ? SteamInfo.SteamDbUrl(id) : SteamInfo.StoreUrl(id);
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch (Exception ex) { Log("link: " + ex.Message); }
        }

        private void ImportSamsung_Click(object sender, RoutedEventArgs e)
        {
            string src = SamsungGameInfoImporter.DefaultLocations.FirstOrDefault(File.Exists);
            if (src == null)
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "GameInfo.json|GameInfo.json|JSON|*.json", Title = "Samsung GameInfo.json (Odyssey 3D Hub GameAssets)" };
                if (dlg.ShowDialog() != true) return;
                src = dlg.FileName;
            }
            try { Log(SamsungGameInfoImporter.ImportTo(src, UserProfiles) + " Samsung profiles imported (local only)"); ScanGames_Click(null, null); }
            catch (Exception ex) { Log("import failed: " + ex.Message); }
        }

        private void OpenProfiles_Click(object sender, RoutedEventArgs e) { Directory.CreateDirectory(UserProfiles); Process.Start("explorer.exe", UserProfiles); }

        private GameRow SelectedRow => (TilesShown ? LstGameTiles.SelectedItem : LstGames.SelectedItem) as GameRow;
        private bool _syncingSelection;

        private void Game_Selected(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingSelection) return;
            if (sender == LstGames || sender == LstGameTiles)
            {
                _syncingSelection = true;   // one selection for both views
                var other = sender == LstGames ? (Selector)LstGameTiles : LstGames;
                other.SelectedItem = ((Selector)sender).SelectedItem;
                _syncingSelection = false;
            }
            CmbMode.Items.Clear();
            var row = SelectedRow;
            BtnSteamDb.Visibility = BtnSteamStore.Visibility = row?.SteamId != null ? Visibility.Visible : Visibility.Collapsed;
            if (row == null) return;
            ChkWinCursor.IsChecked = _cfg.GamesWindowsCursor.Contains(row.Game.Key);
            // Priority: woven in the game (Native, Geo-11, OGL3D, VK3D, DX12_3D) > SBS woven from outside (automatic fallback inside
            // a Geo-11 session) > AI 2D → 3D, the last resort, never recommended and always at the bottom.
            if (row.Support != null && row.Support.Layer != OdySee.Games.Compatibility.SupportLayer.Native)
                foreach (var l in new[] { row.Support.Layer }.Concat(row.Support.Alternatives))
                {
                    if (l == OdySee.Games.Compatibility.SupportLayer.Ai) continue;   // added at the very end
                    var t = l switch
                    {
                        OdySee.Games.Compatibility.SupportLayer.Wiz3D => StereoModeType.Wiz3D,
                        OdySee.Games.Compatibility.SupportLayer.Geo11 => StereoModeType.Geo11,
                        OdySee.Games.Compatibility.SupportLayer.Ogl3d => StereoModeType.Ogl3d,
                        OdySee.Games.Compatibility.SupportLayer.Vk3d => StereoModeType.Vk3d,
                        OdySee.Games.Compatibility.SupportLayer.Dx12_3d => StereoModeType.Dx12_3d,
                        OdySee.Games.Compatibility.SupportLayer.SbsMod => StereoModeType.NativeSbs,
                        OdySee.Games.Compatibility.SupportLayer.BuiltIn => StereoModeType.BuiltIn,
                        OdySee.Games.Compatibility.SupportLayer.Ai => StereoModeType.Ai2D,
                        _ => (StereoModeType?)null,
                    };
                    if (t == null) continue;
                    CmbMode.Items.Add(new ModeItem { Mode = new StereoMode { Type = t.Value }, Label = (l == row.Support.Layer ? "Recommended: " : "Alternative: ") + OdySee.Games.Compatibility.SupportInfo.Label(l) });
                }
            foreach (var (path, label) in Wiz3dRenderPaths(row)) CmbMode.Items.Add(new ModeItem { Mode = new StereoMode { Type = StereoModeType.Wiz3D, Fix = path }, Label = Lang.T("wiz3D render path: ") + label });
            if (row.Profile != null)
                foreach (var m in row.Profile.Modes) CmbMode.Items.Add(new ModeItem { Mode = m, Label = "Profile: " + m.Type + (m.Tier != null ? " (" + m.Tier + ")" : "") + (m.Notes != null ? ", " + m.Notes : "") });
            CmbMode.Items.Add(new ModeItem { Mode = new StereoMode { Type = StereoModeType.ReshadeDepth, Shader = "Rendepth.fx" }, Label = Lang.T("Generic: ReShade depth 3D (Rendepth)") });
            // AI is always offered, but only as the very last entry and never pre-selected unless it is the only way
            CmbMode.Items.Add(new ModeItem { Mode = new StereoMode { Type = StereoModeType.Ai2D }, Label = Lang.T("Last resort (not recommended): 3D Conversion (AI) (estimated depth, lag)") });
            CmbMode.SelectedIndex = 0;
        }

        private void Mode_Changed(object sender, SelectionChangedEventArgs e) => CheckGame_Click(null, null);

        private void WinCursor_Click(object sender, RoutedEventArgs e)
        {
            var row = SelectedRow; if (row == null) return;
            _cfg.GamesWindowsCursor.Remove(row.Game.Key);
            if (ChkWinCursor.IsChecked == true) _cfg.GamesWindowsCursor.Add(row.Game.Key);
            _cfg.Save();
            Log("game: " + row.Game.Title + (ChkWinCursor.IsChecked == true ? " keeps the Windows cursor in 3D" : " gets the 3D cursor (drawn into both eyes)") + " from the next start");
        }

        private GameSession BuildSession(IStereoDisplay display)
        {
            var row = SelectedRow; var mode = (CmbMode.SelectedItem as ModeItem)?.Mode;
            if (row == null || mode == null) return null;
            // VK3D / OGL3D / DX12_3D draw their own cursor into both eyes; where that cursor stays invisible (Transport Fever 3)
            // the game keeps the normal Windows cursor instead
            if (mode.Type is StereoModeType.Vk3d or StereoModeType.Ogl3d or StereoModeType.Dx12_3d)
            {
                mode.IniOverrides ??= new Dictionary<string, Dictionary<string, string>>();
                if (_cfg.GamesWindowsCursor.Contains(row.Game.Key)) mode.IniOverrides["Display"] = new Dictionary<string, string> { ["stereo_cursor"] = "0" };
                else mode.IniOverrides.Remove("Display");
            }
            var lines = _sessionLines;
            return new GameSession(row.Game, row.Profile, mode, _tools, display, s => { lock (lines) lines.Add(DateTime.Now.ToString("HH:mm:ss ") + s); Dispatcher.BeginInvoke(new Action(() => { Log("game: " + s); _startToast?.OnLog(s); })); });
        }

        private void CheckGame_Click(object sender, RoutedEventArgs e)
        {
            if ((CmbMode.SelectedItem as ModeItem)?.Mode.Type == StereoModeType.Ai2D)
            {
                TxtGameInfo.Text = Lang.T("3D Conversion (AI): the game runs normally and OdySee's converter shows it in 3D (estimated depth). Run the game borderless at 3840×2160.\nexe: ") + (SelectedRow?.Exe ?? Lang.T("not found"));
                return;
            }
            var s = BuildSession(null); if (s == null) { TxtGameInfo.Text = ""; return; }
            var issues = s.Check();
            TxtGameInfo.Text = $"{s.Pipeline.Description}\nexe: {s.Context.GameExe ?? Lang.T("not found")}\nSR runtime: {s.Context.SrRuntime?.ToString() ?? "none"}\n" +
                               (issues.Count == 0 ? Lang.T("✔ ready") : "• " + string.Join("\n• ", issues));
        }

        private CancellationTokenSource _sessionCts;
        private TaskCompletionSource _sessionEnded;

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);

        /// <summary>
        /// Play while a session is on: when its game has already ended and the session only waits for a launcher relaunch, that
        /// wait ends now and the new start goes ahead (true); when the game still runs, its window comes to the front (false).
        /// </summary>
        private async Task<bool> EndIdleSessionAsync()
        {
            var cur = _currentSession;
            if (cur != null && cur.WaitingForRelaunch)
            {
                Log("game: the last game has ended; its session closes now for the new start");
                _sessionCts?.Cancel();
                var ended = _sessionEnded?.Task;
                if (ended != null) await Task.WhenAny(ended, Task.Delay(20000));   // restoring the game folder takes a moment
                return !_sessionRunning;
            }
            try
            {
                var p = cur?.GameProcess;
                if (p != null && !p.HasExited && p.MainWindowHandle != IntPtr.Zero)
                {
                    if (IsIconic(p.MainWindowHandle)) ShowWindow(p.MainWindowHandle, 9);
                    SetForegroundWindow(p.MainWindowHandle);
                    Log("game: already running, brought to the front");
                    return false;
                }
            }
            catch { }
            Log("a game session is already running (the game is starting)");
            return false;
        }

        private async void PlayGame_Click(object sender, RoutedEventArgs e)
        {
            if (_sessionRunning && !await EndIdleSessionAsync()) return;
            if (_sessionRunning) return;
            if (!CheckOdysseyUsb("Play in 3D")) return;
            if ((CmbMode.SelectedItem as ModeItem)?.Mode.Type == StereoModeType.Ai2D)
            {
                // last resort: start the game as it is and convert the screen with the AI depth converter
                var exe = SelectedRow?.Exe; if (exe == null) { Log("game: exe not found"); return; }
                var aiToast = new GameStartToast(SelectedRow?.Title, SelectedRow?.Cover, exe, false, null); aiToast.Show(); aiToast.LoadCover(SelectedRow?.ArtKey, SelectedRow?.Title); aiToast.OnLog("starting ");
                try { Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = true }); Log("game: started " + exe + " (3D Conversion (AI))"); }
                catch (Exception ex) { Log("game: " + ex.Message); aiToast.Failed(ex.Message); return; }
                await Task.Delay(4000);
#if HAS_ONNX
                if (_conv == null) { CmbConvFormat.SelectedIndex = 0; ConvStart_Click(null, null); }
#endif
                return;
            }
            if (Demo.On) { Log("demo mode: no game is started"); return; }
            IStereoDisplay display = _proxy != null ? new ProxyBackedDisplay(_proxy) : DisplayDetector.Detect();
            _sessionLines = new List<string>();
            var s = BuildSession(display); if (s == null) return;
            var result = new GameSessionResult
            {
                Title = SelectedRow?.Title ?? s.Context.Game.Title, Key = s.Context.Game.Key, StoreId = s.Context.Game.StoreId, Exe = s.Context.GameExe,
                Layer = LayerName(s.Context.Mode.Type), Mode = s.Context.Mode.Type.ToString(), Start = DateTime.Now, Log = _sessionLines,
            };
            {
                var g = s.Context.Game; string exe0 = s.Context.GameExe;
                bool viaLauncher = g.LaunchUri != null || (exe0 != null && OdySee.Games.Pipelines.GameRunner.StartExe(exe0) != exe0);
                string launcher = g.LaunchUri != null ? (g.StoreId?.Contains("Minecraft") == true ? "the Minecraft Launcher" : "the Xbox app") : "the Rockstar Games Launcher";
                _startToast?.CloseNow();
                _startToast = new GameStartToast(result.Title, SelectedRow?.Cover, exe0, viaLauncher, Lang.T(launcher),
                    exe0 != null && s.Context.Mode.Type is StereoModeType.Wiz3D or StereoModeType.Geo11 or StereoModeType.ReshadeDepth && OdySee.Games.Compatibility.StoryMode.Applies(exe0) ? Lang.T(StoryModeNote) : null);
                _startToast.Show(); _startToast.LoadCover(SelectedRow?.ArtKey, SelectedRow?.Title);
            }
            _sessionRunning = true; BtnPlay.IsEnabled = true;   // a click again: brings the game to the front, or ends a finished session's wait
            bool force = ChkForce.IsChecked == true;   // read on the UI thread (the session runs on the thread pool)
            using var watch = new CancellationTokenSource();
            var cts = _sessionCts = new CancellationTokenSource();
            var endedTcs = _sessionEnded = new TaskCompletionSource();
            try
            {
                var run = Task.Run(() => s.RunAsync(cts.Token, ignoreWarnings: force));
                NoteRecentlyPlayed("game:" + s.Context.Game.Key);
                _gameKey = s.Context.Game.Key;
                _currentSession = s;
                _hooks?.SetKeyHook(true);   // Ctrl+Alt+O also in games that block registered hotkeys (GTA V)
                if (s.Context.Mode.Type == StereoModeType.Geo11) { _geo11Session = s; _geo11Keys = null; _ = WatchGeo11WeaveAsync(s, watch.Token); }
                if (s.Context.Mode.Type == StereoModeType.NativeSbs) _ = WatchSbsGameAsync(watch.Token);   // Minecraft + StereoCraft: weave once its window is up
                result.ExitCode = await run;
                lock (result.Log) result.ProcessSeen = !result.Log.Any(l => l.Contains("game process not seen"));
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { Log("game: session ended for a new start"); }
            catch (Exception ex) { Log("game: not started: " + ex.Message.Replace("\n", " | ")); Debug.WriteLine(ex); result.StartError = ex.Message.Replace("\n", " | "); _startToast?.Failed(ex.Message.Split('\n')[0]); }
            finally
            {
                watch.Cancel(); StopGameWeave(); _geo11Session = null; _geo11Keys = null; _currentSession = null; _hooks?.SetKeyHook(false);
                _sessionRunning = false; BtnPlay.IsEnabled = true; if (!(display is ProxyBackedDisplay)) display.Dispose();
                if (_sessionCts == cts) _sessionCts = null;
                result.End = DateTime.Now;
                _startToast?.CloseNow(); _startToast = null;   // still "starting" when the session ended: gone (an error stays until it fades)
                endedTcs.TrySetResult();
                bool forNewStart = cts.IsCancellationRequested; cts.Dispose();
                if (!forNewStart) AskAfterGame(result);   // ended for a new start: no question in between
            }
        }

        private List<string> _sessionLines = new();
        private GameStartToast _startToast;
        private const string StoryModeNote = "Story Mode only: BattlEye is off while 3D runs, GTA Online is not available";

        private static string LayerName(StereoModeType t) => t switch
        {
            StereoModeType.Wiz3D => "wiz3D", StereoModeType.Geo11 => "Geo-11", StereoModeType.Ogl3d => "OGL3D", StereoModeType.Vk3d => "VK3D", StereoModeType.Dx12_3d => "DX12_3D",
            StereoModeType.NativeSbs => "StereoCraft", StereoModeType.BuiltIn => "Built-in 3D", StereoModeType.SamsungHub => "Samsung native", StereoModeType.ReshadeDepth => "ReShade depth", _ => t.ToString(),
        };

        /// <summary>
        /// After a 3D session: a crash (Windows Error Reporting, exit code, not started) asks what happened and offers a GitHub
        /// report; a normal end of at least a minute asks for a rating. Off with "Ask how 3D worked after a game".
        /// </summary>
        private async void AskAfterGame(GameSessionResult r)
        {
            if (!_cfg.AskAfterGames || Demo.On) return;
            var crash = await Task.Run(() => SessionFeedback.Detect(r));
            if (crash == null && r.Played < TimeSpan.FromMinutes(1)) return;   // closed again at once: nothing to rate
            if (crash == null && SessionFeedback.Ratings().Any(x => x.Key == r.Key && x.Stars == 5)) return;   // rated 5 stars once: never asked again
            var w = new FeedbackWindow(r, crash);
            w.ShowDialog();
            if (w.StopAsking) { _cfg.AskAfterGames = false; _cfg.Save(); ChkAskAfterGames.IsChecked = false; }
        }

        // ---------------------------------------------------------------- report a bug (the button beside the settings gear)
        private void ReportBug_Click(object sender, RoutedEventArgs e) => OpenBugReport();

        private bool _bugOpen;
        private void OpenBugReport()
        {
            if (_bugOpen) return;
            _bugOpen = true;
            try
            {
                var shot = IsVisible && WindowState != WindowState.Minimized ? BugReport.CaptureWindow(this) : null;   // the window as it is, before the report opens over it
                new BugReportWindow(shot).ShowDialog();
            }
            finally { _bugOpen = false; }
        }

        private void AskAfterGames_Changed(object sender, RoutedEventArgs e) { _cfg.AskAfterGames = ChkAskAfterGames.IsChecked == true; _cfg.Save(); }

        // ---------------------------------------------------------------- weaving Geo-11's side-by-side picture from outside the game
        // Geo-11 renders left|right; its SRWeave (a dxgi.dll proxy) weaves it in the game. Games that take DXGI straight from
        // System32 (Guild Wars 2) bypass that proxy and show plain SBS. Then OdySee captures the Odyssey screen and weaves it in a
        // click-through full-screen window on top (nothing more is hooked into the game; about one frame of delay).
#if HAS_ONNX
        private OdySee.Convert.StereoConverter _gameConv;
#endif
        private string _gameKey;
        private const int HotkeyGameSwap = 0x0C01;
        private bool _gameSwapHooked;

        /// <summary>Ctrl+Alt+S while the game is woven from outside: swap the eyes (remembered per game).</summary>
        private void ToggleGameSwap()
        {
#if HAS_ONNX
            var c = _gameConv; if (c == null || _gameKey == null) return;
            c.Settings.SwapEyes = !c.Settings.SwapEyes;
            _cfg.GameSwapEyes.Remove(_gameKey);
            if (c.Settings.SwapEyes) _cfg.GameSwapEyes.Add(_gameKey);
            _cfg.Save();
            Log("game weave: eyes " + (c.Settings.SwapEyes ? "swapped" : "normal") + " (remembered for this game)");
#endif
        }

        private async Task WatchGeo11WeaveAsync(GameSession s, CancellationToken ct)
        {
            string dir = Path.GetDirectoryName(s.Context.GameExe);
            DateTime? swapSeen = null, layerSeen = null;
            // the logs of an earlier run are still there until the game starts and rewrites them: wait for that
            var since = DateTime.UtcNow;
            bool Fresh(string f) { try { var fi = new FileInfo(f); return fi.Exists && fi.LastWriteTimeUtc > since; } catch { return false; } }
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(2000, ct);
                    dir = Path.GetDirectoryName(s.Context.Geo11TargetExe ?? s.Context.GameExe);
                    string migotoLog = Path.Combine(dir, "d3d11_log.txt");
                    // OdySee's own layer says so in its log once it weaves
                    var layerLogs = new[] { dir }.Concat(Geo11Pipeline.WeaverSubdirs(dir).Select(sd => Path.Combine(dir, sd)))
                        .SelectMany(OdySee.Games.Layer.OdySeeLayer.Logs).Where(Fresh).ToList();
                    if (layerLogs.Count > 0 && await Task.Run(() => layerLogs.Any(f => FileContains(f, OdySee.Games.Layer.OdySeeLayer.WovenMarker))))
                    {
                        Log("game: woven in the game by the OdySee layer — " + GamePanelHotkeyText + " opens the 3D settings");
                        return;
                    }
                    // the layer is loaded but still connecting to the SR service: give it time before weaving from outside
                    if (layerLogs.Count > 0) { layerSeen ??= DateTime.UtcNow; if (DateTime.UtcNow - layerSeen < TimeSpan.FromSeconds(20)) continue; }
                    // the weaver also sits in the game's own DLL folders (GW2: bin64\cef); any copy that does more than start counts
                    var weaveLogs = new[] { dir }.Concat(Geo11Pipeline.WeaverSubdirs(dir).Select(sd => Path.Combine(dir, sd))).Select(d => Path.Combine(d, "SRWeave.log")).Where(Fresh).ToList();
                    if (weaveLogs.Count == 0 || !Fresh(migotoLog)) continue;
                    int weaveLines = await Task.Run(() => weaveLogs.Max(SafeLineCount));
                    if (weaveLines > 3) { Log("game: Geo-11 is woven in the game (SRWeave)"); return; }
                    if (swapSeen == null && await Task.Run(() => FileContains(migotoLog, "HackerSwapChain"))) swapSeen = DateTime.UtcNow;
                    if (swapSeen != null && DateTime.UtcNow - swapSeen > TimeSpan.FromSeconds(3)) { StartGameWeave(); return; }
                }
            }
            catch (OperationCanceledException) { }
        }

        private static int SafeLineCount(string f)
        {
            try { using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var r = new StreamReader(fs); int n = 0; while (r.ReadLine() != null) n++; return n; }
            catch { return 0; }
        }

        private static bool FileContains(string f, string text)
        {
            try { using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var r = new StreamReader(fs); string l; while ((l = r.ReadLine()) != null) if (l.Contains(text)) return true; }
            catch { }
            return false;
        }

        /// <summary>
        /// A game that renders side by side itself (Minecraft with StereoCraft, profile "OdySee 3D"): as soon as its window is up,
        /// OdySee weaves the side-by-side picture on the Odyssey (stopped with the session). The player's normal Minecraft, started
        /// from another profile, is left alone.
        /// </summary>
        private async Task WatchSbsGameAsync(CancellationToken ct)
        {
            try
            {
                DateTime? seen = null;
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(1000, ct);
                    var p = await Task.Run(() => OdySee.Games.Pipelines.MinecraftStereo.FindModdedWindow());
                    if (p == null) { seen = null; continue; }
                    seen ??= DateTime.UtcNow;
                    if (DateTime.UtcNow - seen < TimeSpan.FromSeconds(3)) continue;   // the window settles (size, full screen)
                    StartGameWeave("Minecraft renders side by side (StereoCraft): OdySee weaves it on the Odyssey");
                    return;
                }
            }
            catch (OperationCanceledException) { }
        }

        private void StartGameWeave(string why = null)
        {
#if HAS_ONNX
            if (_gameConv != null) return;
            // the 2D → 3D page fills _convMonitors only once it has been opened: ask Windows directly
            string ody = System.Windows.Forms.Screen.AllScreens.Select(sc => sc.DeviceName).FirstOrDefault(IsOdyssey3D);
            if (ody == null) { Log("game: the in-game weaver is not active and no Odyssey 3D monitor was found to weave on"); return; }
            var opt = new OdySee.Convert.ConverterOptions { Input = OdySee.Convert.StereoInput.SideBySide, SourceMonitor = ody, OutputMonitor = ody, ClickThrough = true };
            if (!PrepareOwnWeave(opt, "game")) { Log("game: the in-game weaver is not active and the LeiaSR weaver is not available"); return; }
            var conv = new OdySee.Convert.StereoConverter(opt);
            conv.Settings.Output = OdySee.Convert.StereoOutput.SideBySide;
            conv.Settings.DrawCursor = false;
            conv.Settings.SwapEyes = _gameKey != null && _cfg.GameSwapEyes.Contains(_gameKey);
            if (!_gameSwapHooked) { _gameSwapHooked = true; _hooks.HotkeyIdPressed += id => { if (id == HotkeyGameSwap) ToggleGameSwap(); }; }
            if (!_hooks.SetHotkey(HotkeyGameSwap, "Ctrl+Alt+S", allowRepeat: false)) Log("game weave: Ctrl+Alt+S is taken by another app (eye swap key not available)");
            conv.Failed += ex => Dispatcher.BeginInvoke(new Action(() => Log("game weave: " + ex.Message)));
            _gameConv = conv;
            conv.Start();
            Log("game: " + (why ?? "the game's DXGI bypasses the in-game weaver: OdySee weaves the side-by-side picture on the Odyssey instead"));
            _ = Task.Delay(3000).ContinueWith(_ => Dispatcher.BeginInvoke(new Action(() => { if (conv.Stats.Weaver != null) Log("game weave: " + conv.Stats.Weaver); })));
#else
            Log("game: the in-game weaver is not active (this build has no converter to weave from outside)");
#endif
        }

        private void StopGameWeave()
        {
#if HAS_ONNX
            var c = _gameConv; _gameConv = null;
            if (c == null) return;
            _hooks.SetHotkey(HotkeyGameSwap, "", allowRepeat: false);
            Task.Run(() => c.Stop());
            if (_conv == null && _playerConv == null) StopOdysseyWeave();
            Log("game weave: stopped");
#endif
        }

        private void Tools_Changed(object sender, RoutedEventArgs e)
        {
            _tools.Geo11Dir = NullIfEmpty(TxtGeo11Dir.Text); _tools.Geo11FixLibrary = NullIfEmpty(TxtGeo11Fixes.Text); _tools.CopySrDlls = ChkCopySr.IsChecked == true;
            _tools.ReShadeDir = NullIfEmpty(TxtReShadeDir.Text); _tools.ReShadeShaderDir = NullIfEmpty(TxtShaderDir.Text); _tools.ReShadeAddonDir = NullIfEmpty(TxtAddonDir.Text);
            try { Directory.CreateDirectory(OdyDir); File.WriteAllText(ToolsFile, JsonSerializer.Serialize(_tools, new JsonSerializerOptions { WriteIndented = true })); } catch (Exception ex) { Log("tools save failed: " + ex.Message); }
            CheckGame_Click(null, null);
        }

        private void BrowseTool_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = Lang.T("Select folder") };
            if (dlg.ShowDialog() != true) return;
            switch ((sender as Button)?.Tag as string)
            {
                case "Geo11Dir": TxtGeo11Dir.Text = dlg.FolderName; break;
                case "Geo11FixLibrary": TxtGeo11Fixes.Text = dlg.FolderName; break;
                case "ReShadeDir": TxtReShadeDir.Text = dlg.FolderName; break;
                case "ReShadeShaderDir": TxtShaderDir.Text = dlg.FolderName; break;
                case "ReShadeAddonDir": TxtAddonDir.Text = dlg.FolderName; break;
            }
            Tools_Changed(null, null);
        }

        private static string NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        /// <summary>Reuses the hub's existing bus connection for game sessions (one node, shared state).</summary>
        private sealed class ProxyBackedDisplay : IStereoDisplay
        {
            private readonly OdySee.Proxy.ProxyClient _p;
            public ProxyBackedDisplay(OdySee.Proxy.ProxyClient p) { _p = p; }
            public string Name => "Samsung Odyssey 3D"; public string Vendor => "Samsung";
            public DisplayCapabilities Capabilities => DisplayCapabilities.Toggle3D | DisplayCapabilities.StatusNotifications;
            public async Task<bool> IsReadyAsync() => await _p.CheckDeviceAsync() == true;
            public Task<bool?> Set3DAsync(bool on) => _p.Set3DAsync(on);
            public IReadOnlyList<string> Blockers => new OdysseyBlockers(_p.State).List;
            public void Dispose() { }
        }

        private sealed class OdysseyBlockers
        {
            public List<string> List { get; } = new List<string>();
            public OdysseyBlockers(OdySee.Proxy.MonitorState s)
            {
                if (s.DeviceResponding == false) List.Add("monitor USB link down");
                if (s.Pip == true) List.Add("PIP on"); if (s.Pivot == true) List.Add("portrait mode");
                if (s.Source3DCapable == false) List.Add("input is not the 3D input / not 3840x2160");
            }
        }

        /// <summary>
        /// The other wiz3D build folders that fit the game's exe (32/64-bit) besides the recommended one, as Stereopticon's "Render
        /// path" override: Stereo Injector DX9 / DX10-11 / Vulkan, AMD HD3D, 3D Vision Direct, OpenGL quad-buffer.
        /// </summary>
        private static IEnumerable<(string path, string label)> Wiz3dRenderPaths(GameRow row)
        {
            if (!OdySee.Games.Pipelines.Wiz3d.IsDownloaded || row?.Game == null) yield break;
            string exe = OdySee.Games.Pipelines.GameExeResolver.Resolve(row.Game, row.Profile);
            if (exe == null) yield break;
            string arch = OdySee.Games.Pipelines.Geo11Setup.ExeBits(exe) == 32 ? "32-bit" : "64-bit";
            var paths = new List<(string, string)>
            {
                ("Stereo-Injector/DX10-11/" + arch, "Stereo Injector, DirectX 10/11"), ("Stereo-Injector/DX9/" + arch, "Stereo Injector, DirectX 9"),
                ("Stereo-Injector/Vulkan/64-bit", "Stereo Injector, Vulkan"), ("HD3D/" + arch, "the game's own AMD HD3D"),
                ("3D-Vision-Direct/DX11/" + arch, "the game's own 3D Vision (DirectX 11)"), ("3D-Vision-Direct/DX9/" + arch, "the game's own 3D Vision (DirectX 9)"),
                ("OpenGL-Quad-Buffer-Stereo/" + arch, "the game's own OpenGL stereo"),
            };
            foreach (var (p, l) in paths)
            {
                string d = Path.Combine(OdySee.Games.Pipelines.Wiz3d.BuildDir, p.Replace('/', Path.DirectorySeparatorChar));
                if (Directory.Exists(d) && Directory.EnumerateFiles(d, "*.dll").Any() && !(p.Contains("Vulkan") && arch == "32-bit")) yield return (p, l);
            }
        }

        private void RefreshWiz3dStatus()
        {
            if (TxtWiz3dStatus == null) return;
            bool ok = OdySee.Games.Pipelines.Wiz3d.IsDownloaded;
            TxtWiz3dStatus.Text = ok ? Lang.T("wiz3D is set up") + " (" + OdySee.Games.Pipelines.Wiz3d.Version + "). " + Lang.T("Games wiz3D lists as working get it first; Play in 3D installs it and removes it afterwards.")
                : Lang.T("Not set up yet. Download wiz3D (about 45 MB from GitHub) and its compatibility list; everything else is automatic.");
            BtnWiz3dDownload.Content = Lang.T(ok ? "Check for update" : "Download wiz3D");
        }

        private void Wiz3dAuto_Click(object sender, RoutedEventArgs e) { _cfg.Wiz3dAutoUpdate = ChkWiz3dAuto.IsChecked == true; SaveCfg(); if (_cfg.Wiz3dAutoUpdate) _ = Wiz3dAutoUpdateAsync(force: true); }

        /// <summary>
        /// wiz3D updates on its own, independent of OdySee's version: the compatibility list and, when there is one, the newest build
        /// (only once wiz3D was downloaded with the player's consent; at most every 12 hours).
        /// </summary>
        private async Task Wiz3dAutoUpdateAsync(bool force = false)
        {
            if (!_cfg.Wiz3dAutoUpdate || !OdySee.Games.Pipelines.Wiz3d.IsDownloaded) return;
            // GTA V's fixed build lives in its own folder (Wiz3d.GtaFixDir), so the normal build keeps updating
            if (!force && DateTime.Now - _cfg.Wiz3dLastCheck < TimeSpan.FromHours(12)) return;
            await Task.Delay(force ? 0 : 8000);   // after the start-up work
            try
            {
                await OdySee.Games.Pipelines.Wiz3d.DownloadGamesAsync();
                _cfg.Wiz3dLastCheck = DateTime.Now; SaveCfg();
                if (await OdySee.Games.Pipelines.Wiz3d.UpdateAvailableAsync())
                {
                    string old = OdySee.Games.Pipelines.Wiz3d.Version;
                    TxtWiz3dStatus.Text = Lang.T("Downloading wiz3D …"); PrgWiz3d.Visibility = Visibility.Visible;
                    await OdySee.Games.Pipelines.Wiz3d.DownloadAsync(new Progress<double>(v => PrgWiz3d.Value = v));
                    Log("wiz3D updated: " + old + " -> " + OdySee.Games.Pipelines.Wiz3d.Version);
                }
                else Log("wiz3D: up to date (" + OdySee.Games.Pipelines.Wiz3d.Version + "), compatibility list refreshed");
            }
            catch (Exception ex) { Log("wiz3D update check: " + ex.Message); }
            finally { PrgWiz3d.Visibility = Visibility.Collapsed; RefreshWiz3dStatus(); }
        }

        private async void Wiz3dDownload_Click(object sender, RoutedEventArgs e)
        {
            if (OdySee.Games.Pipelines.Wiz3d.IsDownloaded)
            {
                BtnWiz3dDownload.IsEnabled = false;
                try
                {
                    await OdySee.Games.Pipelines.Wiz3d.DownloadGamesAsync();   // the compatibility list changes often: always fresh
                    if (!await OdySee.Games.Pipelines.Wiz3d.UpdateAvailableAsync()) { TxtWiz3dStatus.Text = Lang.T("wiz3D is up to date") + " (" + OdySee.Games.Pipelines.Wiz3d.Version + "), " + Lang.T("compatibility list refreshed."); return; }
                }
                catch (Exception ex) { Log("wiz3D update check: " + ex.Message); TxtWiz3dStatus.Text = ex.Message; return; }
                finally { BtnWiz3dDownload.IsEnabled = true; }
            }
            var ask = MessageBox.Show(this,
                Lang.T("OdySee will download the newest wiz3D build (about 45 MB) from github.com/Stereopticon-Org/wiz3D and its compatibility list from stereopticon.org.") + "\n\n" +
                Lang.T("wiz3D belongs to the Stereopticon project (LGPL-2.1, based on iZ3D). Files go to") + " " + OdySee.Games.Pipelines.Wiz3d.ToolsRoot + " " +
                Lang.T("and are copied into a game folder only while that game runs.") + "\n\n" + Lang.T("Download now?"),
                Lang.T("Download wiz3D"), MessageBoxButton.OKCancel, MessageBoxImage.Information);
            if (ask != MessageBoxResult.OK) return;
            BtnWiz3dDownload.IsEnabled = false; PrgWiz3d.Visibility = Visibility.Visible; PrgWiz3d.Value = 0;
            TxtWiz3dStatus.Text = Lang.T("Downloading wiz3D …");
            try
            {
                await OdySee.Games.Pipelines.Wiz3d.DownloadAsync(new Progress<double>(v => PrgWiz3d.Value = v));
                Log("wiz3D: " + OdySee.Games.Pipelines.Wiz3d.Version + " downloaded to " + OdySee.Games.Pipelines.Wiz3d.ToolsRoot);
                ScanGames_Click(null, null);
            }
            catch (Exception ex) { Log("wiz3D download: " + ex.Message); MessageBox.Show(this, ex.Message, Lang.T("Download failed"), MessageBoxButton.OK, MessageBoxImage.Warning); }
            finally { BtnWiz3dDownload.IsEnabled = true; PrgWiz3d.Visibility = Visibility.Collapsed; RefreshWiz3dStatus(); }
        }

        private void RefreshGeo11Status()
        {
            RefreshWiz3dStatus();
            if (TxtGeo11Status == null) return;
            bool ok = OdySee.Games.Compatibility.LayerPack.IsDownloaded;
            double mb = OdySee.Games.Compatibility.LayerPack.SizeBytes / 1048576.0;
            TxtGeo11Status.Text = ok ? Lang.T("3D layers are set up (Geo Gaming Hub ") + OdySee.Games.Compatibility.LayerPack.Version + Lang.T(" packages: geo-11, OGL3D, VK3D, DX12_3D, dgVoodoo2). In Games, every game shows its layer; Play in 3D installs it and removes it afterwards.")
                : Lang.T("Not set up yet. Download the 3D layer packages (Geo Gaming Hub ") + OdySee.Games.Compatibility.LayerPack.Version + ", " + mb.ToString("0") + Lang.T(" MB from GitHub); everything else is automatic.");
            BtnGeo11Download.Content = Lang.T(ok ? "Download again" : "Download 3D layers");
            if (!OdySee.Proxy.HubInstallation.SrPlatformInstalled) TxtGeo11Status.Text += Lang.T(" Needs Samsung's Odyssey 3D Hub (LeiaSR runtime) for glasses-free 3D.");
        }

        private async void Geo11Download_Click(object sender, RoutedEventArgs e)
        {
            double mb = OdySee.Games.Compatibility.LayerPack.SizeBytes / 1048576.0;
            var ask = MessageBox.Show(this,
                Lang.T("OdySee will download the Geo Gaming Hub ") + OdySee.Games.Compatibility.LayerPack.Version + Lang.T(" release (") + mb.ToString("0") + Lang.T(" MB) from\n") + OdySee.Games.Compatibility.LayerPack.ReleaseUrl +
                Lang.T("\n\nIts packages belong to their authors and their licences apply: geo-11 (geo-11 team), Unity / UE4 Universal Fix (LOSTI and others), dgVoodoo2 (Dege), ") +
                Lang.T("SRWeave, OGL3D and DX12_3D (MIT), VK3D (licence not stated), DXVK (zlib). Files go to ") + OdySee.Games.Compatibility.LayerPack.ToolsRoot +
                Lang.T(" and are copied into a game folder only while that game runs.\n\nDownload now?"),
                "Download 3D layers", MessageBoxButton.OKCancel, MessageBoxImage.Information);
            if (ask != MessageBoxResult.OK) return;
            BtnGeo11Download.IsEnabled = false; PrgGeo11.Visibility = Visibility.Visible; PrgGeo11.Value = 0;
            TxtGeo11Status.Text = Lang.T("Downloading the 3D layer packages …");
            try
            {
                await OdySee.Games.Compatibility.LayerPack.DownloadAsync(new Progress<double>(v => PrgGeo11.Value = v));
                Log("3D layers: Geo Gaming Hub " + OdySee.Games.Compatibility.LayerPack.Version + " downloaded to " + OdySee.Games.Compatibility.LayerPack.ToolsRoot);
                ScanGames_Click(null, null);
            }
            catch (Exception ex) { Log("3D layers download: " + ex.Message); MessageBox.Show(this, ex.Message, "Download failed", MessageBoxButton.OK, MessageBoxImage.Warning); }
            finally { BtnGeo11Download.IsEnabled = true; PrgGeo11.Visibility = Visibility.Collapsed; RefreshGeo11Status(); }
        }
    }
}
