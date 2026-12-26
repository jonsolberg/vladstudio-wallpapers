#!/usr/bin/env python3
# Copyright (C) 2026 Jon Solberg. Licensed under the GNU GPL v3 or later (see LICENSE).
"""Vladstudio Wallpapers (unofficial) - a tray app for Linux desktops (Ubuntu/GNOME first, also KDE, Xfce, Cinnamon, MATE).

Changes the desktop picture to artwork from vlad.studio, downloaded with the user's own account there.
Click the icon for the menu; middle-click it for the next wallpaper.
"""
import fcntl, json, math, os, random, shutil, subprocess, sys, threading, time, urllib.parse
from datetime import datetime, timedelta

import warnings
warnings.filterwarnings("ignore", category=DeprecationWarning)
import gi
gi.require_version('Gtk', '3.0')
gi.require_version('GdkPixbuf', '2.0')
gi.require_version('Pango', '1.0')
from gi.repository import Gtk, Gdk, GdkPixbuf, GLib, Gio, Pango

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import site_vlad as vlad

Indicator = None
for _name in ('AyatanaAppIndicator3', 'AppIndicator3'):
    try:
        gi.require_version(_name, '0.1')
        Indicator = __import__('gi.repository', fromlist=[_name]).__dict__[_name]
        break
    except (ValueError, ImportError, KeyError):
        pass

VERSION = '1.1'
APP = 'vladstudio-wallpapers'
REPO = 'https://github.com/jonsolberg/vladstudio-wallpapers'
TEST = os.environ.get('VLADSTUDIO_TEST_SITE', '')       # a local stand-in for the site, see tests/
ROOT = TEST if TEST.startswith('http://127.0.0.1:') else vlad.BASE
SIZES = [k for k, _ in vlad.SIZES]
VIEWS = [('All wallpapers', 'all'), ('Free', 'free'), ('Skipped', 'hidden'), ('Most popular', 'q:best'), ('Favourites on the site', 'q:favorites'),
         ('Christmas', 'q:christmas'), ('Love', 'q:love'), ('Abstract', 'q:abstract'), ('Space', 'q:space'), ('Halloween', 'q:halloween'),
         ('Creatures', 'q:creatures'), ('Maps', 'q:maps'), ('Music', 'q:music'), ('Nature', 'q:nature'), ('Books', 'q:book'),
         ('Houses', 'q:house'), ('Trees', 'q:tree'), ('Happy', 'q:happy'), ('Sad', 'q:sad')]
WEEKDAYS = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday']

HOME = os.path.expanduser('~')
CONF = os.path.join(os.environ.get('XDG_CONFIG_HOME', HOME + '/.config'), APP)
DATA = os.path.join(os.environ.get('XDG_DATA_HOME', HOME + '/.local/share'), APP)
CACHE = os.path.join(os.environ.get('XDG_CACHE_HOME', HOME + '/.cache'), APP)
AUTOSTART = os.path.join(os.environ.get('XDG_CONFIG_HOME', HOME + '/.config'), 'autostart', APP + '.desktop')
ICON = APP if os.path.exists('/usr/share/icons/hicolor/256x256/apps/' + APP + '.png') else 'preferences-desktop-wallpaper'
for d in (CONF, DATA, CACHE):
    os.makedirs(d, exist_ok=True)


def log(msg):
    try:
        f = os.path.join(CACHE, 'log.txt')
        with open(f, 'a', encoding='utf-8') as fh:
            fh.write(datetime.now().strftime('%Y-%m-%d %H:%M:%S') + '  ' + str(msg) + '\n')
        if os.path.getsize(f) > 200000:
            lines = open(f, encoding='utf-8').read().splitlines()[-1500:]
            open(f, 'w', encoding='utf-8').write('\n'.join(lines) + '\n')
    except OSError:
        pass


# ------------------------------------------------------------------ settings
DEFAULTS = dict(mode='daily', hours=3, hour=7, weekday='Monday', target='desktop', order='random', newFirst=True,
                favOnly=False, size='auto', notify=True, current='', lastChange=0, plan='', full=0, theme='auto', looked=0,
                favs=[], hidden=[], done=[], ever=[], history=[], autostartAsked=False)


class Settings(dict):
    path = os.path.join(CONF, 'settings.json')

    def __init__(self):
        super().__init__(json.loads(json.dumps(DEFAULTS)))
        try:
            with open(self.path, encoding='utf-8') as fh:
                self.update(json.load(fh))
        except (OSError, ValueError):
            pass

    __getattr__ = dict.__getitem__

    def __setattr__(self, k, v):
        self[k] = v

    def save(self):
        tmp = self.path + '.tmp'
        with open(tmp, 'w', encoding='utf-8') as fh:
            json.dump(self, fh, indent=1)
        os.replace(tmp, self.path)


# ------------------------------------------------------------------ the wallpapers on the site
class Item:
    def __init__(self, slug, title, free, time):
        self.slug, self.title, self.free = slug, title, free
        self.time = time          # when the app first saw it; 0 for those that were there from the start


LIST = os.path.join(CACHE, 'list.json')


def cached_list():
    try:
        with open(LIST, encoding='utf-8') as fh:
            return [Item(**i) for i in json.load(fh)]
    except (OSError, ValueError, TypeError):
        return []


def save_list(rows):
    with open(LIST + '.tmp', 'w', encoding='utf-8') as fh:
        json.dump(rows, fh)
    os.replace(LIST + '.tmp', LIST)
    return [Item(**i) for i in rows]


def download(site, slug, size, folder=os.path.join(DATA, 'pictures'), keep=40):
    os.makedirs(folder, exist_ok=True)
    f = os.path.join(folder, 'vladstudio_%s_%s.jpg' % (slug, size))
    if os.path.exists(f):
        os.utime(f)
        return f
    data = site.picture(slug, size)
    with open(f + '.part', 'wb') as fh:
        fh.write(data)
    os.replace(f + '.part', f)
    old = sorted((os.path.join(folder, x) for x in os.listdir(folder)), key=os.path.getmtime, reverse=True)
    for o in old[keep:]:
        try:
            os.remove(o)
        except OSError:
            pass
    return f


