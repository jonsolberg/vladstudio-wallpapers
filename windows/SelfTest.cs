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
            public List<Item> Items { get; set; }
            public string Current { get { return "pic_1"; } }
            public bool IsFav(string s) { return s == "pic_2"; }
            public bool IsHidden(string s) { return s == "pic_4"; }
            public bool SignedIn { get { return true; } }
            public bool Premium { get { return true; } }
            public Image Thumb(Item it, Action ready)
            {
                int n = Math.Abs(it.Slug.GetHashCode());
                var b = new Bitmap(480, 300);
                using (var g = Graphics.FromImage(b)) g.Clear(Color.FromArgb(90 + n % 120, 90 + n / 7 % 120, 90 + n / 31 % 120));
                return b;
            }
            public void Use(Item it) { } public void ToggleFav(Item it) { } public void ToggleHidden(Item it) { }
            public void SaveCopy(Item it) { } public void OpenPage(Item it) { } public void SignIn() { }
            public void Search(string q, Action<HashSet<string>> done) { done(null); }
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

                using (var g = new GalleryForm(new Host { Items = list }, false))
                {
                    g.Show();
                    Application.DoEvents();
                    using (var b = new Bitmap(g.Width, g.Height)) { g.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); b.Save(Path.Combine(dir, "gallery.png")); }
                    check(true, "gallery window");
                }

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
