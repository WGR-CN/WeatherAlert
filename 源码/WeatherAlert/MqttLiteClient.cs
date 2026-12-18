using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace WeatherAlert;

/// <summary>
/// 极简 MQTT 3.1.1 客户端（仅实现本项目需要的 CONNECT / SUBSCRIBE / PUBLISH QoS0-1 / PING / DISCONNECT），
/// 不依赖第三方 NuGet 包，Android 端有同协议的 Java 实现（MqttLite.java）。
/// </summary>
internal sealed class MqttLiteClient : IDisposable
{
    private readonly string _host;
    private readonly int _port;
    private readonly bool _useTls;
    private readonly string _clientId;
    private readonly object _writeLock = new();
    private readonly ManualResetEventSlim _subAck = new(false);
    private readonly TaskCompletionSource<bool> _closedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TcpClient? _tcp;
    private Stream? _stream;
    private Thread? _reader;
    private volatile bool _connected;
    private volatile bool _closedByUser;
    private int _nextPid = 1;

    public Action<string, byte[]>? OnMessage { get; set; }
    public Action<string>? OnLog { get; set; }
    public bool Connected => _connected;
    public Task Completion => _closedTcs.Task;
    public bool UseTls => _useTls;

    public MqttLiteClient(string host, int port, bool useTls, string clientId)
    {
        _host = host;
        _port = port;
        _useTls = useTls;
        _clientId = clientId;
    }

    public void Connect(TimeSpan timeout)
    {
        var tcp = new TcpClient();
        try
        {
            var connectTask = tcp.ConnectAsync(_host, _port);
            if (!connectTask.Wait(timeout)) throw new TimeoutException($"连接 {_host}:{_port} 超时");
            tcp.NoDelay = true;
            tcp.ReceiveTimeout = 45000;
            tcp.SendTimeout = 8000;
            Stream stream = tcp.GetStream();
            if (_useTls)
            {
                var ssl = new SslStream(stream, false);
                var opts = new SslClientAuthenticationOptions
                {
                    TargetHost = _host,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                };
                using (var cts = new CancellationTokenSource(timeout))
                    ssl.AuthenticateAsClientAsync(opts, cts.Token).GetAwaiter().GetResult();
                ssl.ReadTimeout = 45000;
                ssl.WriteTimeout = 8000;
                stream = ssl;
            }
            _tcp = tcp;
            _stream = stream;

            // CONNECT（Clean Session，keepalive 45s）
            byte[] clientIdBytes = Encoding.UTF8.GetBytes(_clientId);
            using (var varHeader = new MemoryStream())
            {
                WriteUtf8(varHeader, "MQTT");
                varHeader.WriteByte(4);      // MQTT 3.1.1
                varHeader.WriteByte(0x02);   // Clean Session
                varHeader.WriteByte(0);
                varHeader.WriteByte(45);     // Keep Alive = 45s
                WriteUtf8(varHeader, _clientId);
                WritePacket(0x10, varHeader.ToArray());
            }

            var (hdr, payload) = ReadPacket(stream);
            if ((hdr >> 4) != 2 || payload.Length < 2 || payload[1] != 0)
                throw new IOException($"MQTT CONNACK 被拒绝（code={(payload.Length >= 2 ? payload[1] : -1)}）");

            _connected = true;
            _reader = new Thread(ReaderLoop) { IsBackground = true, Name = "MqttLiteReader" };
            _reader.Start();
        }
        catch
        {
            try { tcp.Dispose(); } catch { /* ignore */ }
            _tcp = null;
            _stream = null;
            _connected = false;
            throw;
        }
    }

    public bool Subscribe(string topic, int qos = 1)
    {
        _subAck.Reset();
        using var body = new MemoryStream();
        byte[] tb = Encoding.UTF8.GetBytes(topic);
        body.WriteByte(0); body.WriteByte(0); // 占位：固定头里放剩余长度，body 从 packet id 开始
        // 重新构造：packet id + topic + qos
        using var real = new MemoryStream();
        int pid = NextPid();
        real.WriteByte((byte)(pid >> 8)); real.WriteByte((byte)(pid & 0xFF));
        WriteUtf8(real, topic);
        real.WriteByte((byte)qos);
        WritePacket(0x82, real.ToArray());
        return _subAck.Wait(6000);
    }

    public void Publish(string topic, byte[] payload, int qos = 1, bool retain = false)
    {
        lock (_writeLock)
        {
            if (!_connected || _stream == null) throw new IOException("MQTT 未连接");
            byte[] topicBytes = Encoding.UTF8.GetBytes(topic);
            using var body = new MemoryStream();
            body.WriteByte((byte)(topicBytes.Length >> 8));
            body.WriteByte((byte)(topicBytes.Length & 0xFF));
            body.Write(topicBytes, 0, topicBytes.Length);
            if (qos > 0)
            {
                int pid = NextPid();
                body.WriteByte((byte)(pid >> 8));
                body.WriteByte((byte)(pid & 0xFF));
            }
            body.Write(payload, 0, payload.Length);
            byte first = (byte)(0x30 | ((qos & 3) << 1) | (retain ? 1 : 0));
            WritePacketLocked(first, body.ToArray());
        }
    }

