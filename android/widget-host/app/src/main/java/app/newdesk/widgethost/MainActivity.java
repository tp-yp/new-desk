package app.newdesk.widgethost;

import android.app.Activity;
import android.appwidget.AppWidgetHost;
import android.appwidget.AppWidgetHostView;
import android.appwidget.AppWidgetManager;
import android.appwidget.AppWidgetProviderInfo;
import android.content.ComponentName;
import android.content.Intent;
import android.content.SharedPreferences;
import android.graphics.Color;
import android.os.Bundle;
import android.util.Log;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.ArrayAdapter;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ListView;
import android.widget.ScrollView;
import android.widget.TextView;

import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Date;
import java.util.List;
import java.util.Locale;

/**
 * Hosts one home-screen widget, filling the window. First run: a list of every widget installed, with a
 * running log of each step (this is also a test of how far the Android runtime supports widgets). After
 * that: the chosen widget straight away. A long press on the widget's edge (or the menu key) picks again.
 */
public class MainActivity extends Activity {
    private static final String TAG = "NewDeskWidgetHost";
    private static final int HOST_ID = 0x4E44; // "ND"
    private static final int REQUEST_BIND = 1;
    private static final int REQUEST_CONFIGURE = 2;

    private AppWidgetManager manager;
    private AppWidgetHost host;
    private SharedPreferences prefs;
    private final StringBuilder log = new StringBuilder();
    private TextView logView;
    private int pendingId = -1;
    private AppWidgetProviderInfo pendingInfo;

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        prefs = getSharedPreferences("widget", MODE_PRIVATE);
        try {
            manager = AppWidgetManager.getInstance(this);
            host = new AppWidgetHost(this, HOST_ID);
            note("AppWidgetManager: " + (manager != null ? "ok" : "MISSING"));
        } catch (Throwable t) {
            note("AppWidget service not available: " + t);
        }
        int saved = prefs.getInt("id", -1);
        if (manager != null && saved != -1 && manager.getAppWidgetInfo(saved) != null) {
            show(saved);
        } else {
            showPicker();
        }
    }

    @Override
    protected void onStart() {
        super.onStart();
        try { if (host != null) host.startListening(); note("Listening for widget updates."); }
        catch (Throwable t) { note("startListening failed: " + t); }
    }

    @Override
    protected void onDestroy() {
        // Kept listening while the window is in the background: it sits on the desktop, not in front.
        try { if (host != null) host.stopListening(); } catch (Throwable ignored) { }
        super.onDestroy();
    }

    // ---- Choosing a widget ----

    private void showPicker() {
        LinearLayout page = new LinearLayout(this);
        page.setOrientation(LinearLayout.VERTICAL);
        page.setPadding(24, 24, 24, 24);
        TextView title = new TextView(this);
        title.setText("בחרו ווידג'ט להצגה");
        title.setTextSize(20);
        page.addView(title);

        final List<AppWidgetProviderInfo> providers = new ArrayList<>();
        try {
            if (manager != null) providers.addAll(manager.getInstalledProviders());
            note("Widgets installed: " + providers.size());
        } catch (Throwable t) {
            note("getInstalledProviders failed: " + t);
        }
        List<String> names = new ArrayList<>();
        for (AppWidgetProviderInfo info : providers) {
            String label;
            try { label = info.loadLabel(getPackageManager()); } catch (Throwable t) { label = info.provider.getClassName(); }
            names.add(label + "  (" + info.provider.getPackageName() + ")");
        }
        ListView list = new ListView(this);
        list.setAdapter(new ArrayAdapter<>(this, android.R.layout.simple_list_item_1, names));
        list.setOnItemClickListener((parent, view, position, id) -> choose(providers.get(position)));
        page.addView(list, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));

        logView = new TextView(this);
        logView.setTextSize(11);
        logView.setTextColor(Color.DKGRAY);
        logView.setText(log);
        ScrollView logScroll = new ScrollView(this);
        logScroll.addView(logView);
        page.addView(logScroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 0.6f));
        setContentView(page);
        setTitle("NewDesk Widget");
    }

    private void choose(AppWidgetProviderInfo info) {
        try {
            int id = host.allocateAppWidgetId();
            note("Allocated widget id " + id + " for " + info.provider.flattenToShortString());
            pendingId = id;
            pendingInfo = info;
            boolean allowed = false;
            try { allowed = manager.bindAppWidgetIdIfAllowed(id, info.provider); }
            catch (Throwable t) { note("bindAppWidgetIdIfAllowed failed: " + t); }
            note("Bind allowed without asking: " + allowed);
            if (allowed) {
                configureOrShow(id, info);
            } else {
                Intent ask = new Intent(AppWidgetManager.ACTION_APPWIDGET_BIND);
                ask.putExtra(AppWidgetManager.EXTRA_APPWIDGET_ID, id);
                ask.putExtra(AppWidgetManager.EXTRA_APPWIDGET_PROVIDER, info.provider);
                try { startActivityForResult(ask, REQUEST_BIND); note("Asked for permission to add the widget."); }
                catch (Throwable t) { note("The permission screen could not open: " + t); }
            }
        } catch (Throwable t) {
            note("Choosing failed: " + t);
        }
    }

    private void configureOrShow(int id, AppWidgetProviderInfo info) {
        if (info.configure != null) {
            Intent configure = new Intent(AppWidgetManager.ACTION_APPWIDGET_CONFIGURE);
            configure.setComponent(info.configure);
            configure.putExtra(AppWidgetManager.EXTRA_APPWIDGET_ID, id);
            try { startActivityForResult(configure, REQUEST_CONFIGURE); note("Opened the widget's settings."); return; }
            catch (Throwable t) { note("The widget's settings could not open (showing it anyway): " + t); }
        }
        prefs.edit().putInt("id", id).apply();
        show(id);
    }

    @Override
    protected void onActivityResult(int request, int result, Intent data) {
        super.onActivityResult(request, result, data);
        note("Result of step " + request + ": " + (result == RESULT_OK ? "ok" : "cancelled (" + result + ")"));
        if (pendingId == -1) return;
        if (result != RESULT_OK) {
            try { host.deleteAppWidgetId(pendingId); } catch (Throwable ignored) { }
            pendingId = -1;
            return;
        }
        if (request == REQUEST_BIND) {
            configureOrShow(pendingId, pendingInfo);
        } else if (request == REQUEST_CONFIGURE) {
            prefs.edit().putInt("id", pendingId).apply();
            show(pendingId);
        }
    }

    // ---- Showing it ----

    private void show(int id) {
        try {
            AppWidgetProviderInfo info = manager.getAppWidgetInfo(id);
            AppWidgetHostView view = host.createView(getApplicationContext(), id, info);
            view.setAppWidget(id, info);
            FrameLayout frame = new FrameLayout(this);
            frame.setBackgroundColor(Color.TRANSPARENT);
            frame.addView(view, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT, Gravity.CENTER));
            frame.setOnLongClickListener(v -> { pickAgain(); return true; });
            setContentView(frame);
            String label = info.loadLabel(getPackageManager());
            // NewDesk finds this window by its title.
            setTitle("NewDesk Widget: " + label);
            Log.i(TAG, "Showing widget " + id + " " + info.provider.flattenToShortString());
        } catch (Throwable t) {
            note("Showing the widget failed: " + t);
            prefs.edit().remove("id").apply();
            showPicker();
        }
    }

    private void pickAgain() {
        int id = prefs.getInt("id", -1);
        if (id != -1) { try { host.deleteAppWidgetId(id); } catch (Throwable ignored) { } }
        prefs.edit().remove("id").apply();
        showPicker();
    }

    @Override
    public boolean onKeyDown(int keyCode, android.view.KeyEvent event) {
        if (keyCode == android.view.KeyEvent.KEYCODE_MENU) { pickAgain(); return true; }
        return super.onKeyDown(keyCode, event);
    }

    private void note(String line) {
        Log.i(TAG, line);
        String time = new SimpleDateFormat("HH:mm:ss", Locale.ROOT).format(new Date());
        log.append(time).append("  ").append(line).append('\n');
        if (logView != null) logView.setText(log);
    }
}
