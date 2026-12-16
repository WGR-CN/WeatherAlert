using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace WeatherAlert;

/// <summary>
/// 橙色 / 红色预警的顶部置顶小窗：屏幕顶部居中、无边框、置顶、按等级配色、带剩余时间进度条。
/// 显示时长由用户设置决定，可点击“查看详情”，也可点右上角关闭。
/// </summary>
internal sealed class BannerForm : Form
{
    private const int DesignWidth = 700;
    private const int DesignHeight = 152;

    private readonly WeatherAlert _alert;
    private readonly int _seconds;
    private readonly bool _playSound;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30 };
    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private readonly float _s;
    private bool _finishing;
    private RectangleF _closeRect;
    private bool _closeHover;
    private bool _bodyHover;
    private DateTime _shownUtc;
    private int _tickCount;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private static readonly IntPtr HwndTopMost = new(-1);
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const int GwlExStyle = -20;
    private const int WsExTopMost = 0x00000008;

    /// <summary>保持窗口在置顶带中（普通窗口之上）。</summary>
    private void AssertTopMost()
    {
        try
        {
            if (IsHandleCreated)
                SetWindowPos(Handle, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
        }
        catch { /* ignore */ }
    }

    /// <summary>
    /// 计算小窗的纵向位置：默认紧贴屏幕顶部；若其他程序（如桌面课表、歌词挂件）的置顶窗口占住了顶部区域，
    /// 则自动排到它们下方，避免被遮挡而看不到预警。
    /// </summary>
    private static int ComputeTopY(Rectangle wa, int width, int height, int margin)
    {
        int top = wa.Top + margin;
        try
        {
            int left = wa.Left + (wa.Width - width) / 2;
            int right = left + width;
            uint myPid = (uint)Environment.ProcessId;
            EnumWindows((h, _) =>
            {
                try
                {
                    if (!IsWindowVisible(h)) return true;
                    GetWindowThreadProcessId(h, out uint pid);
                    if (pid == myPid) return true;
                    int ex = GetWindowLong(h, GwlExStyle);
                    if ((ex & WsExTopMost) == 0) return true;
                    if (!GetWindowRect(h, out RECT r)) return true;
                    int w = r.Right - r.Left, hgt = r.Bottom - r.Top;
                    if (w <= 0 || hgt <= 0) return true;
                    if (r.Right <= left || r.Left >= right) return true;   // 水平方向不重叠
                    if (r.Top > wa.Top + 420 || hgt > 420) return true;     // 不是顶部挂件
                    if (r.Bottom + 8 > top) top = r.Bottom + 8;
                }
                catch { /* ignore */ }
                return true;
            }, IntPtr.Zero);
            int maxTop = wa.Top + Math.Max(40, (wa.Height - height) / 2);
            if (top > maxTop) top = wa.Top + margin; // 遮挡过多则回到默认位置
        }
        catch { /* ignore */ }
        return top;
    }

    public event Action<BannerForm>? Finished;
    public event Action<WeatherAlert>? DetailsRequested;

    public string AlertId => _alert.Id;

    public BannerForm(WeatherAlert alert, int seconds, bool playSound)
    {
        _alert = alert;
        _seconds = Math.Clamp(seconds, 1, 600);
        _playSound = playSound;
        _s = DeviceDpi / 96f;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        BackColor = LevelInfo.GradientEnd(alert.Level);
        Text = alert.Title;
        Opacity = 0;

        int w = (int)Math.Round(DesignWidth * _s);
        int h = (int)Math.Round(DesignHeight * _s);
        Size = new Size(w, h);
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        int topY = ComputeTopY(wa, w, h, (int)Math.Round(12 * _s));
        Location = new Point(wa.Left + (wa.Width - w) / 2, topY);

        using (var path = Theme.RoundedRect(new RectangleF(0, 0, w, h), 14f * _s))
            Region = new Region(path);

        _closeRect = new RectangleF((DesignWidth - 48) * _s, 10 * _s, 34 * _s, 34 * _s);

        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

        _timer.Tick += (_, _) => OnTick();
        _timer.Start();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
            return cp;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _shownUtc = DateTime.UtcNow;
        AssertTopMost();
        if (_playSound)
        {
            try { System.Media.SystemSounds.Exclamation.Play(); } catch { /* ignore */ }
        }
    }

    private double RemainingSeconds => Math.Max(0, _seconds - (DateTime.UtcNow - _startedUtc).TotalSeconds);

    private void OnTick()
    {
        if (_finishing) return;
        double sinceShow = (DateTime.UtcNow - _shownUtc).TotalMilliseconds;
        if (sinceShow < 220) Opacity = Math.Min(1.0, sinceShow / 220.0);
        else if (Opacity < 1) Opacity = 1;

        // 每 ~0.6s 重申一次置顶，避免被普通窗口或后来创建的窗口盖住
        if (++_tickCount % 20 == 0) AssertTopMost();

        if (RemainingSeconds <= 0)
        {
            Finish();
            return;
        }
        Invalidate(false);
    }

    public void Finish()
    {
        if (_finishing) return;
        _finishing = true;
        _timer.Stop();
        Finished?.Invoke(this);
        try { Close(); } catch { /* ignore */ }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _timer.Stop();
        _timer.Dispose();
        base.OnFormClosed(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        bool closeHover = _closeRect.Contains(e.Location);
        bool bodyHover = !closeHover && ClientRectangle.Contains(e.Location);
        if (closeHover != _closeHover || bodyHover != _bodyHover)
        {
            _closeHover = closeHover;
            _bodyHover = bodyHover;
            Cursor = bodyHover ? Cursors.Hand : Cursors.Default;
            Invalidate(false);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_closeHover || _bodyHover)
        {
            _closeHover = false;
            _bodyHover = false;
            Cursor = Cursors.Default;
            Invalidate(false);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (_closeRect.Contains(e.Location))
        {
            Finish();
            return;
        }
        var alert = _alert;
        Finish();
        DetailsRequested?.Invoke(alert);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        float s = _s;
        var rect = new RectangleF(0, 0, ClientSize.Width, ClientSize.Height);

        using (var brush = new LinearGradientBrush(rect, LevelInfo.GradientStart(_alert.Level), LevelInfo.GradientEnd(_alert.Level), 0f))
            g.FillRectangle(brush, rect);

        // 装饰性半透明圆
        using (var deco = new SolidBrush(Color.FromArgb(22, 255, 255, 255)))
        {
            g.FillEllipse(deco, 520 * s, -70 * s, 220 * s, 220 * s);
            g.FillEllipse(deco, -40 * s, 90 * s, 150 * s, 150 * s);
        }
        using (var deco2 = new SolidBrush(Color.FromArgb(16, 255, 255, 255)))
            g.FillEllipse(deco2, 600 * s, 60 * s, 160 * s, 160 * s);

        // 左侧等级标识块
        var iconRect = new RectangleF(18 * s, 20 * s, 58 * s, 58 * s);
        using (var iconPath = Theme.RoundedRect(iconRect, 14 * s))
        using (var iconBg = new SolidBrush(Color.FromArgb(50, 255, 255, 255)))
            g.FillPath(iconBg, iconPath);
        using (var glyphFont = Theme.UiFont(25f, FontStyle.Bold))
        using (var white = new SolidBrush(Color.White))
        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            g.DrawString(LevelInfo.Glyph(_alert.Level), glyphFont, white,
                new RectangleF(iconRect.X, iconRect.Y - 1 * s, iconRect.Width, iconRect.Height), sf);
        }

        float textX = 92 * s;
        float rightLimit = (DesignWidth - 56) * s;
        float textW = rightLimit - textX;

        // 标题
        using (var titleFont = Theme.UiFont(16f, FontStyle.Bold))
        using (var white = new SolidBrush(Color.White))
        using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center })
        {
            g.DrawString(_alert.Title, titleFont, white, new RectangleF(textX, 13 * s, textW, 30 * s), sf);
        }

        // 详情（最多两行）
        using (var detailFont = Theme.UiFont(9.5f))
        using (var detailBrush = new SolidBrush(Color.FromArgb(240, 255, 255, 255)))
        using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.LineLimit })
        {
            g.DrawString(_alert.Detail, detailFont, detailBrush, new RectangleF(textX, 45 * s, textW, 44 * s), sf);
        }

        // 底部元信息
        string meta = _alert.MetaLine;
        int remain = (int)Math.Ceiling(RemainingSeconds);
        string hint = $"点击查看详情 · {remain} 秒后自动收起";
        using (var metaFont = Theme.UiFont(8.5f))
        using (var metaBrush = new SolidBrush(Color.FromArgb(220, 255, 255, 255)))
        using (var sfLeft = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center })
        using (var sfRight = new StringFormat { Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center })
        {
            var metaRect = new RectangleF(textX, 96 * s, textW * 0.60f, 20 * s);
            var hintRect = new RectangleF(textX + textW * 0.54f, 96 * s, textW * 0.46f, 20 * s);
            g.DrawString(meta, metaFont, metaBrush, metaRect, sfLeft);
            g.DrawString(hint, metaFont, metaBrush, hintRect, sfRight);
        }

        // 关闭按钮
        if (_closeHover)
        {
            using var hb = new SolidBrush(Color.FromArgb(48, 255, 255, 255));
            g.FillEllipse(hb, _closeRect);
        }
        using (var closeFont = Theme.UiFont(11.5f, FontStyle.Regular))
        using (var cb = new SolidBrush(Color.FromArgb(235, 255, 255, 255)))
        using (var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            g.DrawString("✕", closeFont, cb, _closeRect, sfC);
        }

        // 底部进度条（剩余时间）
        float barX = 18 * s, barW = (DesignWidth - 36) * s, barH = 4 * s, barY = (DesignHeight - 13) * s;
        var barRect = new RectangleF(barX, barY, barW, barH);
        using (var barPath = Theme.RoundedRect(barRect, barH / 2f))
        using (var bg = new SolidBrush(Color.FromArgb(62, 255, 255, 255)))
            g.FillPath(bg, barPath);
        double frac = Math.Clamp(RemainingSeconds / _seconds, 0, 1);
        if (frac > 0.001)
        {
            var remRect = new RectangleF(barX, barY, Math.Max(barH, (float)(barW * frac)), barH);
            using var remPath = Theme.RoundedRect(remRect, barH / 2f);
            using var fg = new SolidBrush(Color.FromArgb(228, 255, 255, 255));
            g.FillPath(fg, remPath);
        }

        // 细描边
        using var borderPen = new Pen(Color.FromArgb(42, 0, 0, 0), 1f);
        using var outline = Theme.RoundedRect(new RectangleF(0.5f, 0.5f, rect.Width - 1, rect.Height - 1), 14f * s);
        g.DrawPath(borderPen, outline);
    }
}