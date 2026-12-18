using System.IO.Pipes;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WeatherAlert;

internal sealed class AppSnapshot
{
    public LocationSelection Location { get; init; } = null!;
    public string LocationLabel { get; init; } = "";
    public IReadOnlyList<WeatherAlert> Alerts { get; init; } = Array.Empty<WeatherAlert>();
    public string Source { get; init; } = "";
    public bool HasError { get; init; }
    public string Error { get; init; } = "";
    public bool IsFetching { get; init; }
    public DateTimeOffset? LastSuccess { get; init; }
    public DateTimeOffset NextFetchAt { get; init; }
    public AppConfig Config { get; init; } = null!;
    public bool NoFetch { get; init; }
    public QuakeMonitorSnapshot Quake { get; init; } = new();
}

internal sealed class LaunchOptions
{
    public bool Minimized;
    public string? OpenAlertId;
    public bool DemoBanner;
    public AlertLevel DemoLevel = AlertLevel.Orange;
    public int? DemoSeconds;
    public bool DemoToast;
    public int? ExitAfterSeconds;
    public bool NoFetch;
    public bool IsTestMode;
    public bool ShowSettings;
    public bool DemoQuakeLocal;
    public bool DemoQuakeRemote;
    public int DemoQuakeCountdown = 15;
    public int? DemoQuakeSeconds;
    public string? DemoQuakeExitCode;
}

internal sealed class TrayAppContext : ApplicationContext
{
    public const string PipeName = "WeatherAlert_Pipe_v1";

    private readonly LocationDB _db;
    private readonly LaunchOptions _opt;
    private bool _pendingShowSettings;
    private AppConfig _config;
    private LocationSelection _location;

    private readonly Control _marshal = new();
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _miStatus = new() { Enabled = false };
    private readonly ToolStripMenuItem _miOpen = new("打开主界面");
    private readonly ToolStripMenuItem _miRefresh = new("立即刷新");
    private readonly ToolStripMenuItem _miSettings = new("设置…");
    private readonly ToolStripMenuItem _miExit = new("退出");
    private readonly BannerManager _banners;
    private readonly ToastService _toast;
    private readonly QuakeMonitor _quake;
    private readonly RemoteControlService _remote;
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    private System.Windows.Forms.Timer? _exitTimer;
    private int _remoteUnlockFails;
    private DateTimeOffset _remoteUnlockLockUntil = DateTimeOffset.MinValue;
    private static readonly JsonSerializerOptions RemoteJsonOpts = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly CancellationTokenSource _cts = new();
    private CancellationTokenSource? _fetchCts;
    private int _fetchGen;
    private readonly List<WeatherAlert> _alerts = new();
    private string _source = "";
    private bool _hasError;
    private string _error = "";
    private bool _isFetching;
    private DateTimeOffset? _lastSuccess;
    private DateTimeOffset _nextFetchAt = DateTimeOffset.MinValue;
    private MainForm? _main;
    private bool _reallyExit;

    public event Action? StateChanged;

