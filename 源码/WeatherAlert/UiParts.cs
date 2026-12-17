using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Reflection;

namespace WeatherAlert;

internal static class AppIcon
{
    private static Icon? _icon;
    private static Image? _png;

    public static Icon Load()
    {
        if (_icon != null) return _icon;
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream("WeatherAlert.app.ico");
            if (stream != null)
            {
                _icon = new Icon(stream, new Size(32, 32));
                return _icon;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("加载内置图标失败：" + ex.Message);
        }
        _icon = SystemIcons.Shield;
        return _icon;
    }

    public static Image? LoadPng()
    {
        if (_png != null) return _png;
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream("WeatherAlert.app_icon.png");
            if (stream != null)
            {
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                ms.Position = 0;
                _png = Image.FromStream(ms);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("加载内置 PNG 图标失败：" + ex.Message);
        }
        return _png;
    }
}

/// <summary>主界面顶部蓝色渐变头图区，右侧显示当前辖区并可点击切换。</summary>
internal sealed class HeaderPanel : Control
{
    public event Action? SettingsRequested;

    private string _locationLabel = "";
    public string LocationLabel
    {
        get => _locationLabel;
        set { if (_locationLabel != value) { _locationLabel = value; Invalidate(); } }
    }

    private readonly Image? _logo;
    private bool _hover;

    public HeaderPanel()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        _logo = AppIcon.LoadPng();
        BackColor = Color.FromArgb(0x16, 0x3E, 0x9C);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        bool hover = ClientRectangle.Contains(e.Location) && e.X > Width - 430;
        if (hover != _hover) { _hover = hover; Cursor = hover ? Cursors.Hand : Cursors.Default; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover) { _hover = false; Cursor = Cursors.Default; Invalidate(); }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left && e.X > Width - 430) SettingsRequested?.Invoke();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var rect = ClientRectangle;
        using (var brush = new LinearGradientBrush(new RectangleF(0, 0, rect.Width + 1, rect.Height + 1),
                   Color.FromArgb(0x0B, 0x2A, 0x6B), Color.FromArgb(0x1D, 0x4E, 0xD8), 0f))
            g.FillRectangle(brush, rect);

        // 装饰圆
        using (var deco = new SolidBrush(Color.FromArgb(16, 255, 255, 255)))
        {
            g.FillEllipse(deco, rect.Width - 220, -90, 300, 300);
            g.FillEllipse(deco, rect.Width - 420, 20, 150, 150);
            g.FillEllipse(deco, -60, 30, 180, 180);
        }

        // 图标
        var logoRect = new RectangleF(22, 25, 56, 56);
        if (_logo != null)
        {
            using var path = Theme.RoundedRect(logoRect, 15f);
            var oldClip = g.Clip;
            g.SetClip(path, CombineMode.Intersect);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(_logo, logoRect);
            g.Clip = oldClip;
        }

        using (var titleFont = Theme.UiFont(19f, FontStyle.Bold))
        using (var subFont = Theme.UiFont(9f))
        using (var smallFont = Theme.UiFont(8.5f))
        using (var locFont = Theme.UiFont(12.5f, FontStyle.Bold))
        using (var white = new SolidBrush(Color.White))
        using (var softWhite = new SolidBrush(Color.FromArgb(205, 255, 255, 255)))
        using (var sfLeft = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
        using (var sfRight = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
        {
            g.DrawString("天气预警", titleFont, white, new RectangleF(90, 18, 360, 36), sfLeft);
            g.DrawString("辖区恶劣天气实时提醒 · 橙色 / 红色预警顶部小窗直达", subFont, softWhite, new RectangleF(91, 56, 520, 24), sfLeft);

            float right = rect.Width - 26;
            g.DrawString("当前辖区", smallFont, softWhite, new RectangleF(right - 360, 14, 360, 20), sfRight);
            g.DrawString(string.IsNullOrEmpty(_locationLabel) ? "—" : _locationLabel, locFont, white,
                new RectangleF(right - 460, 34, 460, 30), sfRight);
            using var linkBrush = new SolidBrush(_hover ? Color.FromArgb(255, 255, 255) : Color.FromArgb(215, 255, 255, 255));
            g.DrawString("点击切换辖区 ›", smallFont, linkBrush, new RectangleF(right - 360, 66, 360, 20), sfRight);
        }
    }
}

/// <summary>监控状态条：圆点 + 状态 + 上次更新/数据源/下次刷新，右侧留给按钮。</summary>
internal sealed class StatusPanel : Control
{
    public string StatusText { get; set; } = "监控中";
    public Color DotColor { get; set; } = Theme.Success;
    public string DetailText { get; set; } = "";
    public int RightReserved { get; set; } = 240;

