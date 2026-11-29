namespace BiliExtractor.Core.Downloading;

public static class DownloadTempCleaner
{
    public static int Cleanup(string directory, TimeSpan maxAge, DateTimeOffset? now = null)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return 0;
        }

        var cutoff = (now ?? DateTimeOffset.UtcNow) - maxAge;
        var removed = 0;

        foreach (var file in Directory.EnumerateFiles(directory, "*.tmp", SearchOption.TopDirectoryOnly))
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
                // 文件仍被占用时跳过
            }
            catch (UnauthorizedAccessException)
            {
                // 无权限时跳过
            }
        }

        return removed;
    }
}