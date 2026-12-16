using System.Drawing.Drawing2D;

namespace WeatherAlert;

/// <summary>预警列表中的一条预警卡片（自绘圆角卡片 + 左侧颜色条 + 等级徽标）。</summary>
internal sealed class AlertCard : Control
{
    private const int PadTop = 16;
    private const int PadBottom = 16;
    private const int PadLeft = 26;
    private const int PadRight = 20;
    private const int TitleY = 45;
    private const int MetaY = 78;
    private const int DetailY = 100;
    private const int DefenseGap = 10;

    private const TextFormatFlags WrapFlags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    private readonly WeatherAlert _alert;
    private readonly Font _badgeFont = Theme.UiFont(8.5f, FontStyle.Bold);
    private readonly Font _titleFont = Theme.UiFont(13.5f, FontStyle.Bold);
    private readonly Font _metaFont = Theme.UiFont(8.5f);
    private readonly Font _detailFont = Theme.UiFont(10f);
    private readonly Font _defenseFont = Theme.UiFont(9f);
    private int _lastWidth = -1;
    private int _detailHeight = 22;
    private int _defenseHeight;
    private string _badgeText = "";

    public WeatherAlert Alert => _alert;

    public AlertCard(WeatherAlert alert)
    {
        _alert = alert;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        _badgeText = $"{alert.LevelFull} · {LevelInfo.Roman(alert.Level)} · {LevelInfo.Desc(alert.Level)}" + (alert.IsTest ? " · 测试" : "");
        TabStop = false;
    }

    public void UpdateWidth(int width)
    {
        width = Math.Max(360, width);
        if (width == _lastWidth) return;
        _lastWidth = width;
        int innerW = width - PadLeft - PadRight;
        _detailHeight = MeasureHeight(_alert.Detail, _detailFont, innerW, 22);
        string defense = _alert.DefenseText;
        _defenseHeight = defense.Length == 0 ? 0 : MeasureHeight(defense, _defenseFont, innerW - 24, 20);
        int bottom = DetailY + _detailHeight;
        if (_defenseHeight > 0) bottom += DefenseGap + _defenseHeight + 16;
        int height = bottom + PadBottom;
        Size = new Size(width, height);
        Invalidate();
    }

    private static int MeasureHeight(string text, Font font, int width, int min)
    {
        if (string.IsNullOrEmpty(text)) return min;
        var size = TextRenderer.MeasureText(text, font, new Size(Math.Max(40, width), int.MaxValue), WrapFlags);
        return Math.Max(min, size.Height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var level = _alert.Level;
        int innerW = Width - PadLeft - PadRight;
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.RoundedRect(rect, 12f))
        {
            using (var fill = new SolidBrush(Theme.Surface))
                g.FillPath(fill, path);

            // 左侧颜色条（按等级区分颜色）
            var oldClip = g.Clip;
            g.SetClip(path, CombineMode.Intersect);
            using (var bar = new SolidBrush(LevelInfo.Primary(level)))
                g.FillRectangle(bar, 0, 0, 6, Height);
            g.Clip = oldClip;

            using var border = new Pen(Theme.Border, 1f);
            g.DrawPath(border, path);
        }

        // 等级徽标
        var badgeSize = TextRenderer.MeasureText(_badgeText, _badgeFont, new Size(600, 22), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        var badgeRect = new Rectangle(PadLeft, PadTop, badgeSize.Width + 20, 22);
        using (var bp = Theme.RoundedRect(new RectangleF(badgeRect.X, badgeRect.Y, badgeRect.Width, badgeRect.Height), 11f))
        using (var bg = new SolidBrush(LevelInfo.Light(level)))
            g.FillPath(bg, bp);
        TextRenderer.DrawText(g, _badgeText, _badgeFont, badgeRect, LevelInfo.Text(level),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

        // 标题
        TextRenderer.DrawText(g, _alert.Title, _titleFont, new Rectangle(PadLeft, TitleY, innerW, 30), Theme.TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        // 发布信息
        TextRenderer.DrawText(g, _alert.MetaLine, _metaFont, new Rectangle(PadLeft, MetaY, innerW, 18), Theme.TextSecondary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        // 详情正文
        TextRenderer.DrawText(g, _alert.Detail, _detailFont, new Rectangle(PadLeft, DetailY, innerW, _detailHeight + 2), Theme.TextBody, WrapFlags);

        // 防御指南
        string defense = _alert.DefenseText;
        if (defense.Length > 0 && _defenseHeight > 0)
        {
            int y = DetailY + _detailHeight + DefenseGap;
            int boxH = _defenseHeight + 16;
            using (var path = Theme.RoundedRect(new RectangleF(PadLeft, y, innerW, boxH), 8f))
            using (var bg = new SolidBrush(LevelInfo.Light(level)))
                g.FillPath(bg, path);
            TextRenderer.DrawText(g, defense, _defenseFont, new Rectangle(PadLeft + 12, y + 8, innerW - 24, _defenseHeight + 2), LevelInfo.Text(level), WrapFlags);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _badgeFont.Dispose();
            _titleFont.Dispose();
            _metaFont.Dispose();
            _detailFont.Dispose();
            _defenseFont.Dispose();
        }
        base.Dispose(disposing);
    }
}