    public StatusPanel()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Theme.Surface);
        using (var line = new Pen(Theme.Border, 1f))
            g.DrawLine(line, 0, Height - 1, Width, Height - 1);

        float cy = Height / 2f;
        using (var halo = new SolidBrush(Color.FromArgb(55, DotColor)))
            g.FillEllipse(halo, 19, cy - 9, 18, 18);
        using (var dot = new SolidBrush(DotColor))
            g.FillEllipse(dot, 23, cy - 5, 10, 10);

        using var statusFont = Theme.UiFont(10.5f, FontStyle.Bold);
        using var detailFont = Theme.UiFont(9f);
        float x = 46;
        using (var primary = new SolidBrush(Theme.TextPrimary))
        using (var sf = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
        {
            g.DrawString(StatusText, statusFont, primary, new RectangleF(x, 0, 220, Height), sf);
            float wStatus = g.MeasureString(StatusText, statusFont).Width;
            x += wStatus + 16;
        }

        var detailRect = new RectangleF(x, 0, Math.Max(10, Width - x - RightReserved - 10), Height);
        using (var secondary = new SolidBrush(Theme.TextSecondary))
        using (var sf = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
        {
            g.DrawString(DetailText, detailFont, secondary, detailRect, sf);
        }
    }
}

/// <summary>预警等级颜色图例。</summary>
internal sealed class LegendPanel : Control
{
    public LegendPanel()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Theme.Bg);

        using var font = Theme.UiFont(8.5f);
        using var bold = Theme.UiFont(8.5f, FontStyle.Bold);
        using var gray = new SolidBrush(Theme.TextSecondary);
        using var sfLeft = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        float cy = Height / 2f;
        float x = 24;
        g.DrawString("预警等级", bold, gray, new RectangleF(x, 0, 80, Height), sfLeft);
        x += 66;

        foreach (AlertLevel level in new[] { AlertLevel.Blue, AlertLevel.Yellow, AlertLevel.Orange, AlertLevel.Red })
        {
            using (var dot = new SolidBrush(LevelInfo.Primary(level)))
                g.FillEllipse(dot, x, cy - 5, 10, 10);
            string text = $"{LevelInfo.Name(level)} {LevelInfo.Roman(level)} · {LevelInfo.Desc(level)}";
            using var brush = new SolidBrush(Color.FromArgb(0x47, 0x55, 0x69));
            var size = g.MeasureString(text, font);
            g.DrawString(text, font, brush, new RectangleF(x + 15, 0, size.Width + 10, Height), sfLeft);
            x += 15 + size.Width + 18;
        }

        string right = "橙色 / 红色预警 → 顶部小窗直达";
        var rw = g.MeasureString(right, font).Width;
        if (x + 20 < Width - rw - 24)
        {
            using var sfRight = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString(right, font, gray, new RectangleF(Width - rw - 26, 0, rw + 10, Height), sfRight);
        }
    }
}

/// <summary>主界面地震预警状态条：显示地震数据源在线情况与最近一次地震（其他辖区不倒计时）。</summary>
internal sealed class QuakeStripPanel : Control
{
    private QuakeMonitorSnapshot _s = new();
    private string _sig = "";
    private string _text = "地震预警：正在初始化…";
    private Color _dot = Theme.TextSecondary;

