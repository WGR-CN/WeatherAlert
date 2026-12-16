namespace WeatherAlert;

internal sealed class WeatherAlert
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Type { get; set; } = "";
    public AlertLevel Level { get; set; } = AlertLevel.Blue;
    public DateTimeOffset PubTime { get; set; } = DateTimeOffset.Now;
    public string Detail { get; set; } = "";
    public string Issuer { get; set; } = "";
    public string Source { get; set; } = "";
    public List<string> Defense { get; set; } = new();
    public bool IsTest { get; set; }

    public string LevelFull => LevelInfo.FullName(Level);

    public string PubTimeText => PubTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    public string IssuerOrUnknown => string.IsNullOrWhiteSpace(Issuer) ? "气象台" : Issuer;

    public string MetaLine
    {
        get
        {
            var parts = new List<string> { "发布 " + PubTimeText };
            if (!string.IsNullOrWhiteSpace(Issuer)) parts.Add(Issuer);
            if (!string.IsNullOrWhiteSpace(Source)) parts.Add("来源：" + Source);
            return string.Join(" · ", parts);
        }
    }

    public string DefenseText => Defense.Count == 0 ? "" : "防御指南：" + string.Join("；", Defense);
}

internal sealed class FetchResult
{
    public bool Success { get; set; }
    public string Source { get; set; } = "";
    public List<WeatherAlert> Alerts { get; set; } = new();
    public string Error { get; set; } = "";
    public DateTimeOffset FetchedAt { get; set; } = DateTimeOffset.Now;
}