/*
 * Vladstudio Wallpapers – Android app (unofficial).
 * Copyright (C) 2026 Jon Solberg. Licensed under the GNU GPL v3 (see LICENSE).
 */
package se.jonsolberg.vladstudio;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/** Everything that knows how vlad.studio works. Plain Java, so tests/SiteTest.java can run it without Android. */
final class Site {
    static final String BASE = "https://vlad.studio";

    /** Where the session lives: the WebView's cookies, so signing in there signs in the app. */
    interface Cookies {
        String get(String url);
        void set(String url, String setCookie);
    }

    interface Progress { void at(int page, int pages); }

    /** The site asks for a sign-in. */
    static final class SignedOut extends IOException {
        SignedOut() { super("Sign in to vlad.studio first"); }
    }

    /** Signed in, but the account doesn't include this wallpaper. */
    static final class NotIncluded extends IOException {
        NotIncluded() { super("this one needs a premium account"); }
    }

    static final class Entry {
        final String slug, title;
        Entry(String slug, String title) { this.slug = slug; this.title = title; }
    }

    static final class Page {
        final List<Entry> items = new ArrayList<>();
        int pages = 1;
    }

    /** Sizes offered for phones and tablets: width, height and the name the site gives them. */
    static final String[][] SIZES = {
            {"1080", "2340", "Phone HD+"}, {"1290", "2796", "Phone Pro Max"}, {"2160", "4680", "Phone Ultra 2x"},
            {"1536", "2048", "Tablet Retina"}, {"2048", "2732", "iPad Pro"}, {"3072", "4096", "Tablet Ultra"}};

    private final String base, agent;
    private final Cookies jar;

    Site(String base, String agent, Cookies jar) {
        this.base = base;
        this.agent = agent;
        this.jar = jar;
    }

    static String thumb(String slug) {
        return "https://files.vlad.studio/joy/" + slug + "/preview/1280x800.jpg";
    }

    /** The closest shape first, then the smallest size that is at least as wide as the screen. */
    static String bestSize(int w, int h) {
        int sw = Math.min(w, h), sh = Math.max(w, h);
        double want = Math.log((double) sh / Math.max(1, sw)), near = Double.MAX_VALUE;
        for (String[] s : SIZES) near = Math.min(near, Math.abs(ratio(s) - want));
        String best = null;
        for (String[] s : SIZES) {
            if (Math.abs(ratio(s) - want) - near > .02) continue;
            best = s[0] + "x" + s[1];
            if (Integer.parseInt(s[0]) >= sw) break;
        }
        return best;
    }

    private static double ratio(String[] s) {
        return Math.log(Double.parseDouble(s[1]) / Double.parseDouble(s[0]));
    }

    // ------------------------------------------------------------------ the list

    private static final Pattern LINK = Pattern.compile(
            "href\\s*=\\s*[\"']?(?:https?://[^/\"'\\s>]+)?/wallpaper/([A-Za-z0-9_.\\-]+)(?=[\"'\\s>?#])");
    private static final Pattern PREVIEW = Pattern.compile("preview\\s+([^\"<>]+)");
    private static final Pattern PAGES = Pattern.compile("Page\\s+\\d+\\s+of\\s+(\\d+)");

    static Page parse(String html) {
        List<Entry> tiles = new ArrayList<>(), other = new ArrayList<>();
        Matcher m = LINK.matcher(html);
        while (m.find()) {
            int from = Math.max(0, html.lastIndexOf("<a", m.start())), to = html.indexOf("</a>", m.end());
            String a = html.substring(from, to < 0 ? Math.min(html.length(), m.end() + 2000) : to);
            Matcher p = PREVIEW.matcher(a);
            // Links in visitors' comments have no preview picture, so they don't count as part of the list.
            if (p.find()) tiles.add(new Entry(m.group(1), text(p.group(1))));
            else other.add(new Entry(m.group(1), pretty(m.group(1))));
        }
        Page r = new Page();
        Set<String> seen = new HashSet<>();
        for (Entry e : tiles.isEmpty() ? other : tiles) {
            if (seen.add(e.slug)) r.items.add(e.title.isEmpty() ? new Entry(e.slug, pretty(e.slug)) : e);
        }
        Matcher n = PAGES.matcher(text(html));
        if (n.find()) r.pages = Integer.parseInt(n.group(1));
        return r;
    }

    private static String pretty(String slug) {
        String t = slug.replace('_', ' ').replace('-', ' ').trim();
        return t.isEmpty() ? slug : Character.toUpperCase(t.charAt(0)) + t.substring(1);
    }

