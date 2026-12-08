using System.Text;

namespace BiliExtractor.Desktop.Services;

public static class AppLogger
{
    private static readonly object Sync = new();
    private static readonly TimeSpan Retention = TimeSpan.FromDays(7);
    private static bool _pruned;

    public static string LogDirectory { get; } = DefaultLogDirectory();

    public static void Info(string category, string message)
        => Write("INFO", category, message, null);

    public static void Error(string category, string message, Exception? exception = null)
        => Write("ERROR", category, message, exception);

    internal static void WriteToDirectory(
        string directory,
        string level,
        string category,
        string message,
        Exception? exception = null,
        DateTimeOffset? timestamp = null)
    {
        var now = timestamp ?? DateTimeOffset.Now;
        var builder = new StringBuilder();
        builder.Append('[')
            .Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz"))
            .Append("] [")
            .Append(level)
            .Append("] [")
            .Append(category)
            .Append("] ")
            .AppendLine(message);

        if (exception is not null)
        {
            builder.AppendLine(exception.ToString());
        }

        lock (Sync)
        {
            try
            {
                Directory.CreateDirectory(directory);
                var filePath = Path.Combine(directory, $"app-{now:yyyyMMdd}.log");
                File.AppendAllText(filePath, builder.ToString(), Encoding.UTF8);
            }
            catch (Exception)
            {
                // 日志写入失败不应影响应用主流程
            }
        }
    }

    internal static int PruneOldLogs(string directory, TimeSpan maxAge, DateTimeOffset? now = null)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return 0;
        }

        var cutoff = (now ?? DateTimeOffset.UtcNow) - maxAge;
        var removed = 0;

        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "app-*.log", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var info = new FileInfo(file);
                    if (info.LastWriteTimeUtc < cutoff.UtcDateTime)
                    {
                        info.Delete();
                        removed++;
                    }
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return removed;
    }

    private static void Write(string level, string category, string message, Exception? exception)
    {
        if (!_pruned)
        {
            _pruned = true;
            _ = Task.Run(() => PruneOldLogs(LogDirectory, Retention));
        }

        WriteToDirectory(LogDirectory, level, category, message, exception);
    }

    private static string DefaultLogDirectory()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        return Path.Combine(root, "BiliExtractor", "logs");
    }
}
