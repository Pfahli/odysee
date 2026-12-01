using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace OdySee.HubApp
{
    /// <summary>3D Player page: plays SBS / top-bottom videos directly, converts 2D videos with the depth AI.</summary>
    public partial class MainWindow
    {
#if HAS_ONNX
        private OdySee.Convert.StereoConverter _playerConv;
#endif
        private DispatcherTimer _playerTimer;
        private bool _playerInit, _playerSeeking, _playerNextFull;
        private string _playerFile, _playerName;

        private static bool PlayerSourceOk(string f) => WebVideo.IsLink(f) || File.Exists(f);
        private string _playerTitle;
        private List<string> SubLanguages => (_cfg.SubtitleLanguages ?? "en").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim().ToLowerInvariant()).DefaultIfEmpty("en").ToList();

        private void SubLoad_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = Lang.T("Subtitles|*.srt;*.vtt|All files|*.*"), Title = Lang.T("Open a subtitle file") };
            if (_playerFile != null && File.Exists(_playerFile)) dlg.InitialDirectory = Path.GetDirectoryName(_playerFile);
            if (dlg.ShowDialog(this) == true) UseSubtitles(dlg.FileName, "loaded");
        }

        private void UseSubtitles(string file, string how)
        {
#if HAS_ONNX
            try
            {
                if (_playerConv != null) { int n = _playerConv.LoadSubtitles(file); TxtSubStatus.Text = $"Subtitles {how}: {Path.GetFileName(file)} ({n} lines)"; }
                else { _pendingSubs = file; TxtSubStatus.Text = $"Subtitles {how}: {Path.GetFileName(file)} (shown with the next video)"; }
                Log("player: subtitles " + how + ": " + file);
            }
            catch (Exception ex) { TxtSubStatus.Text = Lang.T("Cannot read the subtitles: ") + ex.Message; }
#endif
        }
        private string _pendingSubs;

        // ---------------------------------------------------------------- Depth AI card (3D player only)
        private bool _playerDepthLoading;
        private static readonly int[] PlayerHeights = { 294, 392, 518 };
        private static readonly double[] PlayerBuffers = { 0, 0.5, 1, 2 };
        private void ShowPlayerDepth()
        {
#if HAS_ONNX
            _playerDepthLoading = true;
            var avail = _depthModels.Where(m => m.Available).ToList();
            CmbPlayerModel.ItemsSource = avail.Select(m => m.Name).ToList();
            CmbPlayerModel.SelectedIndex = Math.Max(0, avail.FindIndex(m => m.Id == _cfg.PlayerDepthModel));
            CmbPlayerRes.SelectedIndex = Math.Max(0, Array.IndexOf(PlayerHeights, _cfg.PlayerDepthHeight));
            CmbPlayerBuffer.SelectedIndex = Math.Max(0, Array.IndexOf(PlayerBuffers, _cfg.PlayerDepthBuffer));
            SldPlayerDepth.Value = _cfg.PlayerStrength / 0.06 * 100; SldPlayerPop.Value = (1 - _cfg.PlayerConvergence) * 100;
            ChkPlayerEdges.IsChecked = _cfg.PlayerEdgeProtect;
            CmbPlayerSmooth.SelectedIndex = Array.IndexOf(new double[] { 0, 1.5, 3, 5 }, _cfg.PlayerSmoothing) is int si && si >= 0 ? si : 2;
            _playerDepthLoading = false;
#endif
        }
        private void PlayerDepth_Changed(object sender, RoutedEventArgs e)
        {
#if HAS_ONNX
            if (_playerDepthLoading || !_playerInit) return;
            var avail = _depthModels.Where(m => m.Available).ToList();
            int mi = CmbPlayerModel.SelectedIndex;
            var model = mi >= 0 && mi < avail.Count ? avail[mi] : null;
            if (model != null) _cfg.PlayerDepthModel = model.Id;
            _cfg.PlayerDepthHeight = PlayerHeights[Math.Max(0, CmbPlayerRes.SelectedIndex)];
            _cfg.PlayerDepthBuffer = PlayerBuffers[Math.Max(0, CmbPlayerBuffer.SelectedIndex)];
            _cfg.PlayerStrength = SldPlayerDepth.Value / 100 * 0.06; _cfg.PlayerConvergence = 1 - SldPlayerPop.Value / 100; _cfg.PlayerEdgeProtect = ChkPlayerEdges.IsChecked == true;
            _cfg.PlayerSmoothing = new double[] { 0, 1.5, 3, 5 }[Math.Max(0, CmbPlayerSmooth.SelectedIndex)];
            _cfg.Save();
            if (_playerConv is { } c)   // live
            {
                c.SetDepthModel(model, _cfg.PlayerDepthHeight); c.SetDepthBuffer(_cfg.PlayerDepthBuffer);
                c.Settings.Strength = (float)_cfg.PlayerStrength; c.Settings.Convergence = (float)_cfg.PlayerConvergence; c.Settings.EdgeProtect = _cfg.PlayerEdgeProtect; c.Settings.DepthSmoothing = (float)_cfg.PlayerSmoothing;
            }
#endif
        }
        private void PlayerDepthSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => PlayerDepth_Changed(sender, null);

        // The running LeiaSR weaver keeps the lens in 3D, and Samsung's service may not answer the 3D flag: for 2D the player
        // also holds a LeiaSR "lens off" hint (released by disposing the context, then the weaver's own 3D request applies again).
        private OdySee.Sr.SrPlatform _playerLensOff;
        private void PlayerPanel3D(bool on)
        {
            try
            {
                if (!on && OdySee.Sr.SrPlatform.IsAvailable) { _playerLensOff ??= new OdySee.Sr.SrPlatform(); _playerLensOff.DisableLens(); Log("player: LeiaSR lens off (2D)"); }
                if (on) ReleasePlayerLens();
            }
            catch (Exception ex) { Log("player: lens hint: " + ex.Message); }
            _ = Set3D(on, on ? "3D player: 3D on" : "3D player: 2D");
        }
        private void ReleasePlayerLens()
        {
            var l = _playerLensOff; _playerLensOff = null;
            if (l != null) { try { l.Dispose(); Log("player: LeiaSR lens hint released (3D)"); } catch { } }
        }

        private async void SubDownload_Click(object sender, RoutedEventArgs e)
        {
            if (_playerFile == null) { TxtSubStatus.Text = Lang.T("Play a video first, then download its subtitles."); return; }
            if (string.IsNullOrWhiteSpace(_cfg.OpenSubtitlesApiKey)) { TxtSubStatus.Text = Lang.T("Enter your OpenSubtitles API key under Settings → Online services (free at opensubtitles.com)."); return; }
            BtnSubDownload.IsEnabled = false; TxtSubStatus.Text = Lang.T("Searching OpenSubtitles …");
            try
            {
                bool web = WebVideo.IsLink(_playerFile);
                var (file, info) = await OpenSubtitles.DownloadAsync(_cfg.OpenSubtitlesApiKey, web ? "" : _playerFile, web ? _playerTitle : null, SubLanguages);
                UseSubtitles(file, "downloaded");
                TxtSubStatus.Text += " · " + info;
            }
            catch (Exception ex) { TxtSubStatus.Text = Lang.T("Subtitle download: ") + ex.Message; Log("player: OpenSubtitles: " + ex.Message); }
            finally { BtnSubDownload.IsEnabled = true; }
        }

        private void SubSettings_Changed(object sender, RoutedEventArgs e)
        {
            if (!_playerInit) return;
            _cfg.SubtitleLanguages = TxtSubLangs.Text.Trim();
            _cfg.SubtitlesAuto = ChkSubAuto.IsChecked == true;
            _cfg.OpenSubtitlesApiKey = TxtOpenSubsKey.Password.Trim();
            _cfg.YtCookiesBrowser = (CmbYtCookies.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string ?? "";
            _cfg.Save();
        }

        private void PlayerRefresh()
        {
            InitPlayerInput();
            OfferClipboardLink();
            if (!_playerInit)
            {
                _playerInit = true;
                _playerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                _playerTimer.Tick += (_, __) => PlayerTick();
                _playerTimer.Start();
                SldPlayerVolume.Value = _cfg.PlayerVolume;
                ChkHandMedia.IsChecked = _cfg.HandControlMedia;
                TxtSubLangs.Text = _cfg.SubtitleLanguages ?? "en"; ChkSubAuto.IsChecked = _cfg.SubtitlesAuto; TxtOpenSubsKey.Password = _cfg.OpenSubtitlesApiKey ?? "";
                foreach (System.Windows.Controls.ComboBoxItem it in CmbYtCookies.Items) if ((it.Tag as string ?? "") == (_cfg.YtCookiesBrowser ?? "")) CmbYtCookies.SelectedItem = it;
            }
            ConvRefresh(); // model list, monitors (shared with 2D → 3D)
            ShowPlayerDepth();   // after ConvRefresh: the model list is only known now (it was empty on the first open)
            var outs = new List<string> { Lang.T("Window (full screen: button, F or double-click)") };
            outs.AddRange(_convMonitors.Select(m => Lang.T("Full screen · ") + m.Replace(@"\\.\", "")));
            int keep = Math.Max(0, CmbPlayerOutput.SelectedIndex);
            CmbPlayerOutput.ItemsSource = outs; CmbPlayerOutput.SelectedIndex = Math.Min(keep, outs.Count - 1);
#if HAS_ONNX
            int mi = CmbDepthModel.SelectedIndex;
            TxtPlayerModel.Text = Lang.T("2D videos get their depth from the AI (Depth AI below, or the AI button in the player).");
#endif
            RefreshRecent();
        }

        private void RefreshRecent()
        {
            LstPlayerRecent.Items.Clear();
            foreach (var f in _cfg.PlayerRecent.Where(PlayerSourceOk).Take(6))
            {
                var b = new Button { Style = (Style)FindResource("GhostButton"), Margin = new Thickness(0, 3, 0, 3), HorizontalContentAlignment = HorizontalAlignment.Left, ToolTip = f, Tag = f };
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                bool web = WebVideo.IsLink(f);
                sp.Children.Add(new TextBlock { FontFamily = (System.Windows.Media.FontFamily)FindResource("Icons"), Text = web ? "\uE774" : "\uE714", Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
                sp.Children.Add(new TextBlock { Text = web ? f : Path.GetFileName(f), MaxWidth = 420, TextTrimming = TextTrimming.CharacterEllipsis });
                b.Content = sp;
                b.Click += (s, e) => PlaySource((string)((Button)s).Tag);
                // trash can: removes the entry from the history (the file itself is not touched)
                var del = new Button { Style = (Style)FindResource("IconButton"), Content = "", ToolTip = Lang.T("Remove from the history"), Tag = f, Margin = new Thickness(6, 3, 0, 3), VerticalAlignment = VerticalAlignment.Center };
                del.Click += (s, e) =>
                {
                    string key = (string)((Button)s).Tag;
                    _cfg.PlayerRecent.RemoveAll(x => string.Equals(x, key, StringComparison.OrdinalIgnoreCase));
                    _cfg.Save(); RefreshRecent();
                };
                var row = new DockPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
                DockPanel.SetDock(del, Dock.Right);
                row.Children.Add(del); row.Children.Add(b);
                LstPlayerRecent.Items.Add(row);
            }
            if (LstPlayerRecent.Items.Count == 0) LstPlayerRecent.Items.Add(new TextBlock { Text = "—", Foreground = (System.Windows.Media.Brush)FindResource("Muted"), HorizontalAlignment = HorizontalAlignment.Center });
        }

        private void PlayerOpen_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = Lang.T("Videos|*.mp4;*.mkv;*.avi;*.mov;*.wmv;*.m4v;*.webm;*.ts;*.m2ts|All files|*.*"), Title = Lang.T("Open a video") };
            if (dlg.ShowDialog(this) == true) PlaySource(dlg.FileName);
        }

        // drops: video files, or video page links (from a browser's address bar or a link)
        private static string DroppedSource(IDataObject d)
        {
            if (d.GetData(DataFormats.FileDrop) is string[] f && f.Length > 0) return f[0];
            foreach (var fmt in new[] { "UniformResourceLocatorW", DataFormats.UnicodeText, DataFormats.Text })
            {
                try
                {
                    var o = d.GetData(fmt);
                    string t = o as string ?? (o is MemoryStream ms ? System.Text.Encoding.Unicode.GetString(ms.ToArray()).TrimEnd('\0') : null);
                    var link = WebVideo.FindLink(t);
                    if (link != null) return link;
                }
                catch { }
            }
            return null;
        }
        private void Player_DragOver(object sender, DragEventArgs e) { e.Effects = DroppedSource(e.Data) != null ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; }
        private void Player_Drop(object sender, DragEventArgs e) { var s = DroppedSource(e.Data); if (s != null) PlaySource(s); }

        private void PlayerLink_Click(object sender, RoutedEventArgs e)
        {
            var link = SourceFromText(TxtPlayerLink.Text);              // a video page link or a file path
            if (link == null) { TxtPlayerInfo.Text = Lang.T("Paste the address of a video page (https://…) or a video file."); TxtPlayerLink.Focus(); return; }
            PlaySource(link);
        }
        private void PlayerLink_KeyDown(object sender, System.Windows.Input.KeyEventArgs e) { if (e.Key == System.Windows.Input.Key.Enter) PlayerLink_Click(null, null); }

        /// <summary>Plays a file or a video page link.</summary>
        private async void PlaySource(string source)
        {
            if (!WebVideo.IsLink(source)) { PlayFile(source); return; }
            if (!WebVideo.IsInstalled)
            {
                var ask = MessageBox.Show(this,
                    Lang.T("YouTube and Vimeo links need yt-dlp, the open-source video link tool (Unlicense, ") + WebVideo.ProjectUrl + ").\n\n" +
                    Lang.T("OdySee will download yt-dlp.exe (about 18 MB, the latest release) from\n") + WebVideo.DownloadUrl + Lang.T("\ninto ") + WebVideo.ToolDir + Lang.T(".\n\nDownload now?"),
                    Lang.T("Play web videos"), MessageBoxButton.OKCancel, MessageBoxImage.Information);
                if (ask != MessageBoxResult.OK) return;
                TxtPlayerInfo.Text = Lang.T("Downloading yt-dlp …");
                try { await WebVideo.DownloadAsync(null); Log("player: yt-dlp downloaded to " + WebVideo.ToolDir); }
                catch (Exception ex) { TxtPlayerInfo.Text = Lang.T("yt-dlp download failed: ") + ex.Message; Log("player: yt-dlp download: " + ex.Message); return; }
            }
            WebVideo.CookiesBrowser = _cfg.YtCookiesBrowser;
            TxtPlayerTitle.Text = source; TxtPlayerBigIcon.Text = "\uE774";
            TxtPlayerInfo.Text = Lang.T("Getting the video from ") + WebVideo.HostName(source) + " …";
            try
            {
                var subsTask = _cfg.SubtitlesAuto ? WebVideo.DownloadSubtitlesAsync(source, SubLanguages) : Task.FromResult<string>(null);
                var (url, title) = await WebVideo.ResolveAsync(source);
                Log("player: " + WebVideo.HostName(source) + " → " + title);
                string subs = null;
                try { if (await Task.WhenAny(subsTask, Task.Delay(8000)) == subsTask) subs = subsTask.Result; } catch { }
                if (subs != null) Log("player: subtitles from " + WebVideo.HostName(source) + ": " + Path.GetFileName(subs));
                PlayFile(url, title, source, subs, WebVideo.StartSeconds(source));
                if (subs == null && _cfg.SubtitlesAuto) _ = subsTask.ContinueWith(t => { if (t.Status == TaskStatus.RanToCompletion && t.Result != null) Dispatcher.BeginInvoke(new Action(() => UseSubtitles(t.Result, "from " + WebVideo.HostName(source)))); });
            }
            catch (Exception ex) { TxtPlayerInfo.Text = Lang.T("Cannot play the link: ") + ex.Message; Log("player: link: " + ex.Message); }
        }

        /// <param name="file">a file or a direct stream URL</param>
        /// <param name="title">display name (web videos: the page title)</param>
        /// <param name="recent">what the recent list remembers (the page link for web videos)</param>
        private void PlayFile(string file, string title = null, string recent = null, string subs = null, double start = 0)
        {
#if HAS_ONNX
            if (_playerConv == null && !CheckOdysseyUsb("3D player")) return;   // switching videos inside the player: already checked
            PlayerStop_Click(null, null);
            double resume = start <= 0 ? PlayProgress.ResumeAt(recent ?? file) : 0;   // continue where it stopped last time
            if (resume > 0) start = resume;
            // subtitles: given (web), picked by hand before, or a file next to the video (name.srt, name.de.srt …)
            subs ??= _pendingSubs ?? (_cfg.SubtitlesAuto ? OdySee.Convert.SubtitleTrack.FindSidecar(file, SubLanguages) : null);
            _pendingSubs = null;
            if (subs == "") subs = null;   // "" = subtitles off (chosen on the film's page)
            string name = title ?? Path.GetFileName(file);
            bool auto = RbFmtAuto.IsChecked == true;
            var input = RbFmt2D.IsChecked == true ? OdySee.Convert.StereoInput.Mono2D : RbFmtSbs.IsChecked == true ? OdySee.Convert.StereoInput.SideBySide
                : RbFmtTb.IsChecked == true ? OdySee.Convert.StereoInput.TopBottom : OdySee.Convert.StereoConverter.GuessInput(name.Replace('|', ' ').Replace('/', ' ') + ".x");
            // Auto: the name decides when it says SBS / TB; otherwise the picture is analysed (stereo halves vs a 2D frame)
            bool detect = auto && input == OdySee.Convert.StereoInput.Mono2D;
            // the player's own depth AI settings (Depth AI card / AI panel in the player)
            var model = _depthModels.FirstOrDefault(m => m.Available && m.Id == _cfg.PlayerDepthModel) ?? _depthModels.FirstOrDefault(m => m.Available);
            if (input == OdySee.Convert.StereoInput.Mono2D && !detect && model == null) { TxtPlayerInfo.Text = Lang.T("No depth model available for 2D videos."); return; }
            int oi = CmbPlayerOutput.SelectedIndex;
            var opt = new OdySee.Convert.ConverterOptions
            {
                MediaFile = file, Title = name, Input = input, AutoDetect = detect, Model = model, LoopMedia = ChkPlayerLoop.IsChecked == true,
                DynamicHeight = _cfg.PlayerDepthHeight > 0 ? _cfg.PlayerDepthHeight : 392,
                Models = _depthModels.Where(m => m.Available).ToList(), DepthBuffer = _cfg.PlayerDepthBuffer,
                OutputMonitor = oi > 0 && oi - 1 < _convMonitors.Count ? _convMonitors[oi - 1] : null,
                // the window opens on the Odyssey 3D when one is connected
                WindowMonitor = _convMonitors.FirstOrDefault(IsOdyssey3D),
                StartFullScreen = _playerNextFull,
                SubtitleFile = subs,
                StartSeconds = start,
            };
            _playerNextFull = false;
            bool ownWeave = PrepareOwnWeave(opt);
            var conv = new OdySee.Convert.StereoConverter(opt);
            conv.Failed += ex => Dispatcher.BeginInvoke(new Action(() => { TxtPlayerInfo.Text = Lang.T("Cannot play: ") + ex.Message; Log("player: " + ex.Message); }));
            conv.Stopped += () => Dispatcher.BeginInvoke(new Action(() => { PlayProgress.Save(); if (_playerConv == conv) { _playerConv = null; PlayerUiStopped(); StopOdysseyWeave(); } }));
            conv.InputDetected += inp => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_playerConv != conv) return;
                TxtPlayerInfo.Text = Lang.T("Detected: ") + FormatText(inp, model) + WeaveText(ownWeave, false);
                TxtPlayerBigIcon.Text = inp == OdySee.Convert.StereoInput.Mono2D ? "\uF158" : "\uE714";
                Log($"player: format detected from the picture: {inp}");
            }));
            // the player's 3D button switches the Odyssey itself between 3D and 2D
            conv.ThreeDChanged += on => Dispatcher.BeginInvoke(new Action(() => { if (_playerConv == conv && ownWeave) PlayerPanel3D(on); }));
            conv.ModeMenuRequested += () => Dispatcher.BeginInvoke(new Action(() => ShowPlayerModeMenu(conv)));
            // a file dropped onto the player window replaces the video (and keeps full screen)
            conv.MediaDropped += f => Dispatcher.BeginInvoke(new Action(() => { _playerNextFull = conv.IsFullScreen; PlaySource(f); }));
            bool woven = ownWeave || PrepareOdysseyWeave(conv, opt.OutputMonitor); // Samsung's full-screen weaver only as a fallback
            _playerConv = conv; _playerFile = recent ?? file; _playerName = name; _playerTitle = title;
            TxtSubStatus.Text = subs != null ? "Subtitles: " + Path.GetFileName(subs) + " (CC in the player, or C)" : "No subtitles for this video yet.";
            ApplyEffectSettings(conv); ApplyPlayerView();
            conv.Settings.Strength = (float)_cfg.PlayerStrength; conv.Settings.Convergence = (float)_cfg.PlayerConvergence; conv.Settings.EdgeProtect = _cfg.PlayerEdgeProtect; conv.Settings.DepthSmoothing = (float)_cfg.PlayerSmoothing;
            // changes in the player's AI panel are kept for the next video
            conv.DepthChanged += st => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (st.ModelId != null) _cfg.PlayerDepthModel = st.ModelId;
                _cfg.PlayerDepthHeight = st.Height; _cfg.PlayerDepthBuffer = st.Buffer;
                _cfg.PlayerStrength = st.Strength; _cfg.PlayerConvergence = st.Convergence; _cfg.PlayerEdgeProtect = st.EdgeProtect; _cfg.PlayerSmoothing = st.Smoothing;
                _cfg.Save(); ShowPlayerDepth();
            }));
            conv.Start();
            if (resume > 0) { conv.ShowMessage("Continuing at " + Fmt(resume)); Log("player: continuing at " + Fmt(resume)); }
            HandMediaStart(opt.OutputMonitor ?? opt.WindowMonitor, "3D player");
            foreach (var ms in new[] { 3000, 6000, 12000 }) _ = Task.Delay(ms).ContinueWith(_ => Dispatcher.BeginInvoke(new Action(() => { if (conv.Stats.Weaver != null || conv.Stats.DepthInfo != "") Log("player: " + conv.Stats.Weaver + (string.IsNullOrEmpty(conv.Stats.DepthInfo) ? "" : " | " + conv.Stats.DepthInfo) + " | " + conv.Stats.Backend + $" depth {conv.Stats.DepthFps:0} fps"); })));
            var key = recent ?? file;
            _cfg.PlayerRecent.RemoveAll(f => string.Equals(f, key, StringComparison.OrdinalIgnoreCase));
            _cfg.PlayerRecent.Insert(0, key); if (_cfg.PlayerRecent.Count > 10) _cfg.PlayerRecent.RemoveRange(10, _cfg.PlayerRecent.Count - 10);
            NoteRecentlyPlayed("media:" + key);
            _cfg.Save(); RefreshRecent();
            TxtPlayerTitle.Text = name;
            TxtPlayerInfo.Text = (detect ? Lang.T("Finding out the 3D format from the picture …") : FormatText(input, model)) + WeaveText(ownWeave, woven);
            TxtPlayerBigIcon.Text = input == OdySee.Convert.StereoInput.Mono2D && !detect ? "\uF158" : "\uE714";
            Log($"player: {name} ({(detect ? "auto-detect" : input.ToString())})");
