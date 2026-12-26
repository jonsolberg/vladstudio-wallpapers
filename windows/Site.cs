/*
 * Vladstudio Wallpapers – a tray app for Windows (unofficial).
 * Copyright (C) 2026 Jon Solberg. Licensed under the GNU GPL v3 (see LICENSE).
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace JonSolberg.Vladstudio
{
    public class SignedOutException : Exception { public SignedOutException() : base("Sign in to vlad.studio first") { } }
    public class NotIncludedException : Exception { public NotIncludedException() : base("This one needs a premium account") { } }

    /// <summary>One wallpaper on the site.</summary>
    public class Item
    {
        public string Slug { get; set; }
        public string Title { get; set; }
        public bool Free { get; set; }
        public long Time { get; set; }   // when the app first saw it; 0 for those that were there from the start
    }

    public class SizeOption
    {
        public int W, H;
        public string Name;
        public string Key { get { return W + "x" + H; } }
        public SizeOption(int w, int h, string name) { W = w; H = h; Name = name; }
    }

    /// <summary>Everything that knows how vlad.studio works.</summary>
    public class Site
    {
        public const string Home = "https://vlad.studio";
        public static readonly SizeOption[] Sizes = {
            new SizeOption(1920, 1080, "16:9 Full HD"), new SizeOption(3840, 2160, "16:9 4K UHD"), new SizeOption(7680, 4320, "16:9 8K UHD"),
            new SizeOption(2560, 1600, "16:10 Retina"), new SizeOption(3840, 2400, "16:10 4K+"), new SizeOption(8000, 5000, "16:10 Max 8K"),
            new SizeOption(2560, 1080, "21:9 Ultrawide"), new SizeOption(3440, 1440, "21:9 WQHD"), new SizeOption(5120, 2160, "21:9 5K2K"),
            new SizeOption(1600, 1200, "4:3 UXGA"), new SizeOption(2048, 1536, "4:3 QXGA"), new SizeOption(4096, 3072, "4:3 4K") };

        readonly string root, agent, cookieFile;
        CookieContainer jar = new CookieContainer();
        readonly object net = new object();   // one conversation at a time: the picture size is part of the session

        public string Root { get { return root; } }

        public Site(string root, string agent, string cookieFile)
        {
            this.root = root; this.agent = agent; this.cookieFile = cookieFile;
            LoadCookies();
        }

        public static string Thumb(string slug) { return "https://files.vlad.studio/joy/" + slug + "/preview/1280x800.jpg"; }

        /// <summary>The closest shape first, then the smallest one that is at least as wide as the screen.</summary>
        public static string BestSize(int sw, int sh)
        {
            double want = Math.Log((double)Math.Max(sw, sh) / Math.Max(1, Math.Min(sw, sh)));
            double near = Sizes.Min(z => Math.Abs(Math.Log((double)z.W / z.H) - want));
            var same = Sizes.Where(z => Math.Abs(Math.Log((double)z.W / z.H) - want) - near < .02).OrderBy(z => z.W).ToList();
            return (same.FirstOrDefault(z => z.W >= Math.Max(sw, sh)) ?? same.Last()).Key;
        }

        // ------------------------------------------------------------------ the list

        static readonly Regex Link = new Regex("href\\s*=\\s*[\"']?(?:https?://[^/\"'\\s>]+)?/wallpaper/([A-Za-z0-9_.\\-]+)(?=[\"'\\s>?#])");

        public static List<Item> Parse(string html, out int pages)
        {
            var tiles = new List<Item>();
            var other = new List<Item>();
            foreach (Match m in Link.Matches(html))
            {
                int from = Math.Max(0, html.LastIndexOf("<a", m.Index, StringComparison.Ordinal));
                int to = html.IndexOf("</a>", m.Index, StringComparison.Ordinal);
                string a = html.Substring(from, (to < 0 ? Math.Min(html.Length, m.Index + 2000) : to) - from);
                var p = Regex.Match(a, "preview\\s+([^\"<>]+)");
                string slug = m.Groups[1].Value, title = p.Success ? Text(p.Groups[1].Value) : "";
                if (title.Length == 0) title = Pretty(slug);
                // Links in visitors' comments have no preview picture, so they don't count as part of the list.
                (p.Success ? tiles : other).Add(new Item { Slug = slug, Title = title });
            }
            var n = Regex.Match(Text(html), @"Page\s+\d+\s+of\s+(\d+)");
            pages = n.Success ? int.Parse(n.Groups[1].Value) : 1;
            return (tiles.Count > 0 ? tiles : other).GroupBy(i => i.Slug).Select(g => g.First()).ToList();
        }

        static string Pretty(string slug)
        {
            string t = slug.Replace('_', ' ').Replace('-', ' ').Trim();
            return t.Length == 0 ? slug : char.ToUpper(t[0]) + t.Substring(1);
        }

        static string Text(string html)
        {
            return Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]*>", " ")), @"\s+", " ").Trim();
        }

        List<Item> Page(string filter, int n, out int pages)
        {
            return Parse(Html("/wallpapers/1/169-Full-HD?filter=" + Uri.EscapeDataString(filter) + "&page=" + n), out pages);
        }

        /// <summary>All pages for a tag, search word or one of the site's own filters (free, favorites, best).</summary>
        public List<Item> All(string filter, int maxPages, Action<int, int> progress = null)
        {
            lock (net)
            {
                var all = new List<Item>();
                int pages = 1;
                for (int n = 1; n <= Math.Min(pages, maxPages); n++)
                {
                    if (n > 1) Thread.Sleep(200);   // go easy on the site
                    int p;
                    all.AddRange(Page(filter, n, out p));
                    pages = Math.Max(pages, p);
                    if (progress != null) progress(n, Math.Min(pages, maxPages));
                }
                return all.GroupBy(i => i.Slug).Select(g => g.First()).ToList();
            }
        }

        /// <summary>Brings a list up to date, newest first: all of it, or only the pages with something new.</summary>
        public List<Item> Update(List<Item> old, bool full, long now, Action<int, int> progress = null)
        {
            lock (net)
            {
                var known = old.ToDictionary(i => i.Slug);
                if (old.Count == 0 || full)
                {
                    var all = All("", 100, progress);
                    if (all.Count == 0) throw new Exception("the site’s page looks different than expected");
                    var free = new HashSet<string>(All("free", 10).Select(i => i.Slug));
                    foreach (var i in all)
                    {
                        i.Free = free.Contains(i.Slug);
                        i.Time = known.ContainsKey(i.Slug) ? known[i.Slug].Time : old.Count == 0 ? 0 : now;
                    }
                    return all;
                }
                var added = new List<Item>();
                int pages = 1;
                for (int n = 1; n <= pages; n++)
                {
                    if (n > 1) Thread.Sleep(200);
                    var p = Page("", n, out pages);
                    if (p.Count == 0) throw new Exception("the site’s page looks different than expected");
                    added.AddRange(p.Where(i => !known.ContainsKey(i.Slug)));
                    if (p.Any(i => known.ContainsKey(i.Slug))) break;
                }
                foreach (var i in added) i.Time = now;
                return added.GroupBy(i => i.Slug).Select(g => g.First()).Concat(old).ToList();
            }
        }

        // ------------------------------------------------------------------ account and pictures

        /// <summary>The account's plan, for example "Premium", or null when signed out.</summary>
        public string Plan()
        {
            lock (net)
            {
                string h = Html("/account");
                if (!SignedIn(h)) return null;
                var m = Regex.Match(Text(h), "Your plan:\\s*([A-Za-z]+)");
                return m.Success ? m.Groups[1].Value : "Free";
            }
        }

        static bool SignedIn(string html) { return html.Contains("Sign out") || html.Contains("/account\"") || html.Contains("/account'"); }

        /// <summary>The full picture. The site remembers the chosen size in the session, so it is set just before downloading.</summary>
        public byte[] Picture(string slug, string size)
        {
            lock (net)
            {
                var z = Sizes.FirstOrDefault(x => x.Key == size) ?? Sizes[0];
                string page = Html("/change-size/1?redirect=" + Uri.EscapeDataString("/wallpaper/" + slug) + "&m=" + Uri.EscapeDataString(z.Name)
                    + "&w=" + z.W + "&h=" + z.H + "&t=1");
                byte[] b = Get(root + "/wallpaper-image/" + slug);
                if (IsPicture(b)) return b;
                if (!SignedIn(page)) throw new SignedOutException();
                throw new NotIncludedException();
            }
        }

        public static bool IsPicture(byte[] b)
        {
            return b.Length > 1000 && ((b[0] == 0xFF && b[1] == 0xD8) || (b[0] == 0x89 && b[1] == 'P'));
        }

        /// <summary>The small public preview, for the gallery.</summary>
        public byte[] Preview(string slug) { return Get(Thumb(slug)); }

        // ------------------------------------------------------------------ network

        string Html(string path) { return Encoding.UTF8.GetString(Get(root + path)); }

        byte[] Get(string url)
        {
            var q = (HttpWebRequest)WebRequest.Create(url);
            q.UserAgent = agent;
            q.CookieContainer = jar;   // also keeps cookies set along redirects
            q.Timeout = 30000;
            q.ReadWriteTimeout = 60000;
            try
            {
                using (var r = (HttpWebResponse)q.GetResponse())
                using (var s = r.GetResponseStream())
                using (var o = new MemoryStream())
                {
                    s.CopyTo(o);
                    if (r.Cookies.Count > 0) SaveCookies();
                    return o.ToArray();
                }
            }
            catch (WebException e)
            {
                var r = e.Response as HttpWebResponse;
                if (r != null && r.StatusCode == HttpStatusCode.Unauthorized) throw new SignedOutException();
                throw;
            }
        }

        // ------------------------------------------------------------------ the session, encrypted for this Windows user

        public void SetCookies(IEnumerable<Cookie> cookies)
        {
            var j = new CookieContainer();
            foreach (var c in cookies) try { j.Add(c); } catch (CookieException) { }
            jar = j;
            SaveCookies();
        }

        public void SignOut()
        {
            jar = new CookieContainer();
            try { File.Delete(cookieFile); } catch { }
        }

        void SaveCookies()
        {
            try
            {
                var lines = jar.GetCookies(new Uri(root + "/")).Cast<Cookie>()
                    .Select(c => string.Join("\t", c.Name, c.Value, c.Domain, c.Path, c.Expires.Ticks.ToString(), c.Secure ? "1" : "0"));
                File.WriteAllBytes(cookieFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(string.Join("\n", lines)), null, DataProtectionScope.CurrentUser));
            }
            catch { }
        }

        void LoadCookies()
        {
            try
            {
                string t = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(cookieFile), null, DataProtectionScope.CurrentUser));
                foreach (var f in t.Split('\n').Select(l => l.Split('\t')).Where(f => f.Length == 6))
                {
                    var c = new Cookie(f[0], f[1], f[3], f[2]) { Secure = f[5] == "1" };
                    if (f[4] != "0") c.Expires = new DateTime(long.Parse(f[4]));
                    jar.Add(c);
                }
            }
            catch { }   // no session saved yet
        }
    }
}
