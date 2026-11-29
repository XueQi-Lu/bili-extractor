using BiliExtractor.Core.Updates;

namespace BiliExtractor.Desktop.Services;

public static class UpdateHealthSignal
{
    private static bool _notified;

    public static void NotifyFromEnvironment()
    {
        if (_notified)
        {
            return;
        }

        var token = Environment.GetEnvironmentVariable(UpdateHealthProtocol.TokenEnvironmentVariable);
        var path = Environment.GetEnvironmentVariable(UpdateHealthProtocol.FileEnvironmentVariable);
        if (!UpdateHealthProtocol.IsValidToken(token) || string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var fullPath = Path.GetFullPath(path);
            var allowedRoot = Path.GetFullPath(UpdateHealthProtocol.GetHealthDirectory())
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!fullPath.StartsWith(allowedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(fullPath).StartsWith("health-", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetExtension(fullPath), ".txt", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            var temporary = fullPath + ".tmp";
            File.WriteAllText(temporary, token);
            File.Move(temporary, fullPath, overwrite: true);
            _notified = true;
        }
        catch (IOException)
        {
            // 更新器会通过超时回滚
        }
        catch (UnauthorizedAccessException)
        {
            // 更新器会通过超时回滚
        }
    }
}