using Microsoft.Win32;

namespace WeatherAlert;

internal static class AutoStart
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "天气预警";

    public static void Apply(bool enable, string? exePath = null)
    {
        try
        {
            exePath ??= Environment.ProcessPath ?? Application.ExecutablePath;
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (key == null) return;
            if (enable)
            {
                key.SetValue(ValueName, $"\"{exePath}\" --minimized", RegistryValueKind.String);
                Log.Info("已开启开机自启：" + exePath);
            }
            else
            {
                if (key.GetValue(ValueName) != null)
                {
                    key.DeleteValue(ValueName, false);
                    Log.Info("已关闭开机自启");
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("设置开机自启失败", ex);
        }
    }

    public static string? CurrentCommand()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(ValueName) as string;
        }
        catch
        {
            return null;
        }
    }
}