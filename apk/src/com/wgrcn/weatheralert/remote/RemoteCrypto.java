package com.wgrcn.weatheralert.remote;

import java.io.ByteArrayOutputStream;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.util.Locale;

import javax.crypto.Cipher;
import javax.crypto.Mac;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.SecretKeySpec;

/**
 * 与电脑端 WeatherAlert.RemoteCrypto 完全一致的加密实现：
 * 20 位配对码 -> 主题频道哈希 + AES-256-GCM 密钥；载荷 = Base64([1][12B nonce][密文][16B tag])。
 */
public final class RemoteCrypto {
    public static final int PAIR_KEY_LENGTH = 20;
    public static final String AAD_CMD = "wa-cmd-v2";
    public static final String AAD_STATE = "wa-state-v2";
    public static final String AAD_EVT = "wa-evt-v2";
    private static final String ALPHABET = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private static final SecureRandom RANDOM = new SecureRandom();
    private static final char[] B64 = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/".toCharArray();

    private RemoteCrypto() {}

    public static final class Derived {
        public final byte[] encKey;
        public final String channelId;
        public final String stateTopic;
        public final String cmdTopic;
        public final String evtTopic;

        Derived(byte[] encKey, String channelId) {
            this.encKey = encKey;
            this.channelId = channelId;
            this.stateTopic = "wa/v2/" + channelId + "/state";
            this.cmdTopic = "wa/v2/" + channelId + "/cmd";
            this.evtTopic = "wa/v2/" + channelId + "/evt";
        }
    }

