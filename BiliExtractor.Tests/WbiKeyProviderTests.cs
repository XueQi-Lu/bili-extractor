using BiliExtractor.Core.Models;
using BiliExtractor.Core.Networking;
using BiliExtractor.Tests.Support;

namespace BiliExtractor.Tests;

public class WbiKeyProviderTests
{
    [Fact]
    public async Task GetMixinKey_CachesUntilForceRefresh()
    {
        var fake = new FakeBiliTransport();
        using var provider = new WbiKeyProvider(fake);

        var first = await provider.GetMixinKeyAsync(forceRefresh: false);
        var cached = await provider.GetMixinKeyAsync(forceRefresh: false);

        Assert.Equal("ea1db124af3c7062474693fa704f4ff8", first);
        Assert.Equal(first, cached);
        Assert.Equal(1, fake.NavRequestCount);

        var refreshed = await provider.GetMixinKeyAsync(forceRefresh: true);

        Assert.Equal(first, refreshed);
        Assert.Equal(2, fake.NavRequestCount);
    }

    [Fact]
    public async Task GetMixinKey_MalformedNav_ThrowsParseError()
    {
        var fake = new FakeBiliTransport
        {
            NavBody = """{"code":-101,"message":"账号未登录","data":{"isLogin":false}}""",
        };
        using var provider = new WbiKeyProvider(fake);

        var exception = await Assert.ThrowsAsync<BiliException>(() => provider.GetMixinKeyAsync(false));

        Assert.Equal(BiliErrorKind.Parse, exception.Kind);
    }
}