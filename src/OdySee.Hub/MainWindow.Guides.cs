using OdySee.Convert;
using OdySee.Games.Guides;

namespace OdySee.HubApp
{
    /// <summary>
    /// Setup guides in the 3D library: a game that needs work before 3D (GTA V, Minecraft, OpenCiM) gets "Setup guide" on its page.
    /// The guide comes from docs/guides/*.md (shipped, refreshed from GitHub); each step shows whether OdySee sees it done, and
    /// its buttons do what OdySee can do itself (downloads, the Minecraft profile, opening a page or folder, Play).
    /// </summary>
    public partial class MainWindow
    {
        private const int IpGuide = 7, IpGuideCheck = 8, IpGuideStep = 200;
        private string _guideStatus;
        private volatile bool _guideBusy;

        private static SetupGuide GuideFor(GameRow r) => r == null ? null : GuideLibrary.For(r.Game, r.Exe);

        private PageModel GuidePage(GameRow row)
        {
            var g = GuideFor(row);
            var m = new PageModel { Overline = "SETUP GUIDE", BackId = IpBack };
            if (g == null) { m.Title = row.Title; m.Items.Add(new PageItem { Kind = PageItemKind.Note, Text = Lang.T("No setup guide for this game.") }); return m; }
            m.Title = Lang.T(g.Title);
            foreach (var p in g.Intro) m.Items.Add(new PageItem { Kind = PageItemKind.Paragraph, Text = Lang.T(p) });
            int done = 0, checkable = 0, firstOpen = -1;
            for (int i = 0; i < g.Steps.Count; i++)
            {
                var s = g.Steps[i];
                CheckResult? r = s.Check != null ? GuideChecks.Run(s.Check) : null;
                if (r?.Ok != null) { checkable++; if (r.Value.Ok == true) done++; }
                string mark = r?.Ok == true ? "✓ " : r?.Ok == false ? "○ " : "";
                m.Items.Add(new PageItem { Kind = PageItemKind.Header, Label = mark + (i + 1) + ". " + Lang.T(s.Title) });
                foreach (var t in s.Text) m.Items.Add(new PageItem { Kind = PageItemKind.Paragraph, Text = Lang.T(t) });
                if (r != null && !string.IsNullOrEmpty(r.Value.Detail))
                    m.Items.Add(new PageItem { Kind = r.Value.Ok == true ? PageItemKind.Note : PageItemKind.Info, Text = (r.Value.Ok == true ? Lang.T("Done: ") : r.Value.Ok == false ? Lang.T("Not yet: ") : "") + Lang.T(r.Value.Detail) });
                if (s.Actions.Count > 0)
                {
                    if (firstOpen < 0 && r?.Ok != true) firstOpen = m.Items.Count;
                    m.Items.Add(new PageItem { Kind = PageItemKind.Buttons, Options = s.Actions.Select(a => Lang.T(a.label)).ToArray(), Id = IpGuideStep + i });
                }
            }
            if (_guideStatus != null) m.Items.Add(new PageItem { Kind = PageItemKind.Info, Text = _guideStatus });
            if (checkable > 0) m.Items.Add(new PageItem { Kind = PageItemKind.Note, Text = Lang.T("{0} of {1} checked steps done.").Replace("{0}", done.ToString()).Replace("{1}", checkable.ToString()) });
            m.Items.Add(new PageItem { Kind = PageItemKind.Buttons, Options = new[] { Lang.T("Check again"), Lang.T("Back") }, Id = IpGuideCheck });
            m.FocusRow = firstOpen;
            return m;
        }

        /// <summary>A guide button or "Check again"; returns false when the page should close (Play).</summary>
        private bool GuideAction(LibraryItem it, GameRow row, int id, double value)
        {
            if (id == IpGuideCheck) { if ((int)value == 1) { _ipMode = "main"; _guideStatus = null; } else _guideStatus = null; return true; }
            var g = GuideFor(row); int si = id - IpGuideStep, ai = (int)value;
            if (g == null || si < 0 || si >= g.Steps.Count || ai < 0 || ai >= g.Steps[si].Actions.Count) return true;
            string action = g.Steps[si].Actions[ai].id;
            if (action == "play")
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    var fv = _gamesView ?? _libView;
                    if (fv != null && _v3?.View == fv) PlayGameFromView(fv, row); else EmbeddedPlay(it);
                }));
                return false;
            }
            if (_guideBusy) return true;
            _guideBusy = true; _guideStatus = Lang.T("Working …");
            _ = Task.Run(async () =>
            {
                string msg;
                try
                {
                    switch (action)
                    {
                        case "wiz3d.download":
                            await OdySee.Games.Pipelines.Wiz3d.DownloadAsync(new Progress<double>(p => _guideStatus = Lang.T("Downloading wiz3D …") + " " + (int)(p * 100) + " %"));
                            Log("wiz3D downloaded from the setup guide: " + OdySee.Games.Pipelines.Wiz3d.Version);
                            await Dispatcher.InvokeAsync(() => { RefreshWiz3dStatus(); ScanGames_Click(null, null); });
                            msg = Lang.T("wiz3D is set up.");
                            break;
                        case "wiz3d.gtafix":
                            await OdySee.Games.Pipelines.Wiz3d.DownloadGtaFixAsync(new Progress<double>(p => _guideStatus = Lang.T("Downloading the GTA V fix …") + " " + (int)(p * 100) + " %"));
                            Log("wiz3D GTA V fix installed from the setup guide");
                            msg = Lang.T("The GTA V fix is installed.");
                            break;
                        default:
                            msg = await GuideActions.RunAsync(action, Log) ?? Lang.T("This button is not known to this OdySee version.");
                            msg = Lang.T(msg);
                            if (action.StartsWith("minecraft.")) await Dispatcher.InvokeAsync(() => ScanGames_Click(null, null));   // the StereoCraft layer appears once it is set up
                            break;
                    }
                }
                catch (Exception ex) { msg = Lang.T("Did not work: ") + ex.Message; Log("setup guide (" + action + "): " + ex.Message); }
                finally { _guideBusy = false; }
                _guideStatus = msg;
            });
            return true;
        }
    }
}
