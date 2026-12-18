namespace WeatherAlert;

internal sealed class SettingsForm : Form
{
    private readonly TrayAppContext _app;
    private readonly LocationDB _db;
    private readonly AppConfig _config;
    private readonly LocationSelection _initial;
    private bool _suspend;

    private readonly ComboBox _cbProv = new();
    private readonly ComboBox _cbCity = new();
    private readonly ComboBox _cbDistrict = new();
    private readonly Label _lblPreview = new();
    private readonly NumericUpDown _numSeconds = new();
    private readonly ComboBox _cbPoll = new();
    private readonly CheckBox _chkToast = new();
    private readonly CheckBox _chkSound = new();
    private readonly CheckBox _chkAutoStart = new();
    private readonly ComboBox _cbSource = new();

    // 地震预警
    private readonly CheckBox _chkQuakeEnabled = new();
    private readonly CheckBox _chkQuakeSound = new();
    private readonly NumericUpDown _numQuakeIntensity = new();
    private readonly NumericUpDown _numQuakeMag = new();
    private readonly NumericUpDown _numQuakeSeconds = new();
    private readonly TextBox _txtQuakeCode = new();
    private readonly NumericUpDown _numQuakeCountdown = new();

    // 手机远程控制
    private readonly CheckBox _chkRemoteEnabled = new();
    private readonly TextBox _txtRemoteKey = new();
    private readonly Label _lblRemoteStatus = new();
    private readonly System.Windows.Forms.Timer _remoteTimer = new() { Interval = 800 };

    private static readonly int[] PollOptions = { 60, 180, 300, 600, 900, 1800 };
    private static readonly string[] PollLabels = { "1 分钟", "3 分钟", "5 分钟", "10 分钟", "15 分钟", "30 分钟" };

    private LocationSelection? _current;

    public AppConfig? ResultConfig { get; private set; }
    public LocationSelection? ResultSelection { get; private set; }

