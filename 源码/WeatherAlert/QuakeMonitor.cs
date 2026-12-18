namespace WeatherAlert;

internal sealed class QuakeMonitorSnapshot
{
    public bool Enabled { get; init; }
    public bool EewOnline { get; init; }
    public bool EewEverOk { get; init; }
    public DateTimeOffset? EewLastOk { get; init; }
    public string EewError { get; init; } = "";
    public bool OfficialOnline { get; init; }
    public bool OfficialEverOk { get; init; }
    public DateTimeOffset? OfficialLastOk { get; init; }
    public string OfficialError { get; init; } = "";
    public QuakeEvent? Latest { get; init; }
    public string? AlertEventKey { get; init; }
    public bool AlertIsTest { get; init; }
    public double LocalThreshold { get; init; }
}

internal sealed class QuakeFullscreenInfo
{
    public QuakeEvent Event { get; init; } = null!;
    public DateTimeOffset EndAt { get; init; }
    public double AutoCloseRemainingSeconds { get; init; }
}

/// <summary>
/// 地震预警核心：2 秒轮询 EEW（CAPQHT 优先 / Wolfx 备用），60 秒轮询中国地震台网官方速报；
/// 全国地震按震级阈值推送系统通知；本辖区预估烈度达到阈值时弹出全屏霸屏闪红预警并显示 S 波倒计时。
/// 其他辖区只发通知，不倒计时、不霸屏。
/// </summary>
internal sealed class QuakeMonitor : IDisposable
{
    private const int EewIntervalMs = 2000;
    private const int EewFailRetryMs = 5000;
    private const int OfficialIntervalMs = 60000;
    private const int OfficialFailRetryMs = 30000;

    private readonly Action<Action> _post;
    private readonly Func<AppConfig> _cfg;
    private readonly Func<LocationSelection> _loc;
    private readonly ToastService _toast;
    private readonly Action _stateChanged;
    private readonly Action<QuakeEvent, bool>? _onNotify;

