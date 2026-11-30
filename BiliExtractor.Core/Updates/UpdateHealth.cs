using System.Diagnostics;
using System.Security.Cryptography;

namespace BiliExtractor.Core.Updates;

public enum UpdateHealthState
{
    Pending,
    Confirmed,
    ProcessExited,
    TimedOut,
}

public static class UpdateHealthProtocol
{
    public const string TokenEnvironmentVariable = "BILI_UPDATE_HEALTH_TOKEN";
    public const string FileEnvironmentVariable = "BILI_UPDATE_HEALTH_FILE";
    public const int TokenBytes = 32;

    public static string CreateToken()
        => Convert.ToHexString(RandomNumberGenerator.GetBytes(TokenBytes));

    public static bool IsValidToken(string? token)
        => !string.IsNullOrWhiteSpace(token)
            && token.Length == TokenBytes * 2
            && token.All(Uri.IsHexDigit);

    public static string GetHealthDirectory()
        => Path.Combine(Path.GetTempPath(), "BiliExtractorUpdate");

    public static string CreateHealthFilePath(string token)
        => Path.Combine(GetHealthDirectory(), $"health-{token}.txt");

    public static string? TryReadSignal(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}

public static class UpdateHealthCheck
{
    public static UpdateHealthState Evaluate(
        string? signalContent,
        string expectedToken,
        bool processExited,
        bool timedOut)
    {
        if (string.Equals(signalContent?.Trim(), expectedToken, StringComparison.Ordinal))
        {
            return UpdateHealthState.Confirmed;
        }

        if (processExited)
        {
            return UpdateHealthState.ProcessExited;
        }

        return timedOut ? UpdateHealthState.TimedOut : UpdateHealthState.Pending;
    }
}

public static class UpdateProcessGate
{
    public static bool WaitForExit(int processId, TimeSpan timeout, Action<string>? log = null)
    {
        if (processId <= 0)
        {
            return true;
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            var milliseconds = (int)Math.Clamp(timeout.TotalMilliseconds, 0, int.MaxValue);
            if (process.WaitForExit(milliseconds))
            {
                return true;
            }

            log?.Invoke($"等待主程序退出超时（{timeout.TotalSeconds:0} 秒）。");
            return false;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }
}