package com.wgrcn.weatheralert.remote;

import org.json.JSONObject;

import java.nio.charset.StandardCharsets;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.UUID;

/**
 * 手机端远程连接：连接 EMQX 公共 Broker（TLS 8883 优先，失败回退明文 1883 + 应用层加密），
 * 订阅 state/evt 主题，向 cmd 主题发送加密指令。所有回调运行在后台线程，调用方需自行切回主线程。
 */
public final class RemoteClient {
    public interface Callback {
        void onConnectionChanged(boolean connected, String detail);
        void onState(JSONObject state, long receivedAtMs);
        void onMessage(JSONObject message);
    }

    private final String pairKey;
    private final String host;
    private final int port;
    private final Callback callback;
    private final RemoteCrypto.Derived keys;

    private final Object seenLock = new Object();
    private final LinkedHashMap<String, Long> seenIds = new LinkedHashMap<>();

    private volatile boolean running;
    private volatile MqttLite mqtt;
    private Thread thread;

    // 心跳与失效检测：MQTT 3.1.1 的 KeepAlive 要求「客户端 -> Broker」持续发控制报文，
    // 只收状态不下发任何报文时 Broker 会在 1.5 × KeepAlive（约 67.5 秒）后踢掉客户端，
    // 表现为每隔约一分钟「连上又重连」。每 15 秒发 PINGREQ 即可稳定保活。
    private static final long PING_INTERVAL_MS = 15000L;
    private static final long STALE_TIMEOUT_MS = 40000L; // 15s 心跳 + 余量；超过此时长无任何下行报文视为半开连接

    private final Object sleepLock = new Object();
    private volatile boolean wakeRequested = false;

    public RemoteClient(String pairKey, String host, int port, Callback callback) {
        this.pairKey = RemoteCrypto.normalizePairKey(pairKey);
        this.host = (host == null || host.isEmpty()) ? "broker.emqx.io" : host;
        this.port = port <= 0 ? 8883 : port;
        this.callback = callback;
        this.keys = RemoteCrypto.derive(this.pairKey);
    }

    public String getChannelId() { return keys.channelId; }

    public void start() {
        if (running) return;
        running = true;
        thread = new Thread(this::runLoop, "wa-remote-client");
        thread.setDaemon(true);
        thread.start();
    }

    public void stop() {
        running = false;
        synchronized (sleepLock) { wakeRequested = true; sleepLock.notifyAll(); }
        MqttLite m = mqtt;
        if (m != null) { try { m.close(); } catch (Throwable ignored) {} }
        if (thread != null) thread.interrupt();
    }

    /**
     * 外部触发（如系统网络恢复 / Wi-Fi 与移动网络切换）：立即中断退避等待并关闭旧连接，尽快重连。
     */
    public void nudge() {
        synchronized (sleepLock) { wakeRequested = true; sleepLock.notifyAll(); }
        MqttLite m = mqtt;
        if (m != null) { try { m.close(); } catch (Throwable ignored) {} }
    }

    private boolean waitBackoff(int seconds) {
        long end = System.currentTimeMillis() + seconds * 1000L;
        synchronized (sleepLock) {
            while (running && !wakeRequested) {
                long rem = end - System.currentTimeMillis();
                if (rem <= 0) break;
                try { sleepLock.wait(Math.min(500L, rem)); } catch (InterruptedException ie) { return false; }
            }
            wakeRequested = false;
        }
        return running;
    }

    public boolean isConnected() {
        MqttLite m = mqtt;
        return m != null && m.isConnected();
    }

    /**
     * 发送加密指令。自动补充 id/ts/reqId；返回 reqId，未连接或发送失败返回 null。
     */
    public String sendCommand(JSONObject cmd) {
        MqttLite m = mqtt;
        if (m == null || !m.isConnected()) return null;
        try {
            String id = cmd.optString("id", "");
            if (id.isEmpty()) { id = UUID.randomUUID().toString().replace("-", ""); cmd.put("id", id); }
            if (!cmd.has("ts")) cmd.put("ts", System.currentTimeMillis());
            String reqId = cmd.optString("reqId", "");
            if (reqId.isEmpty()) { reqId = UUID.randomUUID().toString().replace("-", ""); cmd.put("reqId", reqId); }
            String plain = cmd.toString();
            String b64 = RemoteCrypto.encrypt(keys.encKey, RemoteCrypto.AAD_CMD, plain);
            boolean ok = m.publish(keys.cmdTopic, b64.getBytes(StandardCharsets.UTF_8), 1, false);
            return ok ? reqId : null;
        } catch (Throwable t) {
            return null;
        }
    }