#endif
        }

#if HAS_ONNX
        private static string FormatText(OdySee.Convert.StereoInput input, OdySee.Convert.DepthModelInfo model) => input switch
        {
            OdySee.Convert.StereoInput.SideBySide => Lang.T("Side-by-side 3D video"),
            OdySee.Convert.StereoInput.TopBottom => Lang.T("Top / bottom 3D video"),
            _ => model != null ? Lang.T("2D video → 3D with ") + model.Name : Lang.T("2D video (no depth model)"),
        };
#endif
        private static string WeaveText(bool own, bool samsung) => own ? Lang.T(" · glasses-free 3D") : samsung ? Lang.T(" · glasses-free 3D (Samsung)") : "";

        private void ApplyPlayerView()
        {
#if HAS_ONNX
            var c = _playerConv; if (c == null) return;
            c.Settings.Output = CmbPlayerView.SelectedIndex == 1 ? OdySee.Convert.StereoOutput.Anaglyph : OdySee.Convert.StereoOutput.SideBySide;
            c.Settings.DrawCursor = false;
            if (c.Player != null) c.Player.Volume = SldPlayerVolume.Value;
#endif
        }

        private void PlayerUiStopped()
        {
            ReleasePlayerLens();
            if (!_libReturn) HandMediaStop();
            ReturnToLibrary();
            BtnPlayerPlay.Content = "\uE768"; TxtPlayerTime.Text = "0:00 / 0:00"; SldPlayerPos.Value = 0;
            TxtPlayerBigIcon.Text = "\uE768";
            if (_playerFile != null) TxtPlayerInfo.Text = Lang.T("Stopped · ") + (_playerName ?? Path.GetFileName(_playerFile));
        }

        private void PlayerTick()
        {
#if HAS_ONNX
            var p = _playerConv?.Player;
            if (p == null) return;
            double dur = p.Duration, pos = p.Position;
            if (!_playerSeeking && dur > 0) { _playerSeekGuard = true; SldPlayerPos.Maximum = dur; SldPlayerPos.Value = pos; _playerSeekGuard = false; }
            TxtPlayerTime.Text = $"{Fmt(pos)} / {Fmt(dur)}";
            PlayProgress.Note(_playerFile, pos, dur);                   // where to continue next time
            if (++_progressTicks % 40 == 0) PlayProgress.Save();       // every 10 s
            BtnPlayerPlay.Content = p.IsPaused || p.IsEnded ? "\uE768" : "\uE769";
            BtnPlayerMute.Content = p.Muted ? "\uE74F" : "\uE767";
            if (_conv == null) ConvShowStats(); // pipeline diagram follows the player when no desktop conversion runs
#endif
        }

        private bool _playerSeekGuard;
        private int _progressTicks;
        private static string Fmt(double s) { var t = TimeSpan.FromSeconds(Math.Max(0, s)); return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss"); }

        private void PlayerPlay_Click(object sender, RoutedEventArgs e)
        {
#if HAS_ONNX
            if (_playerConv?.Player is { } p) p.TogglePause();
            else if (_cfg.PlayerRecent.FirstOrDefault(PlayerSourceOk) is string last) PlaySource(last);
            else PlayerOpen_Click(null, null);
#endif
        }

        private void PlayerBack_Click(object sender, RoutedEventArgs e) { Seek(-10); }
        private void PlayerFwd_Click(object sender, RoutedEventArgs e) { Seek(10); }
        private void Seek(double d)
        {
#if HAS_ONNX
            if (_playerConv?.Player is { } p) p.Seek(p.Position + d);
#endif
        }

        private void PlayerStop_Click(object sender, RoutedEventArgs e)
        {
#if HAS_ONNX
            var c = _playerConv; _playerConv = null;
            if (c != null) { Task.Run(() => c.Stop()); PlayerUiStopped(); }
            StopOdysseyWeave();
#endif
        }

        private void PlayerMute_Click(object sender, RoutedEventArgs e)
        {
#if HAS_ONNX
            if (_playerConv?.Player is { } p) p.Muted = !p.Muted;
#endif
        }

        private void PlayerVolume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_playerInit) return;
            _cfg.PlayerVolume = SldPlayerVolume.Value; _cfg.Save();
#if HAS_ONNX
            if (_playerConv?.Player is { } p) p.Volume = SldPlayerVolume.Value;
#endif
        }

        private void PlayerPos_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_playerSeekGuard) return;
            _playerSeeking = SldPlayerPos.IsMouseCaptureWithin || System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed;
            if (!_playerSeeking) PlayerSeek_Commit(null, null);
        }

        private void PlayerSeek_Commit(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
#if HAS_ONNX
            if (_playerConv?.Player is { } p) p.Seek(SldPlayerPos.Value);
#endif
            _playerSeeking = false;
        }
    }
}
