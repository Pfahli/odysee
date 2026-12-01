using System.Collections.Concurrent;
using OdySee.Convert.Native;

namespace OdySee.Convert
{
    /// <summary>
    /// A title's own page (I / controller Y / right click on a tile): the host describes it (<see cref="LibraryOptions.ItemPage"/>),
    /// e.g. other artwork as picture strips, hide, remove. Changes come back while the view runs: <see cref="RefreshItem"/> after
    /// new pictures, <see cref="SetRows"/> after hiding or showing titles again.
    /// </summary>
    public sealed unsafe partial class LibraryView
    {
        private LibraryItem _pageItem;
        private readonly ConcurrentQueue<LibraryItem> _refresh = new();
        private volatile List<LibraryRow> _newRows;

        /// <summary>The rows shown now (or about to be).</summary>
        public IReadOnlyList<LibraryRow> Rows => _newRows ?? _opt.Rows;

        /// <summary>The focused title (null when the rows are empty).</summary>
        public LibraryItem FocusedItem => Focused;

        /// <summary>Opens the focused title's page (the host or a test; the user presses I / Y or right-clicks).</summary>
        public void ShowItemPage() => _openItemPage = true;
        private volatile bool _openItemPage;

        private void OpenItemPage()
        {
            var it = Focused;
            if (it == null || _opt.ItemPage == null) return;
            _menuOpen = false;
            ReleaseImages();
            _pageItem = it; _pageId = "item"; _page = null; _pageRow = -1; _pageSub = -1; _pageScroll = _pageScrollTarget = 0;
            _pageTask = Task.Run(LoadCurrentPage());
        }

        /// <summary>The item's pictures changed (Poster, LoadBackdrop, LoadLogo): they are loaded again. Any thread.</summary>
        public void RefreshItem(LibraryItem it) { if (it != null) _refresh.Enqueue(it); }

        /// <summary>Shows these rows instead (titles hidden or shown again); items that stay keep their pictures. Any thread.</summary>
        public void SetRows(List<LibraryRow> rows) { if (rows != null) _newRows = rows; }

        /// <summary>Render thread: new rows and refreshed items.</summary>
        private void ApplyChanges()
        {
            if (Interlocked.Exchange(ref _newRows, null) is { } rows)
            {
                var focus = Focused;
                var keep = new HashSet<LibraryItem>(rows.SelectMany(r => r.Items));
                foreach (var it in _opt.Rows.SelectMany(r => r.Items).Distinct().Where(i => !keep.Contains(i)).ToList()) ReleaseItem(it);
                int oldRow = _fr, oldIdx = _fi;
                _opt.Rows = rows;
                // the focus stays on the same title when it is still there, otherwise near where it was
                int fr = -1, fi = -1;
                if (focus != null) for (int r = 0; r < rows.Count && fr < 0; r++) { int i = rows[r].Items.IndexOf(focus); if (i >= 0) { fr = r; fi = i; } }
                if (fr >= 0) { _fr = fr; _fi = fi; } else { _fr = oldRow; _fi = oldIdx; }
                ClampFocus();
                if (_heroItem != null && !keep.Contains(_heroItem)) _heroItem = null;
                if (_heroPrev != null && !keep.Contains(_heroPrev)) _heroPrev = null;
                if (_clipItem != null && !keep.Contains(_clipItem)) StopClip();
                if (_pageItem != null && !keep.Contains(_pageItem)) ClosePage();
                foreach (var s in _catSrv) D3D.Release(s);
                BuildLabels(); InitStyles(); EnsurePosters();
            }
            bool any = false;
            while (_refresh.TryDequeue(out var it))
            {
                ReleaseItem(it);
                if (it == _heroItem) _heroItem = null;   // the backdrop, logo and texts are loaded again
                if (it == _heroPrev) _heroPrev = null;
                any = true;
            }
            if (any) EnsurePosters();
            if (_openItemPage) { _openItemPage = false; OpenItemPage(); }
        }

        private void ReleaseItem(LibraryItem it)
        {
            D3D.Release(it.PosterSrv); it.PosterSrv = IntPtr.Zero;
            D3D.Release(it.BackSrv); it.BackSrv = IntPtr.Zero; D3D.Release(it.DepthSrv); it.DepthSrv = IntPtr.Zero; it.BackState = 0; it.BackData = null; it.DepthData = null;
            D3D.Release(it.LogoSrv); it.LogoSrv = IntPtr.Zero; it.LogoState = 0; it.LogoData = null;
        }

        // ---------------------------------------------------------------- picture strips (PageItemKind.Images)
        private readonly Dictionary<string, (IntPtr srv, int w, int h)> _imgTex = new();
        private readonly ConcurrentDictionary<string, (byte[] bgra, int w, int h)?> _imgDone = new();
        private readonly HashSet<string> _imgAsked = new();
        private readonly Dictionary<int, float> _imgScroll = new();
        private static readonly SemaphoreSlim ImgGate = new(4);

        private void ReleaseImages()
        {
            foreach (var v in _imgTex.Values) D3D.Release(v.srv);
            _imgTex.Clear(); _imgDone.Clear(); _imgAsked.Clear(); _imgScroll.Clear();
        }

        private static float ImageTileH(PageItem it) => it.ImageAspect < 1 ? 0.24f : it.ImageAspect > 2.2f ? 0.12f : 0.17f;

