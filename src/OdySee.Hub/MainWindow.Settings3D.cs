using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using OdySee.Convert;

namespace OdySee.HubApp
{
    /// <summary>
    /// The settings in the 3D view, written by hand (not read from the window's pages): short sections, a clear name and the
    /// current value per row, details on sub-pages behind a row with an arrow, and a sentence of help for the chosen row.
    /// Every row drives the window's own control (a switch is toggled like a click, a list gets its selection), so the window's
    /// logic runs as before and both always show the same. Depth and convergence are not here: they live in the 3D panel
    /// (Ctrl+Alt+O, or a right click on the 3D switch).
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>Sub-pages: opened from a row of their parent, not listed themselves.</summary>
        private static readonly (string id, string parent, string label, string glyph)[] SettingSubPages =
        {
            ("Sub.Folders", "PageLibrarySetup", "Folders", ""),
            ("Sub.GameTools", "PageGameSetup", "3D tools for games", ""),
            ("Sub.ConvHead", "PageConvert", "Look around with your head", ""),
            ("Sub.ConvAuto", "PageConvert", "Automatic 3D for apps", ""),
            ("Sub.ConvSbsApp", "PageConvert", "Apps in 3D while full screen", ""),
            ("Sub.ConvModels", "PageConvert", "More depth models", ""),
            ("Sub.SamsungHub", "PageGlasses", "Samsung's 3D Hub", ""),
            ("Sub.EyeTracking", "PageGlasses", "Eye tracking", ""),
            ("Sub.HeadSensors", "PageGlasses", "Head sensors", ""),
            ("Sub.VirtualScreen", "PageGlasses", "Virtual screen", ""),
            ("Sub.Monitors", "PageGlasses", "Monitor controls (DDC/CI)", ""),
        };

        /// <summary>The rows' actions per page (by row id): a value in, optionally the id of a page to open next.</summary>
        private readonly Dictionary<string, List<Func<double, string>>> _setActs = new();

        /// <summary>A settings page being written: rows and their actions.</summary>
        private sealed class SetPage
        {
            public readonly PageModel M = new();
            public readonly List<Func<double, string>> A = new();
            private PageItem Row(PageItem it, Func<double, string> act, string help, string icon)
            {
                it.Help = help == null ? null : Lang.T(help); it.Icon = icon;
                if (act != null) { it.Id = A.Count; A.Add(act); }
                M.Items.Add(it);
                return it;
            }
            public SetPage Head(string label, string icon = null) { M.Items.Add(new PageItem { Kind = PageItemKind.Header, Label = Lang.T(label), Icon = icon }); return this; }
            public SetPage Info(string text) { if (!string.IsNullOrWhiteSpace(text)) M.Items.Add(new PageItem { Kind = PageItemKind.Info, Text = text.Trim() }); return this; }
            public SetPage Note(string text) { if (!string.IsNullOrWhiteSpace(text)) M.Items.Add(new PageItem { Kind = PageItemKind.Note, Text = Lang.T(text) }); return this; }
            public SetPage Toggle(string label, bool on, Action<bool> set, string help = null, string icon = null)
            { Row(new PageItem { Kind = PageItemKind.Toggle, Label = Lang.T(label), On = on }, v => { set(v > 0.5); return null; }, help, icon); return this; }
            public SetPage Slider(string label, double value, double min, double max, string valueText, Action<double> set, string help = null, double step = 0, string icon = null)
            { Row(new PageItem { Kind = PageItemKind.Slider, Label = Lang.T(label), Value = value, Min = min, Max = max, Step = step, ValueText = valueText }, v => { set(v); return null; }, help, icon); return this; }
            public SetPage Choice(string label, string[] options, int selected, Action<int> set, string help = null, string icon = null)
            {
                if (options.Length == 0) return this;
                Row(new PageItem { Kind = PageItemKind.Choice, Label = Lang.T(label), Options = options.Select(Lang.T).ToArray(), Selected = selected }, v => { set((int)v); return null; }, help, icon);
                return this;
            }
            public SetPage Link(string label, string value, string target, string help = null, string icon = null)
            { Row(new PageItem { Kind = PageItemKind.Link, Label = Lang.T(label), ValueText = value }, _ => target, help, icon); return this; }
            /// <summary>A row that does something when chosen (name, a value on the right, an arrow).</summary>
            public SetPage Do(string label, string value, Action act, string help = null, string icon = null)
            { Row(new PageItem { Kind = PageItemKind.Link, Label = label, ValueText = value }, _ => { act(); return null; }, help, icon); return this; }
            public SetPage Buttons(string label, string[] buttons, Action<int> press, string help = null, string icon = null)
            { Row(new PageItem { Kind = PageItemKind.Buttons, Label = label, Options = buttons.Select(Lang.T).ToArray() }, v => { press((int)v); return null; }, help, icon); return this; }
        }

