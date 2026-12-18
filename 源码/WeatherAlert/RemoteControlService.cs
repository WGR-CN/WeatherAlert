using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WeatherAlert;

/// <summary>
/// 手机远程控制后台服务：通过公共 MQTT Broker（默认 broker.emqx.io，优先 TLS 8883，失败回退 1883）
/// 与 Android APK 交换端到端 AES-256-GCM 加密的状态、指令与通知事件。
/// </summary>
internal sealed class RemoteControlService : IDisposable
{
    private sealed record Cfg(bool Enabled, string Key, string Host, int Port);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly Action<string> _onCommand;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _cfgLock = new();
    private Cfg _cfg = new(false, "", "broker.emqx.io", 8883);

    private readonly object _clientLock = new();
    private MqttLiteClient? _client;
    private volatile RemoteKeys? _activeKeys;

    private readonly object _stateLock = new();
    private string _stateJson = "";
    private bool _stateDirty = true;
    private DateTimeOffset _lastStatePublish = DateTimeOffset.MinValue;
    private DateTimeOffset _lastPing = DateTimeOffset.MinValue;

    private readonly BlockingCollection<string> _evtQueue = new(new ConcurrentQueue<string>(), 200);
    private readonly Dictionary<string, DateTimeOffset> _seenIds = new(StringComparer.Ordinal);
    private readonly object _seenLock = new();

    private volatile string _status = "未启用";
    private volatile bool _connected;
    private volatile bool _tlsActive;
    private bool _started;
    private bool _disposed;

    public RemoteControlService(Action<string> onCommand)
    {
        _onCommand = onCommand;
    }

    public string StatusText => _status;
    public bool IsConnected => _connected;

    public void OnConfigApplied(AppConfig cfg)
    {
        var next = new Cfg(cfg.RemoteEnabled, RemoteCrypto.NormalizePairKey(cfg.RemotePairKey), cfg.RemoteRelayHost, cfg.RemoteRelayPort);
        MqttLiteClient? old = null;
        bool changed;
        lock (_cfgLock)
        {
            changed = !_cfg.Equals(next);
            _cfg = next;
        }
        if (!next.Enabled)
        {
            lock (_clientLock) old = _client;
            if (old != null) { try { old.Close(); } catch { /* ignore */ } }
            SetStatus("已禁用");
            return;
        }
        if (changed && _started)
        {
            lock (_clientLock) old = _client;
            if (old != null) { try { old.Close(); } catch { /* ignore */ } }
        }
    }

    public void Start()
    {
        if (_started || _disposed) return;
        _started = true;
        _ = Task.Run(RunLoop);
        _ = Task.Run(PublishLoop);
        _ = Task.Run(EventLoop);
    }

    public void SetState(string json)
    {
        if (string.IsNullOrEmpty(json)) return;
        lock (_stateLock)
        {
            if (!string.Equals(_stateJson, json, StringComparison.Ordinal))
            {
                _stateJson = json;
                _stateDirty = true;
            }
        }
    }

    /// <summary>把已序列化的 JSON 事件入队，由后台线程加密发布到 evt 主题。</summary>
    public void SendEvent(string eventJson)
    {
        if (_disposed || string.IsNullOrEmpty(eventJson)) return;
        try { _evtQueue.TryAdd(eventJson); } catch { /* ignore */ }
    }

    public void SendReply(string reqId, bool ok, string message)
    {
        string json = JsonSerializer.Serialize(new
        {
            type = "reply",
            id = Guid.NewGuid().ToString("N"),
            ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            reqId = reqId ?? "",
            ok,
            message = message ?? "",
        }, JsonOpts);
        SendEvent(json);
    }

    private Cfg GetCfg()
    {
        lock (_cfgLock) return _cfg;
    }

    private void SetStatus(string s)
    {
        if (_status == s) return;
        _status = s;
    }

