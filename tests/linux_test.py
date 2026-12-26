"""Runs the Linux app against tests/mock_site.py (in a virtual screen): signs in through the real window, downloads, changes wallpaper.
VLADSTUDIO_TEST_SITE=http://127.0.0.1:8099 xvfb-run python3 tests/linux_test.py"""
import functools, os, sys, tempfile, time
print = functools.partial(print, flush=True)
home = tempfile.mkdtemp()
for k, d in (('XDG_CONFIG_HOME', 'c'), ('XDG_DATA_HOME', 'd'), ('XDG_CACHE_HOME', 'k')):
    os.environ[k] = os.path.join(home, d)
here = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(here, '../linux/usr/share/vladstudio-wallpapers'))
import wallpapers as w
from gi.repository import Gtk, GdkPixbuf

applied = []
w.set_wallpaper = lambda path, target: applied.append(path)
w.notify = lambda *a: print('      notification:', *a)


def wait(test, what, seconds=40):
    until = time.time() + seconds
    while not test() and time.time() < until:
        while Gtk.events_pending():
            Gtk.main_iteration()
        time.sleep(.01)
    print('ok   ' if test() else 'FAIL ', what)
    if not test():
        os._exit(1)


def size(path):
    p = GdkPixbuf.Pixbuf.new_from_file(path)
    return '%dx%d' % (p.get_width(), p.get_height())


app = w.App()
app.thumbs.site = type('S', (), {'preview': staticmethod(lambda slug: (_ for _ in ()).throw(OSError('no previews in the test')))})
app.open_picker()
wait(lambda: len(app.items) == 60, 'list of wallpapers')
wait(lambda: app.items[3].title == "Tom & Jerry's no. 3" and sum(i.free for i in app.items) == 6, 'titles and free ones')
late, real = [], app.site.set_cookies
app.site.set_cookies = lambda rows: (late.append(1), real(rows if len(late) > 2 else []))      # the session shows up late
app.next()
wait(lambda: app.signin is not None, 'asks to sign in')
wait(lambda: app.s.plan == 'Premium', 'signed in through the window, session arriving late')
wait(lambda: len(applied) == 1 and app.s.current, 'first wallpaper')
wait(lambda: size(applied[0]) == app.size_for_screen(), 'size ' + app.size_for_screen())
app.s.size = '2560x1600'
app.choose(app.items[5])
wait(lambda: app.s.current == 'pic_5' and size(applied[-1]) == '2560x1600', 'chosen wallpaper, other size')
app.previous()
wait(lambda: app.s.current != 'pic_5', 'previous')
again = w.vlad.Site(w.ROOT, 'test', app.site.cookie_file)
wait(lambda: again.plan() == 'Premium', 'session kept after a restart')
wait(lambda: os.stat(app.site.cookie_file).st_mode & 0o77 == 0, 'session file is private')
app.picker.search.set_text('no. 3')
wait(lambda: sum(app.picker._filter(c) for c in app.picker.flow.get_children()) == 1, 'search')
app.picker.search.set_text('')
app.picker.view.set_active_id('q:nature')
wait(lambda: 'q:nature' in app.picker.found, 'theme looked up on the site')
app.set_fav(app.items[2], True)
app.picker.view.set_active_id('all')
app.picker.favbtn.set_active(True)
wait(lambda: sum(app.picker._filter(c) for c in app.picker.flow.get_children()) == 1, 'favourites')
app.sign_out()
app.choose(app.items[7])
wait(lambda: app.signin is not None, 'asks again after signing out')
app.signin.destroy()
app.s.plan = 'Premium'
n = len(applied)
app.site.sign_out()
app.choose(app.items[8])
wait(lambda: app.s.plan == '' and not app.busy and len(applied) == n, 'lost session is noticed')
os._exit(0)
