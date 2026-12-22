using System.Text;

namespace Yuyi.Core.Logging;

/// <summary>Small dependency-free logger. Never pass API keys or transcript contents here.</summary>
public static class AppLog
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message, null);

    public static void Warn(string message) => Write("WARN", message, null);

    public static void Error(string message, Exception? exception = null) => Write("ERROR", message, exception);

    private static void Write(string level, string message, Exception? exception)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogsDirectory);
            var file = Path.Combine(AppPaths.LogsDirectory, $"yuyi-{DateTime.Now:yyyyMMdd}.log");
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}";
            if (exception is not null)
            {
                line += Environment.NewLine + exception.GetType().Name + ": " + exception.Message;
                if (!string.IsNullOrWhiteSpace(exception.StackTrace))
                {
                    line += Environment.NewLine + exception.StackTrace;
                }
            }

            lock (Gate)
            {
                File.AppendAllText(file, line + Environment.NewLine, new UTF8Encoding(false));
            }
        }
        catch
        {
            // Logging must never break the product.
        }
    }
}
