/*
 * Vladstudio Wallpapers – a tray app for Windows (unofficial).
 * Copyright (C) 2026 Jon Solberg. Licensed under the GNU GPL v3 (see LICENSE).
 *
 * Sits in the notification area and changes the desktop and/or lock screen picture to wallpapers from vlad.studio,
 * downloaded with the user's own account. Click the icon for the next one; right-click for the menu.
 * The first run installs it for the current user (Programs folder, Start menu, Settings › Apps); --portable skips that.
 * Build: see build.sh (Mono mcs) – the result is a single .exe for .NET Framework 4.x, which every Windows 10/11 has.
 */
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Vladstudio Wallpapers")]
[assembly: AssemblyProduct("Vladstudio Wallpapers")]
[assembly: AssemblyCopyright("Copyright (C) 2026 Jon Solberg – GNU GPL v3")]
[assembly: AssemblyVersion("1.3.0.0")]
[assembly: AssemblyFileVersion("1.3.0.0")]

namespace JonSolberg.Vladstudio
{
    /// <summary>Everything that is saved between runs.</summary>
    public class Settings
    {
        public string mode { get; set; }        // off, hours, daily, weekly, new
        public int hours { get; set; }
        public int hour { get; set; }
        public int weekday { get; set; }        // 0 = Monday … 6 = Sunday
        public string order { get; set; }       // random, order
        public bool newFirst { get; set; }
        public bool favOnly { get; set; }
        public string size { get; set; }        // auto or e.g. 2560x1600
        public bool notify { get; set; }
        public string target { get; set; }      // where the wallpaper goes: desktop, lock or both
        public string current { get; set; }
        public long lastChange { get; set; }
        public string plan { get; set; }        // the account's plan, empty when signed out
        public long full { get; set; }          // when the whole list was last read
        public List<string> favs { get; set; }
        public List<string> hidden { get; set; }
        public List<string> done { get; set; }  // used in this round of shuffling
        public List<string> ever { get; set; }  // ever shown
        public List<string> history { get; set; }

        public Settings()
        {
            mode = "daily"; hours = 3; hour = 7; weekday = 0; order = "random"; newFirst = true; size = "auto"; notify = true; plan = ""; target = "desktop";
            current = ""; favs = new List<string>(); hidden = new List<string>(); done = new List<string>();
            ever = new List<string>(); history = new List<string>();
        }
    }

