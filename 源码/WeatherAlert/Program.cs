using System.IO.Pipes;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WeatherAlert;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // 无界面自检模式：验证两路数据源与辖区过滤逻辑
        int stIdx = Array.IndexOf(args, "--selftest");
        if (stIdx >= 0)
        {
            string outFile = stIdx + 1 < args.Length ? args[stIdx + 1] : Path.Combine(Path.GetTempPath(), "weather_selftest.json");
            return RunSelfTest(outFile);
        }

        var opt = ParseArgs(args);

        // 单实例：第二次启动 / Toast 点击激活时，把“打开主界面”请求转给已运行的实例
        bool createdNew;
        using var mutex = new Mutex(true, @"Local\WeatherAlert_SingleInstance_v1", out createdNew);
        if (!createdNew && !opt.IsTestMode)
        {
            ForwardToExistingInstance(opt.OpenAlertId);
            return 0;
        }

        ApplicationConfiguration.Initialize();
        try
        {
            Application.SetDefaultFont(new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point));
        }
        catch { /* 使用系统默认字体 */ }

        using var context = new TrayAppContext(opt);
        Application.Run(context);
        return 0;
    }

    private static LaunchOptions ParseArgs(string[] args)
    {
        var opt = new LaunchOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            switch (a)
            {
                case "--minimized":
                    opt.Minimized = true;
                    break;
                case "--demo-banner":
                    opt.DemoBanner = true;
                    opt.IsTestMode = true;
                    opt.NoFetch = true;
                    opt.Minimized = true;
                    if (i + 1 < args.Length && TryParseLevel(args[i + 1], out var lv1))
                    {
                        opt.DemoLevel = lv1;
                        i++;
                    }
                    break;
                case "--demo-toast":
                    opt.DemoToast = true;
                    opt.IsTestMode = true;
                    opt.NoFetch = true;
                    opt.Minimized = true;
                    if (i + 1 < args.Length && TryParseLevel(args[i + 1], out var lv2))
                    {
                        opt.DemoLevel = lv2;
                        i++;
                    }
                    break;
                case "--demo-seconds":
                    if (i + 1 < args.Length && int.TryParse(args[i + 1], out var ds))
                    {
                        opt.DemoSeconds = ds;
                        i++;
                    }
                    break;
                case "--exit-after":
                    if (i + 1 < args.Length && int.TryParse(args[i + 1], out var ea))
                    {
                        opt.ExitAfterSeconds = ea;
                        i++;
                    }
                    break;
                case "--no-fetch":
                    opt.NoFetch = true;
                    break;
                case "--show-settings":
                    opt.ShowSettings = true;
                    break;
                default:
                    if (a.StartsWith(ToastService.ProtocolScheme + "://", StringComparison.OrdinalIgnoreCase))
                    {
                        opt.OpenAlertId = ExtractAlertId(a);
                    }
                    break;
            }
        }
        return opt;
    }

    private static bool TryParseLevel(string s, out AlertLevel level)
    {
        switch (s.Trim().ToLowerInvariant())
        {
            case "blue": case "蓝": case "蓝色": level = AlertLevel.Blue; return true;
            case "yellow": case "黄": case "黄色": level = AlertLevel.Yellow; return true;
            case "orange": case "橙": case "橙色": level = AlertLevel.Orange; return true;
            case "red": case "红": case "红色": level = AlertLevel.Red; return true;
            default: level = AlertLevel.Orange; return false;
        }
    }

    private static string? ExtractAlertId(string url)
    {
        int q = url.IndexOf('?');
        if (q < 0) return null;
        foreach (var part in url[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith("alert=", StringComparison.Ordinal))
                return Uri.UnescapeDataString(part[6..]);
        }
        return null;
    }

    private static void ForwardToExistingInstance(string? alertId)
    {
        string message = string.IsNullOrEmpty(alertId) ? "SHOW" : "SHOW|" + alertId;
        for (int attempt = 0; attempt < 12; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", TrayAppContext.PipeName, PipeDirection.Out);
                client.Connect(300);
                using var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
                writer.WriteLine(message);
                return;
            }
            catch
            {
                Thread.Sleep(180);
            }
        }
    }

    // ------------------------------------------------------------------

    private static int RunSelfTest(string outFile)
    {
        var options = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        try
        {
            var db = LocationDB.Load();
            var sel = db.DefaultSelection(AppConfig.DefaultLocationId);
            var xiaomi = AlertSources.FetchAsync("xiaomi", sel).GetAwaiter().GetResult();
            var nmc = AlertSources.FetchAsync("nmc", sel).GetAwaiter().GetResult();

            var selDaye = db.Locate("101200602")!; // 大冶市（县级市）
            var nmcDaye = AlertSources.FetchAsync("nmc", selDaye).GetAwaiter().GetResult();
            var selHuangshigang = db.Locate("101200607")!;
            var xiaomiHsg = AlertSources.FetchAsync("xiaomi", selHuangshigang).GetAwaiter().GetResult();

            var result = new
            {
                time = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"),
                defaultLocation = sel.Label,
                defaultDistrict = new { sel.District.Id, sel.District.Name, sel.District.Short, sel.District.Lat, sel.District.Lon, sel.District.Ad },
                xiaomi = Summarize(xiaomi),
                nmc = Summarize(nmc),
                nmcDaye = Summarize(nmcDaye),
                xiaomiHuangshigang = Summarize(xiaomiHsg),
            };
            File.WriteAllText(outFile, JsonSerializer.Serialize(result, options), new UTF8Encoding(false));
            Log.Info($"自检完成：xiaomi={xiaomi.Success}({xiaomi.Alerts.Count}) nmc={nmc.Success}({nmc.Alerts.Count}) nmcDaye={nmcDaye.Success}({nmcDaye.Alerts.Count})");
            return xiaomi.Success && nmc.Success ? 0 : 2;
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(outFile, ex.ToString(), new UTF8Encoding(false)); } catch { }
            return 3;
        }
    }

    private static object Summarize(FetchResult r) => new
    {
        r.Success,
        r.Source,
        r.Error,
        FetchedAt = r.FetchedAt.ToString("yyyy-MM-dd HH:mm:ss zzz"),
        Count = r.Alerts.Count,
        Alerts = r.Alerts.Select(a => new
        {
            a.Id,
            a.Title,
            a.Type,
            Level = a.Level.ToString(),
            PubTime = a.PubTime.ToString("yyyy-MM-dd HH:mm zzz"),
            a.Issuer,
            a.Source,
            a.Detail,
            a.Defense,
        }).ToList(),
    };
}