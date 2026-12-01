using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace OdySee.HubApp
{
    /// <summary>The background world of the 3D library views (movies and games): picker with a preview, remembered.</summary>
    public partial class MainWindow
    {
        private bool _worldsReady;

        private void InitWorlds()
        {
            CmbLibraryWorld.Items.Clear();
            foreach (var (w, name) in OdySee.Convert.LibraryWorlds.All) CmbLibraryWorld.Items.Add(new ComboBoxItem { Content = name, Tag = w });
            CmbLibraryStyle.Items.Clear();
            foreach (var (st, name) in new[] { (OdySee.Convert.LibraryStyle.Rows, "Rows (TV app)"), (OdySee.Convert.LibraryStyle.Tiles, "Tiles"), (OdySee.Convert.LibraryStyle.Xmb, "Cross bar"), (OdySee.Convert.LibraryStyle.Coverflow, "Coverflow (3D)"), (OdySee.Convert.LibraryStyle.Showcase, "Showcase") })   // short: the 3D settings page shows them as five equal buttons
                CmbLibraryStyle.Items.Add(new ComboBoxItem { Content = name, Tag = st });
            _worldsReady = true;
            CmbLibraryWorld.SelectedIndex = Math.Clamp(_cfg.LibraryWorld, 0, CmbLibraryWorld.Items.Count - 1);
            CmbLibraryStyle.SelectedIndex = Math.Clamp(_cfg.LibraryStyle, 0, CmbLibraryStyle.Items.Count - 1);
            ChkLibHead.IsChecked = _cfg.LibraryHeadTracking;
            _libDepthReady = false; SldLibDepth.Value = _cfg.LibraryDepth; SldLibConv.Value = _cfg.LibraryConvergence; _libDepthReady = true; ShowLibDepth();
            ChkLibBack3D.IsChecked = _cfg.LibraryBackdrop3D;
            ChkLibAutoplay.IsChecked = _cfg.LibraryAutoplay;
            ChkUiSounds.IsChecked = _cfg.UiSounds; OdySee.Convert.UiSounds.Enabled = _cfg.UiSounds;
            if (CurrentWorld == OdySee.Convert.LibraryWorld.Moon) _ = EnsureWorldTexturesAsync();   // ready before a 3D view opens
            if (!WorldsEnabled) foreach (var el in new FrameworkElement[] { CmbLibraryWorld, ImgWorldPreview.Parent as FrameworkElement, ChkLibHead, TxtWorldsLabel, TxtWorldsHint }) if (el != null) el.Visibility = Visibility.Collapsed;
        }

        private bool _libDepthReady;
        private void ShowLibDepth()
        {
            TxtLibDepth.Text = Math.Round(SldLibDepth.Value * 100) + " %";
            double c = Math.Round(SldLibConv.Value * 2) / 2;
            TxtLibConv.Text = c > 0 ? "+" + c.ToString("0.#") : c.ToString("0.#");
        }
        private void LibDepth_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => LibDepthChanged();
        private void LibConv_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => LibDepthChanged();
        /// <summary>Depth / convergence of the 3D views: shown, saved and applied to open views at once.</summary>
        private void LibDepthChanged()
        {
            if (TxtLibDepth == null || TxtLibConv == null) return;
            ShowLibDepth();
            if (!_libDepthReady) return;
            _cfg.LibraryDepth = Math.Round(SldLibDepth.Value, 2); _cfg.LibraryConvergence = Math.Round(SldLibConv.Value * 2) / 2; _cfg.Save();
            foreach (var v in new[] { _gamesView, _libView }) if (v != null) ApplyLibDepth(v.Options);
        }
        internal void ApplyLibDepth(OdySee.Convert.LibraryOptions o) { o.Depth = (float)_cfg.LibraryDepth; o.Convergence = (float)_cfg.LibraryConvergence; }

        private void LibHead_Click(object sender, RoutedEventArgs e)
        {
            _cfg.LibraryHeadTracking = ChkLibHead.IsChecked == true; _cfg.Save();
            foreach (var o in new[] { _v3?.Opt, _embedV?.Opt }) if (o != null) o.HeadTracking = _cfg.LibraryHeadTracking;   // the running views follow at once
        }
        /// <summary>Autoplay background on / off; the running views follow at once.</summary>
        private void UiSounds_Click(object sender, RoutedEventArgs e)
        {
            _cfg.UiSounds = ChkUiSounds.IsChecked == true; _cfg.Save();
            OdySee.Convert.UiSounds.Enabled = _cfg.UiSounds;
            if (_cfg.UiSounds) OdySee.Convert.UiSounds.Play(OdySee.Convert.UiSounds.Kind.Select);   // a sample
        }

        private void LibAutoplay_Click(object sender, RoutedEventArgs e)
        {
            _cfg.LibraryAutoplay = ChkLibAutoplay.IsChecked == true; _cfg.Save();
            foreach (var o in new[] { _v3?.Opt, _embedV?.Opt }) if (o != null) o.BackgroundClips = _cfg.LibraryAutoplay;
        }

        private void LibBack3D_Click(object sender, RoutedEventArgs e)
        {
            _cfg.LibraryBackdrop3D = ChkLibBack3D.IsChecked == true; _cfg.Save();
            if (_cfg.LibraryBackdrop3D) _backDepth ??= OdySee.Convert.BackdropDepth.TryCreate();
            foreach (var o in new[] { _v3?.Opt, _embedV?.Opt }) if (o != null) o.BackdropDepth = _cfg.LibraryBackdrop3D && _backDepth != null ? _backDepth.Run : null;   // the running views follow (new pictures)
        }

        private OdySee.Convert.LibraryStyle CurrentLibraryStyle => (OdySee.Convert.LibraryStyle)Math.Clamp(_cfg.LibraryStyle, 0, 4);

        private void LibraryStyle_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_worldsReady || CmbLibraryStyle.SelectedItem is not ComboBoxItem it) return;
            int v = (int)(OdySee.Convert.LibraryStyle)it.Tag;
            if (_cfg.LibraryStyle != v) { _cfg.LibraryStyle = v; _cfg.Save(); }
            foreach (var o in new[] { _v3?.Opt, _embedV?.Opt }) if (o != null) o.Style = (OdySee.Convert.LibraryStyle)v;   // the running views switch at once
        }

        /// <summary>Called when the layout is switched inside a 3D view (S / controller X): remember it, update the picker.</summary>
        private void OnViewStyleChanged(OdySee.Convert.LibraryStyle st) => Dispatcher.BeginInvoke(new Action(() =>
        {
            _cfg.LibraryStyle = (int)st; _cfg.Save();
            _worldsReady = false; CmbLibraryStyle.SelectedIndex = (int)st; _worldsReady = true;
        }));

        /// <summary>The background worlds are switched off for now (the code stays): the 3D views use the plain background.</summary>
        private const bool WorldsEnabled = false;

        private OdySee.Convert.LibraryWorld CurrentWorld => WorldsEnabled ? (OdySee.Convert.LibraryWorld)Math.Clamp(_cfg.LibraryWorld, 0, OdySee.Convert.LibraryWorlds.All.Length - 1) : OdySee.Convert.LibraryWorld.Classic;

        private void LibraryWorld_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_worldsReady || CmbLibraryWorld.SelectedItem is not ComboBoxItem it) return;
            var w = (OdySee.Convert.LibraryWorld)it.Tag;
            if (_cfg.LibraryWorld != (int)w) { _cfg.LibraryWorld = (int)w; _cfg.Save(); }
            if (WorldsEnabled) foreach (var o in new[] { _v3?.Opt, _embedV?.Opt }) if (o != null) o.World = w;   // the running views switch at once
            _ = ShowWorldPreviewAsync(w);
        }

        /// <summary>Called when the world is switched inside a 3D view (W / controller Y): remember it, update the picker.</summary>
        private void OnViewWorldChanged(OdySee.Convert.LibraryWorld w) => Dispatcher.BeginInvoke(new Action(() =>
        {
            _cfg.LibraryWorld = (int)w; _cfg.Save();
            _worldsReady = false; CmbLibraryWorld.SelectedIndex = (int)w; _worldsReady = true;
            _ = ShowWorldPreviewAsync(w);
        }));

        // ---------------------------------------------------------------- real earth / moon maps for the moon world
        // Earth: NASA Blue Marble (Reto Stöckli, NASA GSFC; public domain). Moon: Solar System Scope, based on NASA data
        // (CC BY 4.0). Both from Wikimedia Commons, downloaded once into the cache on first use (never bundled).
        private const string EarthUrl = "https://upload.wikimedia.org/wikipedia/commons/thumb/9/91/Land_shallow_topo_2048.jpg/1920px-Land_shallow_topo_2048.jpg";
        private const string MoonUrl = "https://upload.wikimedia.org/wikipedia/commons/2/26/Solarsystemscope_texture_2k_moon.jpg";
        private Task _worldTextures;

        private static string WorldCacheDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "cache", "worlds");

        /// <summary>Downloads (once) and loads the real earth and moon maps; the moon world falls back to its generated look without them.</summary>
        private Task EnsureWorldTexturesAsync() => _worldTextures ??= Task.Run(async () =>
        {
            try
            {
                Directory.CreateDirectory(WorldCacheDir);
                string earth = Path.Combine(WorldCacheDir, "earth-bluemarble-1920.jpg"), moon = Path.Combine(WorldCacheDir, "moon-solarsystemscope-2048.jpg");
                using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(60) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("OdySee/" + Updater.Current + " (3D backgrounds; github.com/Pfahli/odysee)");
                foreach (var (file, url) in new[] { (earth, EarthUrl), (moon, MoonUrl) })
                    if (!File.Exists(file) || new FileInfo(file).Length < 50_000)
                    {
                        var bytes = await http.GetByteArrayAsync(url);
                        if (bytes.Length < 50_000 || bytes[0] != 0xFF || bytes[1] != 0xD8) throw new IOException("unexpected download for " + Path.GetFileName(file));
                        await File.WriteAllBytesAsync(file, bytes);
                    }
                var e = DecodeBgra(earth, 1920); var m = DecodeBgra(moon, 2048);
                if (e != null && m != null) OdySee.Convert.LibraryWorlds.SetTextures(e, m);
            }
            catch (Exception ex) { Dispatcher.BeginInvoke(new Action(() => Log("3D backgrounds: real earth / moon maps not available (" + ex.Message + "); the generated look is used"))); }
        });

        private async Task ShowWorldPreviewAsync(OdySee.Convert.LibraryWorld w)
        {
            TxtWorldCredit.Visibility = w == OdySee.Convert.LibraryWorld.Moon ? Visibility.Visible : Visibility.Collapsed;
            if (w < OdySee.Convert.LibraryWorld.Moon) { ImgWorldPreview.Source = null; return; }
            if (w == OdySee.Convert.LibraryWorld.Moon) await EnsureWorldTexturesAsync();
            try
            {
                // rendered once per world on the GPU (left eye of a side-by-side picture) and cached
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "cache", "worlds");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, w + (w == OdySee.Convert.LibraryWorld.Moon && OdySee.Convert.LibraryWorlds.HasTextures ? "-real" : "") + "-v3.bmp");
                if (!File.Exists(file)) await Task.Run(() => OdySee.Convert.LibraryWorlds.RenderPreview(w, 320, 180, file, 20));
                var bi = new BitmapImage(); bi.BeginInit(); bi.UriSource = new Uri(file); bi.CacheOption = BitmapCacheOption.OnLoad; bi.EndInit(); bi.Freeze();
                if (CurrentWorld == w) ImgWorldPreview.Source = new CroppedBitmap(bi, new Int32Rect(0, 0, 320, 180));
            }
            catch (Exception ex) { Log("3D background preview: " + ex.Message); }
        }
    }
}
