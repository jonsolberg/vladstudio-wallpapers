/*
 * Vladstudio Wallpapers – Android app (unofficial).
 * Copyright (C) 2026 Jon Solberg. Licensed under the GNU GPL v3 (see LICENSE).
 */
package se.jonsolberg.vladstudio;

import android.Manifest;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.WallpaperManager;
import android.app.job.JobInfo;
import android.app.job.JobScheduler;
import android.content.ComponentName;
import android.content.ContentValues;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.content.res.Configuration;
import android.net.ConnectivityManager;
import android.net.NetworkCapabilities;
import android.net.Uri;
import android.os.Environment;
import android.provider.MediaStore;
import android.view.WindowManager;
import android.webkit.CookieManager;
import android.app.Notification;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Calendar;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Random;
import java.util.Set;

/** Everything the app does apart from showing the page: settings, the list from the site, changing the wallpaper. */
final class Core {
    /** The whole list is read again this often; in between only what is new. */
    private static final long FULL_LIST_MS = 14L * 86400_000;
    private static final int JOB_ID = 1;
    private static final String CHANNEL = "new";
    private static final Object LOCK = new Object();
    /** One conversation with the site at a time: the picture size is part of the session. */
    private static final Object NET = new Object();

    private Core() { }

    // ------------------------------------------------------------------ settings

    private static SharedPreferences prefs(Context c) {
        return c.getSharedPreferences("vladstudio", Context.MODE_PRIVATE);
    }

    /** All settings and history as one JSON object (the page reads it with Android.state()). */
    static JSONObject state(Context c) {
        JSONObject s;
        try {
            s = new JSONObject(prefs(c).getString("state", "{}"));
        } catch (JSONException e) {
            s = new JSONObject();
        }
        try {
            def(s, "mode", "daily");
            def(s, "hours", 3);
            def(s, "hour", 7);
            def(s, "weekday", Calendar.MONDAY);
            def(s, "target", "both");
            def(s, "order", "random");
            def(s, "favOnly", false);
            def(s, "newFirst", true);
            def(s, "wifiOnly", false);
            def(s, "notifyNew", false);
            def(s, "favs", new JSONArray());
            def(s, "hidden", new JSONArray());
            def(s, "history", new JSONArray());
            def(s, "current", "");
            def(s, "seen", 0L);
            def(s, "plan", "");
            def(s, "size", "auto");
            def(s, "theme", "auto");
            def(s, "asked", false);
            def(s, "lastChange", 0L);
        } catch (JSONException ignored) { }
        return s;
    }

    private static void def(JSONObject s, String k, Object v) throws JSONException {
        if (!s.has(k)) s.put(k, v);
    }

    /** The state plus a few values that are computed, not stored. */
    static String stateForPage(Context c) {
        JSONObject s = state(c);
        try {
            s.put("next", nextChange(s));
            s.put("version", versionName(c));
            s.put("dark", dark(c));
            s.put("autoSize", autoSize(c));
            s.put("notifyAllowed", notificationsAllowed(c));
        } catch (JSONException ignored) { }
        return s.toString();
    }

    static String versionName(Context c) {
        try {
            return c.getPackageManager().getPackageInfo(c.getPackageName(), 0).versionName;
        } catch (PackageManager.NameNotFoundException e) {
            return "";
        }
    }

    /** Whether the app should be dark: as chosen, or like the phone. */
    static boolean dark(Context c) {
        String t = state(c).optString("theme", "auto");
        if (!"auto".equals(t)) return "dark".equals(t);
        int night = c.getApplicationContext().getResources().getConfiguration().uiMode & Configuration.UI_MODE_NIGHT_MASK;
        return night == Configuration.UI_MODE_NIGHT_YES;
    }

    static void save(Context c, JSONObject s) {
        prefs(c).edit().putString("state", s.toString()).apply();
    }

    /** A setting changed from the page. Values arrive as strings. */
    static void set(Context c, String key, String value) {
        synchronized (LOCK) {
            JSONObject s = state(c);
            try {
                switch (key) {
                    case "hours": case "hour": case "weekday":
                        s.put(key, Integer.parseInt(value));
                        break;
                    case "favOnly": case "newFirst": case "wifiOnly": case "notifyNew":
                        s.put(key, Boolean.parseBoolean(value));
                        break;
                    case "seen":
                        s.put(key, Long.parseLong(value));
                        break;
                    case "mode":
                        s.put(key, value);
                        s.put("lastChange", System.currentTimeMillis());   // count the new interval from now
                        break;
                    default:
                        s.put(key, value);
                }
            } catch (JSONException | NumberFormatException ignored) { }
            save(c, s);
        }
        schedule(c);
    }

