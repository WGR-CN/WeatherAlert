using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security;
using System.Text;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace WeatherAlert;

/// <summary>
/// Windows 10/11 系统 Toast 通知（通过 AUMID + 开始菜单快捷方式 + 自定义协议激活）。
/// 失败时回退到托盘气泡通知，保证不漏提醒。
/// </summary>
internal sealed class ToastService
{
    public const string AppUserModelId = "WeatherAlert.Desktop";
    public const string ProtocolScheme = "weatheralert";
    private const string ShortcutName = "天气预警.lnk";

    private readonly Action<string, string>? _fallbackBalloon;
    private bool _ready;
    private readonly object _lock = new();

    public ToastService(Action<string, string>? fallbackBalloon)
    {
        _fallbackBalloon = fallbackBalloon;
    }

    public static void EnsureIntegration(string exePath)
    {
        EnsureProtocol(exePath);
        EnsureShortcut(exePath);
    }

    public void Show(WeatherAlert alert, bool silent = false)
    {
        try
        {
            EnsureReady();
            string xml = BuildToastXml(alert, silent);
            var doc = new XmlDocument();
            doc.LoadXml(xml);
            var toast = new ToastNotification(doc);
            ToastNotificationManager.CreateToastNotifier(AppUserModelId).Show(toast);
            Log.Info("已发送系统通知：" + alert.Title);
        }
        catch (Exception ex)
        {
            Log.Error("系统 Toast 发送失败，回退托盘气泡通知", ex);
            TryBalloon(alert.Title, Truncate(alert.Detail, 220));
        }
    }

    private void TryBalloon(string title, string text)
    {
        try { _fallbackBalloon?.Invoke(title, text); } catch { /* ignore */ }
    }

    /// <summary>地震预警系统通知：本辖区强震用长时通知并静音（全屏警报声接管）；外地地震普通通知。</summary>
    public void ShowQuake(QuakeEvent ev, bool localStrong, bool silent = false)
    {
        string prefix = ev.IsTest ? "【测试】" : (localStrong ? "【本辖区地震预警】" : "【地震预警】");
        string title = prefix + ev.Place + " " + ev.MagnitudeText;
        string eta = "";
        if (localStrong)
        {
            int sec = QuakeMath.CeilSeconds(ev.CountdownNow);
            eta = sec > 0 ? $" S 波预计约 {sec} 秒后到达，" : " 地震波已到达，";
        }
        string body = localStrong
            ? $"{ev.OriginTime:MM-dd HH:mm:ss} 发生 {ev.MagnitudeText} 地震（{ev.DepthText}），距你约 {ev.DistanceKm:0} km，预估本地烈度 {ev.LocalIntensity:0.0} 度。{eta}已弹出全屏预警，请立即伏地、遮挡、手抓牢。"
            : $"{ev.OriginTime:MM-dd HH:mm:ss} 发生 {ev.MagnitudeText} 地震（{ev.DepthText}），距你约 {ev.DistanceKm:0} km，预估本地烈度 {ev.LocalIntensity:0.0} 度，未达本辖区全屏阈值，仅推送通知。";
        string attribution = "地震预警 · " + ev.SourceText +
                             (ev.IsTest ? " · 测试" : (ev.IsEew ? $" · 第 {ev.ReportNum} 报" : " · 官方速报"));
        string duration = localStrong || ev.Magnitude >= 5.0 ? "long" : "short";
        try
        {
            EnsureReady();
            string xml = BuildGenericToastXml(Truncate(title, 64), Truncate(body, 230), Truncate(attribution, 80),
                "weatheralert://open", duration, silent);
            var doc = new XmlDocument();
            doc.LoadXml(xml);
            var toast = new ToastNotification(doc);
            ToastNotificationManager.CreateToastNotifier(AppUserModelId).Show(toast);
            Log.Info("已发送地震系统通知：" + title);
        }
        catch (Exception ex)
        {
            Log.Error("地震 Toast 发送失败，回退托盘气泡通知", ex);
            TryBalloon(title, Truncate(body, 220));
        }
    }