        // ---------------------------------------------------------------- driving the window's controls
        /// <summary>Toggles a check box like a click (its Click and Checked handlers both run).</summary>
        private static void SetCheck(CheckBox c, bool on)
        {
            if (c == null || (c.IsChecked == true) == on) return;
            if (new CheckBoxAutomationPeer(c).GetPattern(PatternInterface.Toggle) is IToggleProvider t) t.Toggle(); else c.IsChecked = on;
        }
        private static void Press(Button b) { if (b != null && new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke) is IInvokeProvider p) p.Invoke(); }
        private static bool On(CheckBox c) => c?.IsChecked == true;
        private static string[] Items(ComboBox c) => c == null ? Array.Empty<string>() : c.Items.Cast<object>().Select(x => TextOf(x is ComboBoxItem ci ? ci.Content : x) ?? x?.ToString() ?? "").ToArray();
        private static void Pick(ComboBox c, int i) { if (c != null && i >= 0 && i < c.Items.Count) c.SelectedIndex = i; }
        private static string Shown(TextBlock t) => t == null ? null : TextOf(t);
        private static IEnumerable<RadioButton> Radios(DependencyObject root, string group)
        {
            foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            {
                if (c is RadioButton r && r.GroupName == group) yield return r;
                foreach (var x in Radios(c, group)) yield return x;
            }
        }

        /// <summary>Something that needs the window (a file dialog, typing): a full-screen view closes first, the window shows the page.</summary>
        private void InWindow(string page, Action a = null)
        {
            if (_gamesView != null || _libView != null) { LeaveFullScreenTo(page); if (a != null) Dispatcher.BeginInvoke(a); }
            else { a?.Invoke(); if (a == null) SwitchFromLibraryView(page); }
        }

        /// <summary>The hand-written page for a settings section (null: not one of them).</summary>
        private readonly HashSet<string> _set3DSeen = new();

        private PageModel BuildSettings3D(string page)
        {
            if (_set3DSeen.Add(page))   // the first time: what the window does when its page opens
            {
                try
                {
                    if (page is "PageConvert" or "Sub.ConvModels") ConvRefresh();
                    if (page == "PageGlasses") GlassesRefresh();
                    if (page == "Sub.EyeTracking") TuneReload_Click(null, null);
                    if (page is "PageLibrarySetup" or "Sub.Folders") LibraryRefresh();
                    if (page == "PagePlayer") PlayerRefresh();
                }
                catch (Exception ex) { Log("settings: " + ex.Message); }
            }
            var p = new SetPage();
            switch (page)
            {
                case "PageGeneral": General(p); break;
                case "Page3D": Display(p); break;
                case "PageLibrarySetup": Movies(p); break;
                case "Sub.Folders": Folders(p); break;
                case "PageGameSetup": Games(p); break;
                case "Sub.GameTools": GameTools(p); break;
                case "PageConvert": Conversion(p); break;
                case "Sub.ConvHead": ConvHead(p); break;
                case "Sub.ConvAuto": ConvAuto(p); break;
                case "Sub.ConvSbsApp": ConvSbsApp(p); break;
                case "Sub.ConvModels": ConvModels(p); break;
                case "PageGlasses": Devices(p); break;
                case "Sub.SamsungHub": SamsungHub(p); break;
                case "Sub.EyeTracking": EyeTracking(p); break;
                case "Sub.HeadSensors": HeadSensors(p); break;
                case "Sub.VirtualScreen": VirtualScreen(p); break;
                case "Sub.Monitors": Monitors(p); break;
                case "PageAccounts": Accounts(p); break;
                case "PageAdvanced": Advanced(p); break;
                case "PagePlayer": PlayerPage(p); break;
                default: return null;
            }
            var sub = SettingSubPages.FirstOrDefault(s => s.id == page);
            p.M.Title = sub.id != null ? Lang.T(sub.label) : _opt3DTitle(page);
            p.M.Overline = sub.id != null ? Lang.T(_opt3DTitle(sub.parent)).ToUpperInvariant() : Lang.T("SETTINGS");
            _setActs[page] = p.A;
            return p.M;
        }

        // ---------------------------------------------------------------- the pages
        private void General(SetPage p)
        {
            p.Head("Language and sound", "")
             .Choice("Language", Items(CmbLanguage), CmbLanguage.SelectedIndex, i => Pick(CmbLanguage, i), "The language of OdySee. Applies after a restart.")
             .Toggle("Navigation sounds", On(ChkUiSounds), v => SetCheck(ChkUiSounds, v), "A soft tick when you move with the controller or the keyboard.");
            p.Head("Start", "")
             .Toggle("Start with Windows", On(ChkAutoStart), v => SetCheck(ChkAutoStart, v), "OdySee starts when you sign in to Windows.")
             .Toggle("Keep running in the tray", On(ChkCloseToTray), v => SetCheck(ChkCloseToTray, v), "Closing the window does not end OdySee; it stays in the tray.")
             .Toggle("Start hidden in the tray", On(ChkStartInTray), v => SetCheck(ChkStartInTray, v), "OdySee starts without opening its window.");
            p.Head("Updates", "")
             .Toggle("Look for updates", On(ChkCheckUpdates), v => SetCheck(ChkCheckUpdates, v), "Checks GitHub for a new OdySee version.")
             .Info(Shown(TxtUpdateState))
             .Buttons(null, new[] { "Check now", "Run setup again" }, i => { if (i == 0) UpdateCheck_Click(null, null); else InWindow("PageGeneral", () => RunSetup_Click(null, null)); }, "Look for a new version now, or go through the first-start steps again.");
        }

        private void Display(SetPage p)
        {
            var methods = new[] { RbMethodFlag, RbMethodSr, RbMethodBoth };
            p.Head("3D", "")
             .Choice("How 3D is switched", new[] { "Monitor 3D flag", "SR lens hint", "Both" }, Array.FindIndex(methods, r => r.IsChecked == true), i => methods[i].IsChecked = true,
                     "The 3D flag talks to the monitor directly over USB; the lens hint goes through Samsung's 3D software. Both is the safest.")
             .Buttons(Lang.T("3D on/off key") + " · " + (string.IsNullOrWhiteSpace(TxtHotkey.Text) ? Lang.T("Not set") : TxtHotkey.Text), new[] { "Change in the window" }, _ => InWindow("Page3D"),
                      "Switches the Odyssey between 2D and 3D from anywhere.", "")
             .Toggle("Keep 3D switched on", On(ChkKeepAlive), v => SetCheck(ChkKeepAlive, v), "Keeps 3D on while OdySee runs; if OdySee stops, the monitor goes back to 2D.");
            p.Head("Picture", "");
            if (CmbBrightTarget.Items.Count > 1)
                p.Choice("Brightness of", Items(CmbBrightTarget), CmbBrightTarget.SelectedIndex, i => Pick(CmbBrightTarget, i), "Which screen the brightness controls.");
            p.Slider("Brightness", SldBright.Value, SldBright.Minimum, SldBright.Maximum, Shown(TxtBright), v => SldBright.Value = Math.Round(v), "The same as the brightness in the Windows settings.", 1)
             .Toggle("Show brightness on screen", On(ChkBrightOsd), v => SetCheck(ChkBrightOsd, v), "A small indicator appears when the brightness changes.")
             .Info(Lang.T("Brightness keys") + ": " + TxtBrightUpKey.Text + " / " + TxtBrightDownKey.Text);
            var modes = new[] { RbPmStandard, RbPmMixed, RbPmMovie, RbPmGames };
            if (modes.All(r => r.IsEnabled))
                p.Choice("Picture mode", new[] { "Standard", "Mixed", "Movie", "Games" }, Array.FindIndex(modes, r => r.IsChecked == true), i => modes[i].IsChecked = true, "The monitor's picture mode.");
            else p.Note(Shown(TxtPmHint));
            p.Note("3D depth and convergence: Ctrl+Alt+O, View + Menu on the controller, or a right click on the 3D switch.");
        }

        private void Movies(SetPage p)
        {
            p.Head("Library", "")
             .Link("Folders", string.Format(Lang.T("{0} folders"), _cfg.LibraryFolders.Count), "Sub.Folders", "Where OdySee looks for your films and series.")
             .Info(Shown(TxtLibStatus))
             .Buttons(null, new[] { "Scan and match" }, _ => LibScan_Click(null, null), "Looks for new films and series and fetches their posters and summaries.");
            p.Head("Look", "")
             .Choice("Layout", Items(CmbLibraryStyle), CmbLibraryStyle.SelectedIndex, i => Pick(CmbLibraryStyle, i), "How the library is laid out in 3D.")
             .Toggle("Background video", On(ChkLibAutoplay), v => SetCheck(ChkLibAutoplay, v), "The chosen film plays silently behind its title.")
             .Toggle("Backgrounds in 3D", On(ChkLibBack3D), v => SetCheck(ChkLibBack3D, v), "The depth AI turns the pictures behind films and games into 3D.")
             ;
            if (WorldsEnabled)   // the background worlds are switched off for now: no rows that would do nothing
                p.Choice("3D background", Items(CmbLibraryWorld), CmbLibraryWorld.SelectedIndex, i => Pick(CmbLibraryWorld, i), "The world behind the library.")
                 .Toggle("Head tracking", On(ChkLibHead), v => SetCheck(ChkLibHead, v), "The 3D background follows your head, as if you looked through a window.");
        }

        private void Folders(SetPage p)
        {
            p.Head("Folders", "");
            if (_cfg.LibraryFolders.Count == 0) p.Note("No folder yet. Add one with your films or series.");
            for (int k = 0; k < _cfg.LibraryFolders.Count; k++)
            {
                string f = _cfg.LibraryFolders[k];
                p.Buttons(f, new[] { "Remove" }, _ => { _cfg.LibraryFolders.Remove(f); _cfg.Save(); LibraryRefresh(); }, "Removes the folder from the library (the files stay where they are).");
            }
            p.Buttons(null, new[] { "Add folder", "Scan and match" }, i => { if (i == 0) InWindow("PageLibrarySetup", () => LibAddFolder_Click(null, null)); else LibScan_Click(null, null); }, "Adds a folder with films or series; the library is scanned right after.");
        }

        private void Games(SetPage p)
        {
            UpdateGameLibState();
            p.Head("Library", "")
             .Info(Shown(TxtGameLibState))
             .Buttons(null, new[] { "Scan again", "Add a game…", "Import Samsung list" }, i =>
             {
                 if (i == 0) ScanGames_Click(null, null);
                 else if (i == 1) InWindow("PageGameSetup", AddGame_Click);
                 else InWindow("PageGameSetup", () => ImportSamsung_Click(null, null));
             }, "Finds installed games in Steam, Epic, GOG, EA, Ubisoft, Battle.net and Xbox, or adds one by hand.")
             .Toggle("Ask how 3D worked after a game", On(ChkAskAfterGames), v => SetCheck(ChkAskAfterGames, v), "After a game, a short question whether 3D worked.");
            p.Head("Pictures", "")
             .Info(Shown(TxtKeyStateSgdb))
             .Buttons(null, new[] { "Paste key", "Remove key" }, i => { if (i == 0) PasteKey("Sgdb"); else SetKey("Sgdb", ""); }, "SteamGridDB gives games that are not on Steam their covers, backgrounds and logos. Copy your free key on steamgriddb.com, then paste it.");
            p.Head("3D tools", "")
             .Link("wiz3D, Geo-11, ReShade", Lang.T(OdySee.Games.Pipelines.Wiz3d.IsDownloaded ? "Set up" : "Not set up"), "Sub.GameTools", "The free 3D add-ons OdySee uses to play games in 3D.");
        }

        private void GameTools(SetPage p)
        {
            p.Head("wiz3D", "")
             .Info(Shown(TxtWiz3dStatus))
             .Toggle("Keep wiz3D up to date", On(ChkWiz3dAuto), v => SetCheck(ChkWiz3dAuto, v), "Fetches the newest wiz3D build and its game list now and then.")
             .Buttons(null, new[] { TextOf(BtnWiz3dDownload.Content) ?? "Download wiz3D" }, _ => Press(BtnWiz3dDownload), "wiz3D draws a picture for each eye in the game.");
            p.Head("3D layers", "")
             .Info(Shown(TxtGeo11Status))
             .Buttons(null, new[] { TextOf(BtnGeo11Download.Content) ?? "Download 3D layers" }, _ => Press(BtnGeo11Download), "Geo-11, OGL3D, VK3D and DX12_3D: 3D for games wiz3D does not cover.")
             .Toggle("Copy SR DLLs next to the game", On(ChkCopySr), v => SetCheck(ChkCopySr, v), "Only if a game does not find Samsung's 3D files.");
            p.Head("Folders (optional)", "");
            void Folder(string label, TextBox box, string tag, string help) =>
                p.Buttons(Lang.T(label) + " · " + (string.IsNullOrWhiteSpace(box.Text) ? Lang.T("Not set") : box.Text.Trim()), new[] { "Browse" }, _ => InWindow("PageGameSetup", () => BrowseTool_Click(new Button { Tag = tag }, null)), help);
            Folder("Own Geo-11", TxtGeo11Dir, "Geo11Dir", "Your own Geo-11 instead of the automatic package.");
            Folder("Fix library", TxtGeo11Fixes, "Geo11FixLibrary", "One folder per game with community fixes.");
            Folder("ReShade", TxtReShadeDir, "ReShadeDir", "The folder with ReShade64.dll, for games that use ReShade.");
            Folder("ReShade shaders", TxtShaderDir, "ReShadeShaderDir", "The folder with the .fx shaders.");
            Folder("ReShade add-on", TxtAddonDir, "ReShadeAddonDir", "The SR add-on for ReShade.");
        }

        private void Conversion(SetPage p)
        {
            p.Head("3D Conversion", "")
             .Buttons(Shown(TxtConvStats), new[] { TextOf(BtnConvStart.Content) ?? "Start" }, _ => Press(BtnConvStart), "Turns what is on the Odyssey into 3D with the depth AI.");
            p.Head("Picture", "")
             .Choice("Depth model", Items(CmbDepthModel), CmbDepthModel.SelectedIndex, i => Pick(CmbDepthModel, i), "The AI that estimates the depth. Larger models look better and need more of the graphics card.")
             .Choice("Quality", Items(CmbDepthQuality), CmbDepthQuality.SelectedIndex, i => Pick(CmbDepthQuality, i), "Faster or sharper depth.")
             .Choice("Screen", Items(CmbConvSource), CmbConvSource.SelectedIndex, i => Pick(CmbConvSource, i), "Which screen is turned into 3D.")
             .Choice("Format", Items(CmbConvFormat), CmbConvFormat.SelectedIndex, i => Pick(CmbConvFormat, i), "Side by side for the Odyssey; the others are for testing.")
             .Toggle("Swap eyes", On(ChkConvSwap), v => SetCheck(ChkConvSwap, v), "If left and right look the wrong way round.")
             .Toggle("Show the mouse pointer", On(ChkConvCursor), v => SetCheck(ChkConvCursor, v), "Draws the pointer into the 3D picture.")
             .Toggle("The picture already shows left | right", On(ChkConvSbsInput), v => SetCheck(ChkConvSbsInput, v), "For a game or video that already outputs side by side: shown in 3D without the depth AI.");
            p.Head("More", "")
             .Link("Look around with your head", Lang.T(On(ChkConvHead) ? "On" : "Off"), "Sub.ConvHead", "The 3D picture follows your head (motion parallax).")
             .Link("Automatic 3D for apps", Lang.T(On(ChkAuto3D) ? "On" : "Off"), "Sub.ConvAuto", "Chosen apps start in 3D by themselves.")
             .Link("Apps in 3D while full screen", Lang.T(On(ChkSbsApp) ? "On" : "Off"), "Sub.ConvSbsApp", "For example a side-by-side video in Firefox in full screen.")
             .Link("More depth models", "", "Sub.ConvModels", "Download larger or faster models.")
             .Toggle("VSync", On(ChkConvVsync), v => SetCheck(ChkConvVsync, v), "Smoother picture, a little more delay.")
             .Toggle("Click through the 3D picture", On(ChkConvClickThrough), v => SetCheck(ChkConvClickThrough, v), "Clicks go to the program under the 3D picture.");
            p.Note("3D depth and convergence: Ctrl+Alt+O, View + Menu on the controller, or a right click on the 3D switch.");
        }

        private void ConvHead(SetPage p)
        {
            p.Toggle("Look around with your head", On(ChkConvHead), v => SetCheck(ChkConvHead, v), "Near objects move against far ones as you move your head, like looking through a window.")
             .Choice("Head source", Items(CmbConvHeadSource), CmbConvHeadSource.SelectedIndex, i => Pick(CmbConvHeadSource, i), "The Odyssey's eye tracker, a test with the mouse, or the head sensors of XR glasses.")
             .Slider("Strength", SldConvLook.Value, SldConvLook.Minimum, SldConvLook.Maximum, Shown(TxtConvLook), v => SldConvLook.Value = v, "How far the picture moves with your head.")
             .Toggle("Up and down too", On(ChkConvLookVertical), v => SetCheck(ChkConvLookVertical, v))
             .Buttons(null, new[] { "Recenter" }, _ => ConvRecenter_Click(null, null), "Your head's current position becomes the middle.");
        }

        private void ConvAuto(SetPage p)
        {
            var apps = (TxtAutoProcs.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            p.Toggle("Automatic 3D for these apps", On(ChkAuto3D), v => SetCheck(ChkAuto3D, v), "When one of these apps comes to the front, the Odyssey switches to 3D.")
             .Toggle("Back to 2D for other apps", On(ChkAutoOff), v => SetCheck(ChkAutoOff, v), "When another app comes to the front, the Odyssey goes back to 2D.")
             .Info(apps.Length == 0 ? Lang.T("No apps yet.") : string.Join(", ", apps))
             .Buttons(null, new[] { "+ Add the app in front" }, _ => AddForeground_Click(null, null), "Adds the app that is in front right now.");
        }

        private void ConvSbsApp(SetPage p)
        {
            p.Toggle("Apps in 3D while full screen", On(ChkSbsApp), v => SetCheck(ChkSbsApp, v), "These apps are shown in 3D (left | right) only while they are full screen on the Odyssey.")
             .Info(TxtSbsApps.Text)
             .Buttons(null, new[] { "+ App in front (3 s)" }, _ => SbsAppAdd_Click(null, null), "Click, then bring the app to the front within 3 seconds.")
             .Info(Shown(TxtSbsAppState));
        }

        private void ConvModels(SetPage p)
        {
            p.Choice("Model", Items(CmbDlModel), CmbDlModel.SelectedIndex, i => Pick(CmbDlModel, i), "Models with a non-commercial licence ask before they download.")
             .Buttons(null, new[] { TextOf(BtnDlModel.Content) ?? "Download" }, _ => DlModel_Click(null, null), "Downloads the model from Hugging Face and checks it.")
             .Info(Shown(TxtDl));
        }

        private void Devices(SetPage p)
        {
            UpdateOdysseyDevice();
            p.Head("Samsung Odyssey 3D", "")
             .Info(Shown(TxtOdysseyDevice))
             .Buttons(null, new[] { "Check again" }, _ => UpdateOdysseyDevice(), "Reads the monitor, the USB cable and Samsung's 3D software again.")
             .Link("Samsung's 3D Hub", Lang.T(On(ChkManageSamsung) ? "Managed by OdySee" : "Not managed"), "Sub.SamsungHub", "Samsung's own app: OdySee can turn off its automatic conversion so the two don't get in each other's way.")
             .Link("Eye tracking", "", "Sub.EyeTracking", "Fine-tuning of the eye tracker for higher refresh rates.");
            p.Head("XR glasses", "")
             .Info(Shown(TxtGlassesList))
             .Buttons(null, BtnXreal3D.IsEnabled ? new[] { "Scan again", "Use for 3D Conversion", "XREAL: 3D", "XREAL: 2D" } : new[] { "Scan again", "Use for 3D Conversion" }, i =>
             {
                 if (i == 0) GlassesRescan_Click(null, null); else if (i == 1) GlassesUseFor3D_Click(null, null); else if (i == 2) Xreal3D_Click(null, null); else Xreal2D_Click(null, null);
             }, "Glasses with USB-C video (XREAL, RayNeo, VITURE, Rokid) or any side-by-side display.")
             .Link("Head sensors", Items(CmbPoseSource).ElementAtOrDefault(CmbPoseSource.SelectedIndex) is string src && CmbPoseSource.SelectedIndex > 0 ? src.Split(' ')[0] : Lang.T("Off"), "Sub.HeadSensors", "The glasses' motion sensors for a screen that stays still in the room.")
             .Link("Virtual screen", Items(CmbScreenMode).ElementAtOrDefault(CmbScreenMode.SelectedIndex)?.Split(' ')[0], "Sub.VirtualScreen", "Size and distance of the screen in the glasses.");
            p.Head("Monitors", "")
             .Link("Monitor controls (DDC/CI)", string.Format(Lang.T("{0} found"), CmbMonitor.Items.Count), "Sub.Monitors", "Settings a monitor accepts over its video cable.");
        }

        private void SamsungHub(SetPage p)
        {
            p.Toggle("Let OdySee manage Samsung's 3D Hub", On(ChkManageSamsung), v => SetCheck(ChkManageSamsung, v), "Turns off the Hub's full-screen detection and automatic conversion, so it does not fight OdySee.")
             .Info(Shown(TxtManageSamsung))
             .Buttons(null, new[] { "Apply now" }, _ => SamsungApplyNow_Click(null, null), "Restarts Samsung's Hub with these settings (Windows asks for permission).")
             .Link("Samsung's settings file", "", "PageHub", "All of the Hub's values, including hidden ones. For experts.");
        }

        private void EyeTracking(SetPage p)
        {
            var hz = Radios(PageGlasses, "hz").ToArray();
            p.Note("Experimental · needs admin rights")
             .Choice("Refresh rate", hz.Select(r => TextOf(r.Content) ?? "").ToArray(), Array.FindIndex(hz, r => r.IsChecked == true), i => hz[i].IsChecked = true, "Fills in a suggested prediction time for your refresh rate.")
             .Slider("Prediction time", SldPredict.Value, SldPredict.Minimum, SldPredict.Maximum, Shown(TxtPredict), v => SldPredict.Value = v, "How far ahead the eye tracker guesses where your eyes will be. Samsung: 15.6 ms.")
             .Slider("Camera latency", SldLatency.Value, SldLatency.Minimum, SldLatency.Maximum, Shown(TxtLatency), v => SldLatency.Value = v, "The delay of the tracking camera.")
             .Choice("When tracking is lost", Items(CmbNotTracking), CmbNotTracking.SelectedIndex, i => Pick(CmbNotTracking, i), "Keep 3D, or show one eye's picture while no face is seen.")
             .Buttons(null, new[] { "Apply", "Samsung defaults", "Last backup" }, i => { if (i == 0) TuneApply_Click(null, null); else if (i == 1) TuneDefaults_Click(null, null); else TuneRestore_Click(null, null); }, "Apply writes the values for Samsung's eye tracker (Windows asks for permission).")
             .Info(Shown(TxtTuneState));
        }

        private void HeadSensors(SetPage p)
        {
            p.Choice("Source", Items(CmbPoseSource), CmbPoseSource.SelectedIndex, i => Pick(CmbPoseSource, i), "XREAL glasses are read directly; others through their own app or OpenTrack.")
             .Buttons(null, new[] { "Recenter" }, _ => PoseRecenter_Click(null, null), "The current direction becomes straight ahead.")
             .Info(Shown(TxtPoseStatus));
        }

        private void VirtualScreen(SetPage p)
        {
            p.Choice("Mode", Items(CmbScreenMode), CmbScreenMode.SelectedIndex, i => Pick(CmbScreenMode, i), "Fixed to the glasses, fixed in the room, or slowly following you.")
             .Slider("Distance", SldScreenDist.Value, SldScreenDist.Minimum, SldScreenDist.Maximum, Shown(TxtScreenDist), v => SldScreenDist.Value = v, "How far away the screen appears.")
             .Slider("Screen width", SldScreenWidth.Value, SldScreenWidth.Minimum, SldScreenWidth.Maximum, Shown(TxtScreenWidth), v => SldScreenWidth.Value = v, "How big the screen appears.")
             .Slider("Field of view", SldGlassesFov.Value, SldGlassesFov.Minimum, SldGlassesFov.Maximum, Shown(TxtGlassesFov), v => SldGlassesFov.Value = v, "The glasses' field of view (set by itself for known glasses).");
        }

        private void Monitors(SetPage p)
        {
            p.Choice("Monitor", Items(CmbMonitor), CmbMonitor.SelectedIndex, i => Pick(CmbMonitor, i), "The monitor whose controls are shown in the window.")
             .Buttons(null, new[] { "Scan again", "Show in the window" }, i => { if (i == 0) RescanDdc_Click(null, null); else InWindow("PageGlasses"); }, "All of a monitor's controls are listed in the window.")
             .Head("Detected displays & runtimes", "")
             .Info(Shown(TxtRuntime));
        }

        private void Accounts(SetPage p)
        {
            UpdateKeyStates();
            void Key(string name, TextBlock state, string help) =>
                p.Info(Shown(state)).Buttons(null, new[] { "Paste key", "Remove key" }, i => { if (i == 0) PasteKey(name); else SetKey(name, ""); }, help);
            p.Head("Films and series", "");
            Key("Tmdb", TxtKeyStateTmdb, "Posters, backgrounds and summaries. Free key at themoviedb.org → Settings → API; copy it, then paste it here.");
            Key("OpenSubs", TxtKeyStateOpenSubs, "Downloads subtitles. Free key at opensubtitles.com/consumers.");
            p.Head("Games", "");
            Key("Sgdb", TxtKeyStateSgdb, "Pictures for games that are not on Steam. Free key at steamgriddb.com → Preferences → API.");
            p.Head("Video sites", "")
             .Choice("Sign-in from", Items(CmbYtCookies), CmbYtCookies.SelectedIndex, i => Pick(CmbYtCookies, i), "Only when a video site asks for a sign-in: OdySee then uses that browser's sign-in on this PC.");
        }

        private void PlayerPage(SetPage p)
        {
            string clip = null;
            try { if (Clipboard.ContainsText()) { var tx = Clipboard.GetText(); clip = tx.Length < 2000 ? WebVideo.FindLink(tx.Trim()) : null; } } catch { }
            p.Head("Watch", "\uE714");
            if (clip != null) p.Do(clip, Lang.T("Play"), () => InWindow("PagePlayer", () => PlaySource(clip)), "A video link is in the clipboard.", "\uE71B");
            p.Buttons(null, new[] { "Open a video…", "Movie library" }, i =>
            {
                if (i == 0) InWindow("PagePlayer", () => PlayerOpen_Click(null, null));
                else SwitchFromLibraryView("PageLibrary");
            }, "Plays a video file in 3D, or opens your film library. You can also copy a link (YouTube, Vimeo …) and come back here.");
            var recent = _cfg.PlayerRecent.Where(PlayerSourceOk).Take(6).ToList();
            if (recent.Count > 0)
            {
                p.Head("Recently played", "\uE81C");
                foreach (var f in recent)
                {
                    bool web = WebVideo.IsLink(f);
                    float share = PlayProgress.Share(f);
                    p.Do(web ? f : System.IO.Path.GetFileName(f), share > 0.01f ? (share * 100).ToString("0") + " %" : "", () => InWindow("PagePlayer", () => PlaySource(f)),
                         web ? "A video page; it plays in 3D through yt-dlp." : "Plays where you stopped.", web ? "\uE774" : "\uE714");
                }
            }
            p.Head("Player", "\uE713");
            if (CmbPlayerModel.Items.Count > 0)
                p.Choice("Depth AI", Items(CmbPlayerModel), CmbPlayerModel.SelectedIndex, i => Pick(CmbPlayerModel, i), "Turns 2D videos into 3D. Larger models look better and need more of the graphics card.");
            p.Toggle("Load subtitles automatically", On(ChkSubAuto), v => SetCheck(ChkSubAuto, v), "A subtitle file next to the video, or the video site's subtitles.")
             .Toggle("Repeat", On(ChkPlayerLoop), v => SetCheck(ChkPlayerLoop, v), "Starts the video again at its end.")
             .Note("Right click the 3D icon in the player to choose the 3D mode (side by side, top / bottom, depth AI, 2D).");
        }

        private void Advanced(SetPage p)
        {
            p.Head("Manual control", "")
             .Toggle("Start the MediaTek proxy automatically", On(ChkAutoProxy), v => SetCheck(ChkAutoProxy, v), "The proxy talks to the monitor over USB; usually started when needed.")
             .Buttons(null, new[] { "3D on", "3D off", "Query" }, i => { if (i == 0) On3D_Click(null, null); else if (i == 1) Off3D_Click(null, null); else Query3D_Click(null, null); }, "Switches the monitor directly, without a game or video.")
             .Buttons(null, new[] { "Start proxy", "Stop proxy" }, i => { if (i == 0) StartProxy_Click(null, null); else StopProxy_Click(null, null); });
            p.Head("Diagnostics", "")
             .Link("Diagnostics", "", "PageLog", "What OdySee does, line by line: useful for a bug report.");
        }

        /// <summary>Paste a key from the clipboard (the buttons on the Online services page and in the 3D view).</summary>
        private void PasteKey(string name)
        {
            string text = null;
            try { if (Clipboard.ContainsText()) text = Clipboard.GetText().Trim(); } catch { }
            if (string.IsNullOrEmpty(text) || text.Length < 16 || text.Length > 1024 || text.Any(char.IsWhiteSpace))
            {
                SetKeyState(name, (name == "Tmdb" ? "TMDB" : name == "OpenSubs" ? "OpenSubtitles" : "SteamGridDB") + ": " + Lang.T("The clipboard holds no key. Copy the key on the website first, then click Paste key."));
                return;
            }
            SetKey(name, text);
        }
    }
}
