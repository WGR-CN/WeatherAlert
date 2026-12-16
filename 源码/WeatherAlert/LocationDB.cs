using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WeatherAlert;

internal sealed class LocationProvince
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("cities")] public List<LocationCity> Cities { get; set; } = new();
}

internal sealed class LocationCity
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("districts")] public List<LocationDistrict> Districts { get; set; } = new();
}

internal sealed class LocationDistrict
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("short")] public string Short { get; set; } = "";
    [JsonPropertyName("lat")] public double Lat { get; set; }
    [JsonPropertyName("lon")] public double Lon { get; set; }
    [JsonPropertyName("ad")] public string Ad { get; set; } = "";
}

internal sealed class LocationSelection
{
    public LocationProvince Province { get; init; } = null!;
    public LocationCity City { get; init; } = null!;
    public LocationDistrict District { get; init; } = null!;

    public string Label => DistrictLabel(Province, City, District);

    public static string DistrictLabel(LocationProvince p, LocationCity c, LocationDistrict d)
        => string.Equals(p.Name, c.Name, StringComparison.Ordinal) ? $"{p.Name} · {d.Name}" : $"{p.Name} · {c.Name} · {d.Name}";
}

internal sealed class LocationDB
{
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("provinces")] public List<LocationProvince> Provinces { get; set; } = new();

    private static LocationDB? _cached;

    public static LocationDB Load()
    {
        if (_cached != null) return _cached;
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream("WeatherAlert.locations.json")
            ?? throw new InvalidOperationException("缺少内置辖区数据 locations.json");
        var db = JsonSerializer.Deserialize<LocationDB>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("辖区数据解析失败");
        _cached = db;
        return db;
    }

    public LocationSelection? Locate(string districtId)
    {
        foreach (var p in Provinces)
        {
            foreach (var c in p.Cities)
            {
                foreach (var d in c.Districts)
                {
                    if (d.Id == districtId)
                        return new LocationSelection { Province = p, City = c, District = d };
                }
            }
        }
        return null;
    }

    public LocationSelection DefaultSelection(string districtId)
    {
        var sel = Locate(districtId) ?? Locate(AppConfig.DefaultLocationId) ?? First();
        return sel;
    }

    public LocationSelection First()
    {
        var p = Provinces[0];
        var c = p.Cities[0];
        return new LocationSelection { Province = p, City = c, District = c.Districts[0] };
    }
}