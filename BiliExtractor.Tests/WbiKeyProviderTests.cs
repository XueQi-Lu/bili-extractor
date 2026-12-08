using BiliExtractor.Core.Models;
using BiliExtractor.Core.Networking;
using BiliExtractor.Core.Services;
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

    [Fact]
    public async Task GetCurrentUser_SeedsWbiKeyProvider_AvoidingDuplicateNavCall()
    {
        var fake = new FakeBiliTransport()
            .Route(
                "/x/web-interface/wbi/view",
                """{"code":0,"message":"0","data":{"bvid":"BV1GJ411x7h7","aid":170001,"title":"测试","pic":"http://i0.hdslb.com/c.jpg","duration":10,"owner":{"name":"UP"},"pages":[{"cid":111,"page":1,"part":"P1","duration":10}]}}""");
        using var client = new BiliApiClient(fake);

        await client.GetCurrentUserAsync();
        await client.ResolveAsync(new BiliLink { Kind = LinkKind.Video, Bvid = "BV1GJ411x7h7" });

        Assert.Equal(1, fake.NavRequestCount);
    }
}