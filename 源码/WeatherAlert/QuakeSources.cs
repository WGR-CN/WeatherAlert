using System.Net;
using System.Text;
using System.Text.Json;

namespace WeatherAlert;

/// <summary>
/// 地震数据源：
///  1) EEW 秒级预警（中国地震预警网公开中转）：CAPQHT /v3/cea 优先，Wolfx cenc_eew.json 备用；
///  2) 官方速报（中国地震台网地震目录）：www.ceic.ac.cn/data/data.json。
/// </summary>
internal static class QuakeSources
{
    public const string EewName = "中国地震预警网 EEW（公开中转）";
    public const string OfficialName = "中国地震台网速报";

    private const string CapqhtUrl = "https://api.capquake.top/v3/cea";
    private const string WolfxUrl = "https://api.wolfx.jp/cenc_eew.json";
    private const string CeicUrl = "https://www.ceic.ac.cn/data/data.json";

    private static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);
    private static readonly string[] ProvinceRoots =
    {
        "北京", "天津", "河北", "山西", "内蒙古", "辽宁", "吉林", "黑龙江", "上海", "江苏", "浙江",
        "安徽", "福建", "江西", "山东", "河南", "湖北", "湖南", "广东", "广西", "海南", "重庆",
        "四川", "贵州", "云南", "西藏", "陕西", "甘肃", "青海", "宁夏", "新疆", "香港", "澳门", "台湾",
    };

    private static readonly HttpClient EewHttp = CreateClient(TimeSpan.FromSeconds(8));
    private static readonly HttpClient OfficialHttp = CreateClient(TimeSpan.FromSeconds(25));

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        var client = new HttpClient(handler) { Timeout = timeout };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36 WeatherAlert/1.1 (EarthquakeModule)");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json,text/plain,*/*;q=0.8");
        return client;
    }

    // ------------------------------------------------------------------
    // EEW：CAPQHT 优先，Wolfx 备用
    // ------------------------------------------------------------------

    public static async Task<QuakeFetchResult> FetchEewAsync(CancellationToken ct = default)
    {
        string capErr = "";
        try
        {
            return await FetchCapqhtAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            capErr = ex is OperationCanceledException or TaskCanceledException ? "请求超时" : ex.Message;
        }

        string wolfErr = "";
        try
        {
            return await FetchWolfxAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            wolfErr = ex is OperationCanceledException or TaskCanceledException ? "请求超时" : ex.Message;
        }

        return new QuakeFetchResult
        {
            Success = false,
            Source = EewName,
            Error = $"CAPQHT：{capErr}；Wolfx：{wolfErr}",
        };
    }

    private static async Task<QuakeFetchResult> FetchCapqhtAsync(CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
        string json = await EewHttp.GetStringAsync(CapqhtUrl, timeoutCts.Token);
        var events = ParseCapqht(json);
        events.Sort((a, b) => b.OriginTime.CompareTo(a.OriginTime));
        return new QuakeFetchResult { Success = true, Source = EewName, Events = events };
    }

    private static async Task<QuakeFetchResult> FetchWolfxAsync(CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(4));
        string json = await EewHttp.GetStringAsync(WolfxUrl, timeoutCts.Token);
        var events = ParseWolfx(json);
        return new QuakeFetchResult { Success = true, Source = EewName, Events = events };
    }

    private static List<QuakeEvent> ParseCapqht(string json)
    {
        var list = new List<QuakeEvent>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return list;

        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Array) continue;
            JsonElement latest = default;
            int maxSerial = int.MinValue;
            foreach (var rep in prop.Value.EnumerateArray())
            {
                if (rep.ValueKind != JsonValueKind.Object) continue;
                int serial = (int)Math.Round(GetDouble(rep, "serial", 0));
                if (serial >= maxSerial)
                {
                    maxSerial = serial;
                    latest = rep;
                }
            }
            if (latest.ValueKind != JsonValueKind.Object) continue;

            string eventId = GetString(latest, "event_id");
            if (string.IsNullOrWhiteSpace(eventId)) eventId = prop.Name;
            double lat = GetDouble(latest, "latitude", double.NaN);
            double lon = GetDouble(latest, "longitude", double.NaN);
            double mag = GetDouble(latest, "magnitude", double.NaN);
            if (double.IsNaN(lat) || double.IsNaN(lon) || double.IsNaN(mag)) continue;
            if (lat == 0 && lon == 0) continue;

            DateTimeOffset origin = GetEpochMs(latest, "OriginTime");
            if (origin == DateTimeOffset.MinValue)
                origin = QuakeMath.ParseBeijing(GetString(latest, "originTime"), new[] { "yyyy/M/d HH:mm:ss.fff", "yyyy/M/d HH:mm:ss", "yyyy-MM-dd HH:mm:ss" });
            if (origin == DateTimeOffset.MinValue) continue;

            DateTimeOffset report = GetEpochMs(latest, "AnnouncedTime");
            if (report == DateTimeOffset.MinValue)
                report = QuakeMath.ParseBeijing(GetString(latest, "announcedTime"), new[] { "yyyy/M/d HH:mm:ss.fff", "yyyy/M/d HH:mm:ss", "yyyy-MM-dd HH:mm:ss" });
            if (report == DateTimeOffset.MinValue) report = origin;

            double? depth = GetNullableDouble(latest, "depth");
            double? maxInt = GetNullableDouble(latest, "max_intensity");

            string normalized = NormalizeEventKey(eventId, origin);
            list.Add(new QuakeEvent
            {
                Key = "eew:" + normalized,
                EventId = eventId,
                Feed = "capqht",
                Source = EewName,
                Place = GetString(latest, "location"),
                OriginTime = origin,
                ReportTime = report,
                Lat = lat,
                Lon = lon,
                DepthKm = depth ?? 10.0,
                Magnitude = mag,
                MaxIntensity = maxInt,
                ReportNum = Math.Max(1, maxSerial),
                IsCancel = GetBool(latest, "is_cancel"),
            });
        }
        return list;
    }

    private static List<QuakeEvent> ParseWolfx(string json)
    {
        var list = new List<QuakeEvent>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return list;
        var root = doc.RootElement;

        string eventId = GetString(root, "EventID");
        if (string.IsNullOrWhiteSpace(eventId)) return list; // {} 或无效数据
        double lat = GetDouble(root, "Latitude", double.NaN);
        double lon = GetDouble(root, "Longitude", double.NaN);
        double mag = GetDouble(root, "Magnitude", double.NaN);
        if (double.IsNaN(lat) || double.IsNaN(lon) || double.IsNaN(mag)) return list;

        var formats = new[] { "yyyy-MM-dd HH:mm:ss", "yyyy/MM/dd HH:mm:ss" };
        DateTimeOffset origin = QuakeMath.ParseBeijing(GetString(root, "OriginTime"), formats);
        if (origin == DateTimeOffset.MinValue) return list;
        DateTimeOffset report = QuakeMath.ParseBeijing(GetString(root, "ReportTime"), formats);
        if (report == DateTimeOffset.MinValue) report = origin;

        string normalized = NormalizeEventKey(eventId, origin);
        list.Add(new QuakeEvent
        {
            Key = "eew:" + normalized,
            EventId = eventId,
            Feed = "wolfx",
            Source = EewName,
            Place = GetString(root, "HypoCenter"),
            OriginTime = origin,
            ReportTime = report,
            Lat = lat,
            Lon = lon,
            DepthKm = GetNullableDouble(root, "Depth") ?? 10.0,
            Magnitude = mag,
            MaxIntensity = GetNullableDouble(root, "MaxIntensity"),
            ReportNum = Math.Max(1, (int)Math.Round(GetDouble(root, "ReportNum", 1))),
            IsCancel = false,
        });
        return list;
    }

    /// <summary>把 CAPQHT 的 cenc_202612160254 与 Wolfx 的 202612160254.0001 归一成同一事件键。</summary>
    private static string NormalizeEventKey(string eventId, DateTimeOffset origin)
    {
        string s = (eventId ?? "").Trim();
        if (s.StartsWith("cenc_", StringComparison.OrdinalIgnoreCase)) s = s[5..];
        int dot = s.IndexOf('.');
        if (dot > 0) s = s[..dot];
        if (string.IsNullOrWhiteSpace(s)) s = origin.ToString("yyyyMMddHHmm"); // 以 +08:00 计的北京时间
        return s;
    }

    // ------------------------------------------------------------------
    // 官方速报：中国地震台网地震目录 data.json
    // ------------------------------------------------------------------

    public static async Task<QuakeFetchResult> FetchOfficialAsync(CancellationToken ct = default)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));
            string json = await OfficialHttp.GetStringAsync(CeicUrl, timeoutCts.Token);
            var events = ParseCeic(json);
            return new QuakeFetchResult { Success = true, Source = OfficialName, Events = events };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            string msg = ex is OperationCanceledException or TaskCanceledException ? "请求超时" : ex.Message;
            return new QuakeFetchResult { Success = false, Source = OfficialName, Error = msg };
        }
    }

    private static List<QuakeEvent> ParseCeic(string json)
    {
        var list = new List<QuakeEvent>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        var formats = new[] { "yyyy-MM-dd HH:mm:ss", "yyyy/MM/dd HH:mm:ss" };
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object) continue;
            string id = GetString(el, "id");
            if (string.IsNullOrWhiteSpace(id)) continue;
            DateTimeOffset origin = QuakeMath.ParseBeijing(GetString(el, "time"), formats);
            if (origin == DateTimeOffset.MinValue) continue;
            double lat = GetDouble(el, "latitude", double.NaN);
            double lon = GetDouble(el, "longitude", double.NaN);
            double mag = GetDouble(el, "magnitude", double.NaN);
            if (double.IsNaN(lat) || double.IsNaN(lon) || double.IsNaN(mag)) continue;

            list.Add(new QuakeEvent
            {
                Key = "cenc:" + id,
                EventId = id,
                Feed = "ceic",
                Source = OfficialName,
                Place = GetString(el, "location"),
                OriginTime = origin,
                ReportTime = origin,
                Lat = lat,
                Lon = lon,
                DepthKm = GetNullableDouble(el, "depth") ?? 10.0,
                Magnitude = mag,
                ReportNum = 1,
                IsCancel = false,
            });
        }
        return list;
    }

    public static bool IsDomestic(string? place)
    {
        if (string.IsNullOrWhiteSpace(place)) return false;
        if (place.Contains("中国", StringComparison.Ordinal)) return true;
        foreach (string p in ProvinceRoots)
        {
            if (place.Contains(p, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    // ------------------------------------------------------------------
    // JSON 容错读取（字段名不区分大小写；数字可能是字符串）
    // ------------------------------------------------------------------

    private static bool TryGet(JsonElement obj, string name, out JsonElement value)
    {
        value = default;
        if (obj.ValueKind != JsonValueKind.Object) return false;
        if (obj.TryGetProperty(name, out value)) return true;
        foreach (var p in obj.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = p.Value;
                return true;
            }
        }
        return false;
    }

    private static string GetString(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out var v)) return "";
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.GetRawText(),
            _ => "",
        };
    }

    private static double GetDouble(JsonElement obj, string name, double fallback)
    {
        double? d = GetNullableDouble(obj, name);
        return d ?? fallback;
    }

    private static double? GetNullableDouble(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d)) return double.IsFinite(d) ? d : null;
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double ds) && double.IsFinite(ds)) return ds;
        return null;
    }

    private static bool GetBool(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out var v)) return false;
        if (v.ValueKind == JsonValueKind.True) return true;
        if (v.ValueKind == JsonValueKind.String && bool.TryParse(v.GetString(), out bool b)) return b;
        return false;
    }

    private static DateTimeOffset GetEpochMs(JsonElement obj, string name)
    {
        double? ms = GetNullableDouble(obj, name);
        if (ms == null || ms <= 0) return DateTimeOffset.MinValue;
        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(ms.Value)).ToOffset(BeijingOffset);
        }
        catch
        {
            return DateTimeOffset.MinValue;
        }
    }
}