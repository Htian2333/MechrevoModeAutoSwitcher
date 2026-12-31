namespace MechrevoModeSwitcher.Core;

/// <summary>极简按天文件日志；只记录关键事件，避免状态刷新落盘影响占用。</summary>
public static class Logger
{
    private static readonly object Gate = new();
    private const long MaxBytesPerDay = 2_000_000;

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex == null ? message : $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.LogDir);
                var file = Path.Combine(AppPaths.LogDir, $"{DateTime.Now:yyyy-MM-dd}.log");
                var fi = new FileInfo(file);
                if (fi.Exists && fi.Length > MaxBytesPerDay)
                {
                    return;
                }
                File.AppendAllText(file, $"{DateTime.Now:HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // 日志失败不影响主流程。
        }
    }
}