    /** Text without tags and with the usual character codes decoded. */
    static String text(String html) {
        String t = html.replaceAll("<[^>]*>", " ").replace("&nbsp;", " ").replace("&quot;", "\"").replace("&lt;", "<").replace("&gt;", ">")
                .replace("&apos;", "'");
        Matcher m = Pattern.compile("&#(x?)([0-9a-fA-F]{1,6});").matcher(t);
        StringBuffer b = new StringBuffer();
        while (m.find()) {
            String c;
            try {
                c = new String(Character.toChars(Integer.parseInt(m.group(2), m.group(1).isEmpty() ? 10 : 16)));
            } catch (IllegalArgumentException e) {
                c = "";
            }
            m.appendReplacement(b, Matcher.quoteReplacement(c));
        }
        return m.appendTail(b).toString().replace("&amp;", "&").replaceAll("\\s+", " ").trim();
    }

    Page page(String filter, int n) throws IOException {
        return parse(html("/wallpapers/1/169-Full-HD?filter=" + enc(filter) + "&page=" + n));
    }

    /** All pages for a tag, search word or one of the site's own filters (free, favorites, best). */
    List<Entry> all(String filter, int maxPages, Progress progress) throws IOException {
        List<Entry> out = new ArrayList<>();
        Set<String> seen = new HashSet<>();
        int pages = 1;
        for (int n = 1; n <= Math.min(pages, maxPages); n++) {
            if (n > 1) pause();
            Page p = page(filter, n);
            pages = Math.max(pages, p.pages);
            for (Entry e : p.items) if (seen.add(e.slug)) out.add(e);
            if (progress != null) progress.at(n, Math.min(pages, maxPages));
        }
        return out;
    }

    /** A short breath between requests, to go easy on the site. */
    static void pause() {
        try { Thread.sleep(200); } catch (InterruptedException e) { Thread.currentThread().interrupt(); }
    }

    // ------------------------------------------------------------------ account and pictures

    /** The account's plan, for example "Premium", or null when signed out. */
    String plan() throws IOException {
        String h = html("/account");
        if (!signedIn(h)) return null;
        Matcher m = Pattern.compile("Your plan:\\s*([A-Za-z]+)").matcher(text(h));
        return m.find() ? m.group(1) : "Free";
    }

    private static boolean signedIn(String html) {
        return html.contains("Sign out") || html.contains("/account\"") || html.contains("/account'");
    }

    /** The full picture. The site remembers the chosen size in the session, so it is set just before downloading. */
    byte[] picture(String slug, String size) throws IOException {
        String[] s = SIZES[0];
        for (String[] x : SIZES) if ((x[0] + "x" + x[1]).equals(size)) s = x;
        String page = html("/change-size/m?redirect=" + enc("/wallpaper/" + slug) + "&m=" + enc(s[2]) + "&w=" + s[0] + "&h=" + s[1] + "&t=m");
        byte[] b = get(base + "/wallpaper-image/" + slug);
        if (isPicture(b)) return b;
        if (!signedIn(page)) throw new SignedOut();
        throw new NotIncluded();
    }

    static boolean isPicture(byte[] b) {
        return b.length > 1000 && ((b[0] == (byte) 0xFF && b[1] == (byte) 0xD8) || (b[0] == (byte) 0x89 && b[1] == 'P'));
    }

    // ------------------------------------------------------------------ network

    private static String enc(String s) throws IOException {
        return URLEncoder.encode(s, "UTF-8");
    }

    private String html(String path) throws IOException {
        return new String(get(base + path), StandardCharsets.UTF_8);
    }

    /** Follows redirects itself, so cookies set along the way are kept. */
    private byte[] get(String url) throws IOException {
        for (int hop = 0; hop < 8; hop++) {
            HttpURLConnection h = (HttpURLConnection) new URL(url).openConnection();
            try {
                h.setInstanceFollowRedirects(false);
                h.setConnectTimeout(15000);
                h.setReadTimeout(60000);
                h.setRequestProperty("User-Agent", agent);
                String c = jar.get(url);
                if (c != null && !c.isEmpty()) h.setRequestProperty("Cookie", c);
                int code = h.getResponseCode();
                for (Map.Entry<String, List<String>> e : h.getHeaderFields().entrySet()) {
                    if ("Set-Cookie".equalsIgnoreCase(e.getKey())) for (String v : e.getValue()) jar.set(url, v);
                }
                String to = h.getHeaderField("Location");
                if (code >= 300 && code < 400 && to != null) {
                    url = new URL(new URL(url), to).toString();
                    if (!url.startsWith("https://") && !url.startsWith(base + "/")) throw new IOException("unexpected address");
                    continue;
                }
                if (code == 401) throw new SignedOut();
                if (code != 200) throw new IOException("HTTP " + code);
                return readAll(h.getInputStream());
            } finally {
                h.disconnect();
            }
        }
        throw new IOException("too many redirects");
    }

    static byte[] readAll(InputStream in) throws IOException {
        try (InputStream i = in) {
            ByteArrayOutputStream o = new ByteArrayOutputStream();
            byte[] b = new byte[16384];
            int n;
            while ((n = i.read(b)) > 0) o.write(b, 0, n);
            return o.toByteArray();
        }
    }
}
