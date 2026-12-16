using System.Drawing.Drawing2D;

namespace WeatherAlert;

internal enum AlertLevel
{
    Blue = 1,
    Yellow = 2,
    Orange = 3,
    Red = 4,
}

internal static class LevelInfo
{
    public static string Name(AlertLevel l) => l switch
    {
        AlertLevel.Blue => "蓝色",
        AlertLevel.Yellow => "黄色",
        AlertLevel.Orange => "橙色",
        _ => "红色",
    };

    public static string FullName(AlertLevel l) => Name(l) + "预警";

    public static string Roman(AlertLevel l) => l switch
    {
        AlertLevel.Blue => "Ⅳ级",
        AlertLevel.Yellow => "Ⅲ级",
        AlertLevel.Orange => "Ⅱ级",
        _ => "Ⅰ级",
    };

    public static string Desc(AlertLevel l) => l switch
    {
        AlertLevel.Blue => "一般",
        AlertLevel.Yellow => "较重",
        AlertLevel.Orange => "严重",
        _ => "特别严重",
    };

    public static string Glyph(AlertLevel l) => l switch
    {
        AlertLevel.Blue => "蓝",
        AlertLevel.Yellow => "黄",
        AlertLevel.Orange => "橙",
        _ => "红",
    };

    public static Color Primary(AlertLevel l) => l switch
    {
        AlertLevel.Blue => Color.FromArgb(0x25, 0x63, 0xEB),
        AlertLevel.Yellow => Color.FromArgb(0xEA, 0xB3, 0x08),
        AlertLevel.Orange => Color.FromArgb(0xF9, 0x73, 0x16),
        _ => Color.FromArgb(0xDC, 0x26, 0x26),
    };

    public static Color Light(AlertLevel l) => l switch
    {
        AlertLevel.Blue => Color.FromArgb(0xEA, 0xF2, 0xFF),
        AlertLevel.Yellow => Color.FromArgb(0xFE, 0xF7, 0xD6),
        AlertLevel.Orange => Color.FromArgb(0xFF, 0xF1, 0xE6),
        _ => Color.FromArgb(0xFE, 0xE2, 0xE2),
    };

    public static Color Text(AlertLevel l) => l switch
    {
        AlertLevel.Blue => Color.FromArgb(0x1E, 0x40, 0xAF),
        AlertLevel.Yellow => Color.FromArgb(0x85, 0x4D, 0x0E),
        AlertLevel.Orange => Color.FromArgb(0x9A, 0x34, 0x12),
        _ => Color.FromArgb(0x99, 0x1B, 0x1B),
    };

    public static Color GradientStart(AlertLevel l) => l switch
    {
        AlertLevel.Blue => Color.FromArgb(0x3B, 0x82, 0xF6),
        AlertLevel.Yellow => Color.FromArgb(0xFB, 0xBF, 0x24),
        AlertLevel.Orange => Color.FromArgb(0xFB, 0x92, 0x3C),
        _ => Color.FromArgb(0xF0, 0x52, 0x52),
    };

    public static Color GradientEnd(AlertLevel l) => l switch
    {
        AlertLevel.Blue => Color.FromArgb(0x1D, 0x4E, 0xD8),
        AlertLevel.Yellow => Color.FromArgb(0xD9, 0x77, 0x06),
        AlertLevel.Orange => Color.FromArgb(0xEA, 0x58, 0x0C),
        _ => Color.FromArgb(0xB9, 0x1C, 0x1C),
    };

    public static AlertLevel Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return AlertLevel.Blue;
        if (text.Contains('红')) return AlertLevel.Red;
        if (text.Contains('橙')) return AlertLevel.Orange;
        if (text.Contains('黄')) return AlertLevel.Yellow;
        if (text.Contains('蓝')) return AlertLevel.Blue;
        return AlertLevel.Blue;
    }
}

internal static class Theme
{
    public static readonly Color Bg = Color.FromArgb(0xF2, 0xF5, 0xFA);
    public static readonly Color Surface = Color.White;
    public static readonly Color Border = Color.FromArgb(0xE2, 0xE8, 0xF0);
    public static readonly Color TextPrimary = Color.FromArgb(0x0F, 0x17, 0x2A);
    public static readonly Color TextSecondary = Color.FromArgb(0x64, 0x74, 0x8B);
    public static readonly Color TextBody = Color.FromArgb(0x33, 0x41, 0x55);
    public static readonly Color Accent = Color.FromArgb(0x25, 0x63, 0xEB);
    public static readonly Color AccentDark = Color.FromArgb(0x1D, 0x4E, 0xD8);
    public static readonly Color Success = Color.FromArgb(0x10, 0xB9, 0x81);
    public static readonly Color Warning = Color.FromArgb(0xF5, 0x9E, 0x0B);
    public static readonly Color Danger = Color.FromArgb(0xEF, 0x44, 0x44);

    public static Font UiFont(float size, FontStyle style = FontStyle.Regular)
    {
        try
        {
            return new Font("Microsoft YaHei UI", size, style, GraphicsUnit.Point);
        }
        catch
        {
            return new Font(SystemFonts.MessageBoxFont?.FontFamily ?? FontFamily.GenericSansSerif, size, style, GraphicsUnit.Point);
        }
    }

    public static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
        if (d <= 0.1f)
        {
            path.AddRectangle(r);
            return path;
        }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}