using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace OdySee.HubApp
{
    /// <summary>
    /// The window's pages inside the full-screen 3D view: a page's controls are read in order and described as rows (option
    /// groups, switches, sliders, dropdowns, buttons, status texts); a change in the view drives the very same control, so all
    /// the page's logic runs as in the window and both always agree. Text boxes are left to the window ("Open in the window").
    /// </summary>
    public partial class MainWindow
    {
        private readonly Dictionary<string, List<object>> _pageControls = new();

        /// <summary>Called by the view on its worker thread.</summary>
        private OdySee.Convert.PageModel LoadPage3D(string page) => Dispatcher.Invoke(() => BuildPage3D(page));

        private OdySee.Convert.PageModel PageAction3D(string page, int id, double value) => Dispatcher.Invoke(() =>
        {
            if (_setActs.TryGetValue(page, out var acts) && BuildSettings3D(page) != null)   // a hand-written settings page
            {
                string go = null;
                if (id >= 0 && id < acts.Count) { try { go = acts[id](value); } catch (Exception ex) { Log("settings: " + ex.Message); } }
                return go != null ? new OdySee.Convert.PageModel { OpenSection = go } : BuildSettings3D(page);
            }
            if (_pageControls.TryGetValue(page, out var list) && id >= 0 && id < list.Count)
            {
                // a button that opens another settings page (Advanced → Diagnostics): that page opens in the view, not in the window
                if (list[id] is Button[] links && (int)value >= 0 && (int)value < links.Length && links[(int)value].Tag is string target && SubPageParent(target) == page)
                    return new OdySee.Convert.PageModel { OpenSection = target };
                try { ApplyPageControl(list[id], value); }
                catch (Exception ex) { Log("3D page: " + ex.Message); }
            }
            return BuildPage3D(page);
        });

        private static void ApplyPageControl(object c, double value)
        {
            switch (c)
            {
                case RadioButton[] group: group[(int)value].IsChecked = true; break;
                case ComboBox cb: cb.SelectedIndex = (int)value; break;
                case CheckBox chk: chk.IsChecked = value > 0.5; break;
                case Slider s: s.Value = value; break;
                case Button[] buttons:
                    var b = buttons[(int)value];
                    if (new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke) is IInvokeProvider inv) inv.Invoke();
                    break;
            }
        }

        private OdySee.Convert.PageModel BuildPage3D(string page)
        {
            if (BuildSettings3D(page) is { } hand) return hand;   // the settings, written by hand (MainWindow.Settings3D.cs)
            if (page == "PageGameSetup") UpdateGameLibState();
            if (page == "PageGlasses") UpdateOdysseyDevice();
            var root = FindName(page == "PageLibrarySetup" ? "PageLibrary" : page) as FrameworkElement;
            var m = new OdySee.Convert.PageModel();
            var controls = new List<object>();
            _pageControls[page] = controls;
            if (root == null) { m.Title = page; return m; }
            Style h1 = TryFindResource("H1") as Style, h2 = TryFindResource("H2") as Style, over = TryFindResource("Overline") as Style, hint = TryFindResource("Hint") as Style, h2Icon = TryFindResource("H2Icon") as Style;
            string lastHeader = null, pendingLabel = null;
            var done = new HashSet<object>();
            var sliderText = new Dictionary<Slider, TextBlock>();
            void PairSliders(DependencyObject d)
            {
                foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())
                {
                    if (c is Panel p)
                    {
                        var kids = p.Children.OfType<UIElement>().ToList();
                        for (int i = 0; i < kids.Count; i++)
                        {
                            if (kids[i] is not Slider sl) continue;
                            // the named text beside it (a DockPanel row) or just above it
                            var tb = (p is DockPanel ? kids.OfType<TextBlock>() : kids.Take(i).Reverse().Take(2).OfType<TextBlock>()).FirstOrDefault(t => !string.IsNullOrEmpty(t.Name));
                            if (tb == null && i > 0 && kids[i - 1] is DockPanel dp) tb = dp.Children.OfType<TextBlock>().FirstOrDefault(t => !string.IsNullOrEmpty(t.Name));
                            if (tb != null) { sliderText[sl] = tb; done.Add(tb); }
                        }
                    }
                    PairSliders(c);
                }
            }
            PairSliders(root);

            var captions = new HashSet<OdySee.Convert.PageItem>();   // small capital headings (window overlines), weaker than card titles
            void Add(OdySee.Convert.PageItem it, object control, bool caption = false)
            {
                if (it.Kind == OdySee.Convert.PageItemKind.Header && m.Items.Count > 0 && m.Items[^1].Kind == OdySee.Convert.PageItemKind.Header)
                {
                    if (caption && !captions.Contains(m.Items[^1])) return;   // a card title is enough: its field captions (typed in the window) are left out
                    m.Items.RemoveAt(m.Items.Count - 1);                       // a heading with nothing under it
                }
                if (caption) captions.Add(it);
                if (control != null) { it.Id = controls.Count; controls.Add(control); }
                // a row named like the heading right above it: the heading is not needed twice
                if (it.Label != null && m.Items.Count > 0 && m.Items[^1].Kind == OdySee.Convert.PageItemKind.Header && m.Items[^1].Label == it.Label) m.Items.RemoveAt(m.Items.Count - 1);
                m.Items.Add(it);
            }

            void Walk(DependencyObject d)
            {
                foreach (var child in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>().ToList())
                {
                    if (child is FrameworkElement fe && fe.Visibility != Visibility.Visible) continue;
                    if (done.Contains(child)) continue;
                    switch (child)
                    {
                        case TextBlock tb:
                        {
                            string t = TextOf(tb);
                            if (string.IsNullOrWhiteSpace(t)) break;
                            if (tb.Style == h1) { m.Title ??= t; break; }
                            if (tb.Style == over)
                            {
                                if (tb.Tag is string label) pendingLabel = Lang.T(label);   // a caption in capitals in the window (3D DEPTH): its readable label names the next slider
                                else if (m.Title == null) m.Overline = t;
                                else { lastHeader = t; pendingLabel = null; Add(new OdySee.Convert.PageItem { Kind = OdySee.Convert.PageItemKind.Header, Label = t }, null, caption: true); }   // a small capital heading inside the page
                                break;
                            }
                            if (tb.Style == h2)
                            {
                                lastHeader = t; pendingLabel = null;
                                string icon = LogicalTreeHelper.GetParent(tb) is Panel hp ? hp.Children.OfType<TextBlock>().FirstOrDefault(x => x.Style == h2Icon)?.Text : null;
                                Add(new OdySee.Convert.PageItem { Kind = OdySee.Convert.PageItemKind.Header, Label = t, Icon = icon }, null);
                                break;
                            }
                            if (tb.FontFamily?.Source?.Contains("Icons") == true || t.Length <= 2) break;     // glyphs
                            if (!string.IsNullOrEmpty(tb.Name)) { Add(new OdySee.Convert.PageItem { Kind = OdySee.Convert.PageItemKind.Info, Text = t }, null); break; }   // status text
                            if (tb.Style == hint) { Add(new OdySee.Convert.PageItem { Kind = OdySee.Convert.PageItemKind.Note, Text = t }, null); break; }
                            pendingLabel = t;                                // a caption for the next slider / list
                            break;
                        }
                        case RadioButton rb:
                        {
                            var parent = LogicalTreeHelper.GetParent(rb);
                            var group = LogicalTreeHelper.GetChildren(parent).OfType<RadioButton>().Where(x => x.GroupName == rb.GroupName && x.Visibility == Visibility.Visible).ToArray();
                            foreach (var g in group) done.Add(g);
                            var opts = group.Select(g => TextOf(g.Content) ?? g.Tag?.ToString() ?? "").ToArray();
                            Add(new OdySee.Convert.PageItem { Kind = OdySee.Convert.PageItemKind.Choice, Label = pendingLabel ?? lastHeader ?? "", Options = opts, Selected = Array.FindIndex(group, g => g.IsChecked == true) }, group);
                            pendingLabel = null;
                            break;
                        }
                        case CheckBox chk:
                        {
                            string t = TextOf(chk.Content);
                            if (string.IsNullOrWhiteSpace(t) || !chk.IsVisible && chk.IsLoaded && root.IsVisible) break;
                            if (t.Length <= 3)                                 // "On" next to a heading: the heading in the same row, else the last one
                                t = (LogicalTreeHelper.GetParent(chk) is Panel row ? row.Children.OfType<TextBlock>().Select(TextOf).FirstOrDefault(Readable) : null) ?? lastHeader ?? t;
                            Add(new OdySee.Convert.PageItem { Kind = OdySee.Convert.PageItemKind.Toggle, Label = t, On = chk.IsChecked == true }, chk);
                            break;
                        }
                        case Slider s:
                        {
                            string vt = sliderText.TryGetValue(s, out var vtb) ? vtb.Text : null;
                            Add(new OdySee.Convert.PageItem { Kind = OdySee.Convert.PageItemKind.Slider, Label = pendingLabel ?? lastHeader ?? "", Value = s.Value, Min = s.Minimum, Max = s.Maximum, Step = s.SmallChange > 0 && s.SmallChange < (s.Maximum - s.Minimum) / 10 ? s.SmallChange : 0, ValueText = string.IsNullOrWhiteSpace(vt) || vt == "—" ? null : vt }, s);
                            pendingLabel = null;
                            break;
                        }
                        case ComboBox cb when !cb.IsEditable && cb.Items.Count > 0:
                        {
                            var opts = cb.Items.Cast<object>().Select(x => TextOf(x is ComboBoxItem ci ? ci.Content : x) ?? x?.ToString() ?? "").ToArray();
                            Add(new OdySee.Convert.PageItem { Kind = OdySee.Convert.PageItemKind.Choice, Label = pendingLabel ?? lastHeader ?? "", Options = opts, Selected = cb.SelectedIndex }, cb);
                            pendingLabel = null;
                            break;
                        }
                        case Button b:
                        {
                            var parent = LogicalTreeHelper.GetParent(b);
                            var row = LogicalTreeHelper.GetChildren(parent).OfType<Button>().Where(x => x.Visibility == Visibility.Visible && Readable(TextOf(x.Content))).ToArray();
                            foreach (var x in row) done.Add(x);
                            if (row.Length == 0) break;
                            // a button beside a text field (folder, key): the field's value is the row's name
                            var field = LogicalTreeHelper.GetChildren(parent).OfType<TextBox>().FirstOrDefault(x => x.Visibility == Visibility.Visible);
                            string blabel = field == null ? null : string.IsNullOrWhiteSpace(field.Text) ? Lang.T("Not set") : field.Text.Trim();
                            Add(new OdySee.Convert.PageItem { Kind = OdySee.Convert.PageItemKind.Buttons, Label = blabel, Options = row.Select(x => TextOf(x.Content)).ToArray() }, row);
                            break;
                        }
                        case TextBox:
                        case PasswordBox:
                        case ListBox:
                            pendingLabel = null; break;                      // typed values stay in the window
                        default:
                            Walk(child);
                            break;
                    }
                }
            }
            Walk(root);
            if (page == "PageLog")   // the log itself: its latest lines (the full log stays in the window)
            {
                m.Items.Add(new OdySee.Convert.PageItem { Kind = OdySee.Convert.PageItemKind.Header, Label = Lang.T("Latest entries") });
                var lines = TxtLog.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).Where(l => !l.Contains(" bus <- ###")).TakeLast(40).Reverse();
                foreach (var l in lines) m.Items.Add(new OdySee.Convert.PageItem { Kind = OdySee.Convert.PageItemKind.Note, Text = l.Length > 160 ? l[..160] + " …" : l });
            }
            while (m.Items.Count > 0 && m.Items[^1].Kind == OdySee.Convert.PageItemKind.Header) m.Items.RemoveAt(m.Items.Count - 1);   // nothing under the last heading
            m.Items.Add(new OdySee.Convert.PageItem { Kind = OdySee.Convert.PageItemKind.Buttons, Options = new[] { "Open in the window" }, Id = -1 });   // last: typing (keys, folders) is done there
            m.Title ??= _opt3DTitle(page);
            return m;
        }

        /// <summary>Diagnostics: with ODYSEE_DUMP_PAGES set, every section's 3D page is written to journalpages3d.txt after start.</summary>
        internal void DumpPages3D()
        {
            if (Environment.GetEnvironmentVariable("ODYSEE_DUMP_PAGES") == null) return;
            var sb = new System.Text.StringBuilder();
            foreach (var sec in LibrarySections().Where(x => x.HasPage))
            {
                var m = BuildPage3D(sec.Id);
                sb.AppendLine($"=== {sec.Id}: {m.Overline} / {m.Title}");
                foreach (var it in m.Items)
                    sb.AppendLine($"  {it.Kind,-8} {it.Label ?? it.Text}" + (it.Options.Length > 0 ? " [" + string.Join(" | ", it.Options.Select((o, i) => i == it.Selected ? "*" + o : o)) + "]" : "")
                        + (it.Kind == OdySee.Convert.PageItemKind.Toggle ? (it.On ? " = on" : " = off") : "") + (it.Kind == OdySee.Convert.PageItemKind.Slider ? $" = {it.Value} ({it.Min}..{it.Max}) {it.ValueText}" : ""));
            }
            var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdySee", "journal");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "pages3d.txt"), sb.ToString());
        }

        private string _opt3DTitle(string page) => NavButtons().FirstOrDefault(r => (r.Tag as string) == page) is { } rb ? System.Windows.Automation.AutomationProperties.GetName(rb) : page;

        /// <summary>Text a person can read: not empty and not only icon-font glyphs (private use area).</summary>
        private static bool Readable(string t) => !string.IsNullOrWhiteSpace(t) && t.Any(ch => char.IsLetterOrDigit(ch) && (ch < '\uE000' || ch > '\uF8FF'));

        /// <summary>The visible text of a control's content: a string, a text block, or the first text in a panel.</summary>
        private static string TextOf(object content) => content switch
        {
            null => null,
            string s => s,
            TextBlock tb => string.IsNullOrEmpty(tb.Text) ? new System.Windows.Documents.TextRange(tb.ContentStart, tb.ContentEnd).Text : tb.Text,
            Panel p => p.Children.OfType<FrameworkElement>().Select(TextOf).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t) && t.Length > 1),
            ContentControl cc => TextOf(cc.Content),
            Decorator dec => TextOf(dec.Child),
            _ => null,
        };
    }
}
