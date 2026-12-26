"""A tiny stand-in for vlad.studio with invented wallpapers, for testing the apps offline: python3 mock_site.py PORT"""
import re, sys, struct, zlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import urlparse, parse_qs
ALL = [("pic_%d" % i, "Tom &amp; Jerry&#039;s no. %d" % i if i == 3 else "Picture %d" % i) for i in range(60)]
SIZE = {}
def png(w, h):
    c = lambda t, d: struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d))
    raw = b"".join(b"\0" + bytes((x * y) % 251 for x in range(w)) for y in range(h))
    return b"\x89PNG\r\n\x1a\n" + c(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 0, 0, 0, 0)) + c(b"IDAT", zlib.compress(raw)) + c(b"IEND", b"")
class H(BaseHTTPRequestHandler):
    def log_message(self, *a): pass
    def out(self, body, code=200, ctype="text/html; charset=utf-8", **h):
        b = body if isinstance(body, bytes) else body.encode()
        self.send_response(code); self.send_header("Content-Type", ctype); self.send_header("Content-Length", str(len(b)))
        for k, v in h.items(): self.send_header(k.replace("_", "-"), v)
        self.end_headers(); self.wfile.write(b)
    def do_GET(self):
        u = urlparse(self.path); q = parse_qs(u.query, keep_blank_values=True); p = u.path
        user = "session=ok" in (self.headers.get("Cookie") or "")
        nav = '<a href="/account">Your account</a>' if user else '<a href="/signin">Sign in</a>'
        if p == "/signin": return self.out('<title>Sign in</title><script>setTimeout(()=>location="/do-signin",300)</script>')
        if p == "/do-signin": return self.out("", 302, Location="/account", Set_Cookie="session=ok; Path=/; HttpOnly")
        if p == "/account":
            if not user: return self.out("", 302, Location="/signin")
            return self.out(nav + '<button>Sign out</button><h3>Your plan:</h3> <div>Premium</div>')
        if p.startswith("/wallpapers"):
            f = q.get("filter", [""])[0]; n = int(q.get("page", ["1"])[0] or 1)
            L = ALL[::10] if f == "free" else ALL if not f else [x for x in ALL if f in x[0]]
            pages = max(1, -(-len(L) // 24))
            t = "".join('<a class="x" href="/wallpaper/%s"><div>%s</div><img alt="preview %s"></a>' % (s, a, a) for s, a in L[(n-1)*24:n*24])
            return self.out(nav + t + '<p>nice <a href="/wallpaper/from_a_comment">From a comment</a></p><div>Page %d of <b>%d</b></div>' % (n, pages))
        if p.startswith("/change-size"):
            SIZE["s"] = (int(q["w"][0]), int(q["h"][0])); return self.out("", 302, Location=q["redirect"][0])
        if p.startswith("/wallpaper-image/"):
            if not user: return self.out("", 302, Location="/signin")
            return self.out(png(*SIZE["s"]), ctype="image/png")
        if p.startswith("/wallpaper/"): return self.out(nav + ("<button>Download wallpaper</button>" if user else "Sign up FREE"))
        self.out("404", 404)
if __name__ == "__main__": ThreadingHTTPServer(("127.0.0.1", int(sys.argv[1])), H).serve_forever()