    /** Adds or removes a name in the favs or hidden list. Returns true if it is now in the list. */
    static boolean toggle(Context c, String list, String name) {
        synchronized (LOCK) {
            JSONObject s = state(c);
            JSONArray a = s.optJSONArray(list);
            if (a == null) a = new JSONArray();
            JSONArray out = new JSONArray();
            boolean found = false;
            for (int i = 0; i < a.length(); i++) {
                if (name.equals(a.optString(i))) found = true; else out.put(a.optString(i));
            }
            if (!found) out.put(name);
            try { s.put(list, out); } catch (JSONException ignored) { }
            save(c, s);
            return !found;
        }
    }

    private static Set<String> setOf(JSONArray a) {
        Set<String> r = new HashSet<>();
        if (a != null) for (int i = 0; i < a.length(); i++) r.add(a.optString(i));
        return r;
    }

    // ------------------------------------------------------------------ the list from the site

    static final class Item {
        final String name, title;
        final boolean free;
        final long time;   // seconds; when the app first saw it, 0 for those that were there from the start

        Item(String name, String title, boolean free, long time) {
            this.name = name;
            this.title = title;
            this.free = free;
            this.time = time;
        }

        JSONObject json() throws JSONException {
            return new JSONObject().put("name", name).put("title", title).put("free", free).put("time", time).put("url", Site.thumb(name));
        }
    }

    private static Site site(Context c) {
        CookieManager cm = CookieManager.getInstance();
        return new Site(Site.BASE, "vladstudio-wallpapers/" + versionName(c) + " (Android; +https://github.com/jonsolberg/vladstudio-wallpapers)",
                new Site.Cookies() {
                    @Override public String get(String url) { return cm.getCookie(url); }
                    @Override public void set(String url, String v) { cm.setCookie(url, v); }
                });
    }

    private static File listFile(Context c) {
        return new File(c.getFilesDir(), "list.json");
    }

    private static JSONObject stored(Context c) {
        try {
            return new JSONObject(new String(Site.readAll(new FileInputStream(listFile(c))), StandardCharsets.UTF_8));
        } catch (IOException | JSONException e) {
            return new JSONObject();
        }
    }

    /** The list from last time, newest first, without touching the network. */
    static List<Item> cached(Context c) {
        List<Item> out = new ArrayList<>();
        JSONArray a = stored(c).optJSONArray("items");
        for (int i = 0; a != null && i < a.length(); i++) {
            JSONObject o = a.optJSONObject(i);
            if (o != null) out.add(new Item(o.optString("name"), o.optString("title"), o.optBoolean("free"), o.optLong("time")));
        }
        return out;
    }

    /** Brings the list up to date: usually one page, now and then all of them. */
    static List<Item> fetchList(Context c, Site.Progress progress) throws IOException, JSONException {
        synchronized (NET) {
            Site site = site(c);
            List<Item> old = cached(c);
            Map<String, Item> known = new HashMap<>();
            for (Item it : old) known.put(it.name, it);
            long full = stored(c).optLong("full"), now = System.currentTimeMillis();
            List<Item> items = new ArrayList<>();
            if (old.isEmpty() || now - full > FULL_LIST_MS) {
                List<Site.Entry> all = site.all("", 100, progress);
                if (all.isEmpty()) throw new IOException("the site’s page looks different than expected");
                Set<String> free = new HashSet<>();
                for (Site.Entry e : site.all("free", 10, null)) free.add(e.slug);
                for (Site.Entry e : all) {
                    Item k = known.get(e.slug);
                    items.add(new Item(e.slug, e.title, free.contains(e.slug), k != null ? k.time : old.isEmpty() ? 0 : now / 1000));
                }
                full = now;
            } else {
                Set<String> added = new HashSet<>();
                int pages = 1;
                for (int n = 1; n <= pages; n++) {
                    if (n > 1) Site.pause();
                    Site.Page p = site.page("", n);
                    if (p.items.isEmpty()) throw new IOException("the site’s page looks different than expected");
                    boolean allNew = true;
                    for (Site.Entry e : p.items) {
                        if (known.containsKey(e.slug)) allNew = false;
                        else if (added.add(e.slug)) items.add(new Item(e.slug, e.title, false, now / 1000));
                    }
                    if (!allNew) break;
                    pages = p.pages;
                }
                items.addAll(old);
            }
            JSONArray a = new JSONArray();
            for (Item it : items) {
                a.put(new JSONObject().put("name", it.name).put("title", it.title).put("free", it.free).put("time", it.time));
            }
            File tmp = new File(c.getFilesDir(), "list.tmp");
            try (OutputStream o = new FileOutputStream(tmp)) {
                o.write(new JSONObject().put("full", full).put("items", a).toString().getBytes(StandardCharsets.UTF_8));
            }
            if (!tmp.renameTo(listFile(c))) throw new IOException("cannot save the list");
            return items;
        }
    }

