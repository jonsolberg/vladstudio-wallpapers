/*
 * Vladstudio Wallpapers – Android app (unofficial).
 * Copyright (C) 2026 Jon Solberg. Licensed under the GNU GPL v3 (see LICENSE).
 */
package se.jonsolberg.vladstudio;

import android.annotation.SuppressLint;
import android.app.Activity;
import android.content.ActivityNotFoundException;
import android.content.Intent;
import android.net.Uri;
import android.os.Bundle;
import android.view.View;
import android.webkit.CookieManager;
import android.webkit.WebResourceRequest;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.Toast;

/** Shows the site's own sign-in page. The app never sees the password, only the session cookie the site sets. */
public class SignInActivity extends Activity {
    private WebView web;
    private boolean done;

    @SuppressLint("SetJavaScriptEnabled")
    @Override
    protected void onCreate(Bundle savedInstanceState) {
        setTheme(MainActivity.theme(this));
        super.onCreate(savedInstanceState);
        web = new WebView(this);
        View frame = MainActivity.inset(this, web);
        setContentView(frame);
        MainActivity.paint(this, frame, web);
        web.getSettings().setJavaScriptEnabled(true);
        web.getSettings().setDomStorageEnabled(true);
        web.getSettings().setAllowFileAccess(false);
        web.getSettings().setAllowContentAccess(false);
        web.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
                Uri u = request.getUrl();
                if ("https".equals(u.getScheme()) && "vlad.studio".equals(u.getHost())) return false;
                try { startActivity(new Intent(Intent.ACTION_VIEW, u)); } catch (ActivityNotFoundException ignored) { }
                return true;
            }

            @Override
            public void doUpdateVisitedHistory(WebView view, String url, boolean isReload) { arrived(url); }

            @Override
            public void onPageFinished(WebView view, String url) { arrived(url); }
        });
        web.loadUrl(Site.BASE + "/signin");
    }

    /** The site goes to /account once the sign-in has worked. */
    private void arrived(String url) {
        Uri u = Uri.parse(url);
        if (done || !"vlad.studio".equals(u.getHost()) || u.getPath() == null || !u.getPath().startsWith("/account")) return;
        done = true;
        CookieManager.getInstance().flush();
        new Thread(() -> {
            Core.checkAccount(getApplicationContext());
            boolean in = !Core.state(getApplicationContext()).optString("plan").isEmpty();
            runOnUiThread(() -> {
                Toast.makeText(this, in ? "Signed in" : "The sign-in didn’t go through", Toast.LENGTH_SHORT).show();
                if (in) finish(); else done = false;
            });
        }).start();
    }

    @Override
    public void onBackPressed() {
        if (web.canGoBack()) web.goBack(); else finish();
    }

    @Override
    protected void onDestroy() {
        web.destroy();
        super.onDestroy();
    }
}