    public void Ping()
    {
        lock (_writeLock)
        {
            if (!_connected || _stream == null) return;
            try
            {
                _stream.Write(new byte[] { 0xC0, 0x00 }, 0, 2);
                _stream.Flush();
            }
            catch
            {
                MarkFailed();
            }
        }
    }

    public void Close()
    {
        _closedByUser = true;
        try
        {
            lock (_writeLock)
            {
                if (_stream != null && _connected)
                {
                    try { _stream.Write(new byte[] { 0xE0, 0x00 }, 0, 2); _stream.Flush(); } catch { /* ignore */ }
                }
            }
        }
        catch { /* ignore */ }
        MarkFailed();
    }

    private void MarkFailed()
    {
        _connected = false;
        try { _stream?.Dispose(); } catch { /* ignore */ }
        try { _tcp?.Dispose(); } catch { /* ignore */ }
        _closedTcs.TrySetResult(false);
    }

    private void ReaderLoop()
    {
        try
        {
            var stream = _stream ?? throw new IOException("MQTT 流不存在");
            while (!_closedByUser)
            {
                var (hdr, payload) = ReadPacket(stream);
                int type = hdr >> 4;
                if (type == 3) // PUBLISH
                {
                    int qos = (hdr >> 1) & 3;
                    if (payload.Length < 2) continue;
                    int topicLen = (payload[0] << 8) | payload[1];
                    if (payload.Length < 2 + topicLen) continue;
                    string topic = Encoding.UTF8.GetString(payload, 2, topicLen);
                    int pos = 2 + topicLen;
                    int pid = 0;
                    if (qos > 0)
                    {
                        if (payload.Length < pos + 2) continue;
                        pid = (payload[pos] << 8) | payload[pos + 1];
                        pos += 2;
                    }
                    byte[] data = new byte[payload.Length - pos];
                    Buffer.BlockCopy(payload, pos, data, 0, data.Length);
                    if (qos == 1 && pid > 0)
                    {
                        try { SendPubAck(pid); } catch { /* ignore */ }
                    }
                    try { OnMessage?.Invoke(topic, data); }
                    catch (Exception ex) { OnLog?.Invoke("处理 MQTT 消息异常：" + ex.Message); }
                }
                else if (type == 9) // SUBACK
                {
                    _subAck.Set();
                }
                // PINGRESP / PUBACK / 其他忽略
            }
        }
        catch (Exception ex)
        {
            if (!_closedByUser) OnLog?.Invoke("MQTT 连接断开：" + ex.Message);
        }
        finally
        {
            MarkFailed();
        }
    }

    private void SendPubAck(int pid)
    {
        lock (_writeLock)
        {
            if (!_connected || _stream == null) return;
            byte[] pkt = { 0x40, 0x02, (byte)(pid >> 8), (byte)(pid & 0xFF) };
            _stream.Write(pkt, 0, pkt.Length);
            _stream.Flush();
        }
    }

    private void WritePacket(byte first, byte[] body)
    {
        lock (_writeLock)
        {
            WritePacketLocked(first, body);
        }
    }

    private void WritePacketLocked(byte first, byte[] body)
    {
        if (_stream == null) throw new IOException("MQTT 流不存在");
        byte[] lenBytes = EncodeRemainingLength(body.Length);
        byte[] head = new byte[1 + lenBytes.Length];
        head[0] = first;
        Buffer.BlockCopy(lenBytes, 0, head, 1, lenBytes.Length);
        _stream.Write(head, 0, head.Length);
        if (body.Length > 0) _stream.Write(body, 0, body.Length);
        _stream.Flush();
    }

    private static void WriteUtf8(Stream s, string text)
    {
        byte[] b = Encoding.UTF8.GetBytes(text);
        s.WriteByte((byte)(b.Length >> 8));
        s.WriteByte((byte)(b.Length & 0xFF));
        s.Write(b, 0, b.Length);
    }

    private int NextPid()
    {
        int pid = Interlocked.Increment(ref _nextPid);
        if (pid > 65535) { Interlocked.Exchange(ref _nextPid, 1); pid = 1; }
        if (pid <= 0) pid = 1;
        return pid;
    }

    private static byte[] EncodeRemainingLength(int len)
    {
        var list = new List<byte>(4);
        do
        {
            byte digit = (byte)(len % 128);
            len /= 128;
            if (len > 0) digit |= 0x80;
            list.Add(digit);
        } while (len > 0);
        return list.ToArray();
    }

    private static (int header, byte[] payload) ReadPacket(Stream s)
    {
        int first = s.ReadByte();
        if (first < 0) throw new IOException("连接已被对端关闭");
        int mult = 1, rem = 0;
        for (int i = 0; i < 4; i++)
        {
            int d = s.ReadByte();
            if (d < 0) throw new IOException("读取剩余长度失败");
            rem += (d & 127) * mult;
            if ((d & 128) == 0) break;
            mult *= 128;
            if (i == 3) throw new IOException("非法 MQTT 剩余长度");
        }
        if (rem > 8 * 1024 * 1024) throw new IOException("MQTT 报文过大");
        byte[] payload = new byte[rem];
        int off = 0;
        while (off < rem)
        {
            int n = s.Read(payload, off, rem - off);
            if (n <= 0) throw new IOException("读取 MQTT 报文失败");
            off += n;
        }
        return (first, payload);
    }

    public void Dispose()
    {
        Close();
        try { _subAck.Dispose(); } catch { /* ignore */ }
    }
}