    /** For the page: {ok, items, error}. Falls back to the cached list when offline. */
    static String load(Context c, Site.Progress progress) {
        JSONObject r = new JSONObject();
        List<Item> items;
        try {
            try {
                items = fetchList(c, progress);
                r.put("ok", true);
            } catch (Exception e) {
                items = cached(c);
                r.put("ok", false).put("error", reason(e));
            }
            JSONArray a = new JSONArray();
            for (Item it : items) a.put(it.json());
            r.put("items", a);
        } catch (JSONException ignored) { }
        return r.toString();
    }

    /** For the page: the names of the wallpapers with a tag or search word. */
    static String filter(Context c, String q) {
        JSONObject r = new JSONObject();
        try {
            JSONArray a = new JSONArray();
            synchronized (NET) {
                for (Site.Entry e : site(c).all(q, 12, null)) a.put(e.slug);
            }
            r.put("ok", true).put("names", a);
        } catch (Exception e) {
            try { r.put("ok", false).put("message", "Couldn’t search (" + reason(e) + ")"); } catch (JSONException ignored) { }
        }
        return r.toString();
    }

    private static String reason(Exception e) {
        return e.getMessage() == null ? e.getClass().getSimpleName() : e.getMessage();
    }

    // ------------------------------------------------------------------ the account

    /** Asks the site which plan the account has. Returns the new state for the page. */
    static String checkAccount(Context c) {
        try {
            String plan;
            synchronized (NET) { plan = site(c).plan(); }
            setPlan(c, plan == null ? "" : plan);
        } catch (IOException ignored) { }   // offline: keep what we knew
        return stateForPage(c);
    }

    private static void setPlan(Context c, String plan) {
        synchronized (LOCK) {
            JSONObject s = state(c);
            try {
                s.put("plan", plan);
                if (!plan.isEmpty()) s.put("asked", false);
            } catch (JSONException ignored) { }
            save(c, s);
        }
    }

    static String signOut(Context c) {
        CookieManager cm = CookieManager.getInstance();
        cm.removeAllCookies(null);
        cm.flush();
        setPlan(c, "");
        return stateForPage(c);
    }

    // ------------------------------------------------------------------ picture size

    private static String autoSize(Context c) {
        WindowManager wm = c.getSystemService(WindowManager.class);
        android.graphics.Point p = new android.graphics.Point();
        if (wm == null) return Site.bestSize(1080, 2340);
        wm.getDefaultDisplay().getRealSize(p);
        return Site.bestSize(p.x, p.y);
    }

    private static String size(Context c) {
        String s = state(c).optString("size", "auto");
        return "auto".equals(s) ? autoSize(c) : s;
    }

    static Item find(List<Item> items, String name) {
        for (Item it : items) if (it.name.equals(name)) return it;
        return null;
    }

    // ------------------------------------------------------------------ changing the wallpaper