    private static string BuildGenericToastXml(string title, string body, string attribution, string launch, string duration, bool silent)
    {
        string audio = silent ? "<audio silent=\"true\"/>" : "<audio src=\"ms-winsoundevent:Notification.Default\"/>";
        return $@"<toast activationType=""protocol"" launch=""{Esc(launch)}"" duration=""{duration}"">
  <visual>
    <binding template=""ToastGeneric"">
      <text>{Esc(title)}</text>
      <text>{Esc(body)}</text>
      <text placement=""attribution"">{Esc(attribution)}</text>
    </binding>
  </visual>
  {audio}
</toast>";
    }

    private void EnsureReady()
    {
        lock (_lock)
        {
            if (_ready) return;
            string exe = Environment.ProcessPath ?? Application.ExecutablePath;
            EnsureIntegration(exe);
            _ready = true;
        }
    }

    private static void EnsureProtocol(string exePath)
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ProtocolScheme);
        key.SetValue("", "URL:天气预警推送");
        key.SetValue("URL Protocol", "");
        using var cmd = key.CreateSubKey(@"shell\open\command");
        cmd.SetValue("", $"\"{exePath}\" \"%1\"");
    }

    private static void EnsureShortcut(string exePath)
    {
        string shortcutPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), ShortcutName);
        var link = (IShellLinkW)new ShellLinkComObject();
        link.SetPath(exePath);
        link.SetArguments("--minimized");
        link.SetWorkingDirectory(Path.GetDirectoryName(exePath) ?? "");
        link.SetIconLocation(exePath, 0);
        link.SetDescription("天气预警 - 辖区恶劣天气实时提醒");

        var store = (IPropertyStore)link;
        var key = new PropertyKey(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5); // PKEY_AppUserModel_ID
        IntPtr strPtr = Marshal.StringToCoTaskMemUni(AppUserModelId);
        try
        {
            var pv = new PropVariant { vt = 31 /* VT_LPWSTR */, ptr = strPtr };
            int hr = store.SetValue(ref key, ref pv);
            if (hr != 0) Marshal.ThrowExceptionForHR(hr);
            hr = store.Commit();
            if (hr != 0) Marshal.ThrowExceptionForHR(hr);
        }
        finally
        {
            Marshal.FreeCoTaskMem(strPtr);
        }

        var file = (IPersistFile)link;
        file.Save(shortcutPath, true);
    }

    private static string BuildToastXml(WeatherAlert alert, bool silent)
    {
        string title = Esc(Truncate(alert.Title, 60));
        string body = Esc(Truncate(alert.Detail, 210));
        string attribution = Esc($"天气预警 · {alert.IssuerOrUnknown} · {alert.PubTimeText}");
        string launch = "weatheralert://open?alert=" + Uri.EscapeDataString(alert.Id ?? "");
        string duration = alert.Level >= AlertLevel.Orange ? "long" : "short";
        string audio = silent ? "<audio silent=\"true\"/>" : "<audio src=\"ms-winsoundevent:Notification.Default\"/>";

        return $@"<toast activationType=""protocol"" launch=""{Esc(launch)}"" duration=""{duration}"">
  <visual>
    <binding template=""ToastGeneric"">
      <text>{title}</text>
      <text>{body}</text>
      <text placement=""attribution"">{attribution}</text>
    </binding>
  </visual>
  {audio}
</toast>";
    }

    private static string Esc(string s) => SecurityElement.Escape(s) ?? "";

    private static string Truncate(string? s, int max)
    {
        s ??= "";
        s = s.Replace("\r", "").Replace("\n", " ").Trim();
        return s.Length <= max ? s : s[..(max - 1)] + "…";
    }

    // ------------------------------------------------------------------
    // COM interop：创建带 AppUserModelID 的开始菜单快捷方式
    // ------------------------------------------------------------------

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkComObject { }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid fmtid;
        public uint pid;
        public PropertyKey(Guid f, uint p) { fmtid = f; pid = p; }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropVariant
    {
        public ushort vt;
        public ushort r1;
        public ushort r2;
        public ushort r3;
        public IntPtr ptr;
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PropertyKey pkey);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant pv);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant pv);
        [PreserveSig] int Commit();
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}