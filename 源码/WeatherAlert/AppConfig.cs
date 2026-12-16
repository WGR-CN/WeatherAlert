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

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(LocationId)) LocationId = DefaultLocationId;
        BannerSeconds = Math.Clamp(BannerSeconds <= 0 ? 15 : BannerSeconds, 3, 600);
        PollSeconds = Math.Clamp(PollSeconds <= 0 ? 300 : PollSeconds, 60, 3600);
        if (SourceMode != "auto" && SourceMode != "xiaomi" && SourceMode != "nmc") SourceMode = "auto";
        Notified ??= new List<NotifiedItem>();
        var now = DateTimeOffset.Now;
        Notified = Notified.Where(x => x != null && !string.IsNullOrEmpty(x.Id))
            .GroupBy(x => x.Id).Select(g => g.OrderByDescending(v => v.Time).First())
            .Where(x => (now - x.Time).TotalDays <= 45)
            .OrderByDescending(x => x.Time)
            .Take(600)
            .ToList();
    }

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