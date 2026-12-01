using System.IO;
using System.Text;

namespace NoPlug;

/// <summary>极简日志：同时写 data\log.txt（超过 2MB 轮转一次）和调试输出。</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static readonly string LogFile = Path.Combine(AppPaths.DataDir, "log.txt");
    private static readonly long MaxBytes = 2L * 1024 * 1024;

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERROR", message);

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
        System.Diagnostics.Debug.WriteLine(line);
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                var fi = new FileInfo(LogFile);
                if (fi.Exists && fi.Length > MaxBytes)
                {
                    var bak = Path.Combine(AppPaths.DataDir, "log.1.txt");
                    if (File.Exists(bak)) File.Delete(bak);
                    File.Move(LogFile, bak);
                }
                File.AppendAllText(LogFile, line + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch
        {
            // 日志失败绝不影响主流程
        }
    }
}
