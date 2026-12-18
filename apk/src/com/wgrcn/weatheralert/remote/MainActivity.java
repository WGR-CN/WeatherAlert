package com.wgrcn.weatheralert.remote;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Context;
import android.content.SharedPreferences;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.text.Editable;
import android.text.InputFilter;
import android.text.InputType;
import android.text.TextWatcher;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.AdapterView;
import android.widget.ArrayAdapter;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.Spinner;
import android.widget.TextView;
import android.widget.Toast;

import org.json.JSONArray;
import org.json.JSONObject;

import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Date;
import java.util.List;
import java.util.Locale;

/**
 * 手机端主界面（纯原生控件，无 AndroidX 依赖）：
 * 配对连接、电脑状态、全屏预警应急解除卡片、最近推送、全部设置同步表单与电脑端全屏测试。
 */
public final class MainActivity extends Activity {
    private static final int POLL_VALUES[] = {60, 180, 300, 600, 900, 1800};
    private static final String POLL_LABELS[] = {"1 分钟", "3 分钟", "5 分钟", "10 分钟", "15 分钟", "30 分钟"};
    private static final String SOURCE_VALUES[] = {"auto", "xiaomi", "nmc"};
    private static final String SOURCE_LABELS[] = {"自动（小米天气优先）", "仅小米天气", "仅官方备用源（NMC）"};
    private static final String PREFS = RemoteService.PREFS;

    private static final int C_BLUE = Color.rgb(30, 99, 214);
    private static final int C_NAVY = Color.rgb(15, 43, 82);
    private static final int C_TEXT = Color.rgb(29, 41, 57);
    private static final int C_SUB = Color.rgb(102, 112, 133);
    private static final int C_GREEN = Color.rgb(21, 128, 61);
    private static final int C_RED = Color.rgb(185, 28, 28);
    private static final int C_ORANGE = Color.rgb(194, 65, 12);

    // 连接卡片
    private TextView tvStatus, tvSyncMsg;
    private EditText etPairKey;
    private Button btnConnect, btnDisconnect;

    // 全屏应急卡片
    private LinearLayout fsCard;
    private TextView tvFsTitle, tvFsInfo, tvFsCountdown, tvFsAuto;
    private EditText etUnlockCode;
    private Button btnUnlock;
    private JSONObject fsInfo = null;
    private long fsStateAt = 0L;

    // 电脑状态 / 最近推送
    private TextView tvPcStatus;
    private LinearLayout llEvents;

    // 设置表单
    private Spinner spProvince, spCity, spDistrict, spPoll, spSource;
    private EditText etBanner, etIntensity, etMagnitude, etFsSeconds, etExitCode;
    private CheckBox cbToast, cbSound, cbAuto, cbQuake, cbQuakeSound;
    private Button btnSave, btnReset, btnTest;

    // 辖区数据
    private static final class District { String code = "", name = ""; }
    private static final class City { String name = ""; final List<District> districts = new ArrayList<>(); }
    private static final class Province { String name = ""; final List<City> cities = new ArrayList<>(); }
    private final List<Province> tree = new ArrayList<>();
    private boolean treeLoaded = false;
    private long lastTreeReqAt = 0L;
    private String selectedLocationId = "";
    private boolean filling = false;
    private boolean settingsDirty = false;

    private String pendingSaveReqId = "", pendingUnlockReqId = "", pendingTestReqId = "";
    private LinearLayout rootLayout;

    private final Handler handler = new Handler(Looper.getMainLooper());
    private final Runnable tickRunnable = new Runnable() {
        @Override public void run() {
            try { refreshStatus(); updateFullscreenCountdown(); } catch (Throwable ignored) {}
            handler.postDelayed(this, 250);
        }
    };

