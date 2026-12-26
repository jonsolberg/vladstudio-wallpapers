package se.jonsolberg.vladstudio;

import java.util.List;

/** Runs Site.java against tests/mock_site.py: java … SiteTest http://127.0.0.1:PORT */
public class SiteTest {
    static void check(boolean ok, String what) {
        System.out.println((ok ? "ok    " : "FAIL  ") + what);
        if (!ok) System.exit(1);
    }

    public static void main(String[] a) throws Exception {
        String[] cookie = {""};
        Site s = new Site(a[0], "test", new Site.Cookies() {
            public String get(String url) { return cookie[0]; }
            public void set(String url, String v) { cookie[0] = v.split(";")[0]; }
        });
        List<Site.Entry> all = s.all("", 99, null);
        check(all.size() == 60, "whole list, comments left out: " + all.size());
        check(all.get(3).title.equals("Tom & Jerry's no. 3"), "title decoded: " + all.get(3).title);
        check(s.all("free", 99, null).size() == 6, "free list");
        check(s.plan() == null, "signed out");
        try { s.picture("pic_1", "1080x2340"); check(false, "signed out download"); }
        catch (Site.SignedOut e) { check(true, "signed out download refused"); }
        cookie[0] = "session=ok";
        check("Premium".equals(s.plan()), "premium plan");
        for (String size : new String[]{"1080x2340", "1536x2048"}) {
            byte[] b = s.picture("pic_1", size);
            int w = (b[18] & 255) << 8 | b[19] & 255, h = (b[22] & 255) << 8 | b[23] & 255;
            check(size.equals(w + "x" + h), "picture in " + size);
        }
        check("1080x2340".equals(Site.bestSize(1080, 2340)), "Galaxy A56 size");
        check("1290x2796".equals(Site.bestSize(1200, 2670)), "larger phone size");
    }
}
