using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WeatherAlert;

internal sealed class NotifiedItem
{
    public string Id { get; set; } = "";
    public DateTimeOffset Time { get; set; }
    public string Title { get; set; } = "";
}

internal sealed class AppConfig
{
    public const string DefaultLocationId = "101200605"; // 湖北省 · 黄石市 · 下陆区

    public string LocationId { get; set; } = DefaultLocationId;

    /// <summary>预警小窗显示时长（秒）</summary>
    public int BannerSeconds { get; set; } = 15;

    /// <summary>自动刷新间隔（秒）</summary>
    public int PollSeconds { get; set; } = 300;

    /// <summary>auto：小米优先官方兜底；xiaomi：仅小米；nmc：仅官方</summary>
    public string SourceMode { get; set; } = "auto";

    public bool ToastEnabled { get; set; } = true;
    public bool SoundEnabled { get; set; } = true;
    public bool AutoStart { get; set; } = true;
    public bool CloseHintShown { get; set; }
    public bool ToastHintShown { get; set; }

    public List<NotifiedItem> Notified { get; set; } = new();

    // ---------- 地震预警 ----------
    public bool QuakeEnabled { get; set; } = true;
    /// <summary>预估本地烈度达到该值（度）时触发全屏霸屏预警</summary>
    public double QuakeLocalIntensity { get; set; } = 5.0;
    /// <summary>全国地震（非本辖区）推送系统通知的最低震级</summary>
    public double QuakeNotifyMagnitude { get; set; } = 3.0;
    /// <summary>全屏预警最短持续秒数（到时自动结束；提前解除需输入退出码）</summary>
    public int QuakeFullscreenSeconds { get; set; } = 60;
    /// <summary>全屏预警应急退出码（严格 6 位数字）</summary>
    public string QuakeExitCode { get; set; } = "123456";
    public bool QuakeSound { get; set; } = true;
    public List<NotifiedItem> QuakeNotified { get; set; } = new();

    // ---------- 手机远程控制（公网 MQTT 加密中继） ----------
    /// <summary>是否启用手机远程控制</summary>
    public bool RemoteEnabled { get; set; } = true;
    /// <summary>手机与电脑共用的配对码（20 位 Base32，展示时按 4 组 5 位分隔）</summary>
    public string RemotePairKey { get; set; } = "";
    /// <summary>公共 MQTT Broker 地址（默认 EMQX 公共服务器）</summary>
    public string RemoteRelayHost { get; set; } = "broker.emqx.io";
    /// <summary>MQTT TLS 端口（默认 8883；TLS 失败时自动回退 1883 明文端口 + 应用层加密）</summary>
    public int RemoteRelayPort { get; set; } = 8883;

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(LocationId)) LocationId = DefaultLocationId;
        BannerSeconds = Math.Clamp(BannerSeconds <= 0 ? 15 : BannerSeconds, 3, 600);
        PollSeconds = Math.Clamp(PollSeconds <= 0 ? 300 : PollSeconds, 60, 3600);
        if (SourceMode != "auto" && SourceMode != "xiaomi" && SourceMode != "nmc") SourceMode = "auto";
        Notified ??= new List<NotifiedItem>();
        QuakeNotified ??= new List<NotifiedItem>();
        var now = DateTimeOffset.Now;
        Notified = PruneNotified(Notified, now);
        QuakeNotified = PruneNotified(QuakeNotified, now);

        QuakeLocalIntensity = Math.Clamp(double.IsFinite(QuakeLocalIntensity) ? QuakeLocalIntensity : 5.0, 1.0, 12.0);
        QuakeNotifyMagnitude = Math.Clamp(double.IsFinite(QuakeNotifyMagnitude) ? QuakeNotifyMagnitude : 3.0, 0.0, 9.0);
        QuakeFullscreenSeconds = Math.Clamp(QuakeFullscreenSeconds <= 0 ? 60 : QuakeFullscreenSeconds, 10, 1800);
        string code = (QuakeExitCode ?? "").Trim();
        if (code.Length != 6 || !code.All(char.IsAsciiDigit)) code = "123456";
        QuakeExitCode = code;

        if (string.IsNullOrWhiteSpace(RemoteRelayHost)) RemoteRelayHost = "broker.emqx.io";
        RemoteRelayHost = RemoteRelayHost.Trim();
        if (RemoteRelayPort <= 0 || RemoteRelayPort > 65535) RemoteRelayPort = 8883;
        string key = RemoteCrypto.NormalizePairKey(RemotePairKey);
        if (key.Length != RemoteCrypto.PairKeyLength) key = RemoteCrypto.GeneratePairKey();
        RemotePairKey = key;
    }

    private static List<NotifiedItem> PruneNotified(List<NotifiedItem> items, DateTimeOffset now) =>
        items.Where(x => x != null && !string.IsNullOrEmpty(x.Id))
            .GroupBy(x => x.Id).Select(g => g.OrderByDescending(v => v.Time).First())
            .Where(x => (now - x.Time).TotalDays <= 45)
            .OrderByDescending(x => x.Time)
            .Take(600)
            .ToList();

    public AppConfig Clone() => new()
    {
        LocationId = LocationId,
        BannerSeconds = BannerSeconds,
        PollSeconds = PollSeconds,
        SourceMode = SourceMode,
        ToastEnabled = ToastEnabled,
        SoundEnabled = SoundEnabled,
        AutoStart = AutoStart,
        CloseHintShown = CloseHintShown,
        ToastHintShown = ToastHintShown,
        Notified = Notified.Select(n => new NotifiedItem { Id = n.Id, Time = n.Time, Title = n.Title }).ToList(),
        QuakeEnabled = QuakeEnabled,
        QuakeLocalIntensity = QuakeLocalIntensity,
        QuakeNotifyMagnitude = QuakeNotifyMagnitude,
        QuakeFullscreenSeconds = QuakeFullscreenSeconds,
        QuakeExitCode = QuakeExitCode,
        QuakeSound = QuakeSound,
        QuakeNotified = QuakeNotified.Select(n => new NotifiedItem { Id = n.Id, Time = n.Time, Title = n.Title }).ToList(),
        RemoteEnabled = RemoteEnabled,
        RemotePairKey = RemotePairKey,
        RemoteRelayHost = RemoteRelayHost,
        RemoteRelayPort = RemoteRelayPort,
    };
}

internal static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
    };

    public static string ConfigPath => Path.Combine(Log.DataDir, "settings.json");

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                string json = File.ReadAllText(ConfigPath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, Options);
                if (cfg != null)
                {
                    cfg.Normalize();
                    return cfg;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("读取设置失败，使用默认设置", ex);
        }
        var def = new AppConfig();
        def.Normalize();
        return def;
    }

    public static void Save(AppConfig config)
    {
        try
        {
            Directory.CreateDirectory(Log.DataDir);
            string json = JsonSerializer.Serialize(config, Options);
            string tmp = ConfigPath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, ConfigPath, true);
        }
        catch (Exception ex)
        {
            Log.Error("保存设置失败", ex);
        }
    }
}