    public QuakeStripPanel()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
        Height = 42;
    }

    public void SetSnapshot(QuakeMonitorSnapshot s)
    {
        _s = s;
        string sig = $"{s.Enabled}|{s.EewOnline}|{s.EewEverOk}|{s.OfficialOnline}|{s.OfficialEverOk}|{s.Latest?.Key}|{s.Latest?.Magnitude}|{s.Latest?.LocalIntensity:0.0}|{s.LocalThreshold}";
        if (sig == _sig) return;
        _sig = sig;
        Build();
        Invalidate();
    }

    private void Build()
    {
        if (!_s.Enabled)
        {
            _dot = Theme.TextSecondary;
            _text = "地震预警：已关闭（可在“设置 → 地震预警”中开启）";
            return;
        }
        if (!_s.EewEverOk && !_s.OfficialEverOk)
        {
            _dot = Theme.Warning;
            _text = "地震预警：正在连接地震台网与地震预警网…";
            return;
        }

        string src;
        if (_s.EewOnline && _s.OfficialOnline) src = "EEW 预警 + 官方速报 在线";
        else if (_s.EewOnline) src = _s.OfficialEverOk ? "EEW 在线 · 官方速报离线" : "EEW 在线 · 官方速报连接中";
        else if (_s.OfficialOnline) src = _s.EewEverOk ? "EEW 离线（已降级）· 官方速报在线" : "EEW 连接中 · 官方速报在线";
        else src = "数据源暂离线，正在重试";

        if (_s.Latest == null)
        {
            _dot = _s.EewOnline || _s.OfficialOnline ? Theme.Success : Theme.Warning;
            _text = $"地震预警：{src} · 等待地震数据…";
            return;
        }

        var q = _s.Latest;
        bool local = q.LocalIntensity >= _s.LocalThreshold;
        _dot = local ? Theme.Danger : (_s.EewOnline || _s.OfficialOnline ? Theme.Success : Theme.Warning);
        _text = $"地震预警：{src} · 最近地震 {q.ShortTimeText} {q.Place} {q.MagnitudeText} · 距你 {q.DistanceKm:0} km · 预估本地烈度 {q.LocalIntensity:0.0} 度 · {(local ? "达全屏阈值" : "仅通知")}";
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.Clear(Theme.Bg);

        var rect = new RectangleF(22.5f, 5.5f, Math.Max(10, Width - 45f), Height - 11f);
        using (var path = Theme.RoundedRect(rect, 9f))
        using (var fill = new SolidBrush(Theme.Surface))
        using (var border = new Pen(Theme.Border, 1f))
        {
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }
        float cy = Height / 2f;
        using (var dot = new SolidBrush(_dot))
            g.FillEllipse(dot, 36, cy - 4, 8, 8);
        using var font = Theme.UiFont(8.5f);
        using var brush = new SolidBrush(Color.FromArgb(0x47, 0x55, 0x69));
        using var sf = new StringFormat
        {
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
            Trimming = StringTrimming.EllipsisCharacter,
        };
        g.DrawString(_text, font, brush, new RectangleF(52, 0, Math.Max(10, Width - 52 - 26), Height), sf);
    }
}

/// <summary>无预警 / 加载中 / 获取失败时的占位卡片。</summary>
internal sealed class EmptyStatePanel : Control
{
    public string Title { get; set; } = "当前辖区暂无生效中的气象预警";
    public string Subtitle { get; set; } = "程序会按设定间隔自动检查，一旦发布预警将立即通知您";
    public string Meta { get; set; } = "";
    public bool IsError { get; set; }
    public bool IsLoading { get; set; }

    public EmptyStatePanel()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        var card = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.RoundedRect(card, 14f))
        using (var fill = new SolidBrush(Theme.Surface))
        using (var border = new Pen(Theme.Border, 1f))
        {
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }

        float cx = Width / 2f;
        Color main = IsError ? Theme.Danger : (IsLoading ? Theme.Accent : Theme.Success);
        Color light = IsError ? Color.FromArgb(0xFE, 0xE2, 0xE2) : (IsLoading ? Color.FromArgb(0xDB, 0xEA, 0xFE) : Color.FromArgb(0xD1, 0xFA, 0xE5));
        float circleY = 52;
        using (var bg = new SolidBrush(light))
            g.FillEllipse(bg, cx - 36, circleY, 72, 72);
        using (var fg = new SolidBrush(main))
        using (var iconFont = Theme.UiFont(26f, FontStyle.Bold))
        using (var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            string glyph = IsLoading ? "…" : (IsError ? "!" : "✓");
            g.DrawString(glyph, iconFont, fg, new RectangleF(cx - 36, circleY - 2, 72, 72), sfC);
        }

        using var titleFont = Theme.UiFont(15f, FontStyle.Bold);
        using var subFont = Theme.UiFont(9.5f);
        using var metaFont = Theme.UiFont(8.5f);
        using var titleBrush = new SolidBrush(Theme.TextPrimary);
        using var subBrush = new SolidBrush(Theme.TextSecondary);
        using var metaBrush = new SolidBrush(Color.FromArgb(0x94, 0xA3, 0xB8));
        using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

        g.DrawString(Title, titleFont, titleBrush, new RectangleF(20, 142, Width - 40, 34), sfCenter);
        using (var sfWrap = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near })
        {
            g.DrawString(Subtitle, subFont, subBrush, new RectangleF(50, 182, Width - 100, 56), sfWrap);
        }
        if (!string.IsNullOrEmpty(Meta))
        {
            g.DrawString(Meta, metaFont, metaBrush, new RectangleF(20, Height - 48, Width - 40, 22), sfCenter);
        }
    }
}