    private void runLoop() {
        int backoff = 3;
        while (running) {
            MqttLite client = null;
            boolean tlsOk = false;
            try {
                String cid = "wa_phone_" + keys.channelId.substring(0, 10);
                if (port == 8883) {
                    try {
                        MqttLite tls = new MqttLite(host, 8883, true, cid);
                        tls.setListener(makeListener(tls));
                        tls.connect(8000);
                        client = tls;
                        tlsOk = true;
                    } catch (Throwable te) {
                        client = null;
                    }
                }
                if (client == null) {
                    int plainPort = port == 8883 ? 1883 : port;
                    MqttLite plain = new MqttLite(host, plainPort, false, cid + "p");
                    plain.setListener(makeListener(plain));
                    plain.connect(8000);
                    client = plain;
                }
                final MqttLite active = client;
                boolean sub1 = active.subscribe(keys.stateTopic, 1);
                boolean sub2 = active.subscribe(keys.evtTopic, 1);
                if (!sub1 || !sub2) throw new java.io.IOException("订阅主题失败");
                mqtt = active;
                backoff = 3;
                try { callback.onConnectionChanged(true, tlsOk ? host + ":8883（TLS）" : host + ":1883（应用层加密）"); } catch (Throwable ignored) {}
                JSONObject hello = new JSONObject();
                hello.put("type", "hello");
                sendCommand(hello);
                long lastPing = System.currentTimeMillis();
                while (running && active.isConnected()) {
                    long now = System.currentTimeMillis();
                    if (now - lastPing >= PING_INTERVAL_MS) {
                        lastPing = now;
                        active.ping();
                    }
                    long lastRx = active.getLastReceivedAt();
                    if (lastRx > 0 && now - lastRx > STALE_TIMEOUT_MS) {
                        // 半开连接（网络静默中断 / NAT 超时）：主动关闭并重连
                        active.close();
                        break;
                    }
                    Thread.sleep(400);
                }
            } catch (InterruptedException ie) {
                break;
            } catch (Throwable t) {
                // 连接失败，进入退避重连
            } finally {
                if (client != null) { try { client.close(); } catch (Throwable ignored) {} }
                if (mqtt == client) mqtt = null;
            }
            if (!running) break;
            try { callback.onConnectionChanged(false, "未连接"); } catch (Throwable ignored) {}
            if (!waitBackoff(backoff)) break;
            backoff = Math.min(30, backoff * 2);
        }
    }

    private MqttLite.Listener makeListener(final MqttLite owner) {
        return new MqttLite.Listener() {
            @Override public void onMessage(String topic, byte[] payload) { handleRaw(topic, payload); }
            @Override public void onLog(String message) { /* 静默 */ }
        };
    }

    private void handleRaw(String topic, byte[] payload) {
        try {
            if (keys.stateTopic.equals(topic)) {
                String plain = RemoteCrypto.decrypt(keys.encKey, RemoteCrypto.AAD_STATE, payload);
                if (plain == null) return;
                JSONObject obj = new JSONObject(plain);
                if ("state".equals(obj.optString("type"))) {
                    callback.onState(obj, System.currentTimeMillis());
                }
                return;
            }
            if (keys.evtTopic.equals(topic)) {
                String plain = RemoteCrypto.decrypt(keys.encKey, RemoteCrypto.AAD_EVT, payload);
                if (plain == null) return;
                JSONObject obj = new JSONObject(plain);
                String id = obj.optString("id", "");
                if (!id.isEmpty()) {
                    synchronized (seenLock) {
                        if (seenIds.containsKey(id)) return;
                        seenIds.put(id, System.currentTimeMillis());
                        if (seenIds.size() > 300) {
                            java.util.Iterator<Map.Entry<String, Long>> it = seenIds.entrySet().iterator();
                            while (it.hasNext() && seenIds.size() > 200) { it.next(); it.remove(); }
                        }
                    }
                }
                callback.onMessage(obj);
            }
        } catch (Throwable ignored) {
            // 损坏或非本频道消息：静默丢弃
        }
    }
}