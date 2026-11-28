using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace OdySee.HubApp
{
    /// <summary>
    /// The UI language. English is written in the code and XAML; other languages are a table English → translation
    /// (Lang\de.json, embedded). <see cref="Apply"/> translates a window's texts after it is built (TextBlock and Run text,
    /// string content, headers, tool tips); <see cref="T"/> translates a text from code. Exact matches only, so titles,
    /// descriptions and anything the user typed stay as they are. Setting: HubConfig.Language ("auto", "en", "de").
    /// </summary>
    public static class Lang
    {
        private static Dictionary<string, string> _map;
        public static string Code { get; private set; } = "en";

        /// <summary>Picks the language once at startup (auto: the Windows UI language when a translation exists).</summary>
        public static void Init(string setting)
        {
            string want = string.IsNullOrEmpty(setting) || setting == "auto" ? System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName : setting;
            if (Demo.On) want = "en";                                            // demo screenshots stay English
            _map = null; Code = "en";
            if (want == "en") return;
            try
            {
                using var s = typeof(Lang).Assembly.GetManifestResourceStream("OdySee.HubApp.Lang." + want + ".json");
                if (s == null) return;
                _map = JsonSerializer.Deserialize<Dictionary<string, string>>(s, new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip });
                Code = want;
            }
            catch { _map = null; }
            OdySee.Convert.LibraryView.Tr = T;                                    // the 3D view's own words
        }

        public static string T(string en)
        {
            if (_map == null || string.IsNullOrEmpty(en)) return en;
            if (_map.TryGetValue(en, out var t)) return t;
            string trimmed = en.Trim();                                         // XAML text content keeps its spaces
            return trimmed.Length != en.Length && _map.TryGetValue(trimmed, out t) ? en.Replace(trimmed, t) : en;
        }

        /// <summary>Translates every text in a window (also on pages that are not shown yet).</summary>
        public static void Apply(DependencyObject root)
        {
            if (_map == null || root == null) return;
            if (root is Window w) w.Title = T(w.Title);
            Walk(root, new HashSet<DependencyObject>());
        }

        private static void Walk(DependencyObject d, HashSet<DependencyObject> seen)
        {
            if (d == null || !seen.Add(d)) return;
            switch (d)
            {
                case TextBlock tb:
                    if (tb.Inlines.Count > 1 || tb.Inlines.FirstInline is not Run) foreach (var r in AllRuns(tb.Inlines).ToList()) r.Text = T(r.Text);   // a snapshot: changing a run changes the collection
                    else if (BindingOperationsHasNone(tb, TextBlock.TextProperty)) tb.Text = T(tb.Text);
                    break;
                case HeaderedContentControl hc:
                    if (hc.Header is string h) hc.Header = T(h);
                    if (hc.Content is string hcs) hc.Content = T(hcs);
                    break;
                case ContentControl cc when cc.Content is string c && BindingOperationsHasNone(cc, ContentControl.ContentProperty):
                    cc.Content = T(c);
                    break;
                case TextBox box when box.Tag is string tag:
                    box.Tag = T(tag);
                    break;
            }
            if (d is FrameworkElement fe)
            {
                if (fe.ToolTip is string tip) fe.ToolTip = T(tip);
                else if (fe.ToolTip is DependencyObject tipObj) Walk(tipObj, seen);
                if (fe.ContextMenu != null) Walk(fe.ContextMenu, seen);
            }
            foreach (var child in LogicalTreeHelper.GetChildren(d).Cast<object>().ToList())   // a snapshot: new content changes the children
                if (child is DependencyObject c2) Walk(c2, seen);
        }

        private static IEnumerable<Run> AllRuns(InlineCollection inlines)
        {
            foreach (var i in inlines.ToList())
            {
                if (i is Run r) yield return r;
                else if (i is Span s) foreach (var x in AllRuns(s.Inlines)) yield return x;
            }
        }

        private static bool BindingOperationsHasNone(DependencyObject d, DependencyProperty p) => System.Windows.Data.BindingOperations.GetBindingExpressionBase(d, p) == null;
    }
}