    /** Which wallpaper comes next, following the settings. */
    static Item pickNext(JSONObject s, List<Item> items) {
        Set<String> hidden = setOf(s.optJSONArray("hidden")), favs = setOf(s.optJSONArray("favs"));
        String current = s.optString("current");
        List<Item> pool = new ArrayList<>();
        for (Item it : items) {
            if (hidden.contains(it.name)) continue;
            if (!"Premium".equalsIgnoreCase(s.optString("plan")) && !it.free) continue;   // a free account gets the free ones
            if (s.optBoolean("favOnly") && !favs.isEmpty() && !favs.contains(it.name)) continue;
            pool.add(it);
        }
        if (pool.isEmpty()) return null;
        if (pool.size() == 1) return pool.get(0);

        Set<String> used = new HashSet<>();
        JSONArray h = s.optJSONArray("history");
        if (h != null) for (int i = 0; i < h.length(); i++) used.add(h.optJSONObject(i).optString("name"));

        if (s.optBoolean("newFirst")) {
            long seen = s.optLong("seen") / 1000;
            for (Item it : pool) {   // newest first
                if (it.time > 0 && it.time > seen - 14 * 86400 && !used.contains(it.name) && !it.name.equals(current)) return it;
            }
        }
        if ("order".equals(s.optString("order"))) {
            int i = 0;
            for (int k = 0; k < pool.size(); k++) if (pool.get(k).name.equals(current)) { i = k + 1; break; }
            return pool.get(i % pool.size());
        }
        // Shuffle, but avoid the ones shown most recently.
        List<Item> fresh = new ArrayList<>();
        int recent = Math.min(pool.size() / 2, 20);
        Set<String> recentNames = new HashSet<>();
        for (int i = 0; h != null && i < Math.min(h.length(), recent); i++) recentNames.add(h.optJSONObject(i).optString("name"));
        for (Item it : pool) if (!recentNames.contains(it.name) && !it.name.equals(current)) fresh.add(it);
        List<Item> from = fresh.isEmpty() ? pool : fresh;
        return from.get(new Random().nextInt(from.size()));
    }

    /** Downloads (or reuses) the full-size picture. */
    private static File download(Context c, Item it) throws IOException {
        File dir = new File(c.getCacheDir(), "pictures");
        if (!dir.exists() && !dir.mkdirs()) throw new IOException("cannot create cache");
        String size = size(c);
        File f = new File(dir, it.name + "_" + size + ".jpg");
        if (f.length() > 0) return f;
        byte[] data;
        try {
            synchronized (NET) { data = site(c).picture(it.name, size); }
        } catch (Site.SignedOut e) {
            setPlan(c, "");
            throw e;
        }
        File tmp = new File(dir, it.name + ".part");
        try (OutputStream o = new FileOutputStream(tmp)) { o.write(data); }
        if (!tmp.renameTo(f)) throw new IOException("cannot save picture");
        // keep the cache small
        File[] all = dir.listFiles();
        if (all != null && all.length > 12) {
            java.util.Arrays.sort(all, (a, b) -> Long.compare(a.lastModified(), b.lastModified()));
            for (int i = 0; i < all.length - 12; i++) if (!all[i].equals(f)) all[i].delete();
        }
        return f;
    }

    /** Sets a wallpaper on home, lock or both screens and records it in the history. */
    static void apply(Context c, Item it, String target) throws IOException {
        File f = download(c, it);
        WallpaperManager wm = WallpaperManager.getInstance(c);
        int which = "home".equals(target) ? WallpaperManager.FLAG_SYSTEM
                : "lock".equals(target) ? WallpaperManager.FLAG_LOCK
                : WallpaperManager.FLAG_SYSTEM | WallpaperManager.FLAG_LOCK;
        try (InputStream in = new FileInputStream(f)) {
            wm.setStream(in, null, true, which);
        }
        synchronized (LOCK) {
            JSONObject s = state(c);
            try {
                JSONArray old = s.optJSONArray("history"), h = new JSONArray();
                h.put(new JSONObject().put("name", it.name).put("title", it.title).put("target", target).put("time", System.currentTimeMillis()));
                for (int i = 0; old != null && i < old.length() && h.length() < 30; i++) h.put(old.get(i));
                s.put("history", h).put("current", it.name).put("lastChange", System.currentTimeMillis());
            } catch (JSONException ignored) { }
            save(c, s);
        }
    }

    /** For the page, the shortcut and the tile: changes to the next wallpaper. Returns {ok, message}. */
    static String next(Context c) {
        JSONObject r = new JSONObject();
        try {
            List<Item> items;
            items = cached(c);
            if (items.isEmpty()) items = fetchList(c, null);
            JSONObject s = state(c);
            if (s.optString("plan").isEmpty()) throw new Site.SignedOut();
            Item it = pickNext(s, items);
            if (it == null) {
                r.put("ok", false).put("message", items.isEmpty() ? "No wallpapers loaded – check your connection" : "Nothing to change to – everything is hidden");
            } else {
                apply(c, it, s.optString("target", "both"));
                r.put("ok", true).put("message", it.title);
            }
        } catch (Site.SignedOut e) {
            try { r.put("ok", false).put("signIn", true).put("message", e.getMessage()); } catch (JSONException ignored) { }
        } catch (Exception e) {
            try { r.put("ok", false).put("message", "Couldn’t change the wallpaper (" + reason(e) + ")"); } catch (JSONException ignored) { }
        }
        schedule(c);
        return r.toString();
    }

