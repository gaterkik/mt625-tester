using System;
using System.IO;
using System.Text;

namespace Mt625Tester;

public static class AppLogger
{
    private static readonly object LockObj = new object();
    private static string? _logPath;

    public static string LogPath
    {
        get
        {
            if (_logPath == null)
                _logPath = ResolveLogPath();
            return _logPath;
        }
    }

    private static string ResolveLogPath()
    {
        try
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string candidate = Path.Combine(baseDir, "mt625_tester.log");
            File.AppendAllText(candidate, string.Empty, Encoding.UTF8);
            return candidate;
        }
        catch
        {
            return Path.Combine(Path.GetTempPath(), "mt625_tester.log");
        }
    }

    public static void Info(string area, string message) => Write("INFO", area, message);
    public static void Warn(string area, string message) => Write("WARN", area, message);
    public static void Error(string area, string message) => Write("ERROR", area, message);

    private static void Write(string level, string area, string message)
    {
        try
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [" + level + "] [" + area + "] " + message + Environment.NewLine;
            lock (LockObj)
            {
                File.AppendAllText(LogPath, line, Encoding.UTF8);
            }
        }
        catch
        {
            // Последний рубеж логирования — не валим приложение из-за недоступного диска.
        }
    }
}
