using System.IO.Pipes;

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
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    private System.Windows.Forms.Timer? _exitTimer;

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
        _quake = new QuakeMonitor(Post, () => _config, () => _location, _toast, RaiseState);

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
    }

    private void OnTick()
    {
        if (_opt.NoFetch || _opt.IsTestMode) return;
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

        Log.Info($"应用设置：辖区={_location.Label}，小窗时长={_config.BannerSeconds}s，刷新={_config.PollSeconds}s，数据源={_config.SourceMode}，通知={_config.ToastEnabled}，声音={_config.SoundEnabled}，自启={_config.AutoStart}；地震={_config.QuakeEnabled}，全屏阈值={_config.QuakeLocalIntensity:0.0}度，通知震级=M{_config.QuakeNotifyMagnitude:0.0}，全屏时长={_config.QuakeFullscreenSeconds}s");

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