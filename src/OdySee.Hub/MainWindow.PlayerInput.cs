using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OdySee.HubApp
{
    /// <summary>
    /// The 3D Player page's ways in: one link bar (paste and play, Enter), a card for a video link already in the clipboard,
    /// Ctrl+V anywhere on the page, file paths as well as links, and the options behind one tile.
    /// </summary>
    public partial class MainWindow
    {
        private string _clipOffered;
        private bool _playerInputReady;

        private void InitPlayerInput()
        {
            if (_playerInputReady) return;
            _playerInputReady = true;
            PagePlayer.PreviewKeyDown += (_, e) =>
            {
                // Ctrl+V on the page (not while typing in a box): paste and play
                if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not TextBox) { PlayerPaste_Click(null, null); e.Handled = true; }
            };
            Activated += (_, _) => { if (PagePlayer.Visibility == Visibility.Visible) OfferClipboardLink(); };
        }

        /// <summary>A video link (or file) from text: a page link, or an existing file path.</summary>
        private static string SourceFromText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string t = text.Trim().Trim('"');
            if (t.Length < 400 && File.Exists(t)) return t;
            return WebVideo.FindLink(t);
        }

        /// <summary>Paste: the clipboard's link, file path or dropped file plays at once.</summary>
        private void PlayerPaste_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    var f = Clipboard.GetFileDropList().Cast<string>().FirstOrDefault(File.Exists);
                    if (f != null) { TxtPlayerLink.Text = f; PlaySource(f); return; }
                }
                string text = Clipboard.ContainsText() ? Clipboard.GetText() : null;
                var src = SourceFromText(text);
                if (src == null) { TxtPlayerInfo.Text = Lang.T("The clipboard has no video link. Copy the address of a video page (YouTube, Vimeo …) and try again."); return; }
                TxtPlayerLink.Text = src;
                CardClipLink.Visibility = Visibility.Collapsed; _clipOffered = src;
                PlaySource(src);
            }
            catch (Exception ex) { TxtPlayerInfo.Text = Lang.T("Could not read the clipboard: ") + ex.Message; }
        }

        /// <summary>Adds the link in the bar (or the clipboard's) to the movie library; with yt-dlp it gets the video's title.</summary>
        private async void PlayerAddLink_Click(object sender, RoutedEventArgs e)
        {
            string src = SourceFromText(TxtPlayerLink.Text);
            if (src == null) { try { src = SourceFromText(Clipboard.ContainsText() ? Clipboard.GetText() : null); } catch { } if (src != null) TxtPlayerLink.Text = src; }
            if (src == null) { TxtPlayerInfo.Text = Lang.T("Paste a video link (or a file) first, then add it to the library."); TxtPlayerLink.Focus(); return; }
            _lib ??= MediaLibrary.Load();
            var entry = _lib.AddByHand(src);
            TxtPlayerInfo.Text = Lang.T("Added to the movie library: ") + entry.Title;
            Log("library: added by hand " + src);
            if (WebVideo.IsLink(src) && WebVideo.IsInstalled)
            {
                try
                {
                    WebVideo.CookiesBrowser = _cfg.YtCookiesBrowser;
                    var (_, title) = await WebVideo.ResolveAsync(src);
                    if (!string.IsNullOrWhiteSpace(title))
                    {
                        entry.Title = title;
                        // a broadcaster's episode (Folge, Staffel, S01E02 …) goes to Shows, its other videos to Movies
                        if (WebVideo.IsBroadcaster(src))
                        {
                            var ep = System.Text.RegularExpressions.Regex.Match(title, @"S(d{1,2})s?E(d{1,3})|Staffels*(d+)|Folges*(d+)|Episodes*(d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                            if (ep.Success)
                            {
                                entry.Kind = "tv";
                                if (ep.Groups[1].Success) { entry.Season = int.Parse(ep.Groups[1].Value); entry.Episode = int.Parse(ep.Groups[2].Value); }
                                else if (ep.Groups[3].Success) entry.Season = int.Parse(ep.Groups[3].Value);
                                if (ep.Groups[4].Success) entry.Episode = int.Parse(ep.Groups[4].Value);
                                if (ep.Groups[5].Success) entry.Episode = int.Parse(ep.Groups[5].Value);
                            }
                        }
                        _lib.Save(); TxtPlayerInfo.Text = Lang.T("Added to the ") + (WebVideo.IsBroadcaster(src) ? (entry.Kind == "tv" ? "shows" : "movies") : "videos") + ": " + title;
                    }
                }
                catch { }                                              // the host name stays as the title
            }
        }

        private void PlayerLink_TextChanged(object sender, TextChangedEventArgs e) => TxtPlayerLinkHint.Visibility = string.IsNullOrEmpty(TxtPlayerLink.Text) ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>When the page shows (or the window comes back) with a video link in the clipboard: offer it once.</summary>
        private void OfferClipboardLink()
        {
            if (Demo.On) return;                                                // demo: the clipboard stays private
            try
            {
                string text = Clipboard.ContainsText() ? Clipboard.GetText() : null;
                var link = text != null && text.Length < 2000 ? WebVideo.FindLink(text.Trim()) : null;
                if (link == null || link == _clipOffered || link == _playerFile) { CardClipLink.Visibility = Visibility.Collapsed; return; }
                TxtClipLink.Text = link;
                CardClipLink.Visibility = Visibility.Visible;
            }
            catch { CardClipLink.Visibility = Visibility.Collapsed; }
        }

        private void PlayerClipLink_Click(object sender, RoutedEventArgs e)
        {
            string link = TxtClipLink.Text;
            _clipOffered = link; CardClipLink.Visibility = Visibility.Collapsed;
            TxtPlayerLink.Text = link;
            PlaySource(link);
        }

        private void PlayerOptions_Click(object sender, RoutedEventArgs e) => PnlPlayerOptions.Visibility = BtnPlayerOptions.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }
}
