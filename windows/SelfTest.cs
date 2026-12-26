/*
 * Vladstudio Wallpapers – a tray app for Windows (unofficial).
 * Copyright (C) 2026 Jon Solberg. Licensed under the GNU GPL v3 (see LICENSE).
 */
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace JonSolberg.Vladstudio
{
    /// <summary>Run by the build with --selftest against tests/mock_site.py: signs in through the real window and downloads a picture.</summary>
    static class SelfTest
    {
        class Host : IGalleryHost
        {
            public bool Dark;
            public string GalleryTitle { get { return "Test"; } }
            public string GalleryHint { get { return Items.Count + " wallpapers · your screen 1920×1080 gets 1920×1080 · click one to use it"; } }
            public string GalleryButton { get { return null; } }
            public void GalleryButtonClicked() { }
            public GalleryLook Look
            {
                get
                {
                    Func<int, Color> c = GalleryLook.Rgb;
                    return Dark
                        ? new GalleryLook { Back = c(0x191b1a), Ink = c(0xebe8df), Muted = c(0xa3a89f), Accent = c(0xd9a441), Field = c(0x2a2d2b), Frame = c(0x0c0c0b), Mat = c(0x34372f), Framed = true, Shape = 1.6 }
                        : new GalleryLook { Back = c(0xe9e6de), Ink = c(0x1d211f), Muted = c(0x5c625d), Accent = c(0x1f7a5c), Field = c(0xf8f6f1), Frame = c(0x2a2622), Mat = c(0xfbfaf6), Framed = true, Shape = 1.6 };
                }
            }
            public string[][] GalleryViews { get { return new[] { new[] { "All wallpapers", "all" } }; } }
            public bool InView(Item it, string key) { return true; }
            public void Search(string q, Action<HashSet<string>> done) { done(null); }
            public List<Item> Items { get; set; }
            public Item NowItem { get { return Items[1]; } }
            public Item PreviousItem { get { return Items[7]; } }
            public Item NextItem { get { return Items[12]; } }
            public bool IsFav(string s) { return s == "pic_2"; }
            public Image Thumb(Item it, Action<Image> ready)
            {
                int n = Math.Abs(it.Slug.GetHashCode() % 100000);
                var b = new Bitmap(480, 300);
                using (var g = Graphics.FromImage(b)) g.Clear(Color.FromArgb(90 + n % 120, 90 + n / 7 % 120, 90 + n / 31 % 120));
                return b;
            }
            public string Did = "";
            public void Use(Item it) { Did += "used " + it.Slug + "\r\n"; }
            public void GoNext() { Did += "next\r\n"; }
            public void SetFav(Item it, bool on) { Did += "favourite " + it.Slug + " " + on + "\r\n"; }
            public void Extras(Item it, ContextMenuStrip m) { }
        }

        public static int Run(string root, string dir)
        {
            string log = "";
            int bad = 0;
            Action<bool, string> check = (ok, what) => { log += (ok ? "ok    " : "FAIL  ") + what + "\r\n"; if (!ok) bad++; };
            try
            {
                Directory.CreateDirectory(dir);
                string cookies = Path.Combine(dir, "selftest.dat");
                File.Delete(cookies);
                var site = new Site(root, "test", cookies);
                var list = site.Update(new List<Item>(), true, 1);
                check(list.Count == 60 && list[3].Title == "Tom & Jerry's no. 3" && list.Count(i => i.Free) == 6, "list of wallpapers");
                check(site.Update(list.Skip(30).ToList(), false, 5).Count(i => i.Time == 5) == 30, "only what is new");
                check(site.Plan() == null, "signed out");
                try { site.Picture("pic_1", "1920x1080"); check(false, "download refused when signed out"); }
                catch (SignedOutException) { check(true, "download refused when signed out"); }
                check(Site.BestSize(1920, 1200) == "2560x1600" && Site.BestSize(2560, 1440) == "3840x2160" && Site.BestSize(3440, 1440) == "3440x1440", "picture sizes");

                foreach (bool dark in new[] { false, true })
                    {
                    var host = new Host { Items = list, Dark = dark };
                    using (var g = new GalleryForm(host))
                    {
                        g.Show();
                        Application.DoEvents();
                        if (Environment.GetCommandLineArgs().Contains("--galleryonly"))   // time to look at it
                            for (var until = DateTime.Now.AddSeconds(6); DateTime.Now < until; System.Threading.Thread.Sleep(20)) Application.DoEvents();
                        using (var b = new Bitmap(g.Width, g.Height)) { g.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); b.Save(Path.Combine(dir, dark ? "gallery-dark.png" : "gallery.png")); }
                    }
                    log += host.Did;
                }
                check(true, "gallery window");
                if (Environment.GetCommandLineArgs().Contains("--galleryonly")) { File.WriteAllText(Path.Combine(dir, "selftest.txt"), log); return bad; }

                bool done = false;
                var f = new SignInForm(site, Path.Combine(dir, "webview-test"), () => done = true);
                f.Show();
                for (var until = DateTime.Now.AddSeconds(60); !done && !f.IsDisposed && DateTime.Now < until; System.Threading.Thread.Sleep(20)) Application.DoEvents();
                check(done, "sign-in window " + f.Problem);
                check(new Site(root, "test", cookies).Plan() == "Premium", "session kept after a restart");
                foreach (var z in new[] { "1920x1080", "2560x1600" })
                    using (var i = Image.FromStream(new MemoryStream(site.Picture("pic_1", z)))) check(i.Width + "x" + i.Height == z, "picture in " + z);
                site.SignOut();
            }
            catch (Exception e) { check(false, e.ToString()); }
            File.WriteAllText(Path.Combine(dir, "selftest.txt"), log);
            return bad;
        }
    }
}