    /** 与电脑端 NormalizePairKey 一致：去空白转大写，仅保留 ASCII 字母数字，最多取 20 位。 */
    public static String normalizePairKey(String raw) {
        if (raw == null || raw.isEmpty()) return "";
        String up = raw.trim().toUpperCase(Locale.ROOT);
        StringBuilder sb = new StringBuilder(PAIR_KEY_LENGTH);
        for (int i = 0; i < up.length(); i++) {
            char c = up.charAt(i);
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) sb.append(c);
            if (sb.length() == PAIR_KEY_LENGTH) break;
        }
        return sb.toString();
    }

    public static String formatPairKey(String raw) {
        String norm = normalizePairKey(raw);
        if (norm.length() != PAIR_KEY_LENGTH) return norm;
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < norm.length(); i++) {
            if (i > 0 && i % 5 == 0) sb.append('-');
            sb.append(norm.charAt(i));
        }
        return sb.toString();
    }

    public static String generatePairKey() {
        StringBuilder sb = new StringBuilder(PAIR_KEY_LENGTH);
        for (int i = 0; i < PAIR_KEY_LENGTH; i++) sb.append(ALPHABET.charAt(RANDOM.nextInt(ALPHABET.length())));
        return sb.toString();
    }

    public static Derived derive(String pairKey) {
        try {
            String norm = normalizePairKey(pairKey);
            byte[] secret = sha256(("WeatherAlert-Remote-Key-v1|" + norm).getBytes(StandardCharsets.UTF_8));
            Mac mac = Mac.getInstance("HmacSHA256");
            mac.init(new SecretKeySpec(secret, "HmacSHA256"));
            byte[] encKey = mac.doFinal("enc".getBytes(StandardCharsets.UTF_8));
            byte[] chanHash = sha256(("WeatherAlert-Remote-Channel-v1|" + norm).getBytes(StandardCharsets.UTF_8));
            String channel = hexLower(chanHash).substring(0, 20);
            return new Derived(encKey, channel);
        } catch (Exception e) {
            throw new IllegalStateException("派生密钥失败", e);
        }
    }

    public static String encrypt(byte[] key, String aad, String plaintext) {
        try {
            byte[] nonce = new byte[12];
            RANDOM.nextBytes(nonce);
            Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
            cipher.init(Cipher.ENCRYPT_MODE, new SecretKeySpec(key, "AES"), new GCMParameterSpec(128, nonce));
            cipher.updateAAD(aad.getBytes(StandardCharsets.UTF_8));
            byte[] ctAndTag = cipher.doFinal(plaintext.getBytes(StandardCharsets.UTF_8));
            ByteArrayOutputStream out = new ByteArrayOutputStream(1 + 12 + ctAndTag.length);
            out.write(1);
            out.write(nonce, 0, 12);
            out.write(ctAndTag, 0, ctAndTag.length);
            return base64Encode(out.toByteArray());
        } catch (Exception e) {
            throw new IllegalStateException("加密失败", e);
        }
    }

    /** 解密失败（密钥不符、AAD 不符、数据被篡改）时返回 null，不抛异常。 */
    public static String decrypt(byte[] key, String aad, byte[] payload) {
        try {
            if (payload == null) return null;
            String text = new String(payload, StandardCharsets.US_ASCII).trim();
            byte[] buf = base64Decode(text);
            if (buf == null || buf.length < 1 + 12 + 16 || buf[0] != 1) return null;
            int ctLen = buf.length - 1 - 12 - 16;
            byte[] nonce = new byte[12];
            byte[] ctAndTag = new byte[ctLen + 16];
            System.arraycopy(buf, 1, nonce, 0, 12);
            System.arraycopy(buf, 13, ctAndTag, 0, ctAndTag.length);
            Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
            cipher.init(Cipher.DECRYPT_MODE, new SecretKeySpec(key, "AES"), new GCMParameterSpec(128, nonce));
            cipher.updateAAD(aad.getBytes(StandardCharsets.UTF_8));
            byte[] pt = cipher.doFinal(ctAndTag);
            return new String(pt, StandardCharsets.UTF_8);
        } catch (Throwable t) {
            return null;
        }
    }

    public static boolean fixedTimeEquals(String a, String b) {
        if (a == null || b == null) return false;
        return MessageDigest.isEqual(a.getBytes(StandardCharsets.UTF_8), b.getBytes(StandardCharsets.UTF_8));
    }

    private static byte[] sha256(byte[] data) throws Exception {
        return MessageDigest.getInstance("SHA-256").digest(data);
    }

    private static String hexLower(byte[] bytes) {
        StringBuilder sb = new StringBuilder(bytes.length * 2);
        for (byte b : bytes) sb.append(Character.forDigit((b >> 4) & 0xF, 16)).append(Character.forDigit(b & 0xF, 16));
        return sb.toString();
    }

    public static String base64Encode(byte[] data) {
        StringBuilder sb = new StringBuilder(((data.length + 2) / 3) * 4);
        int i = 0;
        while (i + 3 <= data.length) {
            int n = ((data[i] & 0xFF) << 16) | ((data[i + 1] & 0xFF) << 8) | (data[i + 2] & 0xFF);
            sb.append(B64[(n >> 18) & 63]).append(B64[(n >> 12) & 63]).append(B64[(n >> 6) & 63]).append(B64[n & 63]);
            i += 3;
        }
        int rem = data.length - i;
        if (rem == 1) {
            int n = (data[i] & 0xFF) << 16;
            sb.append(B64[(n >> 18) & 63]).append(B64[(n >> 12) & 63]).append("==");
        } else if (rem == 2) {
            int n = ((data[i] & 0xFF) << 16) | ((data[i + 1] & 0xFF) << 8);
            sb.append(B64[(n >> 18) & 63]).append(B64[(n >> 12) & 63]).append(B64[(n >> 6) & 63]).append('=');
        }
        return sb.toString();
    }

    public static byte[] base64Decode(String s) {
        if (s == null) return null;
        int len = s.length();
        if (len == 0 || len % 4 != 0) return null;
        ByteArrayOutputStream out = new ByteArrayOutputStream(len * 3 / 4);
        for (int i = 0; i < len; i += 4) {
            int c0 = b64Val(s.charAt(i)), c1 = b64Val(s.charAt(i + 1));
            char ch2 = s.charAt(i + 2), ch3 = s.charAt(i + 3);
            int c2 = ch2 == '=' ? 0 : b64Val(ch2);
            int c3 = ch3 == '=' ? 0 : b64Val(ch3);
            if (c0 < 0 || c1 < 0 || c2 < 0 || c3 < 0) return null;
            int n = (c0 << 18) | (c1 << 12) | (c2 << 6) | c3;
            out.write((n >> 16) & 0xFF);
            if (ch2 != '=') out.write((n >> 8) & 0xFF);
            if (ch3 != '=') out.write(n & 0xFF);
        }
        return out.toByteArray();
    }

    private static int b64Val(char c) {
        if (c >= 'A' && c <= 'Z') return c - 'A';
        if (c >= 'a' && c <= 'z') return c - 'a' + 26;
        if (c >= '0' && c <= '9') return c - '0' + 52;
        if (c == '+') return 62;
        if (c == '/') return 63;
        return -1;
    }
}