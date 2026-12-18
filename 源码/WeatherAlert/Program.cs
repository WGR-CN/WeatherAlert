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

        int sqIdx = Array.IndexOf(args, "--selftest-quake");
        if (sqIdx >= 0)
        {
            string outFile = sqIdx + 1 < args.Length ? args[sqIdx + 1] : Path.Combine(Path.GetTempPath(), "quake_selftest.json");
            return RunSelftestQuake(outFile);
        }

        int suIdx = Array.IndexOf(args, "--selftest-unlock");
        if (suIdx >= 0)
        {
            string outFile = suIdx + 1 < args.Length ? args[suIdx + 1] : Path.Combine(Path.GetTempPath(), "unlock_selftest.json");
            return RunSelftestUnlock(outFile);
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
                case "--demo-quake":
                    opt.IsTestMode = true;
                    opt.NoFetch = true;
                    opt.Minimized = true;
                    opt.DemoQuakeLocal = true;
                    if (i + 1 < args.Length && string.Equals(args[i + 1], "remote", StringComparison.OrdinalIgnoreCase))
                    {
                        opt.DemoQuakeLocal = false;
                        opt.DemoQuakeRemote = true;
                        i++;
                    }
                    else if (i + 1 < args.Length && string.Equals(args[i + 1], "local", StringComparison.OrdinalIgnoreCase))
                    {
                        i++;
                    }
                    break;
                case "--demo-countdown":
                    if (i + 1 < args.Length && int.TryParse(args[i + 1], out var dc))
                    {
                        opt.DemoQuakeCountdown = dc;
                        i++;
                    }
                    break;
                case "--demo-quake-seconds":
                    if (i + 1 < args.Length && int.TryParse(args[i + 1], out var dqs))
                    {
                        opt.DemoQuakeSeconds = dqs;
                        i++;
                    }
                    break;
                case "--demo-exitcode":
                    if (i + 1 < args.Length)
                    {
                        opt.DemoQuakeExitCode = args[i + 1];
                        i++;
                    }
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

    private static int RunSelftestQuake(string outFile)
    {
        var options = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        try
        {
            var db = LocationDB.Load();
            var sel = db.DefaultSelection(AppConfig.DefaultLocationId);
            var eew = QuakeSources.FetchEewAsync().GetAwaiter().GetResult();
            var official = QuakeSources.FetchOfficialAsync().GetAwaiter().GetResult();

            QuakeEvent EnrichCopy(QuakeEvent e)
            {
                var c = e.Clone();
                QuakeMath.Enrich(c, sel.District.Lat, sel.District.Lon);
                return c;
            }
            object Summ(QuakeFetchResult r, int take) => new
            {
                r.Success,
                r.Source,
                r.Error,
                FetchedAt = r.FetchedAt.ToString("yyyy-MM-dd HH:mm:ss zzz"),
                Count = r.Events.Count,
                Latest = r.Events.OrderByDescending(e => e.OriginTime).Take(take).Select(e =>
                {
                    var c = EnrichCopy(e);
                    return new
                    {
                        c.Key,
                        c.Feed,
                        c.Place,
                        c.OriginTime,
                        c.ReportTime,
                        c.Lat,
                        c.Lon,
                        c.DepthKm,
                        c.Magnitude,
                        c.ReportNum,
                        c.IsCancel,
                        Domestic = QuakeSources.IsDomestic(c.Place),
                        c.DistanceKm,
                        c.LocalIntensity,
                        SArrival = c.SArrival,
                        CountdownSec = QuakeMath.CeilSeconds(c.CountdownNow),
                    };
                }).ToList(),
            };

            var result = new
            {
                time = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"),
                location = new { sel.Label, sel.District.Lat, sel.District.Lon },
                eew = Summ(eew, 3),
                official = Summ(official, 8),
                math = new
                {
                    formula = "I = (0.24 + 1.29M) - 3.49*log10(1 + Rh/10); S = Rh/3.5 km/s",
                    m5_10km = Math.Round(QuakeMath.EstimateIntensity(5.0, 10), 2),
                    m6_10km = Math.Round(QuakeMath.EstimateIntensity(6.0, 10), 2),
                    m6_50km = Math.Round(QuakeMath.EstimateIntensity(6.0, 50), 2),
                    s_50km_sec = Math.Round(50 / QuakeMath.SWaveSpeedKmPerSec, 2),
                },
            };
            File.WriteAllText(outFile, JsonSerializer.Serialize(result, options), new UTF8Encoding(false));
            Log.Info($"地震自检完成：eew={eew.Success}({eew.Events.Count}) official={official.Success}({official.Events.Count})");
            return eew.Success && official.Success ? 0 : 2;
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(outFile, ex.ToString(), new UTF8Encoding(false)); } catch { }
            return 3;
        }
    }

    private static int RunSelftestUnlock(string outFile)
    {
        var options = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        try
        {
            // 1) 6 位退出码归一化
            var badCfg = new AppConfig { QuakeExitCode = "1234" };
            badCfg.Normalize();
            var fourCfg = new AppConfig { QuakeExitCode = "12345" };
            fourCfg.Normalize();
            var okCfg = new AppConfig { QuakeExitCode = "654321" };
            okCfg.Normalize();

            // 2) 端到端加密往返 / 篡改 / 错密钥
            string key1 = RemoteCrypto.GeneratePairKey();
            string key2 = RemoteCrypto.GeneratePairKey();
            string norm = RemoteCrypto.NormalizePairKey(RemoteCrypto.FormatPairKey(key1));
            var k1 = RemoteCrypto.Derive(key1);
            var k2 = RemoteCrypto.Derive(key2);
            string plain = "{\"type\":\"unlock\",\"code\":\"654321\",\"中文\":\"测试\"}";
            string enc = RemoteCrypto.Encrypt(k1.EncKey, RemoteCrypto.AadCmd, plain);
            string? dec = RemoteCrypto.TryDecrypt(k1.EncKey, RemoteCrypto.AadCmd, Encoding.ASCII.GetBytes(enc));
            string? wrongKey = RemoteCrypto.TryDecrypt(k2.EncKey, RemoteCrypto.AadCmd, Encoding.ASCII.GetBytes(enc));
            string? wrongAad = RemoteCrypto.TryDecrypt(k1.EncKey, RemoteCrypto.AadState, Encoding.ASCII.GetBytes(enc));
            byte[] tampered = Convert.FromBase64String(enc);
            tampered[tampered.Length - 1] ^= 0x5A;
            string? tamper = RemoteCrypto.TryDecrypt(k1.EncKey, RemoteCrypto.AadCmd, Encoding.ASCII.GetBytes(Convert.ToBase64String(tampered)));

            // 3) 全屏窗口远程/键盘退出码校验（不显示窗口，仅构造对象测试逻辑）
            var db = LocationDB.Load();
            var sel = db.DefaultSelection(AppConfig.DefaultLocationId);
            var now = DateTimeOffset.Now;
            var ev = new QuakeEvent
            {
                Key = "selftest-unlock",
                EventId = "TEST",
                Feed = "test",
                Source = "模拟数据（测试）",
                Place = "离线解锁自检（不显示窗口）",
                OriginTime = now,
                ReportTime = now,
                Lat = sel.District.Lat,
                Lon = sel.District.Lon,
                DepthKm = 10,
                Magnitude = 6.0,
                ReportNum = 1,
                IsTest = true,
            };
            QuakeMath.Enrich(ev, sel.District.Lat, sel.District.Lon);
            bool wrongCodeRejected;
            bool rightCodeAccepted;
            bool wasUnlocked;
            string wrongMsg, rightMsg;
            using (var form = new QuakeAlertForm(ev, 30, "654321", false))
            {
                wrongCodeRejected = !form.TryUnlockByCode("000000", out wrongMsg);
                rightCodeAccepted = form.TryUnlockByCode("654321", out rightMsg);
                wasUnlocked = form.WasUnlockedByCode;
            }

            var result = new
            {
                time = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"),
                exitCodeNormalize = new { input4 = badCfg.QuakeExitCode == "123456", input5 = fourCfg.QuakeExitCode == "123456", valid6 = okCfg.QuakeExitCode == "654321" },
                crypto = new
                {
                    pairKeyLength = key1.Length,
                    normalizeOk = norm.Length == 20,
                    roundTripOk = dec == plain,
                    wrongKeyRejected = wrongKey == null,
                    wrongAadRejected = wrongAad == null,
                    tamperRejected = tamper == null,
                    channel = k1.ChannelId,
                },
                unlock = new { wrongCodeRejected, rightCodeAccepted, wasUnlocked, wrongMsg, rightMsg },
                pass = badCfg.QuakeExitCode == "123456" && fourCfg.QuakeExitCode == "123456" && okCfg.QuakeExitCode == "654321"
                       && norm.Length == 20 && dec == plain && wrongKey == null && wrongAad == null && tamper == null
                       && wrongCodeRejected && rightCodeAccepted && wasUnlocked,
            };
            File.WriteAllText(outFile, JsonSerializer.Serialize(result, options), new UTF8Encoding(false));
            Log.Info("远程解锁自检完成：pass=" + result.pass);
            return result.pass ? 0 : 2;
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