    public TrayAppContext(LaunchOptions opt)
    {
        _opt = opt;
        _pendingShowSettings = opt.ShowSettings;
        _db = LocationDB.Load();
        _config = SettingsStore.Load();
        _config.Normalize();
        SettingsStore.Save(_config); // 将新增的默认字段（如地震预警配置）写回配置文件
        _location = _db.DefaultSelection(_config.LocationId);
        if (_location.District.Id != _config.LocationId)
        {
            _config.LocationId = _location.District.Id;
            SettingsStore.Save(_config);
        }

        _ = _marshal.Handle; // 确保用于跨线程调度的句柄已创建

        _banners = new BannerManager
        {
            DurationSeconds = _config.BannerSeconds,
            SoundEnabled = _config.SoundEnabled,
            Dispatcher = Post,
        };
        _banners.DetailsRequested += alert => Post(() => ShowMain(alert.Id, true));

        _toast = new ToastService((title, text) => Post(() =>
        {
            try { _tray!.ShowBalloonTip(5000, title, text, ToolTipIcon.Warning); } catch { }
        }));
        _quake = new QuakeMonitor(Post, () => _config, () => _location, _toast, RaiseState, OnQuakeNotifyForRemote);
        _quake.FullscreenEnded += OnFullscreenEndedForRemote;
        _remote = new RemoteControlService(OnRemoteCommand);

        // 托盘菜单
        _menu = new ContextMenuStrip();
        _miStatus.Font = new Font(_menu.Font, FontStyle.Bold);
        _miOpen.Font = new Font(_menu.Font, FontStyle.Bold);
        _miOpen.Click += (_, _) => Post(() => ShowMain(null, true));
        _miRefresh.Click += (_, _) => Post(() => RefreshNow(true));
        _miSettings.Click += (_, _) => Post(() => OpenSettings(MainWindowOrNull));
        _miExit.Click += (_, _) => Post(ExitApplication);
        _menu.Items.AddRange(new ToolStripItem[]
        {
            _miStatus,
            new ToolStripSeparator(),
            _miOpen,
            _miRefresh,
            _miSettings,
            new ToolStripSeparator(),
            _miExit,
        });

        _tray = new NotifyIcon
        {
            Icon = AppIcon.Load(),
            Text = "天气预警",
            Visible = true,
            ContextMenuStrip = _menu,
        };
        _tray.DoubleClick += (_, _) => Post(() => ShowMain(null, true));
        _tray.BalloonTipClicked += (_, _) => Post(() => ShowMain(null, true));

        // 启动时同步开机自启项（非测试模式）
        if (!_opt.IsTestMode)
        {
            AutoStart.Apply(_config.AutoStart);
            try { ToastService.EnsureIntegration(Environment.ProcessPath ?? Application.ExecutablePath); }
            catch (Exception ex) { Log.Warn("初始化 Windows 通知集成失败：" + ex.Message); }
        }

        _tick.Tick += (_, _) => OnTick();
        _tick.Start();

        if (_opt.ExitAfterSeconds is int sec)
        {
            _exitTimer = new System.Windows.Forms.Timer { Interval = Math.Max(1, sec) * 1000 };
            _exitTimer.Tick += (_, _) =>
            {
                _exitTimer?.Stop();
                ExitApplication();
            };
            _exitTimer.Start();
        }

        Log.Info($"程序启动：辖区={_location.Label}，参数={(string.Join(" ", Environment.GetCommandLineArgs().Skip(1)))}");

        UpdateTray();
        StartPipeServer();

        if (_opt.DemoBanner)
        {
            int duration = _opt.DemoSeconds ?? _config.BannerSeconds;
            var demo = MakeDemoAlert(_opt.DemoLevel);
            Post(() => _banners.Enqueue(demo, duration));
        }
        else if (_opt.DemoToast)
        {
            var demo = MakeDemoAlert(_opt.DemoLevel);
            Post(() => _toast.Show(demo, silent: false));
        }
        else if (_opt.DemoQuakeLocal)
        {
            Post(() => _quake.TestLocal(_opt.DemoQuakeCountdown,
                _opt.DemoQuakeExitCode ?? _config.QuakeExitCode, _config.QuakeSound, _opt.DemoQuakeSeconds));
        }
        else if (_opt.DemoQuakeRemote)
        {
            Post(() => _quake.TestRemote());
        }

        if (!_opt.NoFetch && !_opt.IsTestMode)
        {
            _nextFetchAt = DateTimeOffset.Now;
            FetchNow(false);
            _quake.Start();
        }

        if (!_opt.IsTestMode)
        {
            UpdateRemoteState();
            _remote.OnConfigApplied(_config);
            _remote.Start();
        }

        if (!_opt.Minimized && !_opt.IsTestMode)
        {
            ShowMain(_opt.OpenAlertId, true);
        }
    }

    private IWin32Window? MainWindowOrNull => _main is { IsDisposed: false, Visible: true } ? _main : null;

    public AppSnapshot GetSnapshot() => new()
    {
        Location = _location,
        LocationLabel = _location.Label,
        Alerts = _alerts.ToList(),
        Source = _source,
        HasError = _hasError,
        Error = _error,
        IsFetching = _isFetching,
        LastSuccess = _lastSuccess,
        NextFetchAt = _nextFetchAt,
        Config = _config,
        NoFetch = _opt.NoFetch || _opt.IsTestMode,
        Quake = _quake.GetSnapshot(),
    };

    private void Post(Action action)
    {
        try
        {
            if (_marshal.IsDisposed) return;
            if (_marshal.InvokeRequired) _marshal.BeginInvoke(action);
            else action();
        }
        catch (Exception ex)
        {
            Log.Error("UI 调度失败", ex);
        }
    }

    private void RaiseState()
    {
        try { StateChanged?.Invoke(); } catch (Exception ex) { Log.Error("刷新界面失败", ex); }
        UpdateRemoteState();
    }

    private void OnTick()
    {
        if (_opt.IsTestMode) return;
        UpdateRemoteState();
        if (_opt.NoFetch) return;
        if (!_isFetching && DateTimeOffset.Now >= _nextFetchAt)
        {
            FetchNow(false);
        }
    }

    public void RefreshNow(bool manual)
    {
        if (_isFetching) return;
        if (manual) Log.Info("用户手动刷新");
        FetchNow(manual);
    }

    private void FetchNow(bool manual)
    {
        if (_isFetching) return;
        _isFetching = true;
        try { _fetchCts?.Dispose(); } catch { }
        _fetchCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        var ct = _fetchCts.Token;
        int gen = ++_fetchGen;
        var sel = _location;
        var mode = _config.SourceMode;
        RaiseState();

        _ = Task.Run(async () =>
        {
            FetchResult res;
            try { res = await AlertSources.FetchAsync(mode, sel, ct); }
            catch (Exception ex) { res = new FetchResult { Success = false, Error = ex.Message }; }
            Post(() => OnFetchCompleted(gen, res));
        });
    }

