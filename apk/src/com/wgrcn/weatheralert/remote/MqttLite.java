package com.wgrcn.weatheralert.remote;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.net.SocketTimeoutException;
import java.nio.charset.StandardCharsets;
import java.util.Arrays;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicInteger;

import javax.net.ssl.SSLParameters;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.SSLSocketFactory;

/**
 * 无第三方依赖的极简 MQTT 3.1.1 客户端（QoS0/1、clean session、keepalive=45s）。
 * 与电脑端 MqttLiteClient 使用相同的主题与报文格式；TLS 失败由上层回退 1883 明文（应用层仍为 AES-GCM）。
 */
public final class MqttLite {
    public interface Listener {
        void onMessage(String topic, byte[] payload);
        void onLog(String message);
    }

    private static final int KEEPALIVE_SECONDS = 45;
    private static final int READ_TIMEOUT_MS = 45000;

    private final String host;
    private final int port;
    private final boolean useTls;
    private final String clientId;
    private final Object writeLock = new Object();
    private final ConcurrentHashMap<Integer, CountDownLatch> subLatches = new ConcurrentHashMap<>();
    private final AtomicInteger nextPacketId = new AtomicInteger(1);

    private volatile Socket socket;
    private volatile InputStream in;
    private volatile OutputStream out;
    private volatile boolean connected;
    private volatile long lastReceivedAt = 0L;
    private volatile Listener listener;
    private Thread reader;

    public MqttLite(String host, int port, boolean useTls, String clientId) {
        this.host = host;
        this.port = port;
        this.useTls = useTls;
        this.clientId = clientId;
    }

    public void setListener(Listener l) { this.listener = l; }
    public boolean isConnected() { return connected; }
    public boolean isTls() { return useTls; }
    /** 最近一次收到 Broker 任意报文（含 PINGRESP）的时间戳，用于检测半开连接。 */
    public long getLastReceivedAt() { return lastReceivedAt; }

    private void log(String m) {
        Listener l = listener;
        if (l != null) { try { l.onLog(m); } catch (Throwable ignored) {} }
    }

    public void connect(int timeoutMs) throws IOException {
        Socket raw = new Socket();
        try {
            raw.connect(new InetSocketAddress(host, port), timeoutMs);
            raw.setSoTimeout(READ_TIMEOUT_MS);
            raw.setTcpNoDelay(true);
            Socket s = raw;
            if (useTls) {
                SSLSocket ssl = (SSLSocket) ((SSLSocketFactory) SSLSocketFactory.getDefault()).createSocket(raw, host, port, true);
                ssl.setSoTimeout(READ_TIMEOUT_MS);
                SSLParameters p = ssl.getSSLParameters();
                p.setEndpointIdentificationAlgorithm("HTTPS");
                ssl.setSSLParameters(p);
                ssl.startHandshake();
                s = ssl;
            }
            socket = s;
            in = s.getInputStream();
            out = s.getOutputStream();

            byte[] cid = clientId.getBytes(StandardCharsets.UTF_8);
            ByteArrayOutputStream body = new ByteArrayOutputStream();
            body.write(0x00); body.write(0x04);
            body.write('M'); body.write('Q'); body.write('T'); body.write('T');
            body.write(0x04);      // protocol level 4
            body.write(0x02);      // clean session
            body.write((KEEPALIVE_SECONDS >> 8) & 0xFF);
            body.write(KEEPALIVE_SECONDS & 0xFF);
            body.write((cid.length >> 8) & 0xFF);
            body.write(cid.length & 0xFF);
            body.write(cid, 0, cid.length);
            writePacket(0x10, body.toByteArray());

            byte[] ack = new byte[4];
            readFully(in, ack);
            if ((ack[0] & 0xFF) != 0x20 || ack[3] != 0) {
                throw new IOException("MQTT CONNACK 失败 (rc=" + (ack[3] & 0xFF) + ")");
            }
            connected = true;
            lastReceivedAt = System.currentTimeMillis();
            reader = new Thread(this::readLoop, "wa-mqtt-reader");
            reader.setDaemon(true);
            reader.start();
        } catch (IOException e) {
            try { raw.close(); } catch (Throwable ignored) {}
            socket = null;
            connected = false;
            throw e;
        } catch (RuntimeException e) {
            try { raw.close(); } catch (Throwable ignored) {}
            connected = false;
            throw new IOException("MQTT 连接异常: " + e.getMessage(), e);
        }
    }

    public boolean subscribe(String topic, int qos) {
        if (!connected) return false;
        try {
            int pid = allocPacketId();
            CountDownLatch latch = new CountDownLatch(1);
            subLatches.put(pid, latch);
            byte[] t = topic.getBytes(StandardCharsets.UTF_8);
            ByteArrayOutputStream body = new ByteArrayOutputStream();
            body.write((pid >> 8) & 0xFF); body.write(pid & 0xFF);
            body.write((t.length >> 8) & 0xFF); body.write(t.length & 0xFF);
            body.write(t, 0, t.length);
            body.write(qos & 0x03);
            writePacket(0x82, body.toByteArray());
            boolean ok = latch.await(6, TimeUnit.SECONDS);
            subLatches.remove(pid);
            return ok && connected;
        } catch (Exception e) {
            log("订阅失败: " + e.getMessage());
            return false;
        }
    }

