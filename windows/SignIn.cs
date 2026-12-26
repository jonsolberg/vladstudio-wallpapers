/*
 * Vladstudio Wallpapers – a tray app for Windows (unofficial).
 * Copyright (C) 2026 Jon Solberg. Licensed under the GNU GPL v3 (see LICENSE).
 */
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace JonSolberg.Vladstudio
{
    /// <summary>The WebView2 libraries travel inside the .exe and are unpacked next to the settings when needed.</summary>
    static class Libraries
    {
        static string dir;

        public static void Prepare(string where)
        {
            dir = where;
            AppDomain.CurrentDomain.AssemblyResolve += (o, e) => {
                string name = new AssemblyName(e.Name).Name + ".dll";
                return name.StartsWith("Microsoft.Web.WebView2.") && !name.Contains(".resources") ? Assembly.LoadFrom(Unpack(name, name)) : null;
            };
        }

        static string Unpack(string resource, string file)
        {
            string path = Path.Combine(dir, file);
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
            {
                if (s == null) throw new FileNotFoundException(resource);
                if (File.Exists(path) && new FileInfo(path).Length == s.Length) return path;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using (var o = File.Create(path)) s.CopyTo(o);
            }
            return path;
        }

        /// <summary>The folder with the loader for this kind of processor.</summary>
        public static string Loader()
        {
            string cpu = (Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "").ToLowerInvariant();
            string kind = cpu == "arm64" ? "arm64" : IntPtr.Size == 8 ? "x64" : "x86";
            return Path.GetDirectoryName(Unpack("loader-" + kind + ".dll", Path.Combine(kind, "WebView2Loader.dll")));
        }
    }

    /// <summary>Shows the site's own sign-in page. The app never sees the password, only the session cookie the site sets.</summary>
    class SignInForm : Form
    {
        readonly Site site;
        readonly string data;
        readonly Action signedIn;
        readonly WebView2 web = new WebView2 { Dock = DockStyle.Fill };
        bool busy;
        public string Problem;

        public SignInForm(Site site, string data, Action signedIn)
        {
            this.site = site; this.data = data; this.signedIn = signedIn;
            Text = "Sign in to vlad.studio";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(Math.Min(1000, Screen.PrimaryScreen.WorkingArea.Width - 40), Math.Min(720, Screen.PrimaryScreen.WorkingArea.Height - 80));
            StartPosition = FormStartPosition.CenterScreen;
            Controls.Add(web);
            Load += (o, e) => Start();
        }

        async void Start()
        {
            try
            {
                CoreWebView2Environment.SetLoaderDllFolderPath(Libraries.Loader());
                var env = await CoreWebView2Environment.CreateAsync(null, data, null);
                await web.EnsureCoreWebView2Async(env);
                web.CoreWebView2.NewWindowRequested += (o, e) => { e.Handled = true; Outside(e.Uri); };
                web.CoreWebView2.NavigationStarting += (o, e) => {
                    if (!e.Uri.StartsWith(site.Root + "/")) { e.Cancel = true; Outside(e.Uri); }
                };
                web.CoreWebView2.SourceChanged += (o, e) => Arrived();
                web.CoreWebView2.NavigationCompleted += (o, e) => Arrived();
                web.CoreWebView2.Navigate(site.Root + "/signin");
            }
            catch (Exception e)
            {
                Problem = e.Message;
                if (e is WebView2RuntimeNotFoundException)
                {
                    if (MessageBox.Show(this, "The sign-in page needs Microsoft Edge WebView2, which isn’t on this computer.\n\nOpen Microsoft’s download page?",
                        "Sign in", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes) Outside("https://developer.microsoft.com/microsoft-edge/webview2/");
                }
                else MessageBox.Show(this, "Couldn’t open the sign-in page (" + e.Message + ")", "Sign in", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                Close();
            }
        }

        static void Outside(string url)
        {
            if (url.StartsWith("https://")) try { System.Diagnostics.Process.Start(url); } catch { }
        }

        /// <summary>The site goes to /account once the sign-in has worked.</summary>
        async void Arrived()
        {
            if (busy || web.CoreWebView2 == null || !web.CoreWebView2.Source.StartsWith(site.Root + "/account")) return;
            busy = true;
            try
            {
                List<CoreWebView2Cookie> list = await web.CoreWebView2.CookieManager.GetCookiesAsync(site.Root + "/");
                site.SetCookies(list.Select(c => {
                    var k = new Cookie(c.Name, c.Value, c.Path, c.Domain) { Secure = c.IsSecure };
                    if (!c.IsSession) k.Expires = c.Expires;
                    return k;
                }).ToList());
                Close();
                signedIn();
            }
            catch (Exception e) { Problem = e.Message; busy = false; }
        }
    }
}
