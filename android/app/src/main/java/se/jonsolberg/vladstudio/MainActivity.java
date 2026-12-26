/*
 * Vladstudio Wallpapers – Android app (unofficial).
 * Copyright (C) 2026 Jon Solberg. Licensed under the GNU GPL v3 (see LICENSE).
 */
package se.jonsolberg.vladstudio;

import android.Manifest;
import android.annotation.SuppressLint;
import android.app.Activity;
import android.content.ActivityNotFoundException;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.net.Uri;
import android.content.res.Configuration;
import android.graphics.Insets;
import android.graphics.drawable.ColorDrawable;
import android.os.Build;
import android.os.Bundle;
import android.view.View;
import android.view.Window;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.webkit.JavascriptInterface;
import android.webkit.WebResourceRequest;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.FrameLayout;

import org.json.JSONObject;

/** Shows the gallery and settings page (assets/index.html) and answers its calls to window.Android. */
public class MainActivity extends Activity {
    private WebView web;
    private View frame;

    @SuppressLint("SetJavaScriptEnabled")
    @Override
    protected void onCreate(Bundle savedInstanceState) {
        setTheme(theme(this));
        super.onCreate(savedInstanceState);
        web = new WebView(this);
        frame = inset(this, web);
        setContentView(frame);
        paint(this, frame, web);
        if (savedInstanceState == null) UpdateChecker.start(this);
        WebSettings s = web.getSettings();
        s.setJavaScriptEnabled(true);
        s.setDomStorageEnabled(true);
        s.setAllowFileAccess(false);
        s.setAllowContentAccess(false);
        s.setTextZoom(100);
        s.setCacheMode(WebSettings.LOAD_DEFAULT);
        web.setOverScrollMode(WebView.OVER_SCROLL_NEVER);
        web.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
                openExternal(request.getUrl().toString());
                return true;
            }
        });
        web.addJavascriptInterface(new Bridge(), "Android");
        web.loadUrl("file:///android_asset/index.html");
        Core.schedule(this);
    }

    /** Keeps the page clear of the status bar, the navigation bar and the keyboard (Android 15 draws behind them). */
    static View inset(Activity a, View v) {
        FrameLayout f = new FrameLayout(a);
        f.addView(v);
        f.setOnApplyWindowInsetsListener((x, i) -> {
            if (Build.VERSION.SDK_INT >= 30) {
                Insets b = i.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout() | WindowInsets.Type.ime());
                x.setPadding(b.left, b.top, b.right, b.bottom);
                return WindowInsets.CONSUMED;
            }
            x.setPadding(i.getSystemWindowInsetLeft(), i.getSystemWindowInsetTop(), i.getSystemWindowInsetRight(), i.getSystemWindowInsetBottom());
            return i.consumeSystemWindowInsets();
        });
        return f;
    }

    static int theme(Activity a) {
        return Core.dark(a) ? R.style.Theme_Wallpapers_Night : R.style.Theme_Wallpapers_Day;
    }

    /** Colours everything around the page: the edges and the status and navigation bars. */
    static void paint(Activity a, View frame, WebView page) {
        boolean dark = Core.dark(a);
        a.setTheme(theme(a));   // for dialogs opened from now on
        int bg = dark ? 0xFF191B1A : 0xFFE9E6DE;
        frame.setBackgroundColor(bg);
        page.setBackgroundColor(bg);
        Window w = a.getWindow();
        w.setBackgroundDrawable(new ColorDrawable(bg));
        w.setStatusBarColor(bg);
        w.setNavigationBarColor(bg);
        View d = w.getDecorView();
        int icons = View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR | View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR;
        if (Build.VERSION.SDK_INT >= 30) {
            int light = WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS | WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS;
            WindowInsetsController c = d.getWindowInsetsController();
            if (c != null) c.setSystemBarsAppearance(dark ? 0 : light, light);
        } else {
            int v = d.getSystemUiVisibility();
            d.setSystemUiVisibility(dark ? v & ~icons : v | icons);
        }
    }

    /** The phone switched between light and dark while the app was open. */
    @Override
    public void onConfigurationChanged(Configuration c) {
        super.onConfigurationChanged(c);
        paint(this, frame, web);
        web.evaluateJavascript("window.onTheme&&onTheme()", null);
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (web != null) web.evaluateJavascript("window.onResumeApp&&onResumeApp()", null);
    }

    @Override
    public void onBackPressed() {
        web.evaluateJavascript("window.onBack?String(onBack()):'false'", r -> {
            if (!"\"true\"".equals(r)) finish();
        });
    }

    private void openExternal(String url) {
        try {
            startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse(url)));
        } catch (ActivityNotFoundException ignored) { }
    }

    /** Runs work off the UI thread and hands the JSON result to the page's callback. */
    private void async(String callback, java.util.concurrent.Callable<String> work) {
        if (!callback.matches("__cb\\d+")) return;
        new Thread(() -> {
            String r;
            try { r = work.call(); } catch (Exception e) { r = "{\"ok\":false,\"message\":\"" + e.getClass().getSimpleName() + "\"}"; }
            String js = "window." + callback + "&&" + callback + "(" + r + ")";
            runOnUiThread(() -> web.evaluateJavascript(js, null));
        }).start();
    }

    private class Bridge {
        @JavascriptInterface public String state() { return Core.stateForPage(MainActivity.this); }

        @JavascriptInterface public void set(String key, String value) {
            Core.set(MainActivity.this, key, value);
            if ("theme".equals(key)) runOnUiThread(() -> paint(MainActivity.this, frame, web));
            if ("notifyNew".equals(key) && "true".equals(value) && android.os.Build.VERSION.SDK_INT >= 33
                    && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
                runOnUiThread(() -> requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS}, 1));
            }
        }

        @JavascriptInterface public boolean toggle(String list, String name) {
            if (!"favs".equals(list) && !"hidden".equals(list)) return false;
            return Core.toggle(MainActivity.this, list, name);
        }

        @JavascriptInterface public void open(String url) {
            if (url.startsWith("https://")) runOnUiThread(() -> openExternal(url));
        }

        @JavascriptInterface public void load(String cb) { async(cb, () -> Core.load(MainActivity.this, (n, of) ->
                    runOnUiThread(() -> web.evaluateJavascript("window.onProgress&&onProgress(" + n + "," + of + ")", null)))); }

        @JavascriptInterface public void filter(String q, String cb) { async(cb, () -> Core.filter(MainActivity.this, q)); }

        @JavascriptInterface public void signIn() {
            runOnUiThread(() -> startActivity(new Intent(MainActivity.this, SignInActivity.class)));
        }

        @JavascriptInterface public void account(String cb) { async(cb, () -> Core.checkAccount(MainActivity.this)); }

        @JavascriptInterface public void signOut(String cb) { async(cb, () -> Core.signOut(MainActivity.this)); }

        @JavascriptInterface public void next(String cb) { async(cb, () -> Core.next(MainActivity.this)); }

        @JavascriptInterface public void apply(String name, String target, String cb) {
            async(cb, () -> Core.applyNamed(MainActivity.this, name, target));
        }

        @JavascriptInterface public void save(String name, String cb) {
            async(cb, () -> Core.saveToPhone(MainActivity.this, name));
        }
    }

    @Override
    public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] grantResults) {
        web.evaluateJavascript("window.onResumeApp&&onResumeApp();window.renderAuto&&renderAuto()", null);
    }
}