    public boolean publish(String topic, byte[] payload, int qos, boolean retain) {
        if (!connected) return false;
        try {
            byte[] t = topic.getBytes(StandardCharsets.UTF_8);
            if (payload == null) payload = new byte[0];
            int pid = 0;
            if (qos > 0) pid = allocPacketId();
            ByteArrayOutputStream body = new ByteArrayOutputStream();
            body.write((t.length >> 8) & 0xFF); body.write(t.length & 0xFF);
            body.write(t, 0, t.length);
            if (qos > 0) {
                body.write((pid >> 8) & 0xFF); body.write(pid & 0xFF);
            }
            body.write(payload, 0, payload.length);
            int header = 0x30 | ((qos & 0x03) << 1) | (retain ? 0x01 : 0x00);
            writePacket(header, body.toByteArray());
            return true;
        } catch (Exception e) {
            log("发布失败: " + e.getMessage());
            close();
            return false;
        }
    }

    public void ping() {
        if (!connected) return;
        try {
            synchronized (writeLock) {
                OutputStream o = out;
                if (o != null) { o.write(new byte[]{(byte) 0xC0, 0x00}); o.flush(); }
            }
        } catch (Exception e) {
            log("心跳发送失败: " + e.getMessage());
            close();
        }
    }

    public void close() {
        connected = false;
        try {
            OutputStream o = out;
            if (o != null) { synchronized (writeLock) { o.write(new byte[]{(byte) 0xE0, 0x00}); o.flush(); } }
        } catch (Throwable ignored) {}
        try { Socket s = socket; if (s != null) s.close(); } catch (Throwable ignored) {}
        Socket s = socket;
        socket = null;
        in = null;
        out = null;
        if (s == null) return;
        for (Integer pid : subLatches.keySet()) {
            CountDownLatch l = subLatches.remove(pid);
            if (l != null) l.countDown();
        }
    }

    private int allocPacketId() {
        int pid = nextPacketId.getAndIncrement();
        if (pid > 65535) { nextPacketId.set(2); pid = 1; }
        if (pid <= 0) pid = 1;
        return pid;
    }

    private void writePacket(int firstByte, byte[] body) throws IOException {
        ByteArrayOutputStream pkt = new ByteArrayOutputStream(body.length + 5);
        pkt.write(firstByte);
        int len = body.length;
        do {
            int digit = len % 128;
            len /= 128;
            if (len > 0) digit |= 0x80;
            pkt.write(digit);
        } while (len > 0);
        pkt.write(body, 0, body.length);
        OutputStream o = out;
        if (o == null) throw new IOException("连接已关闭");
        synchronized (writeLock) {
            o.write(pkt.toByteArray());
            o.flush();
        }
    }

    private void readLoop() {
        try {
            while (connected) {
                InputStream input = in;
                if (input == null) break;
                int h;
                try {
                    h = input.read();
                } catch (SocketTimeoutException ste) {
                    continue;
                }
                if (h < 0) break;
                int remaining = readVarInt(input);
                if (remaining < 0) break;
                byte[] body = new byte[remaining];
                readFully(input, body);
                lastReceivedAt = System.currentTimeMillis();
                int type = (h >> 4) & 0x0F;
                if (type == 3) {
                    handlePublish(h, body);
                } else if (type == 9) {
                    if (body.length >= 2) {
                        int pid = ((body[0] & 0xFF) << 8) | (body[1] & 0xFF);
                        CountDownLatch l = subLatches.remove(pid);
                        if (l != null) l.countDown();
                    }
                }
                // PUBACK(4) / PINGRESP(13) 无需处理
            }
        } catch (Throwable t) {
            if (connected) log("读取循环结束: " + t.getMessage());
        } finally {
            connected = false;
            try { Socket s = socket; if (s != null) s.close(); } catch (Throwable ignored) {}
        }
    }

    private void handlePublish(int header, byte[] body) {
        try {
            int qos = (header >> 1) & 0x03;
            if (body.length < 2) return;
            int topicLen = ((body[0] & 0xFF) << 8) | (body[1] & 0xFF);
            int pos = 2;
            if (pos + topicLen > body.length) return;
            String topic = new String(body, pos, topicLen, StandardCharsets.UTF_8);
            pos += topicLen;
            if (qos > 0) {
                if (pos + 2 > body.length) return;
                int pid = ((body[pos] & 0xFF) << 8) | (body[pos + 1] & 0xFF);
                pos += 2;
                if (qos == 1) {
                    byte[] ack = new byte[]{0x40, 0x02, (byte) ((pid >> 8) & 0xFF), (byte) (pid & 0xFF)};
                    OutputStream o = out;
                    if (o != null) {
                        synchronized (writeLock) { o.write(ack); o.flush(); }
                    }
                }
            }
            byte[] payload = Arrays.copyOfRange(body, pos, body.length);
            Listener l = listener;
            if (l != null) l.onMessage(topic, payload);
        } catch (Throwable t) {
            log("处理下行消息失败: " + t.getMessage());
        }
    }

    private static int readVarInt(InputStream in) throws IOException {
        int val = 0, mult = 1;
        for (int i = 0; i < 4; i++) {
            int b = in.read();
            if (b < 0) return -1;
            val += (b & 0x7F) * mult;
            if ((b & 0x80) == 0) return val;
            mult *= 128;
        }
        return -1;
    }

    private static void readFully(InputStream in, byte[] buf) throws IOException {
        int off = 0;
        while (off < buf.length) {
            int n = in.read(buf, off, buf.length - off);
            if (n < 0) throw new IOException("连接已断开");
            off += n;
        }
    }
}