import com.wgrcn.weatheralert.remote.MqttLite;

public class TlsProbe {
    public static void main(String[] args) throws Exception {
        MqttLite c = new MqttLite("broker.emqx.io", 8883, true, "wa_probe_" + System.currentTimeMillis() % 100000);
        c.setListener(new MqttLite.Listener() {
            public void onMessage(String topic, byte[] payload) { System.out.println("msg " + topic); }
            public void onLog(String message) { System.out.println("log: " + message); }
        });
        try {
            c.connect(8000);
            System.out.println("TLS connected=" + c.isConnected());
            c.close();
        } catch (Throwable t) {
            System.out.println("TLS FAILED: " + t);
            t.printStackTrace(System.out);
        }
    }
}