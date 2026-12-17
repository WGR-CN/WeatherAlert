namespace WeatherAlert;

internal sealed class MainForm : Form
{
    private readonly TrayAppContext _app;
    private readonly HeaderPanel _header;
    private readonly StatusPanel _status;
    private readonly LegendPanel _legend;
    private readonly QuakeStripPanel _quakeStrip;
    private readonly FlowLayoutPanel _flow;
    private readonly Button _btnRefresh;
    private readonly Button _btnSettings;
    private readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 1000 };
    private readonly List<AlertCard> _cards = new();
    private EmptyStatePanel? _empty;
    private string _signature = "";
    private string? _pendingHighlight;
    private bool _allowClose;

    public MainForm(TrayAppContext app)
    {
        _app = app;
        Text = "天气预警 - 辖区恶劣天气实时提醒";
        Icon = AppIcon.Load();
        BackColor = Theme.Bg;
        Font = Theme.UiFont(9.5f);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(920, 660);
        ClientSize = new Size(1000, 740);
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.Dpi;

        _header = new HeaderPanel { Dock = DockStyle.Top, Height = 106 };
        _header.SettingsRequested += () => _app.OpenSettings(this);

        _status = new StatusPanel { Dock = DockStyle.Top, Height = 64 };
        _btnRefresh = MakeButton("立即刷新", false);
        _btnRefresh.Click += (_, _) => _app.RefreshNow(true);
        _btnSettings = MakeButton("设置", true);
        _btnSettings.Click += (_, _) => _app.OpenSettings(this);
        _status.Controls.Add(_btnRefresh);
        _status.Controls.Add(_btnSettings);
        _status.Resize += (_, _) => LayoutButtons();

        _legend = new LegendPanel { Dock = DockStyle.Top, Height = 46 };
        _quakeStrip = new QuakeStripPanel { Dock = DockStyle.Top, Height = 42 };

        _flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = Theme.Bg,
            Padding = new Padding(22, 8, 12, 20),
            Margin = Padding.Empty,
        };
        _flow.Resize += (_, _) => RelayoutContent();

        Controls.Add(_flow);
        Controls.Add(_quakeStrip);
        Controls.Add(_legend);
        Controls.Add(_status);
        Controls.Add(_header);

        _app.StateChanged += OnAppStateChanged;
        _uiTimer.Tick += (_, _) => RefreshLiveParts(_app.GetSnapshot());
        _uiTimer.Start();

        Load += (_, _) =>
        {
            LayoutButtons();
            RefreshView();
        };
    }

    private static Button MakeButton(string text, bool primary)
    {
        var b = new Button
        {
            Text = text,
            FlatStyle = FlatStyle.Flat,
            Font = Theme.UiFont(9.5f, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Size = new Size(94, 34),
            TabStop = false,
            UseVisualStyleBackColor = false,
        };
        if (primary)
        {
            b.BackColor = Theme.Accent;
            b.ForeColor = Color.White;
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Theme.AccentDark;
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(0x1E, 0x3A, 0x8A);
        }
        else
        {
            b.BackColor = Color.White;
            b.ForeColor = Theme.TextPrimary;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = Theme.Border;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(0xF1, 0xF5, 0xFA);
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(0xE2, 0xE8, 0xF0);
        }
        return b;
    }

    private void LayoutButtons()
    {
        int right = _status.ClientSize.Width - 22;
        _btnSettings.Location = new Point(right - _btnSettings.Width, (_status.Height - _btnSettings.Height) / 2);
        _btnRefresh.Location = new Point(_btnSettings.Left - 8 - _btnRefresh.Width, (_status.Height - _btnRefresh.Height) / 2);
        _status.RightReserved = _status.ClientSize.Width - _btnRefresh.Left + 14;
    }

    private void OnAppStateChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            if (InvokeRequired) BeginInvoke(new Action(RefreshView));
            else RefreshView();
        }
        catch
        {
            // 窗口正在销毁时忽略
        }
    }

    public void RefreshView()
    {
        if (IsDisposed) return;
        var s = _app.GetSnapshot();
        _header.LocationLabel = s.LocationLabel;

        string alertSig = string.Join(";", s.Alerts.Select(a => a.Id + "|" + a.Title + "|" + a.Level + "|" + a.Detail.Length + "|" + a.Defense.Count));
        string sig = $"{s.LocationLabel}||{s.HasError}|{s.Error}|{s.LastSuccess.HasValue}|{s.IsFetching}|{s.Source}||{alertSig}";
        if (sig != _signature)
        {
            _signature = sig;
            RebuildList(s);
        }
        RefreshLiveParts(s);
        if (_pendingHighlight != null) ApplyHighlight();
    }

    private static string BuildMeta(AppSnapshot s)
    {
        var parts = new List<string>();
        parts.Add(s.LastSuccess.HasValue ? $"最近检查 {s.LastSuccess.Value.ToLocalTime():HH:mm:ss}" : "尚未完成首次检查");
        if (!string.IsNullOrEmpty(s.Source)) parts.Add("数据来源：" + s.Source);
        parts.Add("当前辖区：" + s.LocationLabel);
        return string.Join(" · ", parts);
    }

    private void RebuildList(AppSnapshot s)
    {
        _flow.SuspendLayout();
        foreach (Control c in _flow.Controls) c.Dispose();
        _flow.Controls.Clear();
        _cards.Clear();
        _empty = null;

        if (s.Alerts.Count == 0)
        {
            _empty = new EmptyStatePanel();
            if (s.HasError)
            {
                _empty.IsError = true;
                _empty.Title = "暂时无法获取预警信息";
                _empty.Subtitle = "错误原因：" + s.Error + "。程序会在 60 秒后自动重试，请检查网络连接。";
                _empty.Meta = "当前辖区：" + s.LocationLabel;
            }
            else if (s.IsFetching && s.LastSuccess == null)
            {
                _empty.IsLoading = true;
                _empty.Title = "正在获取预警信息…";
                _empty.Subtitle = "首次启动需要几秒钟，请稍候";
                _empty.Meta = "当前辖区：" + s.LocationLabel;
            }
            else
            {
                _empty.Title = "当前辖区暂无生效中的气象预警";
                _empty.Subtitle = "程序会按设定间隔自动检查，一旦发布预警将立即通知您";
                _empty.Meta = BuildMeta(s);
            }
            _flow.Controls.Add(_empty);
        }
        else
        {
            foreach (var a in s.Alerts)
            {
                var card = new AlertCard(a);
                _cards.Add(card);
                _flow.Controls.Add(card);
            }
        }
        _flow.ResumeLayout(true);
        RelayoutContent();
    }

    private void RelayoutContent()
    {
        if (_flow.IsDisposed) return;
        int avail = _flow.ClientSize.Width - _flow.Padding.Horizontal - 24;
        if (avail < 360) avail = Math.Max(300, _flow.ClientSize.Width - _flow.Padding.Horizontal - 4);
        foreach (Control c in _flow.Controls)
        {
            if (c is AlertCard card) card.UpdateWidth(avail);
            else if (c is EmptyStatePanel es) es.Size = new Size(avail, 330);
        }
    }

    private void RefreshLiveParts(AppSnapshot s)
    {
        if (IsDisposed) return;
        var now = DateTimeOffset.Now;
        string detail;
        if (s.NoFetch)
        {
            _status.DotColor = Theme.Warning;
            _status.StatusText = "演示模式";
            detail = "当前为测试演示，不会请求数据源";
        }
        else if (s.IsFetching)
        {
            _status.DotColor = Theme.Warning;
            _status.StatusText = "正在刷新…";
            detail = s.LastSuccess.HasValue
                ? $"上次更新 {s.LastSuccess.Value.ToLocalTime():HH:mm:ss} · 数据源：{s.Source}"
                : "正在连接数据源，请稍候";
        }
        else if (s.HasError)
        {
            _status.DotColor = Theme.Danger;
            _status.StatusText = "获取失败，稍后重试";
            string last = s.LastSuccess.HasValue ? s.LastSuccess.Value.ToLocalTime().ToString("HH:mm:ss") : "—";
            detail = $"错误：{s.Error} · 上次成功 {last}";
        }
        else
        {
            _status.DotColor = Theme.Success;
            _status.StatusText = "监控中";
            var parts = new List<string>();
            parts.Add(s.LastSuccess.HasValue ? $"上次更新 {s.LastSuccess.Value.ToLocalTime():HH:mm:ss}" : "等待首次更新");
            if (!string.IsNullOrEmpty(s.Source)) parts.Add("数据源：" + s.Source);
            if (s.LastSuccess.HasValue)
            {
                int sec = Math.Max(0, (int)Math.Ceiling((s.NextFetchAt - now).TotalSeconds));
                parts.Add($"下次刷新 {sec / 60:00}:{sec % 60:00} 后");
            }
            if (s.Alerts.Count > 0) parts.Add($"生效预警 {s.Alerts.Count} 条");
            detail = string.Join(" · ", parts);
        }
        _status.DetailText = detail;
        _status.Invalidate();
        _quakeStrip.SetSnapshot(s.Quake);

        if (_empty != null && !s.HasError && !(s.IsFetching && s.LastSuccess == null))
        {
            _empty.Meta = BuildMeta(s);
            _empty.Invalidate();
        }

        _btnRefresh.Enabled = !s.IsFetching && !s.NoFetch;
        _btnRefresh.Text = s.IsFetching ? "刷新中…" : "立即刷新";
    }

    public void HighlightAlert(string alertId)
    {
        _pendingHighlight = alertId;
        if (IsHandleCreated) ApplyHighlight();
    }

    private void ApplyHighlight()
    {
        string? id = _pendingHighlight;
        _pendingHighlight = null;
        if (id == null) return;
        var card = _cards.FirstOrDefault(c => c.Alert.Id == id);
        if (card != null)
        {
            try { _flow.ScrollControlIntoView(card); } catch { /* ignore */ }
        }
    }

    public void AllowCloseNow()
    {
        _allowClose = true;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            _app.OnMainHidden();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _uiTimer.Stop();
        _uiTimer.Dispose();
        _app.StateChanged -= OnAppStateChanged;
        base.OnFormClosed(e);
    }
}