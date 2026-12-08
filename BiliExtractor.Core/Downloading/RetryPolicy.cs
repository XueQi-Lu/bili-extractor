using BiliExtractor.Core.Models;

namespace BiliExtractor.Core.Downloading;

public static class RetryPolicy
{
    private static readonly HashSet<int> NonRetryableStatusCodes = new() { 400, 401, 403, 404, 410 };

    public static bool ShouldRetry(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (exception is OperationCanceledException)
        {
            return false;
        }

        if (exception is BiliException biliException)
        {
            if (biliException.HttpStatusCode is int statusCode && NonRetryableStatusCodes.Contains(statusCode))
            {
                return false;
            }

            return biliException.Kind switch
            {
                BiliErrorKind.Forbidden => false,
                BiliErrorKind.NotFound => false,
                BiliErrorKind.RegionRestricted => false,
                BiliErrorKind.PaidContent => false,
                BiliErrorKind.ChargingExclusive => false,
                BiliErrorKind.LoginRequired => false,
                BiliErrorKind.Credential => false,
                BiliErrorKind.Parse => false,
                BiliErrorKind.Unsupported => false,
                BiliErrorKind.InvalidLink => false,
                BiliErrorKind.Storage => false,
                BiliErrorKind.Mux => false,
                _ => true,
            };
        }

        if (exception is HttpRequestException or IOException or TimeoutException)
        {
            return true;
        }

        return true;
    }

    public static bool ShouldFallbackToBackup(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (exception is OperationCanceledException)
        {
            return false;
        }

        if (exception is BiliException biliException)
        {
            return biliException.Kind switch
            {
                BiliErrorKind.Storage => false,
                BiliErrorKind.Mux => false,
                BiliErrorKind.InvalidLink => false,
                BiliErrorKind.Unsupported => false,
                BiliErrorKind.Parse => false,
                BiliErrorKind.Credential => false,
                BiliErrorKind.LoginRequired => false,
                BiliErrorKind.PaidContent => false,
                BiliErrorKind.ChargingExclusive => false,
                BiliErrorKind.RegionRestricted => false,
                // 单个 CDN 节点返回 403/404/410/网络/超时错误时应尝试切换备用线路。
                _ => true,
            };
        }

        return true;
    }

    public static TimeSpan GetDelay(TimeSpan baseDelay, int retryNumber)
    {
        if (baseDelay <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        var exponent = Math.Clamp(retryNumber - 1, 0, 5);
        var milliseconds = baseDelay.TotalMilliseconds * Math.Pow(2, exponent);
        return TimeSpan.FromMilliseconds(Math.Min(milliseconds, 30_000));
    }
}