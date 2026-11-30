using BiliExtractor.Core.Downloading;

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
}