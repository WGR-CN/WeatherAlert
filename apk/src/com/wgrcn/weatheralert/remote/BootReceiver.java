package com.wgrcn.weatheralert.remote;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.os.Build;

/** 开机后如已启用远程守护，则尝试恢复前台服务（部分国产 ROM 需在系统设置中允许自启动）。 */
public final class BootReceiver extends BroadcastReceiver {
    @Override
    public void onReceive(Context context, Intent intent) {
        try {
            if (intent == null || !Intent.ACTION_BOOT_COMPLETED.equals(intent.getAction())) return;
            SharedPreferences prefs = context.getSharedPreferences(RemoteService.PREFS, Context.MODE_PRIVATE);
            if (!prefs.getBoolean("enabled", false)) return;
            String key = RemoteCrypto.normalizePairKey(prefs.getString("pairKey", ""));
            if (key.length() != RemoteCrypto.PAIR_KEY_LENGTH) return;
            Intent i = new Intent(context, RemoteService.class);
            i.setAction(RemoteService.ACTION_START);
            if (Build.VERSION.SDK_INT >= 26) context.startForegroundService(i); else context.startService(i);
        } catch (Throwable ignored) {
            // 部分系统在后台禁止启动前台服务；用户手动打开 App 后会自动恢复
        }
    }
}