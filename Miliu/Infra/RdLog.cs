// RdLog.cs — 统一日志（移植自 src/Shared/Infrastructure/RDLog.m 的分级写盘核心）
using System.IO;
using System.Text;

namespace Miliu.Infra;

public enum RdLogLevel { Debug = 0, Info, Warn, Error }

public static class RdLog
{
    private static readonly object Gate = new();
    public static string LogDir { get; set; } =
        Path.Combine(@"D:\Projects\miliu-windows\build", "logs");

    public static void Write(RdLogLevel level, string scope, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(LogDir);
                var file = Path.Combine(LogDir, $"rd-{DateTime.Now:yyyyMMdd}.log");
                var sb = new StringBuilder();
                sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
                  .Append(' ').Append(level.ToString().ToUpperInvariant())
                  .Append(" [").Append(scope).Append("] ").AppendLine(message);
                File.AppendAllText(file, sb.ToString(), Encoding.UTF8);
            }
            Console.WriteLine($"[{level}/{scope}] {message}");
        }
        catch { /* 日志失败不影响业务 */ }
    }

    public static void Info(string scope, string msg) => Write(RdLogLevel.Info, scope, msg);
    public static void Warn(string scope, string msg) => Write(RdLogLevel.Warn, scope, msg);
    public static void Error(string scope, string msg) => Write(RdLogLevel.Error, scope, msg);
}