    private async Task RunLoop()
    {
        int backoff = 3;
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var cfg = GetCfg();
                if (!cfg.Enabled || cfg.Key.Length != RemoteCrypto.PairKeyLength)
                {
                    SetStatus("已禁用");
                    _connected = false;
                    await Task.Delay(1000, _cts.Token).ConfigureAwait(false);
                    continue;
                }

                var keys = RemoteCrypto.Derive(cfg.Key);
                MqttLiteClient? client = null;
                try
                {
                    SetStatus("连接中…");
                    string cid = "wa_pc_" + keys.ChannelId[..10];
                    bool tlsOk = false;
                    if (cfg.Port == 8883)
                    {
                        try
                        {
                            var tlsClient = new MqttLiteClient(cfg.Host, 8883, true, cid);
                            tlsClient.Connect(TimeSpan.FromSeconds(8));
                            client = tlsClient;
                            tlsOk = true;
                        }
                        catch (Exception ex)
                        {
                            Log.Warn("远程控制 TLS 连接失败，回退 1883 明文端口（应用层仍为 AES-GCM 加密）：" + ex.Message);
                        }
                    }
                    if (client == null)
                    {
                        var plainPort = cfg.Port == 8883 ? 1883 : cfg.Port;
                        var plainClient = new MqttLiteClient(cfg.Host, plainPort, false, cid + "p");
                        plainClient.Connect(TimeSpan.FromSeconds(8));
                        client = plainClient;
                    }

                    string logTag = tlsOk ? $"{cfg.Host}:8883（TLS）" : $"{cfg.Host}:{(cfg.Port == 8883 ? 1883 : cfg.Port)}（应用层加密）";
                    client.OnLog = m => Log.Warn("远程控制：" + m);
                    client.OnMessage = (topic, data) => HandleIncoming(cfg.Key, keys, topic, data);

                    bool sub = client.Subscribe(keys.CmdTopic, 1);
                    if (!sub) throw new IOException("订阅远程指令主题超时");

                    lock (_clientLock)
                    {
                        _client = client;
                        _activeKeys = keys;
                    }
                    _connected = true;
                    _tlsActive = tlsOk;
                    backoff = 3;
                    SetStatus("已连接");
                    Log.Info($"手机远程控制已连接：{logTag}，频道 {keys.ChannelId}，等待手机端配对");
                    PublishStateNow(client, keys, force: true);

                    while (!_cts.IsCancellationRequested)
                    {
                        var finished = await Task.WhenAny(client.Completion, Task.Delay(700, _cts.Token)).ConfigureAwait(false);
                        if (finished == client.Completion) break;
                        var cur = GetCfg();
                        if (!cur.Enabled || !string.Equals(cur.Key, cfg.Key, StringComparison.Ordinal) ||
                            !string.Equals(cur.Host, cfg.Host, StringComparison.Ordinal) || cur.Port != cfg.Port)
                            break;
                    }
                }
                catch (OperationCanceledException)
                {
                    try { client?.Close(); } catch { /* ignore */ }
                    break;
                }
                catch (Exception ex)
                {
                    Log.Warn("手机远程控制连接失败：" + ex.Message);
                }
                finally
                {
                    _connected = false;
                    lock (_clientLock)
                    {
                        if (ReferenceEquals(_client, client)) _client = null;
                        _activeKeys = null;
                    }
                    try { client?.Dispose(); } catch { /* ignore */ }
                }

                if (_cts.IsCancellationRequested) break;
                var after = GetCfg();
                if (!after.Enabled) { SetStatus("已禁用"); continue; }
                SetStatus("重连中…");
                try { await Task.Delay(backoff * 1000, _cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                backoff = Math.Min(30, backoff * 2);
            }
        }
        catch (OperationCanceledException) { /* ignore */ }
        catch (Exception ex) { Log.Error("远程控制后台循环异常", ex); }
        _connected = false;
        if (!_disposed) SetStatus(GetCfg().Enabled ? "已断开" : "已禁用");
    }

    private async Task PublishLoop()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                await Task.Delay(400, _cts.Token).ConfigureAwait(false);
                var client = _client;
                var keys = _activeKeys;
                if (client == null || keys == null || !client.Connected) continue;
                var now = DateTimeOffset.UtcNow;

                PublishStateNow(client, keys, force: false);

