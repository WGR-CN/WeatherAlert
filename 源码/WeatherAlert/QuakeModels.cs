using System.Globalization;

namespace WeatherAlert;

/// <summary>一条地震事件（EEW 预警报告或官方速报），带本地估算结果。</summary>
internal sealed class QuakeEvent
{
    /// <summary>跨源去重用的规范化事件键（如 eew:202612160254 / cenc:CD.xxx）</summary>
    public string Key { get; set; } = "";
    public string EventId { get; set; } = "";
    /// <summary>capqht / wolfx / ceic / test</summary>
    public string Feed { get; set; } = "";
    public string Source { get; set; } = "";
    public string Place { get; set; } = "";
    public DateTimeOffset OriginTime { get; set; }
    public DateTimeOffset ReportTime { get; set; }
    public double Lat { get; set; }
    public double Lon { get; set; }
    public double DepthKm { get; set; } = 10;
    public double Magnitude { get; set; }
    public double? MaxIntensity { get; set; }
    public int ReportNum { get; set; }
    public bool IsCancel { get; set; }
    public bool IsTest { get; set; }

    // 按当前辖区估算的字段（QuakeMath.Enrich 填充）
    public double DistanceKm { get; set; }
    public double LocalIntensity { get; set; }
    public DateTimeOffset SArrival { get; set; }
    public DateTimeOffset PArrival { get; set; }

    public bool IsEew => Feed is "capqht" or "wolfx" or "test";
    public string MagnitudeText => $"M{Magnitude:0.0}";
    public string DepthText => DepthKm >= 0 ? $"{DepthKm:0} km" : "未知";
    public string OriginText => OriginTime.ToString("yyyy-MM-dd HH:mm:ss");
    public string ShortTimeText => OriginTime.ToString("MM-dd HH:mm");
    public string LocalIntensityText => $"{LocalIntensity:0.0} 度";
    public string LocalIntensityRoman => QuakeMath.Roman(LocalIntensity);
    public string SourceText => string.IsNullOrEmpty(Source) ? "地震预警数据源" : Source;

    public TimeSpan CountdownNow => SArrival - DateTimeOffset.Now;

    public QuakeEvent Clone() => (QuakeEvent)MemberwiseClone();
}

internal sealed class QuakeFetchResult
{
    public bool Success { get; set; }
    public string Source { get; set; } = "";
    public string Error { get; set; } = "";
    public List<QuakeEvent> Events { get; set; } = new();
    public DateTimeOffset FetchedAt { get; set; } = DateTimeOffset.Now;
}

internal static class QuakeMath
{
    /// <summary>地壳 S 波传播速度（km/s），用于估算 S 波到达时间。</summary>
    public const double SWaveSpeedKmPerSec = 3.5;
    public const double PWaveSpeedKmPerSec = 6.0;

    private const double EarthRadiusKm = 6371.0;

    public static double HaversineKm(double lat1, double lon1, double lat2, double lon2)
    {
        double rad = Math.PI / 180.0;
        double dLat = (lat2 - lat1) * rad;
        double dLon = (lon2 - lon1) * rad;
        double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                   Math.Cos(lat1 * rad) * Math.Cos(lat2 * rad) *
                   Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        double c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        return EarthRadiusKm * c;
    }

    /// <summary>
    /// 简化烈度估算：参考教材震中烈度关系 I0 = 0.24 + 1.29M 与烈度衰减系数 3.49，
    /// 采用 I = I0 - 3.49 * lg(1 + R/10)，其中 R 为震源距（km）。
    /// 仅为经验估算值，不代表官方发布烈度。
    /// </summary>
    public static double EstimateIntensity(double magnitude, double hypocentralKm)
    {
        double r = Math.Max(0, hypocentralKm);
        double i0 = 0.24 + 1.29 * magnitude;
        double i = i0 - 3.49 * Math.Log10(1.0 + r / 10.0);
        return Math.Clamp(i, 0.0, 12.0);
    }

    /// <summary>按辖区中心经纬度计算震中距、震源距、预估本地烈度与 P/S 波到达时刻。</summary>
    public static QuakeEvent Enrich(QuakeEvent q, double userLat, double userLon)
    {
        double epi = HaversineKm(q.Lat, q.Lon, userLat, userLon);
        double depth = Math.Max(0, q.DepthKm);
        double hypo = Math.Sqrt(epi * epi + depth * depth);
        q.DistanceKm = epi;
        q.DepthKm = depth;
        q.LocalIntensity = EstimateIntensity(q.Magnitude, hypo);
        q.SArrival = q.OriginTime.AddSeconds(hypo / SWaveSpeedKmPerSec);
        q.PArrival = q.OriginTime.AddSeconds(hypo / PWaveSpeedKmPerSec);
        return q;
    }

    /// <summary>倒计时向上取整秒；已到达或超过返回 0。</summary>
    public static int CeilSeconds(TimeSpan remain)
    {
        if (remain <= TimeSpan.Zero) return 0;
        return (int)Math.Ceiling(remain.TotalSeconds);
    }

    public static string Roman(double intensity)
    {
        int n = (int)Math.Round(intensity, MidpointRounding.AwayFromZero);
        n = Math.Clamp(n, 1, 12);
        return n switch
        {
            1 => "Ⅰ", 2 => "Ⅱ", 3 => "Ⅲ", 4 => "Ⅳ", 5 => "Ⅴ", 6 => "Ⅵ",
            7 => "Ⅶ", 8 => "Ⅷ", 9 => "Ⅸ", 10 => "Ⅹ", 11 => "Ⅺ", _ => "Ⅻ",
        };
    }

    /// <summary>把“北京时间”字符串（无时区）解析为带 +08:00 的 DateTimeOffset。</summary>
    public static DateTimeOffset ParseBeijing(string? text, string[] formats)
    {
        if (string.IsNullOrWhiteSpace(text)) return DateTimeOffset.MinValue;
        if (DateTime.TryParseExact(text.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ||
            DateTime.TryParse(text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
        {
            return new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Unspecified), TimeSpan.FromHours(8));
        }
        return DateTimeOffset.MinValue;
    }
}