    static class Native
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SystemParametersInfo(int action, int param, string value, int flags);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        public const int SPI_SETDESKWALLPAPER = 20, SPIF_UPDATEINIFILE = 1, SPIF_SENDCHANGE = 2;
    }

    class App : ApplicationContext, IGalleryHost
    {
        public const string Version = "1.3";
        const string Kofi = "https://ko-fi.com/jonsolberg";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "vladstudio-wallpapers";
        static readonly string[] Weekdays = { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" };

        static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "vladstudio-wallpapers");
        static readonly string SettingsPath = Path.Combine(Dir, "settings.json");
        static readonly string ListPath = Path.Combine(Dir, "list.json");
        static readonly string PicDir = Path.Combine(Dir, "pictures");
        static readonly string ThumbDir = Path.Combine(Dir, "thumbs");

        /// <summary>The real site, or a local stand-in when testing (see tests/).</summary>
        static string Root
        {
            get
            {
                string t = Environment.GetEnvironmentVariable("VLADSTUDIO_TEST_SITE") ?? "";
                return t.StartsWith("http://127.0.0.1:") ? t : Site.Home;
            }
        }

        readonly Site site = new Site(Root, "vladstudio-wallpapers/" + Version + " (Windows; +https://github.com/jonsolberg/vladstudio-wallpapers)", Path.Combine(Dir, "session.dat"));
        GalleryForm gallery;
        SignInForm signIn;
        Action balloonClick;
        readonly NotifyIcon tray;
        readonly SynchronizationContext ui;
        readonly System.Windows.Forms.Timer timer;
        Settings s;
        List<Item> items = new List<Item>();
        Item upcoming;
        bool busy;
        DateTime lastCheck = DateTime.MinValue;
        ThumbStore thumbs;

        public App()
        {
            Directory.CreateDirectory(PicDir);
            Directory.CreateDirectory(ThumbDir);
            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            s = LoadSettings();
            thumbs = new ThumbStore(ThumbDir, 1.6, i => site.Preview(i.Slug), (work, done, err) => Bg(work, done, err));
            items = LoadList();
            tray = new NotifyIcon {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath),
                Text = "Vladstudio Wallpapers",
                Visible = true
            };
            // left click = next wallpaper, right click = menu
            tray.MouseUp += (o, e) => {
                if (e.Button == MouseButtons.Left || e.Button == MouseButtons.Middle) Next();
            };
            tray.BalloonTipClicked += (o, e) => { var a = balloonClick; balloonClick = null; if (a != null) a(); };
            Build();
            timer = new System.Windows.Forms.Timer { Interval = 60 * 1000 };
            timer.Tick += (o, e) => Tick();
            timer.Start();
            First();
            // A newer copy being installed asks this one to quit, so the file can be replaced.
            var quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEvent);
            ThreadPool.RegisterWaitForSingleObject(quitSignal, (o, t) => ui.Post(_ => Quit(), null), null, -1, true);
        }

        // ------------------------------------------------------------------ settings and files

        static string ReadText(string path)
        {
            try { return File.ReadAllText(path, Encoding.UTF8); } catch { return null; }
        }

        static Settings LoadSettings()
        {
            try
            {
                string t = ReadText(SettingsPath);
                if (t != null) return new JavaScriptSerializer().Deserialize<Settings>(t) ?? new Settings();
            }
            catch { }
            return new Settings();
        }

        void Save()
        {
            try
            {
                string tmp = SettingsPath + ".tmp";
                File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(s), Encoding.UTF8);
                if (File.Exists(SettingsPath)) File.Delete(SettingsPath);
                File.Move(tmp, SettingsPath);
            }
            catch (Exception e) { Log("save settings: " + e.Message); }
        }

        static void Log(string msg)
        {
            try
            {
                string f = Path.Combine(Dir, "log.txt");
                File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine);
                if (new FileInfo(f).Length > 200000) File.WriteAllLines(f, File.ReadAllLines(f).Skip(1000).ToArray());
            }
            catch { }
        }

        static long Now { get { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds; } }

        // ------------------------------------------------------------------ the list from the site

        static List<Item> LoadList()
        {
            try { return new JavaScriptSerializer { MaxJsonLength = 20000000 }.Deserialize<List<Item>>(ReadText(ListPath) ?? "[]") ?? new List<Item>(); }
            catch { return new List<Item>(); }
        }

        List<Item> RefreshList()
        {
            // All of it the first time and every second week; otherwise only what is new.
            bool full = Now - s.full > 14 * 86400;
            var list = site.Update(items, full, Now, (n, of) => ui.Post(_ => { if (gallery != null) gallery.Progress(n, of); }, null));
            if (full) s.full = Now;
            File.WriteAllText(ListPath, new JavaScriptSerializer { MaxJsonLength = 20000000 }.Serialize(list), Encoding.UTF8);
            return list;
        }

        void GotList(List<Item> list)
        {
            if (list == null || list.Count == 0) return;
            items = list;
            Save();
            Build();
        }

        Item Find(string slug) { return items.FirstOrDefault(i => i.Slug == slug); }

        /// <summary>Runs work in the background and continues on the UI thread.</summary>
        void Bg<T>(Func<T> work, Action<T> done, Action<Exception> err = null)
        {
            ThreadPool.QueueUserWorkItem(_ => {
                try
                {
                    T r = work();
                    ui.Post(__ => done(r), null);
                }
                catch (Exception e)
                {
                    Log("error: " + e.Message);
                    ui.Post(__ => { if (err != null) err(e); }, null);
                }
            });
        }

        void ShowError(Exception e)
        {
            if (e is SignedOutException)
            {
                s.plan = "";
                Save();
                Build();
                Balloon("Sign in to vlad.studio", "Wallpapers download with your own account. Click here to sign in.", ToolTipIcon.Info, SignIn);
            }
            else if (e is NotIncludedException) Balloon("Vladstudio Wallpapers", e.Message, ToolTipIcon.Info);
            else Balloon("Vladstudio Wallpapers", "That didn’t work (" + e.Message + ")", ToolTipIcon.Warning);
        }

        void Balloon(string title, string text, ToolTipIcon icon = ToolTipIcon.Info, Action click = null)
        {
            balloonClick = click;
            tray.ShowBalloonTip(4000, title, text, icon);
        }

        // ------------------------------------------------------------------ screen and size

        static Size ScreenPx()
        {
            Size best = new Size(1920, 1080);
            long area = 0;
            foreach (var sc in Screen.AllScreens)
            {
                long a = (long)sc.Bounds.Width * sc.Bounds.Height;
                if (a > area) { area = a; best = sc.Bounds.Size; }
            }
            return best;
        }

        string PictureSize()
        {
            if (Site.Sizes.Any(z => z.Key == s.size)) return s.size;
            var sc = ScreenPx();
            return Site.BestSize(sc.Width, sc.Height);
        }

        // ------------------------------------------------------------------ the account

        public bool SignedIn { get { return !string.IsNullOrEmpty(s.plan); } }
        public bool Premium { get { return string.Equals(s.plan, "Premium", StringComparison.OrdinalIgnoreCase); } }

        public void SignIn()
        {
            if (signIn != null) { signIn.Activate(); return; }
            signIn = new SignInForm(site, Path.Combine(Dir, "webview"), () => CheckAccount(true));
            signIn.FormClosed += (o, e) => signIn = null;
            signIn.Show();
            signIn.Activate();
        }

        void CheckAccount(bool tell)
        {
            Bg(() => site.Plan(), plan => {
                bool was = SignedIn;
                s.plan = plan ?? "";
                Save();
                Build();
                if (tell) Balloon("Vladstudio Wallpapers", !SignedIn ? "The sign-in didn’t go through" : Premium ? "Signed in with your premium account" : "Signed in. A free account gets the free wallpapers.");
                else if (was && !SignedIn) ShowError(new SignedOutException());
                if (SignedIn && string.IsNullOrEmpty(s.current) && items.Count > 0) Apply(TakeUpcoming());
            });
        }

        void SignOut()
        {
            site.SignOut();
            s.plan = "";
            Save();
            Build();
            try { Directory.Delete(Path.Combine(Dir, "webview"), true); } catch (Exception e) { Log("sign out: " + e.Message); }
        }

        // ------------------------------------------------------------------ choosing and setting

        Item PickNext()
        {
            var mine = items.Where(i => Premium || i.Free).ToList();   // a free account gets the free ones
            var pool = mine.Where(i => !s.hidden.Contains(i.Slug)).ToList();
            if (s.favOnly && s.favs.Count > 0)
            {
                var f = pool.Where(i => s.favs.Contains(i.Slug)).ToList();
                if (f.Count > 0) pool = f;
            }
            if (pool.Count == 0) pool = mine;
            if (pool.Count == 0) return null;
            if (s.newFirst)
            {
                var n = pool.FirstOrDefault(i => i.Time > 0 && !s.ever.Contains(i.Slug));
                if (n != null) return n;
            }
            if (s.order == "order")
            {
                int at = pool.FindIndex(i => i.Slug == s.current);
                return pool[(at + 1) % pool.Count];
            }
            var left = pool.Where(i => !s.done.Contains(i.Slug) && i.Slug != s.current).ToList();
            if (left.Count == 0)
            {
                s.done.Clear();
                left = pool.Where(i => i.Slug != s.current).ToList();
                if (left.Count == 0) left = pool;
            }
            return left[new Random().Next(left.Count)];
        }

        Item Upcoming()
        {
            var u = upcoming == null ? null : Find(upcoming.Slug);
            if (u == null || u.Slug == s.current || !(Premium || u.Free) || s.hidden.Contains(u.Slug) || (s.favOnly && s.favs.Count > 0 && !s.favs.Contains(u.Slug)))
                u = PickNext();
            upcoming = u;
            return u;
        }

        Item TakeUpcoming()
        {
            var u = Upcoming();
            upcoming = null;
            return u;
        }

        string Download(string slug, string size)
        {
            string f = Path.Combine(PicDir, "vladstudio_" + slug + "_" + size + ".jpg");
            if (!File.Exists(f) || new FileInfo(f).Length == 0)
            {
                byte[] data = site.Picture(slug, size);
                File.WriteAllBytes(f + ".part", data);
                if (File.Exists(f)) File.Delete(f);
                File.Move(f + ".part", f);
            }
            File.SetLastWriteTime(f, DateTime.Now);
            foreach (var old in new DirectoryInfo(PicDir).GetFiles().OrderByDescending(x => x.LastWriteTime).Skip(40))
                try { old.Delete(); } catch { }
            return f;
        }

        static void SetWallpaper(string path)
        {
            using (var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", true))
            {
                if (k != null)
                {
                    k.SetValue("WallpaperStyle", "10");   // Fill
                    k.SetValue("TileWallpaper", "0");
                }
            }
            if (!Native.SystemParametersInfo(Native.SPI_SETDESKWALLPAPER, 0, path, Native.SPIF_UPDATEINIFILE | Native.SPIF_SENDCHANGE))
                throw new Exception("Windows didn’t accept the picture");
        }

        // The lock screen picture is set through the Windows Runtime LockScreen API, reached by reflection so the
        // .exe still builds and runs as a plain .NET Framework program. Windows' lock screen must be set to "Picture".
        static void SetLockScreen(string path)
        {
            try
            {
                Type sfType = Type.GetType("Windows.Storage.StorageFile, Windows.Storage, ContentType=WindowsRuntime", true);
                Type lsType = Type.GetType("Windows.System.UserProfile.LockScreen, Windows.System.UserProfile, ContentType=WindowsRuntime", true);
                Type ext = Assembly.Load("System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089")
                    .GetType("System.WindowsRuntimeSystemExtensions", true);
                var asTasks = ext.GetMethods().Where(m => m.Name == "AsTask" && m.GetParameters().Length == 1).ToList();
                MethodInfo asTaskOp = asTasks.First(m => m.GetParameters()[0].ParameterType.Name == "IAsyncOperation`1").MakeGenericMethod(sfType);
                MethodInfo asTaskAct = asTasks.First(m => m.GetParameters()[0].ParameterType.Name == "IAsyncAction");

                object op = sfType.GetMethod("GetFileFromPathAsync").Invoke(null, new object[] { path });
                var t1 = (System.Threading.Tasks.Task)asTaskOp.Invoke(null, new[] { op });
                if (!t1.Wait(30000)) throw new Exception("timed out opening the picture");
                object file = t1.GetType().GetProperty("Result").GetValue(t1, null);

                object act = lsType.GetMethod("SetImageFileAsync").Invoke(null, new[] { file });
                var t2 = (System.Threading.Tasks.Task)asTaskAct.Invoke(null, new[] { act });
                if (!t2.Wait(30000)) throw new Exception("timed out setting the lock screen");
            }
            catch (Exception e)
            {
                while ((e is TargetInvocationException || e is AggregateException) && e.InnerException != null) e = e.InnerException;
                throw new Exception("Couldn’t set the lock screen: " + e.Message);
            }
        }

        // Puts the picture where the user chose: the desktop, the lock screen or both.
        void Show(string path)
        {
            string t = s.target ?? "desktop";
            if (t != "lock") SetWallpaper(path);
            if (t == "lock" || t == "both")
            {
                try { SetLockScreen(path); }
                catch (Exception e) { Log(e.Message); if (t == "lock") throw; }
            }
        }

        void Apply(Item it, bool pushHistory = true, Action<Item> then = null)
        {
            if (it == null || busy) return;
            busy = true;
            string key = PictureSize();
            Bg(() => { string p = Download(it.Slug, key); Show(p); return p; }, p => {
                busy = false;
                if (pushHistory && !string.IsNullOrEmpty(s.current) && s.current != it.Slug)
                {
                    s.history.Remove(s.current);
                    s.history.Insert(0, s.current);
                    if (s.history.Count > 30) s.history.RemoveRange(30, s.history.Count - 30);
                }
                s.current = it.Slug;
                s.lastChange = Now;
                if (!s.done.Contains(it.Slug)) s.done.Add(it.Slug);
                if (!s.ever.Contains(it.Slug)) s.ever.Add(it.Slug);
                Save();
                Log("wallpaper: " + it.Slug + " (" + key + ") on " + (s.target ?? "desktop"));
                Build();
                if (then != null) then(it);
            }, e => { busy = false; ShowError(e); });
        }

        // ------------------------------------------------------------------ actions

        void Next()
        {
            if (!SignedIn) { SignIn(); return; }
            if (items.Count == 0)
            {
                Bg(RefreshList, r => { GotList(r); if (items.Count > 0) Next(); }, ShowError);
                return;
            }
            Apply(TakeUpcoming(), true, it => Balloon("Vladstudio Wallpapers", it.Title));
        }

        void Previous()
        {
            while (s.history.Count > 0)
            {
                var it = Find(s.history[0]);
                s.history.RemoveAt(0);
                if (it == null) continue;
                var cur = Find(s.current);
                Apply(it, false);
                upcoming = cur;   // "Next" goes back to the one you came from
                return;
            }
            Save();
        }

        public void SetFav(Item it, bool on)
        {
            if (it == null) return;
            if (on && !s.favs.Contains(it.Slug)) s.favs.Add(it.Slug);
            if (!on) s.favs.Remove(it.Slug);
            Save();
            Build();
        }

        void Skip()
        {
            if (!string.IsNullOrEmpty(s.current) && !s.hidden.Contains(s.current)) s.hidden.Add(s.current);
            Save();
            Next();
        }

        void SaveCopy() { SaveCopy(Find(s.current)); }

        public void SaveCopy(Item it)
        {
            if (it == null) return;
            string size = PictureSize();
            Bg(() => {
                string p = Download(it.Slug, size);
                string pics = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                string dst = Path.Combine(pics, Path.GetFileName(p));
                File.Copy(p, dst, true);
                return dst;
            }, dst => Balloon("Saved", dst), ShowError);
        }

        static bool Autostart
        {
            get
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue(RunName) != null;
            }
            set { SetAutostart(value); }
        }

        static void Open(string url)
        {
            try { System.Diagnostics.Process.Start(url); } catch { }
        }

        void Set(Action change)
        {
            change();
            Save();
            upcoming = null;
            Build();
        }

        // ------------------------------------------------------------------ schedule

        bool IsDue()
        {
            if (s.mode == "off" || s.mode == "new") return false;
            DateTime last = s.lastChange > 0 ? new DateTime(1970, 1, 1).AddSeconds(s.lastChange).ToLocalTime() : DateTime.MinValue;
            DateTime now = DateTime.Now;
            if (s.mode == "hours") return now - last >= TimeSpan.FromHours(Math.Max(1, s.hours));
            DateTime at = now.Date.AddHours(s.hour);
            if (s.mode == "daily")
            {
                if (now < at) at = at.AddDays(-1);
                return last < at;
            }
            if (s.mode == "weekly")
            {
                int today = ((int)now.DayOfWeek + 6) % 7;   // Monday = 0
                at = at.AddDays(-((today - s.weekday + 7) % 7));
                if (at > now) at = at.AddDays(-7);
                return last < at;
            }
            return false;
        }

        void First()
        {
            if (SignedIn) CheckAccount(false);
            Bg(RefreshList, list => {
                GotList(list);
                if (SignedIn && (string.IsNullOrEmpty(s.current) || IsDue())) Apply(TakeUpcoming());
            }, e => { if (gallery != null && items.Count == 0) ShowError(e); });
        }

        void Tick()
        {
            if (busy) return;
            // Looking for new wallpapers every six hours is plenty.
            if ((s.mode == "new" || s.notify) && DateTime.Now - lastCheck > TimeSpan.FromHours(6))
            {
                bool started = lastCheck == DateTime.MinValue;
                lastCheck = DateTime.Now;
                if (started) return;   // First() has just looked
                var before = new HashSet<string>(items.Select(i => i.Slug));
                Bg(RefreshList, list => {
                    GotList(list);
                    var fresh = before.Count == 0 ? new List<Item>() : list.Where(i => !before.Contains(i.Slug)).ToList();
                    if (fresh.Count == 0) return;
                    if (s.notify) Balloon("New from Vladstudio", fresh.Count == 1 ? fresh[0].Title : fresh.Count + " new wallpapers. Newest: " + fresh[0].Title, ToolTipIcon.Info, OpenGallery);
                    if (s.mode == "new" && SignedIn) Apply(fresh[0]);
                });
            }
            if (SignedIn && items.Count > 0 && IsDue() && DateTime.Now > retry)
            {
                retry = DateTime.Now.AddMinutes(15);   // if it fails, don't try again every minute
                Apply(TakeUpcoming());
            }
        }

        DateTime retry = DateTime.MinValue;

        // ------------------------------------------------------------------ the gallery window

        public string GalleryTitle { get { return "Vladstudio Wallpapers"; } }
        public string GalleryHint
        {
            get
            {
                var sc = ScreenPx();
                return items.Count + " wallpapers © Vlad Gerasimov · your screen " + sc.Width + "×" + sc.Height + " gets " + PictureSize().Replace('x', '×') + " · "
                    + (SignedIn ? "click one to use it" : "sign in to use them");
            }
        }
        public string GalleryButton { get { return SignedIn ? null : "Sign in to vlad.studio…"; } }
        public void GalleryButtonClicked() { SignIn(); }

        /// <summary>A picture wall: plaster, thin frames, a label under each picture.</summary>
        public GalleryLook Look
        {
            get
            {
                Func<int, Color> c = GalleryLook.Rgb;
                return DarkMode
                    ? new GalleryLook { Back = c(0x191b1a), Ink = c(0xebe8df), Muted = c(0xa3a89f), Accent = c(0xd9a441), Field = c(0x2a2d2b), Frame = c(0x0c0c0b), Mat = c(0x34372f), Framed = true, Shape = 1.6 }
                    : new GalleryLook { Back = c(0xe9e6de), Ink = c(0x1d211f), Muted = c(0x5c625d), Accent = c(0x1f7a5c), Field = c(0xf8f6f1), Frame = c(0x2a2622), Mat = c(0xfbfaf6), Framed = true, Shape = 1.6 };
            }
        }

        static readonly string[][] Views = {
            new[] { "All wallpapers", "all" }, new[] { "Free", "free" }, new[] { "Skipped", "hidden" }, new[] { "Most popular", "q:best" },
            new[] { "Favourites on the site", "q:favorites" }, new[] { "Christmas", "q:christmas" }, new[] { "Love", "q:love" }, new[] { "Abstract", "q:abstract" },
            new[] { "Space", "q:space" }, new[] { "Halloween", "q:halloween" }, new[] { "Creatures", "q:creatures" }, new[] { "Maps", "q:maps" },
            new[] { "Music", "q:music" }, new[] { "Nature", "q:nature" }, new[] { "Books", "q:book" }, new[] { "Houses", "q:house" },
            new[] { "Trees", "q:tree" }, new[] { "Happy", "q:happy" }, new[] { "Sad", "q:sad" } };
        public string[][] GalleryViews { get { return Views; } }
        public bool InView(Item it, string key) { return key == "hidden" ? IsHidden(it.Slug) : !IsHidden(it.Slug) && (key != "free" || it.Free); }

        public Item NowItem { get { return Find(s.current); } }
        public Item PreviousItem { get { return s.history.Count > 0 ? Find(s.history[0]) : null; } }
        public Item NextItem { get { return SignedIn ? Upcoming() : null; } }
        public Image Thumb(Item it, Action<Image> ready) { return thumbs.Get(it, ready); }
        public void GoNext() { Next(); }

        public void Extras(Item it, ContextMenuStrip m)
        {
            m.Items.Add(IsHidden(it.Slug) ? "Use in rotation again" : "Skip this one from now on", null, (o, e) => ToggleHidden(it));
            m.Items.Add("Save a copy to Pictures", null, (o, e) => SaveCopy(it));
            m.Items.Add("See it on vlad.studio", null, (o, e) => OpenPage(it));
        }

        public List<Item> Items { get { return items; } }
        public bool IsFav(string slug) { return s.favs.Contains(slug); }
        public bool IsHidden(string slug) { return s.hidden.Contains(slug); }
        public void Use(Item it) { if (SignedIn) Apply(it); else SignIn(); }
        public void ToggleHidden(Item it) { Set(() => { if (!s.hidden.Remove(it.Slug)) s.hidden.Add(it.Slug); }); }
        public void OpenPage(Item it) { Open(Site.Home + "/wallpaper/" + it.Slug); }

        public void Search(string q, Action<HashSet<string>> done)
        {
            Bg(() => new HashSet<string>(site.All(q, 12).Select(i => i.Slug)), done, e => { done(null); ShowError(e); });
        }

        public void OpenGallery()
        {
            if (gallery == null)
            {
                gallery = new GalleryForm(this);
                gallery.FormClosed += (o, e) => gallery = null;
                gallery.Show();
            }
            if (gallery.WindowState == FormWindowState.Minimized) gallery.WindowState = FormWindowState.Normal;
            gallery.Activate();
        }

        // ------------------------------------------------------------------ the menu

        ContextMenuStrip menu;

        static bool DarkMode
        {
            get
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                        return k != null && Convert.ToInt32(k.GetValue("SystemUsesLightTheme", 1)) == 0;
                }
                catch { return false; }
            }
        }

        ToolStripMenuItem Entry(string text, Action click = null, bool enabled = true)
        {
            var mi = new ToolStripMenuItem(text) { Enabled = enabled };
            if (click != null) mi.Click += (o, e) => click();
            return mi;
        }

        ToolStripMenuItem Check(string text, bool on, Action<bool> change)
        {
            var mi = new ToolStripMenuItem(text) { Checked = on, CheckOnClick = true };
            mi.CheckedChanged += (o, e) => change(mi.Checked);
            return mi;
        }

        ToolStripMenuItem Radio(string text, bool on, Action pick)
        {
            var mi = new ToolStripMenuItem(text) { Checked = on };
            mi.Click += (o, e) => pick();
            return mi;
        }

        /// <summary>A menu line with a small picture of the wallpaper (filled in when it has been downloaded).</summary>
        ToolStripMenuItem Pic(string label, Item it, Action click)
        {
            var mi = Entry(label, click);
            if (it == null) return mi;
            mi.ImageScaling = ToolStripItemImageScaling.None;
            var img = Thumb(it, i => { if (!mi.IsDisposed) mi.Image = Small(i); });
            if (img != null) mi.Image = Small(img);
            return mi;
        }

        static Image Small(Image src)
        {
            var b = new Bitmap(64, 40);
            using (var g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(src, new Rectangle(0, 0, b.Width, b.Height));
            }
            return b;
        }

        void Build()
        {
            var m = new ContextMenuStrip { ShowImageMargin = true };
            if (DarkMode) { m.Renderer = new DarkRenderer(); m.ForeColor = Color.White; }
            var cur = Find(s.current);
            var up = Upcoming();

            if (!SignedIn) m.Items.Add(Entry("Sign in to vlad.studio…", SignIn));
            if (cur != null) m.Items.Add(Pic("Now: " + cur.Title, cur, () => OpenPage(cur)));
            var next = Pic(up != null && SignedIn ? "Next: " + up.Title : "Next wallpaper", SignedIn ? up : null, Next);
            next.Font = new Font(next.Font, FontStyle.Bold);
            m.Items.Add(next);
            var prev = PreviousItem;
            var back = Pic(prev != null ? "Previous: " + prev.Title : "Previous wallpaper", prev, Previous);
            back.Enabled = prev != null;
            m.Items.Add(back);
            m.Items.Add(Entry("Browse all wallpapers…", OpenGallery));
            if (cur != null)
            {
                m.Items.Add(Check("★ Favourite", s.favs.Contains(cur.Slug), on => SetFav(cur, on)));
                m.Items.Add(Entry("Skip this one from now on", Skip));
                m.Items.Add(Entry("Save a copy to Pictures", SaveCopy));
            }
            m.Items.Add(new ToolStripSeparator());

            var change = Entry("Change automatically");
            change.DropDownItems.Add(Radio("Off", s.mode == "off", () => Set(() => s.mode = "off")));
            foreach (int h in new[] { 1, 3, 6, 12 })
            {
                int hh = h;
                change.DropDownItems.Add(Radio(h == 1 ? "Every hour" : "Every " + h + " hours", s.mode == "hours" && s.hours == h,
                    () => Set(() => { s.mode = "hours"; s.hours = hh; s.lastChange = Now; })));
            }
            change.DropDownItems.Add(Radio("Every day at " + s.hour.ToString("00") + ":00", s.mode == "daily", () => Set(() => s.mode = "daily")));
            change.DropDownItems.Add(Radio("Every " + Weekdays[s.weekday] + " at " + s.hour.ToString("00") + ":00", s.mode == "weekly", () => Set(() => s.mode = "weekly")));
            change.DropDownItems.Add(Radio("When a new wallpaper is published", s.mode == "new", () => Set(() => s.mode = "new")));
            change.DropDownItems.Add(new ToolStripSeparator());
            var time = Entry("Time of day");
            for (int h = 0; h < 24; h++)
            {
                int hh = h;
                time.DropDownItems.Add(Radio(h.ToString("00") + ":00", s.hour == h, () => Set(() => s.hour = hh)));
            }
            change.DropDownItems.Add(time);
            var day = Entry("Day of the week");
            for (int d = 0; d < 7; d++)
            {
                int dd = d;
                day.DropDownItems.Add(Radio(Weekdays[d], s.weekday == d, () => Set(() => s.weekday = dd)));
            }
            change.DropDownItems.Add(day);
            m.Items.Add(change);

            var order = Entry("Which one comes next");
            order.DropDownItems.Add(Radio("Shuffle", s.order != "order", () => Set(() => s.order = "random")));
            order.DropDownItems.Add(Radio("Newest to oldest", s.order == "order", () => Set(() => s.order = "order")));
            order.DropDownItems.Add(new ToolStripSeparator());
            order.DropDownItems.Add(Check("New wallpapers first", s.newFirst, v => Set(() => s.newFirst = v)));
            order.DropDownItems.Add(Check("Only favourites", s.favOnly, v => Set(() => s.favOnly = v)));
            m.Items.Add(order);

            var showOn = Entry("Show it on");
            foreach (var opt in new[] { new[] { "desktop", "Desktop" }, new[] { "lock", "Lock screen" }, new[] { "both", "Desktop and lock screen" } })
            {
                string tkey = opt[0];
                showOn.DropDownItems.Add(Radio(opt[1], (s.target ?? "desktop") == tkey, () => {
                    if ((s.target ?? "desktop") == tkey) return;
                    Set(() => s.target = tkey);
                    var now = Find(s.current);
                    if (now != null) Apply(now, false);    // show the current wallpaper in its new place straight away
                }));
            }
            showOn.DropDownItems.Add(new ToolStripSeparator());
            showOn.DropDownItems.Add(Entry("Lock screen: Settings › Personalization › Lock screen must be set to Picture", null, false));
            m.Items.Add(showOn);

            var sz = Entry("Picture size");
            var sc = ScreenPx();
            sz.DropDownItems.Add(Radio("Automatic (this screen " + sc.Width + "×" + sc.Height + " gets " + Site.BestSize(sc.Width, sc.Height).Replace('x', '×') + ")",
                s.size == "auto", () => Set(() => s.size = "auto")));
            foreach (var z in Site.Sizes)
            {
                string kk = z.Key;
                sz.DropDownItems.Add(Radio(z.W + "×" + z.H + " (" + z.Name + ")", s.size == kk, () => Set(() => s.size = kk)));
            }
            m.Items.Add(sz);

            m.Items.Add(Check("Tell me about new wallpapers", s.notify, v => Set(() => s.notify = v)));
            m.Items.Add(Check("Start when I log in", Autostart, v => { Autostart = v; Build(); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Entry("Artwork © Vlad Gerasimov, vlad.studio", () => Open(Site.Home + "/")));
            m.Items.Add(Entry("❤️ Support me on Ko-fi", () => Open(Kofi)));
            m.Items.Add(Entry("Version " + Version + " (unofficial), © 2026 Jon Solberg", () => Open("https://github.com/jonsolberg/vladstudio-wallpapers")));
            if (SignedIn) m.Items.Add(Entry("Sign out of vlad.studio", SignOut));
            m.Items.Add(Entry("Quit", Quit));

            var old = menu;
            menu = m;
            tray.ContextMenuStrip = m;
            if (old != null) old.Dispose();
            if (gallery != null) gallery.Reload();
            tray.Text = cur != null ? Trim("Wallpaper: " + cur.Title) : "Vladstudio Wallpapers";
        }

        static string Trim(string t) { return t.Length > 63 ? t.Substring(0, 62) + "…" : t; }

        void Quit()
        {
            tray.Visible = false;
            timer.Stop();
            ExitThread();
        }

        /// <summary>Dark menus when Windows is in dark mode.</summary>
        class DarkRenderer : ToolStripProfessionalRenderer
        {
            public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? Color.White : Color.FromArgb(140, 140, 140);
                base.OnRenderItemText(e);
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = Color.White;
                base.OnRenderArrow(e);
            }

            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                var r = e.ImageRectangle;
                using (var b = new SolidBrush(Color.FromArgb(31, 77, 63))) e.Graphics.FillRectangle(b, r);
                using (var p = new Pen(Color.White, 2))
                {
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    e.Graphics.DrawLines(p, new[] { new Point(r.Left + 4, r.Top + r.Height / 2), new Point(r.Left + r.Width / 2 - 1, r.Bottom - 5), new Point(r.Right - 4, r.Top + 4) });
                }
            }
        }

        class DarkColors : ProfessionalColorTable
        {
            public static readonly Color Bg = Color.FromArgb(32, 32, 32); static readonly Color Hover = Color.FromArgb(55, 55, 60), Line = Color.FromArgb(70, 70, 70);
            public override Color ToolStripDropDownBackground { get { return Bg; } }
            public override Color ImageMarginGradientBegin { get { return Bg; } }
            public override Color ImageMarginGradientMiddle { get { return Bg; } }
            public override Color ImageMarginGradientEnd { get { return Bg; } }
            public override Color MenuBorder { get { return Line; } }
            public override Color MenuItemBorder { get { return Hover; } }
            public override Color MenuItemSelected { get { return Hover; } }
            public override Color MenuItemSelectedGradientBegin { get { return Hover; } }
            public override Color MenuItemSelectedGradientEnd { get { return Hover; } }
            public override Color SeparatorDark { get { return Line; } }
            public override Color SeparatorLight { get { return Line; } }
            public override Color CheckBackground { get { return Hover; } }
            public override Color CheckSelectedBackground { get { return Hover; } }
        }

        // ------------------------------------------------------------------ start

        const string QuitEvent = "vladstudio-wallpapers-quit";
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\vladstudio-wallpapers";
        static readonly string InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "vladstudio-wallpapers");
        static readonly string InstalledExe = Path.Combine(InstallDir, "VladstudioWallpapers.exe");
        static readonly string StartMenuLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Vladstudio Wallpapers.lnk");

        static bool IsInstalledCopy
        {
            get { return string.Equals(Path.GetFullPath(Application.ExecutablePath), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase); }
        }

        /// <summary>Asks a running copy to quit and waits for it, so its file can be replaced.</summary>
        static void StopRunningCopy()
        {
            EventWaitHandle ev;
            if (!EventWaitHandle.TryOpenExisting(QuitEvent, out ev)) return;
            using (ev) ev.Set();
            for (int i = 0; i < 50; i++)
            {
                Mutex m;
                if (!Mutex.TryOpenExisting("vladstudio-wallpapers", out m)) return;
                m.Dispose();
                Thread.Sleep(100);
            }
        }

        /// <summary>Copies the app to the user's Programs folder (no admin rights needed), with a Start menu
        /// shortcut, an entry in Settings › Apps for uninstalling, and start with Windows. Updates work the same way.</summary>
        static bool Install()
        {
            bool update = File.Exists(InstalledExe);
            try
            {
                StopRunningCopy();
                Directory.CreateDirectory(InstallDir);
                File.Copy(Application.ExecutablePath, InstalledExe, true);

                try
                {
                    var shellType = Type.GetTypeFromProgID("WScript.Shell");
                    object shell = Activator.CreateInstance(shellType);
                    object link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { StartMenuLink });
                    var lt = link.GetType();
                    lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { InstalledExe });
                    lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { InstallDir });
                    lt.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "Vladstudio Wallpapers" });
                    lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, link, new object[] { InstalledExe + ",0" });
                    lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
                }
                catch (Exception e) { Log("shortcut: " + e.Message); }

                using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
                {
                    k.SetValue("DisplayName", "Vladstudio Wallpapers");
                    k.SetValue("DisplayVersion", Version);
                    k.SetValue("Publisher", "Jon Solberg");
                    k.SetValue("DisplayIcon", InstalledExe);
                    k.SetValue("InstallLocation", InstallDir);
                    k.SetValue("UninstallString", "\"" + InstalledExe + "\" --uninstall");
                    k.SetValue("URLInfoAbout", "https://github.com/jonsolberg/vladstudio-wallpapers");
                    k.SetValue("EstimatedSize", (int)(new FileInfo(InstalledExe).Length / 1024), RegistryValueKind.DWord);
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
                if (!update || Autostart) SetAutostart(true);   // keeps the user's choice when updating

                System.Diagnostics.Process.Start(InstalledExe, update ? "--updated" : "--installed");
                return true;
            }
            catch (Exception e)
            {
                Log("install: " + e.Message);
                MessageBox.Show("Couldn’t install Vladstudio Wallpapers (" + e.Message + "). It will run from where it is instead.", "Vladstudio Wallpapers",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        static void Uninstall()
        {
            if (MessageBox.Show("Remove Vladstudio Wallpapers from this computer?\n\nYour current desktop picture stays as it is.",
                    "Uninstall Vladstudio Wallpapers", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            StopRunningCopy();
            SetAutostart(false);
            try { File.Delete(StartMenuLink); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
            // The program can't delete itself while it runs, so a short-lived command does it a moment later.
            string cmd = "/c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"" + InstallDir + "\" & rmdir /s /q \"" + Dir + "\"";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", cmd) {
                CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
            MessageBox.Show("Vladstudio Wallpapers has been removed.", "Vladstudio Wallpapers", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        static void SetAutostart(bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(RunName, "\"" + InstalledExeOrSelf + "\" --background");
                else if (k.GetValue(RunName) != null) k.DeleteValue(RunName);
            }
        }

        static string InstalledExeOrSelf { get { return File.Exists(InstalledExe) ? InstalledExe : Application.ExecutablePath; } }

        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Contains("--uninstall")) { Uninstall(); return; }
            if (!IsInstalledCopy && !args.Contains("--portable") && Install()) return;
            Libraries.Prepare(Path.Combine(Dir, "lib"));
            if (args.Contains("--selftest")) { Environment.Exit(SelfTest.Run(Root, Dir)); return; }
            bool created;
            using (var single = new Mutex(true, "vladstudio-wallpapers", out created))
            {
                if (!created) return;   // already running
                try { Native.SetProcessDPIAware(); } catch { }
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;   // TLS 1.2
                var app = new App();
                if (args.Contains("--installed"))
                    app.Balloon("Vladstudio Wallpapers is installed", "Find it here in the notification area. It starts with Windows; you can change that in its menu.");
                if (args.Contains("--installed")) app.OpenGallery();
                if (args.Contains("--updated"))
                    app.Balloon("Vladstudio Wallpapers is updated", "Version " + Version);
                Application.Run(app);
            }
        }
    }
}