    /** For the page: set a chosen wallpaper. Returns {ok, message}. */
    static String applyNamed(Context c, String name, String target) {
        JSONObject r = new JSONObject();
        try {
            Item it = find(cached(c), name);
            if (it == null) throw new IOException("not in the list");
            apply(c, it, target);
            r.put("ok", true).put("message", it.title);
        } catch (Site.SignedOut e) {
            try { r.put("ok", false).put("signIn", true).put("message", e.getMessage()); } catch (JSONException ignored) { }
        } catch (Exception e) {
            try { r.put("ok", false).put("message", "Couldn’t set the wallpaper (" + reason(e) + ")"); } catch (JSONException ignored) { }
        }
        schedule(c);
        return r.toString();
    }

    /** For the page: saves the full picture to Pictures/Wallpapers. Returns {ok, message}. */
    static String saveToPhone(Context c, String name) {
        JSONObject r = new JSONObject();
        try {
            Item it = find(cached(c), name);
            if (it == null) throw new IOException("not in the list");
            File f = download(c, it);
            ContentValues v = new ContentValues();
            v.put(MediaStore.Images.Media.DISPLAY_NAME, "vladstudio_" + f.getName());
            v.put(MediaStore.Images.Media.MIME_TYPE, "image/jpeg");
            v.put(MediaStore.Images.Media.RELATIVE_PATH, Environment.DIRECTORY_PICTURES + "/Vladstudio");
            Uri uri = c.getContentResolver().insert(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, v);
            if (uri == null) throw new IOException("no storage");
            try (OutputStream o = c.getContentResolver().openOutputStream(uri); InputStream in = new FileInputStream(f)) {
                if (o == null) throw new IOException("no storage");
                byte[] b = new byte[16384];
                int n;
                while ((n = in.read(b)) > 0) o.write(b, 0, n);
            }
            r.put("ok", true).put("message", "Saved to Pictures/Vladstudio");
        } catch (Exception e) {
            try { r.put("ok", false).put("message", "Couldn’t save (" + reason(e) + ")"); } catch (JSONException ignored) { }
        }
        return r.toString();
    }

    // ------------------------------------------------------------------ automatic change

    /** When the next automatic change is due (ms), or 0 if none is planned. */
    static long nextChange(JSONObject s) {
        String mode = s.optString("mode");
        long last = s.optLong("lastChange");
        Calendar cal = Calendar.getInstance();
        switch (mode) {
            case "hours":
                long step = Math.max(1, s.optInt("hours", 3)) * 3600_000L;
                return Math.max(last, 1) + step;
            case "daily": {
                cal.setTimeInMillis(Math.max(last, 1));
                cal.set(Calendar.HOUR_OF_DAY, s.optInt("hour", 7));
                cal.set(Calendar.MINUTE, 0);
                cal.set(Calendar.SECOND, 0);
                cal.set(Calendar.MILLISECOND, 0);
                while (cal.getTimeInMillis() <= last) cal.add(Calendar.DAY_OF_YEAR, 1);
                return cal.getTimeInMillis();
            }
            case "weekly": {
                cal.setTimeInMillis(Math.max(last, 1));
                cal.set(Calendar.HOUR_OF_DAY, s.optInt("hour", 7));
                cal.set(Calendar.MINUTE, 0);
                cal.set(Calendar.SECOND, 0);
                cal.set(Calendar.MILLISECOND, 0);
                int day = s.optInt("weekday", Calendar.MONDAY);
                while (cal.get(Calendar.DAY_OF_WEEK) != day || cal.getTimeInMillis() <= last) cal.add(Calendar.DAY_OF_YEAR, 1);
                return cal.getTimeInMillis();
            }
            default:
                return 0;
        }
    }