    private final RemoteService.UiListener uiListener = new RemoteService.UiListener() {
        @Override public void onRemoteMessage(JSONObject msg) { handleRemoteMessage(msg); }
    };

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        buildUi();
        loadSavedPairKey();
        askNotificationPermissionIfNeeded();
        RemoteService.setUiListener(uiListener);
        if (RemoteService.lastState != null) {
            try { applyState(RemoteService.lastState, RemoteService.lastStateAt); } catch (Throwable ignored) {}
        }
        if (RemoteService.locationsMsg != null) {
            try { handleLocations(RemoteService.locationsMsg); } catch (Throwable ignored) {}
        }
        refreshEvents();
        refreshStatus();
        handler.post(tickRunnable);
    }

    @Override
    protected void onStart() {
        super.onStart();
        RemoteService.setUiListener(uiListener);
        refreshEvents();
        refreshStatus();
    }

    @Override
    protected void onStop() {
        super.onStop();
        if (RemoteService.uiListener == uiListener) RemoteService.setUiListener(null);
    }

    @Override
    protected void onDestroy() {
        handler.removeCallbacks(tickRunnable);
        if (RemoteService.uiListener == uiListener) RemoteService.setUiListener(null);
        super.onDestroy();
    }

    private void askNotificationPermissionIfNeeded() {
        try {
            if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission("android.permission.POST_NOTIFICATIONS") != android.content.pm.PackageManager.PERMISSION_GRANTED) {
                requestPermissions(new String[]{"android.permission.POST_NOTIFICATIONS"}, 100);
            }
        } catch (Throwable ignored) {}
    }

    // ============================ UI 构建 ============================

    private int dp(int v) { return (int) TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_DIP, v, getResources().getDisplayMetrics()); }

    private GradientDrawable roundBg(int color, int radiusDp) {
        GradientDrawable g = new GradientDrawable();
        g.setColor(color);
        g.setCornerRadius(dp(radiusDp));
        return g;
    }

    private LinearLayout newCard() {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        c.setPadding(dp(16), dp(14), dp(16), dp(14));
        c.setBackground(roundBg(Color.WHITE, 14));
        c.setElevation(dp(1));
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.topMargin = dp(12);
        c.setLayoutParams(lp);
        return c;
    }

    private TextView text(String s, float sp, int color, boolean bold) {
        TextView t = new TextView(this);
        t.setText(s);
        t.setTextSize(sp);
        t.setTextColor(color);
        if (bold) t.setTypeface(Typeface.DEFAULT_BOLD);
        return t;
    }

    private TextView cardTitle(String s) {
        TextView t = text(s, 16, C_NAVY, true);
        t.setPadding(0, 0, 0, dp(4));
        return t;
    }

    private TextView label(String s) {
        TextView t = text(s, 12.5f, C_SUB, false);
        t.setPadding(0, dp(10), 0, dp(4));
        return t;
    }

    private EditText editText(String hint, int inputType, String initial) {
        EditText e = new EditText(this);
        e.setHint(hint);
        e.setInputType(inputType);
        e.setTextSize(15);
        e.setTextColor(C_TEXT);
        e.setHintTextColor(Color.rgb(152, 162, 179));
        e.setSingleLine(true);
        e.setPadding(dp(10), dp(8), dp(10), dp(8));
        e.setBackground(roundBg(Color.rgb(242, 244, 247), 8));
        if (initial != null) e.setText(initial);
        return e;
    }

    private Button button(String text, int bgColor, int textColor) {
        Button b = new Button(this);
        b.setText(text);
        b.setAllCaps(false);
        b.setTextSize(15);
        b.setTextColor(textColor);
        b.setTypeface(Typeface.DEFAULT_BOLD);
        b.setBackground(roundBg(bgColor, 10));
        b.setPadding(dp(12), dp(10), dp(12), dp(10));
        b.setStateListAnimator(null);
        return b;
    }

    private Spinner spinner() {
        Spinner sp = new Spinner(this);
        sp.setAdapter(new ArrayAdapter<>(this, android.R.layout.simple_spinner_item, new ArrayList<String>()));
        return sp;
    }

    private void setSpinnerItems(Spinner sp, List<String> items, int selection) {
        ArrayAdapter<String> ad = new ArrayAdapter<>(this, android.R.layout.simple_spinner_item, items);
        ad.setDropDownViewResource(android.R.layout.simple_spinner_dropdown_item);
        sp.setAdapter(ad);
        if (selection >= 0 && selection < items.size()) sp.setSelection(selection);
    }

    private void buildUi() {
        ScrollView sv = new ScrollView(this);
        sv.setFillViewport(true);
        sv.setBackgroundColor(Color.rgb(244, 246, 250));
        rootLayout = new LinearLayout(this);
        rootLayout.setOrientation(LinearLayout.VERTICAL);
        rootLayout.setPadding(dp(16), dp(16), dp(16), dp(36));
        sv.addView(rootLayout);

        // 标题
        TextView header = text("天气预警 · 远程控制", 22, Color.WHITE, true);
        header.setGravity(Gravity.CENTER_VERTICAL);
        header.setPadding(dp(20), dp(20), dp(20), dp(20));
        header.setBackground(roundBg(C_NAVY, 16));
        rootLayout.addView(header);

        rootLayout.addView(buildConnectCard());
        fsCard = buildFullscreenCard();
        fsCard.setVisibility(View.GONE);
        rootLayout.addView(fsCard);
        rootLayout.addView(buildStatusCard());
        rootLayout.addView(buildEventsCard());
        rootLayout.addView(buildSettingsCard());
        setContentView(sv);
    }

    private LinearLayout buildConnectCard() {
        LinearLayout c = newCard();
        c.addView(cardTitle("连接电脑"));
        tvStatus = text("未连接", 15, C_BLUE, true);
        c.addView(tvStatus);
        c.addView(label("配对码（20 位，与电脑「设置 → 手机远程控制（公网）」里的配对码一致）"));
        etPairKey = editText("XXXXX-XXXXX-XXXXX-XXXXX", InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_CAP_CHARACTERS | InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS, null);
        etPairKey.setTypeface(Typeface.MONOSPACE);
        etPairKey.setTextSize(17);
        c.addView(etPairKey);

        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setPadding(0, dp(10), 0, 0);
        btnConnect = button("连接并保存", C_BLUE, Color.WHITE);
        LinearLayout.LayoutParams lp1 = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        row.addView(btnConnect, lp1);
        btnDisconnect = button("断开连接", Color.rgb(228, 231, 236), C_TEXT);
        LinearLayout.LayoutParams lp2 = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        lp2.leftMargin = dp(8);
        row.addView(btnDisconnect, lp2);
        c.addView(row);

        tvSyncMsg = text("尚未连接。输入电脑设置页显示的配对码后点击「连接并保存」。", 12.5f, C_SUB, false);
        tvSyncMsg.setPadding(0, dp(8), 0, 0);
        tvSyncMsg.setTextIsSelectable(true);
        c.addView(tvSyncMsg);

        btnConnect.setOnClickListener(new View.OnClickListener() {
            @Override public void onClick(View v) { doConnect(); }
        });
        btnDisconnect.setOnClickListener(new View.OnClickListener() {
            @Override public void onClick(View v) { doDisconnect(); }
        });
        return c;
    }

    private LinearLayout buildFullscreenCard() {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        c.setPadding(dp(16), dp(16), dp(16), dp(16));
        c.setBackground(roundBg(Color.rgb(198, 40, 40), 14));
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.topMargin = dp(12);
        c.setLayoutParams(lp);

        tvFsTitle = text("⚠ 电脑正在全屏霸屏地震预警", 18, Color.WHITE, true);
        c.addView(tvFsTitle);
        tvFsInfo = text("", 14, Color.WHITE, false);
        tvFsInfo.setPadding(0, dp(8), 0, dp(6));
        tvFsInfo.setLineSpacing(dp(2), 1f);
        c.addView(tvFsInfo);

        tvFsCountdown = text("S 波倒计时", 34, Color.WHITE, true);
        tvFsCountdown.setTypeface(Typeface.MONOSPACE, Typeface.BOLD);
        tvFsCountdown.setGravity(Gravity.CENTER);
        tvFsCountdown.setPadding(0, dp(6), 0, dp(4));
        c.addView(tvFsCountdown);

        tvFsAuto = text("", 13, Color.rgb(255, 235, 238), false);
        tvFsAuto.setGravity(Gravity.CENTER);
        c.addView(tvFsAuto);

        TextView l = text("输入 6 位退出码远程解除", 13, Color.WHITE, true);
        l.setPadding(0, dp(12), 0, dp(4));
        c.addView(l);

        etUnlockCode = new EditText(this);
        etUnlockCode.setHint("6 位数字");
        etUnlockCode.setInputType(InputType.TYPE_CLASS_NUMBER);
        etUnlockCode.setFilters(new InputFilter[]{new InputFilter.LengthFilter(6)});
        etUnlockCode.setTextSize(24);
        etUnlockCode.setTypeface(Typeface.MONOSPACE, Typeface.BOLD);
        etUnlockCode.setTextColor(Color.WHITE);
        etUnlockCode.setHintTextColor(Color.rgb(255, 205, 210));
        etUnlockCode.setGravity(Gravity.CENTER);
        etUnlockCode.setSingleLine(true);
        etUnlockCode.setBackground(roundBg(Color.rgb(239, 83, 80), 10));
        c.addView(etUnlockCode, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(54)));

        btnUnlock = button("解除全屏预警", Color.WHITE, Color.rgb(183, 28, 28));
        LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        blp.topMargin = dp(10);
        c.addView(btnUnlock, blp);
        btnUnlock.setOnClickListener(new View.OnClickListener() {
            @Override public void onClick(View v) { doUnlock(); }
        });
        return c;
    }

    private LinearLayout buildStatusCard() {
        LinearLayout c = newCard();
        c.addView(cardTitle("电脑状态"));
        tvPcStatus = text("等待电脑状态…", 13, Color.rgb(52, 64, 84), false);
        tvPcStatus.setLineSpacing(dp(3), 1f);
        tvPcStatus.setPadding(0, dp(4), 0, 0);
        tvPcStatus.setTextIsSelectable(true);
        c.addView(tvPcStatus);
        return c;
    }

    private LinearLayout buildEventsCard() {
        LinearLayout c = newCard();
        c.addView(cardTitle("最近推送"));
        llEvents = new LinearLayout(this);
        llEvents.setOrientation(LinearLayout.VERTICAL);
        c.addView(llEvents);
        return c;
    }

    private EditText addEditRow(LinearLayout parent, String title, String hint, int inputType, int maxLen) {
        TextView l = label(title);
        parent.addView(l);
        EditText e = editText(hint, inputType, null);
        if (maxLen > 0) e.setFilters(new InputFilter[]{new InputFilter.LengthFilter(maxLen)});
        parent.addView(e, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        return e;
    }

    private CheckBox addCheck(LinearLayout parent, String text) {
        CheckBox cb = new CheckBox(this);
        cb.setText(text);
        cb.setTextSize(14.5f);
        cb.setTextColor(C_TEXT);
        cb.setPadding(0, dp(6), 0, dp(2));
        parent.addView(cb);
        return cb;
    }

    private LinearLayout buildSettingsCard() {
        LinearLayout c = newCard();
        c.addView(cardTitle("电脑设置同步"));
        c.addView(label("辖区（省 / 市 / 区县，三级联动）"));
        LinearLayout locRow = new LinearLayout(this);
        locRow.setOrientation(LinearLayout.HORIZONTAL);
        spProvince = spinner(); spCity = spinner(); spDistrict = spinner();
        LinearLayout.LayoutParams s1 = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        LinearLayout.LayoutParams s2 = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        s2.leftMargin = dp(4);
        LinearLayout.LayoutParams s3 = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1.25f);
        s3.leftMargin = dp(4);
        locRow.addView(spProvince, s1);
        locRow.addView(spCity, s2);
        locRow.addView(spDistrict, s3);
        c.addView(locRow);

        etBanner = addEditRow(c, "预警小窗显示时长（秒，3–600）", "例如 30", InputType.TYPE_CLASS_NUMBER, 4);

        c.addView(label("自动刷新间隔"));
        spPoll = spinner();
        spPoll.setAdapter(new ArrayAdapter<>(this, android.R.layout.simple_spinner_item, POLL_LABELS));
        c.addView(spPoll);

        c.addView(label("天气数据源"));
        spSource = spinner();
        spSource.setAdapter(new ArrayAdapter<>(this, android.R.layout.simple_spinner_item, SOURCE_LABELS));
        c.addView(spSource);

        cbToast = addCheck(c, "启用预警小窗 / Windows 通知（toastEnabled）");
        cbSound = addCheck(c, "启用天气预警提示音（soundEnabled）");
        cbAuto = addCheck(c, "开机自动启动电脑端（autoStart）");
        cbQuake = addCheck(c, "启用电脑端地震预警（quakeEnabled）");
        cbQuakeSound = addCheck(c, "启用地震警报声（quakeSound）");

        etIntensity = addEditRow(c, "触发全屏的预估本地烈度阈值（3–12 度）", "例如 5", InputType.TYPE_CLASS_NUMBER | InputType.TYPE_NUMBER_FLAG_DECIMAL, 4);
        etMagnitude = addEditRow(c, "全国地震通知最低震级（0–9 级）", "例如 4.0", InputType.TYPE_CLASS_NUMBER | InputType.TYPE_NUMBER_FLAG_DECIMAL, 3);
        etFsSeconds = addEditRow(c, "全屏预警持续时长（秒，10–1800）", "例如 30", InputType.TYPE_CLASS_NUMBER, 4);
        etExitCode = addEditRow(c, "新的 6 位退出码（留空表示不修改）", "6 位数字（留空不修改）", InputType.TYPE_CLASS_NUMBER, 6);
        etExitCode.setTypeface(Typeface.MONOSPACE);

        btnSave = button("保存并同步到电脑", C_BLUE, Color.WHITE);
        LinearLayout.LayoutParams lpSave = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lpSave.topMargin = dp(14);
        c.addView(btnSave, lpSave);
        btnReset = button("放弃修改，从电脑重新同步", Color.rgb(228, 231, 236), C_TEXT);
        LinearLayout.LayoutParams lpReset = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lpReset.topMargin = dp(8);
        c.addView(btnReset, lpReset);

        TextView testLabel = text("测试与应急（请先确认电脑当前无人授课、无人使用）", 13, C_ORANGE, true);
        testLabel.setPadding(0, dp(18), 0, dp(6));
        c.addView(testLabel);
        btnTest = button("电脑端全屏测试（15 秒倒计时 / 30 秒自动结束）", Color.rgb(254, 243, 199), Color.rgb(146, 64, 14));
        c.addView(btnTest, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        TextView testNote = text("注意：全屏测试会让电脑立即进入红色闪屏霸屏预警，请仅在电脑空闲或需要验证时使用；触发后可在上方红色卡片输入 6 位退出码提前解除。", 12, C_SUB, false);
        testNote.setPadding(0, dp(6), 0, 0);
        testNote.setLineSpacing(dp(2), 1f);
        c.addView(testNote);

        // 事件绑定
        attachLocationListeners();
        attachDirtyWatchers();
        spPoll.setOnItemSelectedListener(new AdapterView.OnItemSelectedListener() {
            @Override public void onItemSelected(AdapterView<?> parent, View view, int pos, long id) { if (!filling) markDirty(); }
            @Override public void onNothingSelected(AdapterView<?> parent) {}
        });
        spSource.setOnItemSelectedListener(new AdapterView.OnItemSelectedListener() {
            @Override public void onItemSelected(AdapterView<?> parent, View view, int pos, long id) { if (!filling) markDirty(); }
            @Override public void onNothingSelected(AdapterView<?> parent) {}
        });
        View.OnClickListener cbListener = new View.OnClickListener() {
            @Override public void onClick(View v) { if (!filling) markDirty(); }
        };
        cbToast.setOnClickListener(cbListener);
        cbSound.setOnClickListener(cbListener);
        cbAuto.setOnClickListener(cbListener);
        cbQuake.setOnClickListener(cbListener);
        cbQuakeSound.setOnClickListener(cbListener);

        btnSave.setOnClickListener(new View.OnClickListener() {
            @Override public void onClick(View v) { doSave(); }
        });
        btnReset.setOnClickListener(new View.OnClickListener() {
            @Override public void onClick(View v) { doReset(); }
        });
        btnTest.setOnClickListener(new View.OnClickListener() {
            @Override public void onClick(View v) { confirmTestFullscreen(); }
        });
        return c;
    }

    private void attachDirtyWatchers() {
        TextWatcher w = new TextWatcher() {
            @Override public void beforeTextChanged(CharSequence s, int start, int count, int after) {}
            @Override public void onTextChanged(CharSequence s, int start, int before, int count) {}
            @Override public void afterTextChanged(Editable s) { if (!filling) markDirty(); }
        };
        etBanner.addTextChangedListener(w);
        etIntensity.addTextChangedListener(w);
        etMagnitude.addTextChangedListener(w);
        etFsSeconds.addTextChangedListener(w);
        etExitCode.addTextChangedListener(w);
    }

    private void attachLocationListeners() {
        spProvince.setOnItemSelectedListener(new AdapterView.OnItemSelectedListener() {
            @Override public void onItemSelected(AdapterView<?> parent, View view, int pos, long id) {
                if (filling || tree.isEmpty() || pos < 0 || pos >= tree.size()) return;
                filling = true;
                try {
                    updateCitySpinner(pos, 0, 0);
                    if (!tree.get(pos).cities.isEmpty() && !tree.get(pos).cities.get(0).districts.isEmpty())
                        selectedLocationId = tree.get(pos).cities.get(0).districts.get(0).code;
                } finally { scheduleFillingReset(350); }
                markDirty();
            }
            @Override public void onNothingSelected(AdapterView<?> parent) {}
        });
        spCity.setOnItemSelectedListener(new AdapterView.OnItemSelectedListener() {
            @Override public void onItemSelected(AdapterView<?> parent, View view, int pos, long id) {
                if (filling || tree.isEmpty()) return;
                int pi = spProvince.getSelectedItemPosition();
                if (pi < 0 || pi >= tree.size()) return;
                List<City> cities = tree.get(pi).cities;
                if (pos < 0 || pos >= cities.size()) return;
                filling = true;
                try {
                    updateDistrictSpinner(cities, pos, 0);
                    if (!cities.get(pos).districts.isEmpty()) selectedLocationId = cities.get(pos).districts.get(0).code;
                } finally { scheduleFillingReset(350); }
                markDirty();
            }
            @Override public void onNothingSelected(AdapterView<?> parent) {}
        });
        spDistrict.setOnItemSelectedListener(new AdapterView.OnItemSelectedListener() {
            @Override public void onItemSelected(AdapterView<?> parent, View view, int pos, long id) {
                if (filling || tree.isEmpty()) return;
                int pi = spProvince.getSelectedItemPosition();
                int ci = spCity.getSelectedItemPosition();
                if (pi < 0 || pi >= tree.size()) return;
                List<City> cities = tree.get(pi).cities;
                if (ci < 0 || ci >= cities.size()) return;
                List<District> ds = cities.get(ci).districts;
                if (pos < 0 || pos >= ds.size()) return;
                String code = ds.get(pos).code;
                if (!code.equals(selectedLocationId)) { selectedLocationId = code; markDirty(); }
            }
            @Override public void onNothingSelected(AdapterView<?> parent) {}
        });
    }

    private void scheduleFillingReset(long delayMs) {
        handler.postDelayed(new Runnable() { @Override public void run() { filling = false; } }, delayMs);
    }

    private void markDirty() {
        settingsDirty = true;
        tvSyncMsg.setTextColor(Color.rgb(181, 71, 8));
        tvSyncMsg.setText("设置已修改，点击下方「保存并同步到电脑」后才会生效。");
    }

    // ============================ 连接与指令 ============================

    private void loadSavedPairKey() {
        SharedPreferences prefs = getSharedPreferences(PREFS, MODE_PRIVATE);
        String key = RemoteCrypto.normalizePairKey(prefs.getString("pairKey", ""));
        if (key.length() == RemoteCrypto.PAIR_KEY_LENGTH) etPairKey.setText(RemoteCrypto.formatPairKey(key));
    }

    private void doConnect() {
        String norm = RemoteCrypto.normalizePairKey(etPairKey.getText().toString());
        if (norm.length() != RemoteCrypto.PAIR_KEY_LENGTH) {
            toast("配对码无效：应为 20 位字母数字（5 组 × 4 位）");
            return;
        }
        etPairKey.setText(RemoteCrypto.formatPairKey(norm));
        SharedPreferences prefs = getSharedPreferences(PREFS, MODE_PRIVATE);
        prefs.edit().putString("pairKey", norm).putString("host", "broker.emqx.io").putInt("port", 8883).putBoolean("enabled", true).apply();
        treeLoaded = false;
        tree.clear();
        lastTreeReqAt = 0L;
        fsInfo = null;
        fsStateAt = 0L;
        fsCard.setVisibility(View.GONE);
        settingsDirty = false;
        pendingSaveReqId = ""; pendingUnlockReqId = ""; pendingTestReqId = "";
        RemoteService.lastState = null;
        RemoteService.lastStateAt = 0L;
        RemoteService.locationsMsg = null;
        tvPcStatus.setText("等待电脑状态…");
        tvSyncMsg.setTextColor(C_SUB);
        tvSyncMsg.setText("正在连接公共中继（优先 TLS 8883）…");
        try {
            RemoteService.start(this);
        } catch (Throwable t) {
            tvSyncMsg.setTextColor(C_RED);
            tvSyncMsg.setText("启动后台服务失败：" + t.getMessage());
            return;
        }
        refreshStatus();
    }

    private void doDisconnect() {
        SharedPreferences prefs = getSharedPreferences(PREFS, MODE_PRIVATE);
        prefs.edit().putBoolean("enabled", false).apply();
        try { RemoteService.stop(this); } catch (Throwable ignored) {}
        RemoteService.connected = false;
        RemoteService.status = "未连接";
        tvSyncMsg.setTextColor(C_SUB);
        tvSyncMsg.setText("已断开连接。后台守护已停止；重新点击「连接并保存」即可恢复。");
        refreshStatus();
    }

    private void requestLocationsTree() {
        if (!RemoteService.connected) return;
        long now = System.currentTimeMillis();
        if (now - lastTreeReqAt < 7000) return;
        lastTreeReqAt = now;
        try {
            JSONObject cmd = new JSONObject();
            cmd.put("type", "locations");
            cmd.put("scope", "all");
            RemoteService.sendCommand(cmd);
        } catch (Throwable ignored) {}
    }

    private void requestState() {
        try {
            JSONObject cmd = new JSONObject();
            cmd.put("type", "get_state");
            RemoteService.sendCommand(cmd);
        } catch (Throwable ignored) {}
    }

    private void doSave() {
        try {
            int banner = parseInt(etBanner, "预警小窗显示时长");
            if (banner < 3 || banner > 600) throw new IllegalArgumentException("预警小窗显示时长需在 3–600 秒之间");
            double intensity = parseDouble(etIntensity, "触发全屏的预估本地烈度");
            if (intensity < 3.0 || intensity > 12.0) throw new IllegalArgumentException("触发全屏的预估本地烈度需在 3–12 度之间");
            double magnitude = parseDouble(etMagnitude, "全国地震通知最低震级");
            if (magnitude < 0.0 || magnitude > 9.0) throw new IllegalArgumentException("全国地震通知最低震级需在 0–9 级之间");
            int fsSeconds = parseInt(etFsSeconds, "全屏预警持续时长");
            if (fsSeconds < 10 || fsSeconds > 1800) throw new IllegalArgumentException("全屏预警持续时长需在 10–1800 秒之间");
            String code = etExitCode.getText().toString().trim();
            if (!code.isEmpty() && (code.length() != 6 || !isAllDigits(code))) throw new IllegalArgumentException("退出码必须为 6 位数字（留空表示不修改）");
            int pollIdx = spPoll.getSelectedItemPosition();
            if (pollIdx < 0 || pollIdx >= POLL_VALUES.length) pollIdx = 2;
            int srcIdx = spSource.getSelectedItemPosition();
            if (srcIdx < 0 || srcIdx >= SOURCE_VALUES.length) srcIdx = 0;
            if (!treeLoaded || selectedLocationId.isEmpty()) throw new IllegalArgumentException("辖区列表尚未从电脑加载完成，请稍候或点击「放弃修改，从电脑重新同步」");

            JSONObject patch = new JSONObject();
            patch.put("locationId", selectedLocationId);
            patch.put("bannerSeconds", banner);
            patch.put("pollSeconds", POLL_VALUES[pollIdx]);
            patch.put("sourceMode", SOURCE_VALUES[srcIdx]);
            patch.put("toastEnabled", cbToast.isChecked());
            patch.put("soundEnabled", cbSound.isChecked());
            patch.put("autoStart", cbAuto.isChecked());
            patch.put("quakeEnabled", cbQuake.isChecked());
            patch.put("quakeSound", cbQuakeSound.isChecked());
            patch.put("quakeLocalIntensity", intensity);
            patch.put("quakeNotifyMagnitude", magnitude);
            patch.put("quakeFullscreenSeconds", fsSeconds);
            if (!code.isEmpty()) patch.put("quakeExitCode", code);

            JSONObject cmd = new JSONObject();
            cmd.put("type", "set");
            cmd.put("patch", patch);
            String reqId = RemoteService.sendCommand(cmd);
            if (reqId == null) {
                tvSyncMsg.setTextColor(C_RED);
                tvSyncMsg.setText("✗ 尚未连接电脑，无法同步。请确认顶部状态为「已连接 · 电脑在线」。");
                toast("尚未连接电脑，无法同步");
                return;
            }
            pendingSaveReqId = reqId;
            tvSyncMsg.setTextColor(C_SUB);
            tvSyncMsg.setText("正在发送设置到电脑，等待确认…");
        } catch (IllegalArgumentException e) {
            tvSyncMsg.setTextColor(C_RED);
            tvSyncMsg.setText("✗ " + e.getMessage());
            toast(e.getMessage());
        } catch (Throwable t) {
            tvSyncMsg.setTextColor(C_RED);
            tvSyncMsg.setText("✗ 保存失败：" + t.getMessage());
        }
    }

    private void doReset() {
        settingsDirty = false;
        pendingSaveReqId = "";
        if (RemoteService.lastState != null) {
            applyState(RemoteService.lastState, RemoteService.lastStateAt);
            tvSyncMsg.setTextColor(C_SUB);
            tvSyncMsg.setText("已放弃修改，并重新读取电脑当前设置。");
        } else {
            tvSyncMsg.setTextColor(C_SUB);
            tvSyncMsg.setText("尚未收到电脑状态，暂时无法重新同步。");
        }
    }

    private void confirmTestFullscreen() {
        new AlertDialog.Builder(this)
                .setTitle("电脑端全屏测试")
                .setMessage("将让电脑立即进入全屏霸屏地震测试预警：倒计时 15 秒，30 秒后自动结束（测试为非真实地震）。\n\n如果电脑正在授课或有人正在使用，请勿执行！确认现在触发吗？")
                .setNegativeButton("取消", null)
                .setPositiveButton("确认触发", new android.content.DialogInterface.OnClickListener() {
                    @Override public void onClick(android.content.DialogInterface dialog, int which) { sendTestFullscreen(); }
                }).show();
    }

    private void sendTestFullscreen() {
        try {
            JSONObject cmd = new JSONObject();
            cmd.put("type", "test_fullscreen");
            cmd.put("countdownSeconds", 15);
            cmd.put("fullscreenSeconds", 30);
            String reqId = RemoteService.sendCommand(cmd);
            if (reqId == null) { toast("尚未连接电脑，无法触发测试"); return; }
            pendingTestReqId = reqId;
            tvSyncMsg.setTextColor(C_SUB);
            tvSyncMsg.setText("已发送全屏测试指令，等待电脑确认…");
        } catch (Throwable t) { toast("发送失败：" + t.getMessage()); }
    }

    private void doUnlock() {
        String code = etUnlockCode.getText().toString().trim();
        if (code.length() != 6 || !isAllDigits(code)) {
            toast("请输入 6 位数字退出码");
            return;
        }
        try {
            JSONObject cmd = new JSONObject();
            cmd.put("type", "unlock");
            cmd.put("code", code);
            String reqId = RemoteService.sendCommand(cmd);
            if (reqId == null) { toast("尚未连接电脑，无法发送退出码"); return; }
            pendingUnlockReqId = reqId;
            tvSyncMsg.setTextColor(C_SUB);
            tvSyncMsg.setText("正在发送退出码以解除全屏预警…");
        } catch (Throwable t) { toast("发送失败：" + t.getMessage()); }
    }

    private static boolean isAllDigits(String s) {
        if (s.isEmpty()) return false;
        for (int i = 0; i < s.length(); i++) { char c = s.charAt(i); if (c < '0' || c > '9') return false; }
        return true;
    }

    private int parseInt(EditText e, String name) {
        String s = e.getText().toString().trim();
        if (s.isEmpty()) throw new IllegalArgumentException(name + "不能为空");
        try { return Integer.parseInt(s); } catch (NumberFormatException ex) { throw new IllegalArgumentException(name + "必须是整数"); }
    }

    private double parseDouble(EditText e, String name) {
        String s = e.getText().toString().trim();
        if (s.isEmpty()) throw new IllegalArgumentException(name + "不能为空");
        try {
            double v = Double.parseDouble(s);
            if (Double.isNaN(v) || Double.isInfinite(v)) throw new NumberFormatException();
            return v;
        } catch (NumberFormatException ex) { throw new IllegalArgumentException(name + "必须是数字"); }
    }

    // ============================ 消息处理 ============================

    private void handleRemoteMessage(JSONObject msg) {
        if (msg == null) { refreshStatus(); return; }
        String type = msg.optString("type");
        if ("state".equals(type)) {
            applyState(msg, System.currentTimeMillis());
        } else if ("reply".equals(type)) {
            handleReply(msg);
        } else if ("location_list".equals(type)) {
            handleLocations(msg);
        } else if ("event".equals(type)) {
            refreshEvents();
        }
    }

    private void handleReply(JSONObject msg) {
        String reqId = msg.optString("reqId", "");
        boolean ok = msg.optBoolean("ok", false);
        String message = msg.optString("message", "");

        if (!pendingSaveReqId.isEmpty() && pendingSaveReqId.equals(reqId)) {
            pendingSaveReqId = "";
            if (ok) {
                settingsDirty = false;
                tvSyncMsg.setTextColor(C_GREEN);
                tvSyncMsg.setText("✓ " + message);
                toast(message);
                requestState();
            } else {
                tvSyncMsg.setTextColor(C_RED);
                tvSyncMsg.setText("✗ 同步失败：" + message);
                toast("同步失败：" + message);
            }
            return;
        }
        if (!pendingUnlockReqId.isEmpty() && pendingUnlockReqId.equals(reqId)) {
            pendingUnlockReqId = "";
            tvSyncMsg.setTextColor(ok ? C_GREEN : C_RED);
            tvSyncMsg.setText((ok ? "✓ " : "✗ ") + message);
            toast(message);
            if (ok) etUnlockCode.setText("");
            requestState();
            return;
        }
        if (!pendingTestReqId.isEmpty() && pendingTestReqId.equals(reqId)) {
            pendingTestReqId = "";
            tvSyncMsg.setTextColor(ok ? C_GREEN : C_RED);
            tvSyncMsg.setText((ok ? "✓ " : "✗ ") + message);
            toast(message);
            requestState();
            return;
        }
        if (ok && !message.isEmpty()) {
            tvSyncMsg.setTextColor(C_GREEN);
            tvSyncMsg.setText("✓ " + message);
        } else if (!ok && !message.isEmpty()) {
            tvSyncMsg.setTextColor(C_RED);
            tvSyncMsg.setText("✗ " + message);
        }
    }

    private void handleLocations(JSONObject msg) {
        if (!"all".equals(msg.optString("scope"))) return;
        try {
            JSONArray ps = msg.optJSONArray("provinces");
            if (ps == null) return;
            List<Province> parsed = new ArrayList<>();
            for (int i = 0; i < ps.length(); i++) {
                JSONObject po = ps.optJSONObject(i);
                if (po == null) continue;
                Province p = new Province();
                p.name = po.optString("name", "");
                JSONArray cs = po.optJSONArray("cities");
                if (cs != null) {
                    for (int j = 0; j < cs.length(); j++) {
                        JSONObject co = cs.optJSONObject(j);
                        if (co == null) continue;
                        City c = new City();
                        c.name = co.optString("name", "");
                        JSONArray ds = co.optJSONArray("districts");
                        if (ds != null) {
                            for (int k = 0; k < ds.length(); k++) {
                                JSONObject dobj = ds.optJSONObject(k);
                                if (dobj == null) continue;
                                District d = new District();
                                d.code = dobj.optString("code", "");
                                d.name = dobj.optString("name", "");
                                if (!d.code.isEmpty()) c.districts.add(d);
                            }
                        }
                        if (!c.districts.isEmpty()) p.cities.add(c);
                    }
                }
                if (!p.cities.isEmpty()) parsed.add(p);
            }
            if (parsed.isEmpty()) return;
            tree.clear();
            tree.addAll(parsed);
            treeLoaded = true;

            String selId = msg.optString("selectedId", "");
            if (RemoteService.lastState != null) {
                JSONObject st = RemoteService.lastState.optJSONObject("settings");
                if (st != null) {
                    String cur = st.optString("locationId", "");
                    if (!cur.isEmpty()) selId = cur;
                }
            }
            // 若用户已经改过设置，不覆盖其选择
            if (settingsDirty && !selectedLocationId.isEmpty()) selId = selectedLocationId;
            populateLocationSpinners(selId);
        } catch (Throwable ignored) {}
    }

    private int[] findDistrict(String districtId) {
        for (int i = 0; i < tree.size(); i++) {
            Province p = tree.get(i);
            for (int j = 0; j < p.cities.size(); j++) {
                City c = p.cities.get(j);
                for (int k = 0; k < c.districts.size(); k++) {
                    if (c.districts.get(k).code.equals(districtId)) return new int[]{i, j, k};
                }
            }
        }
        return new int[]{0, 0, 0};
    }

    private void populateLocationSpinners(String districtId) {
        if (tree.isEmpty()) return;
        int[] idx = findDistrict(districtId);
        filling = true;
        boolean ok = false;
        try {
            List<String> pn = new ArrayList<>();
            for (Province p : tree) pn.add(p.name);
            setSpinnerItems(spProvince, pn, idx[0]);
            updateCitySpinner(idx[0], idx[1], idx[2]);
            if (!tree.get(idx[0]).cities.isEmpty() && !tree.get(idx[0]).cities.get(idx[1]).districts.isEmpty()) {
                selectedLocationId = tree.get(idx[0]).cities.get(idx[1]).districts.get(idx[2]).code;
            }
            ok = true;
        } finally { scheduleFillingReset(450); }
        if (ok) tvSyncMsg.setTextColor(C_SUB);
    }

    private void updateCitySpinner(int pi, int ci, int di) {
        List<City> cities = tree.get(pi).cities;
        List<String> cn = new ArrayList<>();
        for (City c : cities) cn.add(c.name);
        if (ci < 0 || ci >= cities.size()) ci = 0;
        setSpinnerItems(spCity, cn, ci);
        updateDistrictSpinner(cities, ci, di);
    }

    private void updateDistrictSpinner(List<City> cities, int ci, int di) {
        if (ci < 0 || ci >= cities.size()) return;
        List<District> ds = cities.get(ci).districts;
        List<String> dn = new ArrayList<>();
        for (District d : ds) dn.add(d.name);
        if (di < 0 || di >= ds.size()) di = 0;
        setSpinnerItems(spDistrict, dn, di);
    }

    private void selectDistrictById(String id) {
        if (!treeLoaded || tree.isEmpty() || id.isEmpty()) return;
        int[] idx = findDistrict(id);
        boolean already = id.equals(selectedLocationId)
                && spProvince.getSelectedItemPosition() == idx[0]
                && spCity.getSelectedItemPosition() == idx[1]
                && spDistrict.getSelectedItemPosition() == idx[2];
        if (already) return;
        filling = true;
        try {
            spProvince.setSelection(idx[0]);
            updateCitySpinner(idx[0], idx[1], idx[2]);
            selectedLocationId = id;
        } finally { scheduleFillingReset(350); }
    }

    private void applyState(JSONObject state, long receivedAt) {
        JSONObject fs = state.optJSONObject("fullscreen");
        if (fs != null && fs.optBoolean("active", false)) {
            fsInfo = fs;
            fsStateAt = receivedAt > 0 ? receivedAt : System.currentTimeMillis();
            fsCard.setVisibility(View.VISIBLE);
            updateFullscreenCountdown();
        } else {
            fsInfo = null;
            fsCard.setVisibility(View.GONE);
        }

        StringBuilder sb = new StringBuilder();
        JSONObject weather = state.optJSONObject("weather");
        JSONObject quake = state.optJSONObject("quake");
        String pcVersion = state.optString("pcVersion", "?");
        sb.append("电脑版本：v").append(pcVersion);
        String locLabel = state.optString("locationLabel", "");
        if (!locLabel.isEmpty()) sb.append("　辖区：").append(locLabel);
        sb.append("\n最近同步：").append(new SimpleDateFormat("HH:mm:ss", Locale.getDefault()).format(new Date()));
        if (weather != null) {
            sb.append("\n天气：").append(weather.optString("headline", "暂无预警"));
            int n = weather.optInt("alertCount", 0);
            if (n > 0) sb.append("（共 ").append(n).append(" 条预警）");
            String src = weather.optString("source", "");
            if (!src.isEmpty()) sb.append(" · 源：").append(src);
        }
        if (quake != null) {
            boolean enabled = quake.optBoolean("enabled", true);
            sb.append("\n地震监测：").append(enabled ? "已启用" : "已关闭")
                    .append(" · EEW ").append(quake.optBoolean("eewOnline", false) ? "在线" : "离线")
                    .append(" · 官方台网 ").append(quake.optBoolean("officialOnline", false) ? "在线" : "离线");
            JSONObject latest = quake.optJSONObject("latest");
            if (latest != null) {
                sb.append("\n最新地震：").append(latest.optString("place", "")).append(" ").append(latest.optString("magnitudeText", ""))
                        .append("（").append(latest.optString("time", "")).append("）");
                if (latest.optBoolean("isTest", false)) sb.append("【测试】");
                sb.append("\n预估本地烈度 ").append(fmt1(latest.optDouble("localIntensity", 0))).append(" 度（")
                        .append(latest.optString("localIntensityRoman", "")).append("）· 距你约 ")
                        .append(Math.round(latest.optDouble("distanceKm", 0))).append(" km");
            } else {
                sb.append("\n最新地震：暂无");
            }
        }
        tvPcStatus.setText(sb.toString());

        JSONObject settings = state.optJSONObject("settings");
        if (settings != null && !settingsDirty) fillSettings(settings);

        if (RemoteService.connected && !treeLoaded) requestLocationsTree();
    }

    private void fillSettings(JSONObject s) {
        filling = true;
        try {
            etBanner.setText(String.valueOf(s.optInt("bannerSeconds", 300)));
            int poll = s.optInt("pollSeconds", 300);
            int pollIdx = 2;
            for (int i = 0; i < POLL_VALUES.length; i++) if (POLL_VALUES[i] == poll) { pollIdx = i; break; }
            spPoll.setSelection(pollIdx);
            String src = s.optString("sourceMode", "auto");
            int srcIdx = 0;
            for (int i = 0; i < SOURCE_VALUES.length; i++) if (SOURCE_VALUES[i].equals(src)) { srcIdx = i; break; }
            spSource.setSelection(srcIdx);
            cbToast.setChecked(s.optBoolean("toastEnabled", true));
            cbSound.setChecked(s.optBoolean("soundEnabled", true));
            cbAuto.setChecked(s.optBoolean("autoStart", true));
            cbQuake.setChecked(s.optBoolean("quakeEnabled", true));
            cbQuakeSound.setChecked(s.optBoolean("quakeSound", true));
            etIntensity.setText(trimNumber(s.optDouble("quakeLocalIntensity", 5.0)));
            etMagnitude.setText(trimNumber(s.optDouble("quakeNotifyMagnitude", 4.0)));
            etFsSeconds.setText(String.valueOf(s.optInt("quakeFullscreenSeconds", 30)));
            etExitCode.setText("");
            if (treeLoaded) selectDistrictById(s.optString("locationId", ""));
        } finally { scheduleFillingReset(350); }
    }

    private static String trimNumber(double d) {
        if (Double.isNaN(d) || Double.isInfinite(d)) return "";
        if (Math.abs(d - Math.rint(d)) < 1e-9) return String.valueOf((long) Math.rint(d));
        return String.valueOf(d);
    }

    private static String fmt1(double d) { return String.format(Locale.US, "%.1f", d); }

    private void updateFullscreenCountdown() {
        if (fsInfo == null) return;
        try {
            boolean test = fsInfo.optBoolean("isTest", false);
            tvFsTitle.setText(test ? "⚠【测试】电脑正在全屏霸屏地震预警" : "⚠ 电脑正在全屏霸屏地震预警");
            String place = fsInfo.optString("place", "");
            String mag = fsInfo.optString("magnitudeText", "");
            String depth = fsInfo.optString("depthText", "");
            double dist = fsInfo.optDouble("distanceKm", 0);
            double li = fsInfo.optDouble("localIntensity", 0);
            String roman = fsInfo.optString("localIntensityRoman", "");
            String origin = fsInfo.optString("originTime", "");
            tvFsInfo.setText(place + " " + mag + " 地震\n震源深度 " + depth + " · 距你约 " + Math.round(dist) + " km\n预估本地烈度 " + fmt1(li) + " 度（" + roman + "）· 发震 " + origin);

            long elapsedMs = Math.max(0, System.currentTimeMillis() - fsStateAt);
            long elapsedSec = elapsedMs / 1000;
            int cd0 = fsInfo.optInt("countdownSeconds", 0);
            boolean arrived = fsInfo.optBoolean("arrived", false) || (cd0 - elapsedSec <= 0);
            if (arrived) {
                tvFsCountdown.setText("地震波已到达");
            } else {
                tvFsCountdown.setText("S 波倒计时 " + (cd0 - elapsedSec) + " 秒");
            }
            int auto0 = fsInfo.optInt("autoCloseRemainingSeconds", 0);
            int autoLeft = (int) Math.max(0, auto0 - elapsedSec);
            int codeLen = fsInfo.optInt("exitCodeLength", 6);
            tvFsAuto.setText("全屏自动结束剩余 " + autoLeft + " 秒 · 退出码 " + codeLen + " 位");
        } catch (Throwable ignored) {}
    }

    private void refreshStatus() {
        long now = System.currentTimeMillis();
        String st;
        if (RemoteService.connected) {
            if (RemoteService.lastStateAt > 0 && now - RemoteService.lastStateAt <= 15000) {
                st = "● 已连接 · 电脑在线" + (RemoteService.connectionDetail.isEmpty() ? "" : "（" + RemoteService.connectionDetail + "）");
            } else if (RemoteService.lastStateAt > 0) {
                st = "● 中继已连接，等待电脑状态（" + ((now - RemoteService.lastStateAt) / 1000) + " 秒未更新，电脑可能离线）";
            } else {
                st = "● 中继已连接，正在等待电脑响应…";
            }
        } else if (RemoteService.running) {
            st = "○ 正在连接公共中继…";
        } else {
            st = "○ 未连接（后台守护未运行）";
        }
        if (!st.equals(tvStatus.getText().toString())) tvStatus.setText(st);
        if (RemoteService.connected && !treeLoaded) requestLocationsTree();
    }

    private void refreshEvents() {
        List<JSONObject> list = RemoteService.getRecentEvents();
        llEvents.removeAllViews();
        if (list.isEmpty()) {
            TextView empty = text("暂无推送。电脑收到天气预警、地震预警或全屏解除时，会在这里和系统通知栏提醒你。", 12.5f, C_SUB, false);
            empty.setPadding(0, dp(6), 0, dp(4));
            llEvents.addView(empty);
            return;
        }
        int n = Math.min(list.size(), 8);
        for (int i = 0; i < n; i++) {
            JSONObject ev = list.get(i);
            String kind = ev.optString("kind", "");
            String prefix;
            int color = C_TEXT;
            if ("weather".equals(kind)) {
                prefix = "【天气·" + ev.optString("levelName", ev.optString("level", "")) + "】";
                color = "Red".equals(ev.optString("level")) ? C_RED : C_ORANGE;
            } else if ("quake_local".equals(kind)) { prefix = "【本辖区地震预警】"; color = C_RED; }
            else if ("quake_remote".equals(kind)) { prefix = "【其他辖区地震】"; color = C_ORANGE; }
            else if ("quake_end".equals(kind)) { prefix = "【全屏已解除】"; color = C_GREEN; }
            else { prefix = "【提醒】"; }
            String title = ev.optString("title", "");
            String body = ev.optString("body", "");
            String bodyShort = body.length() > 160 ? body.substring(0, 160) + "…" : body;
            TextView tv = text(prefix + title + "\n" + bodyShort, 12.5f, color, false);
            tv.setPadding(0, dp(8), 0, dp(8));
            tv.setLineSpacing(dp(2), 1f);
            llEvents.addView(tv);
            if (i < n - 1) {
                View div = new View(this);
                div.setBackgroundColor(Color.rgb(234, 236, 240));
                llEvents.addView(div, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(1)));
            }
        }
    }

    private void toast(String s) {
        try { Toast.makeText(this, s, Toast.LENGTH_SHORT).show(); } catch (Throwable ignored) {}
    }
}