    private void OnFetchCompleted(int gen, FetchResult res)
    {
        if (gen != _fetchGen) return;
        _isFetching = false;

        if (res.Success)
        {
            _alerts.Clear();
            _alerts.AddRange(res.Alerts);
            _source = res.Source;
            _hasError = false;
            _error = "";
            _lastSuccess = res.FetchedAt;
            _nextFetchAt = DateTimeOffset.Now.AddSeconds(_config.PollSeconds);
            Log.Info($"刷新成功[{res.Source}] {_location.Label}：{res.Alerts.Count} 条预警" +
                     (res.Alerts.Count > 0 ? " -> " + string.Join(" / ", res.Alerts.Select(a => $"{a.Title}({a.Level})")) : ""));
            ProcessNewAlerts(res.Alerts);
        }
        else
        {
            _hasError = true;
            _error = res.Error;
            _nextFetchAt = DateTimeOffset.Now.AddSeconds(60);
            Log.Warn($"刷新失败：{res.Error}");
        }

        UpdateTray();
        RaiseState();
    }

    private void ProcessNewAlerts(List<WeatherAlert> alerts)
    {
        var known = new HashSet<string>(_config.Notified.Select(n => n.Id), StringComparer.Ordinal);
        var fresh = alerts.Where(a => !known.Contains(a.Id))
            .OrderByDescending(a => a.Level).ThenByDescending(a => a.PubTime).ToList();
        if (fresh.Count == 0) return;

        foreach (var a in fresh)
        {
            _config.Notified.Add(new NotifiedItem { Id = a.Id, Time = DateTimeOffset.Now, Title = a.Title });
        }
        _config.Normalize();
        SettingsStore.Save(_config);

        foreach (var a in fresh)
        {
            Log.Info($"发现新预警：{a.Title}（{a.Level}，{a.Source}）");
            NotifyAlert(a);
        }
    }

    private void NotifyAlert(WeatherAlert alert)
    {
        if (_config.ToastEnabled)
        {
            bool silent = alert.Level >= AlertLevel.Orange && _config.SoundEnabled;
            _toast.Show(alert, silent);
        }
        if (alert.Level >= AlertLevel.Orange)
        {
            _banners.Enqueue(alert);
        }
        SendRemoteWeatherEvent(alert);
    }

    private WeatherAlert MakeDemoAlert(AlertLevel level)
    {
        string type = level switch
        {
            AlertLevel.Blue => "雷雨大风",
            AlertLevel.Yellow => "大雾",
            AlertLevel.Orange => "暴雨",
            _ => "暴雨",
        };
        string shortName = _location.District.Short;
        return new WeatherAlert
        {
            Id = "test-" + Guid.NewGuid().ToString("N"),
            Title = $"【测试】{shortName}{type}{LevelInfo.FullName(level)}",
            Type = type,
            Level = level,
            PubTime = DateTimeOffset.Now,
            Detail = $"这是一条{LevelInfo.FullName(level)}测试信息，用于预览通知样式与显示时长。实际预警信息请以小米天气 / 官方气象局发布为准。",
            Issuer = "天气预警（测试）",
            Source = "测试数据",
            IsTest = true,
            Defense = new List<string> { "此条为测试内容，无需采取任何防护措施" },
        };
    }

    /// <summary>设置窗口中的“测试推送效果”按钮：真实走一遍通知路径。</summary>
    public void TestAlert(AlertLevel level, int seconds)
    {
        var demo = MakeDemoAlert(level);
        Log.Info($"测试推送：{demo.Title}，小窗时长 {(level >= AlertLevel.Orange ? seconds : 0)} 秒");
        if (_config.ToastEnabled || level < AlertLevel.Orange)
            _toast.Show(demo, silent: false);
        if (level >= AlertLevel.Orange)
            _banners.Enqueue(demo, Math.Clamp(seconds, 1, 600));
    }

    public void TestQuakeLocal(int countdownSeconds, string exitCode, bool soundEnabled)
        => _quake.TestLocal(countdownSeconds, exitCode, soundEnabled);

        public void TestQuakeRemote() => _quake.TestRemote();

