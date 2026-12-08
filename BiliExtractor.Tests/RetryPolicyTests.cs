using BiliExtractor.Core.Downloading;
using BiliExtractor.Core.Models;

namespace BiliExtractor.Tests;

public class RetryPolicyTests
{
    [Fact]
    public void GetDelay_UsesExponentialBackoff()
    {
        var baseDelay = TimeSpan.FromSeconds(1);

        Assert.Equal(TimeSpan.FromSeconds(1), RetryPolicy.GetDelay(baseDelay, 1));
        Assert.Equal(TimeSpan.FromSeconds(2), RetryPolicy.GetDelay(baseDelay, 2));
        Assert.Equal(TimeSpan.FromSeconds(4), RetryPolicy.GetDelay(baseDelay, 3));
        Assert.Equal(TimeSpan.FromSeconds(30), RetryPolicy.GetDelay(baseDelay, 10));
    }

    [Fact]
    public void GetDelay_ZeroBase_ReturnsZero()
    {
        Assert.Equal(TimeSpan.Zero, RetryPolicy.GetDelay(TimeSpan.Zero, 3));
    }

    [Fact]
    public void ShouldRetry_Cancellation_IsFalse()
    {
        Assert.False(RetryPolicy.ShouldRetry(new OperationCanceledException()));
    }

    [Fact]
    public void ShouldRetry_LoginRequired_IsFalse()
    {
        Assert.False(RetryPolicy.ShouldRetry(new BiliException(BiliErrorKind.LoginRequired, "需要登录")));
    }

    [Theory]
    [InlineData(BiliErrorKind.Forbidden, 403, true)]
    [InlineData(BiliErrorKind.NotFound, 404, true)]
    [InlineData(BiliErrorKind.Network, 502, true)]
    [InlineData(BiliErrorKind.Storage, 0, false)]
    [InlineData(BiliErrorKind.Mux, 0, false)]
    public void ShouldFallbackToBackup_AllowsCdnErrorsButRejectsLocalErrors(
        BiliErrorKind kind,
        int httpStatus,
        bool expected)
    {
        var ex = new BiliException(kind, "error", httpStatusCode: httpStatus == 0 ? null : httpStatus);

        Assert.Equal(expected, RetryPolicy.ShouldFallbackToBackup(ex));
    }

    [Fact]
    public void ShouldFallbackToBackup_Cancellation_IsFalse()
    {
        Assert.False(RetryPolicy.ShouldFallbackToBackup(new OperationCanceledException()));
    }
}