    /** Runs the background check every half hour while anything automatic is turned on. */
    static void schedule(Context c) {
        JobScheduler js = c.getSystemService(JobScheduler.class);
        if (js == null) return;
        JSONObject s = state(c);
        boolean needed = !"off".equals(s.optString("mode")) || s.optBoolean("notifyNew");
        if (!needed) {
            js.cancel(JOB_ID);
            return;
        }
        JobInfo job = new JobInfo.Builder(JOB_ID, new ComponentName(c, ChangeJob.class))
                .setPeriodic(30 * 60_000L)
                .setPersisted(true)
                .setRequiredNetworkType(s.optBoolean("wifiOnly") ? JobInfo.NETWORK_TYPE_UNMETERED : JobInfo.NETWORK_TYPE_ANY)
                .build();
        JobInfo old = js.getPendingJob(JOB_ID);
        if (old == null || old.getNetworkType() != job.getNetworkType()) js.schedule(job);
    }

    /** The background check: notify about new wallpapers and change the wallpaper when it is due. */
    static void runAutomatic(Context c) {
        JSONObject s = state(c);
        String mode = s.optString("mode");
        if (s.optBoolean("wifiOnly") && !onUnmetered(c)) return;
        long due = nextChange(s), now = System.currentTimeMillis();
        boolean change = due > 0 && now >= due;
        // Looking for new wallpapers every six hours is plenty.
        boolean look = ("new".equals(mode) || s.optBoolean("notifyNew")) && now - s.optLong("looked") > 6 * 3600_000L;
        if (!change && !look) return;
        List<Item> items = cached(c);
        Set<String> before = new HashSet<>();
        for (Item it : items) before.add(it.name);
        if (look || items.isEmpty()) {
            try { items = fetchList(c, null); } catch (Exception e) { if (items.isEmpty()) return; }
            put(c, "looked", now);
        }
        if (items.isEmpty()) return;
        Item newest = items.get(0);
        boolean fresh = !before.isEmpty() && !before.contains(newest.name);
        if (fresh && s.optBoolean("notifyNew")) notify(c, "New from Vladstudio: " + newest.title, "Tap to see it", 2);
        if (s.optString("plan").isEmpty()) {
            if (change || fresh) askToSignIn(c);
            return;
        }

        try {
            if ("new".equals(mode)) {
                if (fresh && !newest.name.equals(s.optString("current"))) apply(c, newest, s.optString("target", "both"));
            } else if (!"off".equals(mode)) {
                if (change) {
                    Item it = pickNext(s, items);
                    if (it != null) apply(c, it, s.optString("target", "both"));
                }
            }
        } catch (Site.SignedOut e) {
            askToSignIn(c);
        } catch (IOException ignored) { }
    }

    private static void put(Context c, String key, Object value) {
        synchronized (LOCK) {
            JSONObject s = state(c);
            try { s.put(key, value); } catch (JSONException ignored) { }
            save(c, s);
        }
    }

    /** Tells once that the site has signed the app out, then stays quiet until the next sign-in. */
    private static void askToSignIn(Context c) {
        if (state(c).optBoolean("asked")) return;
        put(c, "asked", true);
        notify(c, "Sign in to vlad.studio", "The wallpaper can’t change until you sign in again", 3);
    }

    private static boolean onUnmetered(Context c) {
        ConnectivityManager cm = c.getSystemService(ConnectivityManager.class);
        if (cm == null) return false;
        NetworkCapabilities nc = cm.getNetworkCapabilities(cm.getActiveNetwork());
        return nc != null && nc.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_METERED);
    }

    static boolean notificationsAllowed(Context c) {
        if (android.os.Build.VERSION.SDK_INT >= 33
                && c.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) return false;
        NotificationManager nm = c.getSystemService(NotificationManager.class);
        return nm != null && nm.areNotificationsEnabled();
    }

    private static void notify(Context c, String title, String text, int id) {
        NotificationManager nm = c.getSystemService(NotificationManager.class);
        if (nm == null || !notificationsAllowed(c)) return;
        nm.createNotificationChannel(new NotificationChannel(CHANNEL, c.getString(R.string.channel_new), NotificationManager.IMPORTANCE_DEFAULT));
        PendingIntent open = PendingIntent.getActivity(c, 0, new Intent(c, MainActivity.class), PendingIntent.FLAG_IMMUTABLE);
        nm.notify(id, new Notification.Builder(c, CHANNEL).setSmallIcon(R.drawable.ic_stat).setContentTitle(title)
                .setContentText(text).setContentIntent(open).setAutoCancel(true).build());
    }
}