        public void OpenSettings(IWin32Window? owner)
    {
        try
        {
            using var dlg = new SettingsForm(this, _db, _config.Clone(), _location);
            DialogResult result = owner != null ? dlg.ShowDialog(owner) : dlg.ShowDialog();
            if (result == DialogResult.OK && dlg.ResultConfig != null && dlg.ResultSelection != null)
            {
                ApplyConfig(dlg.ResultConfig, dlg.ResultSelection);
            }
        }
        catch (Exception ex)
        {
            Log.Error("打开设置窗口失败", ex);
            MessageBox.Show("打开设置窗口失败：" + ex.Message, "天气预警", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    public void ApplyConfig(AppConfig newCfg, LocationSelection newSel)
    {
        bool locationChanged = newSel.District.Id != _location.District.Id;
        bool pollChanged = newCfg.PollSeconds != _config.PollSeconds;
        bool sourceChanged = newCfg.SourceMode != _config.SourceMode;

        // 保留内部状态字段，避免设置窗口覆盖
        newCfg.Notified = _config.Notified;
        newCfg.QuakeNotified = _config.QuakeNotified;
        newCfg.CloseHintShown = _config.CloseHintShown;
        newCfg.ToastHintShown = _config.ToastHintShown;
        newCfg.LocationId = newSel.District.Id;
        newCfg.Normalize();

        _config = newCfg;
        _location = newSel;
        SettingsStore.Save(_config);
        AutoStart.Apply(_config.AutoStart);
        _banners.DurationSeconds = _config.BannerSeconds;
        _banners.SoundEnabled = _config.SoundEnabled;
        _quake.OnConfigApplied(locationChanged);
        _remote.OnConfigApplied(_config);

        Log.Info($"应用设置：辖区={_location.Label}，小窗时长={_config.BannerSeconds}s，刷新={_config.PollSeconds}s，数据源={_config.SourceMode}，通知={_config.ToastEnabled}，声音={_config.SoundEnabled}，自启={_config.AutoStart}；地震={_config.QuakeEnabled}，全屏阈值={_config.QuakeLocalIntensity:0.0}度，通知震级=M{_config.QuakeNotifyMagnitude:0.0}，全屏时长={_config.QuakeFullscreenSeconds}s，远程控制={_config.RemoteEnabled}");

        if (locationChanged)
        {
            _alerts.Clear();
            _source = "";
            _hasError = false;
            _error = "";
            _lastSuccess = null;
            CancelCurrentFetch();
        }

        if (locationChanged || pollChanged || sourceChanged)
        {
            _nextFetchAt = DateTimeOffset.Now;
            FetchNow(false);
        }

        UpdateTray();
        RaiseState();
    }

    private void CancelCurrentFetch()
    {
        try { _fetchCts?.Cancel(); } catch { }
        _fetchGen++;
        _isFetching = false;
    }

    private void UpdateTray()
    {
        try
        {
            string status;
            if (_opt.NoFetch || _opt.IsTestMode) status = "演示模式";
            else if (_isFetching && _lastSuccess == null) status = "正在获取…";
            else if (_hasError) status = "获取失败";
            else if (_alerts.Count == 0) status = "暂无预警";
            else
            {
                var top = _alerts.Max(a => a.Level);
                status = $"{LevelInfo.FullName(top)}·共{_alerts.Count}条";
            }

            _miStatus.Text = $"天气预警 · {_location.District.Short} · {status}";
            _miRefresh.Enabled = !_isFetching && !_opt.NoFetch && !_opt.IsTestMode;
            _miRefresh.Text = _isFetching ? "正在刷新…" : "立即刷新";

            string tip = $"天气预警\n{_location.Label}\n{status}";
            if (tip.Length > 60) tip = tip[..59] + "…";
            _tray.Text = tip;
        }
        catch (Exception ex)
        {
            Log.Warn("更新托盘失败：" + ex.Message);
        }
    }

    public void ShowMain(string? alertId = null, bool activate = true)
    {
        if (_opt.IsTestMode) return;
        if (_main == null || _main.IsDisposed)
        {
            _main = new MainForm(this);
            _main.Shown += (_, _) =>
            {
                if (_pendingShowSettings)
                {
                    _pendingShowSettings = false;
                    try { _main?.BeginInvoke(new Action(() => OpenSettings(_main))); } catch { /* ignore */ }
                }
            };
        }
        if (!_main.Visible) _main.Show();
        if (activate)
        {
            if (_main.WindowState == FormWindowState.Minimized) _main.WindowState = FormWindowState.Normal;
            _main.Activate();
            _main.BringToFront();
        }
        if (!string.IsNullOrEmpty(alertId)) _main.HighlightAlert(alertId);
        _main.RefreshView();
    }

    public void OnMainHidden()
    {
        if (_config.CloseHintShown) return;
        _config.CloseHintShown = true;
        SettingsStore.Save(_config);
        try
        {
            _tray.ShowBalloonTip(3000, "天气预警仍在后台运行",
                "主界面已隐藏到托盘，程序会继续监控辖区预警。右键托盘图标可选择“退出”。", ToolTipIcon.Info);
        }
        catch { /* ignore */ }
    }

    public void ExitApplication()
    {
        if (_reallyExit) return;
        _reallyExit = true;
        Log.Info("程序退出");
        try { _cts.Cancel(); } catch { }
        try { _exitTimer?.Stop(); _exitTimer?.Dispose(); } catch { }
        try { _tick.Stop(); _tick.Dispose(); } catch { }
        try { _banners.Dispose(); } catch { }
        try { _remote.Dispose(); } catch { }
        try { _quake.Dispose(); } catch { }
        try
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        catch { }
        try
        {
            if (_main != null && !_main.IsDisposed)
            {
                _main.AllowCloseNow();
                _main.Close();
                _main.Dispose();
            }
        }
        catch { }
        try { _cts.Dispose(); } catch { }
        try { if (!_marshal.IsDisposed) _marshal.Dispose(); } catch { }
        ExitThread();
    }

    // ------------------------------------------------------------------
    // 手机远程控制：状态快照、事件推送、指令处理
    // ------------------------------------------------------------------

    public string RemoteStatusText => _remote?.StatusText ?? "未启用";
    public bool RemoteConnected => _remote?.IsConnected ?? false;

    private void UpdateRemoteState()
    {
        try { _remote?.SetState(BuildRemoteStateJson()); }
        catch (Exception ex) { Log.Warn("生成远程状态失败：" + ex.Message); }
    }

    private string BuildRemoteStateJson()
    {
        var now = DateTimeOffset.Now;
        var qs = _quake.GetSnapshot();
        var full = _quake.GetFullscreenInfo();
        var top = _alerts.OrderByDescending(a => a.Level).FirstOrDefault();

        object? latestQuake = null;
        if (qs.Latest != null)
        {
            var q = qs.Latest;
            latestQuake = new
            {
                place = q.Place,
                magnitude = Math.Round(q.Magnitude, 1),
                magnitudeText = q.MagnitudeText,
                depthText = q.DepthText,
                distanceKm = Math.Round(q.DistanceKm, 1),
                localIntensity = Math.Round(q.LocalIntensity, 1),
                localIntensityRoman = q.LocalIntensityRoman,
                time = q.OriginTime.ToLocalTime().ToString("MM-dd HH:mm"),
                source = q.SourceText,
                isTest = q.IsTest,
            };
        }

        object fullscreen;
        if (full != null)
        {
            var ev = full.Event;
            int cd = QuakeMath.CeilSeconds(ev.CountdownNow);
            fullscreen = new
            {
                active = true,
                isTest = ev.IsTest,
                place = ev.Place,
                magnitude = Math.Round(ev.Magnitude, 1),
                magnitudeText = ev.MagnitudeText,
                depthText = ev.DepthText,
                distanceKm = Math.Round(ev.DistanceKm, 1),
                localIntensity = Math.Round(ev.LocalIntensity, 1),
                localIntensityRoman = ev.LocalIntensityRoman,
                countdownSeconds = cd,
                arrived = ev.CountdownNow <= TimeSpan.Zero,
                autoCloseRemainingSeconds = (int)Math.Ceiling(Math.Max(0, full.AutoCloseRemainingSeconds)),
                exitCodeLength = 6,
                source = ev.SourceText,
                originTime = ev.OriginTime.ToLocalTime().ToString("HH:mm:ss"),
            };
        }
        else
        {
            fullscreen = new { active = false };
        }

        var state = new
        {
            type = "state",
            v = 1,
            ts = now.ToUnixTimeMilliseconds(),
            pcVersion = "1.2.0",
            locationId = _config.LocationId,
            locationLabel = _location.Label,
            locationProvince = _location.Province.Name,
            locationCity = _location.City.Name,
            locationDistrict = _location.District.Name,
            settings = new
            {
                locationId = _config.LocationId,
                bannerSeconds = _config.BannerSeconds,
                pollSeconds = _config.PollSeconds,
                sourceMode = _config.SourceMode,
                toastEnabled = _config.ToastEnabled,
                soundEnabled = _config.SoundEnabled,
                autoStart = _config.AutoStart,
                quakeEnabled = _config.QuakeEnabled,
                quakeLocalIntensity = Math.Round(_config.QuakeLocalIntensity, 1),
                quakeNotifyMagnitude = Math.Round(_config.QuakeNotifyMagnitude, 1),
                quakeFullscreenSeconds = _config.QuakeFullscreenSeconds,
                quakeExitCodeSet = true,
                quakeExitCodeLength = 6,
                quakeSound = _config.QuakeSound,
                remoteEnabled = _config.RemoteEnabled,
            },
            weather = new
            {
                alertCount = _alerts.Count,
                headline = top?.Title ?? (_isFetching ? "正在获取…" : (_hasError ? "获取失败" : "暂无预警")),
                topLevel = top != null ? top.Level.ToString() : "None",
                source = _source,
                lastSuccess = _lastSuccess?.ToLocalTime().ToString("HH:mm") ?? "",
                hasError = _hasError,
                error = _error,
            },
            quake = new
            {
                enabled = qs.Enabled,
                eewOnline = qs.EewOnline,
                eewEverOk = qs.EewEverOk,
                officialOnline = qs.OfficialOnline,
                officialEverOk = qs.OfficialEverOk,
                localThreshold = Math.Round(qs.LocalThreshold, 1),
                latest = latestQuake,
            },
            fullscreen,
        };
        return JsonSerializer.Serialize(state, RemoteJsonOpts);
    }

    private void SendRemoteWeatherEvent(WeatherAlert alert)
    {
        try
        {
            var evt = new
            {
                type = "event",
                id = Guid.NewGuid().ToString("N"),
                ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                kind = "weather",
                level = alert.Level.ToString(),
                levelName = LevelInfo.FullName(alert.Level),
                title = alert.Title,
                body = alert.Detail,
                issuer = alert.IssuerOrUnknown,
                place = _location.Label,
                time = alert.PubTime.ToLocalTime().ToString("MM-dd HH:mm"),
                alertId = alert.Id,
                isTest = alert.IsTest,
            };
            _remote?.SendEvent(JsonSerializer.Serialize(evt, RemoteJsonOpts));
        }
        catch (Exception ex) { Log.Warn("推送天气事件到手机失败：" + ex.Message); }
    }

    private void OnQuakeNotifyForRemote(QuakeEvent ev, bool localStrong)
    {
        try
        {
            var copy = ev.Clone();
            QuakeMath.Enrich(copy, _location.District.Lat, _location.District.Lon);
            string prefix = copy.IsTest ? "【测试】" : (localStrong ? "【本辖区地震预警】" : "【地震预警】");
            string title = prefix + copy.Place + " " + copy.MagnitudeText;
            string body = localStrong
                ? $"{copy.OriginTime:HH:mm:ss} 发生 {copy.MagnitudeText} 地震（{copy.DepthText}），距你约 {copy.DistanceKm:0} km，预估本地烈度 {copy.LocalIntensity:0.0} 度。电脑已全屏霸屏预警，可在手机输入 6 位退出码提前解除。"
                : $"{copy.OriginTime:HH:mm:ss} 发生 {copy.MagnitudeText} 地震（{copy.DepthText}），距你约 {copy.DistanceKm:0} km，预估本地烈度 {copy.LocalIntensity:0.0} 度，未达本辖区全屏阈值，仅推送通知（不倒计时、不霸屏）。";
            var d = new Dictionary<string, object?>
            {
                ["type"] = "event",
                ["id"] = Guid.NewGuid().ToString("N"),
                ["ts"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ["kind"] = localStrong ? "quake_local" : "quake_remote",
                ["title"] = title,
                ["body"] = body,
                ["level"] = localStrong ? "Red" : "Orange",
                ["place"] = copy.Place,
                ["magnitude"] = Math.Round(copy.Magnitude, 1),
                ["magnitudeText"] = copy.MagnitudeText,
                ["depthText"] = copy.DepthText,
                ["distanceKm"] = Math.Round(copy.DistanceKm, 1),
                ["localIntensity"] = Math.Round(copy.LocalIntensity, 1),
                ["localIntensityRoman"] = copy.LocalIntensityRoman,
                ["isTest"] = copy.IsTest,
                ["source"] = copy.SourceText,
                ["originTime"] = copy.OriginTime.ToLocalTime().ToString("HH:mm:ss"),
            };
            // 仅本辖区全屏预警携带倒计时；其他辖区绝不带倒计时字段
            if (localStrong) d["countdownSeconds"] = QuakeMath.CeilSeconds(copy.CountdownNow);
            _remote?.SendEvent(JsonSerializer.Serialize(d, RemoteJsonOpts));
        }
        catch (Exception ex) { Log.Warn("推送地震事件到手机失败：" + ex.Message); }
    }

    private void OnFullscreenEndedForRemote(bool byCode)
    {
        try
        {
            var evt = new
            {
                type = "event",
                id = Guid.NewGuid().ToString("N"),
                ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                kind = "quake_end",
                level = "Green",
                title = "全屏预警已解除",
                body = byCode ? "电脑端全屏霸屏预警已通过退出码解除。" : "电脑端全屏霸屏预警已结束（自动结束、被撤销或被新预警替换）。",
            };
            _remote?.SendEvent(JsonSerializer.Serialize(evt, RemoteJsonOpts));
        }
        catch { /* ignore */ }
        UpdateRemoteState();
    }

    private void OnRemoteCommand(string plainJson) => Post(() => HandleRemoteCommand(plainJson));

    private void HandleRemoteCommand(string json)
    {
        string reqId = "";
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string type = root.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String ? typeEl.GetString() ?? "" : "";
            reqId = root.TryGetProperty("reqId", out var rqEl) && rqEl.ValueKind == JsonValueKind.String ? rqEl.GetString() ?? "" : "";

            switch (type)
            {
                case "hello":
                case "get_state":
                    UpdateRemoteState();
                    _remote?.SendReply(reqId, true, "已连接，电脑在线");
                    break;
                case "set":
                case "set_settings":
                    HandleRemoteSet(root, reqId);
                    break;
                case "locations":
                    HandleRemoteLocations(root, reqId);
                    break;
                case "unlock":
                    HandleRemoteUnlock(root, reqId);
                    break;
                case "test_fullscreen":
                    HandleRemoteTestFullscreen(root, reqId);
                    break;
                default:
                    _remote?.SendReply(reqId, false, "不支持的指令类型：" + type);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("处理手机远程指令失败：" + ex.Message);
            _remote?.SendReply(reqId, false, "电脑端处理指令失败：" + ex.Message);
        }
    }

    private void HandleRemoteLocations(JsonElement root, string reqId)
    {
        string scope = root.TryGetProperty("scope", out var scEl) && scEl.ValueKind == JsonValueKind.String ? (scEl.GetString() ?? "provinces") : "provinces";
        string province = root.TryGetProperty("province", out var pvEl) && pvEl.ValueKind == JsonValueKind.String ? (pvEl.GetString() ?? "") : "";
        string city = root.TryGetProperty("city", out var ctEl) && ctEl.ValueKind == JsonValueKind.String ? (ctEl.GetString() ?? "") : "";
        if (scope == "all")
        {
            var tree = _db.Provinces.Select(p => new
            {
                name = p.Name,
                cities = p.Cities.Select(c => new
                {
                    name = c.Name,
                    districts = c.Districts.Select(d => new { code = d.Id, name = d.Name }).ToList(),
                }).ToList(),
            }).ToList();
            var allMsg = new
            {
                type = "location_list",
                id = Guid.NewGuid().ToString("N"),
                ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                reqId,
                scope = "all",
                selectedId = _config.LocationId,
                provinces = tree,
            };
            _remote?.SendEvent(JsonSerializer.Serialize(allMsg, RemoteJsonOpts));
            return;
        }
        var items = new List<object>();
        if (scope == "provinces")
        {
            foreach (var p in _db.Provinces) items.Add(new { code = p.Name, name = p.Name });
        }
        else
        {
            var p = _db.Provinces.FirstOrDefault(x => x.Name == province);
            if (p == null)
            {
                _remote?.SendReply(reqId, false, "省份不存在：" + province);
                return;
            }
            if (scope == "cities")
            {
                foreach (var c in p.Cities) items.Add(new { code = c.Name, name = c.Name });
            }
            else if (scope == "districts")
            {
                var c = p.Cities.FirstOrDefault(x => x.Name == city);
                if (c == null)
                {
                    _remote?.SendReply(reqId, false, "城市不存在：" + city);
                    return;
                }
                foreach (var d in c.Districts) items.Add(new { code = d.Id, name = d.Name });
            }
            else
            {
                _remote?.SendReply(reqId, false, "不支持的地点列表范围：" + scope);
                return;
            }
        }
        var msg = new
        {
            type = "location_list",
            id = Guid.NewGuid().ToString("N"),
            ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            reqId,
            scope,
            province,
            city,
            selectedId = _config.LocationId,
            items,
        };
        _remote?.SendEvent(JsonSerializer.Serialize(msg, RemoteJsonOpts));
    }

    private void HandleRemoteUnlock(JsonElement root, string reqId)
    {
        var now = DateTimeOffset.Now;
        if (now < _remoteUnlockLockUntil)
        {
            int wait = Math.Max(1, (int)Math.Ceiling((_remoteUnlockLockUntil - now).TotalSeconds));
            _remote?.SendReply(reqId, false, $"退出码连续错误次数过多，请 {wait} 秒后再试");
            return;
        }
        string code = root.TryGetProperty("code", out var codeEl) && codeEl.ValueKind == JsonValueKind.String ? (codeEl.GetString() ?? "").Trim() : "";
        if (!_quake.HasActiveFullscreen)
        {
            _remote?.SendReply(reqId, false, "电脑当前没有正在进行的全屏预警");
            return;
        }
        bool ok = _quake.TryRemoteUnlock(code, out string msg);
        if (ok)
        {
            _remoteUnlockFails = 0;
            _remoteUnlockLockUntil = DateTimeOffset.MinValue;
            Log.Info("手机远程输入退出码成功，已解除全屏地震预警");
        }
        else
        {
            _remoteUnlockFails++;
            if (_remoteUnlockFails >= 5)
            {
                _remoteUnlockFails = 0;
                _remoteUnlockLockUntil = now.AddSeconds(60);
                msg += "；连续错误 5 次，已锁定 60 秒";
            }
            Log.Warn("手机远程解除失败：退出码错误");
        }
        UpdateRemoteState();
        _remote?.SendReply(reqId, ok, msg);
    }

    private void HandleRemoteTestFullscreen(JsonElement root, string reqId)
    {
        int countdown = 15, seconds = 30;
        if (root.TryGetProperty("countdownSeconds", out var cdEl) && cdEl.ValueKind == JsonValueKind.Number && cdEl.TryGetInt32(out var cd))
            countdown = Math.Clamp(cd, 3, 120);
        if (root.TryGetProperty("fullscreenSeconds", out var fsEl) && fsEl.ValueKind == JsonValueKind.Number && fsEl.TryGetInt32(out var fs))
            seconds = Math.Clamp(fs, 10, 120);
        _quake.TestLocal(countdown, _config.QuakeExitCode, _config.QuakeSound, seconds);
        Log.Info($"手机远程触发全屏测试：倒计时 {countdown}s，持续 {seconds}s");
        _remote?.SendReply(reqId, true, $"已触发电脑端全屏测试：倒计时 {countdown} 秒，{seconds} 秒后自动结束");
    }

    private void HandleRemoteSet(JsonElement root, string reqId)
    {
        if (!root.TryGetProperty("patch", out var patch) || patch.ValueKind != JsonValueKind.Object)
        {
            _remote?.SendReply(reqId, false, "缺少 patch 设置对象");
            return;
        }
        var newCfg = _config.Clone();
        var sel = _location;
        string? err = null;
        void Fail(string m) { if (err == null) err = m; }
        bool Has(string name, out JsonElement el) => patch.TryGetProperty(name, out el) && el.ValueKind != JsonValueKind.Null && el.ValueKind != JsonValueKind.Undefined;

        if (Has("locationId", out var elLocation))
        {
            if (elLocation.ValueKind != JsonValueKind.String) Fail("locationId 格式错误");
            else
            {
                var found = _db.Locate(elLocation.GetString() ?? "");
                if (found == null) Fail("辖区代码无效，请重新选择省 / 市 / 区县");
                else sel = found;
            }
        }
        if (Has("bannerSeconds", out var elBanner))
        {
            if (elBanner.ValueKind == JsonValueKind.Number && elBanner.TryGetInt32(out var v))
            {
                if (v < 3 || v > 600) Fail("预警小窗显示时长需在 3–600 秒之间");
                else newCfg.BannerSeconds = v;
            }
            else Fail("bannerSeconds 格式错误");
        }
        if (Has("pollSeconds", out var elPoll))
        {
            if (elPoll.ValueKind == JsonValueKind.Number && elPoll.TryGetInt32(out var v))
            {
                if (v != 60 && v != 180 && v != 300 && v != 600 && v != 900 && v != 1800) Fail("自动刷新间隔只能为 1 / 3 / 5 / 10 / 15 / 30 分钟");
                else newCfg.PollSeconds = v;
            }
            else Fail("pollSeconds 格式错误");
        }
        if (Has("sourceMode", out var elSource))
        {
            string sm = elSource.ValueKind == JsonValueKind.String ? elSource.GetString() ?? "" : "";
            if (sm != "auto" && sm != "xiaomi" && sm != "nmc") Fail("数据源模式无效");
            else newCfg.SourceMode = sm;
        }
        if (Has("toastEnabled", out var elToast))
        {
            if (elToast.ValueKind is JsonValueKind.True or JsonValueKind.False) newCfg.ToastEnabled = elToast.GetBoolean();
            else Fail("toastEnabled 格式错误");
        }
        if (Has("soundEnabled", out var elSound))
        {
            if (elSound.ValueKind is JsonValueKind.True or JsonValueKind.False) newCfg.SoundEnabled = elSound.GetBoolean();
            else Fail("soundEnabled 格式错误");
        }
        if (Has("autoStart", out var elAuto))
        {
            if (elAuto.ValueKind is JsonValueKind.True or JsonValueKind.False) newCfg.AutoStart = elAuto.GetBoolean();
            else Fail("autoStart 格式错误");
        }
        if (Has("quakeEnabled", out var elQe))
        {
            if (elQe.ValueKind is JsonValueKind.True or JsonValueKind.False) newCfg.QuakeEnabled = elQe.GetBoolean();
            else Fail("quakeEnabled 格式错误");
        }
        if (Has("quakeSound", out var elQs))
        {
            if (elQs.ValueKind is JsonValueKind.True or JsonValueKind.False) newCfg.QuakeSound = elQs.GetBoolean();
            else Fail("quakeSound 格式错误");
        }
        if (Has("quakeLocalIntensity", out var elQi))
        {
            if (elQi.ValueKind == JsonValueKind.Number && elQi.TryGetDouble(out var v) && double.IsFinite(v))
            {
                if (v < 3.0 || v > 12.0) Fail("触发全屏的预估本地烈度需在 3–12 度之间");
                else newCfg.QuakeLocalIntensity = Math.Round(v, 1);
            }
            else Fail("quakeLocalIntensity 格式错误");
        }
        if (Has("quakeNotifyMagnitude", out var elQm))
        {
            if (elQm.ValueKind == JsonValueKind.Number && elQm.TryGetDouble(out var v) && double.IsFinite(v))
            {
                if (v < 0.0 || v > 9.0) Fail("全国地震通知最低震级需在 0–9 级之间");
                else newCfg.QuakeNotifyMagnitude = Math.Round(v, 1);
            }
            else Fail("quakeNotifyMagnitude 格式错误");
        }
        if (Has("quakeFullscreenSeconds", out var elQf))
        {
            if (elQf.ValueKind == JsonValueKind.Number && elQf.TryGetInt32(out var v))
            {
                if (v < 10 || v > 1800) Fail("全屏预警持续时长需在 10–1800 秒之间");
                else newCfg.QuakeFullscreenSeconds = v;
            }
            else Fail("quakeFullscreenSeconds 格式错误");
        }
        if (Has("quakeExitCode", out var elCode))
        {
            if (elCode.ValueKind != JsonValueKind.String) Fail("quakeExitCode 格式错误");
            else
            {
                string code = (elCode.GetString() ?? "").Trim();
                if (code.Length > 0)
                {
                    if (code.Length != 6 || !code.All(char.IsAsciiDigit)) Fail("全屏应急退出码必须为 6 位数字");
                    else newCfg.QuakeExitCode = code;
                }
            }
        }

        if (err != null)
        {
            _remote?.SendReply(reqId, false, err);
            return;
        }
        newCfg.LocationId = sel.District.Id;
        ApplyConfig(newCfg, sel);
        UpdateRemoteState();
        _remote?.SendReply(reqId, true, $"设置已同步到电脑（辖区：{sel.Label}）");
    }

    // ------------------------------------------------------------------
    // 单实例消息管道（接收第二次启动 / Toast 点击传来的“打开主界面”请求）
    // ------------------------------------------------------------------

    private void StartPipeServer()
    {
        if (_opt.IsTestMode) return;
        _ = Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(_cts.Token);
                    using var reader = new StreamReader(server);
                    string? line = await reader.ReadLineAsync();
                    HandlePipeMessage(line ?? "");
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    if (_cts.IsCancellationRequested) break;
                    Log.Warn("管道服务异常：" + ex.Message);
                    try { await Task.Delay(500, _cts.Token); } catch { break; }
                }
            }
        });
    }

    private void HandlePipeMessage(string message)
    {
        string? alertId = null;
        if (message.StartsWith("SHOW|", StringComparison.Ordinal))
        {
            alertId = message.Length > 5 ? message[5..] : null;
        }
        Post(() => ShowMain(alertId, true));
    }
}