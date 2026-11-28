using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace OdySee.HubApp
{
    /// <summary>
    /// First start: what is connected, what the user wants to do, the libraries set up and prepared (scanned, covers fetched,
    /// previews rendered). The work itself is done by the main window (the same code as its pages).
    /// </summary>
    public partial class OnboardingWindow : Window
    {
        public sealed class Line : INotifyPropertyChanged
        {
            private string _icon, _title, _detail; private Brush _brush;
            public string Icon { get => _icon; set { _icon = value; On(); } }
            public string Title { get => _title; set { _title = value; On(); } }
            public string Detail { get => _detail; set { _detail = value; On(); } }
            public Brush Brush { get => _brush; set { _brush = value; On(); } }
            public event PropertyChangedEventHandler PropertyChanged;
            private void On([CallerMemberName] string n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
        }

        /// <summary>Hardware lines (filled by the main window).</summary>
        public Func<List<(bool? ok, string title, string detail)>> DetectHardware = () => new();
        /// <summary>Runs the preparation with the user's choices; reports (step text, progress 0..1, done/failed).</summary>
        public Func<OnboardingChoices, Action<string, double, bool?>, Task> Prepare = (_, __) => Task.CompletedTask;
        public OnboardingChoices Choices { get; } = new OnboardingChoices();

        private int _page = 1;
        private readonly ObservableCollection<Line> _prep = new();
        private bool _preparing, _done;

        public OnboardingWindow(IEnumerable<string> folders, string tmdbKey, int world)
        {
            InitializeComponent();
            Lang.Apply(this);
            foreach (var f in folders) LstFolders.Items.Add(f);
            string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            if (LstFolders.Items.Count == 0 && Directory.Exists(videos)) LstFolders.Items.Add(videos);   // suggestion
            TxtTmdb.Password = tmdbKey ?? "";
            foreach (var (w, name) in OdySee.Convert.LibraryWorlds.All) CmbWorld.Items.Add(name);
            CmbWorld.SelectedIndex = Math.Clamp(world, 0, CmbWorld.Items.Count - 1);
            ChkLayerPack.IsChecked = !OdySee.Games.Compatibility.LayerPack.IsDownloaded;
            ChkLayerPack.Visibility = OdySee.Games.Compatibility.LayerPack.IsDownloaded ? Visibility.Collapsed : Visibility.Visible;
            LstPrep.ItemsSource = _prep;
            Loaded += (_, __) => { ShowPage(); _ = RefreshHardwareAsync(); };
        }

        private async Task RefreshHardwareAsync()
        {
            var lines = await Task.Run(() => DetectHardware());
            var ok = (Brush)FindResource("Ok"); var warn = (Brush)FindResource("Warn"); var muted = (Brush)FindResource("Muted");
            LstHardware.ItemsSource = lines.Select(l => new Line { Icon = l.ok == true ? "✓" : l.ok == false ? "!" : "–", Brush = l.ok == true ? ok : l.ok == false ? warn : muted, Title = l.title, Detail = l.detail }).ToList();
        }

        private void ShowPage()
        {
            Page1.Visibility = _page == 1 ? Visibility.Visible : Visibility.Collapsed;
            Page2.Visibility = _page == 2 ? Visibility.Visible : Visibility.Collapsed;
            Page3.Visibility = _page == 3 ? Visibility.Visible : Visibility.Collapsed;
            Page4.Visibility = _page == 4 ? Visibility.Visible : Visibility.Collapsed;
            PnlSetupMovies.Visibility = GoalMovies.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PnlSetupGames.Visibility = GoalGames.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            TxtStep.Text = $"Step {_page} of 4";
            BtnBack.Visibility = _page > 1 && _page < 4 ? Visibility.Visible : Visibility.Collapsed;
            BtnSkip.Visibility = _page < 4 ? Visibility.Visible : Visibility.Collapsed;
            BtnNext.Content = _page == 3 ? "Set up" : _page == 4 ? (_done ? "Start OdySee" : "Working …") : "Next";
            BtnNext.IsEnabled = _page < 4 || _done;
        }

        private async void Next_Click(object sender, RoutedEventArgs e)
        {
            if (_page == 4) { if (_done) { DialogResult = true; Close(); } return; }
            _page++;
            ShowPage();
            if (_page == 4 && !_preparing) await RunPrepareAsync();
        }

        private void Back_Click(object sender, RoutedEventArgs e) { if (_page > 1) { _page--; ShowPage(); } }
        private void Skip_Click(object sender, RoutedEventArgs e) { Choices.Skipped = true; DialogResult = true; Close(); }

        private void AddFolder_Click(object sender, RoutedEventArgs e)
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = "Folder with your videos" };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && !LstFolders.Items.Contains(dlg.SelectedPath)) LstFolders.Items.Add(dlg.SelectedPath);
        }
        private void RemoveFolder_Click(object sender, RoutedEventArgs e) { if (LstFolders.SelectedItem != null) LstFolders.Items.Remove(LstFolders.SelectedItem); }

        private async Task RunPrepareAsync()
        {
            _preparing = true;
            Choices.Movies = GoalMovies.IsChecked == true; Choices.Games = GoalGames.IsChecked == true;
            Choices.Convert = GoalConvert.IsChecked == true; Choices.Glasses = GoalGlasses.IsChecked == true;
            Choices.Folders = LstFolders.Items.Cast<string>().ToList();
            Choices.TmdbKey = TxtTmdb.Password.Trim();
            Choices.DownloadLayerPack = ChkLayerPack.IsChecked == true && ChkLayerPack.Visibility == Visibility.Visible && Choices.Games;
            Choices.World = CmbWorld.SelectedIndex;
            var ok = (Brush)FindResource("Ok"); var warn = (Brush)FindResource("Warn"); var acc = (Brush)FindResource("Accent");
            Line current = null;
            try
            {
                await Prepare(Choices, (text, progress, state) => Dispatcher.Invoke(() =>
                {
                    if (text != null)
                    {
                        if (current != null && current.Icon == "…") { current.Icon = "✓"; current.Brush = ok; }
                        current = new Line { Icon = "…", Brush = acc, Title = text }; _prep.Add(current);
                    }
                    if (state != null && current != null) { current.Icon = state == true ? "✓" : "!"; current.Brush = state == true ? ok : warn; }
                    if (progress >= 0) PrgPrep.Value = progress;
                }));
                if (current != null && current.Icon == "…") { current.Icon = "✓"; current.Brush = ok; }
                TxtPrepTitle.Text = Lang.T("All set");
            }
            catch (Exception ex) { _prep.Add(new Line { Icon = "!", Brush = warn, Title = ex.Message }); TxtPrepTitle.Text = Lang.T("Set up with a problem (see above)"); }
            PrgPrep.Value = 1;
            _done = true; ShowPage();
        }
    }

    public sealed class OnboardingChoices
    {
        public bool Skipped, Movies, Games, Convert, Glasses, DownloadLayerPack;
        public List<string> Folders = new();
        public string TmdbKey;
        public int World;
    }
}