# ------------------------------------------------------------------ screen and size
def screen_px():
    """Size of the largest monitor in real pixels."""
    best = None
    try:
        disp = Gdk.Display.get_default()
        for i in range(disp.get_n_monitors()):
            m = disp.get_monitor(i)
            g, s = m.get_geometry(), m.get_scale_factor()
            w, h = g.width * s, g.height * s
            if best is None or w * h > best[0] * best[1]:
                best = (w, h)
    except Exception as e:
        log('screen size: %s' % e)
    return best or (1920, 1080)


def best_size(sizes, sw, sh):
    """The closest shape first, then the smallest one that is at least as wide as the screen."""
    if not sizes:
        return '1920x1080'
    want = math.log(max(sw, sh) / max(1, min(sw, sh)))
    rows = []
    for k in sizes:
        w, h = map(int, k.split('x'))
        rows.append((abs(math.log(w / h) - want), w, k))
    dmin = min(r[0] for r in rows)
    same = sorted((r for r in rows if r[0] - dmin < .02), key=lambda r: r[1])
    fit = [r for r in same if r[1] >= max(sw, sh)]
    return (fit[0] if fit else same[-1])[2]


# ------------------------------------------------------------------ setting the picture
def desktop_env():
    return (os.environ.get('XDG_CURRENT_DESKTOP', '') + ':' + os.environ.get('DESKTOP_SESSION', '')).lower()


def run(*cmd):
    try:
        subprocess.run(cmd, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, timeout=20)
        return True
    except (OSError, subprocess.SubprocessError) as e:
        log('%s failed: %s' % (cmd[0], e))
        return False


def gset(schema, key, value):
    try:
        src = Gio.SettingsSchemaSource.get_default()
        if src is None or src.lookup(schema, True) is None or not src.lookup(schema, True).has_key(key):
            return False
        s = Gio.Settings.new(schema)
        s.set_string(key, value)
        Gio.Settings.sync()
        return True
    except Exception as e:
        log('gsettings %s %s: %s' % (schema, key, e))
        return False


def set_wallpaper(path, target):
    uri = 'file://' + urllib.parse.quote(path)
    de = desktop_env()
    desk, lock = target in ('desktop', 'both'), target in ('lock', 'both')
    if 'kde' in de or 'plasma' in de:
        if desk and shutil.which('plasma-apply-wallpaperimage'):
            run('plasma-apply-wallpaperimage', path)
        if lock and shutil.which('kwriteconfig6' if shutil.which('kwriteconfig6') else 'kwriteconfig5'):
            kw = 'kwriteconfig6' if shutil.which('kwriteconfig6') else 'kwriteconfig5'
            run(kw, '--file', 'kscreenlockerrc', '--group', 'Greeter', '--group', 'Wallpaper', '--group',
                'org.kde.image', '--group', 'General', '--key', 'Image', uri)
        return
    if 'xfce' in de and shutil.which('xfconf-query'):
        if desk:
            out = subprocess.run(['xfconf-query', '-c', 'xfce4-desktop', '-l'], capture_output=True, text=True).stdout
            for prop in (p for p in out.split() if p.endswith('/last-image')):
                run('xfconf-query', '-c', 'xfce4-desktop', '-p', prop, '-s', path)
                run('xfconf-query', '-c', 'xfce4-desktop', '-p', prop.replace('last-image', 'image-style'), '-s', '5')
        return
    if 'cinnamon' in de:
        if desk:
            gset('org.cinnamon.desktop.background', 'picture-uri', uri)
            gset('org.cinnamon.desktop.background', 'picture-options', 'zoom')
        return
    if 'mate' in de:
        if desk:
            gset('org.mate.background', 'picture-filename', path)
            gset('org.mate.background', 'picture-options', 'zoom')
        return
    # GNOME, Ubuntu, Budgie, Unity and most others
    done = False
    if desk:
        done = gset('org.gnome.desktop.background', 'picture-uri', uri)
        gset('org.gnome.desktop.background', 'picture-uri-dark', uri)
        gset('org.gnome.desktop.background', 'picture-options', 'zoom')
    if lock:
        done = gset('org.gnome.desktop.screensaver', 'picture-uri', uri) or done
        gset('org.gnome.desktop.screensaver', 'picture-options', 'zoom')
    if desk and not done and shutil.which('feh'):
        run('feh', '--bg-fill', path)


