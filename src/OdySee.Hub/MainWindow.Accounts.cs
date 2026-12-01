using System.Windows;
using System.Windows.Controls;

namespace OdySee.HubApp
{
    /// <summary>
    /// Settings → Online services (the user's own API keys) and Settings → Game library. A key can be typed in the window or
    /// pasted from the clipboard with a button, which also works in the full-screen 3D view (it has no text input).
    /// </summary>
    public partial class MainWindow
    {
        private bool _accountsInit;

        /// <summary>Fills the key fields and the video-site choice from the settings (once, at start).</summary>
        private void InitAccounts()
        {
            TxtTmdbKey.Password = _cfg.TmdbApiKey ?? "";
            TxtOpenSubsKey.Password = _cfg.OpenSubtitlesApiKey ?? "";
            TxtSgdbKey.Password = _cfg.SteamGridDbApiKey ?? "";
            SteamGridDb.ApiKey = _cfg.SteamGridDbApiKey;
            foreach (ComboBoxItem it in CmbYtCookies.Items) if ((it.Tag as string ?? "") == (_cfg.YtCookiesBrowser ?? "")) CmbYtCookies.SelectedItem = it;
            // typed keys: the status line follows (the fields' own handlers save them)
            foreach (var box in new[] { TxtTmdbKey, TxtOpenSubsKey, TxtSgdbKey }) box.LostFocus += (_, _) => UpdateKeyStates();
            TxtOpenSubsKey.LostFocus += (_, _) => { if (TxtOpenSubsKey.Password.Trim() != (_cfg.OpenSubtitlesApiKey ?? "")) SetKey("OpenSubs", TxtOpenSubsKey.Password); };
            CmbYtCookies.SelectionChanged += (_, _) => { if (_accountsInit) { _cfg.YtCookiesBrowser = (CmbYtCookies.SelectedItem as ComboBoxItem)?.Tag as string ?? ""; _cfg.Save(); } };
            _accountsInit = true;
            UpdateKeyStates();
        }

        /// <summary>Saves one key ("Tmdb", "OpenSubs", "Sgdb"); empty removes it.</summary>
        private void SetKey(string name, string value)
        {
            value = (value ?? "").Trim();
            switch (name)
            {
                case "Tmdb": _cfg.TmdbApiKey = value; TxtTmdbKey.Password = value; break;
                case "OpenSubs": _cfg.OpenSubtitlesApiKey = value; TxtOpenSubsKey.Password = value; break;
                case "Sgdb":
                    bool changed = value != (_cfg.SteamGridDbApiKey ?? "");
                    _cfg.SteamGridDbApiKey = value; TxtSgdbKey.Password = value; SteamGridDb.ApiKey = value;
                    if (changed && value.Length > 0) Dispatcher.BeginInvoke(new Action(ReloadGameArt));
                    break;
                default: return;
            }
            _cfg.Save();
            Log("online services: " + name + (value.Length > 0 ? " key saved" : " key removed"));
            UpdateKeyStates();
        }

        private void KeyPaste_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is string name) PasteKey(name);
        }

        private void KeyRemove_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is string name) SetKey(name, "");
        }

        private void UpdateKeyStates()
        {
            // the service's name first: the 3D view shows this line without the caption above it
            static string State(string service, string k) => service + ": " + (string.IsNullOrWhiteSpace(k) ? Lang.T("No key yet") : Lang.T("Key saved") + (Demo.On ? "" : " (…" + k.Trim()[^Math.Min(4, k.Trim().Length)..] + ")"));
            TxtKeyStateTmdb.Text = State("TMDB", _cfg.TmdbApiKey);
            TxtKeyStateOpenSubs.Text = State("OpenSubtitles", _cfg.OpenSubtitlesApiKey);
            TxtKeyStateSgdb.Text = TxtKeyStateSgdb2.Text = State("SteamGridDB", _cfg.SteamGridDbApiKey);
        }

        private void SetKeyState(string name, string text)
        {
            switch (name)
            {
                case "Tmdb": TxtKeyStateTmdb.Text = text; break;
                case "OpenSubs": TxtKeyStateOpenSubs.Text = text; break;
                case "Sgdb": TxtKeyStateSgdb.Text = TxtKeyStateSgdb2.Text = text; break;
            }
        }

        /// <summary>The game library's one-line summary on its settings page.</summary>
        private void UpdateGameLibState()
        {
            int all = _rows.Count, manual = _rows.Count(r => r.IsManual), hidden = _rows.Count(IsHidden);
            TxtGameLibState.Text = all == 0 ? Lang.T("No games found yet. Scan again, or add a game by hand.")
                : string.Format(Lang.T("{0} games found"), all)
                  + (manual > 0 ? " · " + string.Format(Lang.T("{0} added by hand"), manual) : "")
                  + (hidden > 0 ? " · " + string.Format(Lang.T("{0} hidden"), hidden) : "");
        }

        /// <summary>"Add a game…" on the settings page: the file dialog needs the window, so a full-screen view closes first.</summary>
        private void AddGameSetup_Click(object sender, RoutedEventArgs e)
        {
            if (_gamesView != null || _libView != null) { LeaveFullScreenTo("PageGameSetup"); Dispatcher.BeginInvoke(new Action(AddGame_Click)); }
            else AddGame_Click();
        }
    }
}
