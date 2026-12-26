# Copyright (C) 2026 Jon Solberg. Licensed under the GNU GPL v3 or later (see LICENSE).
"""Everything that knows how vlad.studio works."""
import html, http.cookiejar, os, re, threading, time, urllib.error, urllib.parse, urllib.request

BASE = 'https://vlad.studio'
SIZES = [('1920x1080', '16:9 Full HD'), ('3840x2160', '16:9 4K UHD'), ('7680x4320', '16:9 8K UHD'),
         ('2560x1600', '16:10 Retina'), ('3840x2400', '16:10 4K+'), ('8000x5000', '16:10 Max 8K'),
         ('2560x1080', '21:9 Ultrawide'), ('3440x1440', '21:9 WQHD'), ('5120x2160', '21:9 5K2K'),
         ('1600x1200', '4:3 UXGA'), ('2048x1536', '4:3 QXGA'), ('4096x3072', '4:3 4K')]
LINK = re.compile(r'''href\s*=\s*["']?(?:https?://[^/"'\s>]+)?/wallpaper/([A-Za-z0-9_.\-]+)(?=["'\s>?#])''')


class SignedOut(Exception):
    def __str__(self):
        return 'sign in to vlad.studio first'


class NotIncluded(Exception):
    def __str__(self):
        return 'this one needs a premium account'


def text(s):
    return re.sub(r'\s+', ' ', html.unescape(re.sub(r'<[^>]*>', ' ', s))).strip()


def parse(page):
    """([(slug, title)], number of pages)"""
    tiles, other = {}, {}
    for m in LINK.finditer(page):
        a, b = max(0, page.rfind('<a', 0, m.start())), page.find('</a>', m.end())
        p = re.search(r'preview\s+([^"<>]+)', page[a:b if b >= 0 else m.end() + 2000])
        slug = m.group(1)
        pretty = slug.replace('_', ' ').replace('-', ' ').strip()
        pretty = pretty[:1].upper() + pretty[1:]
        # links in visitors' comments have no preview picture, so they don't count as part of the list
        (tiles if p else other).setdefault(slug, (text(p.group(1)) if p else '') or pretty)
    n = re.search(r'Page\s+\d+\s+of\s+(\d+)', text(page))
    return list((tiles or other).items()), int(n.group(1)) if n else 1


def is_picture(b):
    return len(b) > 1000 and (b[:2] == b'\xff\xd8' or b[:2] == b'\x89P')


class Site:
    def __init__(self, base, agent, cookie_file):
        self.base, self.agent, self.cookie_file = base, agent, cookie_file
        self.lock = threading.RLock()     # one conversation at a time: the picture size is part of the session
        self.jar = http.cookiejar.LWPCookieJar(cookie_file)
        try:
            self.jar.load(ignore_discard=True)
        except (OSError, http.cookiejar.LoadError):
            pass
        self.opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(self.jar))

    # ---------------------------------------------- session
    def save(self):
        try:
            os.close(os.open(self.cookie_file, os.O_CREAT | os.O_WRONLY, 0o600))   # only readable by the user
            os.chmod(self.cookie_file, 0o600)
            self.jar.save(ignore_discard=True)
        except OSError:
            pass

    def set_cookies(self, cookies):
        """cookies: (name, value, domain, path, expires or None, secure)"""
        self.jar.clear()
        for name, value, domain, path, expires, secure in cookies:
            self.jar.set_cookie(http.cookiejar.Cookie(0, name, value, None, False, domain, domain.startswith('.'), domain.startswith('.'),
                                                      path or '/', True, secure, expires, expires is None, None, None, {}))
        self.save()

    def sign_out(self):
        self.jar.clear()
        if os.path.exists(self.cookie_file):
            os.remove(self.cookie_file)

    # ---------------------------------------------- network
    def get(self, url):
        req = urllib.request.Request(url, headers={'User-Agent': self.agent})
        try:
            with self.opener.open(req, timeout=60) as r:
                data, setc = r.read(), r.headers.get('Set-Cookie')
        except urllib.error.HTTPError as e:
            if e.code == 401:
                raise SignedOut()
            raise
        if setc:
            self.save()
        return data

    def html(self, path):
        return self.get(self.base + path).decode('utf-8', 'replace')

    # ---------------------------------------------- the list
    def page(self, flt, n):
        return parse(self.html('/wallpapers/1/169-Full-HD?filter=%s&page=%d' % (urllib.parse.quote(flt, safe=''), n)))

    def all(self, flt, max_pages, progress=None):
        with self.lock:
            out, n, pages = {}, 1, 1
            while n <= min(pages, max_pages):
                if n > 1:
                    time.sleep(.2)        # go easy on the site
                items, p = self.page(flt, n)
                pages = max(pages, p)
                for slug, title in items:
                    out.setdefault(slug, title)
                if progress:
                    progress(n, min(pages, max_pages))
                n += 1
            return out

    def update(self, old, full, now, progress=None):
        """Brings a list of dicts up to date, newest first: all of it, or only the pages with something new."""
        with self.lock:
            known = {i['slug']: i for i in old}
            if full or not old:
                every = self.all('', 100, progress)
                if not every:
                    raise RuntimeError('the site’s page looks different than expected')
                free = self.all('free', 10)
                return [dict(slug=s, title=t, free=s in free, time=known[s]['time'] if s in known else now if old else 0) for s, t in every.items()]
            added, n, pages = {}, 1, 1
            while n <= pages:
                items, pages = self.page('', n)
                if not items:
                    raise RuntimeError('the site’s page looks different than expected')
                added.update((s, t) for s, t in items if s not in known)
                if any(s in known for s, _ in items):
                    break
                n += 1
                time.sleep(.2)
            return [dict(slug=s, title=t, free=False, time=now) for s, t in added.items()] + old

    # ---------------------------------------------- account and pictures
    @staticmethod
    def signed_in(page):
        return 'Sign out' in page or '/account"' in page or "/account'" in page

    def plan(self):
        """The account's plan, for example 'Premium', or '' when signed out."""
        with self.lock:
            h = self.html('/account')
            if not self.signed_in(h):
                return ''
            m = re.search(r'Your plan:\s*([A-Za-z]+)', text(h))
            return m.group(1) if m else 'Free'

    def picture(self, slug, size):
        """The full picture. The site remembers the chosen size in the session, so it is set just before downloading."""
        with self.lock:
            name = dict(SIZES).get(size, SIZES[0][1])
            w, h = size.split('x')
            q = urllib.parse.urlencode(dict(redirect='/wallpaper/' + slug, m=name, w=w, h=h, t=1))
            page = self.html('/change-size/1?' + q)
            data = self.get(self.base + '/wallpaper-image/' + slug)
            if is_picture(data):
                return data
            raise NotIncluded() if self.signed_in(page) else SignedOut()

    def preview(self, slug):
        return self.get('https://files.vlad.studio/joy/%s/preview/1280x800.jpg' % slug)