    /// <summary>全屏预警结束（true=通过退出码解除，false=到时自动结束 / 被撤销 / 被新预警替换）。</summary>
    public event Action<bool>? FullscreenEnded;

    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 400 };
    private readonly CancellationTokenSource _cts = new();
    private bool _started;
    private bool _disposed;

    private bool _eewBusy;
    private bool _officialBusy;
    private DateTimeOffset _nextEewAt = DateTimeOffset.MinValue;
    private DateTimeOffset _nextOfficialAt = DateTimeOffset.MinValue;

    private bool _eewFirstDone;
    private bool _officialFirstDone;
    private bool _eewOnline;
    private bool _officialOnline;
    private bool _eewEverOk;
    private bool _officialEverOk;
    private DateTimeOffset? _eewLastOk;
    private DateTimeOffset? _officialLastOk;
    private string _eewError = "";
    private string _officialError = "";

    private QuakeEvent? _latest;
    private QuakeAlertForm? _alertForm;
    private string? _alertEventKey;

    private readonly HashSet<string> _known = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EewState> _eewStates = new(StringComparer.Ordinal);
    private readonly List<HistoryPoint> _eewHistory = new();
    private readonly List<HistoryPoint> _officialHandled = new();
    private readonly HashSet<string> _knownOfficial = new(StringComparer.Ordinal);

    private sealed class EewState
    {
        public int ReportNum;
        public bool Notified;
        public bool LocalTriggered;
        public bool CancelHandled;
    }

    private sealed class HistoryPoint
    {
        public DateTimeOffset Origin;
        public double Lat;
        public double Lon;
    }

    public QuakeMonitor(Action<Action> post, Func<AppConfig> cfg, Func<LocationSelection> loc, ToastService toast, Action stateChanged,
        Action<QuakeEvent, bool>? onNotify = null)
    {
        _post = post;
        _cfg = cfg;
        _loc = loc;
        _toast = toast;
        _stateChanged = stateChanged;
        _onNotify = onNotify;
        foreach (var n in cfg().QuakeNotified) _known.Add(n.Id);
        _timer.Tick += (_, _) => OnTimer();
    }

    public void Start()
    {
        if (_started || _disposed) return;
        _started = true;
        _nextEewAt = DateTimeOffset.Now;
        _nextOfficialAt = DateTimeOffset.Now;
        _timer.Start();
        Log.Info("地震预警模块已启动：EEW 轮询 2s，官方速报轮询 60s");
    }

    public void OnConfigApplied(bool locationChanged)
    {
        if (_disposed) return;
        foreach (var n in _cfg().QuakeNotified) _known.Add(n.Id);
        if (locationChanged && _latest != null)
        {
            var d = _loc().District;
            QuakeMath.Enrich(_latest, d.Lat, d.Lon);
        }
        RaiseState();
    }

    public QuakeMonitorSnapshot GetSnapshot()
    {
        var cfg = _cfg();
        QuakeEvent? latest = null;
        if (_latest != null)
        {
            var d = _loc().District;
            QuakeMath.Enrich(_latest, d.Lat, d.Lon);
            latest = _latest.Clone();
        }
        return new QuakeMonitorSnapshot
        {
            Enabled = cfg.QuakeEnabled,
            EewOnline = _eewOnline,
            EewEverOk = _eewEverOk,
            EewLastOk = _eewLastOk,
            EewError = _eewError,
            OfficialOnline = _officialOnline,
            OfficialEverOk = _officialEverOk,
            OfficialLastOk = _officialLastOk,
            OfficialError = _officialError,
            Latest = latest,
            AlertEventKey = _alertEventKey,
            AlertIsTest = _alertForm != null && _alertForm.IsTest,
            LocalThreshold = cfg.QuakeLocalIntensity,
        };
    }

    public bool HasActiveFullscreen => _alertForm != null && !_alertForm.IsDisposed;

    /// <summary>当前全屏霸屏预警快照（无全屏时返回 null）。必须在 UI 线程调用。</summary>
    public QuakeFullscreenInfo? GetFullscreenInfo()
    {
        var form = _alertForm;
        if (form == null || form.IsDisposed) return null;
        var ev = form.CurrentEvent.Clone();
        var d = _loc().District;
        QuakeMath.Enrich(ev, d.Lat, d.Lon);
        return new QuakeFullscreenInfo
        {
            Event = ev,
            EndAt = form.EndAt,
            AutoCloseRemainingSeconds = Math.Max(0, (form.EndAt - DateTimeOffset.Now).TotalSeconds),
        };
    }

    /// <summary>手机远程解除：校验 6 位退出码（必须在 UI 线程调用）。</summary>
    public bool TryRemoteUnlock(string code, out string message)
    {
        var form = _alertForm;
        if (form == null || form.IsDisposed)
        {
            message = "当前没有正在进行的全屏预警";
            return false;
        }
        bool ok = form.TryUnlockByCode(code, out message);
        if (ok) RaiseState();
        return ok;
    }

    private void NotifyRemote(QuakeEvent ev, bool localStrong)
    {
        try { _onNotify?.Invoke(ev, localStrong); } catch { /* ignore */ }
    }

    private void RaiseState()
    {
        try { _stateChanged(); } catch { /* ignore */ }
    }

    // ------------------------------------------------------------------
    // 定时轮询
    // ------------------------------------------------------------------

    private void OnTimer()
    {
        if (_disposed) return;
        var cfg = _cfg();
        if (!cfg.QuakeEnabled) return;
        var now = DateTimeOffset.Now;

        if (!_eewBusy && now >= _nextEewAt)
        {
            _eewBusy = true;
            _ = Task.Run(async () =>
            {
                QuakeFetchResult res;
                try { res = await QuakeSources.FetchEewAsync(_cts.Token); }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { res = new QuakeFetchResult { Success = false, Source = QuakeSources.EewName, Error = ex.Message }; }
                _post(() => OnEewFetched(res));
            });
        }

        if (!_officialBusy && now >= _nextOfficialAt)
        {
            _officialBusy = true;
            _ = Task.Run(async () =>
            {
                QuakeFetchResult res;
                try { res = await QuakeSources.FetchOfficialAsync(_cts.Token); }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { res = new QuakeFetchResult { Success = false, Source = QuakeSources.OfficialName, Error = ex.Message }; }
                _post(() => OnOfficialFetched(res));
            });
        }
    }

    // ------------------------------------------------------------------
    // EEW 处理
    // ------------------------------------------------------------------

    private void OnEewFetched(QuakeFetchResult res)
    {
        _eewBusy = false;
        if (_disposed) return;
        var now = DateTimeOffset.Now;
        if (!res.Success)
        {
            bool wasOnline = _eewOnline;
            _eewOnline = false;
            _eewError = res.Error;
            _nextEewAt = now.AddMilliseconds(EewFailRetryMs);
            if (wasOnline || !_eewEverOk) Log.Warn("EEW 中转获取失败（将自动重试，仅用官方速报兜底）：" + res.Error);
            RaiseState();
            return;
        }

        bool cameOnline = !_eewOnline;
        _eewOnline = true;
        bool firstOk = !_eewEverOk;
        _eewEverOk = true;
        _eewLastOk = res.FetchedAt;
        _eewError = "";
        _nextEewAt = now.AddMilliseconds(EewIntervalMs);
        if (cameOnline || firstOk) Log.Info($"EEW 中转已连接：{res.Events.Count} 个事件（{(firstOk ? "首次" : "恢复")}）");

        bool first = !_eewFirstDone;
        _eewFirstDone = true;
        var cfg = _cfg();
        var district = _loc().District;
        int freshSec = first ? 90 : 180;

        foreach (var raw in res.Events)
        {
            if (string.IsNullOrEmpty(raw.Key)) continue;
            var ev = raw.Clone();
            QuakeMath.Enrich(ev, district.Lat, district.Lon);
            if (ev.OriginTime == DateTimeOffset.MinValue) continue;

            RememberPoint(_eewHistory, ev.OriginTime, ev.Lat, ev.Lon);
            if (_latest == null || ev.OriginTime > _latest.OriginTime) _latest = ev.Clone();

            bool fresh = (now - ev.OriginTime).TotalSeconds <= freshSec;
            if (!_eewStates.TryGetValue(ev.Key, out var st))
            {
                st = new EewState { ReportNum = ev.ReportNum };
                _eewStates[ev.Key] = st;
                if (!fresh)
                {
                    st.Notified = true; // 历史事件：静默记入，不再通知
                    st.LocalTriggered = true;
                    continue;
                }
                HandleNewEew(ev, st, cfg);
            }
            else
            {
                bool updated = ev.ReportNum > st.ReportNum;
                if (updated)
                {
                    st.ReportNum = ev.ReportNum;
                    if (_alertForm != null && !_alertForm.IsDisposed && _alertForm.EventKey == ev.Key)
                        _alertForm.UpdateEvent(ev);
                }
                if (ev.IsCancel && !st.CancelHandled)
                {
                    st.CancelHandled = true;
                    Log.Info($"EEW 事件已撤销：{ev.Place} {ev.Key}");
                    if (_alertForm != null && !_alertForm.IsDisposed && _alertForm.EventKey == ev.Key)
                    {
                        Log.Info("当前全屏预警事件已撤销，自动解除全屏");
                        _alertForm.ForceClose();
                    }
                    continue;
                }
                if (updated && fresh && !st.Notified && !_known.Contains(ev.Key) && ev.Magnitude >= cfg.QuakeNotifyMagnitude && ev.LocalIntensity < cfg.QuakeLocalIntensity)
                {
                    MarkNotified(ev);
                    st.Notified = true;
                    Log.Info($"EEW 修订后达到通知阈值：{ev.Place} {ev.MagnitudeText}（第 {ev.ReportNum} 报）-> 仅推送通知");
                    _toast.ShowQuake(ev, localStrong: false, silent: false);
                    NotifyRemote(ev, false);
                }
                if (fresh && !st.LocalTriggered && cfg.QuakeEnabled && ev.LocalIntensity >= cfg.QuakeLocalIntensity)
                {
                    Log.Info($"EEW 修订后达到全屏阈值：{ev.Place}，预估本地烈度 {ev.LocalIntensity:0.0} 度（第 {ev.ReportNum} 报）");
                    if (!st.Notified)
                    {
                        st.Notified = true;
                        MarkNotified(ev);
                        _toast.ShowQuake(ev, localStrong: true, silent: true);
                        NotifyRemote(ev, true);
                    }
                    TriggerFullscreen(ev);
                    st.LocalTriggered = true;
                }
            }
        }

        // 清理过旧的内存状态，避免无限增长
        if (_eewStates.Count > 800)
        {
            var keep = res.Events.Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var k in _eewStates.Keys.Where(k => !keep.Contains(k)).Take(_eewStates.Count - 600).ToList())
                _eewStates.Remove(k);
        }
        RaiseState();
    }

    private void HandleNewEew(QuakeEvent ev, EewState st, AppConfig cfg)
    {
        // 若同一地震已经由官方速报先处理（极少见的启动时序），避免重复通知/全屏
        if (MatchesHistory(_officialHandled, ev.OriginTime, ev.Lat, ev.Lon))
        {
            st.Notified = true;
            st.LocalTriggered = true;
            return;
        }

        bool local = ev.LocalIntensity >= cfg.QuakeLocalIntensity;
        bool shouldNotify = local || ev.Magnitude >= cfg.QuakeNotifyMagnitude;

        if (shouldNotify && !_known.Contains(ev.Key))
        {
            MarkNotified(ev);
            st.Notified = true;
            Log.Info($"EEW 新地震：{ev.Place} {ev.MagnitudeText}，深度 {ev.DepthText}，距辖区 {ev.DistanceKm:0} km，预估本地烈度 {ev.LocalIntensity:0.0} 度，第 {ev.ReportNum} 报" + (local ? " -> 触发全屏预警" : " -> 仅推送通知"));
            _toast.ShowQuake(ev, localStrong: local, silent: local);
            NotifyRemote(ev, local);
        }
        else if (!shouldNotify)
        {
            Log.Info($"EEW 地震低于通知阈值（M{ev.Magnitude:0.0} < {cfg.QuakeNotifyMagnitude:0.0}，本地预估 {ev.LocalIntensity:0.0} 度）：{ev.Place}");
        }

        if (local)
        {
            TriggerFullscreen(ev);
            st.LocalTriggered = true;
        }
    }

    // ------------------------------------------------------------------
    // 官方速报处理
    // ------------------------------------------------------------------

    private void OnOfficialFetched(QuakeFetchResult res)
    {
        _officialBusy = false;
        if (_disposed) return;
        var now = DateTimeOffset.Now;
        if (!res.Success)
        {
            bool wasOnline = _officialOnline;
            _officialOnline = false;
            _officialError = res.Error;
            _nextOfficialAt = now.AddMilliseconds(OfficialFailRetryMs);
            if (wasOnline || !_officialEverOk) Log.Warn("官方地震目录获取失败（将自动重试）：" + res.Error);
            RaiseState();
            return;
        }

        bool cameOnline = !_officialOnline;
        bool firstOk = !_officialEverOk;
        _officialOnline = true;
        _officialEverOk = true;
        _officialLastOk = res.FetchedAt;
        _officialError = "";
        _nextOfficialAt = now.AddMilliseconds(OfficialIntervalMs);
        if (cameOnline || firstOk) Log.Info($"官方速报目录已连接：{res.Events.Count} 条记录（{(firstOk ? "首次" : "恢复")}）");

        bool first = !_officialFirstDone;
        _officialFirstDone = true;
        var cfg = _cfg();
        var district = _loc().District;
        double freshMin = first ? 5 : 30;
        int processed = 0;

        foreach (var raw in res.Events)
        {
            if (string.IsNullOrEmpty(raw.Key) || !_knownOfficial.Add(raw.Key)) continue;
            var ev = raw.Clone();
            QuakeMath.Enrich(ev, district.Lat, district.Lon);

            if (_latest == null || ev.OriginTime > _latest.OriginTime) _latest = ev.Clone();

            if (!QuakeSources.IsDomestic(ev.Place)) continue; // 版图外地震不推送
            if ((now - ev.OriginTime).TotalMinutes > freshMin) continue;

            bool local = ev.LocalIntensity >= cfg.QuakeLocalIntensity;
            bool shouldNotify = local || ev.Magnitude >= cfg.QuakeNotifyMagnitude;
            if (!shouldNotify) continue;

            if (MatchesHistory(_eewHistory, ev.OriginTime, ev.Lat, ev.Lon))
            {
                // 同一地震 EEW 已处理过，官方速报只更新状态不重复推送
                Log.Info($"官方速报与 EEW 为同一地震，跳过重复通知：{ev.Place} {ev.MagnitudeText}");
                continue;
            }
            if (_known.Contains(ev.Key))
            {
                if (local) TriggerFullscreen(ev);
                continue;
            }

            MarkNotified(ev);
            RememberPoint(_officialHandled, ev.OriginTime, ev.Lat, ev.Lon);
            processed++;
            Log.Info($"官方速报新地震：{ev.Place} {ev.MagnitudeText}，深度 {ev.DepthText}，距辖区 {ev.DistanceKm:0} km，预估本地烈度 {ev.LocalIntensity:0.0} 度" + (local ? " -> 触发全屏预警" : " -> 仅推送通知"));
            _toast.ShowQuake(ev, localStrong: local, silent: local);
            NotifyRemote(ev, local);
            if (local) TriggerFullscreen(ev);
        }

        if (processed > 0 && _knownOfficial.Count > 6000)
        {
            // 官方目录会持续增长，仅保留最近一批 id（避免内存无限增长）
            var keep = res.Events.Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
            _knownOfficial.IntersectWith(keep);
        }
        RaiseState();
    }

    // ------------------------------------------------------------------
    // 通知记录 & 全屏触发
    // ------------------------------------------------------------------

    private void MarkNotified(QuakeEvent ev)
    {
        if (!_known.Add(ev.Key)) return;
        var cfg = _cfg();
        cfg.QuakeNotified.Add(new NotifiedItem
        {
            Id = ev.Key,
            Time = DateTimeOffset.Now,
            Title = $"{ev.Place} {ev.MagnitudeText}",
        });
        cfg.Normalize();
        SettingsStore.Save(cfg);
    }

    private static void RememberPoint(List<HistoryPoint> list, DateTimeOffset origin, double lat, double lon)
    {
        if (list.Any(p => Math.Abs((p.Origin - origin).TotalSeconds) < 30 && QuakeMath.HaversineKm(p.Lat, p.Lon, lat, lon) < 20)) return;
        list.Add(new HistoryPoint { Origin = origin, Lat = lat, Lon = lon });
        var cutoff = DateTimeOffset.Now.AddHours(-72);
        list.RemoveAll(p => p.Origin < cutoff);
        if (list.Count > 400) list.RemoveRange(0, list.Count - 400);
    }

    private static bool MatchesHistory(List<HistoryPoint> list, DateTimeOffset origin, double lat, double lon)
    {
        foreach (var p in list)
        {
            if (Math.Abs((p.Origin - origin).TotalSeconds) <= 180 &&
                QuakeMath.HaversineKm(p.Lat, p.Lon, lat, lon) <= 150)
                return true;
        }
        return false;
    }

    private void TriggerFullscreen(QuakeEvent ev)
    {
        var cfg = _cfg();
        if (!cfg.QuakeEnabled) return;
        if (_alertForm != null && !_alertForm.IsDisposed)
        {
            if (_alertForm.EventKey == ev.Key)
            {
                _alertForm.UpdateEvent(ev);
                return;
            }
            try { _alertForm.ForceClose(); } catch { /* ignore */ }
        }

        int remain = QuakeMath.CeilSeconds(ev.CountdownNow);
        int lockSeconds = Math.Max(cfg.QuakeFullscreenSeconds, remain + 30);
        lockSeconds = Math.Clamp(lockSeconds, 10, 1800);
        var form = new QuakeAlertForm(ev, lockSeconds, cfg.QuakeExitCode, cfg.QuakeSound);
        _alertForm = form;
        _alertEventKey = ev.Key;
        form.ClosedByUser += () =>
        {
            bool byCode = form.WasUnlockedByCode;
            bool isTest = form.IsTest;
            _post(() =>
            {
                if (ReferenceEquals(_alertForm, form)) _alertForm = null;
                if (_alertEventKey == ev.Key) _alertEventKey = null;
                RaiseState();
                try { FullscreenEnded?.Invoke(byCode); } catch { /* ignore */ }
                if (isTest) Log.Info("全屏地震[测试]已结束" + (byCode ? "（退出码解除）" : "（自动结束/强制关闭）"));
            });
        };
        form.Show();
        NotifyRemote(ev, true);
        RaiseState();
    }

    // ------------------------------------------------------------------
    // 测试入口（不写入通知记录，不影响真实数据）
    // ------------------------------------------------------------------

    /// <summary>模拟本辖区强震：全屏闪红 + S 波倒计时 + 退出码解除（测试模式）。</summary>
    public void TestLocal(int countdownSeconds, string exitCode, bool soundEnabled, int? lockSecondsOverride = null)
    {
        if (_disposed) return;
        var cfg = _cfg();
        var d = _loc().District;
        int countdown = Math.Clamp(countdownSeconds, 3, 120);
        double targetHypo = QuakeMath.SWaveSpeedKmPerSec * (countdown + 2.0); // 震源距（公里）
        double dist = Math.Max(1.0, Math.Sqrt(Math.Max(1.0, targetHypo * targetHypo - 100.0))); // 减去 10km 深度
        double targetI = Math.Max(5.6, cfg.QuakeLocalIntensity + 0.6);
        double mag = 6.0;
        while (mag < 9.5 && QuakeMath.EstimateIntensity(mag, Math.Sqrt(dist * dist + 100)) < targetI) mag += 0.1;

        double angle = 0.9; // 西北方向
        double dLat = dist * Math.Cos(angle) / 111.32;
        double dLon = dist * Math.Sin(angle) / (111.32 * Math.Cos(d.Lat * Math.PI / 180.0));
        var now = DateTimeOffset.Now;
        var ev = new QuakeEvent
        {
            Key = "test-eew:" + Guid.NewGuid().ToString("N"),
            EventId = "TEST",
            Feed = "test",
            Source = "模拟数据（测试）",
            Place = $"{d.Name}西北约 {dist:0} km（模拟）",
            OriginTime = now.AddSeconds(-2),
            ReportTime = now,
            Lat = d.Lat + dLat,
            Lon = d.Lon + dLon,
            DepthKm = 10,
            Magnitude = Math.Round(mag, 1),
            MaxIntensity = null,
            ReportNum = 1,
            IsTest = true,
        };
        QuakeMath.Enrich(ev, d.Lat, d.Lon);
        int lockSeconds = lockSecondsOverride ?? (countdown + 10);
        lockSeconds = Math.Clamp(lockSeconds, 5, 600);
        Log.Info($"测试全屏地震预警：倒计时 {countdown}s，模拟震级 M{ev.Magnitude:0.0}，距辖区 {ev.DistanceKm:0.0} km，预估本地烈度 {ev.LocalIntensity:0.0} 度，退出码 {exitCode}，自动结束 {lockSeconds}s");

        if (_alertForm != null && !_alertForm.IsDisposed)
        {
            try { _alertForm.ForceClose(); } catch { /* ignore */ }
        }
        var form = new QuakeAlertForm(ev, lockSeconds, exitCode, soundEnabled);
        _alertForm = form;
        _alertEventKey = ev.Key;
        form.ClosedByUser += () =>
        {
            bool byCode = form.WasUnlockedByCode;
            _post(() =>
            {
                if (ReferenceEquals(_alertForm, form)) _alertForm = null;
                if (_alertEventKey == ev.Key) _alertEventKey = null;
                RaiseState();
                try { FullscreenEnded?.Invoke(byCode); } catch { /* ignore */ }
                Log.Info("全屏地震[测试]已结束" + (byCode ? "（退出码解除）" : "（自动结束/强制关闭）"));
            });
        };
        form.Show();
        NotifyRemote(ev, true);
        RaiseState();
    }

    /// <summary>模拟外地地震：仅推送系统通知，不倒计时、不霸屏。</summary>
    public void TestRemote()
    {
        if (_disposed) return;
        var d = _loc().District;
        var now = DateTimeOffset.Now;
        var ev = new QuakeEvent
        {
            Key = "test-remote:" + Guid.NewGuid().ToString("N"),
            EventId = "TEST-REMOTE",
            Feed = "test",
            Source = "模拟数据（测试）",
            Place = "新疆克孜勒苏州乌恰县（模拟）",
            OriginTime = now.AddSeconds(-8),
            ReportTime = now,
            Lat = 39.673,
            Lon = 74.084,
            DepthKm = 5,
            Magnitude = 4.0,
            ReportNum = 1,
            IsTest = true,
        };
        QuakeMath.Enrich(ev, d.Lat, d.Lon);
        Log.Info($"测试外地地震通知：{ev.Place} {ev.MagnitudeText}，距辖区 {ev.DistanceKm:0} km，预估本地烈度 {ev.LocalIntensity:0.0} 度 -> 仅通知");
        _toast.ShowQuake(ev, localStrong: false, silent: false);
        NotifyRemote(ev, false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _timer.Stop(); _timer.Dispose(); } catch { /* ignore */ }
        try { _cts.Cancel(); } catch { /* ignore */ }
        try
        {
            if (_alertForm != null && !_alertForm.IsDisposed)
            {
                var f = _alertForm;
                _alertForm = null;
                if (f.InvokeRequired) f.BeginInvoke(new Action(() => { try { f.ForceClose(); } catch { } }));
                else f.ForceClose();
            }
        }
        catch { /* ignore */ }
        try { _cts.Dispose(); } catch { /* ignore */ }
    }
}