def notify(title, body):
    if shutil.which('notify-send'):
        subprocess.Popen(['notify-send', '-a', 'Vladstudio Wallpapers', '-i', ICON, title, body],
                         stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


class Theme:
    """Light, dark, or like the desktop."""
    def __init__(self, choice):
        self.choice, self.gs, self.changed = choice, None, None
        try:
            src = Gio.SettingsSchemaSource.get_default()
            sch = src.lookup('org.gnome.desktop.interface', True) if src else None
            if sch and sch.has_key('color-scheme'):
                self.gs = Gio.Settings.new('org.gnome.desktop.interface')
                self.gs.connect('changed::color-scheme', lambda *_: self.apply())
        except Exception as e:
            log('dark mode: %s' % e)
        self.apply()

    def dark(self):
        if self.choice != 'auto':
            return self.choice == 'dark'
        return bool(self.gs) and self.gs.get_string('color-scheme') == 'prefer-dark'

    def apply(self):
        Gtk.Settings.get_default().set_property('gtk-application-prefer-dark-theme', self.dark())
        if self.changed:
            self.changed()


# ------------------------------------------------------------------ small pictures
class Thumbs:
    """A few at a time, the last asked for first."""
    W, H = 240, 150

    def __init__(self, site):
        self.site, self.mem, self.pending, self.queue, self.failed = site, {}, {}, [], {}
        self.dir = os.path.join(CACHE, 'thumbs')
        self.wake = threading.Condition()
        os.makedirs(self.dir, exist_ok=True)
        for _ in range(4):
            threading.Thread(target=self._work, daemon=True).start()

    def get(self, it, ready):
        """The picture if we have it; otherwise None now and the real one through ready(pixbuf) later."""
        slug = it.slug
        if slug in self.mem:
            return self.mem[slug]
        if time.time() - self.failed.get(slug, 0) < 300:
            return None
        if slug in self.pending:
            self.pending[slug].append(ready)
        else:
            self.pending[slug] = [ready]
            with self.wake:
                self.queue.append(slug)
                self.wake.notify()
        return None

    def _work(self):
        while True:
            with self.wake:
                while not self.queue:
                    self.wake.wait()
                slug = self.queue.pop()
            pb, f = None, os.path.join(self.dir, slug + '.jpg')
            try:
                if os.path.exists(f):
                    pb = GdkPixbuf.Pixbuf.new_from_file_at_scale(f, self.W, self.H, False)
                else:
                    loader = GdkPixbuf.PixbufLoader()
                    loader.write(self.site.preview(slug))
                    loader.close()
                    pb = loader.get_pixbuf().scale_simple(self.W, self.H, GdkPixbuf.InterpType.HYPER)
                    pb.savev(f, 'jpeg', ['quality'], ['88'])
            except Exception as e:
                log('thumbnail %s: %s' % (slug, e))
            GLib.idle_add(self._done, slug, pb)

    def _done(self, slug, pb):
        waiting = self.pending.pop(slug, [])
        if pb is None:
            self.failed[slug] = time.time()
            return False
        self.mem[slug] = pb
        for cb in waiting:
            try:
                cb(pb)
            except Exception:
                pass
        return False


# ------------------------------------------------------------------ signing in
class SignIn(Gtk.Window):
    """Shows the site's own sign-in page. The app never sees the password, only the session cookie the site sets."""
    def __init__(self, app, WebKit):
        super().__init__(title='Sign in to vlad.studio')
        self.app, self.busy = app, False
        self.set_icon_name(ICON)
        self.set_default_size(1000, 720)
        self.set_position(Gtk.WindowPosition.CENTER)
        app.web_context = WebKit.WebContext.new_ephemeral()      # must outlive this window: WebKit may still be using it
        self.web = WebKit.WebView.new_with_context(app.web_context)
        self.web.connect('notify::uri', lambda *_: self.arrived())
        self.web.connect('load-changed', lambda *_: self.arrived())
        self.web.connect('decide-policy', self.policy, WebKit)
        self.add(self.web)
        self.web.load_uri(ROOT + '/signin')
        self.show_all()

    def policy(self, web, decision, kind, WebKit):
        """Only the site itself opens in here; other links go to the browser."""
        if kind == WebKit.PolicyDecisionType.RESPONSE:
            return False
        action = decision.get_navigation_action()
        uri = action.get_request().get_uri()
        if kind == WebKit.PolicyDecisionType.NAVIGATION_ACTION and (uri.startswith(ROOT + '/') or not action.is_user_gesture()):
            return False
        decision.ignore()
        if uri.startswith('https://'):
            open_uri(uri)
        return True

    def arrived(self):
        """The site goes to /account once the sign-in has worked."""
        if self.busy or not (self.web.get_uri() or '').startswith(ROOT + '/account'):
            return
        self.busy = True
        GLib.timeout_add(300, self.collect, 0)

    def collect(self, tries):
        """Takes over the session. It can arrive a moment after the page does, so this tries for a few seconds."""
        if self.app.signin is not self:
            return False        # the window was closed

        def result(plan):
            if self.app.signin is not self:
                return
            if plan:
                self.app.signed_in(plan)
                self.destroy()
            elif tries < 8:
                GLib.timeout_add(700, self.collect, tries + 1)
            else:
                self.app.signed_in('')
                self.busy = False

        def got(m, res):
            try:
                rows = []
                for c in m.get_cookies_finish(res):
                    ex = c.get_expires()
                    ex = ex.to_unix() if hasattr(ex, 'to_unix') else None
                    rows.append((c.get_name(), c.get_value(), c.get_domain(), c.get_path(), ex, c.get_secure()))
                self.app.site.set_cookies(rows)
                self.app.bg(self.app.site.plan, result, lambda e: result(''))
            except Exception as e:
                log('sign in: %s' % e)
                GLib.timeout_add(200, lambda: (result(''), False)[1])
        self.web.get_context().get_cookie_manager().get_cookies(ROOT + '/', None, got)
        return False


def open_uri(uri):
    try:
        Gio.AppInfo.launch_default_for_uri(uri, None)
    except GLib.Error as e:
        log('open %s: %s' % (uri, e))


# ------------------------------------------------------------------ the picker window
CSS = """
.wall, .wall scrolledwindow, .wall viewport { background: %(wall)s; color: %(ink)s; }
.wall .dim { color: %(muted)s; }
.wall .pic { background: %(mat)s; border: 3px solid %(frame)s; border-radius: 0; padding: 6px; box-shadow: 0 4px 5px -3px rgba(0,0,0,.5); }
.wall .pic:hover, .wall .pic:focus, .wall .pic.now { border-color: %(accent)s; }
.wall .star { color: %(muted)s; background: none; border: none; box-shadow: none; padding: 0 4px; min-height: 0; font-size: 130%%; }
.wall .star:checked, .wall .star:hover { color: %(accent)s; }
.wall .signin { background: %(accent)s; color: %(on)s; border: none; border-radius: 0; box-shadow: none; text-shadow: none; padding: 6px 14px; }
"""
LIGHT = dict(wall='#e9e6de', ink='#1d211f', muted='#5c625d', mat='#fbfaf6', frame='#2a2622', accent='#1f7a5c', on='#ffffff')
DARK = dict(wall='#191b1a', ink='#ebe8df', muted='#a3a89f', mat='#34372f', frame='#0c0c0b', accent='#d9a441', on='#1d1a12')


class Picker(Gtk.Window):
    def __init__(self, app):
        super().__init__(title='Vladstudio Wallpapers')
        self.app, self.found, self.typing, self.shown = app, {}, 0, None
        self.set_icon_name(ICON)
        self.set_default_size(1180, 820)
        self.get_style_context().add_class('wall')
        hb = Gtk.HeaderBar(show_close_button=True, title='Vladstudio Wallpapers', subtitle='Artwork © Vlad Gerasimov')
        self.set_titlebar(hb)
        nxt = Gtk.Button.new_from_icon_name('media-skip-forward-symbolic', Gtk.IconSize.BUTTON)
        nxt.set_tooltip_text('Next wallpaper')
        nxt.connect('clicked', lambda *_: app.next())
        hb.pack_start(nxt)
        self.favbtn = Gtk.ToggleButton(label='★ Favourites only')
        self.favbtn.connect('toggled', lambda *_: self.filter())
        hb.pack_start(self.favbtn)
        self.search = Gtk.SearchEntry(placeholder_text='Search')
        self.search.connect('search-changed', self.typed)
        self.search.connect('activate', lambda *_: self.look_up('q:' + self.word()))
        hb.pack_end(self.search)
        self.view = Gtk.ComboBoxText()
        for label, key in VIEWS:
            self.view.append(key, label)
        self.view.set_active_id('all')
        self.view.connect('changed', lambda *_: (self.look_up(self.view.get_active_id()), self.filter()))
        hb.pack_end(self.view)

        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=10, margin=14)
        self.top = Gtk.Box(spacing=16)
        box.pack_start(self.top, False, False, 0)
        row = Gtk.Box(spacing=10)
        self.hint = Gtk.Label(xalign=0)
        self.hint.get_style_context().add_class('dim')
        row.pack_start(self.hint, True, True, 0)
        self.signin = Gtk.Button(label='Sign in to vlad.studio…', no_show_all=True)
        self.signin.get_style_context().add_class('signin')
        self.signin.connect('clicked', lambda *_: app.sign_in())
        row.pack_end(self.signin, False, False, 0)
        box.pack_start(row, False, False, 0)
        self.flow = Gtk.FlowBox(homogeneous=True, selection_mode=Gtk.SelectionMode.NONE, column_spacing=6,
                                row_spacing=10, max_children_per_line=10, valign=Gtk.Align.START)
        self.flow.set_filter_func(self._filter)
        self.empty = Gtk.Label(no_show_all=True, margin=40)
        self.empty.get_style_context().add_class('dim')
        inner = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
        inner.pack_start(self.empty, False, False, 0)
        inner.pack_start(self.flow, False, False, 0)
        sc = Gtk.ScrolledWindow(hscrollbar_policy=Gtk.PolicyType.NEVER)
        sc.add(inner)
        box.pack_start(sc, True, True, 0)
        self.add(box)
        self.css = Gtk.CssProvider()
        Gtk.StyleContext.add_provider_for_screen(Gdk.Screen.get_default(), self.css, Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION)
        app.theme.changed = self.paint
        self.paint()
        self.connect('delete-event', lambda *_: self.hide() or True)
        self.refresh()

    def paint(self):
        self.css.load_from_data((CSS % (DARK if self.app.theme.dark() else LIGHT)).encode())

    # -------------------------------------------------- filtering
    def word(self):
        return self.search.get_text().strip().lower()

    def typed(self, *_):
        """Titles are matched while typing; the site is asked about the word after a short pause."""
        self.filter()
        if self.typing:
            GLib.source_remove(self.typing)

        def pause():
            self.typing = 0
            if len(self.word()) >= 3:
                self.look_up('q:' + self.word())
            return False
        self.typing = GLib.timeout_add(700, pause)

    def look_up(self, key):
        if not key.startswith('q:') or len(key) < 3 or key in self.found:
            return
        site = self.app.site

        def done(r):
            self.found[key] = set(r)
            self.filter()
        self.app.bg(lambda: site.all(key[2:], 12), done)

    def _filter(self, child):
        it, s, q, key = child.item, self.app.s, self.word(), self.view.get_active_id()
        if key.startswith('q:'):
            if it.slug not in self.found.get(key, ()):
                return False
        elif (it.slug in s.hidden) != (key == 'hidden') or (key == 'free' and not it.free):
            return False
        if self.favbtn.get_active() and it.slug not in s.favs:
            return False
        return not q or q in it.title.lower() or it.slug in self.found.get('q:' + q, ())

    def filter(self):
        self.flow.invalidate_filter()
        key = self.view.get_active_id()
        n = sum(1 for c in self.flow.get_children() if self._filter(c))
        self.empty.set_text(self.app.progress or 'Fetching the list of wallpapers…' if not self.app.items else
                            'Looking…' if key.startswith('q:') and key not in self.found else 'Nothing here.')
        self.empty.set_visible(n == 0)

    # -------------------------------------------------- pictures
    def card(self, it, caption=None):
        s = self.app.s
        v = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=2, halign=Gtk.Align.START, valign=Gtk.Align.START)
        if caption:
            cap = Gtk.Label(label=caption, xalign=0)
            cap.get_style_context().add_class('dim')
            v.pack_start(cap, False, False, 0)
        img = Gtk.Image()
        img.set_size_request(Thumbs.W, Thumbs.H)

        def first_look(*_):       # drawn for the first time: now the picture is needed
            img.disconnect(img.first)
            pb = self.app.thumbs.get(it, img.set_from_pixbuf)
            if pb:
                img.set_from_pixbuf(pb)
            return False
        img.first = img.connect('draw', first_look)
        btn = Gtk.Button(tooltip_text='Use “%s”' % it.title)
        btn.add(img)
        btn.get_style_context().add_class('pic')
        btn.connect('clicked', lambda *_: self.app.choose(it))
        btn.connect('button-press-event', lambda w, e: e.button == 3 and self.more(it, e))
        v.pack_start(btn, False, False, 0)
        row = Gtk.Box()
        lab = Gtk.Label(xalign=0, ellipsize=Pango.EllipsizeMode.END, max_width_chars=16)
        row.pack_start(lab, True, True, 0)
        star = Gtk.ToggleButton(label='★' if it.slug in s.favs else '☆', active=it.slug in s.favs, tooltip_text='Favourite')
        star.get_style_context().add_class('star')
        star.toggle = star.connect('toggled', lambda b: self.app.set_fav(it, b.get_active()))
        row.pack_end(star, False, False, 0)
        v.pack_start(row, False, False, 0)
        v.item, v.btn, v.lab, v.star = it, btn, lab, star
        self.mark(v)
        return v

    def mark(self, v):
        """Shows on a card whether it is the current one and a favourite."""
        now, fav = v.item.slug == self.app.s.current, v.item.slug in self.app.s.favs
        ctx = v.btn.get_style_context()
        ctx.add_class('now') if now else ctx.remove_class('now')
        v.lab.set_markup(('<b>%s</b>' if now else '%s') % GLib.markup_escape_text(v.item.title))
        with_signal = v.star.toggle
        v.star.handler_block(with_signal)
        v.star.set_active(fav)
        v.star.set_label('★' if fav else '☆')
        v.star.handler_unblock(with_signal)

    def more(self, it, event):
        m = Gtk.Menu()
        hid = it.slug in self.app.s.hidden
        for label, cb in (('Use as wallpaper', lambda: self.app.choose(it)),
                          ('Use in rotation again' if hid else 'Skip this one from now on', lambda: self.app.set_hidden(it, not hid)),
                          ('Save a copy to Pictures', lambda: self.app.save_copy(it)),
                          ('See it on vlad.studio', lambda: open_uri(vlad.BASE + '/wallpaper/' + it.slug))):
            mi = Gtk.MenuItem(label=label)
            mi.connect('activate', lambda _, cb=cb: cb())
            m.append(mi)
        m.attach_to_widget(self, None)
        m.show_all()
        m.popup_at_pointer(event)
        return True

    def refresh(self):
        a = self.app
        for c in self.top.get_children():
            self.top.remove(c)
        cur, prev, up = a.find(a.s.current), a.find(a.s.history[0]) if a.s.history else None, a.upcoming() if a.s.plan else None
        for it, cap in ((prev, 'Previous'), (cur, 'Now'), (up, 'Next')):
            if it:
                self.top.pack_start(self.card(it, cap), False, False, 0)
        names = [i.slug for i in a.items]
        if names != self.shown:        # only built again when the list has changed
            self.shown = names
            for c in self.flow.get_children():
                self.flow.remove(c)
            for it in a.items:
                c = Gtk.FlowBoxChild(can_focus=False)
                c.item, c.card = it, self.card(it)
                c.add(c.card)
                self.flow.add(c)
        else:
            for c in self.flow.get_children():
                self.mark(c.card)
        sw, sh = screen_px()
        self.hint.set_text('%d wallpapers · your screen %d×%d gets %s · %s' %
                           (len(a.items), sw, sh, a.size_for_screen().replace('x', '×'), 'click one to use it' if a.s.plan else 'sign in to use them'))
        self.signin.set_visible(not a.s.plan)
        self.show_all()
        self.filter()