    public SettingsForm(TrayAppContext app, LocationDB db, AppConfig config, LocationSelection current)
    {
        _app = app;
        _db = db;
        _config = config;
        _initial = current;

        Text = "设置 - 天气预警";
        Icon = AppIcon.Load();
        Font = Theme.UiFont(9.5f);
        BackColor = Theme.Bg;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(640, 920);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        DoubleBuffered = true;

        // ===== 顶部标题 =====
        var header = new Panel { Dock = DockStyle.Top, Height = 66, BackColor = Color.FromArgb(0x14, 0x3D, 0x9A) };
        header.Paint += (_, e) =>
        {
            using var brush = new System.Drawing.Drawing2D.LinearGradientBrush(header.ClientRectangle,
                Color.FromArgb(0x0B, 0x2A, 0x6B), Color.FromArgb(0x1D, 0x4E, 0xD8), 0f);
            e.Graphics.FillRectangle(brush, header.ClientRectangle);
        };
        header.Controls.Add(new Label
        {
            Text = "设置",
            Font = Theme.UiFont(15f, FontStyle.Bold),
            ForeColor = Color.White,
            BackColor = Color.Transparent,
            AutoSize = true,
            Location = new Point(24, 10),
        });
        header.Controls.Add(new Label
        {
            Text = "修改后点击“保存并应用”生效",
            Font = Theme.UiFont(8.5f),
            ForeColor = Color.FromArgb(0xC7, 0xD7, 0xF8),
            BackColor = Color.Transparent,
            AutoSize = true,
            Location = new Point(26, 40),
        });

        // ===== 底部按钮栏 =====
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 68, BackColor = Color.White };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };
        var lblPath = new Label
        {
            Text = "配置文件：%APPDATA%\\天气预警\\settings.json",
            Font = Theme.UiFont(8.5f),
            ForeColor = Theme.TextSecondary,
            AutoSize = true,
            Location = new Point(22, 26),
        };
        var btnSave = new Button
        {
            Text = "保存并应用",
            Font = Theme.UiFont(9.5f, FontStyle.Bold),
            FlatStyle = FlatStyle.Flat,
            BackColor = Theme.Accent,
            ForeColor = Color.White,
            Cursor = Cursors.Hand,
            Size = new Size(112, 36),
            Location = new Point(640 - 20 - 112, 16),
            UseVisualStyleBackColor = false,
        };
        btnSave.FlatAppearance.BorderSize = 0;
        btnSave.FlatAppearance.MouseOverBackColor = Theme.AccentDark;
        btnSave.Click += (_, _) => SaveAndClose();
        var btnCancel = new Button
        {
            Text = "取消",
            Font = Theme.UiFont(9.5f),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.White,
            ForeColor = Theme.TextPrimary,
            Cursor = Cursors.Hand,
            Size = new Size(92, 36),
            Location = new Point(btnSave.Left - 10 - 92, 16),
            UseVisualStyleBackColor = false,
        };
        btnCancel.FlatAppearance.BorderSize = 1;
        btnCancel.FlatAppearance.BorderColor = Theme.Border;
        btnCancel.FlatAppearance.MouseOverBackColor = Color.FromArgb(0xF1, 0xF5, 0xFA);
        btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        footer.Controls.Add(lblPath);
        footer.Controls.Add(btnSave);
        footer.Controls.Add(btnCancel);

        // ===== 可滚动的主体 =====
        var body = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Bg };

        // ---------- 卡片 1：辖区选择 ----------
        var card1 = MakeCard(body, 16, 150, "预警辖区", "只有选定辖区，预警才会按该辖区准确匹配（精确到区 / 县）");
        SetupCombo(_cbProv, new Point(20, 66), new Size(170, 30));
        SetupCombo(_cbCity, new Point(200, 66), new Size(180, 30));
        SetupCombo(_cbDistrict, new Point(390, 66), new Size(190, 30));
        card1.Controls.AddRange(new Control[] { _cbProv, _cbCity, _cbDistrict });
        _lblPreview.Font = Theme.UiFont(9.5f, FontStyle.Bold);
        _lblPreview.ForeColor = Theme.Accent;
        _lblPreview.AutoSize = true;
        _lblPreview.Location = new Point(20, 112);
        card1.Controls.Add(_lblPreview);

        _cbProv.SelectedIndexChanged += (_, _) =>
        {
            if (_suspend) return;
            _suspend = true;
            FillCities(null, null);
            _suspend = false;
            UpdatePreview();
        };
        _cbCity.SelectedIndexChanged += (_, _) =>
        {
            if (_suspend) return;
            _suspend = true;
            FillDistricts(null);
            _suspend = false;
            UpdatePreview();
        };
        _cbDistrict.SelectedIndexChanged += (_, _) => { if (!_suspend) UpdatePreview(); };

        // ---------- 卡片 2：预警显示与提醒 ----------
        var card2 = MakeCard(body, 176, 232, "预警显示与提醒", null);
        card2.Controls.Add(MakeLabel("预警小窗显示时长", new Point(20, 50), 9.5f));
        _numSeconds.Minimum = 3;
        _numSeconds.Maximum = 600;
        _numSeconds.Value = Math.Clamp(_config.BannerSeconds, 3, 600);
        _numSeconds.Font = Theme.UiFont(9.5f);
        _numSeconds.Location = new Point(200, 46);
        _numSeconds.Size = new Size(78, 28);
        _numSeconds.TextAlign = HorizontalAlignment.Center;
        card2.Controls.Add(_numSeconds);
        card2.Controls.Add(MakeLabel("秒", new Point(284, 50), 9.5f));
        card2.Controls.Add(MakeHint("橙/红预警小窗停留时长，可设 3–600 秒", new Point(322, 51), 250));

        card2.Controls.Add(MakeLabel("自动刷新间隔", new Point(20, 90), 9.5f));
        SetupCombo(_cbPoll, new Point(200, 86), new Size(130, 30));
        _cbPoll.Items.AddRange(PollLabels);
        int pollIdx = Array.IndexOf(PollOptions, _config.PollSeconds);
        if (pollIdx < 0)
        {
            _cbPoll.Items.Add($"{Math.Max(1, _config.PollSeconds / 60)} 分钟");
            pollIdx = _cbPoll.Items.Count - 1;
        }
        _cbPoll.SelectedIndex = pollIdx;
        card2.Controls.Add(_cbPoll);
        card2.Controls.Add(MakeHint("越短越及时，建议 5 分钟", new Point(344, 91), 200));

        SetupCheck(_chkToast, "启用 Windows 系统通知（所有级别预警都会推送系统通知）", new Point(20, 122), _config.ToastEnabled);
        SetupCheck(_chkSound, "橙色 / 红色预警弹出时播放提示音", new Point(20, 154), _config.SoundEnabled);
        SetupCheck(_chkAutoStart, "开机自启（启动后最小化到托盘常驻监控）", new Point(20, 186), _config.AutoStart);
        card2.Controls.AddRange(new Control[] { _chkToast, _chkSound, _chkAutoStart });

        // ---------- 卡片 3：数据源 ----------
        var card3 = MakeCard(body, 418, 124, "预警数据源", null);
        SetupCombo(_cbSource, new Point(20, 42), new Size(360, 30));
        _cbSource.Items.AddRange(new object[]
        {
            "自动选择（小米天气优先，官方气象局兜底）",
            "仅使用小米天气",
            "仅使用官方气象局（中央气象台）",
        });
        _cbSource.SelectedIndex = _config.SourceMode switch { "xiaomi" => 1, "nmc" => 2, _ => 0 };
        card3.Controls.Add(_cbSource);
        var srcHint = new Label
        {
            Text = "小米天气为客户端公开接口（非官方开放 API），实测含完整预警等级与详情；接口异常时自动切换中央气象台预警数据兜底。",
            Font = Theme.UiFont(8.5f),
            ForeColor = Theme.TextSecondary,
            Location = new Point(20, 82),
            Size = new Size(560, 34),
        };
        card3.Controls.Add(srcHint);

        // ---------- 卡片 4：测试推送 ----------
        var card4 = MakeCard(body, 552, 104, "测试推送效果", null);
        card4.Controls.Add(MakeHint("按上方当前填写的显示时长立即发送一条示例预警（不会保存设置）：", new Point(20, 38), 560));
        int bx = 20;
        foreach (var (level, text) in new[]
                 {
                     (AlertLevel.Blue, "蓝色预警"),
                     (AlertLevel.Yellow, "黄色预警"),
                     (AlertLevel.Orange, "橙色预警"),
                     (AlertLevel.Red, "红色预警"),
                 })
        {
            var btn = new Button
            {
                Text = text,
                Font = Theme.UiFont(9.5f, FontStyle.Bold),
                FlatStyle = FlatStyle.Flat,
                Size = new Size(130, 32),
                Location = new Point(bx, 64),
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false,
            };
            if (level >= AlertLevel.Orange)
            {
                btn.BackColor = LevelInfo.Primary(level);
                btn.ForeColor = Color.White;
                btn.FlatAppearance.BorderSize = 0;
                btn.FlatAppearance.MouseOverBackColor = level == AlertLevel.Orange ? Color.FromArgb(0xEA, 0x58, 0x0C) : Color.FromArgb(0xB9, 0x1C, 0x1C);
            }
            else
            {
                btn.BackColor = LevelInfo.Light(level);
                btn.ForeColor = LevelInfo.Text(level);
                btn.FlatAppearance.BorderSize = 1;
                btn.FlatAppearance.BorderColor = LevelInfo.Primary(level);
                btn.FlatAppearance.MouseOverBackColor = Color.White;
            }
            var lv = level;
            btn.Click += (_, _) => _app.TestAlert(lv, (int)_numSeconds.Value);
            card4.Controls.Add(btn);
            bx += 142;
        }

        // ---------- 卡片 5：地震预警 ----------
        var card5 = MakeCard(body, 676, 352, "地震预警",
            "官方速报 + EEW 秒级预警；本辖区预估烈度达阈值时全屏霸屏，其他辖区仅推通知（不倒计时）");
        SetupCheck(_chkQuakeEnabled, "启用地震预警（EEW 秒级预警 + 官方速报；异常时自动降级为仅官方速报）", new Point(20, 64), _config.QuakeEnabled);
        SetupCheck(_chkQuakeSound, "全屏预警时循环播放警报声", new Point(20, 96), _config.QuakeSound);
        card5.Controls.AddRange(new Control[] { _chkQuakeEnabled, _chkQuakeSound });

        card5.Controls.Add(MakeLabel("触发全屏的预估本地烈度", new Point(20, 132), 9.5f));
        SetupNum(_numQuakeIntensity, new Point(210, 128), 3, 12, 0.5m, 1, (decimal)_config.QuakeLocalIntensity, 78);
        card5.Controls.Add(_numQuakeIntensity);
        card5.Controls.Add(MakeLabel("度", new Point(294, 132), 9.5f));
        card5.Controls.Add(MakeHint("默认 ≥ 5 度；达到即全屏霸屏（可在设置中调整）", new Point(324, 133), 260));

        card5.Controls.Add(MakeLabel("全国地震通知最低震级", new Point(20, 168), 9.5f));
        SetupNum(_numQuakeMag, new Point(210, 164), 0, 9, 0.1m, 1, (decimal)_config.QuakeNotifyMagnitude, 78);
        card5.Controls.Add(_numQuakeMag);
        card5.Controls.Add(MakeLabel("级", new Point(294, 168), 9.5f));
        card5.Controls.Add(MakeHint("低于阈值的远震不打扰；其他辖区仅通知", new Point(324, 169), 260));

        card5.Controls.Add(MakeLabel("全屏预警持续时长", new Point(20, 204), 9.5f));
        SetupNum(_numQuakeSeconds, new Point(210, 200), 10, 1800, 5m, 0, Math.Clamp(_config.QuakeFullscreenSeconds, 10, 1800), 78);
        card5.Controls.Add(_numQuakeSeconds);
        card5.Controls.Add(MakeLabel("秒", new Point(294, 204), 9.5f));
        card5.Controls.Add(MakeHint("到时自动结束；提前解除必须输入应急退出码", new Point(324, 205), 260));

        card5.Controls.Add(MakeLabel("全屏应急退出码", new Point(20, 240), 9.5f));
        _txtQuakeCode.Font = Theme.UiFont(10f, FontStyle.Bold);
        _txtQuakeCode.Location = new Point(210, 236);
        _txtQuakeCode.Size = new Size(110, 28);
        _txtQuakeCode.MaxLength = 6;
        _txtQuakeCode.Text = _config.QuakeExitCode;
        _txtQuakeCode.TextAlign = HorizontalAlignment.Center;
        card5.Controls.Add(_txtQuakeCode);
        card5.Controls.Add(MakeHint("6 位数字；全屏时输入后按 Enter 或手机端输入均可解除", new Point(330, 241), 250));

        card5.Controls.Add(MakeHint("测试（使用上方当前填写的参数，不会保存设置，也不影响真实预警记录）：", new Point(20, 276), 560));
        card5.Controls.Add(MakeLabel("模拟 S 波倒计时", new Point(20, 306), 9.5f));
        SetupNum(_numQuakeCountdown, new Point(170, 302), 3, 120, 1m, 0, 15, 64);
        card5.Controls.Add(_numQuakeCountdown);
        card5.Controls.Add(MakeLabel("秒", new Point(238, 306), 9.5f));

        var btnQuakeLocal = new Button
        {
            Text = "模拟本辖区强震（全屏）",
            Font = Theme.UiFont(9.5f, FontStyle.Bold),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(0xDC, 0x26, 0x26),
            ForeColor = Color.White,
            Cursor = Cursors.Hand,
            Size = new Size(166, 32),
            Location = new Point(268, 300),
            UseVisualStyleBackColor = false,
        };
        btnQuakeLocal.FlatAppearance.BorderSize = 0;
        btnQuakeLocal.FlatAppearance.MouseOverBackColor = Color.FromArgb(0xB9, 0x1C, 0x1C);
        btnQuakeLocal.Click += (_, _) =>
        {
            string code = (_txtQuakeCode.Text ?? "").Trim();
            if (!IsValidExitCode(code))
            {
                MessageBox.Show(this, "应急退出码必须是 6 位数字，请先修改“全屏应急退出码”。", "地震预警测试", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _txtQuakeCode.Focus();
                _txtQuakeCode.SelectAll();
                return;
            }
            _app.TestQuakeLocal((int)_numQuakeCountdown.Value, code, _chkQuakeSound.Checked);
        };
        card5.Controls.Add(btnQuakeLocal);

        var btnQuakeRemote = new Button
        {
            Text = "模拟外地（仅通知）",
            Font = Theme.UiFont(9.5f, FontStyle.Bold),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(0xFE, 0xF3, 0xC7),
            ForeColor = Color.FromArgb(0x85, 0x4D, 0x0E),
            Cursor = Cursors.Hand,
            Size = new Size(146, 32),
            Location = new Point(442, 300),
            UseVisualStyleBackColor = false,
        };
        btnQuakeRemote.FlatAppearance.BorderSize = 1;
        btnQuakeRemote.FlatAppearance.BorderColor = Color.FromArgb(0xEA, 0xB3, 0x08);
        btnQuakeRemote.FlatAppearance.MouseOverBackColor = Color.White;
        btnQuakeRemote.Click += (_, _) => _app.TestQuakeRemote();
        card5.Controls.Add(btnQuakeRemote);

        // ---------- 卡片 6：手机远程控制 ----------
        var card6 = MakeCard(body, 1040, 214, "手机远程控制（公网）",
            "通过 EMQX 公共 MQTT 中继 + 端到端 AES-256-GCM 加密；手机 APK 填入同一配对码即可远程改设置、收预警、解除全屏");
        SetupCheck(_chkRemoteEnabled, "启用手机远程控制（关闭后电脑不再连接公网中继）", new Point(20, 64), _config.RemoteEnabled);
        card6.Controls.Add(_chkRemoteEnabled);

        card6.Controls.Add(MakeLabel("配对码", new Point(20, 104), 9.5f));
        _txtRemoteKey.Font = new Font("Consolas", 10.5f, FontStyle.Bold);
        _txtRemoteKey.Location = new Point(96, 100);
        _txtRemoteKey.Size = new Size(226, 28);
        _txtRemoteKey.ReadOnly = true;
        _txtRemoteKey.BackColor = Color.FromArgb(0xF8, 0xFA, 0xFC);
        _txtRemoteKey.Text = RemoteCrypto.FormatPairKey(_config.RemotePairKey);
        card6.Controls.Add(_txtRemoteKey);

        var btnCopyKey = new Button
        {
            Text = "复制",
            Font = Theme.UiFont(9f),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.White,
            ForeColor = Theme.TextPrimary,
            Cursor = Cursors.Hand,
            Size = new Size(66, 28),
            Location = new Point(332, 100),
            UseVisualStyleBackColor = false,
        };
        btnCopyKey.FlatAppearance.BorderSize = 1;
        btnCopyKey.FlatAppearance.BorderColor = Theme.Border;
        btnCopyKey.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(_txtRemoteKey.Text);
                btnCopyKey.Text = "已复制";
            }
            catch { /* ignore */ }
        };
        card6.Controls.Add(btnCopyKey);

        var btnRegenKey = new Button
        {
            Text = "重新生成",
            Font = Theme.UiFont(9f),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.White,
            ForeColor = Theme.TextPrimary,
            Cursor = Cursors.Hand,
            Size = new Size(86, 28),
            Location = new Point(406, 100),
            UseVisualStyleBackColor = false,
        };
        btnRegenKey.FlatAppearance.BorderSize = 1;
        btnRegenKey.FlatAppearance.BorderColor = Theme.Border;
        btnRegenKey.Click += (_, _) =>
        {
            _txtRemoteKey.Text = RemoteCrypto.FormatPairKey(RemoteCrypto.GeneratePairKey());
            btnCopyKey.Text = "复制";
        };
        card6.Controls.Add(btnRegenKey);

        _lblRemoteStatus.Font = Theme.UiFont(9f, FontStyle.Bold);
        _lblRemoteStatus.ForeColor = Theme.Accent;
        _lblRemoteStatus.AutoSize = true;
        _lblRemoteStatus.Location = new Point(20, 140);
        _lblRemoteStatus.BackColor = Color.Transparent;
        card6.Controls.Add(_lblRemoteStatus);

        var remoteHint = new Label
        {
            Text = "手机端需安装同版本 APK（见仓库 apk/ 目录）：填写上方配对码后，可修改并同步全部设置、查看电脑状态、接收天气 / 地震 / 全屏霸屏推送；" +
                   "电脑全屏霸屏时在手机输入 6 位应急退出码即可远程解除。重新生成配对码后需在手机端重新填写，点击“保存并应用”后生效。",
            Font = Theme.UiFont(8.5f),
            ForeColor = Theme.TextSecondary,
            Location = new Point(20, 164),
            Size = new Size(560, 42),
            BackColor = Color.Transparent,
        };
        card6.Controls.Add(remoteHint);

        body.Controls.Add(new Panel { Location = new Point(0, 1270), Size = new Size(1, 1) });

        Controls.Add(body);
        Controls.Add(footer);
        Controls.Add(header);

        _suspend = true;
        FillProvinces(_initial.Province.Name, _initial.City.Name, _initial.District.Name);
        _suspend = false;
        UpdatePreview();

        Shown += (_, _) =>
        {
            var wa = Screen.FromControl(this).WorkingArea;
            if (Height > wa.Height - 12) Height = Math.Max(480, wa.Height - 12);
            if (Top < wa.Top) Top = wa.Top;
            RefreshRemoteStatus();
        };
        _remoteTimer.Tick += (_, _) => RefreshRemoteStatus();
        _remoteTimer.Start();
        FormClosed += (_, _) =>
        {
            try { _remoteTimer.Stop(); _remoteTimer.Dispose(); } catch { /* ignore */ }
        };
    }

    private void RefreshRemoteStatus()
    {
        bool enabled = _chkRemoteEnabled.Checked;
        string st = _app.RemoteStatusText;
        if (!enabled) _lblRemoteStatus.Text = "远程服务：未启用（勾选上方开关并保存后生效）";
        else if (_app.RemoteConnected) _lblRemoteStatus.Text = $"远程服务：{st} · 手机端可连接（公共中继 {_config.RemoteRelayHost}）";
        else _lblRemoteStatus.Text = $"远程服务：{st} · 正在通过公共中继 {_config.RemoteRelayHost} 连接…";
        _lblRemoteStatus.ForeColor = enabled && _app.RemoteConnected ? Color.FromArgb(0x15, 0x80, 0x3D) : Theme.Accent;
    }

    private static Label MakeLabel(string text, Point location, float size, bool bold = false)
    {
        return new Label
        {
            Text = text,
            Font = Theme.UiFont(size, bold ? FontStyle.Bold : FontStyle.Regular),
            ForeColor = Theme.TextPrimary,
            AutoSize = true,
            Location = location,
            BackColor = Color.Transparent,
        };
    }

    private static Label MakeHint(string text, Point location, int width)
    {
        return new Label
        {
            Text = text,
            Font = Theme.UiFont(8.5f),
            ForeColor = Theme.TextSecondary,
            AutoSize = false,
            Size = new Size(width, 22),
            Location = location,
            AutoEllipsis = true,
            BackColor = Color.Transparent,
        };
    }

    private static void SetupCombo(ComboBox cb, Point location, Size size)
    {
        cb.DropDownStyle = ComboBoxStyle.DropDownList;
        cb.Font = Theme.UiFont(9.5f);
        cb.Location = location;
        cb.Size = size;
        cb.IntegralHeight = false;
        cb.DropDownHeight = 280;
        cb.FlatStyle = FlatStyle.Standard;
    }

    private static void SetupCheck(CheckBox cb, string text, Point location, bool isChecked)
    {
        cb.Text = text;
        cb.Font = Theme.UiFont(9.5f);
        cb.ForeColor = Theme.TextPrimary;
        cb.BackColor = Color.Transparent;
        cb.AutoSize = true;
        cb.Location = location;
        cb.Checked = isChecked;
        cb.Cursor = Cursors.Hand;
    }

    private static void SetupNum(NumericUpDown num, Point location, decimal min, decimal max, decimal increment, int decimals, decimal value, int width)
    {
        num.DecimalPlaces = decimals;
        num.Minimum = min;
        num.Maximum = max;
        num.Increment = increment;
        num.Value = Math.Clamp(value, min, max);
        num.Font = Theme.UiFont(9.5f);
        num.Location = location;
        num.Size = new Size(width, 28);
        num.TextAlign = HorizontalAlignment.Center;
    }

    private static bool IsValidExitCode(string code)
        => code.Length == 6 && code.All(char.IsAsciiDigit);

    private static Panel MakeCard(Control parent, int y, int height, string title, string? subtitle)
    {
        var card = new Panel
        {
            Location = new Point(20, y),
            Size = new Size(600, height),
            BackColor = Color.White,
        };
        card.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
        };
        var lblTitle = new Label
        {
            Text = title,
            Font = Theme.UiFont(11f, FontStyle.Bold),
            ForeColor = Theme.TextPrimary,
            AutoSize = true,
            Location = new Point(20, 12),
            BackColor = Color.Transparent,
        };
        card.Controls.Add(lblTitle);
        if (subtitle != null)
        {
            var lblSub = new Label
            {
                Text = subtitle,
                Font = Theme.UiFont(8.5f),
                ForeColor = Theme.TextSecondary,
                AutoSize = true,
                Location = new Point(20, 38),
                BackColor = Color.Transparent,
            };
            card.Controls.Add(lblSub);
        }
        parent.Controls.Add(card);
        return card;
    }

    // ------------------------------------------------------------------

    private void FillProvinces(string? province, string? city, string? district)
    {
        _cbProv.Items.Clear();
        foreach (var p in _db.Provinces) _cbProv.Items.Add(p.Name);
        int pi = 0;
        if (province != null)
        {
            for (int i = 0; i < _db.Provinces.Count; i++)
                if (_db.Provinces[i].Name == province) { pi = i; break; }
        }
        _cbProv.SelectedIndex = pi;
        FillCities(city, district);
    }

    private void FillCities(string? city, string? district)
    {
        int pi = _cbProv.SelectedIndex;
        if (pi < 0 || pi >= _db.Provinces.Count) return;
        var prov = _db.Provinces[pi];
        _cbCity.Items.Clear();
        foreach (var c in prov.Cities) _cbCity.Items.Add(c.Name);
        int ci = 0;
        if (city != null)
        {
            for (int i = 0; i < prov.Cities.Count; i++)
                if (prov.Cities[i].Name == city) { ci = i; break; }
        }
        _cbCity.SelectedIndex = ci;
        FillDistricts(district);
    }

    private void FillDistricts(string? district)
    {
        int pi = _cbProv.SelectedIndex, ci = _cbCity.SelectedIndex;
        if (pi < 0 || pi >= _db.Provinces.Count) return;
        var prov = _db.Provinces[pi];
        if (ci < 0 || ci >= prov.Cities.Count) return;
        var city = prov.Cities[ci];
        _cbDistrict.Items.Clear();
        foreach (var d in city.Districts) _cbDistrict.Items.Add(d.Name);
        int di = 0;
        if (district != null)
        {
            for (int i = 0; i < city.Districts.Count; i++)
                if (city.Districts[i].Name == district) { di = i; break; }
        }
        _cbDistrict.SelectedIndex = di;
    }

    private LocationSelection? GetSelection()
    {
        int pi = _cbProv.SelectedIndex, ci = _cbCity.SelectedIndex, di = _cbDistrict.SelectedIndex;
        if (pi < 0 || ci < 0 || di < 0) return null;
        if (pi >= _db.Provinces.Count) return null;
        var prov = _db.Provinces[pi];
        if (ci >= prov.Cities.Count) return null;
        var city = prov.Cities[ci];
        if (di >= city.Districts.Count) return null;
        return new LocationSelection { Province = prov, City = city, District = city.Districts[di] };
    }

    private void UpdatePreview()
    {
        _current = GetSelection();
        _lblPreview.Text = _current == null ? "当前选择：—" : "当前选择：" + _current.Label;
    }

    private void SaveAndClose()
    {
        var sel = GetSelection();
        if (sel == null)
        {
            MessageBox.Show(this, "请先完整选择省 / 市 / 区县。", "天气预警", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        int pollSeconds;
        int idx = _cbPoll.SelectedIndex;
        if (idx >= 0 && idx < PollOptions.Length) pollSeconds = PollOptions[idx];
        else pollSeconds = _config.PollSeconds;

        string sourceMode = _cbSource.SelectedIndex switch { 1 => "xiaomi", 2 => "nmc", _ => "auto" };
        string exitCode = (_txtQuakeCode.Text ?? "").Trim();
        if (!IsValidExitCode(exitCode))
        {
            MessageBox.Show(this, "应急退出码必须是 6 位数字。", "天气预警", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _txtQuakeCode.Focus();
            _txtQuakeCode.SelectAll();
            return;
        }
        string remoteKey = RemoteCrypto.NormalizePairKey(_txtRemoteKey.Text);
        if (remoteKey.Length != RemoteCrypto.PairKeyLength)
        {
            MessageBox.Show(this, "手机远程配对码无效，请点击“重新生成”后再保存。", "天气预警", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        ResultConfig = new AppConfig
        {
            LocationId = sel.District.Id,
            BannerSeconds = (int)_numSeconds.Value,
            PollSeconds = pollSeconds,
            SourceMode = sourceMode,
            ToastEnabled = _chkToast.Checked,
            SoundEnabled = _chkSound.Checked,
            AutoStart = _chkAutoStart.Checked,
            QuakeEnabled = _chkQuakeEnabled.Checked,
            QuakeLocalIntensity = (double)_numQuakeIntensity.Value,
            QuakeNotifyMagnitude = (double)_numQuakeMag.Value,
            QuakeFullscreenSeconds = (int)_numQuakeSeconds.Value,
            QuakeExitCode = exitCode,
            QuakeSound = _chkQuakeSound.Checked,
            RemoteEnabled = _chkRemoteEnabled.Checked,
            RemotePairKey = remoteKey,
            RemoteRelayHost = _config.RemoteRelayHost,
            RemoteRelayPort = _config.RemoteRelayPort,
        };
        ResultSelection = sel;
        DialogResult = DialogResult.OK;
        Close();
    }
}