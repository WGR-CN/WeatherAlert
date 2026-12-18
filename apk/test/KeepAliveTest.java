import com.wgrcn.weatheralert.remote.RemoteClient;

import org.json.JSONObject;

import java.util.concurrent.atomic.AtomicInteger;

/**
 * 长连接稳定性测试：连接电脑端真实中继并保持 N 秒（默认建议 ≥ 90 秒，覆盖 67.5 秒 KeepAlive 超时点）。
 * 通过条件：全程仅 1 次连接成功、0 次断线回调、持续收到电脑状态。
 * 旧版（无 PINGREQ）会在约 67.5 秒被 Broker 踢下线并重连，此测试会失败。
 */
public class KeepAliveTest {
    public static void main(String[] args) throws Exception {
        final String pairKey = args[0];
        final long seconds = args.length > 1 ? Long.parseLong(args[1]) : 100L;
        final long t0 = System.currentTimeMillis();
        final AtomicInteger connects = new AtomicInteger();
        final AtomicInteger disconnects = new AtomicInteger();
        final AtomicInteger states = new AtomicInteger();
        final AtomicInteger events = new AtomicInteger();
        final AtomicInteger replies = new AtomicInteger();

        RemoteClient client = new RemoteClient(pairKey, "broker.emqx.io", 8883, new RemoteClient.Callback() {
            private long sec() { return (System.currentTimeMillis() - t0) / 1000L; }
            @Override public void onConnectionChanged(boolean connected, String detail) {
                System.out.println("[" + sec() + "s] connection=" + connected + " detail=" + detail);
                if (connected) connects.incrementAndGet(); else disconnects.incrementAndGet();
            }
            @Override public void onState(JSONObject state, long receivedAtMs) {
                int n = states.incrementAndGet();
                if (n == 1 || n % 10 == 0) System.out.println("[" + sec() + "s] state #" + n + " pcVersion=" + state.optString("pcVersion"));
            }
            @Override public void onMessage(JSONObject message) {
                String type = message.optString("type");
                if ("event".equals(type)) events.incrementAndGet();
                else if ("reply".equals(type)) replies.incrementAndGet();
            }
        });
        client.start();
        long end = System.currentTimeMillis() + seconds * 1000L;
        while (System.currentTimeMillis() < end) {
            Thread.sleep(1000);
        }
        boolean wasConnected = client.isConnected();
        client.stop();
        Thread.sleep(1000);
        System.out.println("RESULT elapsed=" + ((System.currentTimeMillis() - t0) / 1000) + "s connects=" + connects.get()
                + " disconnects=" + disconnects.get() + " states=" + states.get()
                + " events=" + events.get() + " replies=" + replies.get() + " connectedAtEnd=" + wasConnected);
        boolean pass = connects.get() == 1 && disconnects.get() == 0 && wasConnected && states.get() >= (seconds / 3 - 2);
        System.out.println(pass ? "PASS 长连接保持稳定，无断线重连" : "FAIL 连接发生断线/重连或未持续收到状态");
        System.exit(pass ? 0 : 1);
    }
}