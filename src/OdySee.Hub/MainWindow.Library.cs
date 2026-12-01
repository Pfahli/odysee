using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OdySee.HubApp
{
    /// <summary>Media library page: folders, TMDB matching, poster preview, and the full-screen 3D library view.</summary>
    public partial class MainWindow
    {
        private MediaLibrary _lib;
        private bool _libInit, _libBusy, _libReturn;
        private OdySee.Convert.LibraryView _libView;
        private CancellationTokenSource _libCts;

        private void LibraryRefresh()
        {
            if (!_libInit)
            {
                _libInit = true;
                _lib = MediaLibrary.Load();
                TxtTmdbKey.Password = _cfg.TmdbApiKey ?? "";
            }
            LstLibFolders.ItemsSource = null; LstLibFolders.ItemsSource = _cfg.LibraryFolders;
            ShowLibraryGrid();
        }

        private void LibAddFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = Lang.T("Add a folder with films or series") };
            if (dlg.ShowDialog(this) != true) return;
            if (!_cfg.LibraryFolders.Contains(dlg.FolderName, StringComparer.OrdinalIgnoreCase)) { _cfg.LibraryFolders.Add(dlg.FolderName); _cfg.Save(); }
            LibraryRefresh();
            LibScan_Click(null, null);
        }

        private void LibRemoveFolder_Click(object sender, RoutedEventArgs e)
        {
            if (LstLibFolders.SelectedItem is string f) { _cfg.LibraryFolders.Remove(f); _cfg.Save(); LibraryRefresh(); }
        }

        private void TmdbKey_Changed(object sender, RoutedEventArgs e) { _cfg.TmdbApiKey = TxtTmdbKey.Password.Trim(); _cfg.Save(); }

        private void SgdbKey_Changed(object sender, RoutedEventArgs e)
        {
            string k = TxtSgdbKey.Password.Trim();
            if (k == (_cfg.SteamGridDbApiKey ?? "")) return;
            _cfg.SteamGridDbApiKey = k; _cfg.Save(); SteamGridDb.ApiKey = k;
            if (k.Length > 0) Dispatcher.BeginInvoke(new Action(ReloadGameArt));   // games without pictures may get some now
        }

        // ---------------------------------------------------------------- UI language (Tools page; applies after a restart)
        private bool _langInit;
        private void SelectLanguage()
        {
            _langInit = true;
            foreach (var item in CmbLanguage.Items.OfType<ComboBoxItem>())
                if ((string)item.Tag == (_cfg.Language ?? "auto")) CmbLanguage.SelectedItem = item;
            _langInit = false;
        }
        private void Language_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_langInit || CmbLanguage.SelectedItem is not ComboBoxItem item) return;
            _cfg.Language = (string)item.Tag; _cfg.Save();
        }

        private async void LibScan_Click(object sender, RoutedEventArgs e)
        {
            if (_libBusy) { _libCts?.Cancel(); return; }
            await LibraryScanAsync();
        }

        /// <summary>Scans the movie folders and matches the titles on TMDB (with a key); awaitable (onboarding).</summary>
        private async Task LibraryScanAsync(IProgress<MediaLibrary.ScanProgress> detail = null)
        {
            if (_libBusy) return;
            _lib ??= MediaLibrary.Load();
            _libBusy = true; BtnLibScan.Content = Lang.T("Stop"); _libCts = new CancellationTokenSource();
            try
            {
                var folders = _cfg.LibraryFolders.ToList();
                int n = await Task.Run(() => _lib.Scan(folders));
                TxtLibStatus.Text = n + Lang.T(" videos found");
                ShowLibraryGrid();
                if (!string.IsNullOrWhiteSpace(_cfg.TmdbApiKey))
                {
                    var prog = new Progress<string>(s => TxtLibStatus.Text = s);
                    await Task.Run(() => _lib.MatchAsync(_cfg.TmdbApiKey, prog, _libCts.Token, detail));
                    TxtLibStatus.Text = $"{_lib.Entries.Count} videos · {_lib.Entries.Count(x => x.TmdbId != 0)} matched on TMDB";
                }
                else { _lib.Save(); TxtLibStatus.Text = n + Lang.T(" videos · add a TMDB API key under Settings → Online services for posters and summaries"); }
                Log("library: " + TxtLibStatus.Text);
            }
            catch (OperationCanceledException) { TxtLibStatus.Text = Lang.T("Stopped"); _lib.Save(); }
            catch (Exception ex) { TxtLibStatus.Text = Lang.T("Library: ") + ex.Message; Log("library: " + ex.Message); _lib.Save(); }
            finally { _libBusy = false; BtnLibScan.Content = Lang.T("Scan and match"); ShowLibraryGrid(); }
        }

        /// <summary>Poster preview in the hub (the full-screen 3D view shows the same rows).</summary>
        private void ShowLibraryGrid()
        {
            PnlLibGrid.Children.Clear();
            if (_lib == null) return;
            UpdateLibHiddenBox();
            foreach (var e in _lib.Entries.Where(x => !x.Hidden || _chkLibHidden?.IsChecked == true).OrderByDescending(x => x.Added).Take(80)) PnlLibGrid.Children.Add(PosterButton(e, 120));
            TxtLibEmpty.Visibility = _lib.Entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>A poster that plays the video (library page and the start page's movie row).</summary>
        /// <summary>A cover with rounded corners that sit inside the tile's rounded frame (14 px, 1 px border).</summary>
        internal static FrameworkElement RoundedCover(ImageSource src, double width, double height) =>
            new Border { Width = width, Height = height, CornerRadius = new CornerRadius(13), Background = new ImageBrush(src) { Stretch = Stretch.UniformToFill } };

        private Button PosterButton(MediaLibrary.Entry e, double width)
        {
            double height = width * 1.5;
            var b = new Button { Style = (Style)FindResource("GhostButton"), Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(0), Width = width, ToolTip = e.Title + (e.Year > 0 ? " (" + e.Year + ")" : "") + "\n" + e.File, Tag = e.File };
            var sp = new StackPanel();
            var img = MediaLibrary.ImageFile("w342", e.PosterPath);
            if (img != null && File.Exists(img))
            {
                var bi = new BitmapImage(); bi.BeginInit(); bi.UriSource = new Uri(img); bi.DecodePixelWidth = (int)(width * 1.4); bi.CacheOption = BitmapCacheOption.OnLoad; bi.EndInit(); bi.Freeze();
                sp.Children.Add(RoundedCover(bi, width, height));
            }
            else sp.Children.Add(new Border { Width = width, Height = height, CornerRadius = new CornerRadius(13), Background = (Brush)FindResource("CardBorder"), Child = new TextBlock { Text = e.Title, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8), VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center } });
            sp.Children.Add(new TextBlock { Text = Label(e), FontSize = 11, Margin = new Thickness(2, 4, 2, 2), TextTrimming = TextTrimming.CharacterEllipsis });
            b.Content = sp;
            b.Click += (s, a) => PlayFromLibrary((string)((Button)s).Tag, false);
            b.ContextMenu = EntryMenu(e);
            if (e.Hidden) b.Opacity = 0.45;
            return b;
        }

        private static string Label(MediaLibrary.Entry e) => e.Kind == "tv" ? $"{e.Title} S{e.Season:00}E{e.Episode:00}" : e.Title + (e.Year > 0 ? $" ({e.Year})" : "");

        // ---------------------------------------------------------------- full-screen 3D view
        private static (byte[] bgra, int w, int h)? DecodeBgra(string file, int width)
        {
            if (file == null || !File.Exists(file)) return null;
            try
            {
                var bi = new BitmapImage(); bi.BeginInit(); bi.UriSource = new Uri(file); bi.DecodePixelWidth = width; bi.CacheOption = BitmapCacheOption.OnLoad; bi.EndInit(); bi.Freeze();
                var src = new FormatConvertedBitmap(bi, PixelFormats.Bgra32, null, 0);
                int w = src.PixelWidth, h = src.PixelHeight; var px = new byte[w * h * 4];
                src.CopyPixels(px, w * 4, 0);
                return (px, w, h);
            }
            catch { return null; }
        }

        private volatile bool _libProbed;
        /// <summary>2: the 3D layout is read from a picture 20 % into the film (1: the shell thumbnail, often from the first seconds).</summary>
        private const int ProbeVersion = 2;

        /// <summary>Size, length and 3D layout of a file, once (kept in the library); the 3D layout from the name wins over the picture.</summary>
        private void ProbeEntry(MediaLibrary.Entry e)
        {
            if (e.Probed != default && e.ProbeVersion >= ProbeVersion || e.File == null || !File.Exists(e.File)) return;
            if (e.FormatSource == "picture") { e.Format = null; e.FormatSource = null; }   // looked at again with the new picture (a name still wins)
            var p = MediaProbe.Probe(e.File);
            e.Width = p.Width; e.Height = p.Height; e.Seconds = p.Seconds;
            if (e.Format == null && !string.IsNullOrEmpty(p.Format3D)) { e.Format = p.Format3D; e.FormatSource = "picture"; }
            else if (e.Format != null && e.FormatSource == null) e.FormatSource = "name";
            e.Probed = DateTime.Now; e.ProbeVersion = ProbeVersion;
            _libProbed = true;
        }

        /// <summary>The tags of a film (the chips in the showcase layout, the line under the title elsewhere).</summary>
        private static List<string> Tags(MediaLibrary.Entry e)
        {
            var t = new List<string>();
            if (WebVideo.IsLink(e.File)) t.Add(Lang.T("Web video") + " · " + WebVideo.HostName(e.File));
            bool fullSbs = e.Format == "SBS" && e.Height > 0 && e.Width / (double)e.Height > 3, fullTb = e.Format == "TB" && e.Width > 0 && e.Height / (double)e.Width > 0.9;
            if (e.Format != null) t.Add(e.Format == "SBS" ? (fullSbs ? "3D Full SBS" : "3D Half SBS") : (fullTb ? "3D Full TB" : "3D Half TB"));
            int eyeW = fullSbs ? e.Width / 2 : e.Width, eyeH = fullTb ? e.Height / 2 : e.Height, m = Math.Max(eyeW, eyeH);
            if (m > 0) t.Add(m >= 3800 ? "4K UHD" : m >= 2500 ? "1440p" : m >= 1900 ? "1080p" : m >= 1260 ? "720p" : "SD");
            if (e.Seconds >= 60) { var d = TimeSpan.FromSeconds(e.Seconds); t.Add(d.TotalHours >= 1 ? $"{(int)d.TotalHours} h {d.Minutes} min" : $"{(int)d.TotalMinutes} min"); }
            else if (e.Seconds > 0) t.Add($"{(int)e.Seconds} s");
            if (e.Year > 0) t.Add(e.Year.ToString());
            if (e.Kind == "tv") t.Add($"S{e.Season:00} E{e.Episode:00}");
            if (e.Rating > 0) t.Add("TMDB " + e.Rating.ToString("0.0"));   // no star: the label font has none, and GDI's substitute breaks letter spacing
            if (!string.IsNullOrEmpty(e.Genres)) t.Add(e.Genres.Split(',')[0].Trim());
            return t;
        }

        private OdySee.Convert.LibraryItem ToItem(MediaLibrary.Entry e)
        {
            ProbeEntry(e);
            var poster = EntryPoster(e);
            var meta = Tags(e);
            string key = _cfg.TmdbApiKey;
            return new OdySee.Convert.LibraryItem
            {
                Title = e.Kind == "tv" ? $"{e.Title}  S{e.Season:00}E{e.Episode:00}" : e.Title,
                Meta = string.Join("   ·   ", meta), Overview = e.Overview, File = e.File, Tag = e,
                Poster = poster?.bgra, PosterW = poster?.w ?? 0, PosterH = poster?.h ?? 0,
                // the pictures as chosen when they are loaded (Choose artwork changes them while the view runs)
                LoadBackdrop = () => (e.BackdropPath != null ? DecodeFull(MediaLibrary.Download("original", e.BackdropPath) ?? MediaLibrary.Download("w1280", e.BackdropPath)) : null) ?? VideoFrame.Grab(e.File, 1280, e.Format),   // TMDB in its full size   // no TMDB art: a frame of the video
                Progress = PlayProgress.Share(e.File), Details = true,   // a click opens its page (description, info, episodes)
                Clip = WebVideo.IsLink(e.File) || Demo.IsDemoFile(e.File) ? null : e.File, ClipFormat = e.Format, ClipBars = Demo.IsDemoFile(e.File) ? default : VideoFrame.Bars(e.File, e.Format),   // plays silently behind the title once the focus rests on it
                LoadLogo = () => { var logo = MediaLibrary.LogoFile(key, e.Kind, e.TmdbId, e.LogoPath); return logo == null ? null : DecodeBgra(logo, 800); },
            };
        }

        /// <summary>The film's poster for a tile (the chosen TMDB poster, else a frame of the video). Blocking.</summary>
        private static (byte[] bgra, int w, int h)? EntryPoster(MediaLibrary.Entry e) =>
            (e.PosterPath != null ? DecodeBgra(MediaLibrary.Download("w342", e.PosterPath), 342) : null) ?? VideoFrame.Poster(e.File, e.Format);

        private async void LibOpen3D_Click(object sender, RoutedEventArgs e)
        {
            if (_libView != null) return;
            if (!CheckOdysseyUsb("3D library")) return;
            _lib ??= MediaLibrary.Load();
            if (_lib.Entries.Count == 0) { TxtLibStatus.Text = Lang.T("Add a folder with videos first."); return; }
            TxtLibStatus.Text = Lang.T("Opening the library …");
            var v = new View3D();
            v.Build = () => MovieRows3D(v);
            var opt = await Task.Run(() =>
            {
                var o = new OdySee.Convert.LibraryOptions { Title = "Movies", Section = "PageLibrary", Hint = "Enter / A: play   ·   Esc / B: back   ·   S / X: layout" };
                o.Rows = v.Build();
                return o;
            });
            if (opt.Rows.Count == 0) { TxtLibStatus.Text = Lang.T("Every title is hidden (Show hidden lists them)."); return; }
            _v3 = v; v.Opt = opt;
            opt.Monitor = OdysseyMonitor();   // the 2D -> 3D page fills its monitor list only when it is opened
            opt.SrWeave = OdySee.Convert.Native.SrWeaver.IsInstalled && OdysseyConnected();
            opt.FocusRow = _cfg.LibraryFocusRow; opt.FocusIndex = _cfg.LibraryFocusIndex;
            opt.World = CurrentWorld; opt.Style = CurrentLibraryStyle; opt.HeadTracking = _cfg.LibraryHeadTracking; ApplyLibDepth(opt);
            if (opt.World == OdySee.Convert.LibraryWorld.Moon) await EnsureWorldTexturesAsync();
            PrepareLibrary(opt, "library");
            var view = new OdySee.Convert.LibraryView(opt);
            v.View = view;
            WireLibrary3D(view, opt);
            view.PlayRequested += it => Dispatcher.BeginInvoke(new Action(() => { if (it.Tag is GameRow row) PlayGameFromView(view, row); else PlayFromLibrary(it.File, true); }));   // the view may show games after a tab switch
            view.WorldChanged += OnViewWorldChanged;
            view.StyleChanged += OnViewStyleChanged;
            view.Failed += ex => Dispatcher.BeginInvoke(new Action(() => { TxtLibStatus.Text = Lang.T("Library: ") + ex.Message; Log("library: " + ex.Message); }));
            view.Closed += () => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_v3?.View == view) _v3 = null;
                if (_libView != view) return;
                _cfg.LibraryFocusRow = view.FocusRow; _cfg.LibraryFocusIndex = view.FocusIndex; _cfg.Save();
                _libView = null;
                if (!_libReturn) { StopOdysseyWeave(); HandMediaStop(); TxtLibStatus.Text = Lang.T("Library closed"); ResumeEmbedded(); }
            }));
            _libView = view;
            view.Start();
            HandMediaStart(opt.Monitor, "library");
            TxtLibStatus.Text = Lang.T("Library open on ") + (opt.Monitor ?? Lang.T("the main screen")) + (opt.SrWeave ? " (3D)" : "");
            Log("library: open, " + opt.Rows.Sum(r => r.Items.Count) + " tiles in " + opt.Rows.Count + " rows");
        }

        /// <summary>Plays a library file; from the 3D view it plays full screen and returns to the view afterwards.</summary>
        private void PlayFromLibrary(string file, bool fromView)
        {
            if (Demo.On) { Log("demo mode: nothing is played"); return; }
            if (fromView && _libView != null)
            {
                var v = _libView;
                _libReturn = true;
                _cfg.LibraryFocusRow = v.FocusRow; _cfg.LibraryFocusIndex = v.FocusIndex;
                v.Stop(); _libView = null;
                _playerNextFull = true;
            }
            foreach (var rb in NavButtons()) if ((rb.Tag as string) == "PagePlayer") rb.IsChecked = true;
            PlaySource(file);
        }

        /// <summary>Called when playback ends: back to the 3D library if the film was started there.</summary>
        private void ReturnToLibrary()
        {
            if (_embedReturnPage is string page)
            {
                // started from the window view (home, Movies, Games): back to that page, unless another film has started meanwhile
                _embedReturnPage = null;
                Dispatcher.BeginInvoke(new Action(() => { if (_playerConv == null && _libView == null && CurrentNavPage() == "PagePlayer") NavigateTo(page); /* not after going to another page meanwhile */ }), System.Windows.Threading.DispatcherPriority.Background);
            }
            if (!_libReturn) return;
            _libReturn = false;
            Dispatcher.BeginInvoke(new Action(() => LibOpen3D_Click(null, null)), System.Windows.Threading.DispatcherPriority.Background);
        }
    }
}