        /// <summary>The picture of option <paramref name="k"/>: its texture, or null while it loads (asked for once).</summary>
        private (IntPtr srv, int w, int h)? ImageTex(PageItem it, int k)
        {
            string key = k < it.ImageKeys.Length ? it.ImageKeys[k] : it.Label + "|" + k;
            if (_imgTex.TryGetValue(key, out var t)) return t.srv == IntPtr.Zero ? null : t;
            if (_imgDone.TryRemove(key, out var d))
            {
                var tex = d is { } p ? (Srv((uint)p.w, (uint)p.h, p.bgra, out _), p.w, p.h) : (IntPtr.Zero, 0, 0);
                _imgTex[key] = tex;
                return tex.Item1 == IntPtr.Zero ? null : tex;
            }
            if (it.LoadImage != null && _imgAsked.Add(key))
            {
                var load = it.LoadImage;
                var done = _imgDone;
                Task.Run(() => LoadImageGated(done, key, load, k));
            }
            return null;
        }

        private static void LoadImageGated(ConcurrentDictionary<string, (byte[] bgra, int w, int h)?> done, string key, Func<int, (byte[] bgra, int w, int h)?> load, int k)
        {
            ImgGate.Wait();
            try { done[key] = load(k); } catch { done[key] = null; }
            finally { ImgGate.Release(); }
        }

        private bool ImageFailed(PageItem it, int k) { string key = k < it.ImageKeys.Length ? it.ImageKeys[k] : it.Label + "|" + k; return _imgTex.TryGetValue(key, out var t) && t.srv == IntPtr.Zero; }

        /// <summary>A label above, then the pictures side by side (scrolling with the focus), captions below; the one in use has a blue frame.</summary>
        private void DrawImageRow(int row, PageItem it, float x0, float y, float colW, float h, float fade, bool focus)
        {
            Txt(it.Label, Ts.Label, x0, y + 0.008f, 0.03f, fade, 0, maxW: colW);
            float th = ImageTileH(it), tw = th * it.ImageAspect / _A, gap = 0.012f, ty = y + 0.05f;
            int n = it.Options.Length;
            if (n == 0) return;
            int visible = Math.Max(1, (int)((colW + gap) / (tw + gap)));
            int at = focus ? _pageSub : Math.Max(0, it.Selected);
            float cur = _imgScroll.TryGetValue(row, out var s) ? s : Math.Max(0, at - visible / 2), target = cur;
            if (at < cur + 0.5f) target = Math.Max(0, at - 0.5f); else if (at > cur + visible - 1.5f) target = Math.Min(Math.Max(0, n - visible), at - visible + 1.5f);
            target = Math.Clamp(target, 0, Math.Max(0, n - visible));
            cur += (target - cur) * 0.25f; _imgScroll[row] = cur;
            for (int k = 0; k < n; k++)
            {
                float x = x0 + (k - cur) * (tw + gap);
                if (x + tw < x0 - 0.002f || x > x0 + colW + 0.002f) continue;
                float edge = Math.Clamp(Math.Min((x + tw - x0) / tw, (x0 + colW - x) / tw), 0, 1);   // tiles cut by the column edge fade
                float a = fade * (0.35f + 0.65f * edge);
                bool here = focus && k == _pageSub, sel = k == it.Selected;
                float d = here ? 0.004f : 0, grow = here ? 0.006f : 0;
                float bx0 = x - grow / _A, by0 = ty - grow, bx1 = x + tw + grow / _A, by1 = ty + th + grow;
                Quad(IntPtr.Zero, 1, bx0, by0, bx1, by1, d, a * (it.ImageAspect > 2.2f ? 0.22f : 0.12f), 0.012f, 1, 1, 1, 1);   // the tile (logos sit on it)
                var tex = ImageTex(it, k);
                if (tex is { } tt)
                {
                    // the picture fitted into the tile, centred
                    float ia = tt.w / (float)Math.Max(1, tt.h), ta = (bx1 - bx0) * _A / (by1 - by0);
                    float px0 = bx0, py0 = by0, px1 = bx1, py1 = by1;
                    if (ia > ta) { float hh = (bx1 - bx0) * _A / ia; py0 = (by0 + by1 - hh) / 2; py1 = py0 + hh; } else { float ww = (by1 - by0) * ia / _A; px0 = (bx0 + bx1 - ww) / 2; px1 = px0 + ww; }
                    Quad(tt.srv, 7, px0, py0, px1, py1, d, a);
                }
                else Txt(ImageFailed(it, k) ? "not available" : "…", Ts.Option, bx0 + 0.01f, (by0 + by1) / 2 - 0.012f, 0.024f, a * 0.5f, d, maxW: bx1 - bx0 - 0.02f);
                if (sel) Quad(IntPtr.Zero, 4, bx0, by0, bx1, by1, d, a, 0.012f, 1, 1, 1, 1, g1: 0.005f);   // in use: a white frame (chosen = white, LibraryView.Controls.cs)
                if (here) Quad(IntPtr.Zero, 4, bx0 - 0.003f / _A, by0 - 0.003f, bx1 + 0.003f / _A, by1 + 0.003f, d, fade, 0.014f, 1, 1, 1, 0.95f, g1: 0.003f);
                string cap = (sel ? Tr("In use") + " · " : "") + it.Options[k];
                Txt(cap, Ts.Option, x, ty + th + 0.01f, 0.02f, a * (here || sel ? 0.95f : 0.6f), 0, 1, 1, 1, tw);
                _pageHits.Add((row, k, bx0, by0, bx1, by1));
            }
            // position in a long strip
            if (n > visible) Txt($"{at + 1} / {n}", Ts.Value, x0 + colW - 0.06f, y + 0.012f, 0.022f, fade * 0.55f);
        }
    }
}
