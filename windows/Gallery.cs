/*
 * Vladstudio Wallpapers – a tray app for Windows (unofficial).
 * Copyright (C) 2026 Jon Solberg. Licensed under the GNU GPL v3 (see LICENSE).
 */
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace JonSolberg.Vladstudio
{
    /// <summary>The colours of the picture wall, light or dark.</summary>
    class Palette
    {
        public Color Wall, Ink, Muted, Frame, Mat, Accent, OnAccent, Field;
        public static Palette For(bool dark)
        {
            return dark
                ? new Palette { Wall = C(0x191b1a), Ink = C(0xebe8df), Muted = C(0xa3a89f), Frame = C(0x0c0c0b), Mat = C(0x34372f), Accent = C(0xd9a441), OnAccent = C(0x1d1a12), Field = C(0x2a2d2b) }
                : new Palette { Wall = C(0xe9e6de), Ink = C(0x1d211f), Muted = C(0x5c625d), Frame = C(0x2a2622), Mat = C(0xfbfaf6), Accent = C(0x1f4d3f), OnAccent = C(0xf4f2ec), Field = C(0xf8f6f1) };
        }
        static Color C(int rgb) { return Color.FromArgb(255, Color.FromArgb(rgb)); }
    }

    /// <summary>What the gallery needs from the app.</summary>
    interface IGalleryHost
    {
        List<Item> Items { get; }
        string Current { get; }
        bool IsFav(string slug);
        bool IsHidden(string slug);
        bool SignedIn { get; }
        bool Premium { get; }
        Image Thumb(Item it, Action ready);
        void Use(Item it);
        void ToggleFav(Item it);
        void ToggleHidden(Item it);
        void SaveCopy(Item it);
        void OpenPage(Item it);
        void SignIn();
        void Search(string q, Action<HashSet<string>> done);
    }

    /// <summary>A window with all wallpapers hanging on a wall. Double-click one to use it.</summary>
    class GalleryForm : Form
    {
        static readonly string[][] Views = {
            new[] { "All wallpapers", "all" }, new[] { "My favourites", "favs" }, new[] { "Free", "free" }, new[] { "Skipped", "hidden" },
            new[] { "Most popular", "q:best" }, new[] { "Favourites on the site", "q:favorites" }, new[] { "Christmas", "q:christmas" }, new[] { "Love", "q:love" },
            new[] { "Abstract", "q:abstract" }, new[] { "Space", "q:space" }, new[] { "Halloween", "q:halloween" }, new[] { "Creatures", "q:creatures" },
            new[] { "Maps", "q:maps" }, new[] { "Music", "q:music" }, new[] { "Nature", "q:nature" }, new[] { "Books", "q:book" },
            new[] { "Houses", "q:house" }, new[] { "Trees", "q:tree" }, new[] { "Happy", "q:happy" }, new[] { "Sad", "q:sad" } };

        readonly IGalleryHost host;
        readonly Palette c;
        readonly Wall wall;
        readonly ComboBox view = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat };
        readonly TextBox find = new TextBox { BorderStyle = BorderStyle.FixedSingle };
        readonly Button search = new Button { Text = "Search", FlatStyle = FlatStyle.Flat }, use = new Button { Text = "Use as wallpaper", FlatStyle = FlatStyle.Flat };
        readonly Label status = new Label { AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        readonly Dictionary<string, HashSet<string>> found = new Dictionary<string, HashSet<string>>();
        string filter = "all";

        public GalleryForm(IGalleryHost host, bool dark)
        {
            this.host = host;
            c = Palette.For(dark);
            Text = "Vladstudio Wallpapers";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Font = new Font("Segoe UI", 9.75f);
            BackColor = c.Wall; ForeColor = c.Ink;
            StartPosition = FormStartPosition.CenterScreen;
            float k = Zoom();
            var area = Screen.PrimaryScreen.WorkingArea;
            ClientSize = new Size(Math.Min((int)(1080 * k), area.Width - 40), Math.Min((int)(740 * k), area.Height - 80));
            MinimumSize = new Size((int)(620 * k), (int)(420 * k));
            wall = new Wall(host, c, k) { Font = Font };
            wall.Chosen += Use;
            wall.Picked += ShowStatus;
            foreach (var v in Views) view.Items.Add(v[0]);
            view.SelectedIndex = 0;
            view.SelectedIndexChanged += (o, e) => { if (view.SelectedIndex >= 0) Pick(Views[view.SelectedIndex][1]); };
            find.KeyDown += (o, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Find(); } };
            search.Click += (o, e) => Find();
            use.Click += (o, e) => { if (!host.SignedIn) host.SignIn(); else if (wall.Selected != null) Use(wall.Selected); };
            foreach (var x in new Control[] { view, find }) { x.BackColor = c.Field; x.ForeColor = c.Ink; }
            search.ForeColor = c.Ink; search.FlatAppearance.BorderColor = c.Ink;
            use.BackColor = c.Accent; use.ForeColor = c.OnAccent; use.FlatAppearance.BorderSize = 0;
            view.AccessibleName = "Show"; find.AccessibleName = "Search wallpapers";
            Controls.AddRange(new Control[] { view, find, search, use, status, wall });
            Resize += (o, e) => Arrange();
            Arrange();
            Reload();
        }

        float Zoom()
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f;
        }

        void Arrange()
        {
            float k = Zoom();
            int m = (int)(18 * k), h = view.Height, y = (int)(14 * k), b = (int)(34 * k);
            view.SetBounds(m, y, (int)(210 * k), h);
            int sw = (int)(84 * k);
            search.SetBounds(ClientSize.Width - m - sw, y, sw, h);
            int fw = Math.Min((int)(280 * k), search.Left - view.Right - m - (int)(8 * k));
            find.SetBounds(search.Left - (int)(8 * k) - fw, y, fw, h);
            int uw = (int)(150 * k), foot = b + (int)(20 * k);
            use.SetBounds(ClientSize.Width - m - uw, ClientSize.Height - foot + (int)(10 * k), uw, b);
            status.SetBounds(m, use.Top, use.Left - 2 * m, b);
            wall.SetBounds(0, y + h + (int)(12 * k), ClientSize.Width, ClientSize.Height - foot - y - h - (int)(12 * k));
        }

        void Find()
        {
            string q = find.Text.Trim().ToLowerInvariant();
            view.SelectedIndex = -1;
            if (q.Length == 0) view.SelectedIndex = 0; else Pick("q:" + q);
        }

        void Pick(string f)
        {
            filter = f;
            if (f.StartsWith("q:") && !found.ContainsKey(f))
            {
                wall.Message = "Searching vlad.studio…";
                wall.Show(new List<Item>());
                host.Search(f.Substring(2), r => { if (IsDisposed) return; if (r != null) found[f] = r; if (filter == f) Reload(); });
                return;
            }
            Reload();
        }

        /// <summary>Shows the list again after something changed.</summary>
        public void Reload()
        {
            IEnumerable<Item> list = host.Items;
            if (filter == "favs") list = list.Where(i => host.IsFav(i.Slug));
            else if (filter == "free") list = list.Where(i => i.Free);
            else if (filter == "hidden") list = list.Where(i => host.IsHidden(i.Slug));
            else if (filter.StartsWith("q:"))
            {
                string q = filter.Substring(2);
                bool tag = Views.Any(v => v[1] == filter);
                HashSet<string> r;
                found.TryGetValue(filter, out r);
                list = list.Where(i => (r != null && r.Contains(i.Slug)) || (!tag && i.Title.ToLowerInvariant().Contains(q)));
            }
            wall.Message = host.Items.Count == 0 ? "Fetching the list of wallpapers…" : filter == "favs" ? "Right-click a wallpaper to make it a favourite." : "Nothing here.";
            wall.Show(list.ToList());
            use.Text = host.SignedIn ? "Use as wallpaper" : "Sign in…";
            ShowStatus();
        }

        public void Progress(int n, int of)
        {
            if (host.Items.Count > 0) return;
            wall.Message = "Fetching the list of wallpapers… page " + n + " of " + of;
            wall.Invalidate();
        }

        void ShowStatus()
        {
            var it = wall.Selected;
            use.Enabled = !host.SignedIn || it != null;
            status.ForeColor = c.Muted;
            status.Text = !host.SignedIn ? "Sign in to vlad.studio to download wallpapers. Artwork © Vlad Gerasimov"
                : it != null ? it.Title + "  © Vlad Gerasimov" + (!host.Premium && !it.Free ? "  (premium)" : "")
                : wall.Count + " wallpapers. Double-click one to use it.";
        }

        void Use(Item it) { if (host.SignedIn) host.Use(it); else host.SignIn(); }
    }

    /// <summary>The scrolling wall itself: only what is on screen gets loaded and drawn.</summary>
    class Wall : ScrollableControl
    {
        readonly IGalleryHost host;
        readonly Palette c;
        readonly float k;
        List<Item> list = new List<Item>();
        int sel = -1;
        public string Message = "";
        public event Action<Item> Chosen;
        public event Action Picked;
        public Item Selected { get { return sel >= 0 && sel < list.Count ? list[sel] : null; } }
        public int Count { get { return list.Count; } }

        public Wall(IGalleryHost host, Palette c, float k)
        {
            this.host = host; this.c = c; this.k = k;
            BackColor = c.Wall; ForeColor = c.Ink;
            AutoScroll = true;
            TabStop = true;
            AccessibleName = "Wallpapers";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        }

        public void Show(List<Item> items)
        {
            string keep = Selected == null ? null : Selected.Slug;
            list = items;
            sel = keep == null ? -1 : list.FindIndex(i => i.Slug == keep);
            Fit();
            Invalidate();
        }

        int M { get { return (int)(18 * k); } }
        int Cols { get { return Math.Max(1, (ClientSize.Width - M) / (int)(236 * k)); } }
        int CellW { get { return (ClientSize.Width - M) / Cols; } }
        int PicW { get { return CellW - M; } }
        int PicH { get { return PicW * 10 / 16; } }
        int CellH { get { return PicH + (int)(54 * k); } }

        void Fit() { AutoScrollMinSize = new Size(0, (list.Count + Cols - 1) / Cols * CellH + M); }

        protected override void OnResize(EventArgs e) { base.OnResize(e); if (list != null) Fit(); }
        protected override void OnScroll(ScrollEventArgs e) { base.OnScroll(e); Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Invalidate(); }

        Rectangle Cell(int i)
        {
            return new Rectangle(M + i % Cols * CellW, (int)(6 * k) + i / Cols * CellH + AutoScrollPosition.Y, PicW, CellH);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(c.Wall);
            if (list.Count == 0)
            {
                TextRenderer.DrawText(g, Message, Font, ClientRectangle, c.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            int first = Math.Max(0, (-AutoScrollPosition.Y / CellH) * Cols), last = Math.Min(list.Count, first + (ClientSize.Height / CellH + 2) * Cols);
            using (var small = new Font(Font.FontFamily, Font.SizeInPoints - 1f))
            using (var bold = new Font(Font, FontStyle.Bold))
                for (int i = first; i < last; i++) Draw(g, i, small, bold);
        }

        void Draw(Graphics g, int i, Font small, Font bold)
        {
            var it = list[i];
            var r = Cell(i);
            var f = new Rectangle(r.X, r.Y, PicW, PicH);
            int t = (int)Math.Max(3, 3 * k), mat = (int)(7 * k);
            using (var sh = new SolidBrush(Color.FromArgb(60, 0, 0, 0))) g.FillRectangle(sh, f.X + t, f.Bottom, f.Width - 2 * t, t);
            using (var b = new SolidBrush(i == sel ? c.Accent : c.Frame)) g.FillRectangle(b, f);
            f.Inflate(-t, -t);
            using (var b = new SolidBrush(c.Mat)) g.FillRectangle(b, f);
            f.Inflate(-mat, -mat);
            var img = host.Thumb(it, Invalidate);
            if (img != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(img, f);
                if (host.IsHidden(it.Slug)) using (var v = new SolidBrush(Color.FromArgb(170, c.Mat))) g.FillRectangle(v, f);
            }
            int y = r.Y + PicH + t + (int)(4 * k), h = (int)(18 * k);
            const TextFormatFlags tf = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            TextRenderer.DrawText(g, it.Title, bold, new Rectangle(r.X, y, PicW, h), c.Ink, tf);
            var notes = new List<string>();
            if (it.Slug == host.Current) notes.Add("On your screen");
            if (host.IsFav(it.Slug)) notes.Add("★ Favourite");
            if (host.IsHidden(it.Slug)) notes.Add("Skipped");
            TextRenderer.DrawText(g, string.Join(", ", notes), small, new Rectangle(r.X, y + h, PicW, h), c.Muted, tf);
        }

        int Hit(Point p)
        {
            for (int i = Math.Max(0, (-AutoScrollPosition.Y / CellH) * Cols); i < list.Count; i++)
            {
                var r = Cell(i);
                if (r.Y > ClientSize.Height) break;
                if (r.Contains(p)) return i;
            }
            return -1;
        }

        void Select(int i)
        {
            sel = i;
            if (i >= 0)
            {
                var r = Cell(i);
                if (r.Top < 0) AutoScrollPosition = new Point(0, -AutoScrollPosition.Y + r.Top - M / 2);
                else if (r.Bottom > ClientSize.Height) AutoScrollPosition = new Point(0, -AutoScrollPosition.Y + r.Bottom - ClientSize.Height);
            }
            Invalidate();
            if (Picked != null) Picked();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            Select(Hit(e.Location));
            if (e.Button == MouseButtons.Right && Selected != null) Menu(Selected).Show(this, e.Location);
            base.OnMouseDown(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Selected != null && Chosen != null) Chosen(Selected);
        }

        protected override bool IsInputKey(Keys key)
        {
            return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || key == Keys.Enter || base.IsInputKey(key);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            int rows = Math.Max(1, ClientSize.Height / CellH) * Cols;
            int d = e.KeyCode == Keys.Left ? -1 : e.KeyCode == Keys.Right ? 1 : e.KeyCode == Keys.Up ? -Cols : e.KeyCode == Keys.Down ? Cols
                : e.KeyCode == Keys.PageUp ? -rows : e.KeyCode == Keys.PageDown ? rows : 0;
            if (d != 0 && list.Count > 0) Select(Math.Max(0, Math.Min(list.Count - 1, sel < 0 ? 0 : sel + d)));
            else if (e.KeyCode == Keys.Enter && Selected != null && Chosen != null) Chosen(Selected);
            else if (e.KeyCode == Keys.Apps && Selected != null) Menu(Selected).Show(this, Cell(sel).Location);
            else { base.OnKeyDown(e); return; }
            e.Handled = true;
        }

        ContextMenuStrip Menu(Item it)
        {
            var m = new ContextMenuStrip();
            m.Items.Add("Use as wallpaper", null, (o, e) => Chosen(it));
            m.Items.Add(host.IsFav(it.Slug) ? "Remove from favourites" : "Add to favourites", null, (o, e) => host.ToggleFav(it));
            m.Items.Add(host.IsHidden(it.Slug) ? "Use in rotation again" : "Skip in rotation", null, (o, e) => host.ToggleHidden(it));
            m.Items.Add("Save a copy to Pictures", null, (o, e) => host.SaveCopy(it));
            m.Items.Add("See it on vlad.studio", null, (o, e) => host.OpenPage(it));
            return m;
        }
    }
}