# ------------------------------------------------------------------ the tray app
class App:
    def __init__(self):
        self.s = Settings()
        self.progress = None
        self.site = vlad.Site(ROOT, "vladstudio-wallpapers/%s (Linux; +%s)" % (VERSION, REPO), os.path.join(CONF, "session.txt"))
        self.items = cached_list()
        self.list_error = None
        self.retry = 0
        self._upcoming = None
        self.thumbs = Thumbs(self.site)
        self.picker = None
        self.busy = False
        self.signin = None
        self.theme = Theme(self.s.theme)
        if not self.s.autostartAsked:
            self.set_autostart(True)
            self.s.autostartAsked = True
            self.s.save()
        if Indicator is None:
            log('no AppIndicator library; opening the window instead')
            self.ind = None
        else:
            self.ind = Indicator.Indicator.new(APP, ICON, Indicator.IndicatorCategory.APPLICATION_STATUS)
            self.ind.set_status(Indicator.IndicatorStatus.ACTIVE)
            self.ind.set_title('Vladstudio Wallpapers')
        self.build()
        GLib.timeout_add_seconds(2, self.first)
        GLib.timeout_add_seconds(60, self.tick)

    # -------------------------------------------------- helpers
    def find(self, slug):
        return next((i for i in self.items if i.slug == slug), None)

    def bg(self, work, done=None, err=None):
        """Run network work off the main thread, then come back to it."""
        def go():
            try:
                r = work()
                GLib.idle_add(lambda: (done(r) if done else None, False)[1])
            except Exception as e:
                log('error: %s' % e)
                GLib.idle_add(lambda e=e: ((err or self.show_error)(e), False)[1])
        threading.Thread(target=go, daemon=True).start()

    def show_error(self, e):
        if isinstance(e, vlad.SignedOut):
            if self.s.plan:
                self.set('plan', '')
            notify('Sign in to vlad.studio', 'Wallpapers download with your own account. Click the icon and choose Sign in.')
            self.show()
        else:
            notify('Vladstudio Wallpapers', 'That did not work (%s)' % e)

    def show(self):
        self.build()
        if self.picker and self.picker.get_visible():
            self.picker.refresh()

    def refresh_list(self):
        def at(n, of):
            self.progress = 'Fetching the list of wallpapers… page %d of %d' % (n, of)
            GLib.idle_add(lambda: (self.picker and not self.items and self.picker.filter(), False)[1])
        try:
            now = int(time.time())
            full = now - self.s.full > 14 * 86400      # all of it the first time and every second week
            rows = self.site.update([vars(i) for i in self.items], full, now, at)
            if full:
                self.s.full = now
            self.list_error = None
            return save_list(rows)
        except Exception as e:
            self.list_error = str(e)
            log('list failed: %s' % e)
            return None

    def got_list(self, items):
        if items:
            self.items = items
            self.s.save()
        self.show()

    def size_for_screen(self):
        return self.s.size if self.s.size in SIZES else best_size(SIZES, *screen_px())

    # -------------------------------------------------- the account
    def premium(self):
        return self.s.plan.lower() == 'premium'

    def sign_in(self):
        for v in ('4.1', '4.0'):
            try:
                gi.require_version('WebKit2', v)
                from gi.repository import WebKit2
                break
            except (ValueError, ImportError):
                WebKit2 = None
        if WebKit2 is None:
            return notify('Sign in', 'Install the package gir1.2-webkit2-4.1 to sign in')
        if self.signin:
            return self.signin.present()
        self.signin = SignIn(self, WebKit2)
        self.signin.connect('destroy', lambda *_: setattr(self, 'signin', None))

    def signed_in(self, plan):
        self.s.plan = plan
        self.s.save()
        self.show()
        notify('Vladstudio Wallpapers', 'The sign-in did not go through' if not plan else 'Signed in with your premium account'
               if self.premium() else 'Signed in. A free account gets the free wallpapers.')
        if plan and not self.s.current and self.items:
            self.apply(self.take_upcoming())

    def check_account(self):
        def done(plan):
            was, self.s.plan = self.s.plan, plan
            self.s.save()
            self.show()
            if was and not plan:
                self.show_error(vlad.SignedOut())
        self.bg(self.site.plan, done, lambda e: None)

    def sign_out(self):
        self.site.sign_out()
        self.set('plan', '')
        self.show()

    # -------------------------------------------------- choosing
    def pick_next(self):
        s = self.s
        mine = [i for i in self.items if self.premium() or i.free]      # a free account gets the free ones
        pool = [i for i in mine if i.slug not in s.hidden]
        if s.favOnly and s.favs:
            f = [i for i in pool if i.slug in s.favs]
            pool = f or pool
        if not pool:
            pool = mine
        if not pool:
            return None
        if s.newFirst:
            for i in pool:
                if i.time and i.slug not in s.ever:
                    return i
        if s.order == 'order':
            at = next((k for k, i in enumerate(pool) if i.slug == s.current), -1)
            return pool[(at + 1) % len(pool)]
        left = [i for i in pool if i.slug not in s.done and i.slug != s.current]
        if not left:
            s.done = []
            left = [i for i in pool if i.slug != s.current] or pool
        return random.choice(left)

    def upcoming(self):
        u = self.find(self._upcoming.slug) if self._upcoming else None
        s = self.s
        if u is None or u.slug == s.current or not (self.premium() or u.free) or u.slug in s.hidden or (s.favOnly and s.favs and u.slug not in s.favs):
            u = self.pick_next()
        self._upcoming = u
        return u

    def take_upcoming(self):
        u = self.upcoming()
        self._upcoming = None
        return u

    def apply(self, it, push_history=True, then=None):
        if not it or self.busy:
            return
        self.busy = True
        key = self.size_for_screen()

        def done(path):
            self.busy = False
            set_wallpaper(path, self.s.target)
            s = self.s
            if push_history and s.current and s.current != it.slug:
                s.history = ([s.current] + [h for h in s.history if h != s.current])[:30]
            s.current = it.slug
            s.lastChange = int(time.time())
            if it.slug not in s.done:
                s.done.append(it.slug)
            if it.slug not in s.ever:
                s.ever.append(it.slug)
            s.save()
            log('wallpaper: %s (%s)' % (it.slug, key))
            self.show()
            if then:
                then(it)

        def err(e):
            self.busy = False
            self.show_error(e)
        self.bg(lambda: download(self.site, it.slug, key), done, err)

    # -------------------------------------------------- actions
    def next(self, *_):
        if not self.s.plan:
            return self.sign_in()
        if not self.items:
            self.bg(self.refresh_list, lambda r: (self.got_list(r), self.next()) if r else self.show_error(self.list_error))
            return
        self.apply(self.take_upcoming(), then=lambda it: notify('Vladstudio Wallpapers', it.title))

    def previous(self, *_):
        s = self.s
        if not s.history:
            return
        it = self.find(s.history[0])
        if not it:
            s.history.pop(0)
            s.save()
            return self.previous()
        cur = s.current
        s.history.pop(0)
        self.apply(it, push_history=False)
        self._upcoming = self.find(cur)      # "Next" goes back to the one you came from

    def choose(self, it):
        self.apply(it) if self.s.plan else self.sign_in()

    def set_hidden(self, it, on):
        s = self.s
        s.hidden = [h for h in s.hidden if h != it.slug] + ([it.slug] if on else [])
        s.save()
        self.show()

    def set_fav(self, it, on):
        s = self.s
        if on and it.slug not in s.favs:
            s.favs.append(it.slug)
        if not on and it.slug in s.favs:
            s.favs.remove(it.slug)
        s.save()
        self.show()

    def skip(self, *_):
        s = self.s
        if s.current and s.current not in s.hidden:
            s.hidden.append(s.current)
            s.save()
        self.next()

    def save_copy(self, it=None):
        it = it or self.find(self.s.current)
        if not it:
            return
        key = self.size_for_screen()

        def done(path):
            pics = GLib.get_user_special_dir(GLib.UserDirectory.DIRECTORY_PICTURES) or os.path.join(HOME, 'Pictures')
            os.makedirs(pics, exist_ok=True)
            dst = os.path.join(pics, os.path.basename(path))
            shutil.copy2(path, dst)
            notify('Saved', dst)
        self.bg(lambda: download(self.site, it.slug, key), done)

    def open_picker(self, *_):
        if not self.picker:
            self.picker = Picker(self)
            if self.ind is None:      # no tray icon available: the window is the app
                self.picker.connect('delete-event', Gtk.main_quit)
        else:
            self.picker.refresh()
        self.picker.present()

    def set_autostart(self, on):
        if on:
            os.makedirs(os.path.dirname(AUTOSTART), exist_ok=True)
            with open(AUTOSTART, 'w') as fh:
                fh.write('[Desktop Entry]\nType=Application\nName=Vladstudio Wallpapers\n'
                         'TryExec=vladstudio-wallpapers\nExec=vladstudio-wallpapers --background\nIcon=%s\nX-GNOME-Autostart-enabled=true\n'
                         'X-GNOME-Autostart-Delay=10\nNoDisplay=false\n' % ICON)
        elif os.path.exists(AUTOSTART):
            os.remove(AUTOSTART)

    def set(self, key, value, then=None):
        self.s[key] = value
        if then:
            then()
        self.s.save()
        self._upcoming = None
        self.show()

    def set_theme(self, key):
        self.theme.choice = key
        self.theme.apply()
        self.set('theme', key)

    # -------------------------------------------------- schedule
    def is_due(self):
        s = self.s
        if s.mode in ('off', 'new'):
            return False
        last = datetime.fromtimestamp(s.lastChange) if s.lastChange else datetime.min
        now = datetime.now()
        if s.mode == 'hours':
            return now - last >= timedelta(hours=s.hours)
        at = now.replace(hour=s.hour, minute=0, second=0, microsecond=0)
        if s.mode == 'daily':
            if now < at:
                at -= timedelta(days=1)
            return last < at
        if s.mode == 'weekly':
            wd = WEEKDAYS.index(s.weekday) if s.weekday in WEEKDAYS else 0
            at -= timedelta(days=(now.weekday() - wd) % 7)
            if at > now:
                at -= timedelta(days=7)
            return last < at
        return False

    def first(self):
        self.s.looked = int(time.time())
        if self.s.plan:
            self.check_account()

        def done(items):
            self.got_list(items)
            if self.s.plan and self.items and (not self.s.current or self.is_due()):
                self.apply(self.take_upcoming())
        self.bg(self.refresh_list, done)
        return False

    def tick(self):
        s = self.s
        if self.busy:
            return True
        if (s.mode == 'new' or s.notify) and time.time() - s.looked > 6 * 3600:      # every six hours is plenty
            s.looked = int(time.time())
            before = {i.slug for i in self.items}

            def done(items):
                self.got_list(items)
                new = [i for i in items or [] if before and i.slug not in before]
                if new and s.notify:
                    notify('New from Vladstudio', new[0].title if len(new) == 1 else '%d new wallpapers. Newest: %s' % (len(new), new[0].title))
                if new and s.mode == 'new' and s.plan:
                    self.apply(new[0])
            self.bg(self.refresh_list, done)
        if s.plan and self.items and self.is_due() and time.time() > self.retry:
            self.retry = time.time() + 900       # if it fails, don't try again every minute
            self.apply(self.take_upcoming())
        return True

    # -------------------------------------------------- the menu
    def build(self):
        if self.ind is None:
            return
        s = self.s
        m = Gtk.Menu()

        def item(label, cb=None, sensitive=True, menu=m):
            mi = Gtk.MenuItem(label=label)
            mi.set_sensitive(sensitive)
            if cb:
                mi.connect('activate', lambda *_: cb())
            menu.append(mi)
            return mi

        def check(label, active, cb, menu=m):
            mi = Gtk.CheckMenuItem(label=label)
            mi.set_active(active)
            mi.connect('toggled', lambda w: cb(w.get_active()))
            menu.append(mi)
            return mi

        def radios(menu, choices):
            group = None
            for label, active, cb in choices:
                mi = Gtk.RadioMenuItem.new_with_label_from_widget(group, label)
                group = group or mi
                mi.set_active(active)
                mi.connect('toggled', lambda w, cb=cb: w.get_active() and cb())
                menu.append(mi)

        def sub(label):
            mi = Gtk.MenuItem(label=label)
            sm = Gtk.Menu()
            mi.set_submenu(sm)
            m.append(mi)
            return sm

        cur = self.find(s.current)
        def small(pb):
            return pb.scale_simple(80, 45, GdkPixbuf.InterpType.BILINEAR)

        def pic(label, it, cb=None, sensitive=True, menu=m):
            """A menu line with a small picture of the wallpaper (filled in when it has been downloaded)."""
            if it is None:
                return item(label, cb, sensitive, menu)
            mi = Gtk.ImageMenuItem(label=label)
            mi.set_always_show_image(True)
            mi.set_sensitive(sensitive)
            pb = self.thumbs.get(it, lambda p: mi.set_image(Gtk.Image.new_from_pixbuf(small(p))))
            if pb:
                mi.set_image(Gtk.Image.new_from_pixbuf(small(pb)))
            if cb:
                mi.connect('activate', lambda *_: cb())
            menu.append(mi)
            return mi

        if not s.plan:
            item('Sign in to vlad.studio…', self.sign_in)
        pic(('Now: ' + cur.title) if cur else 'Vladstudio Wallpapers', cur)
        if self.list_error and not self.items:
            item('No connection to vlad.studio', sensitive=False)
        up = self.upcoming() if self.items and s.plan else None
        nxt = pic(('Next: ' + up.title) if up else 'Next wallpaper', up, self.next)
        prev = self.find(s.history[0]) if s.history else None
        pic(('Previous: ' + prev.title) if prev else 'Previous wallpaper', prev, self.previous, bool(prev))
        item('Browse all wallpapers…', self.open_picker)
        m.append(Gtk.SeparatorMenuItem())
        if cur:
            check('★ Favourite', cur.slug in s.favs, lambda on: self.set_fav(cur, on))
            item('Skip this one (never show again)', self.skip)
            item('Save a copy to Pictures', lambda: self.save_copy())
            m.append(Gtk.SeparatorMenuItem())

        auto = sub('Change automatically')
        radios(auto, [
            ('Never', s.mode == 'off', lambda: self.set('mode', 'off')),
            ('Every hour', s.mode == 'hours' and s.hours == 1, lambda: self.set('mode', 'hours', lambda: s.update(hours=1))),
            ('Every 3 hours', s.mode == 'hours' and s.hours == 3, lambda: self.set('mode', 'hours', lambda: s.update(hours=3))),
            ('Every 6 hours', s.mode == 'hours' and s.hours == 6, lambda: self.set('mode', 'hours', lambda: s.update(hours=6))),
            ('Every day at %02d:00' % s.hour, s.mode == 'daily', lambda: self.set('mode', 'daily')),
            ('Every %s at %02d:00' % (s.weekday, s.hour), s.mode == 'weekly', lambda: self.set('mode', 'weekly')),
            ('When a new one is published', s.mode == 'new', lambda: self.set('mode', 'new')),
        ])
        if s.mode in ('daily', 'weekly'):
            auto.append(Gtk.SeparatorMenuItem())
            hm = Gtk.MenuItem(label='Time of day')
            hsub = Gtk.Menu()
            hm.set_submenu(hsub)
            radios(hsub, [('%02d:00' % h, s.hour == h, lambda h=h: self.set('hour', h)) for h in (0, 6, 7, 8, 9, 12, 18, 21)])
            auto.append(hm)
            if s.mode == 'weekly':
                wm = Gtk.MenuItem(label='Day of the week')
                wsub = Gtk.Menu()
                wm.set_submenu(wsub)
                radios(wsub, [(d, s.weekday == d, lambda d=d: self.set('weekday', d)) for d in WEEKDAYS])
                auto.append(wm)

        on = sub('Use it on')
        radios(on, [('Desktop', s.target == 'desktop', lambda: self.set('target', 'desktop')),
                    ('Lock screen', s.target == 'lock', lambda: self.set('target', 'lock')),
                    ('Desktop and lock screen', s.target == 'both', lambda: self.set('target', 'both'))])

        order = sub('Which one next')
        radios(order, [('Random (no repeats until all are shown)', s.order == 'random', lambda: self.set('order', 'random')),
                       ('In order, newest first', s.order == 'order', lambda: self.set('order', 'order'))])
        order.append(Gtk.SeparatorMenuItem())
        check('New wallpapers first', s.newFirst, lambda v: self.set('newFirst', v), order)
        check('Only favourites (%d)' % len(s.favs), s.favOnly, lambda v: self.set('favOnly', v), order)
        if s.hidden:
            item('Bring back skipped ones (%d)' % len(s.hidden), lambda: self.set('hidden', []), menu=order)

        sz = sub('Picture size')
        sw, sh = screen_px()
        radios(sz, [('Automatic (this screen %d×%d gets %s)' % (sw, sh, best_size(SIZES, sw, sh).replace('x', '×')),
                     s.size == 'auto', lambda: self.set('size', 'auto'))] +
               [('%s (%s)' % (k.replace('x', '×'), n), s.size == k, lambda k=k: self.set('size', k)) for k, n in vlad.SIZES])

        look = sub('Appearance')
        radios(look, [(label, s.theme == key, lambda key=key: self.set_theme(key)) for label, key in (('Auto', 'auto'), ('Light', 'light'), ('Dark', 'dark'))])

        check('Tell me about new wallpapers', s.notify, lambda v: self.set('notify', v))
        check('Start when I log in', os.path.exists(AUTOSTART), lambda v: (self.set_autostart(v), self.build()))
        m.append(Gtk.SeparatorMenuItem())
        item('Artwork © Vlad Gerasimov, vlad.studio', lambda: open_uri(vlad.BASE + '/'))
        item('❤️ Support me on Ko-fi', lambda: open_uri('https://ko-fi.com/jonsolberg'))
        item('Version %s (unofficial), © 2026 Jon Solberg' % VERSION, lambda: open_uri(REPO))
        if s.plan:
            item('Sign out of vlad.studio', self.sign_out)
        item('Quit', Gtk.main_quit)
        m.show_all()
        self.ind.set_secondary_activate_target(None)
        self.ind.set_menu(m)
        self.ind.set_secondary_activate_target(nxt)   # middle-click the icon = next wallpaper
        self.menu = m


def main():
    lock = open(os.path.join(CACHE, 'running.lock'), 'w')
    try:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except OSError:
        # already running: ask it to show the window instead
        open(os.path.join(CACHE, 'show-window'), 'w').close()
        return
    app = App()
    # started from the app menu: show the window; started at login: only the icon in the top bar
    if Indicator is None or '--background' not in sys.argv:
        GLib.idle_add(lambda: (app.open_picker(), False)[1])
    flag = os.path.join(CACHE, 'show-window')

    def poll():
        if os.path.exists(flag):
            os.remove(flag)
            app.open_picker()
        return True
    GLib.timeout_add(700, poll)
    Gtk.main()


if __name__ == '__main__':
    if '--uninstall-autostart' in sys.argv:
        if os.path.exists(AUTOSTART):
            os.remove(AUTOSTART)
        sys.exit(0)
    main()
