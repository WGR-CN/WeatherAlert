import com.wgrcn.weatheralert.remote.RemoteClient;
import com.wgrcn.weatheralert.remote.RemoteCrypto;

import org.json.JSONArray;
import org.json.JSONObject;

import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;

/** 桌面 JVM 联调测试：直接复用 Android 端 RemoteCrypto/MqttLite/RemoteClient 与电脑端真实通信。 */
public class ProtocolTest {
    private static final Object LOCK = new Object();
    private static final List<JSONObject> replies = new ArrayList<>();
    private static final List<JSONObject> states = new ArrayList<>();
    private static final List<JSONObject> locLists = new ArrayList<>();
    private static final List<JSONObject> events = new ArrayList<>();
    private static volatile boolean connected = false;
    private static volatile String connDetail = "";

    public static void main(String[] args) throws Exception {
        String pairKey = args[0];
        int pass = 0, fail = 0;

        // ---------- 1. Crypto 单元测试 ----------
        String norm = RemoteCrypto.normalizePairKey(pairKey);
        RemoteCrypto.Derived d = RemoteCrypto.derive(norm);
        System.out.println("channel=" + d.channelId + " topics=" + d.stateTopic + " " + d.cmdTopic + " " + d.evtTopic);
        if (args.length > 1) {
            if (d.channelId.equals(args[1])) { pass++; System.out.println("[PASS] channel 与电脑端日志一致"); }
            else { fail++; System.out.println("[FAIL] channel 不一致, expected=" + args[1]); }
        }
        String ct = RemoteCrypto.encrypt(d.encKey, RemoteCrypto.AAD_CMD, "{\"type\":\"hello\",\"中文\":\"测试\"}");
        String pt = RemoteCrypto.decrypt(d.encKey, RemoteCrypto.AAD_CMD, ct.getBytes(StandardCharsets.US_ASCII));
        if ("{\"type\":\"hello\",\"中文\":\"测试\"}".equals(pt)) { pass++; System.out.println("[PASS] AES-GCM 加解密往返（含中文/JSON）"); }
        else { fail++; System.out.println("[FAIL] 加解密往返失败: " + pt); }
        if (RemoteCrypto.decrypt(d.encKey, RemoteCrypto.AAD_STATE, ct.getBytes(StandardCharsets.US_ASCII)) == null) { pass++; System.out.println("[PASS] 错误 AAD 被拒绝"); }
        else { fail++; System.out.println("[FAIL] 错误 AAD 未被拒绝"); }
        RemoteCrypto.Derived other = RemoteCrypto.derive("AAAAAAAAAAAAAAAAAAAA");
        if (RemoteCrypto.decrypt(other.encKey, RemoteCrypto.AAD_CMD, ct.getBytes(StandardCharsets.US_ASCII)) == null) { pass++; System.out.println("[PASS] 错误配对码密钥被拒绝"); }
        else { fail++; System.out.println("[FAIL] 错误密钥未被拒绝"); }
        byte[] raw = RemoteCrypto.base64Decode(ct);
        raw[raw.length - 1] ^= 1;
        if (RemoteCrypto.decrypt(d.encKey, RemoteCrypto.AAD_CMD, RemoteCrypto.base64Encode(raw).getBytes(StandardCharsets.US_ASCII)) == null) { pass++; System.out.println("[PASS] 篡改密文被拒绝"); }
        else { fail++; System.out.println("[FAIL] 篡改密文未被拒绝"); }
        if ("ABCDE-FGHJK-LMNPQ-RSTUV".equals(RemoteCrypto.formatPairKey("abcde fghjk-lmnpq rstuv 999"))) { pass++; System.out.println("[PASS] 配对码格式化（20 位分组）"); }
        else { fail++; System.out.println("[FAIL] 配对码格式化: " + RemoteCrypto.formatPairKey("abcde fghjk-lmnpq rstuv 999")); }
        String gen = RemoteCrypto.generatePairKey();
        if (gen.length() == 20 && RemoteCrypto.normalizePairKey(gen).equals(gen)) { pass++; System.out.println("[PASS] 生成 20 位配对码"); }
        else { fail++; System.out.println("[FAIL] 生成配对码异常: " + gen); }

        // ---------- 2. 连接电脑真实远程服务 ----------
        final CountDownLatch stateLatch = new CountDownLatch(1);
        final CountDownLatch connectLatch = new CountDownLatch(1);
        RemoteClient client = new RemoteClient(norm, "broker.emqx.io", 8883, new RemoteClient.Callback() {
            @Override public void onConnectionChanged(boolean c, String detail) {
                connected = c; connDetail = detail;
                if (c) connectLatch.countDown();
            }
            @Override public void onState(JSONObject state, long receivedAtMs) {
                synchronized (LOCK) { states.add(state); LOCK.notifyAll(); }
                stateLatch.countDown();
            }
            @Override public void onMessage(JSONObject message) {
                synchronized (LOCK) {
                    String t = message.optString("type");
                    if ("reply".equals(t)) replies.add(message);
                    else if ("event".equals(t)) events.add(message);
                    else if ("location_list".equals(t)) locLists.add(message);
                    LOCK.notifyAll();
                }
            }
        });
        client.start();
        if (!connectLatch.await(20, TimeUnit.SECONDS) || !connected) {
            System.out.println("[FAIL] 无法连接 broker.emqx.io（TLS/1883 均失败） detail=" + connDetail);
            client.stop(); System.exit(2);
        }
        System.out.println("[PASS] 中继已连接: " + connDetail);
        pass++;

        if (stateLatch.await(15, TimeUnit.SECONDS)) {
            JSONObject st;
            synchronized (LOCK) { st = states.get(states.size() - 1); }
            JSONObject settings = st.optJSONObject("settings");
            System.out.println("state: pcVersion=" + st.optString("pcVersion") + " location=" + st.optString("locationLabel")
                    + " province=" + st.optString("locationProvince") + " city=" + st.optString("locationCity") + " district=" + st.optString("locationDistrict"));
            System.out.println("settings=" + settings);
            System.out.println("fullscreen=" + st.optJSONObject("fullscreen"));
            boolean okState = "1.2.0".equals(st.optString("pcVersion")) && !st.optString("locationProvince").isEmpty()
                    && !st.optString("locationCity").isEmpty() && !st.optString("locationDistrict").isEmpty()
                    && settings != null;
            if (okState) { pass++; System.out.println("[PASS] 收到并解密电脑状态（含省市区字段）"); }
            else { fail++; System.out.println("[FAIL] 状态字段不完整"); }
        } else { fail++; System.out.println("[FAIL] 15 秒内未收到电脑状态"); }

        // hello -> reply
        JSONObject hello = new JSONObject(); hello.put("type", "hello");
        String rid = client.sendCommand(hello);
        JSONObject r = waitReply(rid, 8);
        if (r != null && r.optBoolean("ok") && r.optString("message").contains("电脑在线")) { pass++; System.out.println("[PASS] hello 回复: " + r.optString("message")); }
        else { fail++; System.out.println("[FAIL] hello 回复: " + r); }

        // locations all
        JSONObject locCmd = new JSONObject(); locCmd.put("type", "locations"); locCmd.put("scope", "all");
        String locReq = client.sendCommand(locCmd);
        JSONObject loc = waitLoc(locReq, 15);
        if (loc != null) {
            JSONArray ps = loc.optJSONArray("provinces");
            int pc = 0, cc = 0, dc = 0; boolean found = false;
            if (ps != null) {
                pc = ps.length();
                for (int i = 0; i < ps.length(); i++) {
                    JSONObject po = ps.optJSONObject(i);
                    JSONArray cs = po.optJSONArray("cities");
                    if (cs == null) continue;
                    cc += cs.length();
                    for (int j = 0; j < cs.length(); j++) {
                        JSONArray ds = cs.optJSONObject(j).optJSONArray("districts");
                        if (ds == null) continue;
                        dc += ds.length();
                        if ("湖北省".equals(po.optString("name")) && "黄石市".equals(cs.optJSONObject(j).optString("name"))) {
                            for (int k = 0; k < ds.length(); k++) if ("下陆区".equals(ds.optJSONObject(k).optString("name"))) found = true;
                        }
                    }
                }
            }
            System.out.println("location_list: provinces=" + pc + " cities=" + cc + " districts=" + dc + " selectedId=" + loc.optString("selectedId") + " bytes~" + loc.toString().length());
            if (pc > 20 && dc > 2000 && found) { pass++; System.out.println("[PASS] 收到完整省市区树并包含 湖北省/黄石市/下陆区"); }
            else { fail++; System.out.println("[FAIL] 省市区树不完整或缺少目标区县"); }
        } else { fail++; System.out.println("[FAIL] 未收到 location_list"); }

        // unlock（当前无全屏，应安全拒绝，不触发任何 UI）
        JSONObject unlock = new JSONObject(); unlock.put("type", "unlock"); unlock.put("code", "123456");
        String uReq = client.sendCommand(unlock);
        JSONObject ur = waitReply(uReq, 8);
        if (ur != null && !ur.optBoolean("ok") && ur.optString("message").contains("没有正在进行的全屏")) { pass++; System.out.println("[PASS] 无全屏时 unlock 被安全拒绝: " + ur.optString("message")); }
        else { fail++; System.out.println("[FAIL] unlock 回复异常: " + ur); }

        // 非法 set（不会写配置）
        JSONObject setCmd = new JSONObject(); setCmd.put("type", "set");
        JSONObject patch = new JSONObject(); patch.put("bannerSeconds", 1); setCmd.put("patch", patch);
        String sReq = client.sendCommand(setCmd);
        JSONObject sr = waitReply(sReq, 8);
        if (sr != null && !sr.optBoolean("ok") && sr.optString("message").contains("3–600")) { pass++; System.out.println("[PASS] 非法设置被拒绝且不写入: " + sr.optString("message")); }
        else { fail++; System.out.println("[FAIL] 非法设置回复异常: " + sr); }

        // 未知指令
        JSONObject unk = new JSONObject(); unk.put("type", "no_such_cmd");
        String kReq = client.sendCommand(unk);
        JSONObject kr = waitReply(kReq, 8);
        if (kr != null && !kr.optBoolean("ok") && kr.optString("message").contains("不支持")) { pass++; System.out.println("[PASS] 未知指令回复: " + kr.optString("message")); }
        else { fail++; System.out.println("[FAIL] 未知指令回复异常: " + kr); }

        System.out.println("RESULT pass=" + pass + " fail=" + fail);
        client.stop();
        System.exit(fail == 0 ? 0 : 1);
    }

    private static JSONObject waitReply(String reqId, int seconds) throws Exception {
        if (reqId == null) return null;
        long end = System.currentTimeMillis() + seconds * 1000L;
        synchronized (LOCK) {
            while (System.currentTimeMillis() < end) {
                for (JSONObject r : replies) if (reqId.equals(r.optString("reqId"))) return r;
                LOCK.wait(200);
            }
        }
        return null;
    }

    private static JSONObject waitLoc(String reqId, int seconds) throws Exception {
        if (reqId == null) return null;
        long end = System.currentTimeMillis() + seconds * 1000L;
        synchronized (LOCK) {
            while (System.currentTimeMillis() < end) {
                for (JSONObject l : locLists) if (reqId.equals(l.optString("reqId"))) return l;
                LOCK.wait(200);
            }
        }
        return null;
    }
}