using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OdySee.HubApp
{
    /// <summary>Where a title's other pictures come from and how a choice is kept (Steam for games, TMDB for films and shows).</summary>
    public sealed class ArtSource
    {
        public string Title;
        /// <summary>The options of one kind; may throw InvalidOperationException with a message for the user (no key, not matched).</summary>
        public Func<ArtKind, Task<List<ArtOption>>> List;
        /// <summary>A local file to show for an option (downloaded once). Blocking.</summary>
        public Func<ArtOption, string> Thumb;
        /// <summary>The id of the option in use (null: the default).</summary>
        public Func<ArtKind, string> CurrentId;
        /// <summary>Uses an option (null = back to the default). Blocking. False when it could not be fetched.</summary>
        public Func<ArtKind, ArtOption, bool> Choose;
        /// <summary>Whether "Default" means something for this kind.</summary>
        public Func<ArtKind, bool> HasDefault = _ => true;
        /// <summary>Uses a picture from disk (null: not offered). Blocking.</summary>
        public Func<ArtKind, string, bool> FromFile;
        /// <summary>After a change (on the UI thread): the window's tiles and an open 3D view show the new picture.</summary>
        public Action<ArtKind> Changed;

        private readonly Dictionary<ArtKind, Task<List<ArtOption>>> _lists = new();
        /// <summary>The options, looked up once per kind (the picker and the 3D page share them).</summary>
        public Task<List<ArtOption>> Options(ArtKind k) { lock (_lists) { if (!_lists.TryGetValue(k, out var t) || t.IsFaulted) _lists[k] = t = List(k); return t; } }

        public static string KindLabel(ArtKind k) => k switch { ArtKind.Cover => "Cover", ArtKind.Hero => "Background", _ => "Logo" };
    }

    /// <summary>
    /// "Choose artwork" in the window: cover, logo and background of one title side by side as pictures; a click uses one,
    /// "Default" goes back, "From file…" takes a picture from disk (games).
    /// </summary>
    public sealed class ArtPickerWindow : Window
    {
        private readonly ArtSource _src;
        private ArtKind _kind;
        private readonly WrapPanel _grid = new WrapPanel();
        private readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        private readonly Dictionary<ArtKind, Button> _tabs = new();
        private readonly Button _default, _file;
        private int _gen;

        public ArtPickerWindow(ArtSource src, ArtKind kind)
        {
            _src = src; _kind = kind;
            Title = "Artwork: " + src.Title;
            Width = 1040; Height = 720; MinWidth = 640; MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = Res("Bg") as Brush ?? Brushes.Black;
            Foreground = Res("Text") as Brush ?? Brushes.White;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            _status.Style = Res("Hint") as Style;

            var root = new DockPanel { Margin = new Thickness(24) };
            var head = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
            head.Children.Add(new TextBlock { Text = "CHOOSE ARTWORK", Style = Res("Overline") as Style });
            head.Children.Add(new TextBlock { Text = src.Title, Style = Res("H1") as Style, TextTrimming = TextTrimming.CharacterEllipsis });
            var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            foreach (var k in new[] { ArtKind.Cover, ArtKind.Logo, ArtKind.Hero })
            {
                var b = new Button { Content = ArtSource.KindLabel(k), Style = Res("GhostButton") as Style, MinWidth = 110, MinHeight = 34, Margin = new Thickness(0, 0, 8, 0), Tag = k };
                b.Click += (s, e) => Show((ArtKind)((Button)s).Tag);
                _tabs[k] = b; tabs.Children.Add(b);
            }
            head.Children.Add(tabs);
            DockPanel.SetDock(head, Dock.Top); root.Children.Add(head);

            var foot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            _default = new Button { Content = "Default", Style = Res("GhostButton") as Style, MinWidth = 110, MinHeight = 34, Margin = new Thickness(8, 0, 0, 0), ToolTip = "Back to the picture the library picks by itself" };
            _default.Click += (s, e) => Pick(null);
            _file = new Button { Content = "From file…", Style = Res("GhostButton") as Style, MinWidth = 110, MinHeight = 34, Margin = new Thickness(8, 0, 0, 0) };
            _file.Click += (s, e) => PickFile();
            var close = new Button { Content = "Close", Style = Res("AccentButton") as Style, MinWidth = 110, MinHeight = 34, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
            close.Click += (s, e) => Close();
            foot.Children.Add(_default); foot.Children.Add(_file); foot.Children.Add(close);
            DockPanel.SetDock(foot, Dock.Bottom); root.Children.Add(foot);

            DockPanel.SetDock(_status, Dock.Top); root.Children.Add(_status);
            root.Children.Add(new ScrollViewer { Content = _grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Content = root;
            Loaded += (s, e) => Show(_kind);
        }

        private object Res(string key) => TryFindResource(key) ?? Application.Current?.TryFindResource(key);

        private async void Show(ArtKind k)
        {
            _kind = k; int gen = ++_gen;
            foreach (var (kk, b) in _tabs) b.Background = kk == k ? Res("AccentSoft") as Brush : Brushes.Transparent;
            _default.Visibility = _src.HasDefault(k) ? Visibility.Visible : Visibility.Collapsed;
            _file.Visibility = _src.FromFile != null ? Visibility.Visible : Visibility.Collapsed;
            _grid.Children.Clear();
            _status.Text = Lang.T("Looking for pictures …");
            List<ArtOption> list;
            try { list = await _src.Options(k); }
            catch (Exception ex) { if (gen == _gen) _status.Text = ex is InvalidOperationException ? ex.Message : "Could not load the pictures: " + ex.Message; return; }
            if (gen != _gen) return;
            string cur = _src.CurrentId(k);
            _status.Text = list.Count == 0 ? "No other pictures found for this title." : list.Count + " pictures · click one to use it" + (cur == null ? " (the default is in use)" : "");
            foreach (var o in list) _grid.Children.Add(Tile(o, o.Id == cur));
            // thumbnails arrive in the background, a few at a time
            var gate = new SemaphoreSlim(4);
            foreach (var (o, i) in list.Select((o, i) => (o, i)))
            {
                var tile = (Button)_grid.Children[i];
                _ = Task.Run(async () =>
                {
                    await gate.WaitAsync();
                    try { var f = _src.Thumb(o); var img = f == null ? null : Load(f, k == ArtKind.Hero ? 480 : 320); await Dispatcher.InvokeAsync(() => { if (gen == _gen) SetImage(tile, img); }); }
                    catch { }
                    finally { gate.Release(); }
                });
            }
        }

        private (double w, double h) TileSize => _kind switch { ArtKind.Cover => (140, 210), ArtKind.Hero => (300, 150), _ => (300, 120) };

        private Button Tile(ArtOption o, bool current)
        {
            var (w, h) = TileSize;
            var sp = new StackPanel();
            var frame = new Border
            {
                Width = w, Height = h, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(current ? 3 : 1),
                BorderBrush = current ? Res("Accent") as Brush : Res("CardBorder") as Brush,
                Background = _kind == ArtKind.Logo ? new SolidColorBrush(Color.FromRgb(0x22, 0x26, 0x30)) : Res("Card") as Brush,
                Child = new TextBlock { Text = "…", Foreground = Res("Muted") as Brush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            sp.Children.Add(frame);
            sp.Children.Add(new TextBlock { Text = (current ? "✓ In use · " : "") + o.Caption, FontSize = 11, Width = w, Margin = new Thickness(2, 4, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis, Foreground = current ? Res("AccentText") as Brush : Res("Sub") as Brush });
            var b = new Button { Content = sp, Style = Res("GhostButton") as Style, Padding = new Thickness(4), Margin = new Thickness(0, 0, 10, 10), Tag = o, ToolTip = o.Caption };
            b.Click += (s, e) => Pick((ArtOption)((Button)s).Tag);
            return b;
        }

        private static void SetImage(Button tile, ImageSource img)
        {
            if (((StackPanel)tile.Content).Children[0] is not Border frame) return;
            frame.Child = img == null
                ? new TextBlock { Text = "not available", FontSize = 11, Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                : new Image { Source = img, Stretch = Stretch.Uniform, Margin = new Thickness(2) };
            if (img == null) tile.IsEnabled = false;
        }

        private static ImageSource Load(string file, int width)
        {
            var bi = new BitmapImage(); bi.BeginInit(); bi.UriSource = new Uri(file); bi.DecodePixelWidth = width; bi.CacheOption = BitmapCacheOption.OnLoad; bi.EndInit(); bi.Freeze();
            return bi;
        }

        private async void Pick(ArtOption o)
        {
            var k = _kind;
            IsEnabled = false; _status.Text = o == null ? "Back to the default …" : "Using this picture …";
            bool ok = await Task.Run(() => { try { return _src.Choose(k, o); } catch { return false; } });
            IsEnabled = true;
            if (!ok) { _status.Text = Lang.T("That picture could not be downloaded; try another one."); return; }
            _src.Changed?.Invoke(k);
            Show(k);
        }

        private async void PickFile()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "A picture for the " + ArtSource.KindLabel(_kind).ToLowerInvariant(), Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.webp|All files|*.*" };
            if (dlg.ShowDialog(this) != true) return;
            var k = _kind; string f = dlg.FileName;
            bool ok = await Task.Run(() => { try { return _src.FromFile(k, f); } catch { return false; } });
            if (!ok) { _status.Text = Lang.T("That file could not be used."); return; }
            _src.Changed?.Invoke(k);
            Show(k);
        }
    }
}
