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
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Add a folder with films or series" };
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

        private async void LibScan_Click(object sender, RoutedEventArgs e)
        {
            if (_libBusy) { _libCts?.Cancel(); return; }
            _lib ??= MediaLibrary.Load();
            _libBusy = true; BtnLibScan.Content = "Stop"; _libCts = new CancellationTokenSource();
            try
            {
                var folders = _cfg.LibraryFolders.ToList();
                int n = await Task.Run(() => _lib.Scan(folders));
                TxtLibStatus.Text = n + " videos found";
                ShowLibraryGrid();
                if (!string.IsNullOrWhiteSpace(_cfg.TmdbApiKey))
                {
                    var prog = new Progress<string>(s => TxtLibStatus.Text = s);
                    await Task.Run(() => _lib.MatchAsync(_cfg.TmdbApiKey, prog, _libCts.Token));
                    TxtLibStatus.Text = $"{_lib.Entries.Count} videos · {_lib.Entries.Count(x => x.TmdbId != 0)} matched on TMDB";
                }
                else { _lib.Save(); TxtLibStatus.Text = n + " videos · add a TMDB API key under Tools → Online services for posters and summaries"; }
                Log("library: " + TxtLibStatus.Text);
            }
            catch (OperationCanceledException) { TxtLibStatus.Text = "Stopped"; _lib.Save(); }
            catch (Exception ex) { TxtLibStatus.Text = "Library: " + ex.Message; Log("library: " + ex.Message); _lib.Save(); }
            finally { _libBusy = false; BtnLibScan.Content = "Scan and match"; ShowLibraryGrid(); }
        }

        /// <summary>Poster preview in the hub (the full-screen 3D view shows the same rows).</summary>
        private void ShowLibraryGrid()
        {
            PnlLibGrid.Children.Clear();
            if (_lib == null) return;
            foreach (var e in _lib.Entries.OrderByDescending(x => x.Added).Take(80))
            {
                var b = new Button { Style = (Style)FindResource("GhostButton"), Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(0), Width = 120, ToolTip = e.Title + (e.Year > 0 ? " (" + e.Year + ")" : "") + "\n" + e.File, Tag = e.File };
                var sp = new StackPanel();
                var img = MediaLibrary.ImageFile("w342", e.PosterPath);
                if (img != null && File.Exists(img))
                {
                    var bi = new BitmapImage(); bi.BeginInit(); bi.UriSource = new Uri(img); bi.DecodePixelWidth = 160; bi.CacheOption = BitmapCacheOption.OnLoad; bi.EndInit(); bi.Freeze();
                    sp.Children.Add(new Image { Source = bi, Width = 120, Height = 180, Stretch = Stretch.UniformToFill });
                }
                else sp.Children.Add(new Border { Width = 120, Height = 180, Background = (Brush)FindResource("CardBorder"), Child = new TextBlock { Text = e.Title, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8), VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center } });
                sp.Children.Add(new TextBlock { Text = Label(e), FontSize = 11, Margin = new Thickness(2, 4, 2, 2), TextTrimming = TextTrimming.CharacterEllipsis });
                b.Content = sp;
                b.Click += (s, a) => PlayFromLibrary((string)((Button)s).Tag, false);
                PnlLibGrid.Children.Add(b);
            }
            TxtLibEmpty.Visibility = _lib.Entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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

        private OdySee.Convert.LibraryItem ToItem(MediaLibrary.Entry e)
        {
            var poster = DecodeBgra(MediaLibrary.ImageFile("w342", e.PosterPath), 342);
            var meta = new List<string>();
            if (e.Year > 0) meta.Add(e.Year.ToString());
            if (e.Kind == "tv") meta.Add($"Season {e.Season} · Episode {e.Episode}");
            if (e.Rating > 0) meta.Add("★ " + e.Rating.ToString("0.0"));
            if (!string.IsNullOrEmpty(e.Genres)) meta.Add(e.Genres);
            if (e.Format != null) meta.Add(e.Format == "SBS" ? "3D side by side" : "3D top / bottom");
            string back = MediaLibrary.ImageFile("w1280", e.BackdropPath);
            return new OdySee.Convert.LibraryItem
            {
                Title = e.Kind == "tv" ? $"{e.Title}  S{e.Season:00}E{e.Episode:00}" : e.Title,
                Meta = string.Join("   ·   ", meta), Overview = e.Overview, File = e.File,
                Poster = poster?.bgra, PosterW = poster?.w ?? 0, PosterH = poster?.h ?? 0,
                LoadBackdrop = back == null ? null : () => DecodeBgra(back, 1280),
            };
        }

        private async void LibOpen3D_Click(object sender, RoutedEventArgs e)
        {
            if (_libView != null) return;
            if (!CheckOdysseyUsb("3D library")) return;
            _lib ??= MediaLibrary.Load();
            if (_lib.Entries.Count == 0) { TxtLibStatus.Text = "Add a folder with videos first."; return; }
            TxtLibStatus.Text = "Opening the library …";
            var entries = _lib.Entries.ToList();
            var opt = await Task.Run(() =>
            {
                var items = entries.ToDictionary(x => x, ToItem);
                var o = new OdySee.Convert.LibraryOptions();
                void Row(string name, IEnumerable<MediaLibrary.Entry> list) { var r = new OdySee.Convert.LibraryRow { Name = name }; r.Items.AddRange(list.Select(x => items[x])); if (r.Items.Count > 0) o.Rows.Add(r); }
                Row("Recently added", entries.OrderByDescending(x => x.Added).Take(20));
                Row("3D videos", entries.Where(x => x.Format != null).OrderBy(x => x.Title));
                Row("Movies", entries.Where(x => x.Kind == "movie").OrderBy(x => x.Title));
                Row("Series", entries.Where(x => x.Kind == "tv").OrderBy(x => x.Title).ThenBy(x => x.Season).ThenBy(x => x.Episode));
                return o;
            });
            opt.Monitor = _convMonitors.FirstOrDefault(IsOdyssey3D);
            opt.SrWeave = OdySee.Convert.Native.SrWeaver.IsInstalled && OdysseyConnected();
            opt.FocusRow = _cfg.LibraryFocusRow; opt.FocusIndex = _cfg.LibraryFocusIndex;
            if (opt.SrWeave) { _weaveSet3D = true; _ = Set3D(true, "library (LeiaSR weaver)"); }
            var view = new OdySee.Convert.LibraryView(opt);
            view.PlayRequested += it => Dispatcher.BeginInvoke(new Action(() => PlayFromLibrary(it.File, true)));
            view.Failed += ex => Dispatcher.BeginInvoke(new Action(() => { TxtLibStatus.Text = "Library: " + ex.Message; Log("library: " + ex.Message); }));
            view.Closed += () => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_libView != view) return;
                _cfg.LibraryFocusRow = view.FocusRow; _cfg.LibraryFocusIndex = view.FocusIndex; _cfg.Save();
                _libView = null;
                if (!_libReturn) { StopOdysseyWeave(); HandMediaStop(); TxtLibStatus.Text = "Library closed"; }
            }));
            _libView = view;
            view.Start();
            HandMediaStart(opt.Monitor, "library");
            TxtLibStatus.Text = "Library open on " + (opt.Monitor ?? "the main screen") + (opt.SrWeave ? " (3D)" : "");
            Log("library: open, " + opt.Rows.Sum(r => r.Items.Count) + " tiles in " + opt.Rows.Count + " rows");
        }

        /// <summary>Plays a library file; from the 3D view it plays full screen and returns to the view afterwards.</summary>
        private void PlayFromLibrary(string file, bool fromView)
        {
            if (fromView && _libView != null)
            {
                var v = _libView;
                _libReturn = true;
                _cfg.LibraryFocusRow = v.FocusRow; _cfg.LibraryFocusIndex = v.FocusIndex;
                v.Stop(); _libView = null;
                _playerNextFull = true;
            }
            foreach (var rb in FindVisualChildren<RadioButton>(this)) if ((rb.Tag as string) == "PagePlayer") rb.IsChecked = true;
            PlaySource(file);
        }

        /// <summary>Called when playback ends: back to the 3D library if the film was started there.</summary>
        private void ReturnToLibrary()
        {
            if (!_libReturn) return;
            _libReturn = false;
            Dispatcher.BeginInvoke(new Action(() => LibOpen3D_Click(null, null)), System.Windows.Threading.DispatcherPriority.Background);
        }
    }
}
