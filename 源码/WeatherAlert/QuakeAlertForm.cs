using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;

namespace WeatherAlert;

/// <summary>
/// 本辖区强震全屏霸屏预警：覆盖全部屏幕、置顶、红色闪烁、S 波到达倒计时；
/// 屏蔽 Alt+F4 / Alt+Tab / Win 等常规退出方式，必须输入应急退出码（或在持续时长结束后自动关闭）。
/// </summary>
internal sealed class QuakeAlertForm : Form
{
    private readonly string _exitCode;
    private readonly bool _soundEnabled;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.Now;
    private DateTimeOffset _endAt;
    private double _initialRemainSec = 30;
    private QuakeEvent _ev;
    private string _entered = "";
    private bool _wrong;
    private bool _unlocked;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 100 };
    private int _tickCount;
    private SirenSound? _siren;
    private IntPtr _hookId = IntPtr.Zero;
    private LowLevelKeyboardProc? _hookProc;
    private bool _hookArmed;

    public event Action? ClosedByUser;

    public string EventKey => _ev.Key;
    public bool IsTest => _ev.IsTest;
    public bool WasUnlockedByCode { get; private set; }
    public DateTimeOffset EndAt => _endAt;
    public QuakeEvent CurrentEvent => _ev;
    public bool SoundEnabled => _soundEnabled;
    public string ExitCodeLength => _exitCode.Length.ToString();

    /// <summary>手机远程解除：校验同一 6 位应急退出码（仅在 UI 线程调用）。</summary>
    public bool TryUnlockByCode(string code, out string message)
    {
        if (_unlocked)
        {
            message = "全屏预警已解除";
            return true;
        }
        string input = (code ?? "").Trim();
        if (RemoteCrypto.FixedTimeEquals(input, _exitCode))
        {
            Log.Info("全屏地震预警已通过手机远程退出码解除");
            UnlockAndClose(true);
            message = "全屏预警已解除";
            return true;
        }
        _entered = "";
        _wrong = true;
        try { SystemSounds.Exclamation.Play(); } catch { /* ignore */ }
        Invalidate();
        message = "退出码错误，请重新输入 6 位数字";
        return false;
    }

    public QuakeAlertForm(QuakeEvent ev, int lockSeconds, string exitCode, bool soundEnabled)
    {
        _ev = ev;
        _exitCode = exitCode;
        _soundEnabled = soundEnabled;
        _endAt = _startedAt.AddSeconds(Math.Clamp(lockSeconds, 5, 3600));
        var remain = _ev.SArrival - _startedAt;
        _initialRemainSec = Math.Max(1.0, remain.TotalSeconds);

        Text = ev.IsTest ? "地震预警（测试）" : "地震预警 - 本辖区强震";
        Icon = AppIcon.Load();
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = SystemInformation.VirtualScreen;
        TopMost = true;
        ShowInTaskbar = true;
        KeyPreview = true;
        BackColor = Color.FromArgb(200, 20, 20);
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.None;
        Cursor = Cursors.Default;

        _timer.Tick += (_, _) => OnTick();
        Shown += (_, _) =>
        {
            Activate();
            BringToFront();
            SetForegroundWindow(Handle);
            SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0040);
            InstallHook();
            if (_soundEnabled) StartSiren();
            _timer.Start();
            Log.Info($"全屏地震[{(ev.IsTest ? "测试" : "真实")}]弹出：{ev.Place} {ev.MagnitudeText}，距你 {ev.DistanceKm:0.0} km，预估烈度 {ev.LocalIntensity:0.0} 度，S 波倒计时 {QuakeMath.CeilSeconds(ev.CountdownNow)} 秒，自动结束于 {lockSeconds} 秒后");
        };
    }

    public void UpdateEvent(QuakeEvent ev)
    {
        if (IsDisposed) return;
        _ev = ev;
        var remain = ev.SArrival - _startedAt;
        if (remain.TotalSeconds > _initialRemainSec) _initialRemainSec = remain.TotalSeconds;
        Invalidate();
    }

    private void OnTick()
    {
        _tickCount++;
        var now = DateTimeOffset.Now;
        if (now >= _endAt)
        {
            Log.Info("全屏地震预警自动结束（达到持续时长）");
            UnlockAndClose(false);
            return;
        }
        // 每个 tick 都重申置顶（100ms），尽量压住其他置顶挂件
        SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0040);
        if (!_hookArmed && _hookId == IntPtr.Zero && _tickCount % 20 == 0)
            InstallHook();
        Invalidate();
    }

    private void UnlockAndClose(bool byCode)
    {
        if (_unlocked) return;
        _unlocked = true;
        WasUnlockedByCode = byCode;
        if (byCode) Log.Info("全屏地震预警已通过退出码解除");
        Close();
    }

    /// <summary>外部强制关闭（预警被撤销 / 程序退出），不询问退出码。</summary>
    public void ForceClose()
    {
        _unlocked = true;
        try { if (!IsDisposed) Close(); } catch { /* ignore */ }
    }

    // ------------------------------------------------------------------
    // 键盘输入（退出码）
    // ------------------------------------------------------------------

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_unlocked) return;
        e.Handled = true;
        e.SuppressKeyPress = true;

        int digit = -1;
        if (e.KeyCode >= Keys.D0 && e.KeyCode <= Keys.D9) digit = e.KeyCode - Keys.D0;
        else if (e.KeyCode >= Keys.NumPad0 && e.KeyCode <= Keys.NumPad9) digit = e.KeyCode - Keys.NumPad0;

        if (digit >= 0)
        {
            if (_entered.Length < _exitCode.Length)
            {
                _entered += (char)('0' + digit);
                _wrong = false;
            }
            Invalidate();
        }
        else if (e.KeyCode == Keys.Back)
        {
            if (_entered.Length > 0) _entered = _entered[..^1];
            _wrong = false;
            Invalidate();
        }
        else if (e.KeyCode == Keys.Enter)
        {
            if (_entered == _exitCode)
            {
                UnlockAndClose(true);
            }
            else
            {
                _entered = "";
                _wrong = true;
                try { SystemSounds.Exclamation.Play(); } catch { /* ignore */ }
                Invalidate();
            }
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Activate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_unlocked && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        try { _timer.Stop(); _timer.Dispose(); } catch { /* ignore */ }
        UninstallHook();
        StopSiren();
        try { ClosedByUser?.Invoke(); } catch { /* ignore */ }
        base.OnFormClosed(e);
    }

    // ------------------------------------------------------------------
    // 低级键盘钩子：全屏期间只放行 数字 / 退格 / 回车
    // （Ctrl+Alt+Del 由系统内核处理，无法也不应屏蔽）
    // ------------------------------------------------------------------

    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private void InstallHook()
    {
        if (_hookId != IntPtr.Zero) return;
        try
        {
            _hookProc ??= HookCallback;
            _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _hookProc, GetModuleHandle(null), 0);
            _hookArmed = _hookId != IntPtr.Zero;
            if (!_hookArmed) Log.Warn("全屏预警：键盘钩子安装失败，仅依赖窗口关闭拦截");
        }
        catch (Exception ex)
        {
            Log.Warn("全屏预警：键盘钩子异常：" + ex.Message);
        }
    }

    private void UninstallHook()
    {
        _hookArmed = false;
        try
        {
            if (_hookId != IntPtr.Zero) UnhookWindowsHookEx(_hookId);
        }
        catch { /* ignore */ }
        _hookId = IntPtr.Zero;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _hookArmed)
        {
            try
            {
                int msg = wParam.ToInt32();
                if (msg == WM_KEYDOWN || msg == WM_KEYUP || msg == WM_SYSKEYDOWN || msg == WM_SYSKEYUP)
                {
                    var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    uint vk = info.vkCode;
                    bool allowed = (vk >= 0x30 && vk <= 0x39) ||   // 0-9
                                   (vk >= 0x60 && vk <= 0x69) ||   // 小键盘 0-9
                                   vk == 0x08 ||                   // Backspace
                                   vk == 0x0D;                     // Enter
                    if (!allowed) return new IntPtr(1);
                }
            }
            catch
            {
                // 钩子回调绝不能抛异常
            }
        }
        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    // ------------------------------------------------------------------
    // 警报声（内存合成 WAV，循环播放）
    // ------------------------------------------------------------------

    private void StartSiren()
    {
        try
        {
            _siren ??= new SirenSound();
            _siren.PlayLooping();
        }
        catch (Exception ex)
        {
            Log.Warn("全屏预警警报声播放失败：" + ex.Message);
        }
    }

    private void StopSiren()
    {
        try { _siren?.Dispose(); } catch { /* ignore */ }
        _siren = null;
    }

    // ------------------------------------------------------------------
    // 绘制
    // ------------------------------------------------------------------

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.PageUnit = GraphicsUnit.Pixel;

        var now = DateTimeOffset.Now;
        bool bright = (Environment.TickCount64 / 420) % 2 == 0;
        Color bg = bright ? Color.FromArgb(214, 20, 20) : Color.FromArgb(128, 0, 0);
        g.Clear(bg);

        // 全屏范围的亮色脉冲边框
        var vs = SystemInformation.VirtualScreen;
        using (var borderPen = new Pen(bright ? Color.FromArgb(255, 120, 90) : Color.FromArgb(255, 220, 80), 10f))
            g.DrawRectangle(borderPen, 5, 5, vs.Width - 10, vs.Height - 10);

        // 以主屏为内容区域（多显示器时内容显示在主屏正中，背景仍覆盖全部屏幕）
        var primary = Screen.PrimaryScreen?.Bounds ?? vs;
        var content = new RectangleF(primary.X - vs.X, primary.Y - vs.Y, primary.Width, primary.Height);
        float cx = content.X + content.Width / 2f;
        float s = content.Height / 1080f;
        if (s <= 0.2f) s = 1f;
        float W = content.Width;
        float H = content.Height;
        float top = content.Y;

        Color yellow = Color.FromArgb(255, 235, 70);
        using var white = new SolidBrush(Color.White);
        using var yellowBrush = new SolidBrush(yellow);
        using var softWhite = new SolidBrush(Color.FromArgb(235, 255, 255, 255));
        using var darkPanel = new SolidBrush(Color.FromArgb(120, 0, 0, 0));
        using var whitePen = new Pen(Color.FromArgb(220, 255, 255, 255), Math.Max(1.5f, 2f * s));
        using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        using var sfNear = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near, FormatFlags = StringFormatFlags.NoWrap };
        using var sfLeft = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

        // 顶部标签
        string badge = _ev.IsTest ? "【测试模式】模拟本辖区强震 · 不会触发真实预警" : "中国地震预警 · 本辖区强震紧急预警";
        using (var fBadge = Px(26f * s, FontStyle.Bold))
        {
            var badgeSize = g.MeasureString(badge, fBadge);
            var badgeRect = new RectangleF(cx - badgeSize.Width / 2f - 18 * s, top + 26 * s, badgeSize.Width + 36 * s, 40 * s);
            using var badgePath = Theme.RoundedRect(badgeRect, 10 * s);
            if (_ev.IsTest)
            {
                using var yb = new SolidBrush(yellow);
                g.FillPath(yb, badgePath);
                using var black = new SolidBrush(Color.FromArgb(30, 10, 0));
                g.DrawString(badge, fBadge, black, badgeRect, sfCenter);
            }
            else
            {
                g.FillPath(darkPanel, badgePath);
                g.DrawPath(whitePen, badgePath);
                g.DrawString(badge, fBadge, white, badgeRect, sfCenter);
            }
        }

        // 大标题（整体下移，避开常见的顶部置顶挂件区域）
        using (var fTitle = Px(108f * s, FontStyle.Bold))
            g.DrawString("地 震 预 警", fTitle, white, new RectangleF(cx - W / 2f, top + 98 * s, W, 136 * s), sfCenter);

        // 震情信息
        using (var fInfo1 = Px(38f * s, FontStyle.Bold))
        {
            string line1 = $"震中：{_ev.Place}  ·  {_ev.MagnitudeText}  ·  深度 {_ev.DepthText}  ·  距你约 {_ev.DistanceKm:0} km";
            g.DrawString(line1, fInfo1, white, new RectangleF(content.X + 20 * s, top + 238 * s, W - 40 * s, 50 * s), sfCenter);
        }
        using (var fInfo2 = Px(29f * s))
        {
            string line2 = $"预估本地烈度 {_ev.LocalIntensity:0.0} 度（{_ev.LocalIntensityRoman}）  ·  {_ev.SourceText}  ·  发震 {_ev.OriginTime:HH:mm:ss}" +
                           (_ev.ReportNum > 1 ? $"  ·  第 {_ev.ReportNum} 报" : "");
            g.DrawString(line2, fInfo2, softWhite, new RectangleF(content.X + 20 * s, top + 290 * s, W - 40 * s, 40 * s), sfCenter);
        }

        // S 波到达倒计时
        var remain = _ev.SArrival - now;
        int sec = QuakeMath.CeilSeconds(remain);
        if (sec > 0)
        {
            using (var fLabel = Px(34f * s, FontStyle.Bold))
            using (var darkBr = new SolidBrush(Color.FromArgb(40, 0, 0, 0)))
                g.DrawString("S 波到达倒计时", fLabel, darkBr, new RectangleF(cx - W / 2f + 2 * s, top + 334 * s + 2 * s, W, 46 * s), sfCenter);
            using (var fLabel = Px(34f * s, FontStyle.Bold))
                g.DrawString("S 波到达倒计时", fLabel, yellowBrush, new RectangleF(cx - W / 2f, top + 334 * s, W, 46 * s), sfCenter);

            using var fNum = Px(226f * s, FontStyle.Bold);
            using var fUnit = Px(66f * s, FontStyle.Bold);
            string numText = sec.ToString();
            var numSize = g.MeasureString(numText, fNum, 1000, sfCenter);
            var unitSize = g.MeasureString("秒", fUnit, 100, sfCenter);
            float totalW = numSize.Width + unitSize.Width * 0.55f;
            float startX = cx - totalW / 2f;
            float numY = top + 364 * s;
            using (var shadow = new SolidBrush(Color.FromArgb(90, 0, 0, 0)))
            {
                g.DrawString(numText, fNum, shadow, new RectangleF(startX + 5 * s, numY + 5 * s, numSize.Width, 270 * s), sfNear);
                g.DrawString(numText, fNum, yellowBrush, new RectangleF(startX, numY, numSize.Width, 270 * s), sfNear);
            }
            g.DrawString("秒", fUnit, white, new RectangleF(startX + numSize.Width + 2 * s, numY + 150 * s, unitSize.Width + 20 * s, 90 * s), sfNear);
        }
        else
        {
            using var fArrived = Px(122f * s, FontStyle.Bold);
            using (var shadow = new SolidBrush(Color.FromArgb(90, 0, 0, 0)))
                g.DrawString("地震波已到达", fArrived, shadow, new RectangleF(cx - W / 2f + 4 * s, top + 432 * s + 4 * s, W, 150 * s), sfCenter);
            g.DrawString("地震波已到达", fArrived, yellowBrush, new RectangleF(cx - W / 2f, top + 432 * s, W, 150 * s), sfCenter);
            using var fSub = Px(34f * s, FontStyle.Bold);
            g.DrawString("请保持避险姿势，远离窗户与吊挂物，等待震动停止", fSub, white, new RectangleF(cx - W / 2f, top + 566 * s, W, 46 * s), sfCenter);
        }

        // 进度条（S 波抵达进度）
        float barW = W * 0.58f;
        float barX = cx - barW / 2f;
        float barY = top + 640 * s;
        float barH = Math.Max(6f, 11f * s);
        var barRect = new RectangleF(barX, barY, barW, barH);
        using (var barPath = Theme.RoundedRect(barRect, barH / 2f))
        using (var barBg = new SolidBrush(Color.FromArgb(100, 0, 0, 0)))
            g.FillPath(barBg, barPath);
        double leftRatio = _initialRemainSec <= 0 ? 0 : Math.Clamp(remain.TotalSeconds / _initialRemainSec, 0, 1);
        float progress = (float)(1.0 - leftRatio);
        if (progress > 0.005f)
        {
            var fill = new RectangleF(barX, barY, Math.Max(barH, barW * progress), barH);
            using var fillPath = Theme.RoundedRect(fill, barH / 2f);
            g.FillPath(yellowBrush, fillPath);
        }
        using (var fBar = Px(20f * s))
            g.DrawString("P 波已过 · S 波推进中", fBar, softWhite, new RectangleF(cx - W / 2f, barY + barH + 4 * s, W, 28 * s), sfCenter);

        // 避险指引
        using (var fGuide = Px(28f * s, FontStyle.Bold))
        {
            var guideRect = new RectangleF(cx - W * 0.45f, top + 706 * s, W * 0.90f, 62 * s);
            using var gp = Theme.RoundedRect(guideRect, 14 * s);
            g.FillPath(darkPanel, gp);
            g.DrawPath(whitePen, gp);
            g.DrawString("伏地  ·  遮挡  ·  手抓牢      远离窗户、吊灯与高处物体      切勿乘坐电梯", fGuide, white, guideRect, sfCenter);
        }

        // 底部退出码面板
        float panelW = W * 0.72f;
        var panelRect = new RectangleF(cx - panelW / 2f, top + 792 * s, panelW, 196 * s);
        using (var pp = Theme.RoundedRect(panelRect, 18 * s))
        {
            g.FillPath(darkPanel, pp);
            g.DrawPath(whitePen, pp);
        }

        using (var fHint = Px(23f * s, FontStyle.Bold))
        {
            if (_wrong)
            {
                using var warn = new SolidBrush(yellow);
                g.DrawString("退出码错误，请重新输入", fHint, warn,
                    new RectangleF(panelRect.X, panelRect.Y + 14 * s, panelRect.Width, 34 * s), sfCenter);
            }
            else
            {
                g.DrawString($"提前解除：输入 {_exitCode.Length} 位退出码，然后按 Enter", fHint, white,
                    new RectangleF(panelRect.X, panelRect.Y + 14 * s, panelRect.Width, 34 * s), sfCenter);
            }
        }

        // 退出口令输入格
        int slots = _exitCode.Length;
        float boxW = 48 * s, boxH = 56 * s, gap = 14 * s;
        float slotsW = slots * boxW + (slots - 1) * gap;
        float slotX = cx - slotsW / 2f;
        float slotY = panelRect.Y + 58 * s;
        using (var fDot = Px(28f * s, FontStyle.Bold))
        using (var slotFill = new SolidBrush(Color.FromArgb(95, 0, 0, 0)))
        {
            for (int i = 0; i < slots; i++)
            {
                var r = new RectangleF(slotX + i * (boxW + gap), slotY, boxW, boxH);
                using var sp = Theme.RoundedRect(r, 8 * s);
                g.FillPath(slotFill, sp);
                g.DrawPath(whitePen, sp);
                if (i < _entered.Length)
                    g.DrawString("●", fDot, yellowBrush, r, sfCenter);
            }
        }

        int lockLeft = Math.Max(0, QuakeMath.CeilSeconds(_endAt - now));
        using (var fBottom = Px(21f * s))
            g.DrawString($"本预警将在 {lockLeft} 秒后自动结束  ·  结束后请确认自身与家人安全，谨防余震", fBottom, softWhite,
                new RectangleF(panelRect.X, panelRect.Y + 132 * s, panelRect.Width, 34 * s), sfCenter);

        using (var fFoot = Px(18f * s))
            g.DrawString("紧急地震预警 · 预警信息来自地震预警网 / 地震台网，烈度与倒计时为估算值，仅供参考", fFoot, softWhite,
                new RectangleF(content.X, top + 1010 * s, W, 30 * s), sfCenter);
    }

    private static Font Px(float px, FontStyle style = FontStyle.Regular)
    {
        try { return new Font("Microsoft YaHei UI", px, style, GraphicsUnit.Pixel); }
        catch { return new Font(FontFamily.GenericSansSerif, px, style, GraphicsUnit.Pixel); }
    }

    /// <summary>内存合成两段式警报音（不依赖外部音频文件）。</summary>
    private sealed class SirenSound : IDisposable
    {
        private readonly MemoryStream _stream;
        private readonly SoundPlayer _player;

        public SirenSound()
        {
            _stream = new MemoryStream(BuildWav());
            _player = new SoundPlayer(_stream);
        }

        public void PlayLooping() => _player.PlayLooping();

        public void Dispose()
        {
            try { _player.Stop(); _player.Dispose(); } catch { /* ignore */ }
            try { _stream.Dispose(); } catch { /* ignore */ }
        }

        private static byte[] BuildWav()
        {
            const int sampleRate = 22050;
            const double duration = 0.9;
            int samples = (int)(sampleRate * duration);
            short[] pcm = new short[samples];
            double phase = 0;
            for (int i = 0; i < samples; i++)
            {
                double t = i / (double)sampleRate;
                double half = duration / 2.0;
                // 前半段上扫 680→1220Hz，后半段下扫 1220→680Hz
                double freq = t < half
                    ? 680 + (1220 - 680) * (t / half)
                    : 1220 - (1220 - 680) * ((t - half) / half);
                phase += 2 * Math.PI * freq / sampleRate;
                double env = 1.0;
                if (t < 0.015) env = t / 0.015;
                else if (t > duration - 0.03) env = Math.Max(0, (duration - t) / 0.03);
                double val = Math.Sin(phase) * 0.62 * env;
                pcm[i] = (short)(val * short.MaxValue);
            }

            using var ms = new MemoryStream();
            using var bw = new BinaryWriter(ms, Encoding.ASCII, true);
            int dataLen = samples * 2;
            bw.Write(Encoding.ASCII.GetBytes("RIFF"));
            bw.Write(36 + dataLen);
            bw.Write(Encoding.ASCII.GetBytes("WAVE"));
            bw.Write(Encoding.ASCII.GetBytes("fmt "));
            bw.Write(16);
            bw.Write((short)1);
            bw.Write((short)1);
            bw.Write(sampleRate);
            bw.Write(sampleRate * 2);
            bw.Write((short)2);
            bw.Write((short)16);
            bw.Write(Encoding.ASCII.GetBytes("data"));
            bw.Write(dataLen);
            foreach (short v in pcm) bw.Write(v);
            bw.Flush();
            return ms.ToArray();
        }
    }
}