/*
 * The gallery window, shared by Wallpapers from jonsolberg.se and Vladstudio Wallpapers (Windows).
 * It works like the one in the Linux app: Previous, Now and Next on top, all wallpapers below, one click to use one.
 * Copyright (C) 2026 Jon Solberg. Licensed under the GNU GPL v3 (see LICENSE).
 */
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace JonSolberg.Vladstudio
{
    /// <summary>The colours and picture style of the window.</summary>
    class GalleryLook
    {
        public Color Back, Ink, Muted, Accent, Field, Frame, Mat;
        public bool Framed;          // pictures hang in frames
        public double Shape = 16 / 9.0;
        public static Color Rgb(int rgb) { return Color.FromArgb(255, Color.FromArgb(rgb)); }
    }

    /// <summary>What the window needs from the app.</summary>
    interface IGalleryHost
    {
        string GalleryTitle { get; }
        string GalleryHint { get; }             // the line under Previous, Now and Next
        string GalleryButton { get; }           // an extra button beside that line, or null
        void GalleryButtonClicked();
        GalleryLook Look { get; }
        string[][] GalleryViews { get; }        // {label, key}; null for none. Keys "q:word" are looked up with Search
        bool InView(Item it, string key);
        void Search(string q, Action<HashSet<string>> done);   // null when the app has nothing to look up
        List<Item> Items { get; }
        Item NowItem { get; }
        Item PreviousItem { get; }
        Item NextItem { get; }
        bool IsFav(string slug);
        Image Thumb(Item it, Action<Image> ready);
        void Use(Item it);
        void GoNext();
        void SetFav(Item it, bool on);
        void Extras(Item it, ContextMenuStrip menu);   // more choices when right-clicking a picture
    }

    /// <summary>Small pictures: a few at a time, the last asked for first, kept on disk and the latest ones in memory.</summary>
    class ThumbStore
    {
        const int W = 480, Keep = 240, Workers = 4;
        readonly string dir;
        readonly double shape;
        readonly Func<Item, byte[]> fetch;
        readonly Action<Func<Image>, Action<Image>, Action<Exception>> background;
        readonly Dictionary<string, Image> have = new Dictionary<string, Image>();
        readonly List<string> order = new List<string>();
        readonly Dictionary<string, List<Action<Image>>> waiting = new Dictionary<string, List<Action<Image>>>();
        readonly Dictionary<string, DateTime> failed = new Dictionary<string, DateTime>();
        readonly List<Item> queue = new List<Item>();
        int working;

        public ThumbStore(string dir, double shape, Func<Item, byte[]> fetch, Action<Func<Image>, Action<Image>, Action<Exception>> background)
        {
            this.dir = dir; this.shape = shape; this.fetch = fetch; this.background = background;
            Directory.CreateDirectory(dir);
        }

        /// <summary>The picture if we have it; otherwise null now and the real one through ready later.</summary>
        public Image Get(Item it, Action<Image> ready)
        {
            Image img;
            if (have.TryGetValue(it.Slug, out img)) { order.Remove(it.Slug); order.Add(it.Slug); return img; }
            DateTime when;
            if (failed.TryGetValue(it.Slug, out when) && DateTime.Now - when < TimeSpan.FromMinutes(5)) return null;
            List<Action<Image>> w;
            if (waiting.TryGetValue(it.Slug, out w)) { if (!w.Contains(ready)) w.Add(ready); return null; }
            waiting[it.Slug] = new List<Action<Image>> { ready };
            queue.Add(it);
            if (queue.Count > 120) { waiting.Remove(queue[0].Slug); queue.RemoveAt(0); }   // scrolled past long ago
            if (working < Workers) { working++; Work(); }
            return null;
        }

        void Work()
        {
            if (queue.Count == 0) { working--; return; }
            var it = queue[queue.Count - 1];
            queue.RemoveAt(queue.Count - 1);
            background(() => Load(it), img => {
                have[it.Slug] = img;
                order.Add(it.Slug);
                while (order.Count > Keep) { have[order[0]].Dispose(); have.Remove(order[0]); order.RemoveAt(0); }
                var w = waiting[it.Slug];
                waiting.Remove(it.Slug);
                foreach (var ready in w) ready(img);
                Work();
            }, e => { failed[it.Slug] = DateTime.Now; waiting.Remove(it.Slug); Work(); });
        }

        Image Load(Item it)
        {
            string f = Path.Combine(dir, it.Slug + ".jpg");
            if (File.Exists(f))
                try { using (var src = Image.FromFile(f)) return Fit(src); } catch { }
            using (var ms = new MemoryStream(fetch(it)))
            using (var src = Image.FromStream(ms))
            {
                var b = Fit(src);
                try { b.Save(f, System.Drawing.Imaging.ImageFormat.Jpeg); } catch { }
                return b;
            }
        }

        Bitmap Fit(Image src)
        {
            var b = new Bitmap(W, (int)Math.Round(W / shape));
            using (var g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, b.Width, b.Height));
            }
            return b;
        }
    }

    /// <summary>Dark title bar, scroll bars and lists, where Windows has them.</summary>
    static class DarkParts
    {
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr window, string app, string ids);

        public static void Title(Form f) { int on = 1; try { DwmSetWindowAttribute(f.Handle, 20, ref on, 4); } catch { } }
        public static void Bars(Control x, string theme) { try { SetWindowTheme(x.Handle, theme, null); } catch { } }
    }

    class GalleryForm : Form
    {
        readonly IGalleryHost host;
        readonly GalleryLook c;
        readonly float k;
        readonly Cards top, all;
        readonly Button next = new Button { Text = "Next wallpaper", FlatStyle = FlatStyle.Flat }, extra = new Button { FlatStyle = FlatStyle.Flat };
        readonly CheckBox favs = new CheckBox { Text = "★ Favourites only", Appearance = Appearance.Button, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleCenter };
        readonly ComboBox view = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat };
        readonly TextBox search = new TextBox { BorderStyle = BorderStyle.FixedSingle };
        readonly Label searchLabel = new Label { Text = "Search", TextAlign = ContentAlignment.MiddleRight }, hint = new Label { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        readonly Dictionary<string, HashSet<string>> found = new Dictionary<string, HashSet<string>>();
        readonly Timer typing = new Timer { Interval = 700 };
        string progress;

        public GalleryForm(IGalleryHost host)
        {
            this.host = host;
            c = host.Look;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
            Text = host.GalleryTitle;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Font = new Font("Segoe UI", 9.75f);
            BackColor = c.Back; ForeColor = c.Ink;
            StartPosition = FormStartPosition.CenterScreen;
            var area = Screen.PrimaryScreen.WorkingArea;
            ClientSize = new Size(Math.Min((int)(1060 * k), area.Width - 40), Math.Min((int)(780 * k), area.Height - 80));
            MinimumSize = new Size((int)(700 * k), (int)(480 * k));

            top = new Cards(host, c, k, false) { Font = Font, AccessibleName = "Previous, now and next", TabIndex = 5 };
            all = new Cards(host, c, k, true) { Font = Font, AccessibleName = "All wallpapers", TabIndex = 7 };
            next.TabIndex = 0; favs.TabIndex = 1; view.TabIndex = 2; search.TabIndex = 3; extra.TabIndex = 6;
            foreach (var b in new ButtonBase[] { next, favs, extra })
            {
                b.ForeColor = c.Ink;
                b.FlatAppearance.BorderColor = c.Muted;
                b.FlatAppearance.MouseOverBackColor = c.Field;
                b.FlatAppearance.CheckedBackColor = c.Field;
            }
            foreach (var x in new Control[] { view, search }) { x.BackColor = c.Field; x.ForeColor = c.Ink; }
            hint.ForeColor = c.Muted;
            search.AccessibleName = "Search wallpapers"; view.AccessibleName = "Show";
            view.Visible = host.GalleryViews != null;
            if (host.GalleryViews != null)
            {
                foreach (var v in host.GalleryViews) view.Items.Add(v[0]);
                view.SelectedIndex = 0;
            }
            next.Click += (o, e) => host.GoNext();
            extra.Click += (o, e) => host.GalleryButtonClicked();
            favs.CheckedChanged += (o, e) => Filter();
            view.SelectedIndexChanged += (o, e) => { LookUp(ViewKey); Filter(); };
            search.TextChanged += (o, e) => { typing.Stop(); typing.Start(); Filter(); };
            search.KeyDown += (o, e) => {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; LookUpTyped(); }
                if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; search.Text = ""; }
            };
            typing.Tick += (o, e) => LookUpTyped();
            Controls.AddRange(new Control[] { next, favs, view, searchLabel, search, top, hint, extra, all });
            if (c.Back.GetBrightness() < .5f)
            {
                HandleCreated += (o, e) => DarkParts.Title(this);
                all.HandleCreated += (o, e) => DarkParts.Bars(all, "DarkMode_Explorer");
                view.HandleCreated += (o, e) => DarkParts.Bars(view, "DarkMode_CFD");
            }
            Resize += (o, e) => Arrange();
            Arrange();
            Reload();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) typing.Dispose();
            base.Dispose(disposing);
        }

        string ViewKey { get { return host.GalleryViews == null || view.SelectedIndex < 0 ? "all" : host.GalleryViews[view.SelectedIndex][1]; } }
        string Typed { get { return search.Text.Trim().ToLowerInvariant(); } }

        void Arrange()
        {
            if (all == null || ClientSize.Width == 0) return;
            int m = (int)(16 * k), gap = (int)(8 * k), y = m - gap / 2, h = Math.Max(view.PreferredSize.Height, (int)(28 * k)), right = ClientSize.Width - m;
            next.SetBounds(m, y, (int)(124 * k), h);
            favs.SetBounds(next.Right + gap, y, (int)(142 * k), h);
            view.SetBounds(favs.Right + gap, y + (h - view.Height) / 2, (int)(172 * k), view.Height);
            int from = view.Visible ? view.Right : favs.Right, lw = (int)(54 * k), sw = Math.Min((int)(220 * k), right - from - lw - 2 * gap);
            search.SetBounds(right - sw, y + (h - search.Height) / 2, sw, search.Height);
            searchLabel.SetBounds(search.Left - lw - gap / 2, y, lw, h);
            top.SetBounds(0, y + h + gap, ClientSize.Width, top.RowHeight + gap);
            int ew = extra.Visible ? (int)(180 * k) : 0;
            extra.SetBounds(right - ew, top.Bottom, ew, h);
            hint.SetBounds(m, top.Bottom, right - ew - m - gap, h);
            all.SetBounds(0, hint.Bottom + gap / 2, ClientSize.Width, ClientSize.Height - hint.Bottom - gap / 2);
        }

        /// <summary>Shows everything again after something changed.</summary>
        public void Reload()
        {
            var t = new List<Item>();
            var captions = new List<string>();
            Action<Item, string> add = (it, s) => { if (it != null) { t.Add(it); captions.Add(s); } };
            add(host.PreviousItem, "Previous");
            add(host.NowItem, "Now");
            add(host.NextItem, "Next");
            top.Show(t, captions);
            hint.Text = host.GalleryHint;
            bool more = host.GalleryButton != null;
            extra.Text = host.GalleryButton ?? "";
            if (extra.Visible != more || top.RowHeight + (int)(8 * k) != top.Height) { extra.Visible = more; }
            Arrange();
            Filter();
        }

        void Filter()
        {
            string key = ViewKey, q = Typed;
            HashSet<string> inView = null, byWord = null;
            bool looking = key.StartsWith("q:") && !found.TryGetValue(key, out inView);
            found.TryGetValue("q:" + q, out byWord);
            var list = host.Items.Where(i =>
                (key.StartsWith("q:") ? inView != null && inView.Contains(i.Slug) : host.InView(i, key))
                && (!favs.Checked || host.IsFav(i.Slug))
                && (q.Length == 0 || i.Title.ToLowerInvariant().Contains(q) || (byWord != null && byWord.Contains(i.Slug)))).ToList();
            all.Message = host.Items.Count == 0 ? progress ?? "Fetching the list of wallpapers…" : looking ? "Looking…"
                : favs.Checked ? "No favourites here. Click the ☆ under a wallpaper to add it." : "Nothing found.";
            all.Show(list, null);
        }

        void LookUpTyped()
        {
            typing.Stop();
            if (Typed.Length >= 3) LookUp("q:" + Typed);
        }

        /// <summary>Asks the site which wallpapers have a tag or a word.</summary>
        void LookUp(string key)
        {
            if (host.GalleryViews == null || !key.StartsWith("q:") || found.ContainsKey(key)) return;
            host.Search(key.Substring(2), r => { if (IsDisposed) return; found[key] = r ?? new HashSet<string>(); Filter(); if (r == null) found.Remove(key); });
        }

        public void Progress(int page, int of)
        {
            progress = "Fetching the list of wallpapers… page " + page + " of " + of;
            if (host.Items.Count == 0) Filter();
        }
    }

    /// <summary>Pictures with a title and a star, in rows. Only what is on screen gets loaded and drawn.</summary>
    class Cards : ScrollableControl
    {
        readonly IGalleryHost host;
        readonly GalleryLook c;
        readonly float k;
        readonly bool scrolls;
        readonly ToolTip tip = new ToolTip();
        readonly Action<Image> redraw;
        List<Item> list = new List<Item>();
        List<string> captions;
        int focus = -1, hover = -1;
        bool overStar;
        public string Message = "";

        public Cards(IGalleryHost host, GalleryLook c, float k, bool scrolls)
        {
            this.host = host; this.c = c; this.k = k; this.scrolls = scrolls;
            redraw = _ => { if (!IsDisposed) Invalidate(); };
            BackColor = c.Back; ForeColor = c.Ink;
            AutoScroll = scrolls;
            TabStop = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        }

        public void Show(List<Item> items, List<string> names)
        {
            string keep = focus >= 0 && focus < list.Count ? list[focus].Slug : null;
            list = items; captions = names;
            focus = keep == null ? -1 : list.FindIndex(i => i.Slug == keep);
            if (hover >= list.Count) hover = -1;
            Fit();
            Invalidate();
        }

        int M { get { return (int)(16 * k); } }
        int Cols { get { return scrolls ? Math.Max(1, (ClientSize.Width - M) / (int)(236 * k)) : 3; } }
        int CellW { get { return scrolls ? (ClientSize.Width - M) / Cols : Math.Min((int)(290 * k), (ClientSize.Width - M) / 3); } }
        int PicW { get { return CellW - M; } }
        int PicH { get { return (int)(PicW / c.Shape); } }
        int LineH { get { return (int)(19 * k); } }
        int CaptionH { get { return scrolls ? 0 : LineH; } }
        public int RowHeight { get { return CaptionH + PicH + (int)(32 * k); } }
        int StarW { get { return (int)(28 * k); } }

        void Fit() { if (scrolls) AutoScrollMinSize = new Size(0, (list.Count + Cols - 1) / Cols * (RowHeight + M / 2) + M / 2); }

        protected override void OnResize(EventArgs e) { base.OnResize(e); if (list != null) Fit(); }
        protected override void OnScroll(ScrollEventArgs e) { base.OnScroll(e); Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); if (focus < 0 && list.Count > 0) focus = 0; Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        Rectangle Picture(int i)
        {
            return new Rectangle(M + i % Cols * CellW, i / Cols * (RowHeight + M / 2) + CaptionH + (scrolls ? AutoScrollPosition.Y + (int)(3 * k) : 0), PicW, PicH);
        }

        Rectangle Star(int i)
        {
            var p = Picture(i);
            return new Rectangle(p.Right - StarW, p.Bottom + (int)(3 * k), StarW, (int)(26 * k));
        }

        int First { get { return scrolls ? Math.Max(0, -AutoScrollPosition.Y / (RowHeight + M / 2)) * Cols : 0; } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(c.Back);
            if (list.Count == 0)
            {
                TextRenderer.DrawText(g, Message, Font, ClientRectangle, c.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            string now = host.NowItem == null ? null : host.NowItem.Slug;
            using (var bold = new Font(Font, FontStyle.Bold))
            using (var star = new Font(Font.FontFamily, Font.SizeInPoints + 3))
                for (int i = First; i < list.Count && Picture(i).Top < ClientSize.Height; i++) Draw(g, i, now, bold, star);
        }

        void Draw(Graphics g, int i, string now, Font bold, Font star)
        {
            const TextFormatFlags left = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter;
            var it = list[i];
            var p = Picture(i);
            if (captions != null) TextRenderer.DrawText(g, captions[i], Font, new Rectangle(p.X, p.Y - LineH - (int)(2 * k), p.Width, LineH), c.Muted, left);

            bool lit = i == hover && !overStar || i == focus && Focused;
            int t = (int)Math.Max(2, 3 * k);
            var f = p;
            if (c.Framed)
            {
                using (var b = new SolidBrush(it.Slug == now || lit ? c.Accent : c.Frame)) g.FillRectangle(b, f);
                f.Inflate(-t, -t);
                using (var b = new SolidBrush(c.Mat)) g.FillRectangle(b, f);
                f.Inflate(-2 * t, -2 * t);
            }
            var img = host.Thumb(it, redraw);
            if (img == null) using (var b = new SolidBrush(c.Field)) g.FillRectangle(b, f);
            else
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(img, f);
                g.PixelOffsetMode = PixelOffsetMode.Default;
            }
            if (!c.Framed && (it.Slug == now || lit))
                using (var pen = new Pen(c.Accent, t)) g.DrawRectangle(pen, p.X + t / 2, p.Y + t / 2, p.Width - t, p.Height - t);

            var s = Star(i);
            TextRenderer.DrawText(g, it.Title, it.Slug == now ? bold : Font, new Rectangle(p.X, s.Y, p.Width - StarW, s.Height), c.Ink, left);
            bool on = host.IsFav(it.Slug);
            TextRenderer.DrawText(g, on ? "★" : "☆", star, s, on || i == hover && overStar ? c.Accent : c.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        int Hit(Point at, out bool star)
        {
            star = false;
            for (int i = First; i < list.Count; i++)
            {
                var p = Picture(i);
                if (p.Top > ClientSize.Height) break;
                if (Star(i).Contains(at)) { star = true; return i; }
                if (p.Contains(at)) return i;
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool s;
            int i = Hit(e.Location, out s);
            if (i == hover && s == overStar) return;
            hover = i; overStar = s;
            Cursor = i >= 0 ? Cursors.Hand : Cursors.Default;
            tip.SetToolTip(this, i < 0 ? "" : s ? "Favourite" : "Use “" + list[i].Title + "”");
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            Focus();
            bool star;
            int i = Hit(e.Location, out star);
            if (i < 0) return;
            focus = i;
            var it = list[i];
            if (e.Button == MouseButtons.Right) More(it, e.Location);
            else if (e.Button != MouseButtons.Left) return;
            else if (star) host.SetFav(it, !host.IsFav(it.Slug));
            else host.Use(it);
        }

        void More(Item it, Point at)
        {
            var m = new ContextMenuStrip();
            m.Items.Add("Use as wallpaper", null, (o, e) => host.Use(it));
            m.Items.Add(host.IsFav(it.Slug) ? "Remove from favourites" : "Add to favourites", null, (o, e) => host.SetFav(it, !host.IsFav(it.Slug)));
            host.Extras(it, m);
            m.Show(this, at);
        }

        protected override bool IsInputKey(Keys key)
        {
            return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || key == Keys.Enter || base.IsInputKey(key);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (list.Count == 0) return;
            int page = Math.Max(1, ClientSize.Height / RowHeight) * Cols;
            int d = e.KeyCode == Keys.Left ? -1 : e.KeyCode == Keys.Right ? 1 : e.KeyCode == Keys.Up ? -Cols : e.KeyCode == Keys.Down ? Cols
                : e.KeyCode == Keys.PageUp ? -page : e.KeyCode == Keys.PageDown ? page : 0;
            if (d != 0) { focus = Math.Max(0, Math.Min(list.Count - 1, focus + d)); Reveal(); }
            else if (focus < 0) return;
            else if (e.KeyCode == Keys.Enter) host.Use(list[focus]);
            else if (e.KeyCode == Keys.Space) host.SetFav(list[focus], !host.IsFav(list[focus].Slug));
            else if (e.KeyCode == Keys.Apps) More(list[focus], Picture(focus).Location);
            else return;
            e.Handled = true;
        }

        void Reveal()
        {
            if (scrolls)
            {
                var p = Picture(focus);
                int bottom = p.Top + RowHeight, y = -AutoScrollPosition.Y;
                if (p.Top < 0) AutoScrollPosition = new Point(0, y + p.Top - M / 2);
                else if (bottom > ClientSize.Height) AutoScrollPosition = new Point(0, y + bottom - ClientSize.Height);
            }
            Invalidate();
        }
    }
}
