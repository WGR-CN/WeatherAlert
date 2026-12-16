using System.Text;

namespace WeatherAlert;

internal static class Log
{
    private static readonly object LockObj = new();

    public static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "天气预警");

    public static string LogDir => Path.Combine(DataDir, "logs");

    public static void Info(string message) => Write("INFO", message);

    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message, Exception? ex = null)
    {
        Write("ERROR", ex == null ? message : message + " :: " + ex.GetType().Name + ": " + ex.Message);
    }

    private static void Write(string level, string message)
    {
        try
        {
            lock (LockObj)
            {
                Directory.CreateDirectory(LogDir);
                string file = Path.Combine(LogDir, "app.log");
                if (File.Exists(file) && new FileInfo(file).Length > 1_500_000)
                {
                    string old = file + ".old";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(file, old);
                }
                File.AppendAllText(file, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {level} {message}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch
        {
            // 日志失败不能影响主流程
        }
    }
}