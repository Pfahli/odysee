using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OdySee.HubApp
{
    /// <summary>"Recently played" on the start page (movies and games together) and the start page in 3D.</summary>
    public partial class MainWindow
    {
        private string _homeRecentSig;

        /// <summary>Remembers a play: "media:&lt;file or link&gt;" or "game:&lt;key&gt;", newest first, 20 at most.</summary>
        private void NoteRecentlyPlayed(string id)
        {
            _cfg.RecentlyPlayed.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
            _cfg.RecentlyPlayed.Insert(0, id);
            if (_cfg.RecentlyPlayed.Count > 20) _cfg.RecentlyPlayed.RemoveRange(20, _cfg.RecentlyPlayed.Count - 20);
            _cfg.Save();
        }

        /// <summary>The recent plays that still exist: (movie entry or link/file, game row).</summary>
        private List<(string media, MediaLibrary.Entry entry, GameRow game)> RecentItems()
        {
            _lib ??= MediaLibrary.Load();
            var list = new List<(string, MediaLibrary.Entry, GameRow)>();
            foreach (var id in _cfg.RecentlyPlayed)
            {
                if (id.StartsWith("game:"))
                {
                    var g = _rows.FirstOrDefault(r => r.Game.Key == id[5..]);
                    if (g != null && !IsHidden(g)) list.Add((null, null, g));   // hidden games stay out of "Recently played" too
                }
                else if (id.StartsWith("media:"))
                {
                    string m = id[6..];
                    if (!WebVideo.IsLink(m) && !File.Exists(m) && !Demo.IsDemoFile(m)) continue;
                    var en = _lib.Entries.FirstOrDefault(e => string.Equals(e.File, m, StringComparison.OrdinalIgnoreCase));
                    if (en?.Hidden == true) continue;
                    list.Add((m, en, null));
                }
                if (list.Count >= 14) break;
            }
            return list;
        }

        private void RefreshHomeRecent()
        {
            var items = RecentItems();
            string sig = string.Join("|", items.Select(i => i.media != null ? i.media + i.entry?.PosterPath : i.game.Game.Key + (i.game.Cover != null) + i.game.ArtVersion));
            if (sig == _homeRecentSig) return;
            _homeRecentSig = sig;
            PnlHomeRecent.Children.Clear();
            foreach (var (media, entry, game) in items)
            {
                if (game != null) PnlHomeRecent.Children.Add(GameCard(game));
                else if (entry != null) PnlHomeRecent.Children.Add(PosterButton(entry, 132));
                else PnlHomeRecent.Children.Add(MediaCard(media));
            }
            PnlHomeRecentSection.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            PnlHomeOpen3D.Visibility = Visibility.Collapsed;   // "Open in 3D" is in the title bar now (full-screen icon next to minimize)
        }

        /// <summary>A file or web link that is not in the movie library.</summary>
        private FrameworkElement MediaCard(string media)
        {
            bool web = WebVideo.IsLink(media);
            string title = web ? WebVideo.HostName(media) : Path.GetFileNameWithoutExtension(media);
            var b = new Button { Style = (Style)FindResource("GhostButton"), Margin = new Thickness(0, 0, 12, 6), Padding = new Thickness(0), Width = 132, ToolTip = media, Tag = media };
            var sp = new StackPanel();
            sp.Children.Add(new Border
            {
                Width = 132, Height = 198, CornerRadius = new CornerRadius(13), Background = (Brush)FindResource("CardBorder"),
                Child = new TextBlock { FontFamily = (FontFamily)FindResource("Icons"), Text = web ? "" : "", FontSize = 40, Foreground = (Brush)FindResource("Muted"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });
            sp.Children.Add(new TextBlock { Text = title, FontSize = 12, Margin = new Thickness(2, 6, 2, 2), TextTrimming = TextTrimming.CharacterEllipsis });
            b.Content = sp;
            b.Click += (s, a) => { NavigateTo("PagePlayer"); PlaySource((string)((Button)s).Tag); };
            return b;
        }

        // ---------------------------------------------------------------- the start page in 3D
        private async void HomeOpen3D_Click(object sender, RoutedEventArgs e)
        {
            if (_gamesView != null || _libView != null) return;
            if (!CheckOdysseyUsb("3D start page")) return;
            _lib ??= MediaLibrary.Load();
            var v = new View3D();
            v.Build = () => HomeRows3D(v);
            var opt = await Task.Run(() =>
            {
                var o = new OdySee.Convert.LibraryOptions { Title = "OdySee", Section = "PageDashboard", Hint = "Enter / A: play   ·   Esc / B: back   ·   S / X: layout" };
                o.Rows = v.Build();
                return o;
            });
            if (opt.Rows.Count == 0) { Log("3D start page: nothing to show yet (add movies or games)"); return; }
            OpenLibraryView(opt, "start page", v);
        }
    }
}
