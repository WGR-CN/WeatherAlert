package com.wgrcn.weatheralert.remote;

import android.app.ActivityManager;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.ServiceInfo;
import android.graphics.Color;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.NetworkRequest;
import android.os.Build;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.os.PowerManager;

import org.json.JSONArray;
import org.json.JSONObject;

import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

/**
 * 前台常驻服务：维护到电脑端的中继连接，接收天气/地震/全屏事件并推送系统通知，
 * 缓存最新电脑状态供界面展示；进程被杀后由 START_STICKY / 开机广播尝试恢复。
 */
public final class RemoteService extends Service {
    public static final String ACTION_START = "com.wgrcn.weatheralert.remote.ACTION_START";
    public static final String PREFS = "wa_remote";
    public static final String CH_FG = "wa_fg";
    public static final String CH_ALERT = "wa_alert";
    public static final String CH_QUAKE = "wa_quake";
    public static final int FG_ID = 1001;

    public interface UiListener { void onRemoteMessage(JSONObject msg); }

    public static volatile boolean running = false;
    public static volatile boolean connected = false;
    public static volatile String status = "未连接";
    public static volatile String connectionDetail = "";
    public static volatile JSONObject lastState = null;
    public static volatile long lastStateAt = 0L;
    public static volatile JSONObject locationsMsg = null;
    public static volatile JSONObject lastReply = null;
    public static volatile UiListener uiListener = null;

    private static final Object RECENT_LOCK = new Object();
    private static final List<JSONObject> recentEvents = new ArrayList<>();
    private static boolean recentLoaded = false;
    private static volatile RemoteService instance;

    private final Handler mainHandler = new Handler(Looper.getMainLooper());
    private RemoteClient client;
    private long clientGeneration = 0;
    private String currentKey = "", currentHost = "";
    private int currentPort = 0;
    private boolean fgStarted = false;
    private int alertSeq = 2000;
    private PowerManager.WakeLock wakeLock;
    private ConnectivityManager.NetworkCallback networkCallback;

    public static void setUiListener(UiListener l) { uiListener = l; }

    public static void start(Context ctx) {
        Intent i = new Intent(ctx, RemoteService.class);
        i.setAction(ACTION_START);
        if (Build.VERSION.SDK_INT >= 26) ctx.startForegroundService(i); else ctx.startService(i);
    }

    public static void stop(Context ctx) {
        try { ctx.stopService(new Intent(ctx, RemoteService.class)); } catch (Throwable ignored) {}
    }

    /** 由界面调用：向电脑发送加密指令，返回 reqId；未连接返回 null。 */
    public static String sendCommand(JSONObject cmd) {
        RemoteService s = instance;
        if (s == null) return null;
        RemoteClient c = s.client;
        return c == null ? null : c.sendCommand(cmd);
    }

    public static List<JSONObject> getRecentEvents() {
        synchronized (RECENT_LOCK) { return new ArrayList<>(recentEvents); }
    }

    @Override
    public void onCreate() {
        super.onCreate();
        instance = this;
        running = true;
        createChannels();
        loadRecent();
        acquireWakeLock();
        registerNetworkCallback();
    }

