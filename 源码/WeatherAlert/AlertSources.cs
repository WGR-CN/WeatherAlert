using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WeatherAlert;

internal static class AlertSources
{
    public const string XiaomiName = "小米天气";
    public const string NmcName = "官方气象局";

    private const string XiaomiEndpoint = "https://weatherapi.market.xiaomi.com/wtr-v3/weather/all";
    private const string NmcBase = "https://www.nmc.cn";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(18) };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36 WeatherAlert/1.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json,text/html;q=0.9,*/*;q=0.8");
        return client;
    }

    public static async Task<FetchResult> FetchAsync(string mode, LocationSelection sel, CancellationToken ct = default)
    {
        if (mode == "xiaomi") return await TryFetchXiaomiAsync(sel, ct);
        if (mode == "nmc") return await TryFetchNmcAsync(sel, ct);

        var first = await TryFetchXiaomiAsync(sel, ct);
        if (first.Success) return first;

        Log.Warn("小米天气获取失败，切换官方备用源：" + first.Error);
        var second = await TryFetchNmcAsync(sel, ct);
        if (second.Success) return second;

        second.Error = $"小米天气：{first.Error}；官方气象局：{second.Error}";
        return second;
    }

    private static async Task<FetchResult> TryFetchXiaomiAsync(LocationSelection sel, CancellationToken ct)
    {
        var res = new FetchResult { Source = XiaomiName, FetchedAt = DateTimeOffset.Now };
        try
        {
            res.Alerts = await FetchXiaomiCoreAsync(sel.District, ct);
            res.Success = true;
        }
        catch (Exception ex)
        {
            res.Error = ex is OperationCanceledException ? "请求超时或已取消" : ex.Message;
        }
        return res;
    }

    private static async Task<FetchResult> TryFetchNmcAsync(LocationSelection sel, CancellationToken ct)
    {
        var res = new FetchResult { Source = NmcName, FetchedAt = DateTimeOffset.Now };
        try
        {
            res.Alerts = await FetchNmcCoreAsync(sel, ct);
            res.Success = true;
        }
        catch (Exception ex)
        {
            res.Error = ex is OperationCanceledException ? "请求超时或已取消" : ex.Message;
        }
        return res;
    }

    // ---------------------------------------------------------------------
    // 小米天气（主数据源）
    // ---------------------------------------------------------------------

    private static async Task<List<WeatherAlert>> FetchXiaomiCoreAsync(LocationDistrict d, CancellationToken ct)
    {
        string url = XiaomiEndpoint
            + "?latitude=" + d.Lat.ToString("F4", CultureInfo.InvariantCulture)
            + "&longitude=" + d.Lon.ToString("F4", CultureInfo.InvariantCulture)
            + "&isLocated=true&locationKey=" + Uri.EscapeDataString("weathercn:" + d.Id)
            + "&days=15&appKey=weather20151024&sign=zUFJoAR2ZVrDy1vF3D07"
            + "&romVersion=7.2.16&appVersion=87&alpha=false&isGlobal=false&device=cancro&modDevice=&locale=zh_cn";

        string text = await Http.GetStringAsync(url, ct);
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("小米天气响应不是 JSON 对象");

        if (root.TryGetProperty("errCode", out var errCode))
        {
            string desc = root.TryGetProperty("errDesc", out var dEl) ? dEl.GetString() ?? "" : "";
            throw new InvalidDataException($"小米天气返回错误 {errCode} {desc}".Trim());
        }

        var list = new List<WeatherAlert>();
        if (!root.TryGetProperty("alerts", out var alertsEl))
        {
            // 有些时候没有预警时服务端可能不返回 alerts 字段，只要响应主体正常就视为“暂无预警”
            if (!root.TryGetProperty("current", out _) && !root.TryGetProperty("forecastDaily", out _))
                throw new InvalidDataException("小米天气响应格式异常（缺少 alerts 字段）");
            return list;
        }
        if (alertsEl.ValueKind != JsonValueKind.Array) return list;

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var seenEvents = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in alertsEl.EnumerateArray())
        {
            if (a.ValueKind != JsonValueKind.Object) continue;
            string title = GetStr(a, "title").Trim();
            string type = GetStr(a, "type").Trim();
            string levelStr = GetStr(a, "level").Trim();
            string detail = GetStr(a, "detail").Trim();
            string pubStr = GetStr(a, "pubTime").Trim();
            string alertId = GetStr(a, "alertId").Trim();
            if (title.Length == 0 && detail.Length == 0) continue;

            DateTimeOffset pub = DateTimeOffset.TryParse(pubStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var pubParsed)
                ? pubParsed
                : DateTimeOffset.Now;

            AlertLevel level = LevelInfo.Parse(string.IsNullOrEmpty(levelStr) ? title : levelStr);
            string eventKey = title + "|" + type + "|" + level + "|" + pub.ToString("yyyyMMddHHmm");
            if (!seenEvents.Add(eventKey)) continue; // 同一预警在响应中重复出现时只保留一条
            if (alertId.Length == 0) alertId = "xm-" + StableHash(eventKey);
            if (!seenIds.Add(alertId)) continue;

            var defense = new List<string>();
            if (a.TryGetProperty("defense", out var defEl) && defEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var it in defEl.EnumerateArray())
                {
                    string t = it.ValueKind == JsonValueKind.Object ? GetStr(it, "defenseText").Trim() : "";
                    if (t.Length > 0 && !defense.Contains(t)) defense.Add(t);
                }
            }

            list.Add(new WeatherAlert
            {
                Id = "xm:" + alertId,
                Title = title,
                Type = type,
                Level = level,
                PubTime = pub,
                Detail = detail.Length > 0 ? detail : title,
                Issuer = ParseIssuerFromDetail(detail),
                Source = XiaomiName,
                Defense = defense,
            });
        }

        return list.OrderByDescending(x => x.Level).ThenByDescending(x => x.PubTime).ToList();
    }

    private static string GetStr(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var v)) return "";
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.GetRawText(),
            _ => "",
        };
    }

    private static readonly Regex IssuerFromDetailRegex = new(@"^\s*(?<issuer>[^0-9，。：:；;\s]{2,26}?气象台)", RegexOptions.Compiled);

    private static string ParseIssuerFromDetail(string detail)
    {
        var m = IssuerFromDetailRegex.Match(detail ?? "");
        return m.Success ? m.Groups["issuer"].Value.Trim() : "";
    }

    // ---------------------------------------------------------------------
    // 中央气象台（官方备用源）
    // ---------------------------------------------------------------------

    private sealed class NmcItem
    {
        public string AlertId { get; init; } = "";
        public string Title { get; init; } = "";
        public string IssueTime { get; init; } = "";
        public string Url { get; init; } = "";
        public string Issuer { get; init; } = "";
        public bool IsDistrict { get; init; }
        public bool IsCity { get; init; }
        public bool IsProvince { get; init; }
        public string Detail { get; set; } = "";
        public bool DetailOk { get; set; }
    }

    private static async Task<List<WeatherAlert>> FetchNmcCoreAsync(LocationSelection sel, CancellationToken ct)
    {
        var prov = sel.Province;
        var city = sel.City;
        var d = sel.District;

        // 1) 拉取全省当前生效预警列表（分页）
        var raw = new List<NmcItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int page = 1; page <= 8; page++)
        {
            string url = $"{NmcBase}/rest/findAlarm?pageNo={page}&pageSize=100&signaltype=&signallevel=&province={Uri.EscapeDataString(prov.Name)}";
            string json = await Http.GetStringAsync(url, ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("page", out var pageEl) || pageEl.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("中央气象台响应格式异常");

            int count = pageEl.TryGetProperty("count", out var cEl) && cEl.ValueKind == JsonValueKind.Number ? cEl.GetInt32() : 0;
            if (!pageEl.TryGetProperty("list", out var listEl) || listEl.ValueKind != JsonValueKind.Array) break;

            int added = 0;
            foreach (var it in listEl.EnumerateArray())
            {
                if (it.ValueKind != JsonValueKind.Object) continue;
                string id = GetStr(it, "alertid").Trim();
                string title = GetStr(it, "title").Trim();
                if (id.Length == 0 || title.Length == 0 || !seen.Add(id)) continue;
                added++;
                string issuer = ExtractIssuer(title);
                if (issuer.Length == 0) continue;

                bool isDistrict = IsDistrictIssuer(issuer, d);
                bool isCity = !isDistrict && IsCityIssuer(issuer, prov, city);
                bool isProvince = !isDistrict && !isCity && issuer == prov.Name + "气象台";
                if (!isDistrict && !isCity && !isProvince) continue;

                raw.Add(new NmcItem
                {
                    AlertId = id,
                    Title = title,
                    IssueTime = GetStr(it, "issuetime").Trim(),
                    Url = GetStr(it, "url").Trim(),
                    Issuer = issuer,
                    IsDistrict = isDistrict,
                    IsCity = isCity,
                    IsProvince = isProvince,
                });
            }
            if (added == 0 || page * 100 >= count) break;
        }

        // 2) 并发抓取候选预警详情页（用于详情文本 & 判断是否影响本辖区）
        using var sem = new SemaphoreSlim(4);
        var tasks = raw.Select(async item =>
        {
            await sem.WaitAsync(ct);
            try
            {
                string detail = await FetchNmcDetailAsync(item.Url, ct);
                if (detail.Length > 0)
                {
                    item.Detail = detail;
                    item.DetailOk = true;
                }
                else
                {
                    item.Detail = item.Title;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Warn("中央气象台详情页获取失败：" + item.Url + " " + ex.Message);
                item.Detail = item.Title;
            }
            finally
            {
                sem.Release();
            }
        }).ToList();
        await Task.WhenAll(tasks);

        // 3) 按辖区过滤
        bool urban = IsUrbanDistrict(city, d);
        string cityShort = TrimCitySuffix(city.Name);
        var result = new List<WeatherAlert>();
        foreach (var item in raw)
        {
            bool include;
            if (item.IsDistrict)
            {
                include = true;
            }
            else if (item.IsCity)
            {
                // 市辖区：市气象台预警默认覆盖城区；县/县级市：只有详情提到本县市或“全市/全域”才纳入
                include = urban || !item.DetailOk || MentionsCountyForCityWarning(item.Detail, d);
            }
            else
            {
                // 省级气象台预警：详情提到本市/本县或“全省”才纳入
                include = !item.DetailOk || MentionsDistrict(item.Detail, d, city, cityShort) || item.Detail.Contains("全省");
            }
            if (!include) continue;

            AlertLevel level = LevelInfo.Parse(item.Title);
            string type = ExtractType(item.Title);
            DateTimeOffset pub = ParseNmcTime(item.IssueTime);

            result.Add(new WeatherAlert
            {
                Id = "nmc:" + item.AlertId,
                Title = item.Title,
                Type = type,
                Level = level,
                PubTime = pub,
                Detail = item.Detail,
                Issuer = item.Issuer,
                Source = NmcName,
                Defense = new List<string>(),
            });
        }

        return result.OrderByDescending(x => x.Level).ThenByDescending(x => x.PubTime).ToList();
    }

    private static string ExtractIssuer(string title)
    {
        int idx = title.IndexOf("发布", StringComparison.Ordinal);
        return idx > 1 ? title[..idx].Trim() : "";
    }

    private static bool IsDistrictIssuer(string issuer, LocationDistrict d)
    {
        if (string.IsNullOrWhiteSpace(d.Short)) return false;
        // 例如：湖北省黄石市下陆区气象台 / 湖北省黄石市大冶市气象台 / 湖北省神农架林区气象台
        return (d.Name.Length >= 2 && issuer.EndsWith(d.Name + "气象台", StringComparison.Ordinal))
               || issuer.EndsWith(d.Short + "气象台", StringComparison.Ordinal);
    }

    private static bool IsCityIssuer(string issuer, LocationProvince prov, LocationCity city)
    {
        string cityStation = city.Name + "气象台";
        return issuer == prov.Name + city.Name + "气象台"
               || issuer == cityStation;
    }

    private static bool IsUrbanDistrict(LocationCity city, LocationDistrict d)
    {
        // 城市级编码（市辖区汇总 / 直辖市全市）
        if (d.Ad == "-" || d.Ad.EndsWith("00", StringComparison.Ordinal)) return true;
        // 地级市的市辖区（如 下陆区、铁山区、西塞山区、黄石港区）
        if (city.Name.EndsWith("市", StringComparison.Ordinal) && d.Name.EndsWith("区", StringComparison.Ordinal)) return true;
        return false;
    }

    private static string TrimCitySuffix(string cityName)
    {
        foreach (var suffix in new[] { "自治州", "地区", "市", "盟", "林区" })
        {
            if (cityName.Length > suffix.Length + 1 && cityName.EndsWith(suffix, StringComparison.Ordinal))
                return cityName[..^suffix.Length];
        }
        return cityName;
    }

    /// <summary>市气象台发布的预警是否覆盖所选的县 / 县级市：看详情是否点名该县市或写“全市/全域”。</summary>
    private static bool MentionsCountyForCityWarning(string detail, LocationDistrict d)
    {
        if (string.IsNullOrEmpty(detail)) return false;
        if (detail.Contains("全市", StringComparison.Ordinal) || detail.Contains("全域", StringComparison.Ordinal)) return true;
        if (d.Name.Length >= 2 && detail.Contains(d.Name, StringComparison.Ordinal)) return true;
        if (!string.IsNullOrWhiteSpace(d.Short) && detail.Contains(d.Short, StringComparison.Ordinal)) return true;
        return false;
    }

    private static bool MentionsDistrict(string detail, LocationDistrict d, LocationCity city, string cityShort)
    {
        if (string.IsNullOrEmpty(detail)) return false;
        if (detail.Contains(d.Short, StringComparison.Ordinal)) return true;
        if (d.Name.Length >= 2 && detail.Contains(d.Name, StringComparison.Ordinal)) return true;
        if (detail.Contains(city.Name, StringComparison.Ordinal)) return true;
        if (cityShort.Length >= 2 && detail.Contains(cityShort, StringComparison.Ordinal)) return true;
        return false;
    }

    private static readonly Regex NmcTypeRegex = new(@"发布(?<type>.+?)(?<level>蓝色|黄色|橙色|红色)预警", RegexOptions.Compiled);

    private static string ExtractType(string title)
    {
        var m = NmcTypeRegex.Match(title);
        if (m.Success)
        {
            string t = m.Groups["type"].Value.Trim();
            if (t.Length > 0) return t;
        }
        return "气象灾害";
    }

    private static DateTimeOffset ParseNmcTime(string s)
    {
        string[] formats = { "yyyy/M/d H:mm", "yyyy/MM/dd HH:mm", "yyyy-M-d H:mm", "yyyy-MM-dd HH:mm" };
        if (DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return new DateTimeOffset(dt, TimeSpan.FromHours(8));
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
            return new DateTimeOffset(dt, TimeSpan.FromHours(8));
        return DateTimeOffset.Now;
    }

    private static async Task<string> FetchNmcDetailAsync(string url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        string full = url.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? url : NmcBase + url;
        string html = await Http.GetStringAsync(full, ct);
        var m = Regex.Match(html, @"<div[^>]*\bid\s*=\s*[""']?alarmtext[""']?[^>]*>(.*?)</div>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        if (!m.Success) return "";
        string inner = m.Groups[1].Value;
        inner = Regex.Replace(inner, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
        inner = Regex.Replace(inner, @"</p\s*>", "\n", RegexOptions.IgnoreCase);
        inner = Regex.Replace(inner, @"<[^>]+>", "");
        inner = WebUtility.HtmlDecode(inner);
        inner = inner.Replace('\u00a0', ' ');
        inner = Regex.Replace(inner, @"[ \t\r]+", " ");
        inner = Regex.Replace(inner, @"\n\s*\n+", "\n");
        return inner.Trim();
    }

    private static string StableHash(string s)
    {
        unchecked
        {
            uint hash = 2166136261;
            foreach (char c in s)
            {
                hash ^= c;
                hash *= 16777619;
            }
            return hash.ToString("x8", CultureInfo.InvariantCulture);
        }
    }
}