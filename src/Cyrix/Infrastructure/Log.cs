using System.Diagnostics;

namespace Cyrix.Infrastructure;

public static class Log
{
    private static readonly object Gate = new();

    public static event Action<string>? Written;

    public static void Info(string message) => Write("INFO", message);

    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message, Exception? exception = null) =>
        Write("ERROR", exception is null ? message : $"{message} :: {exception.GetType().Name}: {exception.Message}");

    private static void Write(string level, string message)
    {
        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
        Debug.WriteLine(line);

        try
        {
            lock (Gate)
            {
                Paths.Ensure();
                var file = new FileInfo(Paths.LogFile);
                if (file.Exists && file.Length > 4 * 1024 * 1024)
                {
                    file.Delete();
                }

                File.AppendAllText(Paths.LogFile, line + Environment.NewLine);
            }
        }
        catch
        {
            // Logging must never take the app down.
        }

        try
        {
            Written?.Invoke(line);
        }
        catch
        {
            // Subscribers are best effort.
        }
    }
}