                if ((now - _lastPing).TotalSeconds >= 15)
                {
                    _lastPing = now;
                    client.Ping();
                }
            }
        }
        catch (OperationCanceledException) { /* ignore */ }
        catch (Exception ex) { Log.Warn("远程控制状态发布循环异常：" + ex.Message); }
    }

    private void PublishStateNow(MqttLiteClient client, RemoteKeys keys, bool force)
    {
        string? state = null;
        var now = DateTimeOffset.UtcNow;
        lock (_stateLock)
        {
            if (_stateJson.Length > 0 && (force || _stateDirty || (now - _lastStatePublish).TotalSeconds >= 3))
            {
                state = _stateJson;
                _stateDirty = false;
                _lastStatePublish = now;
            }
        }
        if (state == null) return;
        try
        {
            byte[] payload = Encoding.UTF8.GetBytes(RemoteCrypto.Encrypt(keys.EncKey, RemoteCrypto.AadState, state));
            client.Publish(keys.StateTopic, payload, qos: 1, retain: true);
        }
        catch (Exception ex)
        {
            Log.Warn("远程状态发布失败：" + ex.Message);
            try { client.Close(); } catch { /* ignore */ }
        }
    }

    private async Task EventLoop()
    {
        try
        {
            foreach (var json in _evtQueue.GetConsumingEnumerable(_cts.Token))
            {
                var client = _client;
                var keys = _activeKeys;
                if (client == null || keys == null || !client.Connected) continue;
                try
                {
                    byte[] payload = Encoding.UTF8.GetBytes(RemoteCrypto.Encrypt(keys.EncKey, RemoteCrypto.AadEvt, json));
                    client.Publish(keys.EvtTopic, payload, qos: 1, retain: false);
                }
                catch (Exception ex)
                {
                    Log.Warn("远程事件发布失败：" + ex.Message);
                    try { client.Close(); } catch { /* ignore */ }
                }
                await Task.CompletedTask;
            }
        }
        catch (OperationCanceledException) { /* ignore */ }
        catch (Exception ex) { Log.Warn("远程事件循环异常：" + ex.Message); }
    }

    private void HandleIncoming(string cfgKey, RemoteKeys keys, string topic, byte[] data)
    {
        if (!string.Equals(topic, keys.CmdTopic, StringComparison.Ordinal)) return;
        string? json = RemoteCrypto.TryDecrypt(keys.EncKey, RemoteCrypto.AadCmd, data);
        if (string.IsNullOrEmpty(json)) return; // 密钥不匹配或伪造包：静默忽略
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            string id = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() ?? "" : "";
            string reqId = root.TryGetProperty("reqId", out var rqEl) && rqEl.ValueKind == JsonValueKind.String ? rqEl.GetString() ?? "" : "";
            long ts = root.TryGetProperty("ts", out var tsEl) && tsEl.ValueKind == JsonValueKind.Number && tsEl.TryGetInt64(out var t) ? t : 0;
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (string.IsNullOrEmpty(id) || Math.Abs(nowMs - ts) > 300_000)
            {
                if (!string.IsNullOrEmpty(reqId)) SendReply(reqId, false, "指令已过期或格式无效，请校准手机时间后重试");
                return;
            }
            lock (_seenLock)
            {
                var cutoff = DateTimeOffset.UtcNow.AddMinutes(-10);
                if (_seenIds.Count > 300)
                {
                    foreach (var k in _seenIds.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList()) _seenIds.Remove(k);
                }
                if (_seenIds.ContainsKey(id)) return; // 重复投递去重
                _seenIds[id] = DateTimeOffset.UtcNow;
            }
            _onCommand(json);
        }
        catch (Exception ex)
        {
            Log.Warn("远程指令解析失败：" + ex.Message);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts.Cancel(); } catch { /* ignore */ }
        MqttLiteClient? client;
        lock (_clientLock) { client = _client; _client = null; _activeKeys = null; }
        try { client?.Dispose(); } catch { /* ignore */ }
        try { _evtQueue.CompleteAdding(); } catch { /* ignore */ }
        _connected = false;
        try { _cts.Dispose(); } catch { /* ignore */ }
    }
}