    /** 保持 CPU 在休眠/锁屏时仍能按 15 秒周期发送 MQTT 心跳（前台服务常驻，耗电很低）。 */
    private void acquireWakeLock() {
        try {
            PowerManager pm = (PowerManager) getSystemService(Context.POWER_SERVICE);
            if (pm != null) {
                wakeLock = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "WeatherAlertRemote:keepalive");
                wakeLock.setReferenceCounted(false);
                wakeLock.acquire();
            }
        } catch (Throwable ignored) { wakeLock = null; }
    }

    /** 监听网络恢复 / 切换（Wi-Fi ↔ 移动网络），一旦可用立即唤醒客户端重连，不等待退避计时。 */
    private void registerNetworkCallback() {
        try {
            ConnectivityManager cm = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
            if (cm == null) return;
            NetworkRequest request = new NetworkRequest.Builder()
                    .addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
                    .build();
            networkCallback = new ConnectivityManager.NetworkCallback() {
                @Override public void onAvailable(Network network) { wakeClient(); }
                @Override public void onLost(Network network) { wakeClient(); }
            };
            cm.registerNetworkCallback(request, networkCallback);
        } catch (Throwable ignored) { networkCallback = null; }
    }

    private void wakeClient() {
        RemoteClient c = client;
        if (c != null) { try { c.nudge(); } catch (Throwable ignored) {} }
    }

    @Override
    public IBinder onBind(Intent intent) { return null; }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        SharedPreferences prefs = getSharedPreferences(PREFS, MODE_PRIVATE);
        String action = intent == null ? null : intent.getAction();
        if ("ACTION_STOP".equals(action)) {
            prefs.edit().putBoolean("enabled", false).apply();
            stopClient();
            try { stopForeground(true); } catch (Throwable ignored) {}
            stopSelf();
            return START_NOT_STICKY;
        }
        startForegroundCompat(buildForegroundNotification("正在准备远程守护…"));
        boolean wantStart = ACTION_START.equals(action) || (intent == null && prefs.getBoolean("enabled", false));
        if (!wantStart) {
            stopClient();
            try { stopForeground(true); } catch (Throwable ignored) {}
            stopSelf();
            return START_NOT_STICKY;
        }
        String key = RemoteCrypto.normalizePairKey(prefs.getString("pairKey", ""));
        String host = prefs.getString("host", "broker.emqx.io");
        int port = prefs.getInt("port", 8883);
        if (key.length() == RemoteCrypto.PAIR_KEY_LENGTH) {
            ensureClient(key, host, port);
        } else {
            status = "未配对";
            updateForeground("未配对：请在手机端输入电脑设置页的 20 位配对码");
        }
        return START_STICKY;
    }

    private void startForegroundCompat(Notification n) {
        if (Build.VERSION.SDK_INT >= 29) {
            startForeground(FG_ID, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC);
        } else {
            startForeground(FG_ID, n);
        }
        fgStarted = true;
    }

    @Override
    public void onDestroy() {
        stopClient();
        try {
            if (networkCallback != null) {
                ConnectivityManager cm = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
                if (cm != null) cm.unregisterNetworkCallback(networkCallback);
            }
        } catch (Throwable ignored) {}
        networkCallback = null;
        try { if (wakeLock != null && wakeLock.isHeld()) wakeLock.release(); } catch (Throwable ignored) {}
        wakeLock = null;
        running = false;
        instance = null;
        super.onDestroy();
    }

    private void ensureClient(String key, String host, int port) {
        if (client != null && key.equals(currentKey) && host.equals(currentHost) && port == currentPort) return;
        stopClient();
        currentKey = key; currentHost = host; currentPort = port;
        final long gen = ++clientGeneration;
        status = "连接中…";
        updateForeground("正在连接中继…");
        RemoteClient rc = new RemoteClient(key, host, port, new RemoteClient.Callback() {
            @Override public void onConnectionChanged(boolean conn, String detail) {
                if (gen != clientGeneration) return;
                connected = conn;
                status = conn ? "已连接" : "未连接";
                connectionDetail = detail == null ? "" : detail;
                updateForeground(conn ? "已连接 · 正在守护电脑预警" : "正在重新连接中继…");
                postUi(null);
            }

            @Override public void onState(JSONObject state, long receivedAtMs) {
                if (gen != clientGeneration) return;
                lastState = state;
                lastStateAt = receivedAtMs;
                postUi(state);
            }

            @Override public void onMessage(JSONObject msg) {
                if (gen != clientGeneration) return;
                String type = msg.optString("type");
                if ("event".equals(type)) {
                    addRecent(msg);
                    sendAlertNotification(msg);
                    postUi(msg);
                } else if ("location_list".equals(type)) {
                    locationsMsg = msg;
                    postUi(msg);
                } else if ("reply".equals(type)) {
                    lastReply = msg;
                    postUi(msg);
                }
            }
        });
        client = rc;
        rc.start();
    }

    private void stopClient() {
        clientGeneration++;
        RemoteClient c = client;
        client = null;
        connected = false;
        status = "未连接";
        if (c != null) { try { c.stop(); } catch (Throwable ignored) {} }
        postUi(null);
    }

    private void postUi(final JSONObject msg) {
        mainHandler.post(new Runnable() {
            @Override public void run() {
                UiListener l = uiListener;
                if (l != null) { try { l.onRemoteMessage(msg); } catch (Throwable ignored) {} }
            }
        });
    }

    // ------------------------- 通知 -------------------------

    private void createChannels() {
        if (Build.VERSION.SDK_INT < 26) return;
        NotificationManager nm = (NotificationManager) getSystemService(Context.NOTIFICATION_SERVICE);
        if (nm == null) return;
        NotificationChannel fg = new NotificationChannel(CH_FG, "远程守护（常驻）", NotificationManager.IMPORTANCE_LOW);
        fg.setDescription("保持手机与电脑远程控制的连接，显示在线状态");
        fg.setShowBadge(false);
        nm.createNotificationChannel(fg);

        NotificationChannel alert = new NotificationChannel(CH_ALERT, "天气与预警推送", NotificationManager.IMPORTANCE_HIGH);
        alert.setDescription("电脑端接收到的天气预警与地震预警通知");
        alert.enableVibration(true);
        alert.setVibrationPattern(new long[]{0, 250, 150, 250});
        alert.enableLights(true);
        alert.setLightColor(Color.rgb(255, 152, 0));
        nm.createNotificationChannel(alert);

        NotificationChannel quake = new NotificationChannel(CH_QUAKE, "地震预警（高优先级）", NotificationManager.IMPORTANCE_HIGH);
        quake.setDescription("本辖区全屏地震预警、其他辖区地震预警通知");
        quake.enableVibration(true);
        quake.setVibrationPattern(new long[]{0, 500, 200, 500, 200, 800});
        quake.enableLights(true);
        quake.setLightColor(Color.RED);
        nm.createNotificationChannel(quake);
    }

    private Notification.Builder newBuilder(String channelId) {
        if (Build.VERSION.SDK_INT >= 26) return new Notification.Builder(this, channelId);
        Notification.Builder b = new Notification.Builder(this);
        b.setPriority(Notification.PRIORITY_HIGH);
        return b;
    }

    private PendingIntent contentIntent() {
        Intent i = new Intent(this, MainActivity.class);
        i.setFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP | Intent.FLAG_ACTIVITY_CLEAR_TOP);
        int flags = PendingIntent.FLAG_UPDATE_CURRENT;
        if (Build.VERSION.SDK_INT >= 23) flags |= PendingIntent.FLAG_IMMUTABLE;
        return PendingIntent.getActivity(this, 0, i, flags);
    }

    private Notification buildForegroundNotification(String text) {
        Notification.Builder b = newBuilder(CH_FG);
        b.setSmallIcon(R.drawable.ic_remote)
                .setContentTitle("天气预警 · 远程守护")
                .setContentText(text)
                .setContentIntent(contentIntent())
                .setOngoing(true)
                .setShowWhen(false);
        return b.build();
    }

    private void updateForeground(String text) {
        if (!fgStarted) return;
        try {
            NotificationManager nm = (NotificationManager) getSystemService(Context.NOTIFICATION_SERVICE);
            if (nm != null) nm.notify(FG_ID, buildForegroundNotification(text));
        } catch (Throwable ignored) {}
    }

    private void sendAlertNotification(JSONObject ev) {
        try {
            String kind = ev.optString("kind", "");
            String title = ev.optString("title", "预警提醒");
            String body = ev.optString("body", "");
            String channel = CH_ALERT;
            int id;
            if ("quake_local".equals(kind)) { id = 2100; channel = CH_QUAKE; }
            else if ("quake_remote".equals(kind)) { id = 2101; channel = CH_QUAKE; }
            else if ("quake_end".equals(kind)) { id = 2102; cancelAlert(2100); cancelAlert(2101); }
            else { id = alertSeq++; if (alertSeq > 2400) alertSeq = 2000; }

            Notification.Builder b = newBuilder(channel);
            b.setSmallIcon(R.drawable.ic_remote)
                    .setContentTitle(title)
                    .setContentText(body)
                    .setStyle(new Notification.BigTextStyle().bigText(body))
                    .setContentIntent(contentIntent())
                    .setAutoCancel(true)
                    .setWhen(System.currentTimeMillis())
                    .setShowWhen(true);
            if ("quake_local".equals(kind) || "quake_remote".equals(kind)) {
                b.setCategory(Notification.CATEGORY_ALARM);
                b.setColor(Color.rgb(211, 47, 47));
                b.setOnlyAlertOnce(false);
            } else {
                b.setColor("Red".equals(ev.optString("level")) ? Color.rgb(211, 47, 47) : Color.rgb(230, 126, 34));
            }
            NotificationManager nm = (NotificationManager) getSystemService(Context.NOTIFICATION_SERVICE);
            if (nm != null) nm.notify(id, b.build());
        } catch (Throwable ignored) {}
    }

    private void cancelAlert(int id) {
        try {
            NotificationManager nm = (NotificationManager) getSystemService(Context.NOTIFICATION_SERVICE);
            if (nm != null) nm.cancel(id);
        } catch (Throwable ignored) {}
    }

    // ------------------------- 最近事件持久化 -------------------------

    private void loadRecent() {
        if (recentLoaded) return;
        recentLoaded = true;
        try {
            SharedPreferences prefs = getSharedPreferences(PREFS, MODE_PRIVATE);
            String raw = prefs.getString("recentEvents", "[]");
            JSONArray arr = new JSONArray(raw);
            synchronized (RECENT_LOCK) {
                recentEvents.clear();
                for (int i = 0; i < arr.length() && i < 30; i++) {
                    String s = arr.optString(i, "");
                    if (!s.isEmpty()) {
                        try { recentEvents.add(new JSONObject(s)); } catch (Throwable ignored) {}
                    }
                }
            }
        } catch (Throwable ignored) {}
    }

    private void addRecent(JSONObject ev) {
        synchronized (RECENT_LOCK) {
            recentEvents.add(0, ev);
            while (recentEvents.size() > 30) recentEvents.remove(recentEvents.size() - 1);
            try {
                JSONArray arr = new JSONArray();
                for (int i = 0; i < recentEvents.size(); i++) arr.put(recentEvents.get(i).toString());
                getSharedPreferences(PREFS, MODE_PRIVATE).edit().putString("recentEvents", arr.toString()).apply();
            } catch (Throwable ignored) {}
        }
    }
}